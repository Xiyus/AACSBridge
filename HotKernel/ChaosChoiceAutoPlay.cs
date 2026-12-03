using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    private static void PlayExtended(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, ushort sourceUid)
    {
        Span<ushort> uids = stackalloc ushort[HotLimits.MaxCards];
        if (step.Effect == ChaosChoiceEffect.PlayMelodies)
        {
            int count = 0;
            for (int i = 0; i < s.HandCount; i++)
                if (s.Cards[i].CardUid != sourceUid && (rules.Cards[s.Cards[i].CardDefId].MelodyTagMask & step.Count) != 0)
                    uids[count++] = s.Cards[i].CardUid;
            foreach (ushort uid in uids[..count])
            {
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
                int i = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Hand, uid);
                if (i >= 0) HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i);
            }
            return;
        }
        if (step.Effect == ChaosChoiceEffect.HiddenGem)
        {
            Span<ushort> preferred = stackalloc ushort[s.DrawCount];
            int total = 0, mainTypes = 0;
            for (int i = s.DrawStart; i < s.DiscardStart; i++)
            {
                ref readonly var card = ref s.Cards[i];
                var type = rules.Cards[card.CardDefId].Type;
                if (type is CardType.Status or CardType.Curse || (card.LocalKeywordsMask & HotCardKeywordMask.Unplayable) != 0 ||
                    HotCombatEngine.GetEnchantedReplayCount(in card, rules) >= 1) continue;
                uids[total++] = card.CardUid;
                if (type is CardType.Attack or CardType.Skill or CardType.Power) preferred[mainTypes++] = card.CardUid;
            }
            var candidates = mainTypes > 0 ? preferred[..mainTypes] : uids[..total];
            if (candidates.IsEmpty) return;
            var uid = candidates[HotRng.NextInt(ref s.Rng[(int)HotRngStream.CombatCardSelection], candidates.Length)];
            ref var chosen = ref s.Cards[HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Draw, uid)];
            chosen.BaseReplayCount = checked((byte)(chosen.BaseReplayCount + step.Count));
            return;
        }
        if (step.Effect == ChaosChoiceEffect.BeatDown)
        {
            int count = 0;
            for (int i = s.DiscardStart; i < s.ExhaustStart; i++)
                if (rules.Cards[s.Cards[i].CardDefId].Type == CardType.Attack && (s.Cards[i].LocalKeywordsMask & HotCardKeywordMask.Unplayable) == 0)
                    uids[count++] = s.Cards[i].CardUid;
            StableShuffle(ref s, rules, cold, uids[..count]);
            foreach (ushort uid in uids[..Math.Min(count, step.Count)])
                if (!PlayProxyTarget(ref s, ref cold, rules, scratch, uid)) break;
            return;
        }
        for (int round = 0; round < step.Count && s.DrawCount > 0; round++)
        {
            int count = 0;
            for (int i = s.DrawStart; i < s.DiscardStart; i++)
                if ((s.Cards[i].LocalKeywordsMask & HotCardKeywordMask.Unplayable) == 0) uids[count++] = s.Cards[i].CardUid;
            if (count == 0)
                for (int i = s.DrawStart; i < s.DiscardStart; i++) uids[count++] = s.Cards[i].CardUid;
            StableShuffle(ref s, rules, cold, uids[..count]);
            if (!PlayProxyTarget(ref s, ref cold, rules, scratch, uids[0])) break;
        }
    }

    private static void StableShuffle(ref CombatHotState s, HotRules rules, HotColdSidecar? cold, Span<ushort> uids)
    {
        HotCombatEngine.StableSortUidsForShuffle(in s, rules, cold, uids);
        HotRng.UnstableShuffle(uids, ref s.Rng[(int)HotRngStream.CombatCardSelection]);
    }

    private static bool PlayProxyTarget(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, ushort uid)
    {
        if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return false;
        int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
        if (i < 0) throw new HotCapacityExceededException("AA autoplay lost a selected instance.");
        ref readonly var card = ref s.Cards[i];
        int target = -1;
        if (HotCombatEngine.GetEffectiveCardTargetType(in s, in card, rules.Cards[card.CardDefId], rules) == TargetType.AnyEnemy)
        {
            target = HotCombatEngine.PickRandomLivingEnemySlot(ref s);
            if (target < 0) return false;
        }
        HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i, target);
        return !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s);
    }

    private static void AutoPlay(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, int targetEnemySlot, ushort sourceUid)
    {
        if (step.Effect == ChaosChoiceEffect.PlayExhausted)
        {
            if (!HotCombatEngine.IsValidEnemyTarget(in s, targetEnemySlot)) return;
            Span<ushort> matches = stackalloc ushort[s.ExhaustCount];
            int count = 0;
            for (int i = s.ExhaustStart; i < s.PlayStart; i++)
            {
                var def = rules.Cards[s.Cards[i].CardDefId];
                if (MatchesDerivative(def, step.Token.Card))
                    matches[count++] = s.Cards[i].CardUid;
            }
            foreach (ushort uid in matches[..count])
            {
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
                int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
                if (i < 0) throw new HotCapacityExceededException("AA's exhausted card was removed during autoplay.");
                if (step.Token.Upgraded) HotCombatEngine.UpgradeCard(ref s, rules, i, ref cold);
                HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i, targetEnemySlot);
            }
            return;
        }
        if (step.Effect == ChaosChoiceEffect.PlayTop)
        {
            HotCombatEngine.AutoPlayFromDrawPile(ref s, ref cold, rules, scratch, 1);
            return;
        }
        if (step.Effect == ChaosChoiceEffect.PlayCheapest)
        {
            // AA sorts once, retaining hand order for equal costs. CardEnergyCost.GetWithModifiers
            // returns the printed cost on X cards, whereas their playable cost is current energy.
            Span<(int Cost, int Original, ushort Uid)> ordered = stackalloc (int, int, ushort)[s.HandCount];
            for (int i = 0; i < ordered.Length; i++)
            {
                ref readonly var card = ref s.Cards[i];
                int cost = (card.Flags & HotCardFlags.CostsX) != 0 ? card.BaseEnergyCost :
                    HotCombatEngine.GetEffectiveEnergyCost(in s, in card, cold, rules);
                ordered[i] = (cost, i, card.CardUid);
            }
            ordered.Sort();
            foreach (var (_, _, uid) in ordered[..Math.Min(step.Count, ordered.Length)])
            {
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
                if (uid == sourceUid) continue;
                int index = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Hand, uid);
                if (index >= 0) HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, index);
            }
            return;
        }
        if (step.Effect == ChaosChoiceEffect.PlayRandomAttack)
        {
            Span<ushort> played = stackalloc ushort[Math.Min(HotLimits.MaxCards, step.Count)];
            Span<ushort> candidates = stackalloc ushort[HotLimits.MaxCards];
            for (int i = 0; i < step.Count && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
            {
                int start = HotPiles.ZoneStart(in s, step.Source), end = start + HotPiles.ZoneCount(in s, step.Source);
                int count = 0;
                for (int j = start; j < end; j++)
                {
                    ref readonly var card = ref s.Cards[j];
                    if (rules.Cards[card.CardDefId].Type == CardType.Attack && (card.LocalKeywordsMask & HotCardKeywordMask.Unplayable) == 0 &&
                        !played[..Math.Min(i, played.Length)].Contains(card.CardUid)) candidates[count++] = card.CardUid;
                }
                if (count == 0) break;
                if (i >= played.Length) throw new HotCapacityExceededException("AA random autoplay exceeds the hot card limit.");
                var stream = step.Source == HotPileKind.Hand ? HotRngStream.Shuffle : HotRngStream.CombatCardSelection;
                ushort uid = played[i] = candidates[HotRng.NextInt(ref s.Rng[(int)stream], count)];
                HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, HotCombatEngine.FindCardIndexByUid(in s, step.Source, uid));
            }
            return;
        }
        // The AA helper shuffles and plays one card to completion before examining the next.
        bool exhaust = step.Effect == ChaosChoiceEffect.PlayTopExhaust;
        for (int i = 0; i < step.Count && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
        {
            if (s.DrawCount == 0 && s.DiscardCount > 0) Shuffle(ref s, ref cold, rules, scratch);
            if (s.DrawCount == 0 || scratch.NeedsChoice) break;
            if (exhaust) s.Cards[s.DrawStart].Flags |= HotCardFlags.ExhaustOnNextPlay;
            HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, s.DrawStart, forceExhaust: exhaust);
        }
    }
}
