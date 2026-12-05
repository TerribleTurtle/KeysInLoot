using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public interface IBadLuckStateStore
{
    int GetDryRaids(MongoId sessionId, MongoId keyId);
    FrozenDictionary<MongoId, int> GetDryRaidsSnapshot(MongoId sessionId);
    void ApplyRaidOutcome(
        MongoId sessionId,
        IReadOnlySet<MongoId> incrementKeyIds,
        IReadOnlySet<MongoId> resetKeyIds,
        Func<MongoId, bool>? shouldKeepTrackedKey = null);
    void ReconcilePreRaid(MongoId sessionId, Func<MongoId, bool> shouldKeepKey);
}

/// <summary>
/// Lazy, thread-safe, atomically persisted store (<c>state/bad_luck_state.json</c>) tracking per-profile dry-raid
/// counts for active quest keys under opt-in Bad-Luck Protection. Performs zero disk I/O until accessed while enabled,
/// writes via same-directory <see cref="Guid"/> temporary files + <c>File.Move(..., overwrite: true)</c>, and catches
/// and logs all I/O failures so the SPT server loop never crashes.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class BadLuckStateStore : IBadLuckStateStore
{
    private const int CurrentStateSchemaVersion = 1;
    private const string StateFileName = "bad_luck_state.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _stateDirectory;
    private readonly string _stateFilePath;
    private readonly ISptLogger<BadLuckStateStore> _logger;
    private readonly Lock _sync = new();

    private Dictionary<MongoId, Dictionary<MongoId, int>>? _profiles;
    private bool _loaded;

    public BadLuckStateStore(
        IConfigProvider configProvider,
        ISptLogger<BadLuckStateStore> logger)
        : this(System.IO.Path.Combine(configProvider.ModDirectory, "state"), logger)
    {
    }

    internal BadLuckStateStore(
        string stateDirectory,
        ISptLogger<BadLuckStateStore> logger)
    {
        _stateDirectory = stateDirectory;
        _stateFilePath = System.IO.Path.Combine(stateDirectory, StateFileName);
        _logger = logger;
    }

    public int GetDryRaids(MongoId sessionId, MongoId keyId)
    {
        lock (_sync)
        {
            Dictionary<MongoId, Dictionary<MongoId, int>> profiles = EnsureLoadedUnsafe();
            return profiles.TryGetValue(sessionId, out Dictionary<MongoId, int>? keyCounts)
                   && keyCounts.TryGetValue(keyId, out int count)
                   && count > 0
                ? count
                : 0;
        }
    }

    public FrozenDictionary<MongoId, int> GetDryRaidsSnapshot(MongoId sessionId)
    {
        lock (_sync)
        {
            Dictionary<MongoId, Dictionary<MongoId, int>> profiles = EnsureLoadedUnsafe();
            if (!profiles.TryGetValue(sessionId, out Dictionary<MongoId, int>? keyCounts) || keyCounts.Count == 0)
            {
                return FrozenDictionary<MongoId, int>.Empty;
            }

            return keyCounts.ToFrozenDictionary();
        }
    }

    public void ApplyRaidOutcome(
        MongoId sessionId,
        IReadOnlySet<MongoId> incrementKeyIds,
        IReadOnlySet<MongoId> resetKeyIds,
        Func<MongoId, bool>? shouldKeepTrackedKey = null)
    {
        lock (_sync)
        {
            Dictionary<MongoId, Dictionary<MongoId, int>> profiles = EnsureLoadedUnsafe();
            bool hasExisting = profiles.TryGetValue(sessionId, out Dictionary<MongoId, int>? keyCounts);
            bool changed = false;

            if (hasExisting && keyCounts != null)
            {
                foreach (MongoId resetId in resetKeyIds)
                {
                    if (keyCounts.Remove(resetId))
                    {
                        changed = true;
                    }
                }

                if (shouldKeepTrackedKey != null && keyCounts.Count > 0)
                {
                    List<MongoId>? stale = null;
                    foreach (MongoId trackedId in keyCounts.Keys)
                    {
                        if (!incrementKeyIds.Contains(trackedId) && !shouldKeepTrackedKey(trackedId))
                        {
                            stale ??= [];
                            stale.Add(trackedId);
                        }
                    }

                    if (stale != null)
                    {
                        foreach (MongoId staleId in stale)
                        {
                            if (keyCounts.Remove(staleId))
                            {
                                changed = true;
                            }
                        }
                    }
                }
            }

            foreach (MongoId incId in incrementKeyIds)
            {
                if (resetKeyIds.Contains(incId))
                {
                    continue;
                }

                if (keyCounts == null)
                {
                    keyCounts = [];
                    profiles[sessionId] = keyCounts;
                }

                int next = keyCounts.GetValueOrDefault(incId, 0) + 1;
                keyCounts[incId] = next;
                changed = true;
            }

            if (keyCounts is { Count: 0 })
            {
                profiles.Remove(sessionId);
            }

            if (changed)
            {
                SaveUnsafe(profiles);
            }
        }
    }

    public void ReconcilePreRaid(MongoId sessionId, Func<MongoId, bool> shouldKeepKey)
    {
        lock (_sync)
        {
            Dictionary<MongoId, Dictionary<MongoId, int>> profiles = EnsureLoadedUnsafe();
            if (!profiles.TryGetValue(sessionId, out Dictionary<MongoId, int>? keyCounts) || keyCounts.Count == 0)
            {
                return;
            }

            List<MongoId>? toRemove = null;
            foreach (MongoId keyId in keyCounts.Keys)
            {
                if (!shouldKeepKey(keyId))
                {
                    toRemove ??= [];
                    toRemove.Add(keyId);
                }
            }

            if (toRemove == null)
            {
                return;
            }

            foreach (MongoId removeId in toRemove)
            {
                keyCounts.Remove(removeId);
            }

            if (keyCounts.Count == 0)
            {
                profiles.Remove(sessionId);
            }

            SaveUnsafe(profiles);
        }
    }

    private Dictionary<MongoId, Dictionary<MongoId, int>> EnsureLoadedUnsafe()
    {
        if (_loaded && _profiles != null)
        {
            return _profiles;
        }

        _loaded = true;
        var loaded = new Dictionary<MongoId, Dictionary<MongoId, int>>();
        if (!File.Exists(_stateFilePath))
        {
            _profiles = loaded;
            return loaded;
        }

        try
        {
            string raw = File.ReadAllText(_stateFilePath, Encoding.UTF8);
            StateFileDto? dto = JsonSerializer.Deserialize<StateFileDto>(raw);
            if (dto == null)
            {
                string? backupPath = TryBackupUnreadableStateFileUnsafe();
                string backupNote = backupPath != null ? $" Backed up to '{backupPath}'." : string.Empty;
                _logger.Warning(
                    $"[KeysInLoot] Bad-Luck Protection state file '{_stateFilePath}' was empty or null; starting with clean dry-raid counters.{backupNote}");
            }
            else if (dto.SchemaVersion != CurrentStateSchemaVersion)
            {
                string? backupPath = TryBackupUnreadableStateFileUnsafe();
                string backupNote = backupPath != null ? $" Backed up to '{backupPath}'." : string.Empty;
                _logger.Warning(
                    $"[KeysInLoot] Unsupported Bad-Luck Protection state schemaVersion {dto.SchemaVersion} (expected {CurrentStateSchemaVersion}) in '{_stateFilePath}'; starting with clean dry-raid counters.{backupNote}");
            }
            else if (dto.Profiles != null)
            {
                foreach (var (rawProfileId, keyMap) in dto.Profiles)
                {
                    if (keyMap == null || !TemplateTraversal.TryParseMongoId(rawProfileId, out MongoId profileId))
                    {
                        continue;
                    }

                    Dictionary<MongoId, int>? parsedKeys = null;
                    foreach (var (rawKeyId, dryRaids) in keyMap)
                    {
                        if (dryRaids > 0 && TemplateTraversal.TryParseMongoId(rawKeyId, out MongoId keyId))
                        {
                            parsedKeys ??= [];
                            parsedKeys[keyId] = dryRaids;
                        }
                    }

                    if (parsedKeys is { Count: > 0 })
                    {
                        loaded[profileId] = parsedKeys;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            string? backupPath = TryBackupUnreadableStateFileUnsafe();
            string backupNote = backupPath != null ? $" Backed up to '{backupPath}'." : string.Empty;
            _logger.Warning(
                $"[KeysInLoot] Could not load Bad-Luck Protection state from '{_stateFilePath}' ({ex.Message}); starting with clean dry-raid counters.{backupNote}");
        }

        _profiles = loaded;
        return loaded;
    }

    private string? TryBackupUnreadableStateFileUnsafe()
    {
        string backupPath = _stateFilePath + ".bak";
        try
        {
            if (File.Exists(_stateFilePath))
            {
                File.Move(_stateFilePath, backupPath, overwrite: true);
                return backupPath;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"[KeysInLoot] Could not back up unreadable Bad-Luck Protection state file '{_stateFilePath}' to '{backupPath}': {ex.Message}");
        }

        return null;
    }

    private void SaveUnsafe(Dictionary<MongoId, Dictionary<MongoId, int>> profiles)
    {
        string? tmpPath = null;
        try
        {
            Directory.CreateDirectory(_stateDirectory);
            var dto = new StateFileDto
            {
                SchemaVersion = CurrentStateSchemaVersion,
                Profiles = new Dictionary<string, Dictionary<string, int>>(profiles.Count, StringComparer.Ordinal)
            };

            foreach (var (profileId, keyMap) in profiles.OrderBy(static kv => kv.Key.ToString(), StringComparer.Ordinal))
            {
                if (keyMap.Count == 0)
                {
                    continue;
                }

                var serializedKeys = new Dictionary<string, int>(keyMap.Count, StringComparer.Ordinal);
                foreach (var (keyId, count) in keyMap.OrderBy(static kv => kv.Key.ToString(), StringComparer.Ordinal))
                {
                    if (count > 0)
                    {
                        serializedKeys[keyId.ToString()] = count;
                    }
                }

                if (serializedKeys.Count > 0)
                {
                    dto.Profiles[profileId.ToString()] = serializedKeys;
                }
            }

            string json = JsonSerializer.Serialize(dto, SerializerOptions);
            tmpPath = System.IO.Path.Combine(_stateDirectory, $"bad_luck_state.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmpPath, _stateFilePath, overwrite: true);
            tmpPath = null;
        }
        catch (Exception ex)
        {
            _logger.Warning($"[KeysInLoot] Failed saving Bad-Luck Protection state to '{_stateFilePath}': {ex.Message}");
        }
        finally
        {
            if (tmpPath != null)
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warning(
                        $"[KeysInLoot] Failed cleaning up temporary Bad-Luck Protection state file '{tmpPath}': {ex.Message}");
                }
            }
        }
    }

    private sealed class StateFileDto
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = CurrentStateSchemaVersion;

        [JsonPropertyName("profiles")]
        public Dictionary<string, Dictionary<string, int>>? Profiles { get; set; }
    }
}
