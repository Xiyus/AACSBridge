using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosPileEffects
{
    internal static bool UsesStructuredEntry(GeneratorOperation op) => op.Scope == OperationScope.NonTargeted && !op.RequiresSingleTarget &&
        op.RuntimeSpec is { SchemaVersion: 1, CardFilter: "any", Condition: null, Trigger: null } &&
        !op.Template.StartsWith("F:", StringComparison.Ordinal) && !ChaosPassiveRules.HasRule(op.Template) &&
        op.Template is not ("R:EndTurn" or "NCR:ApplyPower_SicEmPower") &&
        !ChaosOperationExecutor.SimpleHandDerivativeProducerTemplates.Contains(op.Template) &&
        !ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template) && !ChaosOperationExecutor.RequiresCompositePower(op) &&
        op.CardTargetSlot == null && op.DerivativeId == null && op.DerivativeEnchantmentId == null &&
        op.DerivativeEnchantmentAmount == null && op.OrbOutputId == null && op.OrbSourceId == null &&
        op.Parameters.Keys.All(k => k == "triggerIndex");

    internal static bool Handles(GeneratorOperation op) => TryBind(op, 0, out _);

    internal static bool TryBind(GeneratorOperation op, int count, out ChaosChoiceStep step)
    {
        step = op.RuntimeSpec switch
        {
            { Opcode: "discard_card", Variant: "all", Target: "all_cards", SourceZone: "hand", DestinationZone: "none" } =>
                new(ChaosChoiceEffect.Discard, Pick: ChaosPick.All),
            { Opcode: "discard_card", Variant: "selected", Target: "selected_card", SourceZone: "hand", DestinationZone: "none" } =>
                new(ChaosChoiceEffect.Discard, count),
            { Opcode: "move_card", Variant: "selected", Target: "selected_card", SourceZone: "discard", DestinationZone: "hand" } =>
                new(ChaosChoiceEffect.ToHandIfSpace, Math.Max(1, count), HotPileKind.Discard),
            { Opcode: "exhaust_card", Variant: "selected", Target: "selected_card", SourceZone: "draw" or "discard", DestinationZone: "none" } spec =>
                new(ChaosChoiceEffect.Exhaust, Math.Max(1, count), spec.SourceZone == "draw" ? HotPileKind.Draw : HotPileKind.Discard),
            _ => default
        };
        if (step.Effect != ChaosChoiceEffect.None && UsesStructuredEntry(op)) return true;
        step = default;
        return false;
    }
}
