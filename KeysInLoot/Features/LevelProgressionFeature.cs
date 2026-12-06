using KeysInLoot.Core;
using SPTarkov.DI.Annotations;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 1 (<see cref="WeightPhase.BaseScale"/>): Smoothly interpolates <c>Rare</c>, <c>SuperRare</c>,
/// <c>UltraRare</c>, and <c>Keycard</c> tier weights across <c>[minLevel, fullLevel, maxLevel]</c> while
/// keeping <c>Common</c> mechanical keys at <c>1.0x</c>.
/// <para>
/// Because <see cref="WeightPipeline"/> calibrates container <c>alpha</c> against post-level mass <c>M1</c>,
/// this curve shifts internal key quality as you level up without starving Level-1 total container key counts.
/// </para>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class LevelProgressionFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.BaseScale;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        settings.SmartRules.EnableLevelScaling && snapshot.PartyLevel.HasValue;

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        EvaluateCurve(key, snapshot.PartyLevel, settings);

    public static double EvaluateCurve(KeyDescriptor key, int? partyLevel, ResolvedSettings settings)
    {
        if (!settings.SmartRules.EnableLevelScaling || !partyLevel.HasValue)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        if (key.Kind == KeyKind.Key && key.Rarity is KeyRarity.Common or KeyRarity.NotExist)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        LevelCurveSettings c = settings.SmartRules.LevelCurve;
        int lvl = Math.Clamp(partyLevel.Value, c.MinLevel, c.MaxLevel);

        double atMin = key.Rarity == KeyRarity.UltraRare
            ? c.UltraRareAtMin
            : key.Kind == KeyKind.Keycard
                ? c.KeycardAtMin
                : key.Rarity == KeyRarity.SuperRare
                    ? c.SuperRareAtMin
                    : c.RareAtMin;

        if (lvl <= c.FullLevel)
        {
            if (c.FullLevel <= c.MinLevel)
            {
                return BalanceConstants.NeutralMultiplier;
            }

            double t = (double)(lvl - c.MinLevel) / (c.FullLevel - c.MinLevel);
            return atMin + t * (BalanceConstants.NeutralMultiplier - atMin);
        }

        if (key.Kind == KeyKind.Key && key.Rarity == KeyRarity.Rare)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        if (c.MaxLevel <= c.FullLevel)
        {
            return c.HighTierAtMax;
        }

        double tHigh = (double)(lvl - c.FullLevel) / (c.MaxLevel - c.FullLevel);
        return BalanceConstants.NeutralMultiplier + tHigh * (c.HighTierAtMax - BalanceConstants.NeutralMultiplier);
    }
}
