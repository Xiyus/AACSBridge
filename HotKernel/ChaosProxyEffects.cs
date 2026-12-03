using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosProxyEffects
{
    internal static bool TryCompile(GeneratedCard card, GeneratorOperation op, out ChaosDirectStep step)
    {
        step = null!;
        if (op.RuntimeSpec is not { Target: "self", Condition: null, Trigger: null } spec
            || CardEffectRules.UsesExplicitRandomEnemyTarget(op) || ChaosOperationExecutor.RequiresCompositePower(op)
            || op.Parameters.Keys.Any(k => k != "triggerIndex") || op.CardTargetSlot != null || op.DerivativeId != null
            || op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue
            || op.OrbOutputId is { } output && (!OrbSlotCatalog.UsesOutput(op.Template) || !OrbSlotCatalog.IsKnownId(output))
            || op.OrbSourceId is { } source && (!OrbSlotCatalog.UsesSource(op.Template) || !OrbSlotCatalog.IsKnownId(source))) return false;
        switch (op.Template)
        {
            case "CL:ProxyAtomic_Anointed" or "CL:ProxyAtomic_Alchemize" or "I:ProxyAtomic_Eidolon" when spec.Values.Count == 0:
                step = new(DirectKind.Proxy, Variant: op.Template, GateOnly: true);
                return true;
            case "I:ProxyAtomic_DoubleEnergy" when spec.Values.Count == 0:
                step = new(DirectKind.Native, Native: new(HotCardOpKind.GainEnergy), ReadCurrentEnergy: true, GateOnly: true);
                return true;
            case "I:ProxyAtomic_MultiCast":
            case "I:ProxyAtomic_Tempest":
                if (spec.Values is not [{ Id: "amount", Source: "energy_x", BaseValue: 0 } v] || card.Cost != -1) return false;
                var effect = op.Template == "I:ProxyAtomic_MultiCast" ? new ChaosChoiceStep(ChaosChoiceEffect.EvokeFirst) : Channel(op);
                step = new(DirectKind.Choice, Choice: effect with { DynamicCount = new(v.Offset, EnergyX: true) }, GateOnly: true);
                return true;
            case "I:ProxyAtomic_Voltaic":
                if (spec.Values.Count != 0 || !Enum.TryParse<HotOrbId>(OrbSlotCatalog.ResolveSource(op.OrbSourceId, op.Template)?.Id,
                    true, out var previous) || previous == HotOrbId.None) return false;
                step = new(DirectKind.Choice, new((int)previous), Variant: "previous_channels", Choice: Channel(op), GateOnly: true);
                return true;
            default: return false;
        }
    }

    private static ChaosChoiceStep Channel(GeneratorOperation op) =>
        new(ChaosChoiceEffect.Channel, Orb: ChaosChoices.OrbKind(OrbSlotCatalog.ResolveOutput(op.OrbOutputId, op.Template)!.Id));

    internal static void Execute(ChaosDirectStep op, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch)
    {
        switch (op.Variant)
        {
            case "CL:ProxyAtomic_Alchemize":
                if (HotPotions.TryProcureRandomCombatPotion(ref s, ref cold, rules, scratch))
                {
                    // The solver scores a successful Alchemize alongside the potion in the belt.
                    s.Growth[4]++;
                    s.LongTermResourceValue += 20;
                }
                break;
            case "CL:ProxyAtomic_Anointed":
            case "I:ProxyAtomic_Eidolon":
                bool play = op.Variant == "I:ProxyAtomic_Eidolon";
                var pile = play ? HotPileKind.Exhaust : HotPileKind.Draw;
                int start = HotPiles.ZoneStart(in s, pile), length = HotPiles.ZoneCount(in s, pile);
                Span<ushort> cards = stackalloc ushort[length];
                int found = 0;
                for (int i = start; i < start + length; i++)
                {
                    ref var candidate = ref s.Cards[i];
                    if (play ? HotCombatEngine.IsCardEthereal(in s, in candidate, rules)
                        && (candidate.LocalKeywordsMask & HotCardKeywordMask.Unplayable) == 0
                        : rules.Cards[candidate.CardDefId].Rarity == CardRarity.Rare) cards[found++] = candidate.CardUid;
                }
                if (!play)
                {
                    HotRng.UnstableShuffle(cards[..found], ref s.Rng[(int)HotRngStream.CombatCardSelection]);
                    found = Math.Min(found, Math.Max(0, (s.MaxHandSize > 0 ? s.MaxHandSize : 10) - s.HandCount));
                }
                foreach (var uid in cards[..found])
                {
                    if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
                    int index = HotCombatEngine.FindCardIndexByUid(in s, pile, uid);
                    if (index < 0) continue;
                    if (play) HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, index);
                    else HotCombatEngine.MoveCardToHandOrDiscard(ref s, index);
                }
                break;
            default: throw new InvalidOperationException("Unknown AA proxy effect");
        }
    }
}
