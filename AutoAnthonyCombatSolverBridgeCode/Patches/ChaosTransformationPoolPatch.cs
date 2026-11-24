using AutoAnthony.Patches;
using CombatSolver.Engine.InCombat.Extensions;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.Patches;

// Select the same active pool as AA's native factory patch, then let the solver
// retain its captured combat rules, branch RNG and prediction-owned card creation.
[HarmonyPatch(typeof(CombatCardGenerationExtensions), "TransformationOptionPool")]
internal static class ChaosTransformationPoolPatch
{
    private static void Postfix(ref CardPoolModel __result)
        => __result = CharacterPoolPatchRouting.ActivePoolFor(__result);
}
