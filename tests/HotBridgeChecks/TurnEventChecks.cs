using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

internal static class TurnEventChecks
{
    internal static void Run(Action<bool,string> check, Context ctx, HotRules rules, CombatHotState initial)
    {
        GeneratedCard Sample(GeneratedCharacter character, int slot)
        {
            var generator = new RandomCardGenerator(character, 614);
            return Enumerable.Range(0, slot + 1).Select(_ => generator.Generate()).ToArray()[slot];
        }
        var source = Sample(GeneratedCharacter.Regent, 60);
        check(ChaosHotCompiler.TryCompile(source, false, out _, out _) && ChaosHotCompiler.TryCompile(source, true, out _, out _),
            "a single composite compiles both turn-start and card-play roots on both forms");
        source = Sample(GeneratedCharacter.Colorless, 41);
        if (!ChaosHotCompiler.TryCompile(source, false, out var compiled, out var reason) || compiled.Turns == null)
            throw new InvalidOperationException($"draw threshold failed: {reason}");
        ushort id = (ushort)ctx.Cards.Count;
        var def = ChaosHotImport.MakeDefinition(id, id, "COUNT_DRAW", HotCardDomain.Colorless,
            CardType.Power, CardRarity.Common, TargetType.None, null, compiled, compiled, 0, null);
        ctx.Cards.Add(def);
        ChaosTurnRules.Capture(ctx, def, compiled.Turns, compiled.Turns);
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Cards)).SetValue(rules, ctx.Cards.ToArray());
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, ctx.Powers.ToArray());
        var state = initial;
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        state.Cards[0].CardDefId = id;
        ChaosTurnRules.Arm(ref state, ref cold, rules, scratch, in state.Cards[0]);
        var draw = new HotHookArgs { ActorSlot = 0, CardIdx = 0, CardUid = state.Cards[0].CardUid, CardDefId = id };
        int threshold = source.Operations[0].RuntimeSpec!.Values.First(v => v.Id == "threshold").BaseValue;
        int amount = source.Operations[1].RuntimeSpec!.Values.First().BaseValue;
        for (int i = 1; i < threshold; i++)
            HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.AfterCardDrawn, ref draw);
        var sibling = state;
        HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.AfterCardDrawn, ref draw);
        check(state.Energy == initial.Energy + amount && sibling.Energy == initial.Energy,
            "draw threshold remainders belong to each search branch");
        HotCombatEngine.DispatchHooks(ref sibling, ref cold, rules, scratch, HotHookMask.AfterCardDrawn, ref draw);
        check(sibling.Energy == state.Energy, "a cloned threshold listener retains its original remainder");

        ushort Install(GeneratedCard sample)
        {
            if (!ChaosHotCompiler.TryCompile(sample, false, out var body, out var why) || body.Turns == null)
                throw new InvalidOperationException(sample.EnglishDescription + " " + why);
            ushort index = (ushort)ctx.Cards.Count;
            var definition = ChaosHotImport.MakeDefinition(index, index, "SCHEDULED_" + index, HotCardDomain.Colorless,
                CardType.Power, CardRarity.Common, TargetType.None, null, body, body, 0, null);
            ctx.Cards.Add(definition);
            ChaosTurnRules.Capture(ctx,definition,body.Turns,body.Turns);
            AccessTools.Property(typeof(HotRules),nameof(HotRules.Cards)).SetValue(rules,ctx.Cards.ToArray());
            AccessTools.Property(typeof(HotRules),nameof(HotRules.Powers)).SetValue(rules,ctx.Powers.ToArray());
            return index;
        }
        var blockEvent = Sample(GeneratedCharacter.Ironclad,23).Operations[0];
        var energy = source.Operations[1];
        var resource = Sample(GeneratedCharacter.Regent,0);
        int stars = resource.Operations[0].RuntimeSpec!.Values.First(v => v.Id == "threshold").BaseValue;
        var changed = initial;
        changed.Cards[0].CardDefId = Install(resource with { Operations = [resource.Operations[0],energy], Upgrade = null });
        ChaosTurnRules.Arm(ref changed,ref cold,rules,scratch,in changed.Cards[0]);
        var spent = new HotHookArgs { ActorSlot = 0, StarsSpent = 3 * stars - 1 };
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterStarsSpent,ref spent);
        check(changed.Energy == initial.Energy + 2 * amount, "a multi-star payment fires once per completed threshold");
        spent.StarsSpent = 1;
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterStarsSpent,ref spent);
        check(changed.Energy == initial.Energy + 3 * amount, "an unspent threshold remainder carries over to the next payment");

        changed = initial;
        changed.Cards[0].CardDefId = Install(source with { Operations = [blockEvent,energy], Upgrade = null });
        ChaosTurnRules.Arm(ref changed,ref cold,rules,scratch,in changed.Cards[0]);
        ChaosTurnRules.Arm(ref changed,ref cold,rules,scratch,in changed.Cards[0]);
        var block = new HotHookArgs { TargetSlot = 0, Amount = 1 };
        for (int i = 0; i < 25; i++)
            HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterBlockGained,ref block);
        check(changed.PowerCount == 2 && changed.Energy == initial.Energy + 40 * amount,
            "each composite has its own twenty-activation budget in one AA timepoint");
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.BeforeTurnEnd,ref block);
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterBlockGained,ref block);
        check(changed.Energy == initial.Energy + 42 * amount, "a turn boundary resets the two action budgets independently");

        var multi = Sample(GeneratedCharacter.Regent,60);
        var blockReward = multi.Operations[3];
        changed = initial;
        changed.Cards[0].CardDefId = Install(multi with { Operations = [multi.Operations[0],energy,multi.Operations[2],blockReward], Upgrade=null });
        ChaosTurnRules.Arm(ref changed,ref cold,rules,scratch,in changed.Cards[0]);
        var ownPlay = new HotHookArgs { ActorSlot=0, CardIdx=0, CardUid=changed.Cards[0].CardUid, CardDefId=changed.Cards[0].CardDefId };
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterCardPlayed,ref ownPlay);
        var start = new HotHookArgs { Side=HotCombatSide.Player };
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref start);
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterCardPlayed,ref ownPlay);
        check(changed.PowerCount == 1 && changed.Energy == initial.Energy + amount &&
              changed.Player.Block == initial.Player.Block + blockReward.RuntimeSpec!.Values.First().BaseValue,
            "one physical composite dispatches two roots and suppresses the arming card only for the play event");

        changed = initial;
        var recursiveBlock = blockReward with { Parameters = new Dictionary<string,int> { ["triggerIndex"]=0 } };
        changed.Cards[0].CardDefId = Install(source with { Operations = [blockEvent,recursiveBlock], Upgrade=null });
        ChaosTurnRules.Arm(ref changed,ref cold,rules,scratch,in changed.Cards[0]);
        HotCombatEngine.DispatchHooks(ref changed,ref cold,rules,scratch,HotHookMask.AfterBlockGained,ref block);
        check(changed.Player.Block == initial.Player.Block + blockReward.RuntimeSpec!.Values.First().BaseValue,
            "a block listener gaining block suppresses recursion only for its currently resolving root");
        ScheduledRuleChecks.Run(check, ctx, rules, initial);
    }
}
