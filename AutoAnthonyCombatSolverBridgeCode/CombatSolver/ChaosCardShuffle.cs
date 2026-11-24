using CombatSolver.Engine.Common;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Random;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

internal static class ChaosCardShuffle
{
    internal static List<PredictedCard> StableShuffle(this List<PredictedCard> cards, Rng rng)
    {
        // Match native CardModel.StableShuffle, including duplicate-card comparisons
        // and the single parent RNG draw used to seed UnstableShuffle.
        cards.Sort((left, right) => left.Preview.CompareTo(right.Preview));
        return cards.UnstableShuffle(rng);
    }
}
