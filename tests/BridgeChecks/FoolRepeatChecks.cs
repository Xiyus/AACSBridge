using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

internal static class FoolRepeatChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var bridge = typeof(OperationExecutionContext).Assembly;
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string template)
        {
            var atom = atoms.First(atom => atom.Template == template);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        var validate = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardOnPlayMirror")!
            .GetMethod("ValidateOperation", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var template in new[] { "F:ForEachMelody", "F:ForEachEnergyX", "F:ForEachSadnessExhausted" })
        {
            var trigger = Op(template);
            var payoff = Op("N:E") with { Parameters = new Dictionary<string, int> { ["triggerIndex"] = 0 } };
            var fixture = TestChaosCard.Create([trigger, payoff]);
            check(validate.Invoke(null, [fixture, 0, trigger]) is null && validate.Invoke(null, [fixture, 1, payoff]) is null,
                "Fool immediate repeat admits its supported payoff: " + template);
        }
        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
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
        object Wrap(CardModel card) => Activator.CreateInstance(predictedType, [card, card])!;
        var sadness = Wrap((CardModel)RuntimeHelpers.GetUninitializedObject(typeof(Sadness)));
        var other = Wrap(Catalog165Card.Create([], GeneratedCardType.Skill, 1, player));
        var cards = Array.CreateInstance(predictedType, 2); cards.SetValue(sadness, 0); cards.SetValue(other, 1);
        playerState.GetType().GetField("_hand", fields)!.SetValue(playerState,
            Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [PileType.Hand, cards]));
        var count = bridge.GetType("AutoAnthonyCombatSolverBridge.Translation.FoolRepeatResolver")!
            .GetMethod("Count", BindingFlags.Static | BindingFlags.NonPublic)!;
        int Count(ChaosCardModel card, int index, OperationResolutionState resolution) => (int)count.Invoke(null, [card, index, mirror, resolution])!;
        var sadnessLoop = Catalog165Card.Create([Op("N:E"), Op("N:E"), Op("F:ForEachSadnessExhausted")], GeneratedCardType.Skill, 1, player);
        var resolution = new OperationResolutionState();
        check(Count(sadnessLoop, 2, resolution) == 1, "Sadness repeat uses the current hand only before any recorded exhaust operation");
        var results = (IDictionary)typeof(OperationResolutionState).GetProperty("ExhaustedByOperation")!.GetValue(resolution)!;
        var listType = results.GetType().GetGenericArguments()[1];
        IList List(params object[] values) { var list = (IList)Activator.CreateInstance(listType)!; foreach (var value in values) list.Add(value); return list; }
        results.Add(0, List(sadness)); results.Add(1, List(other));
        check(Count(sadnessLoop, 2, resolution) == 0, "Sadness repeat counts only the nearest preceding exhaust operation");
        results.Remove(1);
        check(Count(sadnessLoop, 2, resolution) == 1, "Sadness repeat reads saved exhausted cards even after they left the hand");
        results.Clear(); results.Add(3, List(sadness));
        check(Count(sadnessLoop, 2, resolution) == 0, "recorded unrelated exhaustion does not fall back to hand Sadness");

        var energyLoop = Catalog165Card.Create([Op("F:ForEachEnergyX")], GeneratedCardType.Skill, -1, player);
        typeof(ChaosCardModel).GetMethod("SetResolvedXValues", fields | BindingFlags.Public)!.Invoke(energyLoop, [3, 0]);
        check(Count(energyLoop, 0, new()) == 3, "Fool energy loop reads resolved X once");
        var modifier = Op("M:repeat") with { Parameters = new Dictionary<string, int> { ["triggerIndex"] = 0 } };
        var repeatedModifierCard = Catalog165Card.Create([Op("F:ForEachEnergyX"), modifier], GeneratedCardType.Skill, -1, player);
        typeof(ChaosCardModel).GetMethod("SetResolvedXValues", fields | BindingFlags.Public)!.Invoke(repeatedModifierCard, [3, 0]);
        var modifierContext = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
            [mirror, repeatedModifierCard, new OperationShape(1, modifier.Scope, modifier.RuntimeSpec!), null, false,
                new OperationResolutionState(), 0m, null, false, true])!;
        var multiplier = bridge.GetType("AutoAnthonyCombatSolverBridge.Translation.DependencyResolver")!
            .GetMethod("ModifierMultiplier", BindingFlags.Static | BindingFlags.NonPublic)!;
        check((int)multiplier.Invoke(null, [modifierContext, 1])! == 3,
            "Fool immediate modifier scaling follows its owning repeat count");
        var melodyLoop = Catalog165Card.Create([Op("F:ForEachMelody")], GeneratedCardType.Skill, 1, player);
        void Melody(MegaCrit.Sts2.Core.Entities.Cards.CardTag tag)
        {
            var card = (FoolMelodyFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolMelodyFixtureCard)); card.Melody = tag;
            var play = new CardPlay { Card = card, Player = player, Target = null,
                Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                PlayCount = 1, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard };
            combat.GetType().GetMethod("RecordMelodyFinished", fields)!.Invoke(combat, [play]);
        }
        Melody(MegaCrit.Sts2.Core.Entities.Cards.CardTag.Ki); Melody(MegaCrit.Sts2.Core.Entities.Cards.CardTag.Ki); Melody(MegaCrit.Sts2.Core.Entities.Cards.CardTag.Wah);
        check(Count(melodyLoop, 0, new()) == 2, "Fool melody loop counts distinct finished melodies, not cards played");
    }
}
