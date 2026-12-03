using System.Collections.Concurrent;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosImmediateEffects
{
    private static readonly ConcurrentDictionary<(string Opcode, string Variant, string Target, string? SelfPower), Lazy<ChaosImmediateRoute?>> Routes = new();

    internal static bool Handles(OperationRuntimeSpec? spec) => spec switch
    {
        { Variant: "immediate", Opcode: "gain_block" or "draw_cards" or "gain_energy" or "gain_stars" or "heal" or "lose_hp" } => true,
        { Variant: "next_turn", Opcode: "gain_block" or "draw_cards" or "gain_energy", Target: "self" } => true,
        { Opcode: "apply_power", Target: "self", Variant: "retain_hand_this_turn" } => true,
        { Opcode: "apply_power", Target: "self" } => ChaosOperationExecutor.StructuredSelfPowerRoute(spec) is
            not (null or "focus_loss_this_turn" or "strength_per_target_vulnerable"),
        { Opcode: "apply_power", Target: "selected_enemy" or "random_enemy", Variant: "weak" or "vulnerable" or "vulnerable_double" or "strength_gain"
            or "strength_loss" or "strength_loss_this_turn" } => true,
        { Opcode: "apply_power", Target: "all_enemies", Variant: "weak" or "vulnerable" or "strength_gain"
            or "strength_loss" or "strength_loss_this_turn" } => true,
        _ => false
    };

    private static ChaosImmediateRoute? Route(OperationRuntimeSpec spec)
    {
        var key = (spec.Opcode, spec.Variant, spec.Target, ChaosOperationExecutor.StructuredSelfPowerRoute(spec));
        return Routes.GetOrAdd(key, static k => new(() => ChaosImmediateRoute.ReadInstalled(k.Opcode, k.Variant, k.Target, k.SelfPower))).Value;
    }

    internal static bool HasNativeRoute(OperationRuntimeSpec spec) => Route(spec) != null;

    internal static ChaosDirectStep? Compile(GeneratedCardType type, GeneratorOperation op, DirectValue supplied, bool triggered,
        Func<HotPowerId,ushort>? ensurePower = null) =>
        Route(op.RuntimeSpec!)?.Bind(type, supplied, triggered, ensurePower) is { } step
            ? step with { RollTarget = CardEffectRules.UsesExplicitRandomEnemyTarget(op) } : null;

    internal static bool Accepts(GeneratorOperation op)
    {
        if (op.RuntimeSpec is not { SchemaVersion: 1, SourceZone: "none", DestinationZone: "none", CardFilter: "any",
                Trigger: null, Condition: null } spec || !Handles(spec) || op.CardTargetSlot != null ||
            op.OrbSourceId != null || op.OrbOutputId != null || op.DerivativeId != null || op.DerivativeEnchantmentId != null ||
            op.DerivativeEnchantmentAmount.HasValue || op.Parameters.Keys.Any(k => k != "triggerIndex")) return false;
        bool enemy = spec.Target is "selected_enemy" or "random_enemy";
        if (enemy ? op.Scope != OperationScope.SingleEnemyOnly || !CardEffectRules.RequiresSingleEnemyTarget(op)
                  : op.Scope != OperationScope.NonTargeted || op.RequiresSingleTarget || CardEffectRules.RequiresSingleEnemyTarget(op)) return false;
        if (CardEffectRules.UsesExplicitRandomEnemyTarget(op) != (spec.Target == "random_enemy")) return false;
        if (op.Template.StartsWith("F:", StringComparison.Ordinal) || ChaosPassiveRules.HasRule(op.Template) ||
            op.Template is "R:EndTurn" or "NCR:ApplyPower_SicEmPower" ||
            ChaosOperationExecutor.SimpleHandDerivativeProducerTemplates.Contains(op.Template) ||
            ChaosOperationExecutor.RequiresCompositePower(op) || ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template)) return false;

        if (spec.Opcode == "apply_power")
        {
            if (spec.Values.Count == 0)
                return spec.Variant is "blur" or "retain_hand_this_turn" or "vulnerable_double" && spec.Flags.All(PowerFlags.Contains);
            bool longDuration = spec.Flags.Contains("fixed_99_enemy_status");
            return spec.Flags.All(PowerFlags.Contains) && spec.Flags.Contains("has_numeric_literal") &&
                spec.Values is [{ Id: "amount" } slot] && IsNumber(slot, longDuration) &&
                (!longDuration || slot.BaseValue == 99 && slot.Offset == 0 && spec.Flags.Contains("api_restricted") &&
                    LongDurationStatusVariant.IsEligible(spec));
        }

        (string Slot, string[] Flags) expected = (spec.Opcode, spec.Variant, spec.Target) switch
        {
            ("gain_block", "immediate", "self") => ("block", BlockFlags),
            ("draw_cards", "immediate", "self") => ("draw", DrawFlags),
            ("gain_energy", "immediate", "self") => ("energy", ["has_numeric_literal"]),
            ("gain_stars", "immediate", "self") => ("stars", ["count_unit_reference", "effect_family_stars", "has_numeric_literal", "star_gain_reference"]),
            ("heal", "immediate", "self") => ("amount", ["has_numeric_literal", "heal_reference", "leading_heal_reference"]),
            ("lose_hp", "immediate", "self") => ("hp_loss", ["has_numeric_literal"]),
            ("lose_hp", "immediate", "selected_enemy") => ("amount", ["has_numeric_literal", "event_enemy_reference", "requires_selected_enemy"]),
            ("lose_hp", "immediate", "random_enemy") => ("amount", ["has_numeric_literal", "random_enemy_reference"]),
            ("gain_energy", "next_turn", "self") => ("energy", ["delayed_effect", "has_numeric_literal"]),
            ("gain_block", "next_turn", "self") => ("block", ["delayed_effect", "block_reference", "has_numeric_literal"]),
            ("draw_cards", "next_turn", "self") => ("draw", ["delayed_effect", "count_unit_reference", "effect_family_draw", "has_numeric_literal"]),
            _ => ("", [])
        };
        return expected.Slot.Length != 0 && spec.Values is [var amount] && amount.Id == expected.Slot && IsNumber(amount, false) &&
            expected.Flags.All(spec.Flags.Contains) &&
            spec.Flags.Count == expected.Flags.Length + (spec.Flags.Contains("scalable_reward_wording") ? 1 : 0);
    }

    private static bool IsNumber(RuntimeValueSlot v, bool fixedDuration) => v is { Source: "fixed", Explicit: true, BaseValue: >= 0 } &&
        v.Upgradable != fixedDuration && (long)v.BaseValue + v.Offset is >= 0 and <= int.MaxValue;

    private static readonly string[] BlockFlags = ["block_reference", "has_numeric_literal", "immediate_block_gain", "printed_block_value"];
    private static readonly string[] DrawFlags = ["count_unit_reference", "draw_reference", "effect_family_draw",
        "has_numeric_literal", "leading_draw_reference", "legacy_direct_draw_center"];
    private static readonly HashSet<string> PowerFlags = new(StringComparer.Ordinal)
    {
        "has_numeric_literal", "scalable_reward_wording", "apply_status_reference", "dexterity_reference", "focus_reference",
        "doom_reference", "plating_reference", "strength_reference", "positive_strength_dexterity_reference", "legacy_enemy_strength_one",
        "this_turn_reference", "turn_start_reference", "block_reference", "all_enemies_reference", "requires_selected_enemy",
        "random_enemy_reference", "event_enemy_reference", "weak_reference", "vulnerable_reference", "fixed_99_enemy_status", "api_restricted"
    };
}
