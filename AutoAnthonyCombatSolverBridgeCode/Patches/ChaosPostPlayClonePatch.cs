using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using CombatSolver.Engine.Common;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.Patches;

// A simulation fork must preserve pending effects. AA's real-card cloning hook
// intentionally clears these fields, and remains unchanged for gameplay copies.
[HarmonyPatch(typeof(PredictionUtils), nameof(PredictionUtils.CloneCardStateForSimulation))]
internal static class ChaosPostPlayClonePatch
{
    private static void Postfix(CardModel source, CardModel __result)
    {
        if (!BridgeBootstrap.IsReady || !PostPlayMoveResolver.UsesDeferredMoves
            || source is not ChaosCardModel original || __result is not ChaosCardModel copy) return;
        PostPlayMoveResolver.CopyPendingMove(original, copy);
        if (original.TransformIntoAfterPlay is { } replacement)
            copy.SetPostPlayTransformation(PredictionUtils.CloneCardStateForSimulation(replacement));
    }
}
