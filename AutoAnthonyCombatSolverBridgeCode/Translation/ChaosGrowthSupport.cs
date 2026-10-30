using System.Reflection;
using AutoAnthony;
using ChaosCardGenerator;

namespace AutoAnthonyCombatSolverBridge.Translation;

/// <summary>Optional native growth APIs. Cached delegates keep the legacy DLL loadable.</summary>
internal static class ChaosGrowthSupport
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly Func<ChaosCardModel, int, int>? DamageBonus =
        typeof(ChaosCardModel).GetMethod("OperationDamageBonus", Members)?.CreateDelegate<Func<ChaosCardModel, int, int>>();
    private static readonly Func<ChaosCardModel, int[]>? CardGrowth =
        typeof(ChaosCardModel).GetProperty("OperationDamageGrowth", Members)?.GetMethod?.CreateDelegate<Func<ChaosCardModel, int[]>>();
    private static readonly Action<ChaosCardModel, int, int>? IncreaseDamage =
        typeof(ChaosCardModel).GetMethod("IncreaseOperationDamage", Members)?.CreateDelegate<Action<ChaosCardModel, int, int>>();
    private static readonly Func<IReadOnlyList<GeneratorOperation>, int, int>? GrowthIndex =
        typeof(ChaosOperationExecutor).GetMethod("RollingGrowthDamageIndex", Members)?.CreateDelegate<Func<IReadOnlyList<GeneratorOperation>, int, int>>();
    private static readonly Func<IReadOnlyList<GeneratorOperation>, int, decimal, decimal, bool, decimal>? LegacyDamage =
        typeof(ChaosOperationExecutor).GetMethod("ResolveTriggeredRollingDamage", Members)?.CreateDelegate<Func<IReadOnlyList<GeneratorOperation>, int, decimal, decimal, bool, decimal>>();

    internal static bool UsesOperationGrowth => DamageBonus is not null && IncreaseDamage is not null && GrowthIndex is not null;
    internal static int[] GetOperationDamageGrowth(ChaosCardModel card) => CardGrowth?.Invoke(card) ?? [];
    internal static int OperationDamageBonus(ChaosCardModel card, int index) => DamageBonus?.Invoke(card, index) ?? 0;
    internal static void IncreaseOperationDamage(ChaosCardModel card, int index, int amount) => IncreaseDamage?.Invoke(card, index, amount);
    internal static int GrowthDamageIndex(IReadOnlyList<GeneratorOperation> operations, int index) => GrowthIndex?.Invoke(operations, index) ?? -1;
    internal static decimal ResolveLegacyTriggeredDamage(IReadOnlyList<GeneratorOperation> operations, int index,
        decimal printedDamage, decimal eventAmount, bool triggered) =>
        LegacyDamage?.Invoke(operations, index, printedDamage, eventAmount, triggered) ?? printedDamage;

    internal static void ExecuteGrowth(OperationExecutionContext context)
    {
        var index = GrowthDamageIndex(context.Card.Generated.Operations, context.Shape.OperationIndex);
        if (index < 0) return;
        var amount = context.ExecutableAmount;
        if (context.IncreaseTriggeredDamage is { } increase) increase(index, amount);
        else if (CombatSourceCardResolver.Resolve(context) is { } source) IncreaseOperationDamage(source, index, amount);
    }
}
