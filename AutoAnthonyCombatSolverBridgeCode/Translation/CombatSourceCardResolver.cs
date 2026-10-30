using AutoAnthony;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.Translation;

// Delayed triggers execute through a detached card. AA 0.3.153 binds the actual
// source explicitly; without that binding only a unique deck identity is safe.
internal static class CombatSourceCardResolver
{
    internal static ChaosCardModel? Resolve(OperationExecutionContext context)
    {
        var simulator = context.Mirror.Simulator;
        var source = context.Card;
        if (ChaosGrowthSupport.UsesOperationGrowth && context.HasTriggerSourceBinding)
        {
            if (context.TriggerSourceCard?.Preview is not ChaosCardModel bound
                || bound.Owner != source.Owner || bound.HasBeenRemovedFromState) return null;
            var current = simulator.State.FindCard(bound);
            return current is null ? null : (ChaosCardModel)current.MutablePreview;
        }
        var predicted = simulator.State.FindCard(source);
        if (predicted?.GetPile(simulator.State)?.Type.IsCombatPile() == true)
            return (ChaosCardModel)predicted.MutablePreview;
        var candidates = simulator.State.GetPlayerCombatState(source.Owner).AllCards
            .Where(card => card.Preview is ChaosCardModel && card.GetPile(simulator.State)?.Type.IsCombatPile() == true).ToList();
        var selected = SelectSource(source, candidates.Select(card => (ChaosCardModel)card.Preview).ToArray());
        if (selected is null) return null;
        var wrapper = candidates.FirstOrDefault(card => ReferenceEquals(card.Preview, selected));
        return wrapper is null ? source : (ChaosCardModel)wrapper.MutablePreview;
    }

    internal static ChaosCardModel? SelectSource(ChaosCardModel source, IReadOnlyList<ChaosCardModel> candidates)
    {
        if (source.DeckVersion is { } deck)
        {
            var matches = candidates.Where(card => ReferenceEquals(card.DeckVersion, deck));
            if (ChaosGrowthSupport.UsesOperationGrowth)
            {
                var exact = matches.Take(2).ToArray();
                return exact.Length == 1 ? exact[0] : null;
            }
            var byDeck = matches.FirstOrDefault();
            if (byDeck is not null) return byDeck;
        }
        if (ChaosGrowthSupport.UsesOperationGrowth) return null;
        return candidates.FirstOrDefault(card => card.Definition.Slot == source.Definition.Slot
            && card.RuntimeProfileId == source.RuntimeProfileId
            && card.EffectiveDefinitionPayload == source.EffectiveDefinitionPayload) ?? source;
    }
}
