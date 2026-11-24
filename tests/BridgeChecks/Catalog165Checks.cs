using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

internal static class Catalog165Checks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<bool, string> check)
    {
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(character => CharacterComponentCatalogs.Get(character).Atoms).ToArray();
        var lowestAtom = atoms.FirstOrDefault(atom => atom.Template == "N:LowestHpD");
        if (lowestAtom is null) return;
        GeneratorOperation Op(string template)
        {
            var atom = atoms.First(atom => atom.Template == template);
            return new(atom.Template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        var validate = typeof(OperationExecutionContext).Assembly.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardOnPlayMirror")!
            .GetMethod("ValidateOperation", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var template in new[] { "N:LowestHpD", "N:ReduceHandAttackCostUntilPlayed" })
        {
            var operation = Op(template);
            check(validate.Invoke(null, [TestChaosCard.Create([operation]), 0, operation]) is null,
                "AA 165 catalog admits " + template);
        }

        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        var combat = Empty("CombatSolver.SimulatedCombatState");
        state.GetType().GetField("<CombatState>k__BackingField", Fields)!.SetValue(state, combat);
        var playersField = state.GetType().GetField("_playerCombatStates", Fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", Fields)!.SetValue(simulator, state);
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        object Wrap(CardModel original, CardModel preview) => Activator.CreateInstance(predictedType, [original, preview])!;
        var cost = Op("N:ReduceHandAttackCostUntilPlayed");
        cost = cost with { RuntimeSpec = cost.RuntimeSpec! with { Values = [new("amount", 2)] } };
        var source = Catalog165Card.Create([cost], GeneratedCardType.Skill, 1, player);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        mirror.GetType().GetProperty("Card")!.SetValue(mirror, Wrap(source, source));
        OperationExecutionContext Context(ChaosCardModel card, GeneratorOperation operation) =>
            (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, card, new OperationShape(0, operation.Scope, operation.RuntimeSpec!), null, false, null, 0m, null, false, false])!;

        var attack = Catalog165Card.Create([], GeneratedCardType.Attack, 3, player);
        var original = Catalog165Card.Create([], GeneratedCardType.Attack, 3, player);
        var xAttack = Catalog165Card.Create([], GeneratedCardType.Attack, -1, player);
        var skill = Catalog165Card.Create([], GeneratedCardType.Skill, 3, player);
        var handCards = Array.CreateInstance(predictedType, 3);
        handCards.SetValue(Wrap(original, attack), 0);
        handCards.SetValue(Wrap(xAttack, xAttack), 1);
        handCards.SetValue(Wrap(skill, skill), 2);
        var pile = Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [PileType.Hand, handCards])!;
        playerState.GetType().GetField("_hand", Fields)!.SetValue(playerState, pile);
        OperationHandlerRegistry.Instance.TryGet(OperationKey.FromSpec(cost.RuntimeSpec!))!.Execute(Context(source, cost));
        check(attack.EnergyCost.GetWithModifiers(CostModifiers.Local) == 1 && original.EnergyCost.GetWithModifiers(CostModifiers.Local) == 3,
            "hand attack cost reduction mutates only the branch preview");
        check(!xAttack.EnergyCost.HasLocalModifiers && skill.EnergyCost.GetWithModifiers(CostModifiers.Local) == 3,
            "hand attack cost reduction excludes X-cost attacks and skills");
        attack.EnergyCost.EndOfTurnCleanup();
        check(attack.EnergyCost.GetWithModifiers(CostModifiers.Local) == 1,
            "hand attack discount survives end of turn");
        attack.EnergyCost.AfterCardPlayedCleanup();
        check(attack.EnergyCost.GetWithModifiers(CostModifiers.Local) == 3,
            "hand attack discount expires after play");

        var first = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var second = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var enemiesField = combat.GetType().GetField("_enemies", Fields)!;
        void Enemies(params Creature[] enemies) => enemiesField.SetValue(combat, Activator.CreateInstance(enemiesField.FieldType, [enemies]));
        Enemies(first, second);
        var creaturesField = state.GetType().GetField("_creatures", Fields)!;
        var creatures = (IDictionary)Activator.CreateInstance(creaturesField.FieldType)!;
        creaturesField.SetValue(state, creatures);
        var creatureStateType = creatures.GetType().GetGenericArguments()[1];
        foreach (var enemy in new[] { first, second }) creatures.Add(enemy, RuntimeHelpers.GetUninitializedObject(creatureStateType));
        void Hp(Creature enemy, int hp) => creatureStateType.GetProperty("CurrentHp")!.SetValue(creatures[enemy], hp);
        var lowest = Op("N:LowestHpD");
        var context = Context(Catalog165Card.Create([lowest], GeneratedCardType.Attack, 1, player), lowest);
        var select = typeof(AutoAnthonyCombatSolverBridge.Translation.Handlers.DamageHandler)
            .GetMethod("ResolveTarget", BindingFlags.Static | BindingFlags.NonPublic)!;
        Hp(first, 9); Hp(second, 3);
        check(ReferenceEquals(select.Invoke(null, [context]), second), "lowest HP damage uses simulated current health");
        Hp(first, 1);
        check(ReferenceEquals(select.Invoke(null, [context]), first), "lowest HP damage follows health changes in the branch");
        Hp(first, 3);
        check(ReferenceEquals(select.Invoke(null, [context]), first), "lowest HP ties preserve enemy iteration order");
        Enemies();
        check(select.Invoke(null, [context]) is null, "lowest HP damage is a no-op with no hittable enemy");
    }
}

internal sealed class Catalog165Card : ChaosCardModel
{
    private ChaosCardDefinition _fixture = null!;
    protected override int Slot => 0;
    protected override ChaosCardDefinition ResolveDefinition() => _fixture;

    internal static Catalog165Card Create(GeneratorOperation[] operations, GeneratedCardType type, int cost, Player player)
    {
        var card = (Catalog165Card)RuntimeHelpers.GetUninitializedObject(typeof(Catalog165Card));
        card._fixture = new(0, new GeneratedCard(cost, type, TargetMode.Other, GeneratedRarity.Common, "unused", [], operations),
            "", "", "", "", "", operations.Select(operation => operation.RuntimeSpec!).ToArray());
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
        card.Owner = player;
        foreach (var field in typeof(ChaosCardModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(field => field.FieldType == typeof(string)))
            field.SetValue(card, "");
        typeof(CardModel).GetField("_dynamicVars", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(card, new DynamicVarSet([]));
        typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(card, new Dictionary<int, int>());
        return card;
    }
}
