using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using AutoAnthonyCombatSolverBridge.Translation.Handlers;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using CardTag = MegaCrit.Sts2.Core.Entities.Cards.CardTag;

internal static class FoolAutoPlayChecks
{
    private static readonly List<CardModel> Played = [];
    private static readonly Dictionary<CardModel, int> Costs = [];
    private static Action? _afterPlay;
    private static bool _pending;

    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var atoms = CharacterComponentCatalogs.Get(Enum.Parse<GeneratedCharacter>("Fool")).Atoms;
        GeneratorOperation Op(string template, int amount = 3)
        {
            var atom = atoms.Single(atom => atom.Template == template);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec:
                spec with { Values = spec.Values.Select(slot => slot with { BaseValue = slot.Id == "melody_mask" ? 5 : amount }).ToArray() });
        }
        var handler = new AutoPlayHandler();
        foreach (var template in new[] { "F:PlayMelodyCards", "F:PlayCheapest" })
        {
            var operation = Op(template);
            check(handler.ValidateSupport(new(0, operation.Scope, operation.RuntimeSpec!)) is null,
                "Fool automatic play shape is admitted: " + template);
        }

        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var wrapped = new Dictionary<CardModel, object>();
        object Wrap(CardModel card)
        {
            if (!wrapped.TryGetValue(card, out var predicted)) wrapped[card] = predicted = Activator.CreateInstance(predictedType, [card, card])!;
            return predicted;
        }
        var pileType = solver.GetType("CombatSolver.Engine.Common.SimCardPile")!;
        void Hand(params CardModel[] cards)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(predictedType))!;
            foreach (var card in cards) list.Add(Wrap(card));
            playerState.GetType().GetField("_hand", fields)!.SetValue(playerState, Activator.CreateInstance(pileType, [PileType.Hand, list]));
        }
        OperationExecutionContext Context(string template, int amount = 3)
        {
            var operation = Op(template, amount);
            var source = TestChaosCard.Create([operation]);
            typeof(AbstractModel).GetField("<Id>k__BackingField", fields)!.SetValue(source, new ModelId("CARD", "FOOL_AUTO_PLAY_SOURCE"));
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(source, true);
            source.Owner = player;
            foreach (var field in typeof(ChaosCardModel).GetFields(fields).Where(field => field.FieldType == typeof(string))) field.SetValue(source, "");
            typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(source, new DynamicVarSet([]));
            typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", fields)!.SetValue(source, new Dictionary<int, int>());
            mirror.GetType().GetProperty("Card")!.SetValue(mirror, Wrap(source));
            return (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, source, new OperationShape(0, operation.Scope, operation.RuntimeSpec!), null, false,
                    new OperationResolutionState(), 0m, null, false, true])!;
        }

        var a = TagCard.Create(CardTag.Wah);
        var b = TagCard.Create(CardTag.Cho);
        var c = TagCard.Create(CardTag.Ki);
        var d = TagCard.Create(CardTag.Wah, CardTag.Ki);
        var harmony = new Harmony("aa_bridge_fool_auto_play_check");
        harmony.Patch(simulator.GetType().GetMethod("AutoPlay")!, prefix: new HarmonyMethod(typeof(FoolAutoPlayChecks).GetMethod(nameof(Play))!));
        harmony.Patch(simulator.GetType().GetProperty("IsOverOrEnding")!.GetMethod!, prefix: new HarmonyMethod(typeof(FoolAutoPlayChecks).GetMethod(nameof(Over))!));
        harmony.Patch(simulator.GetType().GetProperty("HasPendingChoice")!.GetMethod!, prefix: new HarmonyMethod(typeof(FoolAutoPlayChecks).GetMethod(nameof(Pending))!));
        harmony.Patch(solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictedCardExtensions")!
            .GetMethod("GetEnergyCostValueWithModifiers")!, prefix: new HarmonyMethod(typeof(FoolAutoPlayChecks).GetMethod(nameof(Cost))!));
        try
        {
            void Execute(OperationExecutionContext context) { Played.Clear(); handler.Execute(context); }
            var melody = Context("F:PlayMelodyCards");
            Hand(a, b, c, d);
            Execute(melody);
            check(Played.SequenceEqual(new CardModel[] { a, c, d }), "melody mask selects matching tags once in original hand order");
            Hand(a, b, c, d);
            _afterPlay = () => Hand(b, d);
            Execute(melody);
            check(Played.SequenceEqual(new CardModel[] { a, d }), "automatic play skips a captured card removed from hand by an earlier play");
            _afterPlay = () => _pending = true;
            Hand(a, b, c, d);
            Execute(melody);
            check(Played.SequenceEqual(new CardModel[] { a }), "automatic play stops on nested choice for the enclosing full-action replay");
            _afterPlay = null;
            _pending = false;
            var cheapest = Context("F:PlayCheapest");
            Costs.Clear(); Costs[cheapest.Card] = -1; Costs[a] = 2; Costs[b] = 1; Costs[c] = 1; Costs[d] = 4;
            Hand(a, cheapest.Card, b, c, d);
            Execute(cheapest);
            check(Played.SequenceEqual(new CardModel[] { b, c }), "cheapest uses branch-modified costs with stable ties and excludes self after taking the limit");
            var zero = Context("F:PlayCheapest", 0);
            Hand(a, b, c);
            Execute(zero);
            check(Played.Count == 0, "zero cheapest count plays no cards");
        }
        finally { harmony.UnpatchAll(harmony.Id); _afterPlay = null; _pending = false; Costs.Clear(); Played.Clear(); }
    }

    public static bool Play(object card, ref bool __result)
    {
        Played.Add((CardModel)card.GetType().GetProperty("Preview")!.GetValue(card)!);
        _afterPlay?.Invoke(); __result = !_pending; return false;
    }
    public static bool Cost(object card, ref int __result)
    { __result = Costs[(CardModel)card.GetType().GetProperty("Preview")!.GetValue(card)!]; return false; }
    public static bool Over(ref bool __result) { __result = false; return false; }
    public static bool Pending(ref bool __result) { __result = _pending; return false; }
    private sealed class TagCard : CardModel
    {
        private CardTag[] _tags = [];
        private TagCard() : base(1, CardType.Skill, CardRarity.Common, TargetType.Self) { }
        public override IEnumerable<CardTag> Tags => _tags;
        internal static TagCard Create(params CardTag[] tags)
        {
            var card = (TagCard)RuntimeHelpers.GetUninitializedObject(typeof(TagCard)); card._tags = tags; return card;
        }
    }
}
