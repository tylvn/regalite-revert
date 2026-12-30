#!/usr/bin/env python3
"""Build and optionally install the RegaliteRevert mod.

Usage:
    python build.py                # build + install into the game's mods folder
    python build.py --no-install   # build only

Environment variables:
    STS2_GAME_DIR   Path to the Slay the Spire 2 installation directory
                    (default: C:\\Program Files (x86)\\Steam\\steamapps\\common\\Slay the Spire 2)
    STS2_TOOLS_DIR  Optional path to a local cache of Roslyn + .NET 10 ref assemblies
"""

import argparse
import hashlib
import json
import os
import shutil
import struct
import subprocess
import sys
import urllib.request
import zipfile
from pathlib import Path

MOD_ID = "RegaliteRevert"
ROOT = Path(__file__).resolve().parent
WORKSPACE = ROOT.parent
GAME_DIR = Path(os.environ.get(
    "STS2_GAME_DIR",
    r"C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2",
))
DATA_DIR = GAME_DIR / "data_sts2_windows_x86_64"
TOOLS_DIR = ROOT / ".build_tools"
ROSLYN_CSC = TOOLS_DIR / "roslyn" / "tasks" / "netcore" / "bincore" / "csc.dll"
REF_DIR = TOOLS_DIR / "ref" / "net10.0"
SOURCE_PCK = GAME_DIR / "mods" / "BeautifulBraceletRevert" / "BeautifulBraceletRevert.pck"

ROSLYN_PKG = ("microsoft.net.compilers.toolset", "4.14.0")
REF_PKG = ("microsoft.netcore.app.ref", "10.0.16")


def find_dotnet() -> Path:
    for candidate in (
        os.environ.get("DOTNET_HOST_PATH"),
        r"C:\Program Files\dotnet\dotnet.exe",
        shutil.which("dotnet"),
    ):
        if candidate and Path(candidate).is_file():
            return Path(candidate)
    raise FileNotFoundError("The .NET runtime ('dotnet') was not found on this machine.")


def download(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    curl = shutil.which("curl")
    if curl:
        subprocess.run([curl, "-fsSL", url, "-o", str(dest)], check=True)
    else:
        urllib.request.urlretrieve(url, dest)


def ensure_toolchain():
    """Reuse a cached toolchain when present, otherwise download Roslyn + .NET 10 refs."""
    candidates = []
    env_tools = os.environ.get("STS2_TOOLS_DIR")
    if env_tools:
        candidates.append(Path(env_tools))
    candidates.extend([
        WORKSPACE / ".tools",
        Path(r"C:\Users\xlium\WorkBuddy AI\2026-12-30-21-00-41\.tools"),
    ])
    for base in candidates:
        csc = base / "roslyn" / "pkg" / "tasks" / "netcore" / "bincore" / "csc.dll"
        refs = base / "ref" / "pkg" / "ref" / "net10.0"
        if csc.is_file() and refs.is_dir() and any(refs.glob("*.dll")):
            return csc, refs

    if not (ROSLYN_CSC.is_file() and REF_DIR.is_dir() and any(REF_DIR.glob("*.dll"))):
        nuget = "https://api.nuget.org/v3-flatcontainer"
        for (name, version), folder in ((ROSLYN_PKG, "roslyn"), (REF_PKG, "ref")):
            pkg = TOOLS_DIR / f"{name}.{version}.nupkg"
            if not pkg.is_file():
                print(f"+ downloading {name} {version}", flush=True)
                download(f"{nuget}/{name}/{version}/{name}.{version}.nupkg", pkg)
            with zipfile.ZipFile(pkg) as archive:
                prefix = "tasks/netcore/bincore/" if folder == "roslyn" else "ref/net10.0/"
                target = TOOLS_DIR / folder
                for member in archive.namelist():
                    if member.startswith(prefix) and member.endswith(".dll"):
                        out = target / Path(member).relative_to(prefix)
                        out.parent.mkdir(parents=True, exist_ok=True)
                        out.write_bytes(archive.read(member))
    return ROSLYN_CSC, REF_DIR


def build_dll(dotnet: Path, compiler: Path, ref_dir: Path) -> Path:
    out_dir = ROOT / "bin" / "Release" / "net10.0"
    out_dir.mkdir(parents=True, exist_ok=True)
    dll = out_dir / f"{MOD_ID}.dll"

    cmd = [
        str(dotnet), str(compiler),
        "-nologo", "-target:library", "-nostdlib+", "-noconfig",
        "-nullable:enable", "-langversion:latest", "-optimize+", "-deterministic+", "-nowarn:1701",
        f"-out:{dll}",
        f"-resource:{ROOT / 'descriptions.json'},{MOD_ID}.descriptions.json",
    ]
    cmd.extend(f"-r:{p}" for p in sorted(ref_dir.glob("*.dll")))
    for name in ("sts2.dll", "0Harmony.dll", "GodotSharp.dll"):
        cmd.append(f"-r:{DATA_DIR / name}")
    cmd.extend([str(ROOT / "Plugin.cs"), str(ROOT / "Descriptions.cs")])

    print(f"+ compiling {dll.name} against .NET 10 refs and sts2.dll", flush=True)
    result = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.stdout.strip():
        print(result.stdout.strip(), flush=True)
    if result.stderr.strip():
        print(result.stderr.strip(), file=sys.stderr, flush=True)
    if result.returncode != 0:
        raise RuntimeError(f"Compiler failed with exit code {result.returncode}")
    return dll


def generate_localization_files() -> list[tuple[str, bytes]]:
    descriptions = json.loads((ROOT / "descriptions.json").read_text(encoding="utf-8"))
    files: list[tuple[str, bytes]] = []
    pck_root = ROOT / "pck_src" / MOD_ID / "localization"
    for lang, entries in descriptions.items():
        content = json.dumps(entries, ensure_ascii=False, indent=2) + "\n"
        data = content.encode("utf-8")
        path = pck_root / lang / "relics.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        files.append((f"{MOD_ID}/localization/{lang}/relics.json", data))
    print(f"+ generated {len(files)} localization files", flush=True)
    return files


def pack_pck(files: list[tuple[str, bytes]]) -> Path:
    """Write a Godot PCK v2 archive matching the game's mod loader layout."""
    entries = []
    offset = 0
    for path, data in files:
        path_bytes = path.encode("utf-8")
        digest = hashlib.md5(data).digest()
        entries.append((path_bytes, offset, len(data), digest))
        offset += len(data)

    index_size = sum(4 + len(p) + 8 + 8 + 16 + 4 for p, _, _, _ in entries)
    data_base = 0x64 + index_size

    header = bytearray(0x64)
    header[0:4] = b"GDPC"
    struct.pack_into("<I", header, 4, 2)          # pack version
    struct.pack_into("<I", header, 8, 4)          # pack flags
    struct.pack_into("<I", header, 12, 5)         # format version
    struct.pack_into("<Q", header, 16, 1)         # file base
    struct.pack_into("<Q", header, 24, data_base) # index end / data start
    struct.pack_into("<I", header, 0x60, len(entries))

    # Cross-check our header against another known-good mod PCK when available.
    if SOURCE_PCK.is_file():
        ref = SOURCE_PCK.read_bytes()[:0x64]
        for start, end in [(0, 24), (32, 0x60)]:
            assert header[start:end] == ref[start:end], f"PCK header mismatch at {start}:{end}"

    buffer = bytearray(header)
    for path_bytes, off, size, digest in entries:
        buffer.extend(struct.pack("<I", len(path_bytes)))
        buffer.extend(path_bytes)
        buffer.extend(struct.pack("<QQ", off, size))
        buffer.extend(digest)
        buffer.extend(struct.pack("<I", 0))
    assert len(buffer) == data_base, (len(buffer), data_base)

    for _, data in files:
        buffer.extend(data)

    out = ROOT / f"{MOD_ID}.pck"
    out.write_bytes(buffer)

    # Self-verify: unpack strictly from the header and check every MD5.
    parsed = out.read_bytes()
    count = struct.unpack_from("<I", parsed, 0x60)[0]
    assert count == len(entries), (count, len(entries))
    pos = 0x64
    for path_bytes, _, _, _ in entries:
        n = struct.unpack_from("<I", parsed, pos)[0]
        pos += 4
        assert parsed[pos:pos + n] == path_bytes
        pos += n
        off, size = struct.unpack_from("<QQ", parsed, pos)
        pos += 16
        digest = parsed[pos:pos + 16]
        pos += 16
        pos += 4
        assert hashlib.md5(parsed[data_base + off:data_base + off + size]).digest() == digest
    print(f"+ packed {out.name} ({len(buffer)} bytes, {count} entries, MD5 verified)", flush=True)
    return out


def install(dll: Path, pck: Path) -> Path:
    target = GAME_DIR / "mods" / MOD_ID
    target.mkdir(parents=True, exist_ok=True)
    shutil.copy2(dll, target / f"{MOD_ID}.dll")
    shutil.copy2(pck, target / f"{MOD_ID}.pck")
    shutil.copy2(ROOT / f"{MOD_ID}.json", target / f"{MOD_ID}.json")
    print(f"+ installed to {target}", flush=True)
    return target


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--no-install", action="store_true")
    args = parser.parse_args()

    try:
        dotnet = find_dotnet()
        compiler, ref_dir = ensure_toolchain()
        dll = build_dll(dotnet, compiler, ref_dir)
        files = generate_localization_files()
        pck = pack_pck(files)
        if not args.no_install:
            install(dll, pck)
    except (FileNotFoundError, RuntimeError, subprocess.CalledProcessError, AssertionError) as ex:
        print(f"Build failed: {ex}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
