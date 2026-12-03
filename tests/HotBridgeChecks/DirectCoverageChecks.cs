using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;

internal sealed class DirectCoverageChecks
{
    private static readonly Dictionary<GeneratedCharacter, GeneratedCard[]> Samples = [];
    private readonly HotRules rules = ChoiceChecks.Rules();
    private readonly HotPowerDef[] defs;
    private readonly Action<bool,string> check;

    private static GeneratedCard Sample(GeneratedCharacter character, int index)
    {
        if (!Samples.TryGetValue(character, out var cards))
        {
            var generator = new RandomCardGenerator(character, 614);
            Samples[character] = cards = Enumerable.Range(0, 70).Select(_ => generator.Generate()).ToArray();
        }
        return cards[index];
    }

    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    internal static void Run(Action<bool,string> check)
    {
        var record = AccessTools.DeclaredMethod(typeof(HotCombatEngine),"ResetPlayerTurnCounters");
        if (Harmony.GetPatchInfo(record)?.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(ChaosDirectHistory)) == true)
        {
            new DirectCoverageChecks(check).RunInstalled();
            return;
        }
        var harmony = new Harmony("AACS.DirectCoverageChecks");
        HotPatchScope.Run(harmony,() => ChaosDirect.Install(harmony));
        try { new DirectCoverageChecks(check).RunInstalled(); }
        finally { HotPatchScope.Run(harmony,() => harmony.UnpatchAll(harmony.Id)); }
    }

    private DirectCoverageChecks(Action<bool,string> check)
    {
        this.check = check;
        foreach (var property in typeof(HotRules).GetProperties())
            if (property.PropertyType.IsArray && property.GetValue(rules) == null)
                property.SetValue(rules, Array.CreateInstance(property.PropertyType.GetElementType()!, 0));
        Set(rules, nameof(HotRules.Monsters), new[] { Activator.CreateInstance<HotMonsterDef>() });
        var powers = Enum.GetValues<HotPowerId>();
        defs = new HotPowerDef[(int)powers.Max() + 1];
        var ids = new ushort[defs.Length];
        foreach (var power in powers)
        {
            var def = defs[(int)power] = Activator.CreateInstance<HotPowerDef>();
            Set(def, nameof(HotPowerDef.PowerId), power);
            Set(def, nameof(HotPowerDef.DefId), ids[(int)power] = (ushort)power);
            Set(def, nameof(HotPowerDef.Type), power is HotPowerId.WeakPower or HotPowerId.VulnerablePower or
                HotPowerId.DoomPower or HotPowerId.PoisonPower or HotPowerId.ManglePower ? PowerType.Debuff : PowerType.Buff);
        }
        Set(rules, nameof(HotRules.Powers), defs);
        Set(rules, nameof(HotRules.PowerDefIdByPowerId), ids);

    }

    private ChaosHotProgram Program(GeneratedCharacter character, int index, bool plus = false)
        => ChaosHotCompiler.TryCompile(Sample(character, index), plus, out var p, out var why, rules.GetPowerDefId)
            ? p : throw new Exception($"{character} {index}: {why}");
    private CombatHotState State(params (ushort uid, ushort def, HotPileKind pile)[] cards)
    {
        var s = ChoiceChecks.State(cards);
        s.EnemyCount = s.RosterCount = 2;
        s.ActiveEnemyRoster[1] = 1;
        s.Enemies[1].Vital = s.Enemies[0].Vital;
        s.Rng[(int)HotRngStream.CombatTargets] = HotRng.CreateFromSeed(125);
        s.Rng[(int)HotRngStream.CombatCardSelection] = HotRng.CreateFromSeed(4121);
        return s;
    }
    private void Power(ref CombatHotState s, int owner, HotPowerId id, int amount) =>
        HotCombatEngine.ApplyPower(ref s, rules, (byte)owner, 0, (ushort)id, amount);
    private int Get(in CombatHotState s, int owner, HotPowerId id) =>
        HotCombatEngine.GetPowerAmountById(in s, rules, (byte)owner, id);
    private HotExecScratch Play(ref CombatHotState s, ChaosHotProgram program, params HotChoiceSelection[] choices)
    {
        if (program.Direct == null)
        {
            // In a game root the importer writes the lowered program's scalar fields on this definition.
            var card = s.Cards[s.PlayStart];
            var def = rules.Cards[card.CardDefId];
            bool plus = card.UpgradeLevel > 0;
            Set(def,plus ? nameof(HotCardDef.UpgradedDamage) : nameof(HotCardDef.BaseDamage),program.Damage);
            Set(def,plus ? nameof(HotCardDef.UpgradedBlock) : nameof(HotCardDef.BaseBlock),program.Block);
            Set(def,plus ? nameof(HotCardDef.UpgradedMagic) : nameof(HotCardDef.BaseMagic),program.Magic);
            Set(def,plus ? nameof(HotCardDef.UpgradedHits) : nameof(HotCardDef.BaseHits),program.Hits);
        }
        var scratch = new HotExecScratch();
        scratch.BeginAction(choices);
        HotColdSidecar? cold = null;
        ChaosDirect.Execute(ref s, ref cold, rules, scratch, 0, 0, 0, program);
        return scratch;
    }
    private GeneratedCard Generated(GeneratedCharacter character, int seed, int index)
    {
        var generator = new RandomCardGenerator(character, seed);
        for (int i=0; i<index; i++) generator.Generate();
        return generator.Generate();
    }
    private ChaosHotProgram Compile(GeneratedCard generated)
        => ChaosHotCompiler.TryCompile(generated, false, out var p, out var why, rules.GetPowerDefId) ? p : throw new Exception(why);

    internal static void CheckImmediate(GeneratedCard card, string scenario, Action<bool,string> check)
    {
        var test = new DirectCoverageChecks(check);
        foreach (bool plus in new[] { false, true })
        {
            check(ChaosHotCompiler.TryCompile(card, plus, out var plan, out _) && ChaosHotCompiler.IsManualOnly(card),
                $"{scenario}: generated form compiles under the installed command semantics");
            foreach (short energy in new short[] { 1, 4 })
            {
                var s = test.State((31, 2, HotPileKind.Draw), (32, 3, HotPileKind.Draw));
                s.Energy = energy;
                s.Cards[s.PlayStart].UpgradeLevel = (byte)(plus ? 1 : 0);
                if (scenario == "block-props") test.Power(ref s, 0, HotPowerId.DexterityPower, 3);
                if (scenario == "draw-command") test.Power(ref s, 0, HotPowerId.NoDrawPower, 1);
                int amount = card.Operations[0].RuntimeSpec!.Values[0].BaseValue;
                test.Play(ref s, plan);
                check(scenario switch {
                    "draw-command" => s.HandCount == Math.Min(2, amount),
                    "block-props" => s.Player.Block == amount,
                    "energy-literal" => s.Energy == energy + 7,
                    "energy-state" => s.Energy == 2 * energy,
                    _ => false
                }, $"{scenario}: the compiled command produces the native outcome with branch energy {energy}");
                if (scenario == "energy-state")
                {
                    var twice = test.Compile(card with { Operations = [card.Operations[0], card.Operations[0]] });
                    var sameBranch = test.State();
                    sameBranch.Energy = energy;
                    test.Play(ref sameBranch, twice);
                    check(sameBranch.Energy == 4 * energy, "the second operation reads the energy left by the first");
                }
            }
        }
    }

    private void RunInstalled()
    {
        GrowthAndHistory();
        DamageAndTargets();
        CurrentBlockAndXHits();
        OstyResultsAndAim();
        ConditionsAndExhaust();
        OrbAndDoomScaling();
        OstyAndDebuffs();
        ArrowAndFollowups();
        DetachedEvents();
        AttackPreviews();
    }

    private void GrowthAndHistory()
    {
        var mixedGrowth = Compile(Generated(GeneratedCharacter.Ironclad, 0, 27));
        var growing = State((20, 3, HotPileKind.Exhaust));
        Play(ref growing, mixedGrowth);
        var firstGrowth = growing;
        Play(ref growing, mixedGrowth);
        check(firstGrowth.Enemies[0].Vital.CurrentHp == 39 && growing.Enemies[0].Vital.CurrentHp == 18 &&
            firstGrowth.Cards[firstGrowth.PlayStart].Var0Delta == 10 && growing.Cards[growing.PlayStart].Var0Delta == 20,
            "composed exhaust scaling and combat growth use the current source instance independently on each branch");
        var clawCard = Generated(GeneratedCharacter.Defect,10,49);
        var claws = State((31,2,HotPileKind.Hand), (32,3,HotPileKind.Discard));
        ChaosInstanceGrowth.Capture(rules.Cards[2],clawCard);
        Play(ref claws,Compile(clawCard));
        check(claws.Cards[claws.PlayStart].Var0Delta == 10 && claws.Cards[0].Var0Delta == 10 &&
            claws.Cards[claws.DiscardStart].Var0Delta == 0, "Claw growth updates every eligible combat card, preserving unrelated card instances");

        var drawGate = Generated(GeneratedCharacter.Silent,0,29);
        var drawTwo = ChoiceChecks.Amount(drawGate.Operations[0],2);
        var gain = ChoiceChecks.Amount(ChoiceChecks.Atom("N:E"),3) with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 1 } };
        var drawProgram = Compile(ChoiceChecks.Card(drawTwo,drawGate.Operations[1],gain));
        var mixedDraw = State((41,3,HotPileKind.Draw),(42,2,HotPileKind.Draw));
        var noSkill = State((43,2,HotPileKind.Draw),(44,2,HotPileKind.Draw));
        var noDraw = State();
        Play(ref mixedDraw,drawProgram);
        Play(ref noSkill,drawProgram);
        Play(ref noDraw,drawProgram);
        check(mixedDraw.HandCount == 2 && mixedDraw.Energy == noSkill.Energy + 3 && noSkill.Energy == noDraw.Energy,
            "the last-draw condition reads every card the draw command actually returned and clears on an empty batch");

        var firstCondition = Generated(GeneratedCharacter.Necrobinder,0,67).Operations.First(o => o.Template == "NCR:IfFirstPlayThisTurn");
        var firstCard = ChoiceChecks.Card(firstCondition, gain with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } });
        var firstProgram = Compile(firstCard);
        ChaosInstanceGrowth.Capture(rules.Cards[1],firstCard);
        var firstState = State((45,1,HotPileKind.Hand));
        HotColdSidecar? firstCold = null;
        Play(ref firstState,firstProgram);
        int firstEnergy = firstState.Energy;
        HotCombatEngine.ResolveMovedCardInPlay(ref firstState, ref firstCold, rules, new HotExecScratch(), 0, 0, 1, 0, false, false);
        int old = HotCombatEngine.FindCardIndexByUidAnyPile(in firstState,99);
        check(firstEnergy == 3 && old >= 0 && (firstState.Cards[old].Flags & HotCardFlags.FetchPlayedThisTurn) != 0 &&
            (firstState.Cards[0].Flags & HotCardFlags.FetchPlayedThisTurn) == 0,
            "first play is recorded on the completed UID independently of another copy with the same card definition");
    }

    private void DamageAndTargets()
    {
        var xThreshold = Compile(Generated(GeneratedCharacter.Regent,100,10));
        int XDamage(int x)
        {
            var xs = State();
            xs.Enemies[0].Vital.CurrentHp = xs.Enemies[0].Vital.MaxHp = 300;
            xs.Cards[xs.PlayStart].Flags |= HotCardFlags.CostsX;
            xs.Cards[xs.PlayStart].CapturedEnergy = (short)x;
            Play(ref xs,xThreshold);
            return 300 - xs.Enemies[0].Vital.CurrentHp;
        }
        check(XDamage(3) == 39 && XDamage(4) == 104, "the global X multiplier doubles a four-energy hit count and leaves three energy at three hits");
        var giant = State();
        giant.Gold = 24;
        giant.Enemies[0].Vital.CurrentHp = giant.Enemies[0].Vital.MaxHp = 150000;
        Play(ref giant,Compile(Generated(GeneratedCharacter.Colorless,16,12)));
        check(giant.Enemies[0].Vital.CurrentHp == 40963,
            "the native generated 109037 damage literal executes in full even though the solver heuristic field is 16-bit");

        var looseTag = Generated(GeneratedCharacter.Necrobinder,615,69);
        var metadata = AutoAnthony.ChaosCardPresentationMetadata.For(looseTag);
        var looseOsty = State();
        Play(ref looseOsty,Compile(looseTag));
        check(looseTag.Tags.Contains(ChaosCardGenerator.CardTag.OstyAttack) && !metadata.BuiltInTags.Contains(MegaCrit.Sts2.Core.Entities.Cards.CardTag.OstyAttack) &&
            metadata.ExternalTags.Contains(MegaCrit.Sts2.Core.Entities.Cards.CardTag.OstyAttack) && looseOsty.Enemies[0].Vital.CurrentHp == 46 &&
            looseOsty.Player.Block == 3 && looseOsty.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] == 0,
            "a loose Osty generation tag preserves the card's actual four player damage and three Block even when no Osty exists");

        var attackThree = ChoiceChecks.Amount(ChoiceChecks.Atom("T:D"),3);
        var hangCard = ChoiceChecks.Card(attackThree,ChoiceChecks.Atom("NCR:DoubleHangDamage"));
        var hangPlan = Compile(hangCard);
        ChaosInstanceGrowth.Capture(rules.Cards[1],hangCard);
        Set(defs[(int)HotPowerId.HangPower],nameof(HotPowerDef.HookMask),HotHookMask.ModifyDamageMultiplicative);
        var hang = State();
        Play(ref hang,hangPlan);
        Play(ref hang,hangPlan);
        check(hang.Enemies[0].Vital.CurrentHp == 41 && Get(in hang,3,HotPowerId.HangPower) == 4 && Get(in hang,4,HotPowerId.HangPower) == 0,
            "Hang applies twice, then doubles the next Hang-family attack against that same enemy before doubling its stacks");

        var proxySource = ChoiceChecks.Card(attackThree,ChoiceChecks.Atom("T:ProxyDamage_Atomic_EnergyX_Eradicate"),ChoiceChecks.Atom("CL:GainBlockEqualDamage"))
            with { Type=GeneratedCardType.Attack, Cost=-1 };
        var proxyResult = State();
        proxyResult.Cards[proxyResult.PlayStart].Flags |= HotCardFlags.CostsX;
        proxyResult.Cards[proxyResult.PlayStart].CapturedEnergy = 2;
        Play(ref proxyResult,Compile(proxySource));
        check(proxyResult.Enemies[0].Vital.CurrentHp < 47 && proxyResult.Player.Block == 3,
            "Eradicate issues its own attack while the following Block payout still uses the earlier three-damage result");
    }

    private void CurrentBlockAndXHits()
    {
        var converted = Generated(GeneratedCharacter.Ironclad,200555,36);
        var convertedPlan = Compile(converted);
        Set(defs[(int)HotPowerId.StrengthPower],nameof(HotPowerDef.HookMask),HotHookMask.ModifyDamageAdditive);
        Set(defs[(int)HotPowerId.VulnerablePower],nameof(HotPowerDef.HookMask),HotHookMask.ModifyDamageMultiplicative);
        var zero = State();
        zero.Player.Block = 13;
        zero.Cards[zero.PlayStart].Flags |= HotCardFlags.CostsX;
        var paid = zero;
        paid.Cards[paid.PlayStart].CapturedEnergy = 2;
        var strengthened = paid;
        Power(ref strengthened,0,HotPowerId.StrengthPower,2);
        var zeroScratch = Play(ref zero,convertedPlan);
        var paidScratch = Play(ref paid,convertedPlan);
        Play(ref strengthened,convertedPlan);
        var single = ChoiceChecks.Card(ChoiceChecks.Atom("T:D","selected"), converted.Operations[2]);
        var singleBlock = State();
        singleBlock.Player.Block = 13;
        Play(ref singleBlock,Compile(single));
        check(CardEffectRules.CurrentBlockDamageAnchorIndex(converted.Operations,2) == -1 &&
            CardEffectRules.CurrentBlockDamageAnchorIndex(single.Operations,1) == 0 &&
            zeroScratch.NextAttackCommandSeq == 0 && Get(in zero,3,HotPowerId.VulnerablePower) == 2 &&
            paidScratch.NextAttackCommandSeq == 1 && paid.Enemies[0].Vital.CurrentHp == 50 &&
            strengthened.Enemies[0].Vital.CurrentHp == 44 && singleBlock.Enemies[0].Vital.CurrentHp == 37,
            "converting hits to X detaches the current-Block modifier, while two paid hits still apply Strength and Vulnerable and a normal single hit uses all thirteen Block");
        Set(defs[(int)HotPowerId.StrengthPower],nameof(HotPowerDef.HookMask),HotHookMask.None);
        Set(defs[(int)HotPowerId.VulnerablePower],nameof(HotPowerDef.HookMask),HotHookMask.None);
    }

    private void OstyResultsAndAim()
    {
        var ostyFollowup = Compile(Generated(GeneratedCharacter.Necrobinder,25,28));
        var blockedOsty = State();
        blockedOsty.CombatFlags |= HotCombatFlags.HasOsty;
        blockedOsty.Osty = new() { CurrentHp=9,MaxHp=9,Flags=HotCreatureFlags.Alive };
        blockedOsty.Enemies[0].Vital.Block = 5;
        Play(ref blockedOsty,ostyFollowup);
        check(blockedOsty.Enemies[0].Vital.CurrentHp == 41 && Get(in blockedOsty,3,HotPowerId.DoomPower) == 14 &&
            blockedOsty.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] == 1, "Osty's follow-up Doom reads damage including absorbed Block from its own attack command");
        var overkill = State();
        overkill.CombatFlags |= HotCombatFlags.HasOsty;
        overkill.Osty = blockedOsty.Osty;
        overkill.Enemies[0].Vital.CurrentHp = 4;
        overkill.Enemies[0].Vital.Block = 2;
        var ostySource = Generated(GeneratedCharacter.Necrobinder,25,28);
        var totalBlock = Compile(ostySource with { Operations = [ostySource.Operations[0], ChoiceChecks.Atom("CL:GainBlockEqualDamage")], Upgrade = null });
        Play(ref overkill,totalBlock);
        check(overkill.Player.Block == 6, "Osty reports only the four HP and two Block it removed, excluding overkill from a following Block effect");

        var aimSource = Generated(GeneratedCharacter.Fool,19,61);
        var aimOp = aimSource.Operations.First(o => o.Template == "F:Aim");
        string aimName = AutoAnthony.ChaosOperationVariables.Name(aimOp,0);
        Set(rules.Cards[4],nameof(HotCardDef.OrderedVarNames),new[] { aimName });
        Set(rules.Cards[4],nameof(HotCardDef.BaseVarValues),new[] { 9m });
        Set(rules.Cards[4],nameof(HotCardDef.UpgradedVarValues),new[] { 9m });
        ChaosInstanceGrowth.Capture(rules.Cards[4],aimSource);
        var aimCard = new HotCard { CardDefId=4,CardUid=46 };
        var startingAim = aimCard;
        ChaosInstanceGrowth.Add(rules.Cards[4],ref aimCard,-1,4);
        var aimKey = HotContinuationStamp.FormatChoiceCardKey(in aimCard,null,rules);
        check(aimKey.Contains($"|vars={aimName}=13|") && aimKey.EndsWith("|aaAim=4") &&
            HotRules.GetCardVarValue(in startingAim,rules.Cards[4],0) == 9,
            "permanent Aim updates its printed dynamic value and reproduces the live-format choice key without changing a sibling card");
    }

    private void ConditionsAndExhaust()
    {
        var untouched = State();
        var hurt = untouched;
        hurt.Counters[(int)HotCounterSlot.HasLostHpThisTurn] = 1;
        Play(ref hurt, Program(GeneratedCharacter.Ironclad, 11, true));
        Play(ref untouched, Program(GeneratedCharacter.Ironclad, 11));
        check(Get(in hurt, 3, HotPowerId.VulnerablePower) == 2 && Get(in hurt, 4, HotPowerId.VulnerablePower) == 2 &&
            hurt.Enemies[0].Vital.CurrentHp == 25 && untouched.Enemies[0].Vital.CurrentHp == 50 && untouched.PowerCount == 0,
            "Ironclad 11 uses one condition for upgraded Vulnerable on every enemy and damage on the selected enemy");

        var two = State((10, 3, HotPileKind.Hand), (11, 4, HotPileKind.Hand));
        var copy = two;
        Play(ref two, Program(GeneratedCharacter.Silent, 31));
        check(two.DiscardCount == 2 && Get(in two, 0, HotPowerId.ThornsPower) == 4 && copy.DiscardCount == 0,
            "Silent 31 counts exactly the two cards it discarded and grants two stacks of Thorns for each");
        var chooser = State((10, 2, HotPileKind.Hand), (11, 3, HotPileKind.Hand));
        var nonAttack = chooser;
        Play(ref chooser, Program(GeneratedCharacter.Ironclad, 44), new HotChoiceSelection(HotChoiceKind.HandCard,10,2));
        Play(ref nonAttack, Program(GeneratedCharacter.Ironclad, 44, true), new HotChoiceSelection(HotChoiceKind.HandCard,11,3));
        check(chooser.ExhaustCount == 1 && chooser.Enemies[0].Vital.CurrentHp == 50 && nonAttack.Enemies[0].Vital.CurrentHp == 33,
            "Ironclad 44 applies its upgraded 17 damage only when the chosen exhausted card is not an Attack");

        Set(rules.Cards[2], nameof(HotCardDef.OrderedVarNames), new[]{"Damage"});
        Set(rules.Cards[2], nameof(HotCardDef.BaseVarValues), new[]{4m});
        Set(rules.Cards[2], nameof(HotCardDef.UpgradedVarValues), new[]{7m});
        var eater = State((12, 2, HotPileKind.Hand));
        eater.Cards[0].UpgradeLevel = 1;
        Play(ref eater, Program(GeneratedCharacter.Ironclad, 38));
        int grown = eater.Cards[eater.PlayStart].Var0Delta;
        var withoutVictim = eater;
        Play(ref eater, Program(GeneratedCharacter.Ironclad, 38));
        check(grown == 7 && eater.Cards[eater.PlayStart].Var0Delta == 7 &&
            withoutVictim.Enemies[0].Vital.CurrentHp == 32 && eater.Enemies[0].Vital.CurrentHp == 0,
            "Ironclad 38 stores the exhausted Attack's upgraded preview damage and applies it on the source UID's next play");
        var originalAttack = rules.Cards[2];
        var giantDef = ChaosHotImport.MakeDefinition(2,2,"GIANT_AA_TEST",HotCardDomain.Colorless,CardType.Attack,
            CardRarity.Common,TargetType.AllEnemies,null,null,null,0,null);
        rules.Cards[2] = giantDef;
        var imported = (System.Runtime.CompilerServices.ConditionalWeakTable<HotCardDef,object>)
            AccessTools.Field(typeof(ChaosHotImport),"Imported").GetValue(null)!;
        imported.Add(giantDef,new object());
        imported.Add(rules.Cards[1],new object());
        ChaosDirect.CapturePreview(giantDef,Generated(GeneratedCharacter.Colorless,16,12));
        ChaosInstanceGrowth.Capture(rules.Cards[1],Sample(GeneratedCharacter.Ironclad,38));
        var wide = State((48,2,HotPileKind.Hand));
        wide.Enemies[0].Vital.CurrentHp = wide.Enemies[0].Vital.MaxHp = 400000;
        var beforeWide = wide;
        Play(ref wide,Program(GeneratedCharacter.Ironclad,38));
        Play(ref wide,Program(GeneratedCharacter.Ironclad,38));
        check(wide.ExhaustCount == 1 && ChaosInstanceGrowth.Damage(rules.Cards[1],in wide.Cards[wide.PlayStart]) == 109037 &&
            wide.Enemies[0].Vital.CurrentHp == 72853 && beforeWide.Enemies[0].Vital.CurrentHp == 400000 &&
            HotContinuationStamp.FormatChoiceCardKey(in wide.Cards[wide.PlayStart],null,rules).Contains("|aaGrowth=109037,0"),
            "Ironclad exhausts the real 109037-damage Colorless Attack and carries its full damage to all three hits on the next play and the continuation key");
        rules.Cards[2] = originalAttack;
        imported.Remove(rules.Cards[1]);
        var conditionalPreview = Sample(GeneratedCharacter.Colorless, 53);
        ChaosDirect.CapturePreview(rules.Cards[2], conditionalPreview);
        var preview = State((13, 2, HotPileKind.Hand));
        Set(rules.Cards[2], nameof(HotCardDef.Type), CardType.Attack);
        check(ChaosDirect.TryPreviewFirstDamage(in preview, rules, in preview.Cards[0], rules.Cards[2], out int baseDamage) &&
            baseDamage == 2, "an exhausted generated Attack reads its original first enemy-damage amount with an empty target context");

    }

    private void OrbAndDoomScaling()
    {
        var multicast = Compile(ChoiceChecks.Card(ChoiceChecks.Atom("I:ProxyAtomic_MultiCast")) with { Cost = -1 });
        var paid = State();
        paid.Cards[paid.PlayStart].Flags |= HotCardFlags.CostsX;
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        HotCombatEngine.ChannelOrb(ref paid, ref cold, rules, scratch, HotOrbId.Frost);
        HotCombatEngine.ChannelOrb(ref paid, ref cold, rules, scratch, HotOrbId.Lightning);
        var unpaid = paid;
        Play(ref unpaid, multicast);
        paid.Cards[paid.PlayStart].CapturedEnergy = 3;
        Play(ref paid, multicast);
        check(unpaid.OrbCount == 2 && paid.OrbCount == 1 && paid.Orbs[0].OrbTypeId == (byte)HotOrbId.Lightning,
            "MultiCast at zero X leaves the queue intact and repeated evokes remove only the first orb on the final iteration");

        var statuses = State((10,4,HotPileKind.Hand), (11,4,HotPileKind.Draw), (12,4,HotPileKind.Exhaust));
        statuses.OrbCount = 3;
        statuses.Orbs[0].OrbTypeId = (byte)HotOrbId.Frost;
        statuses.Orbs[1].OrbTypeId = (byte)HotOrbId.Lightning;
        statuses.Orbs[2].OrbTypeId = (byte)HotOrbId.Frost;
        var frost = statuses;
        var plasma = statuses;
        plasma.Orbs[0].OrbTypeId = plasma.Orbs[2].OrbTypeId = (byte)HotOrbId.Plasma;
        Play(ref frost, Program(GeneratedCharacter.Defect, 8, true));
        Play(ref plasma, Program(GeneratedCharacter.Defect, 8, true));
        check(frost.Enemies[0].Vital.CurrentHp == 26 && plasma.Enemies[0].Vital.CurrentHp == 50 && frost.ExhaustCount == 3,
            "Defect 8 repeats its Frost-gated 12 damage only for the two Statuses newly exhausted by the play");
        var countPerOrb = Play(ref statuses, Program(GeneratedCharacter.Defect, 61, true));
        check(statuses.Enemies[0].Vital.CurrentHp + statuses.Enemies[1].Vital.CurrentHp == 88 &&
            countPerOrb.NextAttackCommandSeq == 2, "Defect 61 issues two random attack commands with two hits for the distinct orbs on this branch");

        var poison = State();
        Power(ref poison, 3, HotPowerId.PoisonPower, 3);
        Power(ref poison, 4, HotPowerId.PoisonPower, 1);
        Play(ref poison, Program(GeneratedCharacter.Silent, 9, true));
        check(poison.Enemies[0].Vital.CurrentHp == 47 && poison.Enemies[1].Vital.CurrentHp == 49 && poison.Energy == 2 &&
            Get(in poison, 3, HotPowerId.PoisonPower) == 2 && Get(in poison, 4, HotPowerId.PoisonPower) == 0,
            "Silent 9 triggers each enemy's real Poison tick and consumes a stack before granting upgraded Energy");
        var doom = State((10,5,HotPileKind.Exhaust), (11,5,HotPileKind.Exhaust), (12,3,HotPileKind.Exhaust));
        Power(ref doom, 3, HotPowerId.DoomPower, 9);
        Play(ref doom, Program(GeneratedCharacter.Necrobinder, 11, true));
        check(doom.Enemies[0].Vital.CurrentHp == 33, "Necrobinder 11 applies nine Doom damage plus four for each of two exhausted Souls");
        var soulPrefix = ChoiceChecks.Atom("NCR:ForEachExhaustedSoul");
        var gazePrefix = soulPrefix with { DerivativeId="gaze",
            RuntimeSpec=OperationRuntimeSpecCompiler.WithDerivativeReference(soulPrefix.RuntimeSpec!,"gaze") };
        var gazeCard = ChoiceChecks.Card(ChoiceChecks.Amount(ChoiceChecks.Atom("T:D"),3),gazePrefix,ChoiceChecks.Amount(ChoiceChecks.Atom("NCR:DamagePerExhaustedSoul"),4));
        Set(rules.Cards[3],nameof(HotCardDef.CardId),HotCustomCardId.SweepingGaze);
        var gazes = State((50,5,HotPileKind.Exhaust),(51,3,HotPileKind.Exhaust),(52,3,HotPileKind.Exhaust));
        Play(ref gazes,Compile(gazeCard));
        check(gazes.Enemies[0].Vital.CurrentHp == 39, "derivative-bound exhaust damage counts the two assigned Sweeping Gazes separately from the Soul in the same pile");
        Set(rules.Cards[3],nameof(HotCardDef.CardId),HotCustomCardId.None);
        var threshold = State();
        Power(ref threshold, 3, HotPowerId.DoomPower, 23);
        Play(ref threshold, Program(GeneratedCharacter.Necrobinder, 30, true));
        check(Get(in threshold, 3, HotPowerId.DoomPower) == 49,
            "Necrobinder 30 reads the target's 23 existing Doom before adding the upgraded 22 plus two per eleven stacks");

    }

    private void OstyAndDebuffs()
    {
        var osty = State();
        osty.CombatFlags |= HotCombatFlags.HasOsty;
        osty.Osty = new() { CurrentHp=7, MaxHp=7, Flags=HotCreatureFlags.Alive };
        osty.Counters[ChaosDirectHistory.OstyPlays] = 2;
        osty.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] = 9;
        var single = osty;
        Play(ref osty, Program(GeneratedCharacter.Necrobinder, 9, true));
        Play(ref single, Program(GeneratedCharacter.Necrobinder, 65));
        check(osty.Enemies[0].Vital.CurrentHp == 32 && osty.Enemies[1].Vital.CurrentHp == 32 &&
            single.Enemies[0].Vital.CurrentHp == 26 && single.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] == 12 &&
            single.Counters[ChaosDirectHistory.OstyPlays] == 2,
            "Necrobinder 9 and 65 distinguish completed Osty Attack card plays from the number of attack commands");
        var history = State();
        HotColdSidecar? historyCold = null;
        Set(rules.Cards[1], nameof(HotCardDef.Type), CardType.Attack);
        Set(rules.Cards[1], nameof(HotCardDef.IsOstyAttackTag), true);
        HotCombatEngine.ResolveMovedCardInPlay(ref history, ref historyCold, rules, new HotExecScratch(), 0, 0, 1, 0, false, false);
        check(history.HistoryFinishedPlays == 1 && history.Counters[ChaosDirectHistory.OstyPlays] == 1 &&
            history.Counters[ChaosDirectHistory.CardsPlayed] == 1 && history.Counters[ChaosDirectHistory.AttacksPlayed] == 1 &&
            history.Counters[ChaosDirectHistory.SkillsPlayed] == 0, "the native play lifecycle records one completed tagged Attack in all matching AA histories");
        HotCombatEngine.ResetPlayerTurnCounters(ref history, rules);
        check(history.HistoryFinishedPlays == 1 && history.Counters[ChaosDirectHistory.OstyPlays] == 0 &&
            history.Counters[ChaosDirectHistory.CardsPlayed] == 0 && history.Counters[ChaosDirectHistory.AttacksPlayed] == 0,
            "the native turn reset clears AA turn-local play history and preserves the combat-wide history");
        Set(rules.Cards[1], nameof(HotCardDef.IsOstyAttackTag), false);
        Set(rules.Cards[1], nameof(HotCardDef.Type), CardType.Skill);
        var copyDebuffs = State();
        Power(ref copyDebuffs,3,HotPowerId.WeakPower,2);
        Power(ref copyDebuffs,3,HotPowerId.StrengthPower,-5);
        Power(ref copyDebuffs,3,HotPowerId.VigorPower,4);
        Power(ref copyDebuffs,4,HotPowerId.WeakPower,1);
        int negative = HotCombatEngine.FindPowerIndex(in copyDebuffs,3,(ushort)HotPowerId.StrengthPower);
        copyDebuffs.Powers[negative].AmountOnTurnStart = -2;
        Play(ref copyDebuffs, Program(GeneratedCharacter.Necrobinder,61));
        int copied = HotCombatEngine.FindPowerIndex(in copyDebuffs,4,(ushort)HotPowerId.StrengthPower);
        check(Get(in copyDebuffs,4,HotPowerId.WeakPower) == 3 && Get(in copyDebuffs,4,HotPowerId.StrengthPower) == -5 &&
            Get(in copyDebuffs,4,HotPowerId.VigorPower) == 0 && copied >= 0 && copyDebuffs.Powers[copied].AmountOnTurnStart == -2,
            "Necrobinder 61 copies signed debuffs from the target and stacks onto each other enemy's existing powers");
        var doomed = State();
        doomed.Enemies[0].Vital.CurrentHp = 10;
        Power(ref doomed,3,HotPowerId.DoomPower,10);
        Power(ref doomed,4,HotPowerId.DoomPower,49);
        Play(ref doomed, Program(GeneratedCharacter.Necrobinder,3));
        check((doomed.Enemies[0].Vital.Flags & HotCreatureFlags.Alive) == 0 && doomed.Enemies[1].Vital.CurrentHp == 50,
            "Necrobinder 3 executes enemies meeting their own Doom threshold and preserves an enemy one stack below it");

    }

    private void ArrowAndFollowups()
    {
        var golden = State();
        golden.Gold = 52;
        Power(ref golden,3,HotPowerId.WeakPower,3);
        Power(ref golden,3,HotPowerId.StrengthPower,-4);
        Play(ref golden, Program(GeneratedCharacter.Colorless,53));
        check(golden.Enemies[0].Vital.CurrentHp == 35,
            "Colorless 53 counts the canonical Weak debuff, excludes negative Strength and hits five times at 52 Gold");
        var arrows = State();
        HotColdSidecar? arrowCold = null;
        var arrowHooks = new HotExecScratch();
        HotFoolTarot.GainArrow(ref arrows, 2);
        HotFoolTarot.ExecuteShootArrowCard(ref arrows, ref arrowCold, rules, arrowHooks, 1, 1, 1, 0, arrows.PlayStart);
        HotFoolTarot.ExecuteShootArrowCard(ref arrows, ref arrowCold, rules, arrowHooks, 1, 1, 1, 1, arrows.PlayStart);
        var beforeDislodge = arrows;
        Play(ref arrows, Program(GeneratedCharacter.Fool,29));
        check(HotFoolTarot.IsEnemyImpaledByPlayer(in beforeDislodge,rules,0) && !HotFoolTarot.IsEnemyImpaledByPlayer(in arrows,rules,0) &&
            HotFoolTarot.IsEnemyImpaledByPlayer(in arrows,rules,1) && HotFoolTarot.CountAvailableArrows(in arrows) == 1,
            "Fool 29 dislodges only the player's arrows on the selected enemy and retrieves the actual arrow");
        var stretch = State();
        var stretchId = (int)HotPowerId.StretchPower;
        Set(defs[stretchId], nameof(HotPowerDef.Domain), HotPowerDomain.Fool);
        Set(defs[stretchId], nameof(HotPowerDef.HookMask), HotHookMask.ModifyBlockAdditive | HotHookMask.BeforeCardPlayed | HotHookMask.AfterCardPlayed);
        Set(rules.Cards[1], nameof(HotCardDef.GainsBlock), true);
        Power(ref stretch,0,HotPowerId.StretchPower,4);
        var stretchArgs = new HotHookArgs { ActorSlot=0, CardIdx=stretch.PlayStart, CardUid=99, CardDefId=1 };
        HotFoolTarot.TryDispatchPowerHook(ref stretch, ref arrowCold, rules, arrowHooks, HotHookMask.BeforeCardPlayed, 0, ref stretchArgs);
        var refund = ChoiceChecks.Card(ChoiceChecks.Amount(ChoiceChecks.Atom("N:B"),10), ChoiceChecks.Atom("F:RefundStretch"));
        if (!ChaosHotCompiler.TryCompile(refund,false,out var refundProgram,out var whyRefund,rules.GetPowerDefId)) throw new Exception(whyRefund);
        Play(ref stretch, refundProgram);
        HotFoolTarot.TryDispatchPowerHook(ref stretch, ref arrowCold, rules, arrowHooks, HotHookMask.AfterCardPlayed, 0, ref stretchArgs);
        check(stretch.Player.Block == 14 && Get(in stretch,0,HotPowerId.StretchPower) == 4,
            "Fool's Stretch refund restores the amount at play start after the stock block and consumption hooks");
    }

    private void DetachedEvents()
    {
        var detached = State();
        detached.PlayCount = 0;
        var source = new HotCard { CardDefId = 1, CardUid = 0 };
        var eventOp = ChoiceChecks.Atom("NCR:ApplyEventDamageAsDoom");
        var group = ChoiceChecks.Card(eventOp, ChoiceChecks.Amount(ChoiceChecks.Atom("T:D"), 4));
        if (!ChaosDirect.TryCompile(group, false, out var triggered, out var why, rules.GetPowerDefId, true)) throw new Exception(why);
        var scratch = new HotExecScratch();
        HotColdSidecar? cold=null;
        ChaosDirect.ExecuteTriggered(ref detached, ref cold, rules, scratch, in source, 1, 13, 0, triggered, false);
        check(detached.PlayCount == 0 && detached.Enemies[1].Vital.CurrentHp == 46 && detached.Enemies[0].Vital.CurrentHp == 50 &&
            scratch.NextAttackCommandSeq == 0 && Get(in detached,4,HotPowerId.DoomPower) == 13,
            "a detached event applies Doom equal to the event amount and raw damage to its own target without creating a played card or attack");
        if (!ChaosDirect.TryCompile(ChoiceChecks.Card(ChoiceChecks.Amount(ChoiceChecks.Atom("CL:GainGold"),11)),
            false, out var reward, out why, rules.GetPowerDefId, true)) throw new Exception(why);
        var relics = new bool[(int)Enum.GetValues<HotRelicId>().Max()+1];
        Set(rules,nameof(HotRules.HasActiveRelicByRelicId),relics);
        relics[(int)HotRelicId.BowlerHat] = relics[(int)HotRelicId.DragonFruit] = true;
        ChaosDirect.ExecuteTriggered(ref detached, ref cold, rules, scratch, in source, -1, 0, 0, reward, false);
        relics[(int)HotRelicId.Ectoplasm] = true;
        ChaosDirect.ExecuteTriggered(ref detached, ref cold, rules, scratch, in source, -1, 0, 0, reward, false);
        check(detached.Gold == 13 && detached.Player.MaxHp == 51 && detached.Growth[0] == 1 && detached.LongTermResourceValue == 13,
            "triggered Gold applies Bowler Hat's truncated bonus and Dragon Fruit once and Ectoplasm suppresses the second reward");
    }

    private void AttackPreviews()
    {
        var preview = State();
        var missingPreview = new List<string>();
        foreach (var character in Enum.GetValues<GeneratedCharacter>())
        {
            for (int index = 0; index < 70; index++)
            {
                var generated = Sample(character,index);
                if (generated.Type != GeneratedCardType.Attack) continue;
                var template = Activator.CreateInstance<HotCardDef>();
                ChaosDirect.CapturePreview(template, generated);
                var sample = new HotCard { CardDefId = 2 };
                for (byte form = 0; form <= 1; form++)
                {
                    sample.UpgradeLevel = form;
                    if (!ChaosDirect.TryPreviewFirstDamage(in preview, rules, in sample, template, out _))
                        missingPreview.Add($"{character} {index}/{form}");
                }
            }
        }
        check(missingPreview.Count == 0, "Ironclad 38 can read an exhausted Attack from every seed 614 pool in either form" +
            (missingPreview.Count > 0 ? " (missing " + string.Join(", ",missingPreview) + ")" : ""));
    }
}
