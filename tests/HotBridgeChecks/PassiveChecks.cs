using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

internal static class PassiveChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // Actual generator output includes dependencies inserted after the catalog atom was chosen.
        var regent = new RandomCardGenerator(GeneratedCharacter.Regent, 614);
        var cards = Enumerable.Range(0, 56).Select(_ => regent.Generate()).ToArray();
        check(ChaosHotCompiler.IsManualOnly(cards[6]), "the generated Regent hand selector can stay in a captured pile");
        var selector = cards[6].Operations[0];
        var malformed = selector with { RuntimeSpec = selector.RuntimeSpec! with { Flags = ["foreign_selector"] } };
        check(!ChaosHotCompiler.IsManualOnly(cards[6] with { Operations = [malformed, .. cards[6].Operations.Skip(1)] }),
            "a foreign selector flag cannot use the generated hand-selection path");
        var ironclad = new RandomCardGenerator(GeneratedCharacter.Ironclad, 614);
        var iron = Enumerable.Range(0, 31).Select(_ => ironclad.Generate()).ToArray();
        check(ChaosHotCompiler.IsManualOnly(iron[0]), "Vulnerable damage rules are dormant until their host arms the power");
        var owner = new Harmony("AutoAnthonyCombatSolverBridge.Tests.Passives");
        try
        {
            HotPatchScope.Run(owner, () => ChaosPassiveRules.Install(owner));
            CheckBranches(iron, cards, check);
        }
        finally { HotPatchScope.Run(owner, () => owner.UnpatchAll(owner.Id)); }
        RandomGenerationChecks.Run(check);
    }

    private static void CheckBranches(GeneratedCard[] iron, GeneratedCard[] regent, Action<bool, string> check)
    {
        HotCardDef Def(ushort id, CardType type = CardType.Skill) => ChaosHotImport.MakeDefinition(id, id,
            $"PASSIVE_{id}", HotCardDomain.Ironclad, type, CardRarity.Common, TargetType.None, null, null, null, 0, null);
        var rules = Activator.CreateInstance<HotRules>();
        foreach (var p in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
            p.SetValue(rules, Array.CreateInstance(p.PropertyType.GetElementType()!, 0));
        // CHAOS_CARD007 in the rejected Ironclad run was a one-cost skill with exactly
        // these independent clauses: three Block and one less cost per Attack this turn.
        var block = iron[30].Operations[1];
        block = block with { Parameters = new Dictionary<string, int>(),
            RuntimeSpec = OperationRuntimeSpecCompiler.WithFixedValue(block.RuntimeSpec!, "block", 3) };
        var slot7 = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "", [], [block, iron[15].Operations[1]]);
        check(ChaosHotCompiler.TryCompile(slot7, false, out var normal, out _), "the rejected one-cost three-Block Ironclad skill has an executable body");
        var slotDef = ChaosHotImport.MakeDefinition(1, 1, "CHAOS_CARD007", HotCardDomain.Ironclad, CardType.Skill,
            CardRarity.Common, TargetType.None, null, normal, normal, 0, null);
        var fool = new RandomCardGenerator(GeneratedCharacter.Fool, 614);
        var foolCards = Enumerable.Range(0, 39).Select(_ => fool.Generate()).ToArray();
        var necro = new RandomCardGenerator(GeneratedCharacter.Necrobinder, 614);
        var necroCards = Enumerable.Range(0, 21).Select(_ => necro.Generate()).ToArray();
        var defect = new RandomCardGenerator(GeneratedCharacter.Defect, 614);
        var statusDiscount = Enumerable.Range(0, 4).Select(_ => defect.Generate()).ToArray()[3];
        HotCardDef[] defs = [Def(0), slotDef, Def(2, CardType.Attack), Def(3), Def(4), Def(5), Def(6), Def(7),
            Def(8), Def(9), Def(10), Def(11), Def(12), Def(13, CardType.Status), Def(14), Def(15), Def(16), Def(17),
            Def(18, CardType.Attack), Def(19, CardType.Skill), Def(20), Def(21, CardType.Attack)];
        AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.CardId)).SetValue(defs[16], HotCustomCardId.IAmInvincible);
        AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.CardId)).SetValue(defs[20], HotCustomCardId.RightHandHand);
        var colorless = new RandomCardGenerator(GeneratedCharacter.Colorless, 614);
        var delayed = Enumerable.Range(0, 41).Select(_ => colorless.Generate()).ToArray()[40];
        ChaosPassiveRules.Capture(defs[17], delayed);
        var ctx = new Context();
        foreach (var (index, sample) in new[] { (18, regent[55]), (19, foolCards[27]) })
        {
            if (!ChaosHotCompiler.TryCompile(sample, false, out var body, out var reason, _ => 1) || body.Turns == null)
                throw new InvalidOperationException(reason);
            ChaosPassiveRules.Capture(defs[index], sample);
            ChaosTurnRules.Capture(ctx, defs[index], body.Turns, body.Turns);
        }
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Cards)).SetValue(rules, defs);
        ChaosPassiveRules.Capture(defs[1], slot7);
        ChaosPassiveRules.Capture(defs[3], regent[39]);
        ChaosPassiveRules.Capture(defs[4], iron[18]);
        ChaosPassiveRules.Capture(defs[5], iron[30]);
        ChaosPassiveRules.Capture(defs[6], foolCards[12]);
        ChaosPassiveRules.Capture(defs[7], foolCards[38]);
        ChaosPassiveRules.Capture(defs[8], regent[19]);
        ChaosPassiveRules.Capture(defs[9], necroCards[0]);
        ChaosPassiveRules.Capture(defs[10], necroCards[12]);
        ChaosPassiveRules.Capture(defs[11], necroCards[20]);
        ChaosPassiveRules.Capture(defs[12], statusDiscount);
        ChaosPassiveRules.Capture(defs[14], regent[3]);
        ChaosPassiveRules.Capture(defs[15], regent[9]);
        var xGenerator = new RandomCardGenerator(GeneratedCharacter.Regent,86);
        var drawnX = Enumerable.Range(0,62).Select(_ => xGenerator.Generate()).ToArray()[61];
        ChaosPassiveRules.Capture(defs[21],drawnX);
        ChaosInstanceGrowth.Capture(defs[21],drawnX);
        var state = new CombatHotState { Player = new() { CurrentHp = 30, MaxHp = 30, Flags = HotCreatureFlags.Alive },
            CombatFlags = HotCombatFlags.IsInProgress, EnemyCount = 1, RosterCount = 1, HandCount = 2, DrawCount = 1 };
        state.Enemies[0].Vital.Flags = HotCreatureFlags.Alive;
        state.Enemies[0].Vital.CurrentHp = 20;
        state.ActiveEnemyRoster[0] = 0;
        state.Cards[0] = new() { CardDefId = 1, CardUid = 10, BaseEnergyCost = 3 };
        state.Cards[1] = new() { CardDefId = 2, CardUid = 11, BaseEnergyCost = 1 };
        state.Cards[2] = new() { CardDefId = 3, CardUid = 12, BaseEnergyCost = 4 };
        state.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in state, rules);
        var branch = state;
        HotColdSidecar? cold = null;
        var scratch = new HotExecScratch();
        var play = new HotHookArgs { ActorSlot = 0, CardDefId = 2, CardIdx = 1, CardUid = 11 };
        HotCombatEngine.DispatchHooks(ref branch, ref cold, rules, scratch, HotHookMask.BeforeCardPlayed, ref play);
        check(HotCostModifiers.GetLocalEnergyCost(in branch.Cards[0], cold) == 2 && state.Cards[0].CostModCount == 0,
            "playing another Attack reduces its AA listener's cost on this branch for the turn");
        HotCostModifiers.ExpireTurnEnd(ref branch, ref cold);
        check(HotCostModifiers.GetLocalEnergyCost(in branch.Cards[0], cold) == 3, "attack-based AA cost expires with the native turn modifiers");
        var attackFirst = state;
        attackFirst.Cards[0].BaseEnergyCost = 1;
        check(!HotCombatEngine.CanPlayCard(in attackFirst, cold, rules, 0), "CHAOS_CARD007 initially needs one Energy");
        HotCombatEngine.DispatchHooks(ref attackFirst, ref cold, rules, scratch, HotHookMask.BeforeCardPlayed, ref play);
        var free = HotCombatEngine.CanPlayCard(in attackFirst, cold, rules, 0);
        HotCombatEngine.ExecuteBytecode(ref attackFirst, ref cold, rules, scratch, normal.Ops, in attackFirst.Cards[0], slotDef, -1);
        check(free && attackFirst.Player.Block == 3, "CHAOS_CARD007 becomes free after an Attack and grants exactly three Block");
        var generated = state;
        generated.Counters[(int)HotCounterSlot.AttacksPlayedThisTurn] = 2;
        HotCombatEngine.ApplyCardLevelAfterCardEnteredCombat(ref generated, ref cold, rules, 10);
        check(HotCostModifiers.GetLocalEnergyCost(in generated.Cards[0], cold) == 1, "AA card entering combat catches up on both previous Attacks");
        var drawn = state;
        HotCombatEngine.DrawCards(ref drawn, ref cold, rules, scratch, 1, fromHandDraw: false);
        check(drawn.HandCount == 3 && HotCostModifiers.GetLocalEnergyCost(in drawn.Cards[2], cold) == 3 &&
            state.Cards[2].CostModCount == 0, "drawing the Regent card changes its combat cost without mutating the root");
        var confused = new HotPowerDef { DefId = 1, Entry = "CONFUSED_POWER", PowerId = HotPowerId.ConfusedPower,
            Type = MegaCrit.Sts2.Core.Entities.Powers.PowerType.Debuff, HookMask = HotHookMask.AfterCardDrawn,
            OrderedVarNames = [], DefaultVarValues = [], CanHealPlayer = false, HasRelevantTurnStartAmount = false,
            HasRelevantSkipDurationTick = false, SetupWeight = 0 };
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, new HotPowerDef[] { null!, confused });
        var ordered = state;
        ordered.PowerCount = 1;
        ordered.Powers[0] = new() { PowerDefId = 1, OwnerSlot = 0, Amount = 1 };
        ordered.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in ordered, rules);
        var expectedRoll = HotRng.CreateFromSeed(17);
        ordered.Rng[(int)HotRngStream.CombatEnergyCosts] = expectedRoll;
        int rolled = HotRng.NextInt(ref expectedRoll, 4);
        HotCombatEngine.DrawCards(ref ordered, ref cold, rules, scratch, 1, fromHandDraw: false);
        check(HotCostModifiers.GetLocalEnergyCost(in ordered.Cards[2], cold) == Math.Max(0, rolled - 1) &&
            ordered.Rng[(int)HotRngStream.CombatEnergyCosts].Counter == expectedRoll.Counter,
            "Confused rolls the real draw cost before the held AA card reduces it");
        var exhaust = state;
        exhaust.Cards[0].CardDefId = 4;
        exhaust.Cards[1].CardDefId = 5;
        exhaust.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in exhaust, rules);
        HotCombatEngine.ExhaustCard(ref exhaust, ref cold, rules, scratch, 0, causedByEthereal: true);
        HotCombatEngine.ExhaustCard(ref exhaust, ref cold, rules, scratch, 0);
        check(exhaust.Energy == 2 && exhaust.Player.Block == 15 && state.Energy == 0 && state.Player.Block == 0,
            "self-exhaust callbacks grant energy and unpowered block for ethereal and ordinary exhaustion");
        var cost = state;
        cost.Cards[0].CardDefId = 6;
        cost.Cards[1].CardDefId = 7;
        cost.Cards[1].BaseEnergyCost = 5;
        cost.Fool.MelodyStarted[0] = 1;
        check(HotCombatEngine.GetEffectiveEnergyCost(in cost, in cost.Cards[0], cold, rules) == 3 &&
            HotCombatEngine.GetEffectiveEnergyCost(in cost, in cost.Cards[1], cold, rules) == 4, "Fool cost uses the generated Cho subset and counts distinct melodies");
        cost.Fool.MelodyStarted[1] = 2;
        check(HotCombatEngine.GetEffectiveEnergyCost(in cost, in cost.Cards[0], cold, rules) == 2 &&
            HotCombatEngine.GetEffectiveEnergyCost(in cost, in cost.Cards[1], cold, rules) == 3, "a repeated Cho provides one subset reduction and one distinct melody");
        var returns = state;
        returns.HandCount = 1; returns.DrawCount = 0; returns.DiscardCount = 2;
        returns.Cards[1].CardDefId = 8; returns.Cards[1].UpgradeLevel = 1;
        returns.Cards[2].CardDefId = 9;
        returns.Counters[(int)HotCounterSlot.SkillsPlayedThisTurn] = 1;
        var playedSkill = new HotHookArgs { ActorSlot = 0, CardDefId = 1, CardIdx = 0, CardUid = returns.Cards[0].CardUid, EnergySpent = 1 };
        HotCombatEngine.DispatchHooks(ref returns, ref cold, rules, scratch, HotHookMask.AfterCardPlayed, ref playedSkill);
        check(returns.HandCount == 1, "return clauses wait for their played-skill and energy-value thresholds");
        returns.Counters[(int)HotCounterSlot.SkillsPlayedThisTurn] = 2;
        playedSkill.EnergySpent = 2;
        HotCombatEngine.DispatchHooks(ref returns, ref cold, rules, scratch, HotHookMask.AfterCardPlayed, ref playedSkill);
        check(returns.HandCount == 3 && returns.Cards[1].CardDefId == 8 && returns.Cards[2].CardDefId == 9,
            "the upgraded Regent return and Necrobinder high-cost return move the correct physical cards");
        var full = state;
        full.HandCount = 1; full.DrawCount = 0; full.DiscardCount = 2; full.MaxHandSize = 2;
        full.Cards[1].CardDefId = 20; full.Cards[2].CardDefId = 9;
        HotCombatEngine.DispatchHooks(ref full, ref cold, rules, scratch, HotHookMask.AfterCardPlayed, ref playedSkill);
        check(full.HandCount == 2 && full.Cards[1].CardUid == 11 && full.Cards[2].CardUid == 12,
            "the first stock or AA late return in discard order claims the last hand slot");
        if (!ChaosHotCompiler.TryCompile(necroCards[0], true, out var returningAttack, out var attackReason))
            throw new InvalidOperationException(attackReason);
        var osty = state;
        osty.HandCount = 0; osty.DrawCount = 0; osty.PlayCount = 1;
        osty.Cards[0] = new() { CardDefId = 9, CardUid = 50, UpgradeLevel = 1 };
        osty.CombatFlags |= HotCombatFlags.HasOsty;
        osty.Osty = new() { CurrentHp = 9, MaxHp = 9, Flags = HotCreatureFlags.Alive };
        ChaosDirect.Execute(ref osty, ref cold, rules, scratch, 0, -1, 1, returningAttack);
        check(osty.Enemies[0].Vital.CurrentHp == state.Enemies[0].Vital.CurrentHp - 14 &&
            osty.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] == 1 && osty.HandCount == 0,
            "the Necrobinder's high-cost return card deals its upgraded 14 Osty damage without returning during its own play");
        var lifecycle = state;
        lifecycle.Cards[0].CardDefId = 10; lifecycle.Cards[1].CardDefId = 11; lifecycle.Cards[2].CardDefId = 12;
        HotRegentNecro.OnAnyCreatureDeath(ref lifecycle, ref cold, rules);
        HotRegentNecro.NotifyOstyAttacked(ref lifecycle, ref cold, rules);
        HotCombatEngine.TriggerCardLevelAfterCardGenerated(ref lifecycle, ref cold, rules, 13, createdByPlayer: false);
        check(HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[0], cold) == 2 &&
            HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[1], cold) == 0 && lifecycle.Cards[2].CostModCount == 0,
            "death and Osty attack update the holder while a monster-generated status leaves its cost alone");
        HotCombatEngine.TriggerCardLevelAfterCardGenerated(ref lifecycle, ref cold, rules, 13, createdByPlayer: true);
        check(HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[2], cold) == 3, "player-generated status applies its actual until-played discount");
        HotCostModifiers.ExpireAfterPlay(ref lifecycle.Cards[2], ref cold);
        HotCostModifiers.ExpireTurnEnd(ref lifecycle, ref cold);
        check(HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[2], cold) == 4 &&
            HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[1], cold) == 1 &&
            HotCostModifiers.GetLocalEnergyCost(in lifecycle.Cards[0], cold) == 2, "the three native cost-expiry policies stay distinct");
        var growing = state;
        growing.Cards[2].CardDefId = 14;
        growing.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in growing, rules);
        HotCombatEngine.DrawCards(ref growing, ref cold, rules, scratch, 1, fromHandDraw: true);
        check(growing.Cards[2].Var0Delta == 6 && state.Cards[2].Var0Delta == 0 &&
            ChaosHotCompiler.TryCompile(regent[3], false, out var growingBody, out _) && growingBody.Damage == 18,
            "Regent draw growth preserves the separate six-damage instance delta and printed base damage");
        var paid = state;
        paid.Cards[2].CardDefId=21;
        paid.Cards[2].Flags=HotCardFlags.CostsX;
        paid.ActiveHookMask=HotCombatEngine.RecomputeActiveHookMask(in paid,rules);
        var unpaid=paid;
        ChaosTurnRules.CapturePilePayment(rules,ref paid.Cards[2],3,0);
        HotCombatEngine.DrawCards(ref paid,ref cold,rules,scratch,1,false);
        HotCombatEngine.DrawCards(ref unpaid,ref cold,rules,scratch,1,false);
        check(paid.Cards[2].Var0Delta==3 && unpaid.Cards[2].Var0Delta==0 && ChaosHotCompiler.TryCompile(drawnX,false,out _,out _),
            "drawing an X-scaled Regent card increases damage by the Energy it paid on its previous play");
        var guarded = state;
        guarded.Cards[0].CardDefId = 15;
        var end = new HotHookArgs { Side = HotCombatSide.Player, ActorSlot = 0 };
        guarded.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in guarded, rules);
        HotCombatEngine.DispatchHooks(ref guarded, ref cold, rules, scratch, HotHookMask.AfterAutoPostPlay, ref end);
        guarded.Cards[2].CardDefId = 15;
        HotCombatEngine.DispatchHooks(ref guarded, ref cold, rules, scratch, HotHookMask.AfterAutoPostPlay, ref end);
        check(guarded.DrawCount == 0 && guarded.HistoryFinishedPlays == 1 && state.Cards[2].CardDefId == 3,
            "the Regent's turn-end trigger autoplays the physical top card once on its search branch");
        var mixedEnd = state;
        mixedEnd.HandCount = 0;
        mixedEnd.DrawCount = 2;
        mixedEnd.Cards[0].CardDefId = 16;
        mixedEnd.Cards[1].CardDefId = 15;
        mixedEnd.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in mixedEnd, rules);
        HotCombatEngine.DispatchHooks(ref mixedEnd, ref cold, rules, scratch, HotHookMask.AfterAutoPostPlay, ref end);
        check(mixedEnd.DrawCount == 0 && mixedEnd.HistoryFinishedPlays == 2,
            "I Am Invincible exposes the following AA card in the same ordered turn-end snapshot");
        var playedLast = state;
        playedLast.HandCount = 0;
        playedLast.DrawCount = 0;
        playedLast.DiscardCount = 2;
        playedLast.Cards[0].CardDefId = playedLast.Cards[1].CardDefId = 17;
        playedLast.Cards[0].CardPrivate = playedLast.Cards[1].CardPrivate = 6;
        playedLast.Cards[1].Flags |= HotCardFlags.IsClone;
        playedLast.PlayerTurnNumber = 7;
        HotCombatEngine.ApplyCardLevelAfterCardEnteredCombat(ref playedLast,ref cold,rules,playedLast.Cards[1].CardUid);
        playedLast.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in playedLast, rules);
        HotCombatEngine.DispatchHooks(ref playedLast, ref cold, rules, scratch, HotHookMask.BeforeHandDraw, ref end);
        check(playedLast.HandCount == 1 && playedLast.Cards[0].CardUid == 10 && playedLast.Cards[1].CardPrivate == 0,
            "only the instance played last turn returns before the new hand draw");
        HotPowerDef Power(ushort id, HotPowerId power, PowerType type, HotHookMask hooks) => new() {
            DefId = id, PowerId = power, Entry = power.ToString(), Type = type, HookMask = hooks, OrderedVarNames = [],
            DefaultVarValues = [], CanHealPlayer = false, HasRelevantTurnStartAmount = false, HasRelevantSkipDurationTick = false, SetupWeight = 0 };
        var powers = new HotPowerDef[] { null!, Power(1, HotPowerId.WeakPower, PowerType.Debuff, 0),
            Power(2, HotPowerId.StrengthPower, PowerType.Buff, HotHookMask.ModifyDamageAdditive) };
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, powers);
        var ids = new ushort[Math.Max((int)HotPowerId.WeakPower, (int)HotPowerId.StrengthPower) + 1];
        ids[(int)HotPowerId.StrengthPower] = 2;
        ids[(int)HotPowerId.WeakPower] = 1;
        AccessTools.Property(typeof(HotRules), nameof(HotRules.PowerDefIdByPowerId)).SetValue(rules, ids);
        var pile = state;
        pile.HandCount = 1; pile.DrawCount = 0; pile.DiscardCount = 1; pile.ExhaustCount = 1;
        pile.Cards[0].CardDefId = 18; pile.Cards[1].CardDefId = 19; pile.Cards[2].CardDefId = 18;
        pile.Enemies[0].Vital.Flags |= HotCreatureFlags.ActiveInRoster;
        pile.Enemies[0].Vital.CurrentHp = pile.Enemies[0].Vital.MaxHp = 50;
        pile.PowerCount = 1;
        pile.Powers[0] = new() { PowerDefId = 2, Amount = 4, OwnerSlot = 0 };
        pile.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in pile, rules);
        var sibling = pile;
        HotRegentNecro.TriggerExhaustedBombardments(ref pile, ref cold, rules, scratch);
        check(pile.Enemies[0].Vital.CurrentHp == 35 && sibling.Enemies[0].Vital.CurrentHp == 50 && pile.ExhaustCount == 1,
            "the physically exhausted Regent attack deals its printed 11 plus four Strength only from the exhaust pile");
        var arrow = new HotHookArgs { ActorSlot = 0, CardIdx = -1 };
        ChaosPassiveRules.ArrowSignal(ref pile, ref cold, rules, scratch, "arrow_shot", ref arrow);
        check(HotCombatEngine.GetPowerAmountById(in pile, rules, 3, HotPowerId.WeakPower) == 3 && sibling.PowerCount == 1,
            "shooting an arrow fires the Fool's discard listener and applies its printed three Weak to a live enemy");
    }
}
