using AutoAnthony;
using CombatSolver;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.Card;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

internal static class FoolCardCostMirror
{
    internal static decimal Modify(ChaosCardModel card, ModifyEnergyCostInCombatMirrorContext context)
    {
        if (!context.Card.References(card)) return context.Cost;
        var current = (ChaosCardModel)context.Card.Preview;
        var combat = (SimulatedCombatState)context.CombatState;
        var reduction = 0;
        for (var index = 0; index < current.Generated.Operations.Count; index++)
        {
            var template = current.Generated.Operations[index].Template;
            if (template == "F:CostPerMelody")
                reduction += current.OperationAmount(index) * combat.MelodyCount(current.Owner);
            else if (template == "F:CostIfWahKi"
                && (combat.PlayedMelody(current.Owner, CardTag.Wah) || combat.PlayedMelody(current.Owner, CardTag.Ki)))
                reduction += current.OperationAmount(index);
        }
        return reduction > 0 ? Math.Max(0m, context.Cost - reduction) : context.Cost;
    }
}
