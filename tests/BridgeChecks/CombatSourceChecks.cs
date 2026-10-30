using System.Reflection;
using System.Collections;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using AutoAnthonyCombatSolverBridge.Translation.Handlers;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

internal static class CombatSourceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var resolver = typeof(CompatibilityGuard).Assembly
            .GetType("AutoAnthonyCombatSolverBridge.Translation.CombatSourceCardResolver")!
            .GetMethod("SelectSource", BindingFlags.Static | BindingFlags.NonPublic)!;
        var exactSource = typeof(ChaosCompositePower).GetProperty("SourceCombatCard",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null;
        ChaosCardModel? Select(ChaosCardModel source, params ChaosCardModel[] candidates)
            => (ChaosCardModel?)resolver.Invoke(null, [source, candidates]);

        var source = MutableCard();
        var deck = MutableCard();
        var first = MutableCard();
        var second = MutableCard();
        source.DeckVersion = deck;
        first.DeckVersion = deck;
        second.DeckVersion = deck;
        check(ReferenceEquals(Select(source, first), first), "host source resolves a unique deck identity");
        check(ReferenceEquals(Select(source, first, second), exactSource ? null : first),
            "host source rejects ambiguous deck copies in AA 153 while preserving legacy selection");
        check(ReferenceEquals(Select(source), exactSource ? null : source),
            "missing host source does not mutate a detached receiver in AA 153");

        source.DeckVersion = null;
        check(ReferenceEquals(Select(source, first), exactSource ? null : first),
            "same-content card is not substituted for a missing host in AA 153");
        if (exactSource) CheckBindingsAndGrowth(check);
    }

    private static void CheckBindingsAndGrowth(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var solver = Assembly.Load("CombatSolver");
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!
            .SetValue(state, Empty("CombatSolver.SimulatedCombatState"));
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);

        var growthOperations = new[]
        {
            new GeneratorOperation("N:AllD", OperationScope.NonTargeted, "unused", new Dictionary<string, int>(), RuntimeSpec:
                new(1, "deal_damage", "all", "all_enemies", "none", "none", "any", [], [new("damage", 5)])),
            new GeneratorOperation("CL:IncreaseRollingDamage", OperationScope.Modifier, "unused", new Dictionary<string, int>(), RuntimeSpec:
                new(1, "template_modifier", "cl_increaserollingdamage", "self", "none", "none", "any", [], [new("amount", 3)]))
        };
        var live = MutableCard(growthOperations);
        var target = MutableCard(growthOperations);
        var decoy = MutableCard();
        var deck = MutableCard();
        live.Owner = target.Owner = decoy.Owner = player;
        target.DeckVersion = decoy.DeckVersion = deck;
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var predicted = Activator.CreateInstance(predictedType, [live, target])!;
        var decoyPrediction = Activator.CreateInstance(predictedType, [decoy, decoy])!;
        var pileType = solver.GetType("CombatSolver.Engine.Common.SimCardPile")!;
        object? hand = null;
        foreach (var (field, type) in new[] { ("_hand", PileType.Hand), ("_drawPile", PileType.Draw),
                     ("_discardPile", PileType.Discard), ("_exhaustPile", PileType.Exhaust), ("_playPile", PileType.Play) })
        {
            var cards = Array.CreateInstance(predictedType, type == PileType.Hand ? 2 : 0);
            if (cards.Length > 0) { cards.SetValue(decoyPrediction, 0); cards.SetValue(predicted, 1); }
            var pile = Activator.CreateInstance(pileType, [type, cards])!;
            playerState.GetType().GetField(field, fields)!.SetValue(playerState, pile);
            if (type == PileType.Hand) hand = pile;
        }
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        var resolve = typeof(CompatibilityGuard).Assembly
            .GetType("AutoAnthonyCombatSolverBridge.Translation.CombatSourceCardResolver")!
            .GetMethod("Resolve", BindingFlags.Static | BindingFlags.NonPublic)!;
        var autoPlaySource = typeof(AutoPlayHandler).GetMethod("LiveSource", BindingFlags.Static | BindingFlags.NonPublic)!;

        OperationExecutionContext Context(string template, string variant)
        {
            var spec = new OperationRuntimeSpec(1, "template_independent_action", variant, "self", "none", "none", "any", [], [new("amount", 3)]);
            var operation = new GeneratorOperation(template, OperationScope.Independent, "unused", new Dictionary<string, int>(), RuntimeSpec: spec);
            var source = MutableCard([operation]);
            source.Owner = player;
            source.DeckVersion = deck;
            mirror.GetType().GetProperty("Card")!.SetValue(mirror, Activator.CreateInstance(predictedType, [source, source]));
            var context = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, source, new OperationShape(0, operation.Scope, spec), null, true,
                    new OperationResolutionState { LastExhaustedAttackDamage = 7 }, 0m, null, false, false])!;
            typeof(OperationExecutionContext).GetProperty("HasTriggerSourceBinding")!.SetValue(context, true);
            typeof(OperationExecutionContext).GetProperty("TriggerSourceCard")!.SetValue(context, predicted);
            return context;
        }

        var bound = Context("I:IncreaseDamageThisCombat", "i_increasedamagethiscombat");
        check(ReferenceEquals(resolve.Invoke(null, [bound]), target), "explicit trigger source selects its branch preview among deck copies");
        check(ReferenceEquals(autoPlaySource.Invoke(null, [bound]), predicted),
            "automatic replay uses the explicit source among deck copies");
        new TemplateIndependentActionHandler().Execute(bound);
        check(target.ExtraDamage == 3 && bound.Card.ExtraDamage == 0 && decoy.ExtraDamage == 0 && live.ExtraDamage == 0,
            "combat damage growth updates only the bound simulated source");
        var exhausted = Context("I:AddExhaustedAttackDamage", "i_addexhaustedattackdamage");
        new MiscOperationHandler().Execute(exhausted);
        check(target.ExtraDamage == 10 && exhausted.Card.ExtraDamage == 0 && live.ExtraDamage == 0,
            "exhausted-attack damage growth updates only the bound simulated source");

        var growthSource = MutableCard(growthOperations);
        growthSource.Owner = player;
        growthSource.DeckVersion = deck;
        decoy.DeckVersion = null;
        var growthContext = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
            [mirror, growthSource, new OperationShape(1, OperationScope.Modifier, growthOperations[1].RuntimeSpec!),
                null, false, null, 0m, null, false, false])!;
        var support = typeof(CompatibilityGuard).Assembly.GetType("AutoAnthonyCombatSolverBridge.Translation.ChaosGrowthSupport")!;
        support.GetMethod("ExecuteGrowth", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [growthContext]);
        var growthProperty = typeof(ChaosCardModel).GetProperty("OperationDamageGrowth")!;
        check(((int[])growthProperty.GetValue(target)!).SequenceEqual(new[] { 0, 3 })
              && ((int[])growthProperty.GetValue(live)!).Length == 0
              && ((int[])growthProperty.GetValue(growthSource)!).Length == 0
              && ((int[])growthProperty.GetValue(decoy)!).Length == 0,
            "ordinary rolling growth without a power callback updates only the simulated source operation");
        decoy.DeckVersion = deck;

        hand!.GetType().GetMethod("Remove")!.Invoke(hand, [predicted]);
        check(resolve.Invoke(null, [bound]) is null, "removed explicit source cannot fall back to another deck copy");
        check(autoPlaySource.Invoke(null, [bound]) is null,
            "automatic replay does not replace a removed explicit source with a deck copy");
        new TemplateIndependentActionHandler().Execute(bound);
        new MiscOperationHandler().Execute(exhausted);
        check(target.ExtraDamage == 10 && bound.Card.ExtraDamage == 0 && exhausted.Card.ExtraDamage == 0 && decoy.ExtraDamage == 0,
            "both host-growth effects skip removed sources");
        typeof(OperationExecutionContext).GetProperty("TriggerSourceCard")!.SetValue(bound, null);
        check(resolve.Invoke(null, [bound]) is null, "missing explicit binding remains a no-op");
        hand.GetType().GetMethod("Add")!.Invoke(hand, [predicted]);
        typeof(CardModel).GetField("_owner", fields)!
            .SetValue(target, (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)));
        typeof(OperationExecutionContext).GetProperty("TriggerSourceCard")!.SetValue(bound, predicted);
        check(resolve.Invoke(null, [bound]) is null, "explicit source with a different owner is rejected");
    }

    private static TestChaosCard MutableCard(GeneratorOperation[]? operations = null)
    {
        var card = TestChaosCard.Create(operations ?? []);
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
        foreach (var field in typeof(ChaosCardModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                     .Where(field => field.FieldType == typeof(string))) field.SetValue(card, "");
        typeof(CardModel).GetField("_dynamicVars", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(card, new DynamicVarSet([]));
        typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(card, new Dictionary<int, int>());
        return card;
    }
}
