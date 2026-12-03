using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosProxyEffects
{
    internal static bool TryCompile(GeneratedCard card, bool upgraded, int index, IReadOnlyList<GeneratorOperation> operations,
        out ChaosDirectStep step)
    {
        step = null!;
        var op = operations[index];
        if (!op.Template.Contains(":ProxyAtomic_", StringComparison.Ordinal)
            || op.RuntimeSpec is not { Target: "self", Condition: null, Trigger: null } spec
            || CardEffectRules.UsesExplicitRandomEnemyTarget(op) || ChaosOperationExecutor.RequiresCompositePower(op)
            || op.Parameters.Keys.Any(k => k != "triggerIndex") || op.CardTargetSlot != null || op.DerivativeId != null
            || op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue
            || op.OrbOutputId is { } output && (!OrbSlotCatalog.UsesOutput(op.Template) || !OrbSlotCatalog.IsKnownId(output))
            || op.OrbSourceId is { } source && (!OrbSlotCatalog.UsesSource(op.Template) || !OrbSlotCatalog.IsKnownId(source))) return false;
        var amount = new DirectValue(0);
        var channel = default(ChaosChoiceStep);
        switch (op.Template)
        {
            case "CL:ProxyAtomic_Anointed":
            case "I:ProxyAtomic_DoubleEnergy":
            case "CL:ProxyAtomic_Alchemize":
            case "I:ProxyAtomic_Eidolon":
                if (spec.Values.Count != 0) return false;
                break;
            case "I:ProxyAtomic_MultiCast":
            case "I:ProxyAtomic_Tempest":
                if (spec.Values is not [{ Id: "amount", Source: "energy_x", BaseValue: 0 } v] || card.Cost != -1) return false;
                amount = new(v.Offset, EnergyX: true);
                if (op.Template == "I:ProxyAtomic_Tempest") channel = Channel(op);
                break;
            case "I:ProxyAtomic_Voltaic":
                if (spec.Values.Count != 0 || !Enum.TryParse<HotOrbId>(OrbSlotCatalog.ResolveSource(op.OrbSourceId, op.Template)?.Id,
                    true, out var previous) || previous == HotOrbId.None) return false;
                amount = new((int)previous);
                channel = Channel(op);
                break;
            default: return false;
        }
        step = new(DirectKind.Proxy, amount, Variant: op.Template, Choice: channel);
        return true;
    }

    private static ChaosChoiceStep Channel(GeneratorOperation op) =>
        new(ChaosChoiceEffect.Channel, Orb: OrbSlotCatalog.ResolveOutput(op.OrbOutputId, op.Template)?.Id switch
        {
            "lightning" => HotOrbId.Lightning, "frost" => HotOrbId.Frost, "dark" => HotOrbId.Dark,
            "plasma" => HotOrbId.Plasma, "glass" => HotOrbId.Glass, "random" => HotOrbId.None,
            _ => throw new InvalidOperationException("Unknown AA orb output")
        });

    internal static void Execute(ChaosDirectStep op, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, int energyX, int starX, int playOffsetInPlay)
    {
        switch (op.Variant)
        {
            case "I:ProxyAtomic_DoubleEnergy":
                HotCombatEngine.GainEnergy(ref s, rules, s.Energy);
                break;
            case "CL:ProxyAtomic_Alchemize":
                if (HotPotions.TryProcureRandomCombatPotion(ref s, ref cold, rules, scratch))
                {
                    // The solver scores a successful Alchemize alongside the potion in the belt.
                    s.Growth[4]++;
                    s.LongTermResourceValue += 20;
                }
                break;
            case "I:ProxyAtomic_Tempest":
            case "I:ProxyAtomic_Voltaic":
                int count = op.Variant == "I:ProxyAtomic_Voltaic" ? ChaosChoices.PreviousChannels(in s, (HotOrbId)op.Amount.Resolve(0, 0)) : op.Amount.Resolve(energyX, starX);
                ChaosChoices.Execute(op.Choice with { Count = count }, ref s, ref cold, rules, scratch, playOffsetInPlay, -1);
                break;
            case "I:ProxyAtomic_MultiCast":
                int repeats = op.Amount.Resolve(energyX, starX);
                if (repeats > 0 && s.OrbCount != 0) HotCombatEngine.EvokeOrb(ref s, ref cold, rules, scratch, 0, repeats);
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
