# 君王矿石回调（Regalite Revert）

简体中文 | [English](README.md)

《杀戮尖塔 2》独立 Mod，将储君专属遗物「君王矿石」在 v0.110.0 被重做（v0.111.1 合入正式版）的效果回调。

| 版本 | 效果 |
| --- | --- |
| 原版（v0.110.0 起） | 每回合你第一次生成一张牌时，获得 **4 点格挡** |
| 安装本 Mod 后 | **每当你生成一张牌时**，获得 **2 点格挡** |

敌人施加的状态牌（生成者不是玩家）依然不会触发格挡，保留了 v0.104.0 / v0.107.1 的修复。`{Block}` 变量同步回调为 **2**，因此遗物描述在全部 **17 种游戏语言**中自动更新（简体中文：「每当你生成一张牌时，获得2点格挡。」；English: "Whenever you create a card, gain 2 Block."）。

无框架依赖，仅引用游戏自带的 `sts2.dll`、`0Harmony.dll` 与 `GodotSharp.dll`。

## 安装

1. 构建（或下载 Release）获得以下三个文件：
   - `RegaliteRevert.dll`
   - `RegaliteRevert.pck`
   - `RegaliteRevert.json`
2. 放入 `<Slay the Spire 2>/mods/RegaliteRevert/` 目录。
3. 在游戏内 Mod 菜单启用 **Regalite Revert**，按提示重启游戏。

也可直接订阅 [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3866651567) 版本。

直接运行 `python build.py` 可完成编译、打包本地化 PCK 并安装到游戏目录；使用 `python build.py --no-install` 可仅构建不安装。

## 从源码构建

环境要求：
- **Slay the Spire 2**（已在 **v0.115.0** 验证），包含 `data_sts2_windows_x86_64/sts2.dll`、`0Harmony.dll`、`GodotSharp.dll`
- **.NET 10** 运行时（`dotnet` 在 PATH 中，或位于 `C:\Program Files\dotnet\dotnet.exe`）
- Python 3.10+

```bash
python build.py --no-install   # 在项目目录生成 DLL + PCK
python build.py                # 并自动安装到游戏 mods 目录
```

首次运行时脚本会自动从 NuGet 下载 Roslyn 编译器与 .NET 10 参考程序集到 `.build_tools/`（已被 git 忽略）。如 Steam 库不在默认路径，可通过环境变量指定游戏目录：

```bash
STS2_GAME_DIR="/path/to/Slay the Spire 2" python build.py
```

同时提供 `RegaliteRevert.csproj`，可用 Visual Studio / MSBuild 构建；必要时传入 `-p:GameDir=<data_sts2 目录路径>`。

## 实现说明

- **Harmony Prefix** 拦截 `MegaCrit.Sts2.Core.Models.Relics.Regalite.AfterCardGeneratedForCombat`，将原版 `UsedThisTurn` 每回合仅触发一次的限制替换为每次生成卡牌都触发；保留 `Flash()` 与 `CreatureCmd.GainBlock(..., fast: true)`，并忽略生成者非遗物拥有者的卡牌（如敌人施加的状态牌）。
- **Harmony Prefix**（`Regalite.get_CanonicalVars`）与 **Postfix**（`RelicModel.get_DynamicVars`）将 `BlockVar` 回调为 `2`（`ValueProp.Unpowered`），使描述中的 `{Block}` 与实际格挡一致；若其他 Mod 修改了 `Block` 变量，补丁会读取其当前值。
- **本地化**：`descriptions.json` 为单一数据源，既嵌入 DLL，也打包进 PCK 的 `RegaliteRevert/localization/<lang>/relics.json`；另有 `LocManager.SetLanguageInternal` Postfix 自愈，防止 PCK 未加载或被其他 Mod 覆盖文案。
- 日志统一带 `[RegaliteRevert]` 前缀，便于排查问题。

## 文件说明

| 文件 | 用途 |
| --- | --- |
| `Plugin.cs` | Mod 入口、Harmony 补丁、每次生成牌获得格挡、本地化自愈 |
| `Descriptions.cs` | 内嵌本地化加载器（含 eng/zhs 回退） |
| `descriptions.json` | 17 种语言的回调后遗物描述 |
| `RegaliteRevert.json` | 游戏 Mod 清单 |
| `build.py` | 编译 DLL、生成 PCK、可选安装 |
| `RegaliteRevert.csproj` | MSBuild 工程文件 |

## 备注

非官方粉丝 Mod，与 MegaCrit Games 无关。请针对自己游玩的游戏版本构建：补丁按方法名定位原版 `Regalite` 方法，若游戏内部 API 变动会在日志中报错。
