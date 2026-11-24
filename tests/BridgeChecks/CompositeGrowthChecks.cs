using System.Reflection;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Models;

internal static class CompositeGrowthChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var growth = typeof(ChaosCompositePower).GetProperty("RollingDamageGrowth");
        if (growth is null) return; // Schema 5 has no per-operation growth state.
        var power = new ChaosCompositePower();
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
        growth.SetValue(power, new[] { 1, 4, 3, 6 });
        var stateType = typeof(OperationExecutionContext).Assembly
            .GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCompositePredictionState")!;
        object? state = null;
        try { state = Activator.CreateInstance(stateType, power); }
        catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException) { }
        check(state is not null, "composite root accepts installed per-operation growth schema");
        var snapshot = (ChaosCompositePower)stateType.GetProperty("Snapshot")!.GetValue(state)!;
        var fork = stateType.GetMethod("Fork")!.Invoke(state, [null])!;
        var forkSnapshot = (ChaosCompositePower)stateType.GetProperty("Snapshot")!.GetValue(fork)!;
        var deaths = typeof(ChaosCompositePower).GetProperty("ConsumedFoolDeathTriggers");
        if (deaths is not null)
        {
            var tail = stateType.GetProperty("SchemaExtensionHash")!;
            var originalHash = tail.GetValue(state);
            deaths.SetValue(forkSnapshot, new[] { 1, 4 });
            stateType.GetMethod("Refresh")!.Invoke(fork, null);
            check(!Equals(originalHash, tail.GetValue(fork)) && ((int[])deaths.GetValue(snapshot)!).Length == 0,
                "schema 8 consumed triggers affect branch identity and are fork isolated");
            var previous = tail.GetValue(fork);
            typeof(ChaosCompositePower).GetProperty("FoolFirstArrowDislodged")!.SetValue(forkSnapshot, true);
            stateType.GetMethod("Refresh")!.Invoke(fork, null);
            check(!Equals(previous, tail.GetValue(fork)), "schema 8 first-arrow state changes the search key");
        }
        var childGrowth = (int[])growth.GetValue(forkSnapshot)!;
        childGrowth[3] = 9;
        stateType.GetMethod("Refresh")!.Invoke(fork, null);
        check(((int[])growth.GetValue(power)!)[3] == 6 && ((int[])growth.GetValue(snapshot)!)[3] == 6,
            "secondary rolling growth mutation is isolated from root and sibling snapshots");
        check(snapshot.RollingDamage == forkSnapshot.RollingDamage,
            "secondary growth fixture leaves the legacy primary damage scalar unchanged");
        var hash = stateType.GetProperty("GrowthHash")!;
        check(!Equals(hash.GetValue(state), hash.GetValue(fork)),
            "secondary operation growth changes the registered composite state key");

        var card = TestChaosCard.Create([]);
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
        stateType.GetMethod("ApplyGrowth", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [forkSnapshot, card]);
        var cardGrowth = typeof(ChaosCardModel).GetProperty("OperationDamageGrowth")!;
        check(((int[])cardGrowth.GetValue(card)!).SequenceEqual(new[] { 1, 4, 3, 9 }),
            "trigger source receives all per-operation growth from its current branch");
        ((int[])cardGrowth.GetValue(card)!)[3] = 12;
        check(((int[])growth.GetValue(forkSnapshot)!)[3] == 9,
            "temporary trigger card growth cannot mutate the owning composite snapshot");

        GeneratorOperation Op(string template, string opcode, string variant, string slot, int value, int trigger,
            OperationScope scope = OperationScope.NonTargeted) => new(template, scope, "unused",
                new Dictionary<string, int> { ["triggerIndex"] = trigger }, RuntimeSpec:
                new(1, opcode, variant, "self", "none", "none", "any", [], [new(slot, value)]));
        var operations = new[]
        {
            Op("A:whenCardPlayed", "trigger", "event", "amount", 0, -1, OperationScope.AbilityTrigger),
            Op("N:AllD", "deal_damage", "all", "damage", 5, 0),
            Op("CL:IncreaseRollingDamage", "template_modifier", "cl_increaserollingdamage", "amount", 3, 0, OperationScope.Modifier),
            Op("A:whenCardPlayed", "trigger", "event", "amount", 0, -1, OperationScope.AbilityTrigger),
            Op("N:AllD", "deal_damage", "all", "damage", 7, 3),
            Op("CL:IncreaseRollingDamage", "template_modifier", "cl_increaserollingdamage", "amount", 3, 3, OperationScope.Modifier)
        };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var definition = typeof(ChaosCardModel).GetProperty("Definition", members)!.GetValue(TestChaosCard.Create(operations));
        typeof(ChaosCompositePower).GetField("_cachedDefinition", members)!.SetValue(forkSnapshot, definition);
        growth.SetValue(forkSnapshot, Array.Empty<int>());
        forkSnapshot.RollingDamage = 13;
        stateType.GetMethod("PrepareGrowth", members)!.Invoke(fork, null);
        check(((int[])growth.GetValue(forkSnapshot)!).SequenceEqual(new[] { 1, 8 }),
            "legacy primary rolling total migrates into only its damage operation growth");
        stateType.GetMethod("IncreaseGrowth", members)!.Invoke(fork, [4, 3]);
        check(((int[])growth.GetValue(forkSnapshot)!).SequenceEqual(new[] { 1, 8, 4, 3 }) && forkSnapshot.RollingDamage == 13,
            "secondary rolling operation grows independently without changing the primary total");
    }
}
