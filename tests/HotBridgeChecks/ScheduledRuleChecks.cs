using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

internal static class ScheduledRuleChecks
{
    internal static void Run(Action<bool,string> check, Context ctx, HotRules rules, CombatHotState initial)
    {
        var fatal = ChoiceChecks.Atom("CL:DieOnUnblockedAttack");
        check(ChaosCombatRules.TryCompile(fatal, out var fatalRule) && fatalRule.Kind == CombatRuleKind.FatalHit &&
            !ChaosCombatRules.TryCompile(fatal with { Template = "Unknown:FatalHit" }, out _),
            "the native unblocked-attack death hook stays bound to the source template it actually checks");
        GeneratedCard Sample(GeneratedCharacter character, int seed, int index)
        {
            var gen = new RandomCardGenerator(character, seed);
            return Enumerable.Range(0, index + 1).Select(_ => gen.Generate()).ToArray()[index];
        }
        ushort Install(GeneratedCard card)
        {
            if (!ChaosHotCompiler.TryCompile(card, false, out var basic, out var why) || basic.Turns == null ||
                !ChaosHotCompiler.TryCompile(card, true, out var plus, out why) || plus.Turns == null)
                throw new InvalidOperationException(card.EnglishDescription + " | " + why + " | " +
                    string.Join(", ",card.Operations.Select(o => $"{o.Template}({o.Scope},{o.CardTargetSlot},[{string.Join(",",o.Parameters)}],{o.RuntimeSpec?.Trigger?.Kind},known={ChaosOperationCatalog.IsKnown(o)})")));
            ushort id = (ushort)ctx.Cards.Count;
            var def = ChaosHotImport.MakeDefinition(id, id, "RULE_" + id, HotCardDomain.Colorless,
                CardType.Power, CardRarity.Common, TargetType.None, null, basic, plus, 0, null);
            ctx.Cards.Add(def);
            ChaosTurnRules.Capture(ctx,def,basic.Turns,plus.Turns);
            ChaosUpgrade.Capture(def,card);
            ChaosInstanceGrowth.Capture(def,card);
            AccessTools.Property(typeof(HotRules),nameof(HotRules.Cards)).SetValue(rules,ctx.Cards.ToArray());
            AccessTools.Property(typeof(HotRules),nameof(HotRules.Powers)).SetValue(rules,ctx.Powers.ToArray());
            return id;
        }
        var initialCard = initial.Cards[0];
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        var state = initial;
        var replay = Sample(GeneratedCharacter.Defect, 1, 21);
        state.Cards[0].CardDefId = Install(replay);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        var args = new HotHookArgs { ActorSlot=0, CardIdx=0, CardDefId=initialCard.CardDefId, CardUid=initialCard.CardUid, PlayCount=1 };
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyCardPlayCount,ref args);
        check(args.PlayCount == 1,"the first-card replay waits for the next player turn");
        args.Side=HotCombatSide.Player;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.BeforeSideTurnStart,ref args);
        var sibling = state;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyCardPlayCount,ref args);
        check(args.PlayCount == 2,"the first-card replay charges on the owner's turn and modifies the original play count");
        args.PlayCount=1;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyCardPlayCount,ref args);
        check(args.PlayCount == 1,"nested and later plays cannot consume an already used first-card replay");
        HotCombatEngine.DispatchHooks(ref sibling,ref cold,rules,scratch,HotHookMask.ModifyCardPlayCount,ref args);
        check(args.PlayCount == 2,"replay readiness survives independently in a sibling state");
        // Both captures belong to the same definition. Crossing zero must keep a different frame in each branch.
        var signedHit = Linked("N:AllD",0);
        int signedHits = signedHit.RuntimeSpec!.Values.FirstOrDefault(v=>v.Id=="hits")?.BaseValue ?? 1;
        var signedId = Install(replay with { Operations = [ChoiceChecks.Atom("A:turnStart"), signedHit,
            ChoiceChecks.Amount(Linked("CL:IncreaseRollingDamage",0),5)], Upgrade = null });
        var signedPrint = signedHit.RuntimeSpec!.Values.First(v => v.Id == "damage").BaseValue;
        CombatHotState ArmWithBase(int value)
        {
            var armed = initial;
            armed.Enemies[0].Vital.CurrentHp = armed.Enemies[0].Vital.MaxHp = 1000;
            armed.Cards[0] = new() { CardDefId = signedId, CardUid = 19, Var0Delta = checked((short)(value - signedPrint)) };
            ChaosTurnRules.Arm(ref armed,ref cold,rules,scratch,in armed.Cards[0]);
            armed.Cards[0].Var0Delta = 100;
            return armed;
        }
        var negative = ArmWithBase(-3);
        var zero = ArmWithBase(0);
        foreach (var expected in new[] { (1000,1000), (1000 - 2*signedHits,1000 - 5*signedHits) })
        {
            HotCombatEngine.DispatchHooks(ref negative,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
            HotCombatEngine.DispatchHooks(ref zero,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
            check(negative.Enemies[0].Vital.CurrentHp == expected.Item1 && zero.Enemies[0].Vital.CurrentHp == expected.Item2,
                "delayed rolling damage starts at its signed captured base and keeps the zero sibling independent");
        }

        CheckXReplay(check, ctx, rules, initial, Sample(GeneratedCharacter.Defect, 404709872, 11), Install);
        var retain = Sample(GeneratedCharacter.Ironclad,7,33);
        state=initial;
        state.Cards[0].CardDefId=Install(retain);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        check(!HotCombatEngine.ShouldClearBlock(ref state,ref cold,rules,scratch,0,out _) &&
            HotCombatEngine.ShouldClearBlock(ref state,ref cold,rules,scratch,3,out _),"AA retained Block belongs to the owner");
        var exhaust = Sample(GeneratedCharacter.Ironclad,291,30);
        state=initial;
        state.Cards[0].CardDefId=Install(exhaust);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        args = new() { ActorSlot=0, CardDefId=initialCard.CardDefId, ResultPile=(byte)HotPileKind.Discard };
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyCardPlayResultLocation,ref args);
        check(args.ResultPile == (byte)HotPileKind.Exhaust,"referenced Skill exhaust changes the result pile before play");
        Install(Sample(GeneratedCharacter.Ironclad,0,19));
        state=initial;
        state.Cards[0].CardDefId=Install(Sample(GeneratedCharacter.Ironclad,1,44));
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        var caster=new HotHookArgs { ActorSlot=0,CardDefId=state.Cards[0].CardDefId,CardUid=state.Cards[0].CardUid };
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterCardPlayed,ref caster);
        ushort attackId=(ushort)ctx.Cards.Count;
        ctx.Cards.Add(ChaosHotImport.MakeDefinition(attackId,attackId,"ATTACK",HotCardDomain.Ironclad,CardType.Attack,CardRarity.Common,TargetType.AnyEnemy,null,null,null,0,null));
        AccessTools.Property(typeof(HotRules),nameof(HotRules.Cards)).SetValue(rules,ctx.Cards.ToArray());
        var attack=new HotCard { CardDefId=attackId,CardUid=8,BaseEnergyCost=2 };
        check(HotCombatEngine.GetEffectiveEnergyCost(in state,in attack,cold,rules)==0,"the next Attack is free during cost resolution");
        caster.CardDefId=attackId;
        caster.CardUid=attack.CardUid;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterCardPlayed,ref caster);
        check(state.PowerCount==0 && HotCombatEngine.GetEffectiveEnergyCost(in state,in attack,cold,rules)==2,"the allowance expires when the Attack finishes");
        state=initial;
        state.Cards[0].CardDefId=Install(Sample(GeneratedCharacter.Ironclad,10,48));
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        var firstBlock=new HotHookArgs { ActorSlot=0,TargetSlot=0,CardIdx=0,CardDefId=initialCard.CardDefId,DecimalMultiplier=1 };
        state.Counters[(int)HotCounterSlot.CardBlockGainsThisTurn]=scratch.CardBlockGainsInCurrentPlay=1;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyBlockMultiplicative,ref firstBlock);
        check(firstBlock.DecimalMultiplier==2,"the first card that gives Block doubles every Block gain in that play");
        scratch.CardBlockGainsInCurrentPlay=0;
        firstBlock.DecimalMultiplier=1;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.ModifyBlockMultiplicative,ref firstBlock);
        check(firstBlock.DecimalMultiplier==1,"Block gained by an earlier card prevents the first-card multiplier");
        Install(Sample(GeneratedCharacter.Ironclad,42,22));
        Install(Sample(GeneratedCharacter.Defect,1,30));
        Install(Sample(GeneratedCharacter.Necrobinder,0,6));

        GeneratorOperation Linked(string template,int parent) => ChoiceChecks.Atom(template) with
            { Parameters=new Dictionary<string,int> { ["triggerIndex"]=parent } };
        var nestedCard=replay with { Operations=[ChoiceChecks.Atom("A:whenBlockGained"),Linked("C:NextTurnStart",0),Linked("N:E",1)],Upgrade=null };
        state=initial;
        state.Cards[0].CardDefId=Install(nestedCard);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        args=new() { TargetSlot=0,Amount=2 };
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterBlockGained,ref args);
        check(state.PowerCount==2 && state.Energy==initial.Energy,"the nested delayed effect arms when its owning trigger fires");
        sibling=state;
        args.Side=HotCombatSide.Player;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        int payout=nestedCard.Operations[2].RuntimeSpec!.Values.Single().BaseValue;
        check(state.PowerCount==1 && state.Energy==initial.Energy+payout && sibling.PowerCount==2 && sibling.Energy==initial.Energy,
            "the separately armed effect pays once on its branch while its parent continues listening");

        var poison = Sample(GeneratedCharacter.Silent,16,40);
        ushort poisonDef = Install(poison);
        var freshX = HotCombatEngine.CreateFreshCard(ref state,rules.Cards[poisonDef],false);
        check((freshX.Flags & HotCardFlags.CostsX) != 0,"a newly generated scheduled X card retains its X energy cost");

        var valued=Sample(GeneratedCharacter.Regent,68,42);
        var converted=valued.Operations.Select(op=>op.Parameters.ContainsKey("specialX")
            ? op with { Parameters=new Dictionary<string,int>(op.Parameters){["specialX"]=SpecialXCardConverter.StarResource} } : op).ToArray();
        var starCard=valued with { Operations=converted,Cost=1,StarCost=-1,HasStarCostX=true,Upgrade=null };
        state=initial;
        state.Cards[0]=new() {CardDefId=Install(starCard),CardUid=1,Flags=HotCardFlags.HasStarCostX};
        scratch.LastStarsSpent=4;
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        scratch.LastStarsSpent=1;
        args=new() {Amount=1};
        ChaosTurnRules.Signal(ref state,ref cold,rules,scratch,"stars_spent_or_gained",ref args);
        check(state.Player.Block==initial.Player.Block+9,"scheduled X uses the four Stars paid by the arming card, doubles X, and keeps its fixed Block separate");
        var pileOps = converted.Select(op => op.RuntimeSpec?.Trigger?.Kind=="stars_spent_or_gained" ? ChoiceChecks.Atom("R:AtTurnStartIfInExhaust") : op).ToArray();
        var pileCard = starCard with { Operations=pileOps };
        state=initial;
        state.Cards[0]=new() { CardDefId=Install(pileCard),CardUid=1,Flags=HotCardFlags.HasStarCostX };
        sibling=state;
        ChaosTurnRules.CapturePilePayment(rules,ref state.Cards[0],0,4);
        ChaosTurnRules.FirePile(ref state,ref cold,rules,scratch,in state.Cards[0],"turn_start_if_self_in_exhaust",-1,0);
        ChaosTurnRules.FirePile(ref sibling,ref cold,rules,scratch,in sibling.Cards[0],"turn_start_if_self_in_exhaust",-1,0);
        check(state.Player.Block==initial.Player.Block+9 && sibling.Player.Block==initial.Player.Block+1,
            "an exhausted card reads its own earlier Star X while an unplayed clone still has zero");

        var room=Sample(GeneratedCharacter.Defect,1,30);
        state=initial;
        state.Cards[0].CardDefId=Install(room);
        state.EnemyCount=state.RosterCount=2;
        state.ActiveEnemyRoster[1]=1;
        state.Enemies[1]=state.Enemies[0];
        state.Enemies[0].Vital.CombatId=21;
        state.Enemies[1].Vital.CombatId=22;
        state.OrbCount=state.OrbCapacity=1;
        state.Orbs[0]=new() {OrbTypeId=(byte)HotOrbId.Glass,PassiveVal=1};
        AccessTools.Property(typeof(HotRules),nameof(HotRules.Orbs)).SetValue(rules, Enum.GetValues<HotOrbId>().Select(orb=>
            new HotOrbDef { DefId=(byte)orb,OrbId=orb,Entry=orb.ToString(),BasePassiveVal=0,BaseEvokeVal=0 }).ToArray());
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        HotCombatEngine.EvokeOrb(ref state,ref cold,rules,scratch);
        check(state.Enemies[0].Vital.CurrentHp==8 && state.Enemies[1].Vital.CurrentHp==8 &&
            state.Energy==initial.Energy+2*room.Operations[1].RuntimeSpec!.Values[0].BaseValue,
            "evoking Glass rewards each original enemy that survives the area hit");

        var growth=replay with { Operations = [ChoiceChecks.Atom("A:turnStart"), Linked("N:AllD",0), Linked("CL:IncreaseRollingDamage",0)],Upgrade=null };
        state=initial;
        state.Enemies[0].Vital.CurrentHp=state.Enemies[0].Vital.MaxHp=1000;
        state.Cards[0].CardDefId=Install(growth);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        int first=state.Enemies[0].Vital.CurrentHp;
        sibling=state;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        int hits=growth.Operations[1].RuntimeSpec!.Values.FirstOrDefault(v=>v.Id=="hits")?.BaseValue ?? 1;
        check(first<1000 && first-state.Enemies[0].Vital.CurrentHp==1000-first+hits*growth.Operations[2].RuntimeSpec!.Values[0].BaseValue &&
            sibling.Enemies[0].Vital.CurrentHp==first,"rolling damage is accumulated on the original operation in each independently cloned power frame");

        var captured=replay with { Type=GeneratedCardType.Attack, Operations=[ChoiceChecks.Atom("C:NextTurnStart"),Linked("N:AllD",0),Linked("N:B",0),Linked("D:CreateZeroCostCopyInDiscard",0)],Upgrade=null };
        state=initial;
        state.Enemies[0].Vital.CurrentHp=state.Enemies[0].Vital.MaxHp=1000;
        state.Cards[0]=new() { CardDefId=Install(captured),CardUid=11,Var0Delta=3,Var1Delta=4,EnchId=1,EnchAmt=2 };
        AccessTools.Property(typeof(HotRules),nameof(HotRules.Enchantments)).SetValue(rules,new HotEnchantmentDef[] {
            new() {DefId=0,Entry="",HasMomentumExtraDamage=false}, new() { DefId=1,Entry="SHARP",EnchantmentId=HotEnchantmentId.Sharp,HasMomentumExtraDamage=false } });
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        state.Cards[0].Var0Delta=17;
        state.Cards[0].Var1Delta=29;
        state.Cards[0].EnchId=0;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        int printedDamage=captured.Operations[1].RuntimeSpec!.Values.First(v=>v.Id=="damage").BaseValue;
        int printedBlock=captured.Operations[2].RuntimeSpec!.Values[0].BaseValue;
        check(state.Enemies[0].Vital.CurrentHp==1000-(printedDamage+3+2)*hits && state.Player.Block==initial.Player.Block+printedBlock+4,
            "the power freezes the arming card's attack, Sharp and Block increments before its source changes again");
        var copied=state.Cards[state.DiscardStart];
        int snapshot=ChaosInstanceGrowth.GetSnapshot(rules.Cards[copied.CardDefId],in copied);
        var copiedDefinition=ChaosTurnRules.CapturedCardDefinition(rules.Cards[copied.CardDefId],snapshot,false);
        check(state.DiscardCount==1 && copied.EnchId==0 && copiedDefinition!=null &&
            copiedDefinition.Operations[1].RuntimeSpec!.Values.First(v=>v.Id=="damage").BaseValue==printedDamage+5,
            "a clone created by that trigger carries the captured operation values on its own card instance");

        var repeatOnly=Sample(GeneratedCharacter.Colorless,56,49);
        state=initial;
        state.Cards[0].CardDefId=Install(repeatOnly);
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        var deferred=ChaosTurnRules.ProgramFor(in state.Powers[0],rules)!.Payoff!.Direct!;
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        check(deferred.Steps is [{ Kind:DirectKind.Modifier, Variant:"flat_extra" }] && state.PowerCount==0 &&
            state.Enemies[0].Vital.CurrentHp==initial.Enemies[0].Vital.CurrentHp,
            "a deferred repeat modifier retains its typed instruction and cannot create a separate attack");
        var copyDef=rules.Cards[copied.CardDefId];
        AccessTools.Property(typeof(HotCardDef),nameof(HotCardDef.Type)).SetValue(copyDef,CardType.Attack);
        AccessTools.Property(typeof(HotCardDef),nameof(HotCardDef.OrderedVarNames)).SetValue(copyDef,new[] {"Damage1","Block2"});
        var printed=new decimal[] {printedDamage,printedBlock};
        AccessTools.Property(typeof(HotCardDef),nameof(HotCardDef.BaseVarValues)).SetValue(copyDef,printed);
        AccessTools.Property(typeof(HotCardDef),nameof(HotCardDef.UpgradedVarValues)).SetValue(copyDef,printed);
        ChaosDirect.CapturePreview(copyDef,captured);
        var copyKey=HotContinuationStamp.FormatChoiceCardKey(in copied,cold,rules);
        check(ChaosDirect.TryPreviewFirstDamage(in state,rules,in copied,copyDef,out int preview) && preview==printedDamage+5 &&
            copyKey.Contains($"|vars=Damage1={printedDamage+5};Block2={printedBlock+4}|") &&
            copyKey.EndsWith($"|aaVars/1={printedDamage+5}/2={printedBlock+4}"),
            "the captured clone's exhausted-damage preview and choice key both use its own preserved Damage and Block");

        var growingCopy = captured with { Upgrade = new(1,[new(CardUpgradeKind.IncreaseNumber,1,4,"damage")],"",[],"") };
        var cloneId = Install(growingCopy);
        state = initial;
        state.Cards[0] = new() { CardDefId=cloneId, CardUid=23, Var0Delta=checked((short)(-3-printedDamage)) };
        ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
        HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterSideTurnStart,ref args);
        var signedClone = state.Cards[state.DiscardStart];
        var cloneDef = rules.Cards[signedClone.CardDefId];
        int signedSnapshot = ChaosInstanceGrowth.GetSnapshot(cloneDef,in signedClone);
        check(signedSnapshot != 0 && ChaosTurnRules.CardSnapshotStamp(cloneDef,signedSnapshot,false) == "|aaVars/1=-3" &&
            ChaosTurnRules.CardSnapshotStamp(cloneDef,signedSnapshot,true) == "|aaVars/1=1",
            "a materialized copy keeps -3 and applies the original +4 upgrade exactly once");
        foreach (bool plus in new[] { false,true })
        {
            signedClone.UpgradeLevel = (byte)(plus ? 1 : 0);
            var bound = ChaosTurnRules.BoundCardProgram(rules,in signedClone,null!);
            check(bound.Turns!.Payoff!.Direct!.Steps[0].Amount.Value == (plus ? 1 : -3),
                $"the copy's compiled delayed attack uses its signed value (upgraded={plus})");
        }
        var forged = ChaosTurnRules.CapturedCardDefinition(cloneDef,signedSnapshot,false)!;
        check(!ChaosHotCompiler.TryCompile(forged,false,out _,out _),
            "ordinary card definitions cannot claim the saved damage exception");
    }

    private static void CheckXReplay(Action<bool,string> check, Context ctx, HotRules rules, CombatHotState initial,
        GeneratedCard sample, Func<GeneratedCard,ushort> install)
    {
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        var id = install(sample);
        void Arm(ref CombatHotState state, ushort source, int spent, byte upgrade = 0, short captured = 0, bool star = false)
        {
            state.Cards[0] = new() { CardDefId = source, CardUid = 1, UpgradeLevel = upgrade, CapturedEnergy = captured,
                Flags = star ? HotCardFlags.HasStarCostX : HotCardFlags.CostsX };
            ChaosTurnRules.Arm(ref state, ref cold, rules, scratch, in state.Cards[0], star ? 0 : spent, starsSpent: star ? spent : 0);
        }
        void Start(ref CombatHotState state, HotCombatSide side = HotCombatSide.Player)
        {
            var args = new HotHookArgs { Side = side };
            HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.BeforeSideTurnStart, ref args);
        }
        int Plays(ref CombatHotState state, byte actor = 0)
        {
            var args = new HotHookArgs { ActorSlot = actor, CardIdx = 0, CardDefId = 1, CardUid = 10, PlayCount = 1 };
            HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.ModifyCardPlayCount, ref args);
            return args.PlayCount;
        }
        string Stamp(CombatHotState state)
        {
            var stamp = new System.Text.StringBuilder();
            AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendPowersForOwner")
                .Invoke(null, [stamp, state, cold, rules, (byte)0, 1u]);
            return stamp.ToString();
        }
        foreach (byte upgrade in new byte[] { 0, 1 })
        {
            var draw = initial;
            draw.HandCount = 0;
            draw.DrawCount = 3;
            draw.PlayCount = 1;
            for (int i = 0; i < draw.DrawCount; i++) draw.Cards[i] = new() { CardDefId = 1, CardUid = (ushort)(10+i) };
            draw.Cards[draw.PlayStart] = new() { CardDefId = id, CardUid = 1, UpgradeLevel = upgrade, Flags = HotCardFlags.CostsX };
            if (!ChaosHotCompiler.TryCompile(sample, upgrade > 0, out var program, out var why)) throw new InvalidOperationException(why);
            ChaosDirect.Execute(ref draw, ref cold, rules, scratch, 0, -1, 3, program);
            check(draw.HandCount == 1 + upgrade && draw.DrawCount == 2 - upgrade,
                $"Defect 404709872 slot 11 keeps its immediate draw on form {upgrade}");
        }
        foreach (var (spent, captured, upgrade, expected) in new (int,short,byte,int)[] { (0,0,0,2), (1,0,1,2), (3,7,1,4), (0,4,0,5) })
        {
            var state = initial;
            Arm(ref state, id, spent, upgrade, captured);
            state.Cards[0].CapturedEnergy = 9;
            state.Energy = 9;
            Start(ref state, HotCombatSide.Enemy);
            check(Plays(ref state) == 1, "casting the X power and the enemy turn leave first-card replay uncharged");
            Start(ref state);
            var fork = state;
            check(Plays(ref state, 3) == 1 && Plays(ref state) == expected && Plays(ref state) == 1 &&
                Plays(ref fork) == expected, $"first-card replay spends its own charge once with paid/captured X {spent}/{captured} on form {upgrade}");
            Start(ref state);
            check(Plays(ref state) == expected, "the next player turn recharges the same original X");
        }
        var one = initial;
        var three = initial;
        Arm(ref one, id, 1);
        Arm(ref three, id, 3);
        check(Stamp(one) != Stamp(three), "continuation keys distinguish otherwise identical first-replay powers paid at different X");
        Arm(ref one, id, 3);
        Start(ref one);
        check(Plays(ref one) == 5 && Plays(ref one) == 1, "separately armed replay powers add their own X to one original play");

        var child = sample.Operations[1];
        var starChild = child with { Parameters = new Dictionary<string,int>(child.Parameters) { ["specialX"] = SpecialXCardConverter.StarResource } };
        var starCard = sample with { Character = GeneratedCharacter.Regent, Cost = 1, StarCost = -1, HasStarCostX = true,
            Operations = [sample.Operations[0], starChild, starChild, ChoiceChecks.Atom("R:DoubleEitherXAtThreshold")],
            Upgrade = new(1, [new(CardUpgradeKind.IncreaseAllX, Delta:1)], "", [], "", UpgradedStarCost:-1) };
        var starId = install(starCard);
        foreach (var (paid, upgrade, expected) in new (int,byte,int)[] { (0,0,3), (3,0,7), (4,0,17), (4,1,19) })
        {
            var star = initial;
            Arm(ref star, starId, paid, upgrade, star:true);
            scratch.LastStarsSpent = 1;
            Start(ref star);
            check(Plays(ref star) == expected, $"two linked Star X replays apply the per-child minimum, source doubling and upgrade offset at {paid} Stars on form {upgrade}");
        }
        var nested = sample with { Operations = [ChoiceChecks.Atom("A:whenBlockGained"),
            sample.Operations[0] with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } },
            child with { Parameters = new Dictionary<string,int>(child.Parameters) { ["triggerIndex"] = 1 } }], Upgrade = null };
        var nestedState = initial;
        Arm(ref nestedState, install(nested), 3);
        Start(ref nestedState);
        check(Plays(ref nestedState) == 1, "a nested first-card replay belongs only to the power created by its parent");
        var block = new HotHookArgs { TargetSlot = 0, Amount = 1 };
        HotCombatEngine.DispatchHooks(ref nestedState, ref cold, rules, scratch, HotHookMask.AfterBlockGained, ref block);
        check(nestedState.PowerCount == 2 && Plays(ref nestedState) == 1, "activating a nested X replay waits for its own next turn");
        Start(ref nestedState);
        check(Plays(ref nestedState) == 4, "the nested replay inherits its parent power's original X");

        foreach (var invalid in new[] {
            child with { Parameters = new Dictionary<string,int>(child.Parameters) { ["specialXMask"] = 2 } },
            child with { Parameters = new Dictionary<string,int>(child.Parameters) { ["specialX"] = SpecialXCardConverter.StarResource } },
            child with { Parameters = new Dictionary<string,int>(child.Parameters) { ["triggerIndex"] = 1 } },
            child with { CardTargetSlot = "card1" },
            child with { RuntimeSpec = child.RuntimeSpec! with { Flags = [..child.RuntimeSpec!.Flags, "unmodeled_replay"] } } })
        {
            var malformed = sample with { Operations = [sample.Operations[0], invalid, sample.Operations[2]] };
            check(!ChaosHotCompiler.TryCompile(malformed, false, out _, out _), "unrecognized first-card replay metadata stays outside the solver");
        }
        ReplayImportChecks.Run(check, ctx, rules, initial, sample, install);
    }
}
