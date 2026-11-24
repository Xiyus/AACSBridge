using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Random;
using HarmonyLib;

internal static class ChoiceCompatibilityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var solver = Assembly.Load("CombatSolver");
        var bridge = typeof(OperationExecutionContext).Assembly;
        var shuffle = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardShuffle")?
            .GetMethod("StableShuffle", BindingFlags.Static | BindingFlags.NonPublic);
        check(shuffle is not null, "predicted-card shuffle adapter exists");
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        object Wrap(CardModel card) => Activator.CreateInstance(predictedType, [card, card])!;
        var cards = Enumerable.Range(0, 5).Select(index =>
        {
            var card = TestChaosCard.Create([]);
            typeof(AbstractModel).GetField("<Id>k__BackingField", fields)!.SetValue(card, new ModelId("CARD", $"SHUFFLE_{index}"));
            return (CardModel)card;
        }).ToArray();
        foreach (var count in new[] { 0, 1, 5, 20 })
        foreach (var seed in new uint[] { 1, 42, 9001 })
        {
            var input = Enumerable.Range(0, count).Select(index => cards[(index * 3 + 2) % cards.Length]).ToList();
            var nativeRng = new Rng(seed);
            var branchRng = new Rng(seed);
            var expected = input.ToList().StableShuffle(nativeRng);
            var predicted = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(predictedType))!;
            foreach (var card in input) predicted.Add(Wrap(card));
            var result = (IEnumerable)shuffle!.Invoke(null, [predicted, branchRng])!;
            var actual = result.Cast<object>().Select(card => (CardModel)predictedType.GetProperty("Preview")!.GetValue(card)!).ToArray();
            check(expected.SequenceEqual(actual), $"stable predicted shuffle matches native order, count={count}, seed={seed}");
            check(nativeRng.NextUnsignedLong() == branchRng.NextUnsignedLong(),
                $"stable predicted shuffle consumes the same parent RNG, count={count}, seed={seed}");
        }

        // Resume after an insertion paused for a choice: remove the completed card once,
        // then skip cards that are already in hand without replaying the insertion.
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        foreach (var card in cards)
        {
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
            card.Owner = player;
        }
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        var combat = Empty("CombatSolver.SimulatedCombatState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(playersField.FieldType.GetGenericArguments()[1]);
        players.Add(player, playerState);
        var returning = Array.CreateInstance(predictedType, 2);
        returning.SetValue(Wrap(cards[0]), 0);
        returning.SetValue(Wrap(cards[1]), 1);
        var pileType = solver.GetType("CombatSolver.Engine.Common.SimCardPile")!;
        foreach (var (field, pile) in new[] { ("_hand", PileType.Hand), ("_drawPile", PileType.Draw),
                     ("_discardPile", PileType.Discard), ("_exhaustPile", PileType.Exhaust), ("_playPile", PileType.Play) })
            playerState.GetType().GetField(field, fields)!.SetValue(playerState,
                Activator.CreateInstance(pileType, [pile, pile == PileType.Hand ? returning : Array.CreateInstance(predictedType, 0)]));
        var eligibleField = combat.GetType().GetField("_returnToHandNextTurn", fields)!;
        var eligible = Activator.CreateInstance(eligibleField.FieldType)!;
        foreach (var card in returning) eligible.GetType().GetMethod("Add")!.Invoke(eligible, [card]);
        eligibleField.SetValue(combat, eligible);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var trace = simulator.GetType().GetField("_trace", fields)!;
        trace.SetValue(simulator, Activator.CreateInstance(trace.FieldType));
        var patch = bridge.GetType("AutoAnthonyCombatSolverBridge.Patches.ChaosReturningCardExecutionPatch")!;
        var stage = solver.GetType("CombatSolver.SimulatedCombatState+BeforeHandDrawStage")!;
        var args = new object?[] { combat, simulator, player, null, returning, Enum.Parse(stage, "RemoveReturnedCard"), 0, false };
        var runOriginal = (bool)patch.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;
        check(!runOriginal && Equals(args[^1], false) && (int)eligible.GetType().GetProperty("Count")!.GetValue(eligible)! == 0,
            "returning-card continuation removes the resumed card once and finishes remaining cards already in hand");

        var applyReturning = combat.GetType().GetMethod("ApplyReturningCardBeforeHandDraw", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var hooks = solver.GetType("CombatSolver.Engine.InCombat.Mirrors.Hooks.TurnStart.BeforeHandDrawMirrors")!;
        patch.GetMethod("Register", BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(TestChaosCard)).Invoke(null, null);
        var registry = hooks.GetField("Registry", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var context = Empty("CombatSolver.Engine.InCombat.Mirrors.Hooks.TurnStart.BeforeHandDrawMirrorContext");
        context.GetType().GetProperty("Simulator")!.SetValue(context, simulator);
        context.GetType().GetProperty("Player")!.SetValue(context, player);
        var harmony = new Harmony("aa_bridge_returning_hook_check");
        harmony.Patch(applyReturning, prefix: new HarmonyMethod(typeof(ChoiceCompatibilityChecks).GetMethod(nameof(CaptureReturning), BindingFlags.Static | BindingFlags.Public)!));
        try
        {
            _returned = null;
            registry.GetType().GetMethod("Invoke")!.Invoke(registry, [cards[0], context]);
            check(ReferenceEquals(_returned, cards[0]), "new before-hand-draw hook routes a Chaos card into the returning-card continuation");
            _returned = null;
            context.GetType().GetProperty("Player")!.SetValue(context, RuntimeHelpers.GetUninitializedObject(typeof(Player)));
            registry.GetType().GetMethod("Invoke")!.Invoke(registry, [cards[0], context]);
            check(_returned is null, "returning-card hook ignores another player's turn");
        }
        finally { harmony.UnpatchAll(harmony.Id); }

        var rulesType = solver.GetType("CombatSolver.CombatRulesSnapshot")!;
        var modeType = rulesType.GetConstructors().Single(ctor => ctor.GetParameters().Length == 4).GetParameters()[0].ParameterType;
        var candidates = new[] { GenerationCard.Create("ALLOWED", true), GenerationCard.Create("BLOCKED", false) };
        var selection = solver.GetType("CombatSolver.Engine.InCombat.Extensions.CombatCardGenerationExtensions")!
            .GetMethod("TakeRandomDistinctForCombat")!;
        foreach (var (mode, expectedCount) in new[] { (0, 2), (4, 1) })
        {
            var rules = Activator.CreateInstance(rulesType, [Enum.ToObject(modeType, mode), 0, 0UL, null])!;
            var selected = ((IEnumerable<CardModel>)selection.Invoke(null,
                [candidates, player, 2, new Rng(42u), CardMultiplayerConstraint.None, rules])!).ToArray();
            check(selected.Length == expectedCount && selected.All(card => mode != 4 || card.IsAllowedInBlitz),
                $"generation filters candidates by captured combat rules, game_mode={mode}");
        }
    }

    private static CardModel? _returned;
    public static bool CaptureReturning(CardModel model, ref bool __result)
    { _returned = model; __result = false; return false; }

    private sealed class GenerationCard : CardModel
    {
        private bool _allowed;
        private GenerationCard() : base(1, CardType.Skill, CardRarity.Common, TargetType.Self) { }
        public override CardRarity Rarity => CardRarity.Common;
        public override bool IsAllowedInBlitz => _allowed;
        internal static CardModel Create(string id, bool allowed)
        {
            var card = (GenerationCard)RuntimeHelpers.GetUninitializedObject(typeof(GenerationCard));
            card._allowed = allowed;
            typeof(AbstractModel).GetField("<Id>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(card, new ModelId("CARD", id));
            return card;
        }
    }
}
