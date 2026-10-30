using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

internal static class CompositeExecutionChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var sourceProperty = typeof(ChaosCompositePower).GetProperty("SourceCombatCard", fields | BindingFlags.Public);
        if (sourceProperty is null) return;
        var bridge = typeof(OperationExecutionContext).Assembly;
        var solver = Assembly.Load("CombatSolver");
        object Empty(string type) => RuntimeHelpers.GetUninitializedObject(solver.GetType(type)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        typeof(Player).GetField("<Deck>k__BackingField", fields)!.SetValue(player, new CardPile(PileType.Deck));
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        foreach (var field in typeof(Creature).GetFields(fields).Where(field => field.FieldType == typeof(Player))) field.SetValue(owner, player);
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, Empty("CombatSolver.SimulatedCombatState"));
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        TestChaosCard Card(params GeneratorOperation[] operations)
        {
            var card = TestChaosCard.Create(operations);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
            card.Owner = player;
            foreach (var field in typeof(ChaosCardModel).GetFields(fields).Where(field => field.FieldType == typeof(string))) field.SetValue(card, "");
            typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(card, new DynamicVarSet([]));
            typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", fields)!.SetValue(card, new Dictionary<int, int>());
            return card;
        }
        var first = Card(); var second = Card();
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        object Wrap(CardModel card) => Activator.CreateInstance(predictedType, [card, card])!;
        var predicted = Wrap(first); var decoy = Wrap(second);
        object? hand = null;
        foreach (var (field, type) in new[] { ("_hand", PileType.Hand), ("_drawPile", PileType.Draw), ("_discardPile", PileType.Discard), ("_exhaustPile", PileType.Exhaust), ("_playPile", PileType.Play) })
        {
            var cards = Array.CreateInstance(predictedType, type == PileType.Hand ? 2 : 0);
            if (cards.Length > 0) { cards.SetValue(predicted, 0); cards.SetValue(decoy, 1); }
            var pile = Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [type, cards])!;
            playerState.GetType().GetField(field, fields)!.SetValue(playerState, pile);
            if (type == PileType.Hand) hand = pile;
        }
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var storeField = simulator.GetType().GetField("<StateStore>k__BackingField", fields)!;
        var store = Activator.CreateInstance(storeField.FieldType)!;
        storeField.SetValue(simulator, store);
        var snapshotType = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCompositePredictionState")!;
        ChaosCompositePower Power(CardModel? source)
        {
            var power = new ChaosCompositePower();
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
            typeof(PowerModel).GetField("_owner", fields)!.SetValue(power, owner);
            typeof(PowerModel).GetField("_amount", fields)!.SetValue(power, 1);
            sourceProperty.SetValue(power, source);
            var saved = Activator.CreateInstance(snapshotType, power)!;
            snapshotType.GetField("<OwnerPlayer>k__BackingField", fields)!.SetValue(saved, player);
            var factory = Expression.Lambda(typeof(Func<>).MakeGenericType(snapshotType), Expression.Constant(saved, snapshotType)).Compile();
            store.GetType().GetMethods().Single(method => method.Name == "GetReadOnly" && method.GetGenericArguments().Length == 1)
                .MakeGenericMethod(snapshotType).Invoke(store, [power, factory]);
            return power;
        }
        var location = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCompositePowerMirror")!.GetMethod("SourceLocation", methods)!;
        long Location(ChaosCompositePower power, object? sim) => (long)location.Invoke(null, [power, sim])!;
        var firstPower = Power(first); var secondPower = Power(second); var noSource = Power(null);
        check(Location(firstPower, simulator) != Location(secondPower, simulator), "source key distinguishes identical copies in one pile");
        check(Location(noSource, simulator) == -1 && Location(noSource, null) == -1, "absent source has matching actual and simulated sentinel");
        check(Location(firstPower, null) == -3, "native nonremoved off-pile source is distinct from a removed binding");
        var nativeState = (PlayerCombatState)RuntimeHelpers.GetUninitializedObject(typeof(PlayerCombatState));
        var nativeHand = new CardPile(PileType.Hand);
        ((IList)typeof(CardPile).GetField("_cards", fields)!.GetValue(nativeHand)!).Add(first);
        ((IList)typeof(CardPile).GetField("_cards", fields)!.GetValue(nativeHand)!).Add(second);
        typeof(PlayerCombatState).GetField("_piles", fields)!.SetValue(nativeState, new[]
        { nativeHand, new CardPile(PileType.Draw), new CardPile(PileType.Discard), new CardPile(PileType.Exhaust), new CardPile(PileType.Play) });
        typeof(Player).GetProperty("PlayerCombatState")!.SetValue(player, nativeState);
        check(Location(firstPower, null) == Location(firstPower, simulator)
            && Location(secondPower, null) == Location(secondPower, simulator),
            "actual and simulated combat piles encode the same distinct source positions");
        var append = bridge.GetType("AutoAnthonyCombatSolverBridge.Patches.CompositePowerContinuationPatch")!.GetMethod("Postfix", methods)!;
        string Stamp(ChaosCompositePower power)
        { var text = new StringBuilder(); append.Invoke(null, [text, new PowerModel[] { power }, simulator]); return text.ToString(); }
        check(Stamp(firstPower) != Stamp(secondPower), "continuation distinguishes the bound source among identical copies");
        hand!.GetType().GetMethod("Remove")!.Invoke(hand, [predicted]);
        typeof(CardModel).GetProperty("HasBeenRemovedFromState")!.SetValue(first, true);
        check(Location(firstPower, simulator) == -2 && Location(firstPower, null) == -2, "removed source has matching actual and simulated sentinel");
        OperationRuntimeSpec Spec(string opcode, string variant) => new(1, opcode, variant, "self", "none", "none", "any", [], [new("amount", 3)]);
        var trigger = new GeneratorOperation("A:whenCardPlayed", OperationScope.AbilityTrigger, "unused", new Dictionary<string, int>(), RuntimeSpec: Spec("trigger", "event"));
        // Keep the adjacent damage anchor outside this clause; this fixture isolates execution of the linked modifier.
        var damage = new GeneratorOperation("N:AllD", OperationScope.NonTargeted, "unused", new Dictionary<string, int>(), RuntimeSpec: Spec("deal_damage", "all"));
        var growth = new GeneratorOperation("CL:IncreaseRollingDamage", OperationScope.Modifier, "unused", new Dictionary<string, int> { ["triggerIndex"] = 0 }, RuntimeSpec: Spec("template_modifier", "cl_increaserollingdamage"));
        var sourceCard = Card(trigger, damage, growth);
        var calls = new List<(int, int)>();
        Action<int, int> increase = (index, amount) => calls.Add((index, amount));
        var execute = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosClauseMirror")!.GetMethod("Execute", methods)!;
        CardPlay Play(CardModel played) => new()
        {
            Card = played, Player = player, Target = null, ResultPile = PileType.Discard,
            Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
            IsAutoPlay = true, PlayIndex = 0, PlayCount = 1
        };
        var success = (bool)execute.Invoke(null, [simulator, Wrap(sourceCard), sourceCard, Play(sourceCard),
            0, new OperationResolutionState(), null, 0m, null, false, true, true, null, false, increase])!;
        check(success && calls.SequenceEqual(new[] { (1, 3) }), "trigger clause executes rolling modifier exactly once with its damage index and amount");
        var energyCard = Card(trigger with { Template = "D:ForEachEnergySpentThisTurn" }, damage, growth);
        calls.Clear();
        success = (bool)execute.Invoke(null, [simulator, Wrap(energyCard), energyCard, Play(energyCard),
            0, new OperationResolutionState(), null, 0m, null, false, true, false, null, false, increase])!;
        check(success && calls.Count == 0, "immediate energy-spent clause skips rolling modifiers like the native executor");
    }
}
