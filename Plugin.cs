using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

namespace RegaliteRevert;

/// <summary>
/// Reverts the v0.110.0 rework (merged into main in v0.111.1) of the Regent-exclusive
/// rare relic Regalite (君王矿石):
///
///   Vanilla (v0.110.0+): "The first time you create a card each turn, gain 4 Block."
///   Reverted:            "Whenever you create a card, gain 2 Block."
///
/// Standalone: only depends on sts2.dll and the game's bundled 0Harmony.dll.
/// </summary>
[ModInitializer("Initialize")]
public static class ModEntry
{
	public const string ModId = "RegaliteRevert";
	public const decimal BlockAmount = 2m;

	private static readonly HashSet<string> VerifiedLanguages = new HashSet<string>(StringComparer.Ordinal);
	private static readonly HashSet<string> HealedLanguages = new HashSet<string>(StringComparer.Ordinal);
	private static Type? _regaliteType;

	public static void Initialize()
	{
		Harmony harmony = new Harmony(ModId);
		List<string> active = new List<string>();
		List<string> failed = new List<string>();

		Apply("CardGenerationRevert", delegate
		{
			_regaliteType = FindRegaliteType();
			if (_regaliteType == null)
			{
				throw new TypeLoadException("Regalite (RelicModel) was not found in sts2.dll");
			}

			MethodInfo? afterGenerated = _regaliteType.GetMethod(
				"AfterCardGeneratedForCombat",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (afterGenerated == null)
			{
				throw new MissingMethodException("Regalite.AfterCardGeneratedForCombat was not found");
			}

			harmony.Patch(afterGenerated,
				new HarmonyMethod(typeof(ModEntry), nameof(AfterCardGeneratedForCombatPrefix)),
				null);
			Log.Info($"[RegaliteRevert] Patched {_regaliteType.FullName}.AfterCardGeneratedForCombat: every player-created card -> {BlockAmount} Block.", 2);
		}, active, failed);

		Apply("BlockVarRevert", delegate
		{
			MethodInfo? canonicalVars = _regaliteType?.GetMethod(
				"get_CanonicalVars",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				?? FindRegaliteCanonicalVarsGetter();
			if (canonicalVars == null)
			{
				throw new MissingMethodException("Regalite.get_CanonicalVars was not found");
			}

			harmony.Patch(canonicalVars,
				new HarmonyMethod(typeof(ModEntry), nameof(CanonicalVarsPrefix)),
				null);

			MethodInfo? dynamicVars = typeof(RelicModel).GetMethod(
				"get_DynamicVars",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (dynamicVars == null)
			{
				throw new MissingMethodException("RelicModel.get_DynamicVars was not found");
			}

			harmony.Patch(dynamicVars,
				null,
				new HarmonyMethod(typeof(ModEntry), nameof(DynamicVarsPostfix)));
			Log.Info($"[RegaliteRevert] Patched Regalite CanonicalVars / DynamicVars: Block = {BlockAmount}.", 2);
		}, active, failed);

		Apply("LocalizationSelfHeal", delegate
		{
			MethodInfo? setLanguage = typeof(LocManager).GetMethod("SetLanguageInternal", BindingFlags.Instance | BindingFlags.NonPublic);
			if (setLanguage == null)
			{
				throw new MissingMethodException("LocManager.SetLanguageInternal was not found");
			}

			harmony.Patch(setLanguage,
				null,
				new HarmonyMethod(typeof(ModEntry), nameof(SetLanguageInternalPostfix)));
		}, active, failed);

		if (failed.Count == 0)
		{
			Log.Info($"[RegaliteRevert] Active: {active.Count}/3 layers installed ({string.Join(", ", active)}).", 2);
		}
		else
		{
			Log.Error($"[RegaliteRevert] Partially active: {active.Count}/3 layers installed ({string.Join(", ", active)}); failed: {string.Join(", ", failed)}.", 2);
		}
	}

	private static void Apply(string name, Action install, List<string> active, List<string> failed)
	{
		try
		{
			install();
			active.Add(name);
		}
		catch (Exception ex)
		{
			failed.Add(name);
			Log.Error($"[RegaliteRevert] Could not install '{name}': {ex.GetType().Name}: {ex.Message}", 2);
		}
	}

	private static Type? FindRegaliteType()
	{
		Assembly assembly = typeof(RelicModel).Assembly;
		Type? direct = assembly.GetType("MegaCrit.Sts2.Core.Models.Relics.Regalite", throwOnError: false);
		if (direct != null && typeof(RelicModel).IsAssignableFrom(direct))
		{
			return direct;
		}

		try
		{
			return assembly.GetTypes().FirstOrDefault(t => t.Name == "Regalite" && typeof(RelicModel).IsAssignableFrom(t));
		}
		catch (ReflectionTypeLoadException ex)
		{
			return ex.Types.Where(t => t != null).FirstOrDefault(t => t!.Name == "Regalite" && typeof(RelicModel).IsAssignableFrom(t));
		}
	}

	private static MethodInfo? FindRegaliteCanonicalVarsGetter()
	{
		Assembly assembly = typeof(RelicModel).Assembly;
		Type[] types;
		try
		{
			types = assembly.GetTypes();
		}
		catch (ReflectionTypeLoadException ex)
		{
			types = ex.Types.Where(t => t != null).ToArray()!;
		}

		return types
			.Where(t => t != null && t.Name == "Regalite" && typeof(RelicModel).IsAssignableFrom(t))
			.Select(t => AccessTools.Method(t, "get_CanonicalVars"))
			.FirstOrDefault(m => m != null);
	}

	private static bool IsRegalite(RelicModel relic)
	{
		return _regaliteType != null && _regaliteType.IsInstanceOfType(relic);
	}

	/// <summary>
	/// Replaces the vanilla "first card each turn" guard with a per-card trigger.
	/// Enemy-applied status cards (creator is null or not the relic owner) are ignored,
	/// matching the pre-v0.110.0 fix that excluded enemy-inflicted status cards.
	/// </summary>
	private static bool AfterCardGeneratedForCombatPrefix(object __instance, Player? creator, ref Task __result)
	{
		if (__instance is not RelicModel relic || !IsRegalite(relic))
		{
			return true;
		}

		if (creator == null || creator != relic.Owner)
		{
			__result = Task.CompletedTask;
			return false;
		}

		__result = GainBlockForGeneratedCard(relic);
		return false;
	}

	private static async Task GainBlockForGeneratedCard(RelicModel relic)
	{
		try
		{
			relic.Flash();
			await CreatureCmd.GainBlock(relic.Owner.Creature, GetBlockVar(relic), null, fast: true);
		}
		catch (Exception ex)
		{
			Log.Error($"[RegaliteRevert] Failed to grant Block: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", 2);
		}
	}

	private static BlockVar GetBlockVar(RelicModel relic)
	{
		try
		{
			if (relic.DynamicVars.TryGetValue(BlockVar.defaultName, out DynamicVar? var) && var is BlockVar blockVar && blockVar.BaseValue > 0m)
			{
				return blockVar;
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[RegaliteRevert] Could not read DynamicVar 'Block': {ex.Message}; using {BlockAmount}.", 2);
		}
		return new BlockVar(BlockAmount, ValueProp.Unpowered);
	}

	/// <summary>
	/// Restores the canonical Block variable to 2 so both gameplay and the {Block}
	/// token in all 17 localized descriptions display 2 instead of 4.
	/// </summary>
	private static bool CanonicalVarsPrefix(ref IEnumerable<DynamicVar> __result)
	{
		__result = new DynamicVar[] { new BlockVar(BlockAmount, ValueProp.Unpowered) };
		return false;
	}

	/// <summary>
	/// Guard for Regalite instances whose DynamicVars were constructed before the
	/// CanonicalVars patch took effect (e.g. cached canonical models).
	/// </summary>
	private static void DynamicVarsPostfix(object __instance, DynamicVarSet __result)
	{
		if (__instance is not RelicModel relic || !IsRegalite(relic))
		{
			return;
		}

		if (__result.TryGetValue(BlockVar.defaultName, out DynamicVar? var) && var != null && var.BaseValue != BlockAmount)
		{
			var.BaseValue = BlockAmount;
		}
	}

	private static void SetLanguageInternalPostfix(object[]? __args)
	{
		if (__args == null)
		{
			return;
		}

		string? language = null;
		Dictionary<string, LocTable>? tables = null;
		foreach (object? arg in __args)
		{
			if (arg is string lang)
			{
				language = lang;
			}
			else if (arg is Dictionary<string, LocTable> locTables)
			{
				tables = locTables;
			}
		}

		if (language == null || tables == null)
		{
			return;
		}

		if (EnforceDescriptions(tables, language, out string changed))
		{
			if (HealedLanguages.Add(language))
			{
				Log.Warn($"[RegaliteRevert] Localization self-heal for '{language}': {changed}", 2);
			}
		}
		else if (VerifiedLanguages.Add(language) &&
			tables.TryGetValue(Descriptions.LocTableName, out LocTable? relics) &&
			relics != null &&
			relics.HasEntry(Descriptions.DescriptionKey))
		{
			Log.Info($"[RegaliteRevert] Localization verified for '{language}': whenever-create-a-card text is active.", 2);
		}
	}

	internal static bool EnforceDescriptions(Dictionary<string, LocTable> tables, string language, out string changed)
	{
		changed = string.Empty;
		if (!tables.TryGetValue(Descriptions.LocTableName, out LocTable? relics) || relics == null)
		{
			return false;
		}

		if (!Descriptions.TryGet(language, out Dictionary<string, string> entries))
		{
			return false;
		}

		List<string> diffs = new List<string>();
		try
		{
			foreach (KeyValuePair<string, string> entry in entries)
			{
				string before = relics.HasEntry(entry.Key) ? relics.GetRawText(entry.Key) : "<missing>";
				if (before == entry.Value)
				{
					continue;
				}

				relics.MergeWith(new Dictionary<string, string> { [entry.Key] = entry.Value });
				diffs.Add($"{entry.Key}: '{before}' -> '{entry.Value}'");
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[RegaliteRevert] Localization check skipped for '{language}': {ex.Message}", 2);
			return false;
		}

		if (diffs.Count > 0)
		{
			changed = string.Join("; ", diffs);
			return true;
		}
		return false;
	}
}
