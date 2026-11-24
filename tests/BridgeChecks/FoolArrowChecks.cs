using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthonyCombatSolverBridge.Translation;
using AutoAnthonyCombatSolverBridge.Translation.Handlers;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.ValueProps;

// The real handler builds an AttackCommand and crosses the native ShootArrowAt seam.
// The seam supplies resolved results; the native arrow hooks and attack engine are not mocked as "tested" here.
internal static class FoolArrowChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var atom = CharacterComponentCatalogs.Get(fool).Atoms.Single(atom => atom.Template == "F:ShootArrow");
        var shoot = new GeneratorOperation(atom.Template, atom.Scope, "unused", new Dictionary<string, int>(),
            RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var target = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        typeof(Player).GetField("<Creature>k__BackingField", fields)!.SetValue(player, owner);
        typeof(Player).GetField("<Character>k__BackingField", fields)!.SetValue(player, RuntimeHelpers.GetUninitializedObject(typeof(Fool)));
        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        players.Add(player, RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]));
        playersField.SetValue(state, players);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        OperationExecutionContext Context(int hits, Creature? victim, GeneratedCardType type = GeneratedCardType.Attack, bool shoots = true)
        {
            var damage = new GeneratorOperation("T:D", OperationScope.SingleEnemyOnly, "unused", new Dictionary<string, int>(),
                RuntimeSpec: new(1, "deal_damage", "selected", "selected_enemy", "none", "none", "any", [], [new("damage", 8), new("hits", hits)]));
            var card = Catalog165Card.Create(shoots ? [shoot, damage] : [damage], type, 1, player);
            var predicted = Activator.CreateInstance(solver.GetType("CombatSolver.Engine.Common.PredictedCard")!, [card, card]);
            mirror.GetType().GetProperty("Card")!.SetValue(mirror, predicted);
            mirror.GetType().GetProperty("CardPlay")!.SetValue(mirror, new CardPlay
            {
                Card = card, Player = player, Target = victim,
                Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                PlayCount = 1, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard
            });
            return (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, card, new OperationShape(shoots ? 1 : 0, damage.Scope, damage.RuntimeSpec!), victim, false,
                    new OperationResolutionState { LastDamageDealt = 41 }, 0m, null, false, true])!;
        }
        var harmony = new Harmony("aa_bridge_fool_arrow_dispatch");
        harmony.Patch(simulator.GetType().GetMethod("ShootArrowAt")!,
            prefix: new HarmonyMethod(typeof(FoolArrowCallCapture).GetMethod("Prefix")!));
        try
        {
            var handler = new DamageHandler();
            FoolArrowCallCapture.Calls = 0;
            FoolArrowCallCapture.Success = true;
            FoolArrowCallCapture.Results = [];
            var zero = Context(0, target);
            handler.Execute(zero);
            check(FoolArrowCallCapture.Calls == 1, "zero-hit Shoot damage still enters native arrow consumption and hooks");
            var command = (AttackCommand)FoolArrowCallCapture.Arguments[3];
            check(Equals(typeof(AttackCommand).GetField("_hitCount", fields)!.GetValue(command), 0)
                && command.DamageProps.HasFlag(ValueProp.FromArrow)
                && ReferenceEquals(command.ModelSource, zero.Card) && ReferenceEquals(command.Attacker, owner)
                && ReferenceEquals(FoolArrowCallCapture.Arguments[2], mirror.GetType().GetProperty("Card")!.GetValue(mirror))
                && ReferenceEquals(command.CardPlay, mirror.GetType().GetProperty("CardPlay")!.GetValue(mirror)),
                "arrow command preserves zero hits, arrow props, owner and generated source");
            check(zero.Resolution!.ShotArrow && zero.Resolution.LastDamageDealt == 0,
                "zero-hit arrow records successful shot with empty damage results");
            FoolArrowCallCapture.Results = [new DamageResult(target, ValueProp.Move | ValueProp.FromArrow)
                { UnblockedDamage = 7, OverkillDamage = 3, WasTargetKilled = true }];
            var two = Context(2, target);
            handler.Execute(two);
            command = (AttackCommand)FoolArrowCallCapture.Arguments[3];
            check(Equals(typeof(AttackCommand).GetField("_damagePerHit", fields)!.GetValue(command), 8m)
                && Equals(typeof(AttackCommand).GetField("_hitCount", fields)!.GetValue(command), 2)
                && ReferenceEquals(FoolArrowCallCapture.Arguments[0], target)
                && ReferenceEquals(FoolArrowCallCapture.Arguments[1], player),
                "Shoot damage sends computed damage, hits, target and owner to the native arrow command");
            check(two.Resolution!.ShotArrow && two.Resolution.LastDamageDealt == 10 && two.Resolution.LastAttackKilled,
                "arrow results replace prior damage and preserve kill plus overkill accounting");
            FoolArrowCallCapture.Success = false;
            FoolArrowCallCapture.Results = [];
            var unavailable = Context(1, target);
            unavailable.Resolution!.ShotArrow = true;
            handler.Execute(unavailable);
            check(!unavailable.Resolution.ShotArrow && unavailable.Resolution.LastDamageDealt == 0,
                "unsuccessful native arrow attempt clears the prior success flag and causes no damage");
            var calls = FoolArrowCallCapture.Calls;
            var absent = Context(1, null);
            handler.Execute(absent);
            check(FoolArrowCallCapture.Calls == calls && absent.Resolution!.LastDamageDealt == 41,
                "missing arrow target leaves resolution unchanged without consuming an arrow");
            handler.Execute(Context(0, target, shoots: false));
            check(FoolArrowCallCapture.Calls == calls, "ordinary zero-hit damage keeps its existing no-op behavior");
            FoolArrowCallCapture.Success = true;
            var power = Context(1, target, GeneratedCardType.Power);
            handler.Execute(power);
            check(FoolArrowCallCapture.Calls == calls + 1 && power.Resolution!.ShotArrow,
                "Shoot modifier takes the native arrow path even when the source is a power card");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}

internal static class FoolArrowCallCapture
{
    internal static int Calls;
    internal static bool Success;
    internal static object[] Arguments = [];
    internal static DamageResult[] Results = [];
    public static bool Prefix(object[] __args, ref bool __result)
    {
        Calls++;
        Arguments = __args;
        var attack = (AttackCommand)__args[3];
        ((List<List<DamageResult>>)typeof(AttackCommand).GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(attack)!)
            .Add(Results.ToList());
        __result = Success;
        return false;
    }
}
