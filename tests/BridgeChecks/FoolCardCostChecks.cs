using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using CardTag = MegaCrit.Sts2.Core.Entities.Cards.CardTag;

internal static class FoolCardCostChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var bridge = typeof(OperationExecutionContext).Assembly;
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string template)
        {
            var atom = atoms.Single(atom => atom.Template == template);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec:
                OperationRuntimeSpecCompiler.GetOrCompile(atom) with { Values = [new("amount", 2)] });
        }
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var card = Catalog165Card.Create([Op("F:CostPerMelody"), Op("F:CostIfWahKi")], GeneratedCardType.Skill, 9, player);
        var validate = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardOnPlayMirror")!.GetMethod("ValidateOperation", methods)!;
        for (var index = 0; index < card.Generated.Operations.Count; index++)
            check(validate.Invoke(null, [card, index, card.Generated.Operations[index]]) is null,
                "Fool live melody cost is admitted: " + card.Generated.Operations[index].Template);
        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var context = Empty("CombatSolver.Engine.InCombat.Mirrors.Hooks.Card.ModifyEnergyCostInCombatMirrorContext");
        context.GetType().GetProperty("Simulator")!.SetValue(context, simulator);
        context.GetType().GetProperty("Cost")!.SetValue(context, 9m);
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        context.GetType().GetProperty("Card")!.SetValue(context, Activator.CreateInstance(predictedType, [card, card]));
        var cost = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.FoolCardCostMirror")!.GetMethod("Modify", methods)!;
        decimal Cost(ChaosCardModel receiver) => (decimal)cost.Invoke(null, [receiver, context])!;
        check(Cost(card) == 9, "Fool melody discount is zero before any finished melody");
        void Finish(CardTag tag)
        {
            var melody = (FoolMelodyFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolMelodyFixtureCard)); melody.Melody = tag;
            combat.GetType().GetMethod("RecordMelodyFinished", fields)!.Invoke(combat, [new CardPlay
            {
                Card = melody, Player = player, Target = null, PlayCount = 1, PlayIndex = 0, IsAutoPlay = false,
                Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 }, ResultPile = PileType.Discard
            }]);
        }
        Finish(CardTag.Cho);
        check(Cost(card) == 7, "Cho discounts by one distinct melody without granting Wah or Ki discount");
        Finish(CardTag.Cho); Finish(CardTag.Ki);
        check(Cost(card) == 3, "distinct finished melodies and Wah-or-Ki discounts add without counting repeated melodies");
        var other = Catalog165Card.Create(card.Generated.Operations.ToArray(), GeneratedCardType.Skill, 9, player);
        check(Cost(other) == 9, "a Fool passive cannot discount another card with identical content");
        context.GetType().GetProperty("Cost")!.SetValue(context, 1m);
        check(Cost(card) == 0, "Fool melody cost reduction is clamped at zero");
    }
}
