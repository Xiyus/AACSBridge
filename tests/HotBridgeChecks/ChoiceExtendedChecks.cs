using AutoAnthonyCombatSolverBridge.HotKernel;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using static ChoiceChecks;
using System.Reflection;

internal static class ChoiceExtendedChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var rules = Rules();
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        var harmony = new Harmony("AutoAnthonyCombatSolverBridge.Tests.ExtendedChoices");
        HotPatchScope.Run(harmony, () =>
        {
            ChaosChoices.Install(harmony);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.ExecuteCardEffects)),
                prefix: new(typeof(ChaosHotImport), "GuardEffect"));
        });
        try
        {
            var s = State((11, 2, HotPileKind.Hand), (21, 2, HotPileKind.Draw), (31, 4, HotPileKind.Discard), (41, 4, HotPileKind.Exhaust));
            s.Rng[(int)HotRngStream.Shuffle] = HotRng.CreateFromSeed(21);
            scratch.BeginAction([]);
            ChaosChoices.Execute(Step(Atom("D:ShuffleAllUnexhaustedIntoDraw")), ref s, ref cold, rules, scratch, 0, -1);
            check(s.HandCount == 0 && s.DrawCount == 3 && s.DiscardCount == 0 && s.ExhaustCount == 1 && s.PlayCount == 1 &&
                s.Rng[(int)HotRngStream.Shuffle].Counter == 1, "Defect reshuffles hand, draw and discard once while its source remains in play");
            s = State((21, 2, HotPileKind.Draw), (22, 3, HotPileKind.Draw), (23, 2, HotPileKind.Draw));
            s.Cards[0].BaseEnergyCost = 0;
            s.Cards[1].BaseEnergyCost = 1;
            s.Cards[2].Flags |= HotCardFlags.CostsX;
            ChaosChoices.Execute(Step(Amount(Atom("D:DrawAndDiscardNonZero"), 3)), ref s, ref cold, rules, scratch, 0, -1);
            check(Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[21]) && Uids(in s, HotPileKind.Discard).SequenceEqual((ushort[])[22,23]) &&
                s.HistoryCardsDrawn == 3 && s.Counters[8] == 2, "Defect checks the drawn instances' current cost and discards X and nonzero in draw order");
            s = State((11, 3, HotPileKind.Hand), (12, 3, HotPileKind.Hand));
            s.Cards[0].BaseEnergyCost = 2;
            s.Cards[1].Flags |= HotCardFlags.CostsX;
            scratch.BeginAction([new HotChoiceSelection(HotChoiceKind.HandCard, 12, 3)]);
            ChaosChoices.Execute(Step(Amount(Atom("I:ProxyAtomic_Transfigure"), 2)), ref s, ref cold, rules, scratch, 0, -1);
            check(s.Cards[0].BaseReplayCount == 0 && s.Cards[1].BaseReplayCount == 1 && s.Cards[1].CostModCount == 0,
                "Transfigure can select X-cost cards, giving replay without adding a cost modifier");
            var offer = Step(Amount(Atom("CL:ChooseFromRandomDrawCards"), 3));
            var original = State((21, 2, HotPileKind.Draw), (22, 3, HotPileKind.Draw), (23, 2, HotPileKind.Draw), (24, 3, HotPileKind.Draw));
            original.Rng[(int)HotRngStream.CombatCardSelection] = HotRng.CreateFromSeed(32);
            s = original;
            scratch.BeginAction([]);
            ChaosChoices.Execute(offer, ref s, ref cold, rules, scratch, 0, -1);
            var offered = HotCombatEngine.GetPendingFilteredChoiceUids().ToArray();
            check(scratch.NeedsChoice && offered.Length == 3 && offered.SequenceEqual(offered.Order()) &&
                s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1 && s.HandCount == 0,
                "draw-pile offer shuffles once and exposes just the sampled three UIDs in pile order");
            s = original;
            scratch.BeginAction([new(HotChoiceKind.DrawPile, offered[2], 0)]);
            ChaosChoices.Execute(offer, ref s, ref cold, rules, scratch, 0, -1);
            check(s.Cards[0].CardUid == offered[2] && s.DrawCount == 3 && s.HistoryCardsDrawn == 0,
                "draw-pile offer replay moves the selected instance without firing draw");
            s = State((11, 2, HotPileKind.Hand), (31, 4, HotPileKind.Discard), (32, 2, HotPileKind.Discard),
                (33, 3, HotPileKind.Discard), (34, 3, HotPileKind.Discard), (35, 3, HotPileKind.Discard));
            s.Cards[2].Flags |= HotCardFlags.CostsX;
            s.Cards[3].BaseEnergyCost = 1;
            s.MaxHandSize = 2;
            scratch.BeginAction([]);
            ChaosChoices.Execute(Step(Atom("D:ReturnZeroCostDiscardToHand")), ref s, ref cold, rules, scratch, 0, -1);
            check(Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[11,34]) && s.DiscardCount == 4,
                "zero-cost recovery skips Status, X and nonzero, then respects the hand limit");
            s = State((21, 2, HotPileKind.Draw), (22, 2, HotPileKind.Draw), (23, 3, HotPileKind.Draw), (24, 2, HotPileKind.Draw));
            ChaosChoices.Execute(Step(Atom("I:DrawUntilNonAttack")), ref s, ref cold, rules, scratch, 0, -1);
            check(Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[21,22,23]) && s.DrawCount == 1, "draw-until stops after drawing its first non-Attack");
            s = State((21, 4, HotPileKind.Draw), (22, 3, HotPileKind.Draw), (23, 2, HotPileKind.Draw));
            s.Cards[1].BaseReplayCount = 1;
            ChaosChoices.Execute(Step(Amount(Atom("CL:ProxyAtomic_HiddenGem"), 2)), ref s, ref cold, rules, scratch, 0, -1);
            check(s.Cards[0].BaseReplayCount == 0 && s.Cards[1].BaseReplayCount == 1 && s.Cards[2].BaseReplayCount == 2 &&
                s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1, "Hidden Gem filters status and existing replay before sampling the remaining card");
            s = State((31, 2, HotPileKind.Discard), (32, 3, HotPileKind.Discard), (33, 2, HotPileKind.Discard));
            s.Cards[2].LocalKeywordsMask = HotCardKeywordMask.Unplayable;
            Set(rules.Cards[2], nameof(HotCardDef.Target), TargetType.AnyEnemy);
            ChaosChoices.Execute(Step(Amount(Atom("CL:ProxyAtomic_BeatDown"), 2)), ref s, ref cold, rules, scratch, 0, 0);
            check(s.HistoryFinishedPlays == 1 && Uids(in s, HotPileKind.Discard).SequenceEqual((ushort[])[32,33,31]) &&
                s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1 && s.Rng[(int)HotRngStream.CombatTargets].Counter == 1,
                "Beat Down filters discard Attacks and draws its target exactly once before native autoplay");
            s = State((21, 4, HotPileKind.Draw), (22, 2, HotPileKind.Draw));
            s.Cards[0].LocalKeywordsMask = HotCardKeywordMask.Unplayable;
            ChaosChoices.Execute(Step(Amount(Atom("CL:ProxyAtomic_Catastrophe"), 1)), ref s, ref cold, rules, scratch, 0, -1);
            check(Uids(in s, HotPileKind.Draw).SequenceEqual((ushort[])[21]) && Uids(in s, HotPileKind.Discard).SequenceEqual((ushort[])[22]),
                "Catastrophe prefers the remaining playable candidate and leaves unplayable cards in draw");
            Set(rules.Cards[2], nameof(HotCardDef.OrderedVarNames), new[] { "Damage" });
            Set(rules.Cards[2], nameof(HotCardDef.BaseVarValues), new[] { 7m });
            Set(rules.Cards[2], nameof(HotCardDef.UpgradedVarValues), new[] { 10m });
            s = State((11, 2, HotPileKind.Hand), (12, 3, HotPileKind.Hand));
            s.Cards[0].UpgradeLevel = 1;
            ChaosResolutionCards resolved = default;
            ChaosChoices.Execute(Step(Atom("I:ExhaustRandomAttack")), ref s, ref cold, rules, scratch, 0, -1, ref resolved);
            check(s.ExhaustCount == 1 && s.Cards[s.ExhaustStart].CardUid == 11 && resolved.LastExhaustedAttackDamage == 10 &&
                resolved.Exhausted == 1 && resolved.ExhaustedNonAttacks == 0 && s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1,
                "random Attack exhaustion records its exact pre-exhaust upgraded damage and only the directly exhausted card");
            var recover = Step(Atom("R:PutKingsSwordInHand") with { DerivativeId = "soul" });
            s = State((21, 5, HotPileKind.Draw), (31, 3, HotPileKind.Discard), (41, 5, HotPileKind.Exhaust));
            ChaosChoices.Execute(recover, ref s, ref cold, rules, scratch, 0, -1);
            check(Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[21,41]) && s.NextCardUid == 100,
                "Regent recovers all existing bound tokens without creating replacements");
            s = State();
            ChaosChoices.Execute(recover, ref s, ref cold, rules, scratch, 0, -1);
            check(s.HandCount == 1 && s.Cards[0].CardDefId == 5 && s.Cards[0].CardUid == 100, "Regent creates one bound token only when none exist");
            var source = new HotCard { CardUid = 999, CardDefId = 1, UpgradeLevel = 1 };
            s = State((11, 2, HotPileKind.Hand), (31, 2, HotPileKind.Discard), (32, 3, HotPileKind.Discard));
            ChaosChoices.ExecuteTriggered(new(ChaosChoiceEffect.EventToDraw), ref s, ref cold, rules, scratch, in source, -1, 32);
            ChaosChoices.ExecuteTriggered(new(ChaosChoiceEffect.EventUpgrade), ref s, ref cold, rules, scratch, in source, -1, 31);
            ChaosChoices.ExecuteTriggered(new(ChaosChoiceEffect.EventClone, 1, HotPileKind.Hand), ref s, ref cold, rules, scratch, in source, -1, 31);
            check(s.DrawCount == 1 && s.Cards[s.DrawStart].CardUid == 32 && s.Cards[s.DiscardStart].UpgradeLevel == 1 &&
                s.Cards[1].CardUid == 100 && s.Cards[1].CardDefId == 2 && s.Cards[1].UpgradeLevel == 1,
                "triggered moves, upgrades and copies follow the supplied event UID after the source has gone");
            Set(rules.Cards[2], nameof(HotCardDef.CanBeGeneratedInCombat), true);
            Set(rules.Cards[3], nameof(HotCardDef.CanBeGeneratedInCombat), true);
            Set(rules, nameof(HotRules.UnlockedCharacterCardPool), (ushort[])[2,3]);
            s = State((11, 2, HotPileKind.Hand), (12, 3, HotPileKind.Hand));
            ChaosChoices.Execute(Step(Amount(Atom("CL:TransformSelectedHandCards"), 2)), ref s, ref cold, rules, scratch, 0, -1);
            check(s.HandCount == 2 && s.HistoryCardsGenerated == 2 && s.Cards[0].CardUid == 101 && s.Cards[0].CardDefId == 2 &&
                s.Cards[1].CardUid == 100 && s.Cards[1].CardDefId == 3 && s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 2 &&
                s.Rng[(int)HotRngStream.CombatCardGeneration].Counter == 0,
                "batch random transformation excludes each original, preserves removal offsets and uses CombatCardSelection");
            Set(rules.Cards[4], nameof(HotCardDef.CardId), HotCustomCardId.Sadness);
            var cardIds = new ushort[Math.Max((int)HotCustomCardId.Soul, (int)HotCustomCardId.Sadness) + 1];
            cardIds[(int)HotCustomCardId.Sadness] = 4;
            cardIds[(int)HotCustomCardId.Soul] = 5;
            Set(rules, nameof(HotRules.CardDefIdByCardId), cardIds);
            s = State((11, 4, HotPileKind.Hand), (12, 3, HotPileKind.Hand), (13, 4, HotPileKind.Hand));
            ChaosChoices.ExecuteTriggered(Step(Amount(Atom("F:TransformSadnessToCopy"), 2)), ref s, ref cold, rules, scratch, in source, -1);
            check(s.Cards[0].CardDefId == 1 && s.Cards[1].CardDefId == 1 && s.Cards[2].CardUid == 12 &&
                s.Cards[0].UpgradeLevel == 1 && s.Cards[1].UpgradeLevel == 1 && s.HistoryCardsGenerated == 2 &&
                s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 2,
                "Sadness transformations copy the saved upgraded source into distinct new cards in an exhausted-source trigger");
            s = State();
            ChaosChoices.SetShootPool(rules, [2,3]);
            Set(rules, nameof(HotRules.TarotCardPool), (ushort[])[3]);
            ChaosChoices.Execute(Step(Amount(Atom("F:RandomShootFree"), 2)), ref s, ref cold, rules, scratch, 0, -1);
            ChaosChoices.Execute(Step(Amount(Atom("F:RandomTarot"), 2)), ref s, ref cold, rules, scratch, 0, -1);
            check(s.HandCount == 4 && s.Cards[0].CostModCount == 1 && s.Cards[1].CostModCount == 1 &&
                s.Cards[2].CardDefId == 3 && s.Cards[3].CardDefId == 3 && s.Cards[2].CostModCount == 0 &&
                s.Rng[(int)HotRngStream.CombatCardGeneration].Counter == 2 && s.Rng[(int)HotRngStream.CombatCardSelection].Counter == 2,
                "Shoot generation and Tarot repeat with replacement on their distinct native streams; only Shoots become free");
            s = State();
            HotCombatEngine.ChannelOrb(ref s, ref cold, rules, scratch, (byte)HotOrbId.Frost);
            HotCombatEngine.ChannelOrb(ref s, ref cold, rules, scratch, (byte)HotOrbId.Glass);
            HotCombatEngine.ChannelOrb(ref s, ref cold, rules, scratch, (byte)HotOrbId.Frost);
            check(ChaosChoices.PreviousChannels(in s, HotOrbId.Frost) == 2 && ChaosChoices.PreviousChannels(in s, HotOrbId.Glass) == 1 &&
                ChaosChoices.PreviousChannels(in s, HotOrbId.Lightning) == 0, "actual native channels increment only the corresponding AA source history");
            var voltaic = Atom("I:ProxyAtomic_Voltaic") with { OrbSourceId = "frost", OrbOutputId = "lightning" };
            if (!ChaosHotCompiler.TryCompile(Card(voltaic), false, out var rollout, out string error)) throw new Exception(error);
            ChaosDirect.Execute(ref s, ref cold, rules, scratch, 0, -1, 0, rollout);
            check(s.HistoryLightningChannels == 2 && s.OrbCount == 5 && s.Orbs[3].OrbTypeId == (byte)HotOrbId.Lightning,
                "the rolled Voltaic creates one Lightning for each earlier Frost and snapshots its count before channeling");
            CheckResult("R:ReturnThisToHand", rules, check, false);
            CheckResult("R:PutThisOnDraw", rules, check, true);
            CheckResult("CL:ReturnThisToHand", rules, check, false);
            CheckResult("F:TransformThisToSadness", rules, check, false);
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }
    }

    private static void Set(object target, string field, object value) => AccessTools.Property(target.GetType(), field).SetValue(target, value);

    private static void CheckResult(string template, HotRules rules, Action<bool,string> check, bool forceExhaust)
    {
        var card = Card(Atom(template));
        ChaosChoices.CaptureBaseResult(rules.Cards[1], card);
        if (!ChaosHotCompiler.TryCompile(card, false, out var plan, out string error)) throw new Exception(error);
        var table = AccessTools.Field(typeof(ChaosHotImport), "SeparatePrograms").GetValue(null)!;
        var forms = Activator.CreateInstance(typeof(ChaosHotImport).GetNestedType("Programs", BindingFlags.NonPublic)!, [plan, plan, ""])!;
        AccessTools.Method(table.GetType(), "AddOrUpdate").Invoke(table, [rules.Cards[1], forms]);
        var s = State((11,3,HotPileKind.Hand));
        s.Cards[s.PlayStart].BaseReplayCount = 1;
        HotColdSidecar? cold = null;
        if (template == "CL:ReturnThisToHand")
        {
            Set(rules, nameof(HotRules.Enchantments), new HotEnchantmentDef[]
            {
                new() { DefId = 0, Entry = "", EnchantmentId = HotEnchantmentId.None, HasMomentumExtraDamage = false },
                new() { DefId = 1, Entry = "SOWN", EnchantmentId = HotEnchantmentId.Sown, HasMomentumExtraDamage = false }
            });
            s.Cards[s.PlayStart].EnchId = 1;
            s.Cards[s.PlayStart].EnchAmt = 2;
            HotCombatEngine.CostAddUntilPlayed(ref s.Cards[s.PlayStart], ref cold, 1);
        }
        var scratch = new HotExecScratch();
        scratch.BeginAction([]);
        HotCombatEngine.ResolveMovedCardInPlay(ref s, ref cold, rules, scratch, 0, -1, 0, 0, false, forceExhaust);
        bool expected = template switch
        {
            "R:ReturnThisToHand" => Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[11,99]),
            "R:PutThisOnDraw" => Uids(in s, HotPileKind.Draw).SequenceEqual((ushort[])[99]) && s.Counters[7] == 1 && s.ExhaustCount == 0,
            "CL:ReturnThisToHand" => Uids(in s, HotPileKind.Hand).SequenceEqual((ushort[])[11,99]) &&
                s.Cards[1].EnchStatus != 0 && s.Energy == 2 && s.Cards[1].CostModCount == 0,
            _ => s.HandCount == 2 && s.Cards[1].CardUid == 100 && s.Cards[1].CardDefId == 4 &&
                 s.Counters[20] == 1 && s.HistoryCardsGenerated == 1 && s.NextCardUid == 101,
        };
        check(expected && s.PlayCount == 0 && s.HistoryFinishedPlays == 2,
            $"{template} resolves the final replay, destination and exhaust or transformation hooks of a real play (hand={s.HandCount}, draw={s.DrawCount}, discard={s.DiscardCount}, exhaust={s.ExhaustCount}, plays={s.HistoryFinishedPlays}, next={s.NextCardUid})");
    }
}
