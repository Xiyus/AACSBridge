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
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using CardTag = MegaCrit.Sts2.Core.Entities.Cards.CardTag;

// Exercises the real damage resolver over native simulated melody, pile, power and generation history state.
internal static class FoolModifierChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var solver = Assembly.Load("CombatSolver");
        var resolver = typeof(OperationExecutionContext).Assembly.GetType("AutoAnthonyCombatSolverBridge.Translation.DamageModifierResolver")!;
        var resolve = resolver.GetMethod("Resolve", methods)!;
        var support = resolver.GetMethod("IsSupportedModifier", methods)!;
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string template)
        {
            var atom = atoms.Single(atom => atom.Template == template);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec:
                spec with { Values = spec.Values.Select(slot => slot with { BaseValue = 2 }).ToArray() });
        }
        foreach (var template in new[] { "F:ExtraHitsPerMelody", "F:DamagePerMelodyCard", "F:DamagePerSadnessCreated", "F:DoubleAgainstImpaled" })
            check((bool)support.Invoke(null, [Op(template).RuntimeSpec])!, "Fool damage modifier is admitted: " + template);
        check(!(bool)support.Invoke(null, [Op("F:ShootArrow").RuntimeSpec])!, "shoot-arrow attack pipeline remains excluded until mirrored");

        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var other = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var target = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var otherTarget = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        var history = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionHistory");
        var tailField = history.GetType().GetField("_tail", fields)!;
        var tail = (IList)Activator.CreateInstance(tailField.FieldType)!;
        tailField.SetValue(history, tail);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        simulator.GetType().GetField("<History>k__BackingField", fields)!.SetValue(simulator, history);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        var damage = new GeneratorOperation("T:D", OperationScope.SingleEnemyOnly, "unused", new Dictionary<string, int>(),
            RuntimeSpec: new(1, "deal_damage", "selected", "selected_enemy", "none", "none", "any", [], [new("damage", 5)]));
        (decimal Damage, int Hits) Resolve(string template, Creature? victim = null)
        {
            var card = TestChaosCard.Create([Op(template), damage]);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
            card.Owner = player;
            typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(card, new DynamicVarSet([]));
            var context = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, card, new OperationShape(1, damage.Scope, damage.RuntimeSpec!), victim, false,
                    new OperationResolutionState(), 0m, null, false, true])!;
            return ((decimal, int))resolve.Invoke(null, [context, 5m, 1])!;
        }
        void FinishMelody(Player actor, params CardTag[] tags)
        {
            var melody = (FoolModifierFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolModifierFixtureCard));
            melody.Melodies = tags;
            var play = new CardPlay { Card = melody, Player = actor, Target = null,
                Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                PlayCount = 1, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard };
            combat.GetType().GetMethod("RecordMelodyFinished", fields)!.Invoke(combat, [play]);
        }
        check(Resolve("F:ExtraHitsPerMelody") == (5m, 1), "no finished melody preserves base hit count");
        FinishMelody(other, CardTag.Cho);
        FinishMelody(player, CardTag.Ki);
        FinishMelody(player, CardTag.Ki);
        check(Resolve("F:ExtraHitsPerMelody") == (5m, 3), "extra hits count distinct owner melodies, excluding another player and duplicate plays");
        FinishMelody(player, CardTag.Wah, CardTag.Cho);
        check(Resolve("F:ExtraHitsPerMelody") == (5m, 7), "extra hits scale by all three finished melody kinds");

        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var pileType = solver.GetType("CombatSolver.Engine.Common.SimCardPile")!;
        foreach (var (field, type, tags) in new[] { ("_hand", PileType.Hand, new[] { CardTag.Wah, CardTag.Cho }),
                     ("_discardPile", PileType.Discard, new[] { CardTag.Ki }), ("_exhaustPile", PileType.Exhaust, new[] { CardTag.Shoot }),
                     ("_drawPile", PileType.Draw, Array.Empty<CardTag>()), ("_playPile", PileType.Play, Array.Empty<CardTag>()) })
        {
            var cards = Array.CreateInstance(predictedType, tags.Length == 0 ? 0 : 1);
            if (cards.Length > 0)
            {
                var card = (FoolModifierFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolModifierFixtureCard));
                card.Melodies = tags;
                cards.SetValue(Activator.CreateInstance(predictedType, [card, card]), 0);
            }
            playerState.GetType().GetField(field, fields)!.SetValue(playerState, Activator.CreateInstance(pileType, [type, cards]));
        }
        check(Resolve("F:DamagePerMelodyCard") == (9m, 1), "melody card damage includes all piles and counts a multi-melody card once");

        CardModel Card(bool sadness) => (CardModel)RuntimeHelpers.GetUninitializedObject(sadness ? typeof(Sadness) : typeof(Joy));
        var rootField = combat.GetType().GetField("_rootHistory", fields)!;
        var root = RuntimeHelpers.GetUninitializedObject(rootField.FieldType);
        var generatedProperty = root.GetType().GetProperty("CardsGenerated")!;
        var rootType = generatedProperty.PropertyType.GetElementType()!;
        var rootEntries = Array.CreateInstance(rootType, 4);
        for (var index = 0; index < rootEntries.Length; index++)
        {
            var entry = RuntimeHelpers.GetUninitializedObject(rootType);
            rootType.GetField("<Creator>k__BackingField", fields)!.SetValue(entry, index == 2 ? other : player);
            rootType.GetField("<Card>k__BackingField", fields)!.SetValue(entry, Card(index != 3));
            rootEntries.SetValue(entry, index);
        }
        generatedProperty.SetValue(root, rootEntries);
        rootField.SetValue(combat, root);
        for (var index = 0; index < 3; index++)
        {
            var entry = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionCardGeneratedEntry");
            var actor = index == 1 ? other : player;
            entry.GetType().GetProperty("Creator")!.SetValue(entry, actor);
            var cardProperty = entry.GetType().GetProperty("Card")!;
            var snapshot = Activator.CreateInstance(cardProperty.PropertyType,
                [Card(index != 2), actor, index != 2 ? "SADNESS" : "JOY", 0, CardType.Skill]);
            cardProperty.SetValue(entry, snapshot);
            tail.Add(entry);
        }
        check(Resolve("F:DamagePerSadnessCreated") == (11m, 1), "Sadness damage combines native root and branch histories and excludes Joy and another player");
        tail.Clear();
        check(Resolve("F:DamagePerSadnessCreated") == (9m, 1), "Sadness count reads the current branch history without stale totals");

        var impaled = (ImpaledPower)RuntimeHelpers.GetUninitializedObject(typeof(ImpaledPower));
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(impaled, true);
        typeof(PowerModel).GetField("_owner", fields)!.SetValue(impaled, target);
        typeof(PowerModel).GetField("_amount", fields)!.SetValue(impaled, 1);
        combat.GetType().GetField("_effectivePowers", fields)!.SetValue(combat, new PowerModel[] { impaled });
        check(Resolve("F:DoubleAgainstImpaled", target) == (10m, 1), "Impaled damage doubles for any applier's arrow on the selected target");
        check(Resolve("F:DoubleAgainstImpaled", otherTarget) == (5m, 1) && Resolve("F:DoubleAgainstImpaled") == (5m, 1),
            "Impaled damage does not leak to another or missing target");
        combat.GetType().GetField("_effectivePowers", fields)!.SetValue(combat, Array.Empty<PowerModel>());
        check(Resolve("F:DoubleAgainstImpaled", target) == (5m, 1), "removing a branch's Impaled power removes its damage multiplier");
    }
}

internal sealed class FoolModifierFixtureCard : CardModel
{
    private FoolModifierFixtureCard() : base(0, CardType.Skill, CardRarity.Common, TargetType.Self) { }
    internal MegaCrit.Sts2.Core.Entities.Cards.CardTag[] Melodies = [];
    public override IEnumerable<MegaCrit.Sts2.Core.Entities.Cards.CardTag> Tags => Melodies;
}
