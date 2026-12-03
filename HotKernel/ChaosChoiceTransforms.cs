using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    private readonly record struct Replacement(HotPileKind Pile, int Offset, HotCard Card);

    private static void TransformSelected(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, ReadOnlySpan<ushort> selected, in HotCard source, bool bound, bool materializedSource)
    {
        if (selected.IsEmpty || HotCombatEngine.IsOverOrEnding(in s)) return;
        var batch = new Replacement[selected.Length];
        for (int k = 0; k < selected.Length; k++)
        {
            int i = FindSelection(in s, step.Source, selected[k], bound);
            if (i < 0) throw new HotCapacityExceededException("AA's transform selection left its source pile.");
            var pile = HotPiles.PileOfIndex(in s, i);
            ref readonly var old = ref s.Cards[i];
            var fresh = step.Effect switch
            {
                ChaosChoiceEffect.TransformToCopy => CloneSource(ref s, ref cold, rules, in source,
                    materializedSource && (source.CardUid == 0 || HotCombatEngine.FindCardIndexByUidAnyPile(in s, source.CardUid) < 0), scopeClone:true),
                ChaosChoiceEffect.TransformRandom => RandomReplacement(ref s, rules, old.CardDefId),
                _ => CreateDerivative(ref s, rules, step.Token),
            };
            batch[k] = new(pile, i - HotPiles.ZoneStart(in s, pile), fresh);
            HotColdSidecar.RemoveDecimalVar(ref cold, old.CardUid);
            HotPiles.RemoveCard(ref s, i);
        }
        // CardCmd.Transform sorts by the position observed at removal. Equal offsets occur when consecutive
        // originals are removed; the game and Array.Sort use the same comparer-based introsort.
        Array.Sort(batch, (a,b) => a.Pile == b.Pile ? a.Offset.CompareTo(b.Offset) :
            HotCombatEngine.VanillaPileSortRank(a.Pile).CompareTo(HotCombatEngine.VanillaPileSortRank(b.Pile)));
        foreach (var item in batch)
        {
            var card = item.Card;
            int i = HotPiles.AddCard(ref s, in card, item.Pile, Math.Min(item.Offset, HotPiles.ZoneCount(in s, item.Pile)));
            var def = rules.Cards[card.CardDefId];
            HotPiles.MaybeGainArrowSlotOnPileEnter(ref s, card.CardDefId, rules);
            s.HistoryCardsGenerated++;
            if (def.CardId == HotCustomCardId.Sadness) s.Counters[20]++;
            s.ActiveHookMask |= (ulong)def.HookMask;
            if ((s.ActiveHookMask & (ulong)HotHookMask.AfterCardEnteredCombat) != 0)
            {
                var args = new HotHookArgs { CardIdx = i, CardUid = card.CardUid, CardDefId = card.CardDefId };
                HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterCardEnteredCombat, ref args);
                if (scratch.NeedsChoice) return;
                i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, card.CardUid);
            }
            if (i >= 0) HotCombatEngine.ClearStaleHexedOnCardEnteredCombat(ref s, rules, i);
            HotCombatEngine.ApplyCardLevelAfterCardEnteredCombat(ref s, ref cold, rules, card.CardUid);
        }
        foreach (var item in batch)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
            var card = item.Card;
            int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, card.CardUid);
            if (i >= 0 && (s.ActiveHookMask & (ulong)HotHookMask.AfterCardGenerated) != 0)
            {
                var args = new HotHookArgs { CardIdx = i, CardUid = card.CardUid, CardDefId = card.CardDefId };
                HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterCardGenerated, ref args);
            }
            if (!scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s))
                HotCombatEngine.TriggerCardLevelAfterCardGenerated(ref s, ref cold, rules, card.CardDefId, true);
        }
    }

    private static HotCard RandomReplacement(ref CombatHotState s, HotRules rules, ushort source)
    {
        var original = rules.Cards[source];
        var pool = rules.GetUnlockedTransformPool(original);
        Span<ushort> valid = pool.Length <= 512 ? stackalloc ushort[pool.Length] : new ushort[pool.Length];
        int n = 0;
        foreach (ushort id in pool)
        {
            var option = rules.Cards[id];
            if (option.CanonicalDefId == original.CanonicalDefId || !option.CanBeGeneratedInCombat) continue;
            if (original.Rarity is not (CardRarity.Curse or CardRarity.Status) &&
                option.Rarity is not (CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare)) continue;
            valid[n++] = id;
        }
        if (n == 0) throw new HotCapacityExceededException($"AA's combat transform pool for {original.Entry} is empty.");
        var dest = rules.Cards[valid[HotRng.NextInt(ref s.Rng[(int)HotRngStream.CombatCardSelection], n)]];
        ChaosHotImport.CheckGeneratedDefinition(rules, dest);
        return HotCombatEngine.CreateFreshCard(ref s, dest, false);
    }
}
