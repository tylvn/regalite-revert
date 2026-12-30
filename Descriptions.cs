using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;

namespace RegaliteRevert;

/// <summary>
/// Single source of truth for the reverted Regalite localization.
/// The JSON is embedded in the DLL and also packed into the PCK as
/// RegaliteRevert/localization/&lt;lang&gt;/relics.json.
/// </summary>
internal static class Descriptions
{
	public const string LocTableName = "relics";
	public const string DescriptionKey = "REGALITE.description";

	private static readonly Dictionary<string, Dictionary<string, string>> _byLanguage = Load();

	public static bool TryGet(string language, out Dictionary<string, string> entries)
	{
		return _byLanguage.TryGetValue(language, out entries!);
	}

	private static Dictionary<string, Dictionary<string, string>> Load()
	{
		Dictionary<string, Dictionary<string, string>> fallback = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
		{
			["eng"] = new Dictionary<string, string>(StringComparer.Ordinal)
			{
				[DescriptionKey] = "Whenever you create a card, gain [blue]{Block}[/blue] [gold]Block[/gold]."
			},
			["zhs"] = new Dictionary<string, string>(StringComparer.Ordinal)
			{
				[DescriptionKey] = "每当你生成一张牌时，获得[blue]{Block}[/blue]点[gold]格挡[/gold]。"
			}
		};

		try
		{
			using Stream? stream = typeof(Descriptions).Assembly.GetManifestResourceStream("RegaliteRevert.descriptions.json");
			if (stream == null)
			{
				Log.Warn("[RegaliteRevert] Embedded descriptions.json missing; using eng/zhs fallback only.", 2);
				return fallback;
			}

			using JsonDocument doc = JsonDocument.Parse(stream);
			Dictionary<string, Dictionary<string, string>> result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			foreach (JsonProperty languageProp in doc.RootElement.EnumerateObject())
			{
				Dictionary<string, string> entries = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (JsonProperty entry in languageProp.Value.EnumerateObject())
				{
					entries[entry.Name] = entry.Value.GetString() ?? string.Empty;
				}
				result[languageProp.Name] = entries;
			}
			Log.Info($"[RegaliteRevert] Loaded reverted descriptions for {result.Count} languages.", 2);
			return result;
		}
		catch (Exception ex)
		{
			Log.Warn($"[RegaliteRevert] Could not load embedded descriptions: {ex.GetType().Name}: {ex.Message}; using eng/zhs fallback.", 2);
			return fallback;
		}
	}
}
