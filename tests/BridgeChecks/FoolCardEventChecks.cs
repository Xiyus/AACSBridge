using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

// Exercise the actual native arrow registry, bridge clause and energy handler. Only GainEnergy is
// intercepted, so these checks do not claim to exercise the native attack or arrow consumption engine.
internal static class FoolCardEventChecks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static int _energyCalls;
    private static object[] _clause = [];
    private static Action? _duringEnergy;

    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string name, int? trigger = null)
        {
            var atom = atoms.Single(atom => atom.Template == name);
            return new(name, atom.Scope, "unused", trigger is { } index ? new Dictionary<string, int> { ["triggerIndex"] = index } : new Dictionary<string, int>(),
                RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        GeneratorOperation Energy(int index) => new("N:E", OperationScope.NonTargeted, "unused",
            new Dictionary<string, int> { ["triggerIndex"] = index }, RuntimeSpec:
            new(1, "gain_energy", "immediate", "self", "none", "none", "any", [], [new("amount", 2)]));
        var bridge = typeof(OperationExecutionContext).Assembly;
        var lifecycle = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardExhaustMirror")!;
        var isLifecycle = lifecycle.GetMethod("IsLifecycleTrigger", Static)!;
        var validate = lifecycle.GetMethod("Validate", Static)!;
        var shot = Op("F:WhileDiscardArrowShot");
        var dislodge = Op("F:WhenThisDislodgesArrow");
        check((bool)isLifecycle.Invoke(null, [shot])!, "F:WhileDiscardArrowShot is a card-owned lifecycle trigger");
        check((bool)isLifecycle.Invoke(null, [dislodge])!, "F:WhenThisDislodgesArrow is a card-owned lifecycle trigger");
        var fixture = new Fixture();
        var discard = fixture.Card([shot, Energy(0)]);
        var removedArrow = fixture.Card([Op("F:Dislodge"), dislodge, Energy(1)]);
        check(validate.Invoke(null, [discard.Original, 0]) is null, "discard arrow trigger admits a linked energy payoff");
        check(validate.Invoke(null, [removedArrow.Original, 1]) is null, "dislodge plus card-owned trigger and energy is admitted");
        var replay = new GeneratorOperation("D:ReplayEventCard", OperationScope.NonTargeted, "unused",
            new Dictionary<string, int> { ["triggerIndex"] = 0 }, RuntimeSpec:
            new(1, "template_action", "d_replayeventcard", "self", "none", "none", "any", [], []));
        check(validate.Invoke(null, [fixture.Card([shot, replay]).Original, 0]) is string,
            "card-owned arrow trigger rejects replay payload skipped by the generic clause");
        var events = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.FoolCardEvents")!;
        events.GetMethod("Register", Static)!.MakeGenericMethod(typeof(FoolEventFixtureCard)).Invoke(null, null);
        var reset = events.GetMethod("ResetBudget", Static)!;
        void Reset() => reset.Invoke(null, [fixture.Simulator, false]);
        var ready = BridgeBootstrap.IsReady;
        var harmony = new Harmony("aa_bridge_fool_card_events");
        harmony.Patch(fixture.Simulator.GetType().GetMethod("GainEnergy")!, prefix: new HarmonyMethod(typeof(FoolCardEventChecks).GetMethod(nameof(Energy), Static)!));
        harmony.Patch(bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosClauseMirror")!.GetMethod("Execute", Static)!,
            prefix: new HarmonyMethod(typeof(FoolCardEventChecks).GetMethod(nameof(CaptureClause), Static)!));
        try
        {
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, true);
            fixture.Place(PileType.Discard, discard.Predicted);
            fixture.Place(PileType.Hand, removedArrow.Predicted);
            _energyCalls = 0;
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), removedArrow.Predicted);
            check(_energyCalls == 1, "native Shot registry dispatches the real linked energy handler from discard");
            check(ReferenceEquals(_clause[1], discard.Predicted) && ReferenceEquals(_clause[2], discard.Preview)
                && ReferenceEquals(_clause[6], removedArrow.Predicted) && _clause[8] is null && Equals(_clause[9], true),
                "shot event binds the branch source, original shooter event card and powered combat-pile damage");
            var play = (CardPlay)_clause[3];
            check(play.IsAutoPlay && play.IsLastInSeries && play.Resources.EnergySpent == 0 && play.Target is null,
                "card-owned arrow trigger builds the native zero-resource synthetic play");
            fixture.Fire("Shot", discard.Original, fixture.Other, new ArrowSlot(fixture.Other), removedArrow.Predicted);
            fixture.Fire("Shot", discard.Original, fixture.Player, null, removedArrow.Predicted);
            fixture.Place(PileType.Hand, discard.Predicted, removedArrow.Predicted);
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), removedArrow.Predicted);
            check(_energyCalls == 1, "shot trigger requires owner, a real arrow and the simulated discard pile");
            fixture.Place(PileType.Discard, discard.Predicted);
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            check(_energyCalls == 2 && _clause[6] is null, "shot lifecycle permits an arrow event without a source card");
            var impaled = fixture.Impaled(fixture.Player.Creature);
            fixture.Fire("Dislodged", removedArrow.Original, fixture.Player, new ArrowSlot(fixture.Player), removedArrow.Predicted, impaled);
            check(_energyCalls == 3 && ReferenceEquals(_clause[8], fixture.Enemy),
                "dislodging source matches original-to-preview identity and retains the impaled enemy event target");
            fixture.Fire("Dislodged", removedArrow.Original, fixture.Player, new ArrowSlot(fixture.Player), discard.Predicted, impaled);
            fixture.Fire("Dislodged", removedArrow.Original, fixture.Player, new ArrowSlot(fixture.Player), null, impaled);
            fixture.Fire("Dislodged", removedArrow.Original, fixture.Player, new ArrowSlot(fixture.Player), removedArrow.Predicted, fixture.Impaled(fixture.Other.Creature));
            check(_energyCalls == 3, "dislodge trigger rejects another source, absent source and another applier");
            fixture.Place(PileType.Exhaust, removedArrow.Predicted);
            fixture.Fire("Dislodged", removedArrow.Preview, fixture.Other, new ArrowSlot(fixture.Other), removedArrow.Predicted, impaled);
            check(_energyCalls == 4, "dislodge trigger is not restricted to hand, shooter identity or arrow owner");
            Reset();
            _energyCalls = 0;
            _duringEnergy = () => fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            _duringEnergy = null;
            check(_energyCalls == 1, "active card-owned trigger suppresses recursive same-index arrow events");
            for (var i = 0; i < 25; i++) fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            check(_energyCalls == 20, "card-owned trigger uses the native 20 activations per timepoint budget");
            fixture.Fire("Dislodged", removedArrow.Original, fixture.Player, new ArrowSlot(fixture.Player), removedArrow.Predicted, impaled);
            check(_energyCalls == 21, "one card exhausting its budget does not consume another card's budget");
            Reset();
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            check(_energyCalls == 22, "the next simulation timepoint resets card-owned arrow budgets");
            var saved = fixture.ReadState(events.GetNestedType("State", BindingFlags.NonPublic)!, discard.Original);
            var fork = saved.GetType().GetMethod("Fork")!.Invoke(saved, [null])!;
            var originalCounts = (IDictionary)saved.GetType().GetProperty("Activations")!.GetValue(saved)!;
            var forkCounts = (IDictionary)fork.GetType().GetProperty("Activations")!.GetValue(fork)!;
            forkCounts[0] = 19;
            check((int)originalCounts[0]! == 1 && (int)forkCounts[0]! == 19,
                "forked card-owned budgets have detached activation dictionaries");
            _duringEnergy = () =>
            {
                try { saved.GetType().GetMethod("Fork")!.Invoke(saved, [null]); check(false, "active lifecycle fork must fail"); }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
                { check(true, "active lifecycle cannot be forked halfway through an arrow callback"); }
            };
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            _duringEnergy = null;
            var callsBeforeChoice = _energyCalls;
            fixture.Simulator.GetType().GetField("_captureExecutionContinuation", Fields)!.SetValue(fixture.Simulator, true);
            harmony.Patch(fixture.Simulator.GetType().GetProperty("HasPendingChoice")!.GetMethod!,
                prefix: new HarmonyMethod(typeof(FoolCardEventChecks).GetMethod(nameof(PendingChoice), Static)!));
            fixture.Fire("Shot", discard.Original, fixture.Player, new ArrowSlot(fixture.Player), null);
            check(_energyCalls == callsBeforeChoice
                && (bool)fixture.Simulator.GetType().GetField("_executionContinuationRejected", Fields)!.GetValue(fixture.Simulator)!,
                "card-owned arrow callback rejects continuation while a card choice is pending");
        }
        finally
        {
            _duringEnergy = null;
            harmony.UnpatchAll(harmony.Id);
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, ready);
        }
    }

    private static bool Energy(object[] __args)
    {
        _energyCalls++;
        if (!Equals(__args[1], 2m) && !Equals(__args[1], 2)) throw new InvalidOperationException("Expected actual energy payoff amount 2");
        _duringEnergy?.Invoke();
        return false;
    }
    private static void CaptureClause(object[] __args) => _clause = __args;
    private static bool PendingChoice(ref bool __result) { __result = true; return false; }

    private sealed class Fixture
    {
        private readonly Assembly _solver = Assembly.Load("CombatSolver");
        private readonly object _playerState;
        private readonly object _store;
        private readonly Dictionary<PileType, object[]> _contents = [];
        internal Player Player { get; } = PlayerWithCreature();
        internal Player Other { get; } = PlayerWithCreature();
        internal Creature Enemy { get; } = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        internal object Simulator { get; }
        internal Fixture()
        {
            object Empty(string name) => RuntimeHelpers.GetUninitializedObject(_solver.GetType(name)!);
            var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
            state.GetType().GetField("<CombatState>k__BackingField", Fields)!.SetValue(state, Empty("CombatSolver.SimulatedCombatState"));
            var playerField = state.GetType().GetField("_playerCombatStates", Fields)!;
            var players = (IDictionary)Activator.CreateInstance(playerField.FieldType)!;
            _playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
            players.Add(Player, _playerState);
            playerField.SetValue(state, players);
            Simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
            Simulator.GetType().GetField("<State>k__BackingField", Fields)!.SetValue(Simulator, state);
            Simulator.GetType().GetField("_trace", Fields)!.SetValue(Simulator, Activator.CreateInstance(_solver.GetType("CombatSolver.Engine.Common.PredictionTrace")!));
            _store = Activator.CreateInstance(_solver.GetType("CombatSolver.Engine.Common.PredictionStateStore")!)!;
            Simulator.GetType().GetField("<StateStore>k__BackingField", Fields)!.SetValue(Simulator, _store);
            foreach (var pile in new[] { PileType.Hand, PileType.Draw, PileType.Discard, PileType.Exhaust, PileType.Play }) Place(pile);
        }
        internal (FoolEventFixtureCard Original, FoolEventFixtureCard Preview, object Predicted) Card(GeneratorOperation[] operations)
        {
            var original = FoolEventFixtureCard.Create(operations, Player);
            var preview = FoolEventFixtureCard.Create(operations, Player);
            return (original, preview, Activator.CreateInstance(_solver.GetType("CombatSolver.Engine.Common.PredictedCard")!, [original, preview])!);
        }
        internal void Place(PileType pile, params object[] cards)
        {
            foreach (var key in _contents.Keys.ToArray()) _contents[key] = _contents[key].Except(cards).ToArray();
            _contents[pile] = cards;
            foreach (var (type, contents) in _contents)
            {
                var array = Array.CreateInstance(_solver.GetType("CombatSolver.Engine.Common.PredictedCard")!, contents.Length);
                for (var i = 0; i < contents.Length; i++) array.SetValue(contents[i], i);
                var value = Activator.CreateInstance(_solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [type, array]);
                var field = type switch { PileType.Hand => "_hand", PileType.Draw => "_drawPile", PileType.Discard => "_discardPile", PileType.Exhaust => "_exhaustPile", _ => "_playPile" };
                _playerState.GetType().GetField(field, Fields)!.SetValue(_playerState, value);
            }
        }
        internal ImpaledPower Impaled(Creature applier)
        {
            var power = (ImpaledPower)RuntimeHelpers.GetUninitializedObject(typeof(ImpaledPower));
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
            typeof(PowerModel).GetField("_owner", Fields)!.SetValue(power, Enemy);
            typeof(PowerModel).GetProperty("Applier")!.SetValue(power, applier);
            return power;
        }
        internal void Fire(string kind, CardModel receiver, Player player, ArrowSlot? arrow, object? source, ImpaledPower? power = null)
        {
            var context = RuntimeHelpers.GetUninitializedObject(_solver.GetType("CombatSolver.Engine.InCombat.Mirrors.Hooks.ArrowMirrorContext")!);
            foreach (var (property, value) in new (string, object?)[] { ("Simulator", Simulator), ("Player", player), ("Arrow", arrow), ("Source", source), ("Impaled", power) })
                context.GetType().GetProperty(property)!.SetValue(context, value);
            var registry = _solver.GetType("CombatSolver.Engine.InCombat.Mirrors.Hooks.ArrowMirrors")!.GetField(kind, Static)!.GetValue(null)!;
            registry.GetType().GetMethod("Invoke")!.Invoke(registry, [receiver, context]);
        }
        internal object ReadState(Type type, CardModel card) => _store.GetType().GetMethods().Single(method => method.Name == "Get" && method.GetParameters().Length == 1)
            .MakeGenericMethod(type).Invoke(_store, [card])!;
        private static Player PlayerWithCreature()
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var creature = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            typeof(Player).GetField("<Creature>k__BackingField", Fields)!.SetValue(player, creature);
            foreach (var field in typeof(Creature).GetFields(Fields).Where(field => field.FieldType == typeof(Player))) field.SetValue(creature, player);
            return player;
        }
    }
}

internal sealed class FoolEventFixtureCard : ChaosCardModel
{
    private ChaosCardDefinition _definition = null!;
    protected override int Slot => 0;
    protected override ChaosCardDefinition ResolveDefinition() => _definition;
    internal static FoolEventFixtureCard Create(GeneratorOperation[] operations, Player owner)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var card = (FoolEventFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolEventFixtureCard));
        card._definition = new(0, new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "unused", [], operations),
            "", "", "", "", "", operations.Select(operation => operation.RuntimeSpec!).ToArray());
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
        typeof(AbstractModel).GetField("<Id>k__BackingField", fields)!.SetValue(card, new ModelId("CARD", "FOOL_EVENT_FIXTURE"));
        card.Owner = owner;
        foreach (var field in typeof(ChaosCardModel).GetFields(fields).Where(field => field.FieldType == typeof(string))) field.SetValue(card, "");
        typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(card, new DynamicVarSet([]));
        typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", fields)!.SetValue(card, new Dictionary<int, int>());
        return card;
    }
}
