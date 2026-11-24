using AutoAnthony;
using CombatSolver;
using CombatSolver.Engine.InCombat.Mirrors.Hooks;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.Card;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.Death;
using CombatSolver.Engine.InCombat.Mirrors.Hooks.TurnStart;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

internal static class FoolCompositeEvents
{
    internal static void Register()
    {
        BeforeSideTurnStartMirrors.Registry.Register<ChaosCompositePower>((power, context) =>
        {
            if (context.Side != power.Owner.Side || !context.Participants.Contains(power.Owner)) return;
            var state = ChaosCompositePowerMirror.Read(context.Simulator, power);
            state.Snapshot.FoolFirstArrowDislodged = state.Snapshot.FoolAllMelodiesTriggered = false;
            state.Refresh();
        });
        ArrowMirrors.Impaled.Register<ChaosCompositePower>((power, context) =>
        {
            if (context.Impaled?.Applier == power.Owner)
                ChaosCompositePowerMirror.Fire(power, context.Simulator, "arrow_impaled",
                    eventCard: context.Source, eventCreature: context.Impaled.Owner);
        });
        ArrowMirrors.Dislodged.Register<ChaosCompositePower>((power, context) =>
        {
            if (context.Arrow?.owner.Creature != power.Owner || context.Impaled is null) return;
            var state = ChaosCompositePowerMirror.Read(context.Simulator, power);
            if (!TakeFirstDislodge(state.Snapshot)) return;
            state.Refresh();
            ChaosCompositePowerMirror.Fire(power, context.Simulator, "first_arrow_dislodged_each_turn",
                eventCard: context.Source, eventCreature: context.Impaled.Owner);
        });
        AfterDeathMirrors.Registry.Register<ChaosCompositePower>((power, context) =>
        {
            var combat = (SimulatedCombatState)context.CombatState;
            if (context.WasRemovalPrevented || context.Creature.Side == power.Owner.Side
                || combat.EffectivePowers().Any(p => p.Owner == context.Creature && !p.ShouldOwnerDeathTriggerFatal())) return;
            var state = ChaosCompositePowerMirror.Read(context.Simulator, power);
            var snapshot = state.Snapshot;
            var operations = snapshot.Definition.Card.Operations;
            for (var i = 0; i < operations.Count; i++)
            {
                if (snapshot.OwnerTurnEffectsExpired || operations[i].RuntimeSpec?.Trigger?.Kind != "next_non_minion_enemy_death_this_turn"
                    || !snapshot.OwnsOperation(i) || !ConsumeDeathTrigger(snapshot, i)) continue;
                state.Refresh();
                ChaosCompositePowerMirror.Fire(power, context.Simulator, "next_non_minion_enemy_death_this_turn",
                    onlyTrigger: i, eventCreature: context.Creature, eventCard: context.Source);
            }
            if (!snapshot.HasLiveEffects()) combat.SetPowerAmount(power, 0);
        });
    }

    internal static bool TakeFirstDislodge(ChaosCompositePower snapshot)
    {
        if (snapshot.FoolFirstArrowDislodged) return false;
        snapshot.FoolFirstArrowDislodged = true;
        return true;
    }

    internal static bool ConsumeDeathTrigger(ChaosCompositePower snapshot, int index)
    {
        if (snapshot.ConsumedFoolDeathTriggers.Contains(index)) return false;
        snapshot.ConsumedFoolDeathTriggers = [.. snapshot.ConsumedFoolDeathTriggers, index];
        return true;
    }

    internal static void AfterPlayed(ChaosCompositePower power, ChaosCompositePredictionState state, AfterCardPlayedMirrorContext context)
    {
        if (!state.Snapshot.OwnedOperations().Any(op => op.Template is "F:OnMelodyGained" or "F:OnWahGained"
            or "F:OnChoGained" or "F:OnAllMelodies")) return;
        var combat = (SimulatedCombatState)context.CombatState;
        GainedMelodies(state.Snapshot,
            tag => context.PreviewCard.Tags.Contains(tag) && combat.IsFirstMelodyPlay(context.CardPlay, tag),
            () => combat.MelodyCount(context.CardPlay.Player),
            kind =>
            {
                state.Refresh();
                ChaosCompositePowerMirror.Fire(power, context.Simulator, kind, context.CardPlay, eventCard: context.Card);
            });
    }

    internal static void GainedMelodies(ChaosCompositePower snapshot, Func<CardTag, bool> firstPlay,
        Func<int> melodyCount, Action<string> fire)
    {
        var gained = false;
        foreach (var tag in SimulatedCombatState.MelodyTags)
        {
            if (!firstPlay(tag)) continue;
            gained = true;
            fire("melody_gained");
            fire(tag switch { CardTag.Wah => "wah_melody_gained", CardTag.Cho => "cho_melody_gained", _ => "ki_melody_gained" });
        }
        if (gained && !snapshot.FoolAllMelodiesTriggered && melodyCount() == 3)
        {
            snapshot.FoolAllMelodiesTriggered = true;
            fire("all_melodies_gained");
        }
    }
}
