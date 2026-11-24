using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using AutoAnthonyCombatSolverBridge.Translation;
using AutoAnthonyCombatSolverBridge.Translation.Handlers;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

internal static class FoolAimChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var solver = Assembly.Load("CombatSolver");
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string template, int amount = 3)
        {
            var atom = atoms.Single(atom => atom.Template == template);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec:
                spec with { Values = spec.Values.Select(slot => slot with { BaseValue = amount }).ToArray() });
        }
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        typeof(Player).GetField("<Creature>k__BackingField", fields)!.SetValue(player, owner);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("_trace", fields)!.SetValue(simulator,
            Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.PredictionTrace")!));
        var store = Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.PredictionStateStore")!)!;
        simulator.GetType().GetField("<StateStore>k__BackingField", fields)!.SetValue(simulator, store);
        var power = (AimPower)RuntimeHelpers.GetUninitializedObject(typeof(AimPower));
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
        typeof(PowerModel).GetField("_owner", fields)!.SetValue(power, owner);
        typeof(PowerModel).GetField("_amount", fields)!.SetValue(power, 5);
        var modifier = Op("F:AimMultiplier");
        var card = Catalog165Card.Create([modifier], GeneratedCardType.Attack, 1, player);
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        object Wrap(CardModel source) => Activator.CreateInstance(predictedType, [source, source])!;
        var context = Empty("CombatSolver.Engine.InCombat.Mirrors.Hooks.Damage.ModifyDamageMirrorContext");
        void Set(string property, object? value) => context.GetType().GetProperty(property)!.SetValue(context, value);
        Set("Simulator", simulator); Set("Target", null); Set("Dealer", owner); Set("Amount", 8m);
        Set("Props", ValueProp.Move | ValueProp.FromArrow); Set("CardSource", Wrap(card)); Set("CardPlay", null);
        var invoke = solver.GetType("CombatSolver.Engine.InCombat.Mirrors.Hooks.Damage.ModifyDamageMirrors")!
            .GetMethod("InvokeAdditive", BindingFlags.Static | BindingFlags.Public)!;
        decimal Bonus() => (decimal)invoke.Invoke(null, [power, context])!;
        var ready = BridgeBootstrap.IsReady;
        var harmony = new Harmony("aa_bridge_fool_aim_native_bonus");
        try
        {
            var patch = typeof(CompatibilityGuard).Assembly.GetType("AutoAnthonyCombatSolverBridge.Translation.FoolAimDamagePatch");
            if (patch is not null) check(harmony.CreateClassProcessor(patch).Patch() is { Count: > 0 },
                "Fool Aim patch installs on the real native mirror method");
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, true);
            check(Bonus() == 15m, "generated Aim multiplier applies to the native registered Aim bonus");
            var stacked = Catalog165Card.Create([modifier, Op("F:AimMultiplier", 2)], GeneratedCardType.Attack, 1, player);
            Set("CardSource", Wrap(stacked));
            check(Bonus() == 30m, "multiple Aim modifiers multiply in operation order");
            var ordinary = Catalog165Card.Create([], GeneratedCardType.Attack, 1, player);
            Set("CardSource", Wrap(ordinary));
            check(Bonus() == 5m, "generated cards without Aim modifiers retain the native bonus");
            Set("CardSource", Wrap(card)); Set("Props", ValueProp.Move);
            check(Bonus() == 0m, "Aim multiplier does not enable Aim on a non-arrow attack");
            Set("Props", ValueProp.Unpowered | ValueProp.FromArrow);
            check(Bonus() == 0m, "Aim multiplier preserves native unpowered filtering");
            Set("Props", ValueProp.Move | ValueProp.FromArrow); Set("Dealer", RuntimeHelpers.GetUninitializedObject(typeof(Creature)));
            check(Bonus() == 0m, "Aim multiplier preserves native dealer ownership filtering");
            Set("Dealer", owner);
            var aimStateType = solver.GetType("CombatSolver.Engine.InCombat.Mirrors.Hooks.Attack.AimPowerMirrors+State")!;
            var get = store.GetType().GetMethods().Single(method => method.Name == "Get" && method.IsGenericMethodDefinition
                && method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 1).MakeGenericMethod(aimStateType);
            var aimState = get.Invoke(store, [power])!;
            aimStateType.GetField("HasLatchedCommand")!.SetValue(aimState, true);
            aimStateType.GetField("SourceIdentity")!.SetValue(aimState, ordinary);
            check(Bonus() == 0m, "Aim multiplier cannot bypass the native latched source identity");
            aimStateType.GetField("SourceIdentity")!.SetValue(aimState, card);
            check(Bonus() == 15m, "Aim multiplier still applies to the native latched source");
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, false);
            check(Bonus() == 5m, "Aim patch preserves native behavior before bridge readiness");
        }
        finally { harmony.UnpatchAll(harmony.Id); typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, ready); }

        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        playersField.SetValue(state, players);
        var increase = Op("F:IncreaseAimRun");
        var live = Catalog165Card.Create([Op("F:Aim"), increase], GeneratedCardType.Skill, 1, player);
        var branch = Catalog165Card.Create([Op("F:Aim"), increase], GeneratedCardType.Skill, 1, player);
        var deck = Catalog165Card.Create([], GeneratedCardType.Skill, 1, player);
        live.DeckVersion = branch.DeckVersion = deck;
        var name = (string)typeof(ChaosCardModel).Assembly.GetType("AutoAnthony.ChaosOperationVariables")!
            .GetMethod("Name", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
                [typeof(GeneratorOperation), typeof(int)], null)!
            .Invoke(null, [branch.Generated.Operations[0], 0])!;
        var aimValue = new DynamicVar(name, 3m);
        typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(branch, new DynamicVarSet([aimValue]));
        typeof(ChaosCardModel).GetField("_dynamicVariablesDefinition", fields)!.SetValue(branch, branch.Generated);
        var predicted = Activator.CreateInstance(predictedType, [live, branch])!;
        foreach (var (field, type) in new[] { ("_hand", PileType.Hand), ("_drawPile", PileType.Draw),
                     ("_discardPile", PileType.Discard), ("_exhaustPile", PileType.Exhaust), ("_playPile", PileType.Play) })
        {
            var cards = Array.CreateInstance(predictedType, type == PileType.Hand ? 1 : 0);
            if (cards.Length > 0) cards.SetValue(predicted, 0);
            playerState.GetType().GetField(field, fields)!.SetValue(playerState,
                Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.SimCardPile")!, [type, cards]));
        }
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        mirror.GetType().GetProperty("Card")!.SetValue(mirror, predicted);
        var growthContext = (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
            [mirror, branch, new OperationShape(1, increase.Scope, increase.RuntimeSpec!), null, false,
                new OperationResolutionState(), 0m, null, false, true])!;
        var handler = new FoolOperationHandler();
        check(handler.ValidateSupport(growthContext.Shape) is null, "permanent Aim growth is admitted with branch-owned source resolution");
        handler.Execute(growthContext);
        var extraAim = typeof(ChaosCardModel).GetProperty("ExtraAim")!;
        check(Equals(extraAim.GetValue(branch), 3) && Equals(extraAim.GetValue(live), 0) && Equals(extraAim.GetValue(deck), 0),
            "Aim growth mutates only the branch source and leaves live combat and deck objects unchanged");
        check(aimValue.BaseValue == 6m && Equals(typeof(ChaosCardModel).GetMethod("OperationAmount", fields)!.Invoke(branch, [0]), 6),
            "Aim growth updates the native cached operation value used by subsequent plays");
    }
}
