using System.Reflection;
using AutoAnthony;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.Translation;

// Newer AA resolves the last executed request after the final play, rather than
// inferring a destination from the card's templates before any condition runs.
internal static class PostPlayMoveResolver
{
    private static readonly FieldInfo? RequestedPile = typeof(ChaosCardModel)
        .GetField("_requestedPostPlayPile", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Action<ChaosCardModel, PileType>? RequestMove = typeof(ChaosCardModel)
        .GetMethod("RequestPostPlayMove", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(PileType)])
        ?.CreateDelegate<Action<ChaosCardModel, PileType>>();

    internal static bool UsesDeferredMoves => RequestedPile is not null && RequestMove is not null;

    internal static void Reset(ChaosCardModel card) => RequestedPile?.SetValue(card, null);

    internal static void CopyPendingMove(ChaosCardModel source, ChaosCardModel copy)
        => RequestedPile?.SetValue(copy, RequestedPile.GetValue(source));

    internal static void Request(OperationExecutionContext context, PileType destination)
    {
        if (!UsesDeferredMoves) return;
        if (!context.IsTriggered)
        {
            RequestMove!(context.Card, destination);
            return;
        }
        var simulator = context.Mirror.Simulator;
        if (CombatSourceCardResolver.Resolve(context) is not { } source || simulator.State.FindCard(source) is not { } predicted) return;
        var pile = predicted.GetPile(simulator.State)?.Type;
        if (pile == PileType.Play) RequestMove!((ChaosCardModel)predicted.MutablePreview, destination);
        else if (pile?.IsCombatPile() == true) simulator.AddToPile(predicted, destination, CardPilePosition.Top);
    }

    internal static void Apply(CombatPredictionSimulator simulator, PredictedCard predicted, CardPlay play)
    {
        if (!UsesDeferredMoves || !predicted.References(play.Card) || !play.IsLastInSeries
            || predicted.Preview.TransformIntoAfterPlay is not null
            || predicted.GetPile(simulator.State)?.Type != PileType.Play
            || RequestedPile!.GetValue(predicted.Preview) is not PileType destination) return;
        if (play.ResultPile == PileType.Exhaust)
            ((ChaosCardModel)predicted.MutablePreview)._postPlayExhaustMovePile = destination;
        else if (play.ResultPile is PileType.Hand or PileType.Draw or PileType.Discard)
            simulator.AddToPile(predicted, destination, destination == PileType.Draw ? CardPilePosition.Top : CardPilePosition.Bottom);
    }
}
