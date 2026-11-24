using AutoAnthony;
using CombatSolver;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Extensions;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;

namespace AutoAnthonyCombatSolverBridge.Translation.Handlers;

internal sealed class FoolGenerationHandler : IOperationHandler
{
    public string Describe => "愚者随机射击牌与塔罗牌";

    public string? ValidateSupport(OperationShape shape) =>
        shape.Spec is { Opcode: "fool_action", Variant: "randomshootfree" or "randomtarot", Target: "self",
            SourceZone: "none", DestinationZone: "none", CardFilter: "any" } ? null : "未适配的愚者生成规格";

    public void Execute(OperationExecutionContext context)
    {
        var count = context.ExecutableAmount;
        if (count <= 0) return;
        var mirror = context.Mirror;
        var combat = (SimulatedCombatState)mirror.CombatState;
        var owner = context.Card.Owner;
        var tarot = context.Shape.Spec.Variant == "randomtarot";
        IEnumerable<PredictedCard> Generate()
        {
            if (tarot)
            {
                var cards = combat.TarotPool.Where(ChaosOperationExecutor.CanBeRandomlyGeneratedInCombat).ToArray();
                if (cards.Length == 0) yield break;
                for (var i = 0; i < count; i++)
                    yield return PredictedCard.FromGenerated(combat.CreateCard(cards[mirror.Rng.CombatCardSelection.NextInt(cards.Length)], owner));
                yield break;
            }
            var pool = owner.Character.CardPool.GetUnlockedCards(owner.UnlockState, mirror.CardMultiplayerConstraint)
                .Where(card => card.Tags.Contains(CardTag.Shoot)).ToArray();
            if (pool.Length == 0)
                pool = ModelDb.Character<Fool>().CardPool.GetUnlockedCards(owner.UnlockState, mirror.CardMultiplayerConstraint)
                    .Where(card => card.Tags.Contains(CardTag.Shoot)).ToArray();
            foreach (var card in pool.Where(ChaosOperationExecutor.CanBeRandomlyGeneratedInCombat)
                .GetForCombat(owner, count, mirror.Rng.CombatCardGeneration, mirror.CardMultiplayerConstraint, combat.Rules))
                yield return card;
        }
        var upgrade = ChaosOperationExecutor.GeneratedCardsAreUpgraded(context.Card, context.Shape.OperationIndex);
        foreach (var generated in Generate())
        {
            if (upgrade && generated.Preview.IsUpgradable) generated.Upgrade();
            if (!tarot) generated.SetToFreeThisTurn();
            mirror.Simulator.AddGeneratedCardToCombat(generated, PileType.Hand, owner, resultKind: CardGenerationResultKind.Random);
            if (mirror.Simulator.HasPendingChoice) return;
        }
    }
}
