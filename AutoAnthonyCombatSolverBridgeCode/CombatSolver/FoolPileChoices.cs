using AutoAnthony;
using CombatSolver;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;
using AutoAnthonyCombatSolverBridge.Translation;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

internal static class FoolPileChoices
{
    internal static bool IsSelection(string variant) => variant is "drawshoottohand" or "discardshoottohand"
        or "discardtodrawtop" or "lookchoosediscard";

    internal static CardChoiceSpec? Build(CombatPredictionSimulator simulator, ChaosCardModel card,
        string variant, int count, OperationResolutionState resolution)
    {
        if (count <= 0) return null;
        var owner = simulator.State.GetPlayerCombatState(card.Owner);
        var draw = owner.DrawPile;
        if (variant == "lookchoosediscard")
        {
            if (draw.Cards.Count == 0) simulator.ShuffleIfNecessary(card.Owner);
            else if (draw.Cards.Count < count && owner.DiscardPile.Cards.Count > 0)
            {
                var original = draw.Cards.ToArray();
                simulator.Shuffle(card.Owner);
                if (!simulator.HasPendingChoice)
                    foreach (var held in original.Reverse())
                        if (held.GetPile(simulator.State) == draw) simulator.AddToPile(held, PileType.Draw, CardPilePosition.Top);
            }
            if (simulator.HasPendingChoice)
            {
                simulator.RejectExecutionContinuation();
                return null;
            }
            resolution.RevealedForChoice = draw.Cards.Take(count).ToArray();
        }
        return Choose(variant, count, variant is "discardshoottohand" or "discardtodrawtop" ? owner.DiscardPile.Cards : draw.Cards);
    }

    internal static CardChoiceSpec? Choose(string variant, int count, IReadOnlyList<PredictedCard> pile)
    {
        if (count <= 0) return null;
        var look = variant == "lookchoosediscard";
        var options = look ? pile.Take(count).ToList() : variant == "discardtodrawtop" ? pile.ToList()
            : pile.Where(c => c.Preview.Tags.Contains(CardTag.Shoot)).ToList();
        var wanted = Math.Min(look ? 1 : count, options.Count);
        if (wanted == 0) return null;
        var effect = variant == "discardtodrawtop" ? PlanChoiceEffect.MoveToDrawTop : PlanChoiceEffect.MoveToHand;
        return new CardChoiceSpec(effect, look || variant == "drawshoottohand" ? PileType.Draw : PileType.Discard,
            wanted, wanted, options, options, ReplacementValue: 0, IsImplicitAllSelection: options.Count == wanted);
    }

    internal static bool Apply(CombatPredictionSimulator simulator, ChaosCardModel card, string variant,
        PlanCardChoice choice, OperationResolutionState resolution)
    {
        var pile = simulator.State.GetPlayerCombatState(card.Owner).GetCardPile(choice.SourcePile)!;
        var selected = choice.Cards.Select(token => CardChoiceSupport.Find(pile.Cards, token)).ToArray();
        var look = variant == "lookchoosediscard";
        foreach (var item in selected)
        {
            if (item.GetPile(simulator.State) != pile) continue;
            simulator.AddToPile(item, variant == "discardtodrawtop" ? PileType.Draw : PileType.Hand,
                look ? CardPilePosition.Bottom : CardPilePosition.Top);
            if (simulator.HasPendingChoice) break;
        }
        if (look && !simulator.HasPendingChoice)
        {
            var remainder = resolution.RevealedForChoice.Except(selected).Where(c => c.GetPile(simulator.State) == pile).ToArray();
            if (remainder.Length != 0) simulator.Discard(remainder);
            resolution.RevealedForChoice = [];
        }
        if (simulator.HasPendingChoice) simulator.RejectExecutionContinuation();
        return !simulator.HasPendingChoice;
    }
}
