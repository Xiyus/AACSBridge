using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay;
using MegaCrit.Sts2.Core.Models.Cards;

namespace AutoAnthonyCombatSolverBridge.Translation;

internal static class FoolRepeatResolver
{
    internal static bool IsOperation(GeneratorOperation operation) => operation.Template is
        "F:ForEachMelody" or "F:ForEachEnergyX" or "F:ForEachSadnessExhausted";

    internal static bool IsKind(string kind) => kind is "melody_types" or "energy_x_count" or "sadness_exhausted_by_this_card";

    internal static int Count(ChaosCardModel card, int index, CardOnPlayMirrorContext mirror, OperationResolutionState resolution)
    {
        switch (card.Generated.Operations[index].Template)
        {
            case "F:ForEachMelody":
                return ((SimulatedCombatState)mirror.CombatState).MelodyCount(card.Owner);
            case "F:ForEachEnergyX":
                return ChaosOperationExecutor.RuntimeSpecValue(card, index, "count", 0);
            case "F:ForEachSadnessExhausted":
                if (resolution.ExhaustedByOperation.Count == 0)
                    return mirror.Simulator.State.GetPlayerCombatState(card.Owner).Hand.Cards.Count(candidate => candidate.Preview is Sadness);
                var owner = card.Generated.Operations[index].Parameters.GetValueOrDefault("triggerIndex", -1);
                return resolution.ExhaustedByOperation.Where(pair => pair.Key >= 0 && pair.Key < index
                        && card.Generated.Operations[pair.Key].Parameters.GetValueOrDefault("triggerIndex", -1) == owner)
                    .OrderByDescending(pair => pair.Key)
                    .Select(pair => pair.Value.Count(candidate => candidate.Preview is Sadness)).FirstOrDefault();
            default:
                return 0;
        }
    }
}
