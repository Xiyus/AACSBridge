using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Mirrors.Hooks;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

/// <summary>Card-owned Fool hooks; their budgets belong to the prediction branch, not a composite power.</summary>
internal static class FoolCardEvents
{
    internal sealed class State : IPredictionStateForkable, IPredictionForkBoundary
    {
        public HashSet<int> Active { get; private set; } = [];
        public Dictionary<int, int> Activations { get; private set; } = [];
        public object Fork(PredictionForkContext context)
        {
            AssertForkable();
            return new State { Activations = new(Activations) };
        }
        public void AssertForkable()
        {
            if (Active.Count != 0) throw new InvalidOperationException("不能在本卡箭事件收益结算中 Fork。");
        }
    }

    internal static void Register<T>() where T : ChaosCardModel
    {
        ArrowMirrors.Shot.Register<T>((card, context) =>
        {
            if (context.Player != card.Owner || context.Arrow is null) return;
            var predicted = context.State.GetPlayerCombatState(card.Owner).FindCard(card);
            if (predicted?.GetPile(context.State)?.Type == PileType.Discard)
                Fire(context.Simulator, predicted, "F:WhileDiscardArrowShot", context.Source, null);
        });
        ArrowMirrors.Dislodged.Register<T>((card, context) =>
        {
            if (context.Impaled?.Applier != card.Owner.Creature || context.Source is not { } source || !source.References(card)) return;
            // Source is the actual prediction branch's card even when the hook receiver is its original.
            Fire(context.Simulator, source, "F:WhenThisDislodgesArrow", source, context.Impaled.Owner);
        });
    }

    internal static void ResetBudget(CombatPredictionSimulator simulator, bool choiceResume = false)
    {
        foreach (var (_, state) in simulator.StateStore.ReadEntries<State>())
        {
            if (!choiceResume) state.AssertForkable();
            state.Activations.Clear();
        }
    }

    private static void Fire(CombatPredictionSimulator simulator, PredictedCard predicted, string template,
        PredictedCard? eventCard, Creature? enemy)
    {
        if (predicted.Preview is not ChaosCardModel preview) return;
        var triggers = Enumerable.Range(0, preview.Generated.Operations.Count)
            .Where(index => preview.Generated.Operations[index].Template == template).ToArray();
        if (triggers.Length == 0) return;
        if (!BridgeBootstrap.IsReady) throw ChaosCompositePowerMirror.Unsupported("桥未完成初始化，拒绝本卡箭事件预测");
        if (simulator.HasPendingChoice) { simulator.RejectExecutionContinuation(); return; }
        foreach (var index in triggers)
        {
            var reason = ChaosCardExhaustMirror.Validate(preview, index);
            if (reason is not null) throw ChaosCompositePowerMirror.Unsupported(reason);
        }
        var state = simulator.StateStore.Get<State>(predicted.Original);
        var card = (ChaosCardModel)predicted.MutablePreview;
        foreach (var index in triggers)
        {
            if (!state.Active.Add(index)) continue;
            try
            {
                var count = state.Activations.GetValueOrDefault(index);
                if (count >= 20) continue; // ChaosAbilityTriggerLimiter.MaximumActivationsPerEffect
                state.Activations[index] = count + 1;
                var target = enemy;
                if (!ChaosClauseMirror.ResolveTarget(simulator, card, index, null, ref target)) continue;
                var play = new CardPlay
                {
                    Card = card, Player = card.Owner, Target = target, ResultPile = PileType.Discard,
                    Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                    IsAutoPlay = true, PlayIndex = 0, PlayCount = 1
                };
                if (!ChaosClauseMirror.Execute(simulator, predicted, card, play, index, new OperationResolutionState(),
                    eventCard, 0, target, powered: predicted.GetPile(simulator.State)?.Type.IsCombatPile() == true && card.Type != CardType.Power,
                    triggerSourceCard: predicted, hasTriggerSourceBinding: true)) return;
            }
            finally { state.Active.Remove(index); }
        }
    }
}
