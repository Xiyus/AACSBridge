using AutoAnthony;
using ChaosCardGenerator;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosOperationCatalog
{
    private static bool RunsOnPlay(OperationRuntimeSpec spec) => spec.Opcode != "combat_rule" &&
        spec.Trigger?.Kind is not ("self_exhausted" or "turn_end_if_self_in_exhaust" or
            "turn_start_if_self_in_exhaust" or "arrow_shot_if_self_in_discard");

    internal static bool IsKnownFormOperation(GeneratedCard card, bool upgraded, int index, GeneratorOperation op) =>
        IsKnown(op) || ChaosChoices.IsSelectorMarker(op) ||
        upgraded && ChaosChoices.IsGeneratedUpgradeShape(card, index, op);

    internal static bool HasExactOnPlayShape(GeneratorOperation op) => IsKnown(op, exactOnPlayOnly: true);

    // AA creates some shapes after selecting an embedded atom. Reproduce those exact
    // transformations rather than ignoring flags on arbitrary mod-provided operations.
    internal static bool IsKnown(GeneratorOperation op, bool exactOnPlayOnly = false)
    {
        if (op.RuntimeSpec is not { SchemaVersion: 1 } live) return false;
        if (ChaosImmediateEffects.Handles(live)) return ChaosEffectContract.IsImmediate(op);
        if (!ChaosPileEffects.Handles(op) && !ChaosRandomGeneration.IsStructured(op) &&
            !ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template) && ComponentRuntimeApi.HasRoute(live.Opcode, live.Variant)) return false;

        var atoms = ChaosEffectContract.ReviewedAtoms[op.Template];
        bool passive = ChaosPassiveRules.HasRule(op.Template);
        if (!passive && op.Scope != OperationScope.AbilityRule && RunsOnPlay(live))
            foreach (var atom in atoms)
                if (atom.Scope == op.Scope && atom.RequiresSingleTarget == op.RequiresSingleTarget &&
                    ChaosEffectOperands.Same(live, OperationRuntimeSpecCompiler.GetOrCompile(atom))) return true;
        if (exactOnPlayOnly) return false;
        if (passive &&
            (op.OrbSourceId != null || op.OrbOutputId != null || op.DerivativeId != null ||
             op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue ||
             live.Values.Any(v => v.Source != "fixed" || v.Offset != 0 || v.BaseValue is < 0 or > short.MaxValue))) return false;

        foreach (var atom in atoms)
        {
            if (op.Scope != atom.Scope || op.RequiresSingleTarget != atom.RequiresSingleTarget) continue;
            var expected = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            if (expected.Flags.Contains("melody_subset_slot"))
            {
                int mask = FoolMelodySubset.Mask(live);
                if (mask is < 1 or > 7 || live.CardFilter != $"melody_{mask}" ||
                    !ChaosEffectContract.MethodMatches("Melody.WithMask")) continue;
                expected = OperationRuntimeSpecCompiler.GetOrCompile(FoolMelodySubset.WithMask(atom, mask));
            }
            if (op.DerivativeId is { } id)
            {
                if (!ChaosEffectContract.MethodMatches("Generator.WithDerivativeReference") ||
                    !DerivativeSlotCatalog.IsSlotOperation(atom.Template) || !DerivativeSlotCatalog.IsKnownId(id) ||
                    DerivativeSlotCatalog.Resolve(id, atom.Template) is not { } derivative ||
                    !DerivativeSlotCatalog.CanUseAssigned(atom.Template, derivative)) continue;
                // ComponentAssemblyGenerator emits an explicit count when replacing an implicitly single token.
                if (expected.Values.Count == 0 && DerivativeSlotCatalog.ImplicitFixedProducerCount(atom.Template) is int implicitCount &&
                    live.Values is [{ Id: "amount", Source: "fixed", Explicit: true, Offset: 0, BaseValue: > 0 and <= short.MaxValue } count] &&
                    (DerivativeSlotCatalog.AdjustFixedProducerCount(atom.Template, implicitCount, derivative, false) != implicitCount ||
                     DerivativeSlotCatalog.AdjustFixedProducerCount(atom.Template, implicitCount, derivative, true) != implicitCount))
                {
                    if (!ChaosEffectContract.MethodMatches("Generator.AddExplicitFixedValue")) continue;
                    expected = OperationRuntimeSpecCompiler.AddExplicitFixedValue(expected, "amount", count.BaseValue);
                }
                expected = OperationRuntimeSpecCompiler.WithDerivativeReference(expected, id);
            }
            // AA can change flags such as zero_damage and legacy_enemy_strength_one when it
            // changes a number. Reproduce that transformation before comparing the full shape.
            var flagSlot = expected.Opcode switch { "deal_damage" => "damage", "apply_power" => "amount", _ => null };
            if (flagSlot != null && live.Values.FirstOrDefault(v => v.Id == flagSlot) is { Source: "fixed", Offset: 0, BaseValue: >= 0 and <= short.MaxValue } value
                && expected.Values.Any(v => v.Id == flagSlot && v.Source == "fixed" && v.BaseValue != value.BaseValue))
            {
                if (!ChaosEffectContract.MethodMatches("Generator.WithFixedValue")) continue;
                expected = OperationRuntimeSpecCompiler.WithFixedValue(expected, flagSlot, value.BaseValue);
            }
            if (op.Template is "I:ExhaustRandomAttack" or "N:Exhaust" && live.Flags.Contains("requires_player_choice"))
            {
                if (!ChaosEffectContract.MethodMatches("Generator.AsSelectedExhaust")) continue;
                expected = OperationRuntimeSpecCompiler.AsSelectedExhaust(expected);
            }
            if (live.Flags.Contains("fixed_99_enemy_status"))
            {
                if (!LongDurationStatusVariant.IsEligible(expected) || live.Values.Count != 1 ||
                    live.Values[0] is not { Id: "amount", Source: "fixed", BaseValue: 99, Offset: 0, Upgradable: false }) continue;
                expected = expected with { Flags = [.. expected.Flags, "fixed_99_enemy_status", "api_restricted"],
                    Values = expected.Values.Select(v => v with { Upgradable = false }).ToArray() };
            }
            if (!ChaosEffectOperands.Same(live, expected)) continue;
            // Card-owned callbacks are admitted only with their installed solver implementation.
            // All 0.3.174 AbilityRule atoms are applied/armed inside ChaosOperationExecutor.Play.
            return passive || op.Scope == OperationScope.AbilityRule || RunsOnPlay(expected);
        }
        return false;
    }

    internal static bool IsSimpleExhaustPayload(IReadOnlyList<GeneratorOperation> ops, int i)
    {
        var op = ops[i];
        if (op.RuntimeSpec is not { Opcode: "gain_block" or "gain_energy", Variant: "immediate" } || !ChaosEffectContract.IsImmediate(op) ||
            op.Parameters.Count != 1 || !op.Parameters.TryGetValue("triggerIndex", out int parent) ||
            (uint)parent >= i || !CardEffectRules.IsSelfExhaustEventTrigger(ops[parent]) || !IsKnown(ops[parent]) ||
            op.RuntimeSpec.Values is not [{ BaseValue: <= short.MaxValue, Offset: 0 }]) return false;
        // Linked descendants, per-card block modifiers and dependency prefixes can change the payout.
        return ops.Count == 2 && parent == 0 && i == 1 && ops[parent].Parameters.Count == 0;
    }

    internal static bool IsRuntimeMarker(IReadOnlyList<GeneratorOperation> ops, int i)
    {
        var op = ops[i];
        // This card also checks its playability before its effect stream. Its linked
        // actions still independently test the draw pile when their prefix resolves.
        if (op.Template=="C:playableIfDrawPileEmpty" && ops.Any(o=>o.Parameters.GetValueOrDefault("triggerIndex",-1)==i)) return false;
        // These are card callbacks. AA reads their amount from every matching
        // operation in the definition, including one printed under a condition.
        bool parentOnly = op.Parameters.Count==1 && op.Parameters.TryGetValue("triggerIndex",out int parentIndex) && (uint)parentIndex<i;
        if (parentOnly && op.Template is ("F:CostPerMelody" or "F:CostIfWahKi" or "NCR:CostDownPerVoidPlayed" or
            "NCR:CostDownWhenCreatureDies" or "D:CostDownWhenStatusGenerated") && IsUnbound(op) && IsKnown(op)) return true;
        if (IsRuntimeMarker(op) || IsSimpleExhaustPayload(ops, i)) return true;
        if (op.Template == "NCR:WheneverOstyAttacksTargetThisTurn")
            return i + 1 < ops.Count && ops[i + 1].Template == "NCR:ApplyPower_SicEmPower" &&
                op.Parameters.Count == 0 && ops[i + 1].Parameters.Count == 0 && IsUnbound(op) && IsUnbound(ops[i + 1])
                && IsKnown(op) && IsKnown(ops[i + 1]) && CardEffectRules.IsLegalDependencyPayoff(op,ops[i + 1]);
        if (op.Template is "R:AtTurnEndWhenTopOfDraw" or "R:PlayAtTurnEndIfTopOfDraw")
            return op.Parameters.Count == 0 && IsUnbound(op) && IsKnown(op) &&
                ops.Any(o => o.Template == "R:PlayAtTurnEndIfTopOfDraw" && o.Parameters.Count == 0 && IsUnbound(o) && IsKnown(o));
        if (op.Template == "R:DamageUpWhenDrawn") return ProjectsDrawDamage(ops);
        if (op.Template == "C:whenThisCardExhausted" && i == 0 && ops.Count == 2)
            return IsSimpleExhaustPayload(ops, 1);
        if (op.Template == "NCR:WheneverHighCostCardPlayed")
            return i + 1 < ops.Count && ops[i + 1].Template == "NCR:ReturnFromDiscardOnHighCostPlay" &&
                IsRuntimeMarker(ops[i + 1]) && op.Parameters.Count == 0 && IsUnbound(op) && IsKnown(op);
        if (op.Template == "NCR:SetCostZeroIfOstyAttacked" && op.Parameters.Count == 1 &&
            op.Parameters.TryGetValue("triggerIndex", out int parent) && (uint)parent < i &&
            ops[parent].Template == "NCR:IfOstyAttackedThisTurn" && IsKnown(ops[parent]) && IsUnbound(op) && IsKnown(op)) return true;
        return op.Template == "NCR:ForEachEtherealPlayedCombat" && (op.Parameters.Count == 0 || parentOnly) && IsUnbound(op) &&
            i + 1 < ops.Count && ops[i + 1].Template == "NCR:CostDownPerVoidPlayed" &&
            ops[i+1].Parameters.GetValueOrDefault("triggerIndex",-1)==op.Parameters.GetValueOrDefault("triggerIndex",-1) &&
            IsRuntimeMarker(ops,i+1) && IsKnown(op);
    }

    // AA's draw callback changes ExtraDamage on the card instance. The damage executor
    // applies this value to each eligible attack channel, including composed definitions.
    internal static bool ProjectsDrawDamage(IReadOnlyList<GeneratorOperation> ops, GeneratedCard? card = null, bool upgraded = false)
    {
        bool found = false;
        foreach (var op in ops.Where(op => op.Template == "R:DamageUpWhenDrawn"))
        {
            found = true;
            var shape = op;
            if (card != null && ChaosDirect.TrySpecialX(card,op,upgraded,out var plain,out _)) shape = plain;
            if (shape.Parameters.Count != 0 || !IsUnbound(shape) || !IsKnown(shape)) return false;
        }
        return found;
    }

    private static bool IsUnbound(GeneratorOperation op) => op.CardTargetSlot == null && op.OrbSourceId == null &&
        op.OrbOutputId == null && op.DerivativeId == null && op.DerivativeEnchantmentId == null && op.DerivativeEnchantmentAmount == null;

    // Only declarations with no standalone body can be removed from the on-play stream.
    internal static bool IsRuntimeMarker(GeneratorOperation op) => op.Parameters.Count == 0 && IsUnbound(op) &&
        op.Template is ("C:whileInCombat" or "C:whileInCombatSkillCostReduction" or "C:playableIfDrawPileEmpty" or
            "R:WheneverDrawn" or "R:CostDownWhenDrawn" or "D:WheneverStatusGenerated" or "D:CostDownWhenStatusGenerated" or
            "NCR:WheneverCreatureDies" or "NCR:CostDownWhenCreatureDies" or
            "NCR:CostDownPerVoidPlayed" or "NCR:ReturnFromDiscardOnHighCostPlay" or "NCR:SetCostZeroIfOstyAttacked" or
            "R:ReturnAfterSkillsPlayed" or "F:CostPerMelody" or "F:CostIfWahKi") && IsKnown(op);
}
