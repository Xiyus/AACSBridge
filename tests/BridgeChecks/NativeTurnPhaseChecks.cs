using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

internal static class NativeTurnPhaseChecks
{
    private static IReadOnlyList<PowerModel> _powers = [];
    private static int _applications;

    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var solver = Assembly.Load("CombatSolver");
        var combatType = solver.GetType("CombatSolver.SimulatedCombatState")!;
        var combat = RuntimeHelpers.GetUninitializedObject(combatType);
        var stateType = solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState")!;
        var state = RuntimeHelpers.GetUninitializedObject(stateType);
        stateType.GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var simulatorType = solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator")!;
        var simulator = RuntimeHelpers.GetUninitializedObject(simulatorType);
        simulatorType.GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        PowerModel Power(Type type, int amount)
        {
            var power = (PowerModel)RuntimeHelpers.GetUninitializedObject(type);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
            typeof(PowerModel).GetField("_owner", fields)!.SetValue(power, owner);
            typeof(PowerModel).GetField("_amount", fields)!.SetValue(power, amount);
            return power;
        }
        _powers = [Power(typeof(ChaosCompositePower), 0), Power(typeof(PrepTimePower), 2)];
        _applications = 0;
        var harmony = new Harmony("aa_bridge_native_turn_phase_check");
        harmony.Patch(combatType.GetMethod("EffectivePowers")!, prefix: new HarmonyMethod(typeof(NativeTurnPhaseChecks).GetMethod(nameof(Powers))!));
        harmony.Patch(combatType.GetMethod("CanReceivePredictedPowers", fields)!,
            prefix: new HarmonyMethod(typeof(NativeTurnPhaseChecks).GetMethod(nameof(CaptureApply))!));
        try
        {
            // A zero-amount Chaos entry activates the mixed-list bridge while avoiding
            // an unrelated Chaos trigger fixture; PrepTime remains an active native power.
            var bridgePhase = typeof(OperationExecutionContext).Assembly
                .GetType("AutoAnthonyCombatSolverBridge.Patches.ChaosOrderedSideStartPatch")!
                .GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)!;
            bridgePhase.Invoke(null, [simulator, combat, owner, false]);
            var nativePhase = solver.GetType("CombatSolver.TurnStartPowerSupport")!.GetMethod("TriggerAfterSideTurnStart")!;
            var playerSide = Enum.ToObject(nativePhase.GetParameters()[2].ParameterType, 1);
            nativePhase.Invoke(null, [simulator, combat, playerSide, new[] { owner }]);
            check(_applications == 1,
                $"mixed Chaos and PrepTime grants Vigor once in the native 0.51.9 turn phase (applications={_applications})");
        }
        finally { harmony.UnpatchAll(harmony.Id); _powers = []; }
    }

    public static bool Powers(ref IReadOnlyList<PowerModel> __result) { __result = _powers; return false; }
    public static bool CaptureApply(ref bool __result) { _applications++; __result = false; return false; }
}
