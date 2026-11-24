using AutoAnthonyCombatSolverBridge.CombatSolver;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;
using CardTag = MegaCrit.Sts2.Core.Entities.Cards.CardTag;

namespace AutoAnthonyCombatSolverBridge.Translation.Handlers;

public sealed class FoolOperationHandler : IOperationHandler
{
    public string Describe => "愚者即时能力、衍生卡、箭槽与消耗";

    public string? ValidateSupport(OperationShape shape)
    {
        var spec = shape.Spec;
        if (spec.Opcode != "fool_action" || spec.SourceZone != "none" || spec.DestinationZone != "none"
            || spec.CardFilter != "any") return "愚者操作形状未适配";
        return (spec.Variant, spec.Target) switch
        {
            ("createsadness" or "createjoy" or "arrowslots" or "stretchfromdamage" or "splashdamage"
                or "transformsadnesstojoy" or "exhaustsadness" or "exhaustshoot" or "createtheshot"
                or "refundstretch" or "transformthistosadness" or "increaseaimrun", "self") => null,
            ("dislodge", "selected_enemy") => null,
            _ => "愚者操作未适配"
        };
    }

    public void Execute(OperationExecutionContext context)
    {
        var simulator = context.Mirror.Simulator;
        var combat = (SimulatedCombatState)context.Mirror.CombatState;
        var owner = context.Card.Owner;
        switch (context.Shape.Spec.Variant)
        {
            case "createsadness":
            case "createjoy":
                ChaosDerivativeMirror.Add(simulator, context.Card, context.Shape.OperationIndex,
                    PileType.Hand, context.ExecutableAmount);
                return;
            case "createtheshot":
            {
                var source = FoolComponentRules.FindTheShotExhaustSource(context.Card.Generated.Operations,
                    context.Shape.OperationIndex, ultimateChaos: true);
                var exhaustedCount = context.Resolution?.ExhaustedByOperation.GetValueOrDefault(source)?.Count ?? 0;
                var predicted = PredictedCard.FromGenerated(combat.CreateCard<TheShot>(owner));
                var shot = (TheShot)predicted.MutablePreview;
                shot.DynamicVars.ExtraDamage.BaseValue = context.ExecutableAmount;
                if (ChaosOperationExecutor.DerivativeIsUpgraded(context.Card, context.Shape.OperationIndex) && shot.IsUpgradable)
                    predicted.Upgrade();
                shot.BuffFromFlorescence(exhaustedCount);
                simulator.AddGeneratedCardToCombat(predicted, PileType.Hand, owner, resultKind: CardGenerationResultKind.Fixed);
                return;
            }
            case "arrowslots":
                for (var index = 0; index < context.ExecutableAmount; index++)
                    simulator.State.GetPlayerCombatState(owner).GainArrowSlot();
                return;
            case "stretchfromdamage":
                if (context.Resolution is { LastDamageDealt: > 0 } resolved)
                    PowerApplicationResolver.Apply(combat, typeof(StretchPower), owner.Creature,
                        resolved.LastDamageDealt, owner.Creature, context.Card);
                return;
            case "refundstretch":
                if (context.Resolution is { StretchAtPlayStart: > 0 } start)
                    PowerApplicationResolver.Apply(combat, typeof(StretchPower), owner.Creature,
                        start.StretchAtPlayStart, owner.Creature, context.Card);
                return;
            case "transformthistosadness":
                if (context.Mirror.CardPlay.IsLastInSeries && !context.IsTriggered)
                {
                    context.Card.SetPostPlayTransformation(combat.CreateCard<Sadness>(owner));
                    PostPlayMoveResolver.Request(context, PileType.Hand);
                }
                return;
            case "increaseaimrun":
                if (CombatSourceCardResolver.Resolve(context) is { } sourceCard)
                    sourceCard.ExtraAim += context.ExecutableAmount;
                return;
            case "splashdamage":
                foreach (var enemy in combat.HittableEnemies.Where(enemy => enemy != context.Target).ToArray())
                {
                    simulator.Damage([enemy], context.Resolution?.LastDamageDealt ?? 0, ValueProp.Unpowered,
                        owner.Creature, context.Mirror.Card, context.Mirror.CardPlay);
                    if (simulator.HasPendingChoice) return;
                }
                return;
            case "dislodge":
                if (context.Target is not { } target || simulator.State.GetCreature(target).IsDead) return;
                var count = combat.EffectivePowers().OfType<ImpaledPower>()
                    .Count(power => power.Owner == target && power.Applier == owner.Creature);
                for (var index = 0; index < count; index++)
                {
                    simulator.DislodgeArrow(target, owner, context.Mirror.Card);
                    if (simulator.HasPendingChoice) return;
                }
                return;
            case "transformsadnesstojoy":
            {
                var candidates = context.Mirror.OwnerState.Hand.Cards.Where(card => card.Preview is Sadness).ToList();
                var selected = new List<PredictedCard>();
                var amount = context.ExecutableAmount;
                while (selected.Count < amount && candidates.Count > 0)
                {
                    var index = context.Mirror.Rng.CombatCardSelection.NextInt(candidates.Count);
                    selected.Add(candidates[index]);
                    candidates.RemoveAt(index);
                }
                if (selected.Count > 0) ChaosDerivativeMirror.Transform(simulator, context.Card, context.Shape.OperationIndex, selected);
                return;
            }
            case "exhaustsadness":
            case "exhaustshoot":
            {
                var candidates = context.Shape.Spec.Variant == "exhaustsadness"
                    ? context.Mirror.OwnerState.Hand.Cards.Where(card => card.Preview is Sadness).ToArray()
                    : context.Mirror.OwnerState.AllCards.Where(card => card.GetPile(simulator.State)?.Type != PileType.Exhaust
                        && card.Preview.Tags.Contains(CardTag.Shoot)).ToArray();
                var exhausted = new List<PredictedCard>();
                if (context.Resolution is { } state) state.ExhaustedByOperation[context.Shape.OperationIndex] = exhausted;
                foreach (var card in candidates)
                {
                    if (card.GetPile(simulator.State) is not { } pile || pile.Type == PileType.Exhaust) continue;
                    simulator.Exhaust(card);
                    if (card.GetPile(simulator.State)?.Type == PileType.Exhaust)
                    {
                        exhausted.Add(card);
                        context.Resolution?.ExhaustedByCard.Add(card);
                    }
                    if (simulator.HasPendingChoice) return;
                }
                return;
            }
            default:
                throw new UnsupportedRuntimeSpecException(context.Shape.Spec.Opcode, context.Shape.Spec.Variant);
        }
    }
}
