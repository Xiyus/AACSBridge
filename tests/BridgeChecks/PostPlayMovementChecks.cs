using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

internal static class PostPlayMovementChecks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic;

    internal static void Run(Action<bool, string> check)
    {
        var request = typeof(ChaosCardModel).GetMethod("RequestPostPlayMove", Fields);
        if (request is null) return;
        var bridge = typeof(OperationExecutionContext).Assembly;
        var passive = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardPassiveMirror")!;
        var result = passive.GetMethod("ResultLocation", Methods)!;
        var pending = typeof(ChaosCardModel).GetField("_requestedPostPlayPile", Fields)!;
        var afterExhaust = typeof(ChaosCardModel).GetField("_postPlayExhaustMovePile", Fields)!;
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(character => CharacterComponentCatalogs.Get(character).Atoms).ToArray();
        GeneratorOperation Op(string template)
        {
            var atom = atoms.First(atom => atom.Template == template);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var creature = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        foreach (var field in typeof(Player).GetFields(Fields).Where(field => field.FieldType == typeof(Creature))) field.SetValue(player, creature);
        var source = Catalog165Card.Create([Op("R:ReturnThisToHand"), Op("R:PutThisOnDraw")], GeneratedCardType.Skill, 1, player);
        CardLocation Location(ChaosCardModel card, PileType pile) => (CardLocation)result.Invoke(null,
            [card, new CardLocation(null!, pile, CardPilePosition.Bottom)])!;
        check(Location(source, PileType.Discard).pileType == PileType.Discard,
            "AA 165 return and draw operations do not change the result before they execute");
        request.Invoke(source, [PileType.Draw]);
        afterExhaust.SetValue(source, PileType.Hand);
        Location(source, PileType.Exhaust);
        check(pending.GetValue(source) is null && afterExhaust.GetValue(source) is null,
            "a new play clears stale requested and post-exhaust destinations");
        var transformation = Catalog165Card.Create([Op("F:TransformThisToSadness")], GeneratedCardType.Skill, 1, player);
        check(Location(transformation, PileType.Discard).pileType == PileType.Hand
            && Location(transformation, PileType.Exhaust).pileType == PileType.Exhaust,
            "Fool self transformation returns its default discard result to hand and preserves exhaustion");

        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", Fields)!.SetValue(state, Empty("CombatSolver.SimulatedCombatState"));
        var playersField = state.GetType().GetField("_playerCombatStates", Fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        var creaturesField = state.GetType().GetField("_creatures", Fields)!;
        var creatures = (IDictionary)Activator.CreateInstance(creaturesField.FieldType)!;
        creaturesField.SetValue(state, creatures);
        var creatureState = RuntimeHelpers.GetUninitializedObject(creatures.GetType().GetGenericArguments()[1]);
        creatureState.GetType().GetProperty("CurrentHp")!.SetValue(creatureState, 30);
        creatures.Add(creature, creatureState);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", Fields)!.SetValue(simulator, state);
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var live = Catalog165Card.Create(source.Generated.Operations.ToArray(), GeneratedCardType.Skill, 1, player);
        var predicted = Activator.CreateInstance(predictedType, [live, source])!;
        var piles = new Dictionary<PileType, object>();
        foreach (var (field, type) in new[] { ("_hand", PileType.Hand), ("_drawPile", PileType.Draw),
                     ("_discardPile", PileType.Discard), ("_exhaustPile", PileType.Exhaust), ("_playPile", PileType.Play) })
        {
            var cards = Array.CreateInstance(predictedType, type == PileType.Play ? 1 : 0);
            if (cards.Length > 0) cards.SetValue(predicted, 0);
            var pile = Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [type, cards])!;
            playerState.GetType().GetField(field, Fields)!.SetValue(playerState, pile);
            piles.Add(type, pile);
        }
        bool In(PileType type) => ((IEnumerable)piles[type].GetType().GetProperty("Cards")!.GetValue(piles[type])!).Cast<object>().Contains(predicted);
        void Put(PileType type)
        {
            foreach (var pile in piles.Values) pile.GetType().GetMethod("Remove")!.Invoke(pile, [predicted]);
            piles[type].GetType().GetMethod("Add")!.Invoke(piles[type], [predicted]);
        }
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        mirror.GetType().GetProperty("Card")!.SetValue(mirror, predicted);
        CardPlay Play(PileType resultPile = PileType.Discard, int index = 0, int count = 1) => new()
        {
            Card = source, Player = player, Target = null, Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
            PlayIndex = index, PlayCount = count, IsAutoPlay = false, ResultPile = resultPile
        };
        mirror.GetType().GetProperty("CardPlay")!.SetValue(mirror, Play());
        OperationExecutionContext Context(int index, bool triggered = false) =>
            (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, source, new OperationShape(index, source.Generated.Operations[index].Scope,
                    source.Generated.Operations[index].RuntimeSpec!), null, triggered, new OperationResolutionState(), 0m, null, false, false])!;
        void Execute(int index, bool triggered = false)
        {
            var context = Context(index, triggered);
            var handler = OperationHandlerRegistry.Instance.TryGet(OperationKey.FromSpec(context.Shape.Spec));
            check(handler is not null, "deferred movement has an executable handler: " + context.Operation.Template);
            handler!.Execute(context);
        }
        var apply = bridge.GetType("AutoAnthonyCombatSolverBridge.Translation.PostPlayMoveResolver")!.GetMethod("Apply", Methods)!;
        void Apply(CardPlay play) => apply.Invoke(null, [simulator, predicted, play]);
        var harmony = new Harmony("aa_bridge_postplay_movement");
        harmony.Patch(simulator.GetType().GetMethod("GetMaxHandSize")!,
            prefix: new HarmonyMethod(typeof(PostPlayMovementChecks).GetMethod(nameof(MaxHand), Methods)!));
        try
        {
            Apply(Play());
            check(In(PileType.Play), "an unexecuted conditional return leaves the original play destination unchanged");
            Execute(0); Execute(1);
            check(Equals(pending.GetValue(source), PileType.Draw) && pending.GetValue(live) is null && In(PileType.Play),
                "last executed post-play request wins and mutates only the branch preview");
            Apply(Play(index: 0, count: 2));
            check(In(PileType.Play), "post-play movement waits for the last play in a repeated series");
            Apply(Play(index: 1, count: 2));
            check(In(PileType.Draw), "the last repeated play moves the actual simulated card to draw");
            Put(PileType.Play);
            Execute(1); Execute(0);
            Apply(Play(PileType.Exhaust));
            check(In(PileType.Play) && Equals(afterExhaust.GetValue(source), PileType.Hand),
                "an exhaust result queues the last requested movement until the exhaust hook");
            Put(PileType.Exhaust);
            passive.GetMethod("ExhaustMove", Methods)!.Invoke(null, [simulator, predicted, false]);
            check(In(PileType.Hand) && afterExhaust.GetValue(source) is null,
                "the exhaust hook completes the deferred move and clears its pending destination");
            Put(PileType.Play);
            typeof(ChaosCardModel).GetMethod("SetPostPlayTransformation", Fields)!.Invoke(source, [transformation]);
            Execute(1); Apply(Play());
            check(In(PileType.Play), "a scheduled transformation has priority over a requested post-play move");
            typeof(ChaosCardModel).GetMethod("SetPostPlayTransformation", Fields)!.Invoke(source, [null]);
            Put(PileType.Discard);
            Execute(0, triggered: true);
            check(In(PileType.Hand), "triggered movement relocates the actual source immediately outside the play pile");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static bool MaxHand(ref int __result) { __result = 10; return false; }
}
