using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosPileEffects
{
    internal static bool Handles(GeneratorOperation op) => op.Scope == OperationScope.NonTargeted && !op.RequiresSingleTarget &&
        op.RuntimeSpec is { SchemaVersion: 1, CardFilter: "any", Condition: null, Trigger: null } spec &&
        !op.Template.StartsWith("F:", StringComparison.Ordinal) && !ChaosPassiveRules.HasRule(op.Template) &&
        !ChaosOperationExecutor.SimpleHandDerivativeProducerTemplates.Contains(op.Template) &&
        !ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template) && !ChaosOperationExecutor.RequiresCompositePower(op) &&
        op.CardTargetSlot == null && op.DerivativeId == null && op.DerivativeEnchantmentId == null &&
        op.DerivativeEnchantmentAmount == null && op.OrbOutputId == null && op.OrbSourceId == null &&
        op.Parameters.Keys.All(k => k == "triggerIndex") &&
        (spec.Opcode, spec.Variant, spec.Target, spec.SourceZone, spec.DestinationZone) is
            ("discard_card", "all", "all_cards", "hand", "none") or
            ("discard_card", "selected", "selected_card", "hand", "none") or
            ("move_card", "selected", "selected_card", "discard", "hand") or
            ("exhaust_card", "selected", "selected_card", "draw" or "discard", "none");

    internal static ChaosChoiceStep Bind(OperationRuntimeSpec spec, int count) => spec.Opcode switch
    {
        "discard_card" when spec.Variant == "all" => new(ChaosChoiceEffect.Discard, Pick: ChaosPick.All),
        "discard_card" => new(ChaosChoiceEffect.Discard, count),
        "move_card" => new(ChaosChoiceEffect.ToHandIfSpace, Math.Max(1, count), HotPileKind.Discard),
        "exhaust_card" => new(ChaosChoiceEffect.Exhaust, Math.Max(1, count),
            spec.SourceZone == "draw" ? HotPileKind.Draw : HotPileKind.Discard),
        _ => throw new InvalidOperationException(spec.Opcode)
    };
}
