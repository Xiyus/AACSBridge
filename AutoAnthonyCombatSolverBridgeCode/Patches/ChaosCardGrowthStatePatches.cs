using System.Reflection;
using System.Text;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using CombatSolver;
using CombatSolver.Engine.Common;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.Patches;

// BuildCardStateFingerprint calls this shared capture method before caching its result.
[HarmonyPatch]
internal static class ChaosCardGrowthFingerprintPatch
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(CombatBeamSolver),
        "CaptureCardStateFingerprintForTesting", [typeof(PredictedCard)])
        ?? throw new MissingMethodException("CombatBeamSolver.CaptureCardStateFingerprintForTesting");

    private static void Postfix(PredictedCard card, ref StateFingerprint __result)
    {
        if (!BridgeBootstrap.IsReady || card.Preview is not ChaosCardModel chaos) return;
        var growth = ChaosGrowthSupport.GetOperationDamageGrowth(chaos);
        if (growth.Length == 0 && chaos.ExtraDamage == 0 && chaos.ExtraBlock == 0 && chaos.ExtraAim == 0
            && chaos._requestedPostPlayPile is null && chaos._postPlayExhaustMovePile is null && chaos.TransformIntoAfterPlay is null) return;
        var key = new StateFingerprintBuilder();
        key.Add(__result.First);
        key.Add(__result.Second);
        key.Add("AA.CardGrowth");
        key.Add(chaos.ExtraDamage);
        key.Add(chaos.ExtraBlock);
        key.Add(chaos.ExtraAim);
        key.Add((int?)chaos._requestedPostPlayPile ?? -1);
        key.Add((int?)chaos._postPlayExhaustMovePile ?? -1);
        key.Add(chaos.TransformIntoAfterPlay?.GetType().FullName ?? "");
        key.Add(chaos.TransformIntoAfterPlay?.CurrentUpgradeLevel ?? 0);
        key.Add(growth.Length);
        foreach (var value in growth) key.Add(value);
        __result = key.Finish();
    }
}

[HarmonyPatch]
internal static class ChaosCardGrowthContinuationPatch
{
    private static MethodBase TargetMethod() => CompatibilityGuard.FindContinuationCardMethod(typeof(ContinuationStamp).Assembly)
        ?? throw new MissingMethodException("ContinuationStamp.AppendCard");

    private static void Postfix(StringBuilder text, CardModel card)
    {
        if (!BridgeBootstrap.IsReady || card is not ChaosCardModel chaos) return;
        var growth = ChaosGrowthSupport.GetOperationDamageGrowth(chaos);
        if (growth.Length != 0 || chaos.ExtraDamage != 0 || chaos.ExtraBlock != 0 || chaos.ExtraAim != 0
            || chaos._requestedPostPlayPile is not null || chaos._postPlayExhaustMovePile is not null || chaos.TransformIntoAfterPlay is not null)
            text.Append("/AA.CardGrowth=").Append(chaos.ExtraDamage).Append(':').Append(chaos.ExtraBlock)
                .Append(':').Append(chaos.ExtraAim).Append(':').Append((int?)chaos._requestedPostPlayPile ?? -1)
                .Append(':').Append((int?)chaos._postPlayExhaustMovePile ?? -1)
                .Append(':').Append(chaos.TransformIntoAfterPlay?.GetType().FullName)
                .Append(':').Append(chaos.TransformIntoAfterPlay?.CurrentUpgradeLevel ?? 0)
                .Append(":[").AppendJoin(',', growth).Append(']');
    }
}
