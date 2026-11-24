using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.Attack;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.Damage;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.Translation;

// AA patches the game's AimPower hook. Solver supplies its own hook, so apply the same
// multiplier after that native mirror has enforced arrow, owner and latched-source rules.
[HarmonyPatch(typeof(AimPowerMirrors), nameof(AimPowerMirrors.ModifyDamageAdditive))]
internal static class FoolAimDamagePatch
{
    private static void Postfix(ModifyDamageMirrorContext c, ref decimal __result)
    {
        if (!BridgeBootstrap.IsReady || __result == 0 || c.CardSource?.Preview is not ChaosCardModel card) return;
        for (var index = 0; index < card.Generated.Operations.Count; index++)
            if (card.Generated.Operations[index].Template == "F:AimMultiplier")
                __result *= Math.Max(1, card.OperationAmount(index));
    }
}
