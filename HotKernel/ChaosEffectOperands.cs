using System.Runtime.CompilerServices;
using ChaosCardGenerator;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosEffectOperands
{
    private static readonly ConditionalWeakTable<OperationRuntimeSpec,string> Layouts = new();
    internal static bool Same(OperationRuntimeSpec actual, OperationRuntimeSpec expected) => Describe(actual) == Describe(expected);

    // Rolled values belong to each card instance. Operand order is observable in the executor.
    internal static string Describe(OperationRuntimeSpec spec) => Layouts.GetValue(spec, s =>
    {
        s.Validate();
        var flags = string.Join(',', s.Flags.Where(f => f != "scalable_reward_wording").Order(StringComparer.Ordinal));
        var slots = string.Join(',', s.Values.Select(v => $"{v.Id}:{v.Source}:{(v.Upgradable ? 1 : 0)}:{(v.Explicit ? 1 : 0)}"));
        return string.Join('|', s.SchemaVersion, s.Opcode, s.Variant, s.Target, s.SourceZone, s.DestinationZone,
            s.CardFilter, flags, slots, s.Condition is {} c ? $"{c.Kind}:{c.Subject}:{c.ValueSlot}" : "",
            s.Trigger is {} t ? $"{t.Kind}:{t.Lifetime}:{t.ThresholdSlot}:{t.DurationSlot}" : "");
    });
}
