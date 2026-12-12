using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Powers;
using static ChoiceChecks;

internal sealed class ChoiceBindingChecks(Action<bool,string> check)
{
    private readonly HotRules rules = Rules();
    private readonly HotExecScratch scratch = new();
    private HotColdSidecar? cold;

    internal static void Run(Action<bool,string> check)
    {
        var harmony = new Harmony("AutoAnthonyCombatSolverBridge.Tests.BoundCards");
        HotPatchScope.Run(harmony, () => ChaosChoices.Install(harmony));
        try
        {
            new ChoiceBindingChecks(check).SharedSelections();
            new ChoiceBindingChecks(check).Nightmare();
            new ChoiceBindingChecks(check).TriggeredSelections();
            new ChoiceBindingChecks(check).CompositeClones();
            new ChoiceBindingChecks(check).SharedAmounts();
            new ChoiceBindingChecks(check).SadnessClones();
            new ChoiceBindingChecks(check).TransformAndMove();
            new ChoiceBindingChecks(check).SelectForEachStatus();
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }
    }

    private static GeneratorOperation Marker(bool attack = false) => new(attack ? "N_SELECT_HAND_ATTACK" : "N_SELECT_HAND_CARD",
        OperationScope.NonTargeted, "", new Dictionary<string,int> { ["slotIndex"] = 1 },
        RuntimeSpec:OperationRuntimeSpecCompiler.GeneratedHandSelection(attack));
    private static GeneratorOperation Bound(string template) => Atom(template) with { CardTargetSlot = "card1" };
    private static CombatHotState Hand() => State((11,2,HotPileKind.Hand), (12,2,HotPileKind.Hand), (13,3,HotPileKind.Hand));

    private CombatHotState Play(in CombatHotState initial, ChaosHotProgram program, params HotChoiceSelection[] choices)
    {
        var s = initial;
        scratch.BeginAction(choices);
        ChaosDirect.Execute(ref s, ref cold, rules, scratch, 0, -1, 0, program);
        return s;
    }

    private void SharedSelections()
    {
        var hand = Hand();
        var multi = Card(Marker(), Amount(Bound("NCR:AddVoidToSelectedHandCard"), 2));
        if (!ChaosHotCompiler.TryCompile(multi, false, out var ethereal, out var why)) throw new Exception(why);
        var markedPair = Play(in hand, ethereal,
            new HotChoiceSelection(HotChoiceKind.HandCard, 12, 2), new HotChoiceSelection(HotChoiceKind.HandCard, 13, 3));
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 2 &&
            (markedPair.Cards[0].LocalKeywordsMask & HotCardKeywordMask.Ethereal) == 0 &&
            (markedPair.Cards[1].LocalKeywordsMask & markedPair.Cards[2].LocalKeywordsMask & HotCardKeywordMask.Ethereal) != 0,
            "Necrobinder applies Ethereal to both chosen instances without marking the first hand card");
        var card = Card(Marker(), Bound("R:PutSelectedHandCardOnDraw"), Bound("I:UpgradeThatCard"),
            Bound("NCR:AddRetainToSelectedHandCard"));
        if (!ChaosHotCompiler.TryCompile(card, false, out var program, out string error)) throw new Exception(error);
        var paused = Play(in hand, program);
        check(scratch.NeedsChoice && paused.HandCount == 3, "a shared slot pauses at the first consumer before changing any pile");
        foreach (ushort uid in new ushort[] { 12,11,12 })
        {
            var branch = Play(in hand, program, new HotChoiceSelection(HotChoiceKind.HandCard, uid, 2));
            ref readonly var marked = ref branch.Cards[branch.DrawStart];
            check(!scratch.NeedsChoice && scratch.ChoiceCursor == 1 && branch.HandCount == 2 && branch.DrawCount == 1 &&
                marked.CardUid == uid && marked.UpgradeLevel == 1 && (marked.LocalKeywordsMask & HotCardKeywordMask.Retain) != 0 &&
                hand.Cards[0].UpgradeLevel == 0 && hand.Cards[1].UpgradeLevel == 0,
                $"all consumers reach shared UID {uid} after it leaves the hand, independent across branches and replays");
        }
        var move = Atom("N:Move", "random");
        card = Card(move, Atom("I:UpgradeThatCard"));
        if (!ChaosHotCompiler.TryCompile(card, false, out var moved, out error)) throw new Exception(error);
        var fromDiscard = State((21,3,HotPileKind.Hand), (31,2,HotPileKind.Discard), (32,3,HotPileKind.Discard));
        var upgraded = Play(in fromDiscard, moved);
        check(!scratch.NeedsChoice && upgraded.HandCount == 2 && upgraded.Cards[1].CardUid == 31 && upgraded.Cards[1].UpgradeLevel == 1 &&
            upgraded.Cards[0].UpgradeLevel == 0 && upgraded.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1,
            "an unbound 'that card' follows the attack actually recovered from discard without an extra choice");
        fromDiscard.MaxHandSize = 1;
        upgraded = Play(in fromDiscard, moved);
        check(upgraded.DiscardCount == 2 && upgraded.Cards[0].UpgradeLevel == 0 && upgraded.Rng[(int)HotRngStream.CombatCardSelection].Counter == 0,
            "an unsuccessful random move leaves no referenced instance and consumes no RNG");
        card = Card(move,Atom("N:DiscardAll"),Marker(true),Bound("I:UpgradeThatCard"));
        if (!ChaosHotCompiler.TryCompile(card,false,out var noAttack,out error)) throw new Exception(error);
        fromDiscard.MaxHandSize = 10;
        var fallback = Play(in fromDiscard,noAttack);
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 0 && fallback.HandCount == 0 &&
            fallback.Cards[HotCombatEngine.FindCardIndexByUidAnyPile(in fallback,31)].UpgradeLevel == 1,
            "an empty attack selector falls back to the exact last moved card after it moves back to discard");

    }

    private void Nightmare()
    {
        var hand = Hand();
        var nightmare = Atom("I:CopySelectedCardNextTurn");
        var defs = new[] { Activator.CreateInstance<HotPowerDef>(), new HotPowerDef { DefId=1, PowerId=HotPowerId.NightmarePower,
            InstanceType=PowerInstanceType.Instanced, Entry="NIGHTMARE_POWER", Type=PowerType.Buff,
            HookMask=HotHookMask.BeforeHandDraw, CanHealPlayer=false, HasRelevantTurnStartAmount=false, HasRelevantSkipDurationTick=false,
            SetupWeight=0, OrderedVarNames=[], DefaultVarValues=[], SpecialKind=HotPowerSpecialKind.Nightmare } };
        typeof(HotRules).GetProperty(nameof(HotRules.Powers))!.SetValue(rules,defs);
        var ids = new ushort[(int)HotPowerId.NightmarePower + 1];
        ids[(int)HotPowerId.NightmarePower] = 1;
        typeof(HotRules).GetProperty(nameof(HotRules.PowerDefIdByPowerId))!.SetValue(rules,ids);
        var card = Card(Amount(nightmare, 2));
        if (!ChaosHotCompiler.TryCompile(card, false, out var delay, out var error)) throw new Exception(error);
        check(!ChaosHotCompiler.TryCompile(card, false, out _, out _, _ => 0), "delayed copy compilation requires the root to register Nightmare");
        hand.Cards[1].UpgradeLevel = 1;
        hand.Cards[1].AfflId = 2;
        HotCombatEngine.SetCardToFreeThisTurn(ref hand.Cards[1], ref cold);
        var armed = Play(in hand, delay, new HotChoiceSelection(HotChoiceKind.HandCard,12,2));
        var savedCold = cold;
        var released = armed;
        released.Cards[1].UpgradeLevel = 0;
        HotPiles.MoveCard(ref released, 1, HotPileKind.Exhaust, 0);
        HotCombatEngine.TriggerNightmarePower(ref released, ref cold, rules, scratch, 0, released.Powers[0].Amount);
        check(armed.PowerCount == 1 && released.PowerCount == 0 && released.HandCount == 4 && released.ExhaustCount == 1 &&
            released.Cards[2].UpgradeLevel == 1 && released.Cards[3].UpgradeLevel == 1 && released.Cards[2].CostModCount == 0 &&
            released.Cards[2].AfflId == 0 && released.Cards[2].CardUid == 100 && released.Cards[3].CardUid == 101 &&
            savedCold!.DetachedCards!.Length == 1 && armed.HandCount == 3,
            "Nightmare uses the selection-time upgraded template, clears affliction and turn costs, and delivers two independent copies next turn");
        card = Card(Marker(), nightmare with { CardTargetSlot = "card1" }, Bound("I:UpgradeThatCard"));
        if (!ChaosHotCompiler.TryCompile(card, false, out var doubled, out error)) throw new Exception(error);
        cold = null;
        var chosen = Play(in hand, doubled, new HotChoiceSelection(HotChoiceKind.HandCard,11,2), new HotChoiceSelection(HotChoiceKind.HandCard,13,3));
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 2 && chosen.Cards[0].UpgradeLevel == 1 &&
            cold?.DetachedCards is [{ CardDefId:3 }], "a bound Nightmare takes its independent native prompt and keeps the original slot for later consumers");
        cold = null;
        HotColdSidecar.SetDecimalVarDelta(ref cold,12,0.5m);
        var withCosts = hand;
        for (int j = 0; j < 5; j++) HotCombatEngine.CostAddThisCombat(ref withCosts.Cards[1], ref cold, 1);
        var complex = Play(in withCosts,delay,new HotChoiceSelection(HotChoiceKind.HandCard,12,2));
        var complexSnapshot = cold;
        HotCombatEngine.TriggerNightmarePower(ref complex, ref cold, rules, scratch, 0, complex.Powers[0].Amount);
        check(complex.PowerCount == 0 && complex.HandCount == 5 &&
            HotColdSidecar.GetDecimalVarDelta(cold, complex.Cards[3].CardUid) == 0.5m &&
            HotColdSidecar.GetDecimalVarDelta(cold, complex.Cards[4].CardUid) == 0.5m &&
            HotCombatEngine.GetEffectiveEnergyCost(in complex, in complex.Cards[4], cold, rules) == 5 &&
            complexSnapshot!.DetachedCards!.Length == 1,
            "native Nightmare's resolution hook retains fractional variables and all combat-long overflow costs on both copies");
    }

    private void TriggeredSelections()
    {
        var hand = Hand();
        var triggerOps = new[] { Atom("A:turnStart"), Marker(), Bound("NCR:AddVoidToSelectedHandCard") with
            { Parameters = new Dictionary<string,int> { ["triggerIndex"]=0 } } };
        List<int> body = [2], immediate = [1];
        ChaosChoices.IncludeTriggeredSelectors(triggerOps, body, immediate);
        check(body.SequenceEqual((int[])[1,2]) && immediate.Count == 0, "deferred effects carry their original unparented marker into each trigger projection");

        var child = Atom("I:UpgradeThatCard") with { Parameters = new Dictionary<string,int> { ["triggerIndex"]=1 } };
        var card = Card(Atom("N:DiscardAll"), Atom("C:forEachDiscarded"), child);
        if (!ChaosHotCompiler.TryCompile(card, false, out var each, out var error)) throw new Exception(error);
        var discarded = Play(in hand, each);
        check(!scratch.NeedsChoice && discarded.DiscardCount == 3 && Enumerable.Range(0,3).All(i =>
            discarded.Cards[discarded.DiscardStart+i].UpgradeLevel == 1), "each discarded actual UID is the upgrade context of its own iteration");

        foreach (var name in new[] { "I:PlayThisCard", "R:PlayThisCard" })
        {
            var op = Atom(name);
            if (!ChaosChoices.TryCompileTriggered(Card(op),false,0,[op],out var self)) throw new Exception(name);
            var fromExhaust = State((41,3,HotPileKind.Exhaust), (42,3,HotPileKind.Exhaust));
            var targetSource = fromExhaust.Cards[fromExhaust.ExhaustStart+1];
            scratch.BeginAction([]);
            ChaosChoices.ExecuteTriggered(self,ref fromExhaust,ref cold,rules,scratch,in targetSource,-1,41);
            check(!scratch.NeedsChoice && fromExhaust.HistoryFinishedPlays == 1 && Uids(in fromExhaust,HotPileKind.Exhaust).SequenceEqual((ushort[])[41]) &&
                Uids(in fromExhaust,HotPileKind.Discard).SequenceEqual((ushort[])[42]),
                $"{name} autoplays its exact exhausted source even when a different event UID is present");
        }
    }

    private void CompositeClones()
    {
        var fromPower = rules;
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.BaseCost))!.SetValue(fromPower.Cards[1], (sbyte)3);
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.UpgradedCost))!.SetValue(fromPower.Cards[1], (sbyte)2);
        foreach (var op in new[] { Amount(Atom("N:Create","this_card"),2), Atom("D:CreateZeroCostCopyInDiscard") })
        {
            if (!ChaosDirect.TryCompile(Card(op), false, out var payoff, out var error, null, triggered:true)) throw new Exception(error);
            foreach (ushort uid in new ushort[] { 0, 99 })
            {
                var branch = State();
                HotCombatEngine.SetCardToFreeThisTurn(ref branch.Cards[branch.PlayStart], ref cold);
                branch.Cards[branch.PlayStart].LocalKeywordsMask = HotCardKeywordMask.Retain;
                var captured = new HotCard { CardDefId=1, CardUid=uid, UpgradeLevel=1, Var0Delta=3 };
                scratch.BeginAction([]);
                ChaosDirect.ExecuteTriggered(ref branch, ref cold, fromPower, scratch, in captured, -1, 0, 0, payoff, false, powerIdentity:1);
                int copies = op.Template == "N:Create" ? 2 : 1;
                check(branch.DiscardCount == copies && branch.NextCardUid == 100+copies &&
                    Enumerable.Range(0,copies).All(i => branch.Cards[branch.DiscardStart+i] is
                        { UpgradeLevel:1, BaseEnergyCost:2, Var0Delta:3, LocalKeywordsMask:HotCardKeywordMask.None } copy &&
                        (copy.Flags & HotCardFlags.IsClone) != 0 &&
                        HotCombatEngine.GetEffectiveEnergyCost(in branch,in copy,cold,fromPower) == (copies == 1 ? 0 : 2)),
                    $"{op.Template} copies the upgraded composite's captured values and printed costs with source UID {uid}");
            }
        }
    }

    private void SharedAmounts()
    {
        var multiselect = Card(Marker(), Amount(Bound("CL:TransformSelectedHandCards"),2), Bound("R:PutSelectedHandCardsOnDraw"),
            Bound("R:PutSelectedHandCardOnDraw"), Bound("I:UpgradeThatCard"));
        var movedTwo = Hand();
        var sourceCard = movedTwo.Cards[movedTwo.PlayStart];
        var bindings = new ChaosResolutionCards();
        scratch.BeginAction([new(HotChoiceKind.HandCard,13,3),new(HotChoiceKind.HandCard,11,2)]);
        for (int i=1; i<multiselect.Operations.Count; i++)
        {
            if (!ChaosChoices.TryCompile(multiselect,false,i,multiselect.Operations,out var action)) throw new Exception(multiselect.Operations[i].Template);
            // A dependency resolves the selector first, even when its payoff is subsequently skipped.
            if (i==1) ChaosChoices.BindSelection(action,ref movedTwo,cold,rules,scratch,sourceCard.CardDefId,0,ref bindings,out _,out _);
            else ChaosChoices.ExecuteFromSource(action,ref movedTwo,ref cold,rules,scratch,in sourceCard,-1,ref bindings);
        }
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 2 && Uids(in movedTwo,HotPileKind.Draw).SequenceEqual((ushort[])[11,13]) &&
            movedTwo.Cards[movedTwo.DrawStart+1].UpgradeLevel == 1 && movedTwo.Cards[movedTwo.DrawStart].UpgradeLevel == 0,
            "a repeated multi-pick moves the full original list twice and a single-card consumer upgrades only its first UID");
        var quasar = Step(Amount(Atom("I:ProxyAtomic_Quasar"),2));
        check(ChaosChoices.ResolveAmount(quasar,0,0,3).Count == 2,
            "a satisfied Quasar dependency reads its printed offer size once, even with three qualifying stars");
        var convert = typeof(SpecialXCardConverter).GetMethod("ConvertOperation",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var xSource = Bound("R:PlaySelectedSkillMultipleTimes");
        var xOp = (GeneratorOperation)convert.Invoke(null,[xSource,3,1])!;
        var xCard = Card(Marker(),xOp,Bound("I:UpgradeThatCard")) with { Cost = -1 };
        if (!ChaosHotCompiler.TryCompile(xCard,false,out var xProgram,out var error)) throw new Exception(error);
        var zero = State((71,3,HotPileKind.Hand),(72,3,HotPileKind.Hand),(73,2,HotPileKind.Hand));
        zero.Cards[zero.PlayStart].Flags |= HotCardFlags.CostsX;
        var empty = Play(in zero,xProgram);
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 0 && empty.HandCount == 3 && empty.DrawCount == 0 &&
            Enumerable.Range(0,3).All(i=>empty.Cards[i].UpgradeLevel==0),
            "zero special X binds an empty list that later slot consumers leave empty");
        zero.Cards[zero.PlayStart].CapturedEnergy = 2;
        var two = Play(in zero,xProgram,new HotChoiceSelection(HotChoiceKind.HandCard,72,3));
        check(!scratch.NeedsChoice && scratch.ChoiceCursor == 1 && two.HistoryFinishedPlays == 2 && two.DiscardCount == 1 &&
            two.Cards[two.DiscardStart].CardUid == 72 && two.Cards[two.DiscardStart].UpgradeLevel == 1,
            "two energy replays one selected skill twice and its original slot upgrades that same instance in discard");
        var xNightmare = (GeneratorOperation)convert.Invoke(null,[Atom("I:CopySelectedCardNextTurn"),3,1])!;
        var xs = Card(xNightmare) with { Cost = -1 };
        check(ChaosHotCompiler.TryCompile(xs,false,out _,out _, id => id == HotPowerId.NightmarePower ? (ushort)1 : (ushort)0) &&
            !ChaosHotCompiler.TryCompile(xs,false,out _,out _,_=>0), "special-X Nightmare also requires the native power at root construction");
    }

    private void SadnessClones()
    {
        var sadness = rules.Cards[4];
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.CardId))!.SetValue(sadness,HotCustomCardId.Sadness);
        var transform = Atom("F:TransformSadnessToCopy");
        if (!ChaosDirect.TryCompile(Card(transform),false,out var transformProgram,out var error,null,triggered:true)) throw new Exception(error);
        var dupe = State((61,4,HotPileKind.Hand),(62,1,HotPileKind.Discard));
        dupe.Cards[dupe.DiscardStart].Var0Delta = 4;
        ref var liveDupe = ref dupe.Cards[dupe.PlayStart];
        liveDupe.Var0Delta = 7;
        liveDupe.Flags |= HotCardFlags.IsDupe | HotCardFlags.IsClone | HotCardFlags.ExhaustOnNextPlay;
        ChaosInstanceGrowth.SetDupeOrigin(rules.Cards[1],ref liveDupe,62);
        var payout = new HotCard { CardDefId=1, CardUid=99, UpgradeLevel=1, Var0Delta=9 };
        scratch.BeginAction([]);
        ChaosDirect.ExecuteTriggered(ref dupe,ref cold,rules,scratch,in payout,-1,0,0,transformProgram,false,powerIdentity:1);
        const HotCardFlags flags = HotCardFlags.IsDupe | HotCardFlags.IsClone | HotCardFlags.ExhaustOnNextPlay;
        check(dupe.HandCount == 1 && dupe.Cards[0].CardUid == 100 && dupe.Cards[0].Var0Delta == 7 && (dupe.Cards[0].Flags & flags) == flags,
            "a Sadness transformation uses its live source and preserves the native combat-scope clone flags");
        var referenced = Atom("N:Create","referenced_card") with {CardTargetSlot="eventCard"};
        if (!ChaosChoices.TryCompileTriggered(Card(referenced),false,0,[referenced],out var copyEvent)) throw new Exception(referenced.Template);
        ChaosChoices.ExecuteTriggered(copyEvent,ref dupe,ref cold,rules,scratch,in payout,-1,100);
        int cloneIndex = HotCombatEngine.FindCardIndexByUidAnyPile(in dupe,101);
        check(cloneIndex >= 0 && dupe.Cards[cloneIndex].Var0Delta == 4 && (dupe.Cards[cloneIndex].Flags & flags) == HotCardFlags.IsClone,
            "an ordinary clone of a transformed duplicate follows its original UID and clears the dupe's forced exhaust");
        var missing = State((61,4,HotPileKind.Hand));
        payout.CardUid = 0;
        scratch.BeginAction([]);
        ChaosDirect.ExecuteTriggered(ref missing,ref cold,rules,scratch,in payout,-1,0,0,transformProgram,false,powerIdentity:1);
        check(missing.Cards[0] is { CardUid:100, UpgradeLevel:1, Var0Delta:9 } && (missing.Cards[0].Flags & flags) == 0,
            "a Sadness transform without a live original restores the upgraded temporary source and its own scope-clone identity");
    }

    private void TransformAndMove()
    {
        // Seed 69 Regent slot 22 can transform its selected original, the new copy, or neither.
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.IsVisualColorless))!.SetValue(rules.Cards[2], true);
        var card = Card(Marker(),Bound("R:CopySelectedColorlessCard"),Atom("I:ProxyAtomic_Guards") with { DerivativeId="soul" },
            Bound("R:PutSelectedHandCardOnDraw"));
        if (!ChaosHotCompiler.TryCompile(card,false,out var program,out var error)) throw new Exception(error);
        var hand = Hand();
        foreach (ushort transformed in new ushort[] {11,100,11})
        {
            var branch = Play(in hand,program,new(HotChoiceKind.HandCard,11,2),new(HotChoiceKind.HandCard,transformed,2),new(HotChoiceKind.None,0,0));
            check(!scratch.NeedsChoice && scratch.ChoiceCursor == 3 && branch.HistoryCardsGenerated == 2 && branch.DrawCount == (transformed==11 ? 0 : 1) &&
                (transformed==11 ? HotCombatEngine.FindCardIndexByUid(in branch,HotPileKind.Hand,100) >= 0 : branch.Cards[branch.DrawStart].CardUid == 11),
                $"a bound move distinguishes the removed original from its separately transformed clone in replay {transformed}");
        }
    }

    private void SelectForEachStatus()
    {
        var rng = new RandomCardGenerator(GeneratedCharacter.Defect,200559);
        for (int i = 0; i < 31; i++) rng.Generate();
        var card = rng.Generate();
        var before = State((11,2,HotPileKind.Hand),(12,3,HotPileKind.Hand),(13,2,HotPileKind.Hand),
            (14,4,HotPileKind.Hand),(15,4,HotPileKind.Draw));
        foreach (bool plus in new[] { false,true })
        {
            if (!ChaosHotCompiler.TryCompile(card,plus,out var program,out var reason)) throw new Exception(reason);
            var branch = before;
            scratch.BeginAction([new(HotChoiceKind.HandCard,12,3),new(HotChoiceKind.HandCard,13,2)]);
            ChaosDirect.Execute(ref branch,ref cold,rules,scratch,0,0,0,program);
            check(!scratch.NeedsChoice && scratch.ChoiceCursor == 2 && branch.HandCount == 1 && branch.Cards[0].CardUid == 11 &&
                Uids(in branch,HotPileKind.Exhaust).SequenceEqual((ushort[])[14,15,12,13]) &&
                branch.Enemies[0].Vital.CurrentHp == 50 - (plus ? 37 : 27),
                $"real 200559 Defect 31 selects a fresh hand card for each initially exhausted Status, upgraded={plus}");
        }
    }
}
