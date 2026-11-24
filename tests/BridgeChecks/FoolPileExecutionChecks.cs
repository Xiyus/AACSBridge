using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;

// Exercises the real Build/Apply, Shuffle, AddToPile and Discard implementations.
// Combat liveness, hand capacity, non-Sly keywords and external hooks are fixture boundaries.
internal static class FoolPileExecutionChecks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Methods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Assembly Solver = Assembly.Load("CombatSolver");
    private static readonly Type Predicted = Solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
    private static readonly Type Simulator = Solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator")!;
    private static readonly Type Choices = typeof(OperationExecutionContext).Assembly.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.FoolPileChoices")!;
    private static int _maxHand = 10;
    private static bool _pending;
    private static Action? _afterShuffle;
    private static Action? _afterDiscard;

    internal static void Run(Action<bool, string> check)
    {
        var harmony = new Harmony("aa_bridge_fool_pile_execution");
        void Patch(MethodInfo target, string prefix) => harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(FoolPileExecutionChecks).GetMethod(prefix, Methods)!));
        Patch(Simulator.GetProperty("IsEnding")!.GetMethod!, nameof(NotEnding));
        Patch(Simulator.GetProperty("IsOverOrEnding")!.GetMethod!, nameof(NotEnding));
        Patch(Simulator.GetMethod("GetMaxHandSize")!, nameof(MaxHand));
        Patch(Simulator.GetProperty("HasPendingChoice")!.GetMethod!, nameof(Pending));
        Patch(typeof(CardModel).GetProperty("IsSlyThisTurn")!.GetMethod!, nameof(NotEnding));
        var hooks = Solver.GetType("CombatSolver.Engine.InCombat.Mirrors.HookMirrors")!;
        Patch(hooks.GetMethod("ModifyShuffleOrder")!, nameof(SkipHook));
        Patch(hooks.GetMethod("AfterShuffle")!, nameof(AfterShuffle));
        Patch(hooks.GetMethod("AfterCardDiscarded")!, nameof(AfterDiscard));
        try
        {
            var fixture = new Fixture(["A", "B"], ["C", "D", "E"], ["H"]);
            var expectedRng = new Rng(42u);
            var shuffled = new[] { "C", "D", "E", "A", "B" }.Select(fixture.Model).ToList().StableShuffle(expectedRng);
            var expected = new[] { fixture.Model("A"), fixture.Model("B") }
                .Concat(shuffled.Where(card => card != fixture.Model("A") && card != fixture.Model("B"))).ToArray();
            var resolution = new OperationResolutionState();
            var spec = fixture.Build("lookchoosediscard", 4, resolution)!;
            check(fixture.Models(PileType.Draw).SequenceEqual(expected) && fixture.Items(PileType.Discard).Length == 0,
                "look choice shuffles real discard into draw and restores the original partial draw on top");
            check(fixture.Shuffles == 1 && fixture.ShuffleRng.NextUnsignedLong() == expectedRng.NextUnsignedLong(),
                "partial look shuffle consumes the native shuffle RNG exactly once");
            var revealed = Revealed(resolution);
            check(revealed.SequenceEqual(fixture.Items(PileType.Draw).Take(4))
                && ((IEnumerable)spec.GetType().GetProperty("Options")!.GetValue(spec)!).Cast<object>().SequenceEqual(revealed),
                "Build records precisely the post-shuffle revealed cards as its selection options");
            var selected = revealed[3];
            check(fixture.Apply("lookchoosediscard", spec, [selected], resolution), "real look choice Apply completes");
            check(fixture.Items(PileType.Hand).SequenceEqual(new[] { fixture.Card("H"), selected })
                && fixture.Items(PileType.Discard).SequenceEqual(revealed.Take(3))
                && fixture.Models(PileType.Draw).SequenceEqual(expected.Skip(4)),
                "look Apply moves the selection to hand bottom and discards only the unselected revealed cards in order");
            check(fixture.Discarded == 3 && Revealed(resolution).Length == 0,
                "look Apply uses native discard accounting and clears its reveal state");

            _maxHand = 1;
            var full = new Fixture(["A", "B", "C"], [], ["H"]);
            var fullResolution = new OperationResolutionState();
            var fullSpec = full.Build("lookchoosediscard", 2, fullResolution)!;
            check(full.Apply("lookchoosediscard", fullSpec, [full.Card("A")], fullResolution)
                && full.Items(PileType.Hand).SequenceEqual(new[] { full.Card("H") })
                && full.Items(PileType.Discard).SequenceEqual(new[] { full.Card("A"), full.Card("B") })
                && full.Items(PileType.Draw).SequenceEqual(new[] { full.Card("C") }),
                "full hand sends the chosen card to discard and still discards the other revealed card");
            check(full.Discarded == 1 && full.Shuffles == 0,
                "hand overflow is a move, while only the rejected revealed card fires native discard accounting");
            _maxHand = 10;

            var top = new Fixture(["A"], ["B", "C"], []);
            var topResolution = new OperationResolutionState();
            var topSpec = top.Build("discardtodrawtop", 2, topResolution)!;
            check(top.Apply("discardtodrawtop", topSpec, [top.Card("B"), top.Card("C")], topResolution)
                && top.Items(PileType.Draw).SequenceEqual(new[] { top.Card("C"), top.Card("B"), top.Card("A") })
                && top.Items(PileType.Discard).Length == 0,
                "multiple selected discard cards move individually to draw top in native order");

            var interruptedShuffle = new Fixture(["A"], ["B", "C"], []);
            _afterShuffle = () => _pending = true;
            var interruptedResolution = new OperationResolutionState();
            check(interruptedShuffle.Build("lookchoosediscard", 2, interruptedResolution) is null
                && interruptedShuffle.Rejected && interruptedShuffle.Shuffles == 1 && Revealed(interruptedResolution).Length == 0,
                "a choice triggered by shuffle rejects partial continuation before constructing a stale look choice");
            _pending = false; _afterShuffle = null;

            var interruptedDiscard = new Fixture(["A", "B", "C"], [], []);
            var discardResolution = new OperationResolutionState();
            var discardSpec = interruptedDiscard.Build("lookchoosediscard", 3, discardResolution)!;
            _afterDiscard = () => _pending = true;
            check(!interruptedDiscard.Apply("lookchoosediscard", discardSpec, [interruptedDiscard.Card("A")], discardResolution)
                && interruptedDiscard.Rejected
                && interruptedDiscard.Items(PileType.Hand).SequenceEqual(new[] { interruptedDiscard.Card("A") })
                && interruptedDiscard.Items(PileType.Discard).SequenceEqual(new[] { interruptedDiscard.Card("B") })
                && interruptedDiscard.Items(PileType.Draw).SequenceEqual(new[] { interruptedDiscard.Card("C") }),
                "a discard hook choice stops the remaining discard and requests full-action replay instead of reporting success");
            _pending = false; _afterDiscard = null;

            // The surrounding simulator owns its branch copy. Exercise the same explicit
            // card remapping contract used by OperationFrame/BindingState with two real piles.
            var parent = new Fixture(["A", "B", "C"], [], []);
            var child = new Fixture(["A", "B", "C"], [], []);
            var parentResolution = new OperationResolutionState();
            var parentSpec = parent.Build("lookchoosediscard", 3, parentResolution)!;
            var forkType = Solver.GetType("CombatSolver.Engine.Common.PredictionForkContext")!;
            using var fork = (IDisposable)Activator.CreateInstance(forkType)!;
            foreach (var name in new[] { "A", "B", "C" })
                forkType.GetMethod("Register")!.MakeGenericMethod(Predicted).Invoke(fork, [parent.Card(name), child.Card(name)]);
            typeof(OperationResolutionState).GetMethod("PrepareFork", Fields)!.Invoke(parentResolution, [fork]);
            var childResolution = (OperationResolutionState)typeof(OperationResolutionState).GetMethod("Fork", Fields)!.Invoke(parentResolution, [fork])!;
            check(Revealed(childResolution).SequenceEqual(child.Items(PileType.Draw))
                && !Revealed(childResolution).Intersect(Revealed(parentResolution)).Any(),
                "forked reveal state remaps every card to its sibling branch identity");
            check(child.Apply("lookchoosediscard", parentSpec, [child.Card("B")], childResolution)
                && child.Items(PileType.Hand).SequenceEqual(new[] { child.Card("B") })
                && child.Items(PileType.Discard).SequenceEqual(new[] { child.Card("A"), child.Card("C") })
                && parent.Items(PileType.Draw).SequenceEqual(new[] { parent.Card("A"), parent.Card("B"), parent.Card("C") })
                && parent.Items(PileType.Hand).Length == 0 && Revealed(parentResolution).Length == 3,
                "applying a forked look choice mutates only the child piles and reveal state");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            _maxHand = 10; _pending = false; _afterShuffle = _afterDiscard = null;
        }
    }

    private static object[] Revealed(OperationResolutionState state) =>
        ((IEnumerable)typeof(OperationResolutionState).GetProperty("RevealedForChoice")!.GetValue(state)!).Cast<object>().ToArray();
    private static bool NotEnding(ref bool __result) { __result = false; return false; }
    private static bool MaxHand(ref int __result) { __result = _maxHand; return false; }
    private static bool Pending(ref bool __result) { __result = _pending; return false; }
    private static bool SkipHook() => false;
    private static bool AfterShuffle() { _afterShuffle?.Invoke(); return false; }
    private static bool AfterDiscard() { _afterDiscard?.Invoke(); return false; }

    private sealed class Fixture
    {
        private readonly Dictionary<string, object> _cards = [];
        private readonly Dictionary<PileType, object> _piles = [];
        private readonly object _simulator;
        private readonly object _combat;
        private readonly Creature _creature;
        private readonly ChaosCardModel _source;
        internal Rng ShuffleRng { get; }
        internal int Shuffles => (int)Simulator.GetProperty("ShuffleEventCount")!.GetValue(_simulator)!;
        internal int Discarded => (int)_combat.GetType().GetMethod("GetCardsDiscardedThisTurn")!.Invoke(_combat, [_creature])!;
        internal bool Rejected => (bool)Simulator.GetField("_executionContinuationRejected", Fields)!.GetValue(_simulator)!;

        internal Fixture(string[] draw, string[] discard, string[] hand)
        {
            object Empty(string name) => RuntimeHelpers.GetUninitializedObject(Solver.GetType(name)!);
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            _creature = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            typeof(Player).GetField("<Creature>k__BackingField", Fields)!.SetValue(player, _creature);
            _source = TestChaosCard.Create([]);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(_source, true);
            _source.Owner = player;
            _combat = Empty("CombatSolver.SimulatedCombatState");
            var discardedField = _combat.GetType().GetField("_cardsDiscardedThisTurn", Fields)!;
            var discarded = Activator.CreateInstance(discardedField.FieldType)!;
            discarded.GetType().GetProperty("Item")!.SetValue(discarded, 0, [_creature]);
            discardedField.SetValue(_combat, discarded);
            var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
            state.GetType().GetField("<CombatState>k__BackingField", Fields)!.SetValue(state, _combat);
            var playerField = state.GetType().GetField("_playerCombatStates", Fields)!;
            var players = (IDictionary)Activator.CreateInstance(playerField.FieldType)!;
            playerField.SetValue(state, players);
            var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
            players.Add(player, playerState);
            var creaturesField = state.GetType().GetField("_creatures", Fields)!;
            var creatures = (IDictionary)Activator.CreateInstance(creaturesField.FieldType)!;
            creaturesField.SetValue(state, creatures);
            var creatureState = RuntimeHelpers.GetUninitializedObject(creatures.GetType().GetGenericArguments()[1]);
            creatureState.GetType().GetProperty("CurrentHp")!.SetValue(creatureState, 30);
            creatures.Add(_creature, creatureState);
            foreach (var id in draw.Concat(discard).Concat(hand))
            {
                var card = TestChaosCard.Create([]);
                typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
                typeof(AbstractModel).GetField("<Id>k__BackingField", Fields)!.SetValue(card, new ModelId("CARD", id));
                card.Owner = player;
                _cards.Add(id, Activator.CreateInstance(Predicted, [card, card])!);
            }
            foreach (var (field, pile, names) in new[] { ("_hand", PileType.Hand, hand), ("_drawPile", PileType.Draw, draw),
                         ("_discardPile", PileType.Discard, discard), ("_exhaustPile", PileType.Exhaust, Array.Empty<string>()),
                         ("_playPile", PileType.Play, Array.Empty<string>()) })
            {
                var cards = Array.CreateInstance(Predicted, names.Length);
                for (var i = 0; i < names.Length; i++) cards.SetValue(Card(names[i]), i);
                var value = Activator.CreateInstance(Solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [pile, cards])!;
                _piles.Add(pile, value);
                playerState.GetType().GetField(field, Fields)!.SetValue(playerState, value);
            }
            _simulator = RuntimeHelpers.GetUninitializedObject(Simulator);
            Simulator.GetField("<State>k__BackingField", Fields)!.SetValue(_simulator, state);
            Simulator.GetField("_captureExecutionContinuation", Fields)!.SetValue(_simulator, true);
            var rng = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionRngSet");
            var streamField = rng.GetType().GetField("_shuffle", Fields)!;
            streamField.SetValue(rng, streamField.FieldType.GetMethod("Capture", Methods, [typeof(Rng)])!.Invoke(null, [new Rng(42u)]));
            Simulator.GetField("<Rng>k__BackingField", Fields)!.SetValue(_simulator, rng);
            ShuffleRng = (Rng)rng.GetType().GetProperty("Shuffle")!.GetValue(rng)!;
        }

        internal object Card(string id) => _cards[id];
        internal CardModel Model(string id) => (CardModel)Predicted.GetProperty("Preview")!.GetValue(Card(id))!;
        internal object[] Items(PileType pile) => ((IEnumerable)_piles[pile].GetType().GetProperty("Cards")!.GetValue(_piles[pile])!).Cast<object>().ToArray();
        internal CardModel[] Models(PileType pile) => Items(pile).Select(card => (CardModel)Predicted.GetProperty("Preview")!.GetValue(card)!).ToArray();
        internal object? Build(string variant, int count, OperationResolutionState state) =>
            Choices.GetMethod("Build", Methods)!.Invoke(null, [_simulator, _source, variant, count, state]);
        internal bool Apply(string variant, object spec, object[] selected, OperationResolutionState state)
        {
            var tokenType = Solver.GetType("CombatSolver.PlanCardToken")!;
            var tokens = Array.CreateInstance(tokenType, selected.Length);
            for (var i = 0; i < selected.Length; i++)
            {
                var preview = (CardModel)Predicted.GetProperty("Preview")!.GetValue(selected[i])!;
                tokens.SetValue(Activator.CreateInstance(tokenType, [preview.Id.Entry, preview.CurrentUpgradeLevel, "", 0, 0, preview.Id.Entry]), i);
            }
            var choiceType = Solver.GetType("CombatSolver.PlanCardChoice")!;
            var timing = Enum.ToObject(Solver.GetType("CombatSolver.PlanChoiceTiming")!, 0);
            var choice = Activator.CreateInstance(choiceType, [spec.GetType().GetProperty("Effect")!.GetValue(spec),
                spec.GetType().GetProperty("SourcePile")!.GetValue(spec), tokens, "", "aa.operation.0", timing]);
            return (bool)Choices.GetMethod("Apply", Methods)!.Invoke(null, [_simulator, _source, variant, choice, state])!;
        }
    }
}
