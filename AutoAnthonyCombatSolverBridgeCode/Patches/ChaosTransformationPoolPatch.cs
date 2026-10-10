using CombatSolver.Engine.InCombat.Extensions;
using HarmonyLib;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;

namespace AutoAnthonyCombatSolverBridge.Patches;

// AA 0.3.142 patches the default transformation-options lookup to use the active
// run pool. Solver's cached-options overload bypasses that lookup. Keep its RNG
// and generated-card semantics, but allow the native default-pool patch to run.
[HarmonyPatch(typeof(CombatCardGenerationExtensions), nameof(CombatCardGenerationExtensions.CreateRandomCardForTransform))]
internal static class ChaosTransformationPoolPatch
{
    private static bool Prefix(CardModel original, bool isInCombat, Rng rng, ref CardModel __result)
    {
        __result = CardFactory.CreateRandomCardForTransform(original, isInCombat, rng);
        return false;
    }
}
