using System.Reflection;
using System.Reflection.Emit;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.ValueProps;

internal static class PrimitiveRouteChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach (var (template, variant, expected, power) in new[]
        {
            ("R:GainStars", "immediate", HotCardOpKind.GainStars, HotPowerId.None),
            ("N:Heal", "immediate", HotCardOpKind.Heal, HotPowerId.None),
            ("N:HP-", "immediate", HotCardOpKind.LoseHp, HotPowerId.None),
            ("T:LoseHp", "immediate", HotCardOpKind.LoseHp, HotPowerId.None),
            ("N:Vigor", "vigor", HotCardOpKind.ApplyPowerSelf, HotPowerId.VigorPower),
            ("N:LoseDex", "dexterity_loss", HotCardOpKind.ApplyPowerSelf, HotPowerId.DexterityPower),
            ("N:RetainHandThisTurn", "retain_hand_this_turn", HotCardOpKind.ApplyPowerSelf, HotPowerId.RetainHandPower),
            ("N:AllWeak", "weak", HotCardOpKind.ApplyPowerAllEnemies, HotPowerId.WeakPower),
            ("N:AllTempStrengthLoss", "strength_loss_this_turn", HotCardOpKind.ApplyPowerAllEnemies, HotPowerId.ManglePower),
            ("T:Apply", "vulnerable_double", HotCardOpKind.ApplyPowerTarget, HotPowerId.VulnerablePower),
            ("T:Apply", "vulnerable", HotCardOpKind.ApplyPowerTarget, HotPowerId.VulnerablePower)
        })
        {
            var op = ChoiceChecks.Atom(template, variant);
            check(ChaosImmediateEffects.Handles(op.RuntimeSpec) && ChaosImmediateEffects.HasNativeRoute(op.RuntimeSpec!) &&
                ChaosHotCompiler.TryCompile(ChoiceChecks.Card(op), false, out var plan, out _, p => p == power ? (ushort)42 : (ushort)0) &&
                plan.Ops.Single().Op == expected && (power == HotPowerId.None || plan.Ops[0].Arg0 == 42),
                $"installed {template}/{variant} binds its reached game command");
        }
        var variants = new[] { ("gain_block", HotPowerId.BlockNextTurnPower), ("draw_cards", HotPowerId.DrawCardsNextTurnPower),
            ("gain_energy", HotPowerId.EnergyNextTurnPower) };
        foreach (var (opcode, power) in variants)
            check(ChaosImmediateRoute.ReadInstalled(opcode, "next_turn", "self", null)?.Power == power,
                $"{opcode} next_turn reads its concrete PowerCmd.Apply type");
        check(ChaosImmediateEffects.Compile(GeneratedCardType.Skill, ChoiceChecks.Atom("N:Vigor"), new(4), false, _ => 0) == null,
            "a missing power definition declines the decoded card without emitting an instruction");

        WithUpdatedCommands(() =>
        {
            var damage = ChaosImmediateRoute.ReadInstalled("lose_hp", "immediate", "self", null)!.Bind(GeneratedCardType.Skill, new(6), false)!;
            var enemy = ChaosImmediateRoute.ReadInstalled("lose_hp", "immediate", "selected_enemy", null)!.Bind(GeneratedCardType.Skill, new(6), false)!;
            check(damage.DamageProps == (ValueProp.Move | ValueProp.Unpowered) && !damage.NativeScalar &&
                enemy.DamageProps == (ValueProp.Unpowered | ValueProp.Unblockable),
                "changed self damage preserves its new Block interaction independently of enemy damage");
            var rules = ChoiceChecks.Rules();
            foreach (var property in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
                property.SetValue(rules, Array.CreateInstance(property.PropertyType.GetElementType()!, 0));
            typeof(HotRules).GetProperty(nameof(HotRules.Monsters))!.SetValue(rules, new[] { Activator.CreateInstance<HotMonsterDef>() });
            var state = ChoiceChecks.State();
            state.Player.Block = state.Enemies[0].Vital.Block = 4;
            var scratch = new HotExecScratch();
            scratch.BeginAction([]);
            HotColdSidecar? cold = null;
            var plan = new ChaosDirectPlan([damage, enemy], false, false, false, false, false);
            ChaosDirect.Execute(ref state, ref cold, rules, scratch, 0, 0, 0, new([], 0, 0, 0, 1, plan));
            check(state.Player is { CurrentHp: 48, Block: 0 } && state.Enemies[0].Vital is { CurrentHp: 44, Block: 4 },
                "the changed self command consumes four Block while the enemy command bypasses its four Block");
            check(ChaosImmediateRoute.ReadInstalled("gain_stars", "immediate", "self", null)?.Kind == HotCardOpKind.GainEnergy,
                "swapping the native stars command for energy changes the compiled resource");
            var dex = ChaosImmediateRoute.ReadInstalled("apply_power", "dexterity_loss", "self", "dexterity_loss");
            check(dex is { Power: HotPowerId.DexterityPower, Negative: false } && dex.Bind(GeneratedCardType.Skill, new(4), false)?.Amount.Value == 4,
                "removing upstream negation compiles a positive amount on the same Dexterity power");
        });
    }

    internal static void WithUpdatedCommands(Action test)
    {
        var harmony = new Harmony("AACS.PrimitiveRouteChecks");
        try
        {
            var common = AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredCommon"));
            var self = AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredSelfPower"));
            harmony.Patch(common, transpiler: new(typeof(PrimitiveRouteChecks), nameof(ChangeCommands)));
            harmony.Patch(self, transpiler: new(typeof(PrimitiveRouteChecks), nameof(ChangeSign)));
            test();
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static IEnumerable<CodeInstruction> ChangeCommands(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var resource = code.Single(i => i.operand is MethodInfo { Name: "GainStars" } m && m.DeclaringType == typeof(PlayerCmd));
        resource.operand = AccessTools.Method(typeof(PlayerCmd), "GainEnergy", [typeof(decimal), typeof(Player)]);
        int damage = code.FindIndex(i => i.operand is MethodInfo { Name: "Damage" } m && m.DeclaringType == typeof(CreatureCmd));
        int flag = code.FindLastIndex(damage, i => i.LoadsConstant((int)(ValueProp.Unblockable | ValueProp.Unpowered | ValueProp.Move)));
        if (flag < 0 || code[flag].opcode != OpCodes.Ldc_I4_S) throw new InvalidDataException("Missing self damage properties");
        code[flag].operand = (sbyte)(ValueProp.Unpowered | ValueProp.Move);
        return code;
    }

    private static IEnumerable<CodeInstruction> ChangeSign(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var ins in instructions)
        {
            if (ins.opcode == OpCodes.Neg) ins.opcode = OpCodes.Nop;
            yield return ins;
        }
    }
}

// Run this group in its own process, as an installed update would be loaded on game startup.
internal static class PrimitiveUpstreamChecks
{
    internal static void Run(Action<bool,string> check) => PrimitiveRouteChecks.WithUpdatedCommands(() =>
    {
        foreach (bool upgraded in new[] { false, true })
        {
            var dex = ChoiceChecks.Amount(ChoiceChecks.Atom("N:LoseDex"), 4);
            var hp = ChoiceChecks.Amount(ChoiceChecks.Atom("N:HP-"), 6);
            var stars = ChoiceChecks.Amount(ChoiceChecks.Atom("R:GainStars"), 3);
            var card = ChoiceChecks.Card(dex, hp, stars);
            check(ChaosHotCompiler.TryCompile(card, upgraded, out var program, out _, id => id == HotPowerId.DexterityPower ? (ushort)42 : (ushort)0)
                && program.Direct?.Steps is [var power, var damage, var resource] && power.Native.Arg0 == 42 &&
                power.Amount.Value == 4 && power.Variant == "" && damage.DamageProps == (ValueProp.Move | ValueProp.Unpowered) &&
                resource.Native.Op == HotCardOpKind.GainEnergy && ChaosHotCompiler.IsManualOnly(card),
                $"normal compilation binds the updated power sign, damage properties and resource together (upgraded={upgraded})");
        }
    });
}
