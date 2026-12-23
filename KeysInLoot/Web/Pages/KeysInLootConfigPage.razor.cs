using System.Globalization;
using KeysInLoot.Core;
using KeysInLoot.Web.Shell;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Web.Pages;

public partial class KeysInLootConfigPage : ComponentBase
{
    private sealed record PresetOption(string Key, string Label, string Summary, bool ChangesContainerGrid);

    private static readonly IReadOnlyList<PresetOption> PresetOptions =
    [
        new(
            nameof(PresetName.Hardcore),
            "Hardcore",
            "~10/100 Jackets · 2x rarer top keys · 2.2x home map · owned dupes kept (No-Flea friendly).",
            ChangesContainerGrid: false),
        new(
            nameof(PresetName.Balanced),
            "Balanced (Default)",
            "~15/100 Jackets (17.5 Customs) · 35% anti-dupe · 3x active quest boost · 4x world spawns.",
            ChangesContainerGrid: false),
        new(
            nameof(PresetName.Casual),
            "Casual",
            "~28/100 Jackets (2-item rolls) · 55% anti-dupe · 4x quest boost · 8x world spawns.",
            ChangesContainerGrid: true),
        new(
            nameof(PresetName.Maniac),
            "Maniac",
            "~118/100 Jackets on 3x3 grids · high rare/keycard odds from Level 1 · classic 1.7.0 tribute.",
            ChangesContainerGrid: true),
        new(
            nameof(PresetName.Custom),
            "Custom",
            "Full manual control via Section 5 (custom) in config.user.jsonc or SIC /configs.",
            ChangesContainerGrid: true)
    ];

    [Inject] private KeysInLootConfigService ConfigService { get; set; } = default!;
    [Inject] private IKeyCatalog KeyCatalog { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;

    private KeysInLootConfig _draft = new();
    private IReadOnlyList<KeyDescriptor> _catalogKeys = [];
    private bool _loadedHydratedCatalog;
    private HashSet<string> _excludedKeySet = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double> _keyMultiplierMap = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double> _mapMultiplierMap = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double> _baseMapMultiplierMap = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double> _containerMultiplierMap = new(StringComparer.Ordinal);
    private bool _isDirty;
    private bool _isBusy;
    private bool _isConfirmingReset;
    private bool _hasUserOverrideFile;
    private bool _hasRuntimeDiskDivergence;

    protected override void OnInitialized()
    {
        RefreshCatalogSnapshot();
        LoadFromService();
    }

    protected override void OnParametersSet()
    {
        if (!_loadedHydratedCatalog && KeyCatalog.IsHydrated)
        {
            RefreshCatalogSnapshot();
        }
    }

    private void RefreshCatalogSnapshot()
    {
        _loadedHydratedCatalog = KeyCatalog.IsHydrated;
        _catalogKeys = KeyCatalog.GetKeysOrCuratedFallback();
    }

    private bool IsCustomPreset =>
        string.Equals(_draft.Preset, nameof(PresetName.Custom), StringComparison.OrdinalIgnoreCase);

    private PresetDefinition ActivePresetDefinition =>
        ConfigLoader.ResolveEffectivePresetDefaults(_draft.Preset, _draft.Custom);

    private bool EffectiveHomeMapBoostEnabled =>
        _draft.EnableHomeMapBoost ?? ActivePresetDefinition.SmartRules.EnableHomeMapBoost;

    private bool EffectiveOwnedKeyDampeningEnabled =>
        _draft.EnableOwnedKeyDampening ?? ActivePresetDefinition.SmartRules.EnableOwnedKeyDampening;

    private bool EffectiveQuestKeyBoostEnabled =>
        _draft.EnableQuestKeyBoost ?? ActivePresetDefinition.SmartRules.EnableQuestKeyBoost;

    private bool EffectiveLooseKeyBoostEnabled =>
        _draft.EnableLooseKeyBoost ?? ActivePresetDefinition.LooseLoot.EnableLooseKeyBoost;

    private bool DraftHasPendingRestart
    {
        get
        {
            ResolvedSettings startup = ConfigService.StartupSettings;
            if (!startup.Enabled && _draft.Enabled)
            {
                return true;
            }

            if (startup.Enabled && !_draft.Enabled)
            {
                return startup.Economy.BanKeysFromFlea
                    || startup.Economy.BanKeysFromFence
                    || startup.Distribution.OverrideLootDistribution;
            }

            if (!startup.Enabled && !_draft.Enabled)
            {
                return false;
            }

            return startup.Economy.BanKeysFromFlea != _draft.BanKeysFromFlea
                || startup.Economy.BanKeysFromFence != _draft.BanKeysFromFence
                || DraftGridDiffersFromStartup;
        }
    }

    private int ActiveKeyOverrideCount => _excludedKeySet.Count + _keyMultiplierMap.Count;

    private int ActiveMapAndContainerOverrideCount
    {
        get
        {
            int count = 0;
            foreach (var (slug, mult) in _mapMultiplierMap)
            {
                double def = GetDefaultMapMultiplier(slug);
                if (Math.Abs(mult - def) > 1e-9)
                {
                    count++;
                }
            }

            foreach (double mult in _containerMultiplierMap.Values)
            {
                if (Math.Abs(mult - BalanceConstants.NeutralMultiplier) > 1e-9)
                {
                    count++;
                }
            }

            return count;
        }
    }

    private IReadOnlyList<ModStatPill> HeaderStats =>
    [
        new("Status", _draft.Enabled ? "Enabled" : "Disabled", _draft.Enabled ? null : "spt-accent"),
        new("Preset", _draft.Preset),
        new("Catalog", $"{_catalogKeys.Count.ToString(CultureInfo.InvariantCulture)} keys"),
        new("Key Overrides", ActiveKeyOverrideCount.ToString(CultureInfo.InvariantCulture))
    ];

    private IReadOnlyList<string> EffectiveRestartReasons =>
        ConfigService.GetPendingRestartReasons();

    private string DraftGridSummary
    {
        get
        {
            ContainerDistributionSettings dist = ConfigLoader.ResolveDistributionPreview(_draft.Preset, _draft.Custom);
            if (!dist.OverrideLootDistribution)
            {
                return "Vanilla container grids & roll counts (2x2 Jackets)";
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"Expanded distribution (min {dist.MinCellsH}x{dist.MinCellsV} grid, custom Jacket/Duffle/Scav roll caps)");
        }
    }

    private bool DraftGridDiffersFromStartup
    {
        get
        {
            ContainerDistributionSettings dist = ConfigLoader.ResolveDistributionPreview(_draft.Preset, _draft.Custom);
            return KeysInLootConfigService.DistributionRequiresRestart(ConfigService.StartupSettings.Distribution, dist);
        }
    }

    private string ActionBarStatusText =>
        _hasRuntimeDiskDivergence
            ? "Live memory differs from disk — save to persist or load disk config"
            : _hasUserOverrideFile
                ? "Overrides stored in config.user.jsonc (config.jsonc untouched)"
                : "Using config.jsonc defaults (no config.user.jsonc overrides yet)";

    private void LoadFromService()
    {
        _draft = ConfigService.CreateRuntimeRawSnapshot();
        _hasUserOverrideFile = ConfigService.HasUserOverrideFile;
        _hasRuntimeDiskDivergence = ConfigService.HasRuntimeDiskDivergence();
        LoadBaseMapMultipliers();
        SyncEditableCollectionsFromDraft();
        _isDirty = false;
    }

    private void LoadDiskConfigIntoDraft()
    {
        _draft = ConfigService.LoadEffectiveRawConfig();
        _hasUserOverrideFile = ConfigService.HasUserOverrideFile;
        LoadBaseMapMultipliers();
        SyncEditableCollectionsFromDraft();
        _isDirty = true;
        Snackbar.Add("Loaded saved disk config into editor — click Save & Apply Live to apply it to live memory.", Severity.Info);
    }

    private void LoadBaseMapMultipliers()
    {
        KeysInLootConfig baseRaw = ConfigService.LoadBaseRawConfig();
        _baseMapMultiplierMap = new Dictionary<string, double>(BalanceConstants.DefaultMapMultipliers, StringComparer.OrdinalIgnoreCase);
        if (baseRaw.MapMultipliers != null)
        {
            foreach (var (rawMap, val) in baseRaw.MapMultipliers)
            {
                if (!string.IsNullOrWhiteSpace(rawMap) && !double.IsNaN(val) && !double.IsInfinity(val))
                {
                    _baseMapMultiplierMap[MapSlugResolver.CanonicalizeMapSlug(rawMap)] = Math.Max(0.0, val);
                }
            }
        }
    }

    private double GetDefaultMapMultiplier(string slug) =>
        _baseMapMultiplierMap.GetValueOrDefault(slug, BalanceConstants.DefaultMapMultipliers.GetValueOrDefault(slug, BalanceConstants.NeutralMultiplier));

    private void SyncEditableCollectionsFromDraft()
    {
        _excludedKeySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_draft.ExcludedKeys != null)
        {
            foreach (string? entry in _draft.ExcludedKeys)
            {
                if (TemplateTraversal.TryParseMongoId(entry, out MongoId id))
                {
                    _excludedKeySet.Add(id.ToString());
                }
            }
        }

        _keyMultiplierMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (_draft.KeyMultipliers != null)
        {
            foreach (var (rawKey, rawVal) in _draft.KeyMultipliers)
            {
                if (!TemplateTraversal.TryParseMongoId(rawKey, out MongoId id))
                {
                    continue;
                }

                string idText = id.ToString();
                if (!rawVal.HasValue)
                {
                    _keyMultiplierMap.Remove(idText);
                    continue;
                }

                double val = Math.Clamp(rawVal.Value, 0.0, BalanceConstants.MaxPerKeyMultiplier);
                if (val <= 0.0)
                {
                    _excludedKeySet.Add(idText);
                    _keyMultiplierMap.Remove(idText);
                }
                else if (!_excludedKeySet.Contains(idText))
                {
                    _keyMultiplierMap[idText] = val;
                }
            }
        }

        _mapMultiplierMap = new Dictionary<string, double>(BalanceConstants.DefaultMapMultipliers, StringComparer.OrdinalIgnoreCase);
        if (_draft.MapMultipliers != null)
        {
            foreach (var (rawMap, val) in _draft.MapMultipliers)
            {
                if (!string.IsNullOrWhiteSpace(rawMap) && !double.IsNaN(val) && !double.IsInfinity(val))
                {
                    _mapMultiplierMap[MapSlugResolver.CanonicalizeMapSlug(rawMap)] = Math.Max(0.0, val);
                }
            }
        }

        _containerMultiplierMap = new Dictionary<string, double>(StringComparer.Ordinal);
        if (_draft.ContainerMultipliers != null)
        {
            foreach (var (rawFamily, val) in _draft.ContainerMultipliers)
            {
                string? canonical = KeysInLootConfigService.CanonicalizeContainerFamilyKey(rawFamily);
                if (canonical != null && !double.IsNaN(val) && !double.IsInfinity(val))
                {
                    _containerMultiplierMap[canonical] = Math.Max(0.0, val);
                }
            }
        }
    }

    private KeysInLootConfig BuildDraftConfigForSave()
    {
        KeysInLootConfig copy = KeysInLootConfigService.CloneRawConfig(_draft);
        copy.ExcludedKeys = _excludedKeySet
            .OrderBy(static id => id, StringComparer.Ordinal)
            .Cast<string?>()
            .ToList();

        copy.KeyMultipliers = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, mult) in _keyMultiplierMap.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            if (!_excludedKeySet.Contains(id))
            {
                copy.KeyMultipliers[id] = mult;
            }
        }

        copy.MapMultipliers = new Dictionary<string, double>(_mapMultiplierMap, StringComparer.OrdinalIgnoreCase);
        copy.ContainerMultipliers = new Dictionary<string, double>(_containerMultiplierMap, StringComparer.Ordinal);
        return copy;
    }

    private void SelectPreset(string presetKey)
    {
        if (string.Equals(_draft.Preset, presetKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        MutateDraft(() => _draft.Preset = presetKey);
    }

    private void MutateDraft(Action apply)
    {
        apply();
        _isDirty = true;
    }

    private void HandleKeyExclusionChanged((string KeyId, bool Excluded) change)
    {
        if (change.Excluded)
        {
            _excludedKeySet.Add(change.KeyId);
            _keyMultiplierMap.Remove(change.KeyId);
        }
        else
        {
            _excludedKeySet.Remove(change.KeyId);
        }

        _isDirty = true;
    }

    private void HandleKeyMultiplierChanged((string KeyId, double? Multiplier) change)
    {
        if (!change.Multiplier.HasValue || Math.Abs(change.Multiplier.Value - BalanceConstants.NeutralMultiplier) <= 1e-9)
        {
            _keyMultiplierMap.Remove(change.KeyId);
        }
        else if (change.Multiplier.Value <= 0.0)
        {
            _excludedKeySet.Add(change.KeyId);
            _keyMultiplierMap.Remove(change.KeyId);
        }
        else
        {
            _excludedKeySet.Remove(change.KeyId);
            _keyMultiplierMap[change.KeyId] = Math.Clamp(change.Multiplier.Value, 0.0, BalanceConstants.MaxPerKeyMultiplier);
        }

        _isDirty = true;
    }

    private void HandleClearAllKeyOverrides()
    {
        if (_excludedKeySet.Count == 0 && _keyMultiplierMap.Count == 0)
        {
            return;
        }

        _excludedKeySet.Clear();
        _keyMultiplierMap.Clear();
        _isDirty = true;
    }

    private void HandleMapMultiplierChanged((string MapSlug, double Multiplier) change)
    {
        string slug = MapSlugResolver.CanonicalizeMapSlug(change.MapSlug);
        _mapMultiplierMap[slug] = Math.Clamp(change.Multiplier, 0.0, 100.0);
        _isDirty = true;
    }

    private void HandleMapMultiplierReset(string mapSlug)
    {
        string slug = MapSlugResolver.CanonicalizeMapSlug(mapSlug);
        if (_baseMapMultiplierMap.TryGetValue(slug, out double baseVal))
        {
            _mapMultiplierMap[slug] = baseVal;
        }
        else if (BalanceConstants.DefaultMapMultipliers.TryGetValue(slug, out double defVal))
        {
            _mapMultiplierMap[slug] = defVal;
        }
        else
        {
            _mapMultiplierMap.Remove(slug);
        }

        _isDirty = true;
    }

    private void HandleContainerMultiplierChanged((string FamilyKey, double Multiplier) change)
    {
        double clamped = Math.Clamp(change.Multiplier, 0.0, 100.0);
        if (Math.Abs(clamped - BalanceConstants.NeutralMultiplier) <= 1e-9)
        {
            _containerMultiplierMap.Remove(change.FamilyKey);
        }
        else
        {
            _containerMultiplierMap[change.FamilyKey] = clamped;
        }

        _isDirty = true;
    }

    private async Task SaveAsync()
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        await Task.Yield();
        try
        {
            KeysInLootConfig toSave = BuildDraftConfigForSave();
            SaveConfigResult result = ConfigService.SaveAndApply(toSave, includeCustomBlock: false);
            LoadFromService();

            if (result.RestartRequired)
            {
                Snackbar.Add(
                    "Saved to config.user.jsonc and applied live — restart SPT for startup-only economy/grid changes.",
                    Severity.Warning);
            }
            else
            {
                Snackbar.Add(
                    "Saved to config.user.jsonc and applied live for your next raid.",
                    Severity.Success);
            }
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Failed to save KeysInLoot settings: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void DiscardChanges()
    {
        LoadFromService();
        Snackbar.Add("Discarded unsaved changes.", Severity.Info);
    }

    private async Task ResetToDefaultsAsync()
    {
        if (_isBusy || _isConfirmingReset || !_hasUserOverrideFile)
        {
            return;
        }

        bool? confirmed;
        _isConfirmingReset = true;
        try
        {
            confirmed = await DialogService.ShowMessageBoxAsync(
                "Reset user overrides?",
                "This deletes config.user.jsonc and reloads defaults from config.jsonc immediately. Any custom presets, map/container multipliers, or per-key overrides stored in config.user.jsonc will be permanently removed.",
                yesText: "Delete config.user.jsonc",
                cancelText: "Cancel");
        }
        finally
        {
            _isConfirmingReset = false;
        }

        if (confirmed != true || _isBusy || !_hasUserOverrideFile)
        {
            return;
        }

        _isBusy = true;
        await Task.Yield();
        try
        {
            SaveConfigResult result = ConfigService.ResetToDefaults();
            LoadFromService();
            Snackbar.Add(
                result.RestartRequired
                    ? "Cleared config.user.jsonc and reloaded config.jsonc — restart SPT for startup-only changes."
                    : "Cleared config.user.jsonc and reloaded config.jsonc live.",
                result.RestartRequired ? Severity.Warning : Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Failed to reset KeysInLoot overrides: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsNaN(value) || double.IsInfinity(value)
            ? fallback
            : Math.Clamp(value, min, max);
}
