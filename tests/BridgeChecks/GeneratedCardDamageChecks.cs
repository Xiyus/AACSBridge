using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

// Run the actual modifier resolver with captured root and branch histories. No damage/count methods are mocked.
internal static class GeneratedCardDamageChecks
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(Action<bool, string> check)
    {
        var solver = Assembly.Load("CombatSolver");
        var bridge = typeof(OperationExecutionContext).Assembly;
        var resolver = bridge.GetType("AutoAnthonyCombatSolverBridge.Translation.DamageModifierResolver")!;
        var resolve = resolver.GetMethod("Resolve", BindingFlags.Static | BindingFlags.NonPublic)!;
        var identify = resolver.GetMethod("IdentifyGeneratedCardDamageRule", BindingFlags.Static | BindingFlags.NonPublic)!;
        check(Equals(identify.Invoke(null, ["7F56AD75FECD755C9A256ACFEA37605759ED822EE8AC3455DBB216B32DABA3EE"]), false),
            "recorded 0.3.139/143 damage behavior retains legacy arithmetic");
        check(Equals(identify.Invoke(null, ["017BCF353D96F380D777E96C65A95BEF8E7163587EB596EA8768EB104E91B340"]), true),
            "recorded 0.3.146 damage behavior counts the prefix once");
        check(Equals(identify.Invoke(null, ["A07507E14A797A541562428ADF643475837B807B7D1E1E34C1423ACE8AA2FEC9"]), true),
            "recorded 0.3.153 damage behavior keeps generated-card counting independent of operation growth");
        check(Equals(identify.Invoke(null, ["A9FFC3B22438CB6E211EFA206CFDCB3A228CAD88E111C1B9DCAD81F4A7E36354"]), true),
            "recorded 0.3.165 damage behavior keeps generated-card counting once despite new Fool modifiers");
        check(identify.Invoke(null, ["unrecognized-behavior"]) is null,
            "unknown damage behavior cannot authorize the generated-card modifier");
        var validate = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardOnPlayMirror")!
            .GetMethod("ValidateOperation", BindingFlags.Static | BindingFlags.NonPublic)!;
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(character => CharacterComponentCatalogs.Get(character).Atoms).ToArray();
        GeneratorOperation Operation(string template)
        {
            var atom = atoms.First(candidate => candidate.Template == template);
            return new(atom.Template, atom.Scope, "unused", new Dictionary<string, int>(),
                RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        var prefix = Operation("R:ForEachGeneratedCardCombat");
        var bonus = Operation("R:BonusPerGeneratedCardThisCombat");
        bonus = bonus with { RuntimeSpec = bonus.RuntimeSpec! with { Values = [new("amount", 2)] } };
        var damage = new GeneratorOperation("T:D", OperationScope.SingleEnemyOnly, "unused", new Dictionary<string, int>(),
            RuntimeSpec: new(1, "deal_damage", "selected", "selected_enemy", "none", "none", "any", [], [new("damage", 5)]));

        foreach (var (rootCount, branchCount, hasPrefix, expected) in new[]
                 { (1, 2, true, 11m), (0, 0, true, 5m), (1, 0, true, 7m),
                   (3, 0, true, 11m), (0, 3, true, 11m), (1, 2, false, 11m) })
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var other = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var operations = hasPrefix ? new[] { prefix, bonus, damage } : new[] { bonus, damage };
            var card = TestChaosCard.Create(operations);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
            card.Owner = player;
            // Avoid presentation-variable initialization: OperationAmount reads the real structured value slots.
            typeof(CardModel).GetField("_dynamicVars", InstanceFields)!.SetValue(card,
                new MegaCrit.Sts2.Core.Localization.DynamicVars.DynamicVarSet([]));
            if (rootCount == 1 && branchCount == 2)
                check(operations.Select((operation, index) => validate.Invoke(null, [card, index, operation]))
                    .All(reason => reason is null), $"generated-card damage fixture admitted, prefix={hasPrefix}");

            object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
            var combat = Empty("CombatSolver.SimulatedCombatState");
            var rootField = combat.GetType().GetField("_rootHistory", InstanceFields)!;
            var root = RuntimeHelpers.GetUninitializedObject(rootField.FieldType);
            var generatedProperty = root.GetType().GetProperty("CardsGenerated")!;
            var generatedType = generatedProperty.PropertyType.GetElementType()!;
            var rootEntries = Array.CreateInstance(generatedType, rootCount + 1);
            for (var index = 0; index < rootEntries.Length; index++)
            {
                var entry = RuntimeHelpers.GetUninitializedObject(generatedType);
                generatedType.GetField("<Creator>k__BackingField", InstanceFields)!.SetValue(entry, index < rootCount ? player : other);
                rootEntries.SetValue(entry, index);
            }
            generatedProperty.SetValue(root, rootEntries);
            rootField.SetValue(combat, root);

            var stateType = solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState")!;
            var state = RuntimeHelpers.GetUninitializedObject(stateType);
            stateType.GetField("<CombatState>k__BackingField", InstanceFields)!.SetValue(state, combat);
            var playersField = stateType.GetField("_playerCombatStates", InstanceFields)!;
            var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
            playersField.SetValue(state, players);
            var playerStateType = players.GetType().GetGenericArguments()[1];
            players.Add(player, RuntimeHelpers.GetUninitializedObject(playerStateType));
            var history = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionHistory");
            var tailField = history.GetType().GetField("_tail", InstanceFields)!;
            var tail = (IList)Activator.CreateInstance(tailField.FieldType)!;
            for (var index = 0; index <= branchCount; index++)
            {
                var entry = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionCardGeneratedEntry");
                entry.GetType().GetProperty("Creator")!.SetValue(entry, index < branchCount ? player : other);
                tail.Add(entry);
            }
            tailField.SetValue(history, tail);
            var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
            simulator.GetType().GetField("<State>k__BackingField", InstanceFields)!.SetValue(simulator, state);
            simulator.GetType().GetField("<History>k__BackingField", InstanceFields)!.SetValue(simulator, history);
            var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
            mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
            var context = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, card, new OperationShape(operations.Length - 1, damage.Scope, damage.RuntimeSpec!),
                    null, false, null, 0m, null, false, false])!;
            var actual = ((decimal Damage, int Hits))resolve.Invoke(null, [context, 5m, 1])!;
            check(actual == (expected, 1),
                $"generated-card damage root={rootCount} branch={branchCount} prefix={hasPrefix}: expected ({expected}, 1), got {actual}");
            if (typeof(ChaosCardModel).GetProperty("OperationDamageGrowth") is { } growth)
            {
                growth.SetValue(card, new[] { operations.Length - 1, 4, 0, 9 });
                actual = ((decimal Damage, int Hits))resolve.Invoke(null, [context, 5m, 1])!;
                check(actual == (expected + 4, 1),
                    $"only matching operation growth contributes once, prefix={hasPrefix}, root={rootCount}, branch={branchCount}");
                growth.SetValue(card, new[] { 0, 9 });
                actual = ((decimal Damage, int Hits))resolve.Invoke(null, [context, 5m, 1])!;
                check(actual == (expected, 1), "growth on another operation does not affect this damage");
            }
        }
    }
}
