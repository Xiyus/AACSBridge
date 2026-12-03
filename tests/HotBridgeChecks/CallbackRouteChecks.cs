using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;

internal static class CallbackRouteChecks
{
    internal static void Run(Action<bool,string> check)
    {
        CheckDraw(1,check);
        var shuffle = ChoiceChecks.Atom("CL:WheneverDrawPileShuffled");
        var retain = ChoiceChecks.Atom("A:ruleRetainHand");
        check(ChaosCallbackRoutes.Accepts(shuffle) &&
            ChaosCallbackRoutes.MethodsFor(shuffle).Contains("Power.AfterShuffle") &&
            ChaosCallbackRoutes.MethodsFor(shuffle).Contains("Power.FireTriggerAt") &&
            !ChaosCallbackRoutes.MethodsFor(shuffle).Contains("Power.AfterCardPlayed") &&
            ChaosCallbackRoutes.MethodsFor(retain).Contains("Power.ShouldFlush"),
            "shuffle delivery and hand retention depend on their own native power hooks");
        check(!ChaosCallbackRoutes.KnownCardType(typeof(AdditionalListener)) && ChaosCallbackRoutes.KnownCardType(typeof(ArtworkOnly)),
            "a new lifecycle override affects its holder while a custom portrait stays usable");
    }

    private abstract class AdditionalListener : ChaosCardModel
    {
        public override Task AfterShuffle(PlayerChoiceContext choiceContext, Player player) => Task.CompletedTask;
    }
    private abstract class ArtworkOnly : ChaosCardModel
    {
        public override string PortraitPath => "";
    }

    // The draw-hook fixture changes a single instruction on disk; the expected sign
    // is supplied by the fixture, independently of the bridge's interpretation.
    internal static void CheckDraw(int sign, Action<bool,string> check)
    {
        var draw = ChoiceChecks.Amount(ChoiceChecks.Atom("R:DamageUpWhenDrawn"),3);
        var attack = ChoiceChecks.Amount(ChoiceChecks.Atom("T:D"),10);
        var card = ChoiceChecks.Card(attack,draw);
        check(ChaosCallbackRoutes.Accepts(draw) && ChaosCallbackRoutes.DrawDamage.Apply(3) == sign * 3,
            "draw compiler reads the installed arithmetic and amount");
        check(ChaosHotCompiler.TryCompile(card,false,out var program,out _) && ChaosHotCompiler.IsManualOnly(card),
            "the composite attack and its pile listener both compile");
        var live = (ChaosCard000)RuntimeHelpers.GetUninitializedObject(typeof(ChaosCard000));
        AccessTools.Field(typeof(ChaosCardModel),"_editorDefinition").SetValue(live,card);
        AccessTools.Field(typeof(ChaosCardModel),"_extraDamage").SetValue(live,sign * 3);
        check(ChaosInstanceGrowth.TryGet(live,out short imported,out _) && imported == sign * 3,
            "a live draw delta can enter the root with the installed sign");

        var rules = ChoiceChecks.Rules();
        foreach (var p in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
            p.SetValue(rules,Array.CreateInstance(p.PropertyType.GetElementType()!,0));
        AccessTools.Property(typeof(HotRules),"Monsters").SetValue(rules,new[] { Activator.CreateInstance<HotMonsterDef>() });
        var def = rules.Cards[2];
        ChaosPassiveRules.Capture(def,card);
        ChaosInstanceGrowth.Capture(def,card);
        var harmony = new Harmony("AACS.Tests.DrawCallback");
        try
        {
            HotPatchScope.Run(harmony,() => ChaosPassiveRules.Install(harmony));
            var root = ChoiceChecks.State((20,2,HotPileKind.Draw));
            root.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in root,rules);
            var branch = root;
            var scratch = new HotExecScratch();
            HotColdSidecar? cold = null;
            HotCombatEngine.DrawCards(ref branch,ref cold,rules,scratch,1,false);
            check(branch.HandCount == 1 && ChaosInstanceGrowth.Damage(def,in branch.Cards[0]) == sign * 3 &&
                ChaosInstanceGrowth.Damage(def,in root.Cards[0]) == 0, "the drawn copy carries its own signed delta");
            HotPiles.MoveCard(ref branch,0,HotPileKind.Play,0);
            ChaosDirect.Execute(ref branch,ref cold,rules,scratch,0,0,0,program);
            check(branch.Enemies[0].Vital.CurrentHp == root.Enemies[0].Vital.CurrentHp - (10 + sign * 3),
                "attack damage includes the signed growth from the actual draw");
            ref var wide = ref root.Cards[0];
            ChaosInstanceGrowth.AddScalar(def,ref wide,false,sign * 40_000);
            check(ChaosInstanceGrowth.Damage(def,in wide) == sign * 40_000, "instance growth survives the 16-bit boundary");
            ChaosInstanceGrowth.AddScalar(def,ref wide,false,-sign * 40_000);
            ChaosInstanceGrowth.AddScalar(def,ref wide,false,sign < 0 ? short.MinValue : short.MaxValue);
            check(ChaosInstanceGrowth.Damage(def,in wide) == (sign < 0 ? short.MinValue : short.MaxValue),
                "returning to the boundary does not resurrect an old overflow");
        }
        finally { HotPatchScope.Run(harmony,() => harmony.UnpatchAll(harmony.Id)); }
    }

    internal static void CheckMelodyUpdate(Action<bool,string> check)
    {
        var harmony = new Harmony("AACS.Tests.UpdatedReplay");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ChaosMelodyReplayPower),"ModifyCardPlayCount"),
                transpiler: new HarmonyMethod(typeof(CallbackRouteChecks),nameof(TwoMorePlays)));
            check(ChaosCallbackRoutes.AddedMelodyPlays == 2, "melody replay count is decoded from the installed callback");
            HotPatchScope.Run(harmony,() => ChaosAuxPowers.Install(harmony));
            var rules = ChoiceChecks.Rules();
            foreach (var p in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
                p.SetValue(rules,Array.CreateInstance(p.PropertyType.GetElementType()!,0));
            var ctx = new HotRootBuilder.BuilderContext();
            var replay = ChaosAuxPowers.Register(ctx,ChaosAuxPowers.Kind.Melody);
            AccessTools.Property(typeof(HotRules),"Powers").SetValue(rules,ctx.Powers.ToArray());
            AccessTools.Property(typeof(HotCardDef),"MelodyTagMask").SetValue(rules.Cards[2],(byte)2);
            var state = ChoiceChecks.State();
            state.PowerCount = 1;
            state.Powers[0] = new() { PowerDefId=replay, Amount=3, Aux0=2 };
            state.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in state,rules);
            HotColdSidecar? cold = null;
            var play = new HotHookArgs { CardDefId=2, PlayCount=1 };
            HotCombatEngine.DispatchHooks(ref state,ref cold,rules,new HotExecScratch(),HotHookMask.ModifyCardPlayCount,ref play);
            check(play.PlayCount==3 && state.Powers[0].Amount==2, "the new replay bonus adds two plays and consumes one charge");
        }
        finally { HotPatchScope.Run(harmony,() => harmony.UnpatchAll(harmony.Id)); }
    }

    internal static void CheckOpaqueSchedule(Action<bool,string> check)
    {
        var harmony = new Harmony("AACS.Tests.UnknownSchedule");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ChaosCompositePower),"AfterShuffle"),
                postfix: new HarmonyMethod(typeof(CallbackRouteChecks),nameof(UnknownSideEffect)));
            var trigger = ChoiceChecks.Atom("CL:WheneverDrawPileShuffled");
            var payoff = ChoiceChecks.Atom("N:E") with { Parameters = new Dictionary<string,int> { ["triggerIndex"]=0 } };
            var invalid = ChoiceChecks.Card(trigger,payoff);
            var separate = ChoiceChecks.Card(ChoiceChecks.Atom("A:turnEnd"),payoff);
            check(!ChaosHotCompiler.TryCompile(invalid,false,out _,out _) && !ChaosHotCompiler.IsManualOnly(invalid),
                "an unknown post-shuffle callback rejects the host, including its linked payout");
            check(ChaosHotCompiler.TryCompile(separate,false,out _,out _) && ChaosHotCompiler.IsManualOnly(separate),
                "the separate turn-end listener still compiles its payout");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    internal static void CheckOpaqueDraw(Action<bool,string> check)
    {
        var harmony = new Harmony("AACS.Tests.UnknownDrawArm");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ChaosCardModel),"AfterCardDrawn"),
                transpiler: new HarmonyMethod(typeof(CallbackRouteChecks),nameof(UnknownDrawArm)));
            var growth = ChoiceChecks.Atom("R:DamageUpWhenDrawn");
            var discount = ChoiceChecks.Atom("R:CostDownWhenDrawn");
            check(!ChaosCallbackRoutes.Accepts(growth) && ChaosCallbackRoutes.Accepts(discount) &&
                ChaosCallbackRoutes.Accepts(ChoiceChecks.Atom("N:E")), "an opaque damage-draw arm preserves the cost arm and the inert path");
            check(!ChaosHotCompiler.TryCompile(ChoiceChecks.Card(discount,growth),false,out _,out _) &&
                ChaosHotCompiler.TryCompile(ChoiceChecks.Card(discount),false,out _,out _), "one opaque draw operand excludes its entire host");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static IEnumerable<CodeInstruction> UnknownDrawArm(IEnumerable<CodeInstruction> original)
    {
        foreach (var ins in original)
        {
            yield return ins;
            if (ins.Calls(AccessTools.PropertyGetter(typeof(ChaosCardModel),"ExtraDamage")))
                yield return CodeInstruction.Call(typeof(CallbackRouteChecks),nameof(UnknownSideEffect));
        }
    }

    private static void UnknownSideEffect() => throw new InvalidOperationException("Compiler executed a game callback");

    private static IEnumerable<CodeInstruction> TwoMorePlays(IEnumerable<CodeInstruction> original)
    {
        var code = original.ToList();
        int add = code.FindIndex(i => i.opcode == OpCodes.Add);
        if (add <= 0 || !code[add-1].LoadsConstant(1)) throw new InvalidDataException("Expected one native extra melody play");
        code[add-1].opcode = OpCodes.Ldc_I4_2;
        return code;
    }
}
