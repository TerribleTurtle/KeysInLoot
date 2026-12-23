using KeysInLoot.Core;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Web.Models.Configs;
using SPTarkov.Server.Web.Services;

namespace KeysInLoot.Web;

/// <summary>
/// Registers KeysInLoot in SPT's built-in Server Information Center <c>/configs</c> Mods tab,
/// routing reads, comment-preserving <c>config.user.jsonc</c> saves, and atomic live runtime swaps
/// through <see cref="KeysInLootConfigService"/> using per-request isolated snapshots.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class KeysInLootConfigEditorProvider(KeysInLootConfigService configService) : IConfigEditorConfigProvider
{
    public IEnumerable<ConfigEditorConfigRegistration> GetConfigs()
    {
        KeysInLootConfig registrationSnapshot = configService.CreateRuntimeRawSnapshot();

        yield return new ConfigEditorConfigRegistration
        {
            Id = BalanceConstants.SicConfigEditorId,
            DisplayName = BalanceConstants.SicConfigEditorDisplayName,
            RuntimeConfig = registrationSnapshot,
            RuntimeType = typeof(KeysInLootConfig),
            FileName = ConfigLoader.UserConfigFileName,
            LoadFromDiskAsync = _ => ValueTask.FromResult<object?>(configService.LoadEffectiveRawConfig()),
            SaveToDiskAsync = (configObj, _) =>
            {
                if (configObj is KeysInLootConfig edited)
                {
                    configService.SaveToDiskOnly(edited, includeCustomBlock: true);
                }

                return ValueTask.CompletedTask;
            },
            ApplyToRuntimeAsync = (configObj, _) =>
            {
                if (configObj is KeysInLootConfig edited)
                {
                    KeysInLootConfig applied = configService.ApplyToRuntimeOnly(edited);
                    KeysInLootConfigService.CopyRawConfigFields(applied, registrationSnapshot);
                }

                return ValueTask.CompletedTask;
            }
        };
    }
}
