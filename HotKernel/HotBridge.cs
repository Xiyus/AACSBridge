using AutoAnthony;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

public static class HotBridge
{
    public static void Initialize()
    {
        const string owner = "AutoAnthonyCombatSolverBridge.HotKernel";
        var harmony = new Harmony(owner);
        var log = new Logger("AutoAnthonyCombatSolverBridge", LogType.Generic);
        try
        {
            var schema = typeof(OperationRuntimeSpec).GetField(nameof(OperationRuntimeSpec.CurrentSchemaVersion));
            if (schema?.IsLiteral != true || schema.GetRawConstantValue() is not 1)
                throw new NotSupportedException("AutoAnthony RuntimeSpec 需要 schema 1。");
            HotPatchScope.Run(harmony, () =>
            {
                ChaosEvokeText.Install(harmony);
                ChaosHotImport.Install(harmony);
                BackendGate.Install(harmony, ChaosHotImport.CanImport);
            });
            var solver = typeof(global::CombatSolver.HotKernel.HotCardDef).Assembly;
            var aa = typeof(ChaosCardModel).Assembly;
            log.Info($"[AA-CS Bridge] HotKernel 适配已登记。AutoAnthony MVID {aa.ManifestModule.ModuleVersionId}，CombatSolver {solver.GetName().Version} MVID {solver.ManifestModule.ModuleVersionId}。");
        }
        catch (Exception failure)
        {
            log.Error($"[AA-CS Bridge] 安装预测补丁失败。{failure}");
            throw;
        }
    }
}
