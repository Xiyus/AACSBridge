using CombatSolver.HotKernel;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    private static void InstallTurnPhases(Harmony harmony) =>
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.DispatchPlayerTurnStartHooks)),
            transpiler: new(typeof(ChaosTurnRules), nameof(IncludeScheduledPlayerSetup)));

    // The native regular PlayerTurnStart pass filters by its stock power enum. Admit our
    // indexed power definitions there so their selections run in normal power order,
    // after the separate early pass and before the regular relic handlers.
    private static IEnumerable<CodeInstruction> IncludeScheduledPlayerSetup(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var getter = AccessTools.PropertyGetter(typeof(HotPowerDef), nameof(HotPowerDef.PowerId));
        var stock = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.IsAfterPlayerTurnStartPower));
        var dispatch = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.DispatchSinglePowerHook));
        int gates = 0, calls = 0;
        for (int i = 0; i < code.Count; i++)
        {
            var ins = code[i];
            if (ins.Calls(getter) && i + 1 < code.Count && code[i + 1].Calls(stock))
            {
                yield return CodeInstruction.Call(typeof(ChaosTurnRules), nameof(IsSetupDefinition)).MoveLabelsFrom(ins);
                i++;
                gates++;
                continue;
            }
            if (ins.Calls(dispatch))
            {
                ins.operand = AccessTools.DeclaredMethod(typeof(ChaosTurnRules), nameof(DispatchSetup));
                calls++;
            }
            yield return ins;
        }
        if (gates != 1 || calls != 1) throw new InvalidOperationException("CombatSolver's player turn setup pass changed");
    }
    private static bool IsSetupDefinition(HotPowerDef def) => IsRegistered(def) || HotCombatEngine.IsAfterPlayerTurnStartPower(def.PowerId);
    private static void DispatchSetup(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, int powerIdx, HotPowerDef def, ref HotHookArgs args)
    {
        if (IsRegistered(def))
        {
            if (s.Powers[powerIdx].Aux0 > 0) Dispatch(ref s,ref cold,rules,scratch,HotHookMask.AfterPlayerTurnStartEarly,powerIdx,null,ref args);
        }
        else HotCombatEngine.DispatchSinglePowerHook(ref s,ref cold,rules,scratch,hook,powerIdx,def,ref args);
    }
}
