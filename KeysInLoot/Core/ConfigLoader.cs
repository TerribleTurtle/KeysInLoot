using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;

namespace KeysInLoot.Core;

public interface IConfigProvider
{
    ResolvedSettings Settings { get; }
    ResolvedSettings StartupSettings { get; }
    string ModDirectory { get; }
    void UpdateSettings(ResolvedSettings nextSettings);
}

/// <summary>
/// Loads, validates, and resolves <c>config.jsonc</c> (<c>configVersion: 4</c>) plus optional
/// <c>config.user.jsonc</c> overrides merged at the JSON DOM layer, writing the embedded default
/// only when <c>config.jsonc</c> is missing, leaving malformed or unsupported files untouched on disk,
/// warning on unrecognized <c>[JsonExtensionData]</c> keys, and supporting atomic runtime settings swaps.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ConfigProvider : IConfigProvider
{
    private ResolvedSettings _settings;

    public ResolvedSettings Settings => Volatile.Read(ref _settings);
    public ResolvedSettings StartupSettings { get; }
    public string ModDirectory { get; }

    public ConfigProvider(ISptLogger<ConfigProvider> logger)
    {
        try
        {
            string? asmDir = System.IO.Path.GetDirectoryName(typeof(ConfigProvider).Assembly.Location);
            ModDirectory = !string.IsNullOrWhiteSpace(asmDir) ? asmDir : AppContext.BaseDirectory;
            _settings = ConfigLoader.Load(ModDirectory, logger);
        }
        catch (Exception ex)
        {
            ModDirectory ??= AppContext.BaseDirectory;
            logger?.Error(
                $"[KeysInLoot] Unhandled error initializing ConfigProvider ({ex.Message}); falling back to default Balanced settings.");
            _settings = ConfigLoader.Resolve(new KeysInLootConfig(), logger);
        }

        StartupSettings = _settings;
    }

    internal ConfigProvider(ResolvedSettings settings, string modDirectory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        StartupSettings = settings;
        ModDirectory = modDirectory;
    }

    public void UpdateSettings(ResolvedSettings nextSettings)
    {
        ArgumentNullException.ThrowIfNull(nextSettings);
        Volatile.Write(ref _settings, nextSettings);
    }
}

public static partial class ConfigLoader
{
    public const string BaseConfigFileName = "config.jsonc";
    public const string UserConfigFileName = "config.user.jsonc";

    public static readonly JsonSerializerOptions JsoncOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = false
    };

    private static readonly JsonDocumentOptions JsoncDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ResolvedSettings Load(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        KeysInLootConfig effectiveConfig = LoadEffectiveRawConfig(modDirectory, logger);
        return Resolve(effectiveConfig, logger);
    }

    public static KeysInLootConfig LoadBaseRawConfig(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        string configPath = System.IO.Path.Combine(modDirectory, BaseConfigFileName);
        string defaultText = ReadEmbeddedDefaultConfig();
        (_, KeysInLootConfig baseConfig) = LoadBaseConfig(configPath, defaultText, logger);
        baseConfig.ConfigVersion ??= BalanceConstants.CurrentConfigVersion;
        return baseConfig;
    }

    public static KeysInLootConfig LoadEffectiveRawConfig(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        string configPath = System.IO.Path.Combine(modDirectory, BaseConfigFileName);
        string userConfigPath = System.IO.Path.Combine(modDirectory, UserConfigFileName);
        string defaultText = ReadEmbeddedDefaultConfig();

        (string baseText, KeysInLootConfig baseConfig) = LoadBaseConfig(configPath, defaultText, logger);
        KeysInLootConfig effectiveConfig = File.Exists(userConfigPath)
            ? TryApplyUserOverrides(baseText, baseConfig, userConfigPath, logger)
            : baseConfig;
        effectiveConfig.ConfigVersion ??= BalanceConstants.CurrentConfigVersion;
        return effectiveConfig;
    }

    internal static JsonObject? TryParseNormalizedUserConfigObject(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        string userConfigPath = System.IO.Path.Combine(modDirectory, UserConfigFileName);
        if (!File.Exists(userConfigPath))
        {
            return null;
        }

        try
        {
            string userText = File.ReadAllText(userConfigPath, Encoding.UTF8);
            if (JsonNode.Parse(userText, nodeOptions: null, JsoncDocumentOptions) is not JsonObject userObj)
            {
                return null;
            }

            if (userObj.TryGetPropertyValue("configVersion", out JsonNode? userVerNode))
            {
                if (userVerNode is not JsonValue verVal
                    || verVal.GetValueKind() != JsonValueKind.Number
                    || !verVal.TryGetValue<int>(out int verInt)
                    || verInt != BalanceConstants.CurrentConfigVersion)
                {
                    logger?.Warning(
                        $"[KeysInLoot] Ignoring incompatible configVersion in existing {UserConfigFileName} when writing fresh v{BalanceConstants.CurrentConfigVersion} overrides.");
                    return null;
                }
            }

            NormalizeLegacyConfigAliases(userObj);
            return userObj;
        }
        catch (Exception ex)
        {
            logger?.Warning($"[KeysInLoot] Could not parse existing {UserConfigFileName} ({ex.Message}); rewriting clean overrides.");
            return null;
        }
    }

    public static string ReadEmbeddedDefaultConfig() =>
        ReadEmbeddedText(BalanceConstants.EmbeddedDefaultConfigResourceName);

    public static string ReadEmbeddedText(string resourceName)
    {
        Assembly asm = typeof(ConfigLoader).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            throw new InvalidOperationException($"Missing embedded resource '{resourceName}' in {asm.FullName}.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static (string BaseText, KeysInLootConfig BaseConfig) LoadBaseConfig(
        string configPath,
        string defaultText,
        ISptLogger<ConfigProvider>? logger)
    {
        if (!File.Exists(configPath))
        {
            TryWriteFileUtf8NoBom(configPath, defaultText, logger);
            return (defaultText, DeserializeDefault(defaultText));
        }

        string existingText;
        try
        {
            existingText = File.ReadAllText(configPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logger?.Error($"[KeysInLoot] Failed reading '{configPath}': {ex.Message}. Falling back to embedded default config.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        KeysInLootConfig? parsed;
        try
        {
            if (JsonNode.Parse(existingText, nodeOptions: null, JsoncDocumentOptions) is not JsonObject baseObj)
            {
                throw new JsonException("Expected a JSON object at config root.");
            }

            NormalizeLegacyConfigAliases(baseObj);
            parsed = baseObj.Deserialize<KeysInLootConfig>(JsoncOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Malformed or invalid config.jsonc ({ex.Message}); leaving file untouched and using default Balanced settings.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        if (parsed == null || parsed.ConfigVersion != BalanceConstants.CurrentConfigVersion)
        {
            string verDesc = parsed?.ConfigVersion?.ToString(CultureInfo.InvariantCulture) ?? "missing";
            logger?.Warning(
                $"[KeysInLoot] Unsupported or missing configVersion ({verDesc}, expected {BalanceConstants.CurrentConfigVersion}) in config.jsonc; leaving file untouched and using default Balanced settings. Delete or rename config.jsonc and restart the server to generate a fresh v{BalanceConstants.CurrentConfigVersion} file.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        return (existingText, parsed);
    }

    private static KeysInLootConfig TryApplyUserOverrides(
        string baseText,
        KeysInLootConfig baseConfig,
        string userConfigPath,
        ISptLogger<ConfigProvider>? logger)
    {
        string userText;
        try
        {
            userText = File.ReadAllText(userConfigPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Failed reading '{userConfigPath}' ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        JsonNode? userNode;
        try
        {
            userNode = JsonNode.Parse(userText, nodeOptions: null, JsoncDocumentOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Malformed or invalid {UserConfigFileName} ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        if (userNode is not JsonObject userObj)
        {
            logger?.Warning(
                $"[KeysInLoot] Invalid root value in {UserConfigFileName} (expected a JSON object); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        if (userObj.TryGetPropertyValue("configVersion", out JsonNode? userVerNode))
        {
            if (userVerNode is not JsonValue verVal
                || verVal.GetValueKind() != JsonValueKind.Number
                || !verVal.TryGetValue<int>(out int verInt)
                || verInt != BalanceConstants.CurrentConfigVersion)
            {
                string verDesc = userVerNode?.ToJsonString() ?? "null";
                logger?.Warning(
                    $"[KeysInLoot] Unsupported or invalid configVersion ({verDesc}, expected {BalanceConstants.CurrentConfigVersion}) in {UserConfigFileName}; leaving files untouched and using {BaseConfigFileName}.");
                return baseConfig;
            }
        }

        if (JsonNode.Parse(baseText, nodeOptions: null, JsoncDocumentOptions) is not JsonObject baseObj)
        {
            return baseConfig;
        }

        NormalizeLegacyConfigAliases(baseObj);
        NormalizeLegacyConfigAliases(userObj);
        MergeJsonObject(baseObj, userObj);

        try
        {
            KeysInLootConfig? merged = baseObj.Deserialize<KeysInLootConfig>(JsoncOptions);
            if (merged == null)
            {
                logger?.Warning(
                    $"[KeysInLoot] Failed deserializing merged {UserConfigFileName}; leaving files untouched and using {BaseConfigFileName}.");
                return baseConfig;
            }

            logger?.Info($"[KeysInLoot] Applied user overrides from {UserConfigFileName}.");
            return merged;
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Invalid setting value or type in {UserConfigFileName} ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }
    }

    private static void NormalizeLegacyConfigAliases(JsonObject root)
    {
        MigrateLegacyProperty(root, "badLuckIncludeJackpotKeys", "badLuckIncludeMarkedAndKeycards");
        MigrateLegacyProperty(root, "exemptJackpotKeysFromDampening", "exemptKeycardsAndLimitedKeys");

        if (root["custom"] is JsonObject customObj)
        {
            MigrateLegacyProperty(customObj, "exemptJackpotKeysFromDampening", "exemptKeycardsAndLimitedKeys");

            if (customObj["levelCurve"] is JsonObject levelCurveObj)
            {
                MigrateLegacyProperty(levelCurveObj, "apexAtMin", "ultraRareAtMin");
            }

            if (customObj["tierRatios"] is JsonObject tierRatiosObj)
            {
                string[] buckets = ["key", "keycard", "safeKey", "safeKeycard"];
                foreach (string bucket in buckets)
                {
                    if (tierRatiosObj[bucket] is JsonObject bucketObj)
                    {
                        MigrateLegacyProperty(bucketObj, "apex", "ultraRare");
                    }
                }
            }
        }
    }

    private static void MigrateLegacyProperty(JsonObject obj, string legacyName, string canonicalName)
    {
        if (!obj.TryGetPropertyValue(legacyName, out JsonNode? legacyValue))
        {
            return;
        }

        obj.Remove(legacyName);
        if (!obj.ContainsKey(canonicalName))
        {
            obj[canonicalName] = legacyValue;
        }
    }

    private static void MergeJsonObject(JsonObject target, JsonObject overlay, bool caseInsensitiveKeys = false)
    {
        HashSet<string>? baseKeys = caseInsensitiveKeys && target.Count > 0
            ? target.Select(static kv => kv.Key).ToHashSet(StringComparer.Ordinal)
            : null;

        foreach (KeyValuePair<string, JsonNode?> kvp in overlay)
        {
            if (kvp.Value is JsonObject overlayChild && target[kvp.Key] is JsonObject targetChild)
            {
                bool childCaseInsensitive = kvp.Key is "mapMultipliers" or "containerMultipliers" or "keyMultipliers" or "customContainerTargets";
                MergeJsonObject(targetChild, overlayChild, childCaseInsensitive);
            }
            else
            {
                if (baseKeys != null)
                {
                    string trimmedOverlayKey = kvp.Key.Trim();
                    List<string>? matches = null;
                    foreach (string bk in baseKeys)
                    {
                        if (string.Equals(bk.Trim(), trimmedOverlayKey, StringComparison.OrdinalIgnoreCase))
                        {
                            matches ??= [];
                            matches.Add(bk);
                        }
                    }

                    if (matches != null)
                    {
                        foreach (string match in matches)
                        {
                            target.Remove(match);
                            baseKeys.Remove(match);
                        }
                    }
                }

                target[kvp.Key] = kvp.Value?.DeepClone();
            }
        }
    }

    private static KeysInLootConfig DeserializeDefault(string defaultText) =>
        JsonSerializer.Deserialize<KeysInLootConfig>(defaultText, JsoncOptions)
        ?? new KeysInLootConfig();

    private static void TryWriteFileUtf8NoBom(string path, string content, ISptLogger<ConfigProvider>? logger)
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            logger?.Warning($"[KeysInLoot] Could not write '{path}': {ex.Message}");
        }
    }
}
