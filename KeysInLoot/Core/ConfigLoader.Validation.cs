using System.Globalization;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;

namespace KeysInLoot.Core;

public static partial class ConfigLoader
{
    private static void LogCustomExtensionKeys(CustomPresetConfig custom, ISptLogger<ConfigProvider>? logger)
    {
        LogUnknownExtensionKeys(custom.ExtensionData, "config.jsonc 'custom' block", logger);
        LogUnknownExtensionKeys(custom.LevelCurve?.ExtensionData, "config.jsonc 'custom.levelCurve'", logger);
        LogUnknownExtensionKeys(custom.TargetKeysPer100Containers?.ExtensionData, "config.jsonc 'custom.targetKeysPer100Containers'", logger);
        LogItemCountExtensionKeys(custom.JacketsItemCounts, "config.jsonc 'custom.jacketsItemCounts'", logger);
        LogItemCountExtensionKeys(custom.DuffleBagsItemCounts, "config.jsonc 'custom.duffleBagsItemCounts'", logger);
        LogItemCountExtensionKeys(custom.DeadScavsItemCounts, "config.jsonc 'custom.deadScavsItemCounts'", logger);
        if (custom.TierRatios != null)
        {
            LogUnknownExtensionKeys(custom.TierRatios.ExtensionData, "config.jsonc 'custom.tierRatios'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.Key?.ExtensionData, "config.jsonc 'custom.tierRatios.key'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.Keycard?.ExtensionData, "config.jsonc 'custom.tierRatios.keycard'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.SafeKey?.ExtensionData, "config.jsonc 'custom.tierRatios.safeKey'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.SafeKeycard?.ExtensionData, "config.jsonc 'custom.tierRatios.safeKeycard'", logger);
        }
    }

    private static void LogItemCountExtensionKeys(
        List<ItemCountWeight>? list,
        string scopeLabel,
        ISptLogger<ConfigProvider>? logger)
    {
        if (list is not { Count: > 0 } || logger == null)
        {
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            LogUnknownExtensionKeys(list[i]?.ExtensionData, $"{scopeLabel}[{i}]", logger);
        }
    }

    private static void LogUnknownExtensionKeys(
        Dictionary<string, JsonElement>? extensionData,
        string scopeLabel,
        ISptLogger<ConfigProvider>? logger)
    {
        if (extensionData is not { Count: > 0 } || logger == null)
        {
            return;
        }

        string keysJoined = string.Join(", ", extensionData.Keys.OrderBy(k => k, StringComparer.Ordinal));
        logger.Warning($"[KeysInLoot] Unrecognized setting(s) in {scopeLabel}: [{keysJoined}]. Check spelling against schemas/config.schema.json.");
    }

    private static PresetName ParsePreset(string? rawPreset, ISptLogger<ConfigProvider>? logger)
    {
        string trimmed = rawPreset?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, nameof(PresetName.Hardcore), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Hardcore;
        }

        if (string.Equals(trimmed, nameof(PresetName.Balanced), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Balanced;
        }

        if (string.Equals(trimmed, nameof(PresetName.Casual), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Casual;
        }

        if (string.Equals(trimmed, nameof(PresetName.Maniac), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Maniac;
        }

        if (string.Equals(trimmed, nameof(PresetName.Custom), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Custom;
        }

        logger?.Warning($"[KeysInLoot] Unknown preset '{rawPreset}' in config.jsonc; falling back to 'Balanced'.");
        return PresetName.Balanced;
    }

    private static List<ItemCountWeight>? SanitizeItemCounts(List<ItemCountWeight>? rawList)
    {
        if (rawList is not { Count: > 0 })
        {
            return null;
        }

        var valid = new List<ItemCountWeight>(rawList.Count);
        double probSum = 0.0;
        foreach (var entry in rawList)
        {
            if (entry == null
                || float.IsNaN(entry.RelativeProbability)
                || float.IsInfinity(entry.RelativeProbability)
                || entry.RelativeProbability < 0f)
            {
                continue;
            }

            int count = Math.Max(0, entry.Count);
            valid.Add(new ItemCountWeight(count, entry.RelativeProbability));
            probSum += entry.RelativeProbability;
        }

        return (valid.Count > 0 && probSum > 0.0) ? valid : null;
    }

    private static bool TryParseContainerFamily(string? key, out ContainerFamily family)
    {
        switch (key?.Trim().ToLowerInvariant())
        {
            case "jacket":
            case "jackets":
                family = ContainerFamily.Jacket;
                return true;
            case "dufflebag":
            case "dufflebags":
            case "duffle":
                family = ContainerFamily.DuffleBag;
                return true;
            case "deadscav":
            case "deadscavs":
                family = ContainerFamily.DeadScav;
                return true;
            case "filingcabinetdrawer":
            case "filingcabinet":
            case "drawer":
            case "drawers":
                family = ContainerFamily.FilingCabinetDrawer;
                return true;
            case "safe":
            case "safes":
                family = ContainerFamily.Safe;
                return true;
            default:
                family = ContainerFamily.Custom;
                return false;
        }
    }

    private static void LogCustomSection3Overrides(
        KeysInLootConfig raw,
        ISptLogger<ConfigProvider>? logger)
    {
        if (logger == null)
        {
            return;
        }

        var overrides = new List<string>(11);
        if (raw.EnableLevelScaling.HasValue) overrides.Add("enableLevelScaling");
        if (raw.EnableHomeMapBoost.HasValue) overrides.Add("enableHomeMapBoost");
        if (raw.HomeMapBoostMultiplier.HasValue) overrides.Add("homeMapBoostMultiplier");
        if (raw.EnableOwnedKeyDampening.HasValue) overrides.Add("enableOwnedKeyDampening");
        if (raw.OwnedKeyMultiplier.HasValue) overrides.Add("ownedKeyMultiplier");
        if (raw.ExemptKeycardsAndLimitedKeys.HasValue) overrides.Add("exemptKeycardsAndLimitedKeys");
        if (raw.EnableQuestKeyBoost.HasValue) overrides.Add("enableQuestKeyBoost");
        if (raw.QuestKeyBoostMultiplier.HasValue) overrides.Add("questKeyBoostMultiplier");
        if (raw.EnableLooseKeyBoost.HasValue) overrides.Add("enableLooseKeyBoost");
        if (raw.LooseKeyMultiplier.HasValue) overrides.Add("looseKeyMultiplier");
        if (raw.MaxLooseKeyProbability.HasValue) overrides.Add("maxLooseKeyProbability");

        if (overrides.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Preset is 'Custom', but top-level Section 3 setting(s) [{string.Join(", ", overrides)}] are non-null and override matching 'custom.*' values. Set them to null in Section 3 to use your 'custom' block values.");
        }
    }

    private static int ClampInt(
        int value,
        int min,
        int max,
        string fieldName,
        ISptLogger<ConfigProvider>? logger)
    {
        int clamped = Math.Clamp(value, min, max);
        if (clamped != value)
        {
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({value.ToString(CultureInfo.InvariantCulture)}) in config.jsonc is outside [{min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)}] and was clamped to {clamped.ToString(CultureInfo.InvariantCulture)}.");
        }

        return clamped;
    }

    private static double SanitizeNonNegative(
        double value,
        double fallback,
        string fieldName,
        ISptLogger<ConfigProvider>? logger) =>
        SanitizeFinite(value, fallback, min: 0.0, fieldName: fieldName, logger: logger);

    private static double SanitizeFinite(
        double value,
        double fallback,
        double min,
        string fieldName,
        ISptLogger<ConfigProvider>? logger)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            double resolved = Math.Max(min, fallback);
            logger?.Warning(
                $"[KeysInLoot] Invalid non-finite value for '{fieldName}' in config.jsonc; using {FormatConfigNumber(resolved)}.");
            return resolved;
        }

        if (value < min)
        {
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({FormatConfigNumber(value)}) in config.jsonc is below minimum {FormatConfigNumber(min)} and was clamped to {FormatConfigNumber(min)}.");
            return min;
        }

        return value;
    }

    private static double SanitizeRange(
        double value,
        double fallback,
        double min,
        double max,
        string fieldName,
        ISptLogger<ConfigProvider>? logger,
        string? decimalPercentHint = null)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            double resolved = Math.Clamp(fallback, min, max);
            logger?.Warning(
                $"[KeysInLoot] Invalid non-finite value for '{fieldName}' in config.jsonc; using {FormatConfigNumber(resolved)}.");
            return resolved;
        }

        if (value < min || value > max)
        {
            double clamped = Math.Clamp(value, min, max);
            string hintSuffix = decimalPercentHint != null && value > BalanceConstants.NeutralMultiplier
                ? $" ({decimalPercentHint})"
                : string.Empty;
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({FormatConfigNumber(value)}) in config.jsonc is outside [{FormatConfigNumber(min)}..{FormatConfigNumber(max)}] and was clamped to {FormatConfigNumber(clamped)}{hintSuffix}.");
            return clamped;
        }

        return value;
    }

    private static string FormatConfigNumber(double value) =>
        value.ToString("0.0###", CultureInfo.InvariantCulture);
}
