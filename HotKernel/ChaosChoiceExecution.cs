using System.Runtime.CompilerServices;
using CombatSolver;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    // Search replays a player's multi-card prompt one UID at a time. During materialization
    // the solver needs the original screen's effect and selection limit to build one plan.
    private sealed class PendingPrompt
    {
        internal ushort Source, Group;
        internal int Cursor, Max;
        internal HotChoiceKind Kind;
        internal PlanChoiceEffect Effect;
    }

    private static readonly ConditionalWeakTable<HotExecScratch, PendingPrompt> Prompts = new();

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotPlanMaterializer), "ResolvePromptMetadata"),
            postfix: new HarmonyMethod(typeof(ChaosChoices), nameof(StampPrompt)));
        InstallExtended(harmony);
    }

    private static void StampPrompt(HotExecScratch probeScratch, HotChoiceKind pendingKind, ushort sourceCardDefId,
        ref HotPlanMaterializer.ChoicePromptMeta __result)
    {
        if (probeScratch.NeedsChoice && Prompts.TryGetValue(probeScratch, out var prompt)
            && prompt.Source == sourceCardDefId && prompt.Kind == pendingKind
            && prompt.Group == probeScratch.PendingChoiceGroupSeq && prompt.Cursor == probeScratch.ChoiceCursor)
            __result = __result with { Effect = prompt.Effect, MaxSelect = prompt.Max };
    }

    internal static void Execute(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, int playOffsetInPlay, int targetEnemySlot)
    {
        ChaosResolutionCards resolved = default;
        Execute(step, ref s, ref cold, rules, scratch, playOffsetInPlay, targetEnemySlot, ref resolved);
    }

    internal static void Execute(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, int playOffsetInPlay, int targetEnemySlot, ref ChaosResolutionCards resolved)
    {
        var source = (uint)playOffsetInPlay < s.PlayCount ? s.Cards[s.PlayStart + playOffsetInPlay] : default;
        RunRecorded(step, ref s, ref cold, rules, scratch, in source, targetEnemySlot, 0, false, ref resolved);
    }

    internal static void ExecuteTriggered(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard source, int targetEnemySlot, ushort eventCardUid = 0)
    {
        ChaosResolutionCards resolved = default;
        ExecuteTriggered(step, ref s, ref cold, rules, scratch, in source, targetEnemySlot, eventCardUid, ref resolved);
    }

    internal static void ExecuteTriggered(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard source, int targetEnemySlot, ushort eventCardUid, ref ChaosResolutionCards resolved)
        => RunRecorded(step, ref s, ref cold, rules, scratch, in source, targetEnemySlot, eventCardUid, true, ref resolved);

    internal static void ExecuteFromSource(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard source, int targetEnemySlot, ref ChaosResolutionCards resolved)
        => RunRecorded(step, ref s, ref cold, rules, scratch, in source, targetEnemySlot, 0, false, ref resolved);

    private static void RunRecorded(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source, int target, ushort eventUid, bool triggered, ref ChaosResolutionCards resolved)
    {
        int before = resolved.Exhausted;
        Run(step, ref s, ref cold, rules, scratch, in source, target, eventUid, triggered, ref resolved);
        resolved.FinishExhaust(step, before);
    }

    private static void Run(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard played, int targetEnemySlot, ushort eventCardUid, bool triggered, ref ChaosResolutionCards resolved)
    {
        if (step.Effect == ChaosChoiceEffect.None || scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
        if (ResolveReferences(step, ref s, ref cold, rules, scratch, in played, targetEnemySlot, eventCardUid, triggered, ref resolved)) return;
        if (ExecuteExtended(step, ref s, ref cold, rules, scratch, in played, targetEnemySlot, eventCardUid, triggered)) return;
        if (step.Effect == ChaosChoiceEffect.Generate)
        {
            if (step.Random.Pool != ChaosRandomPool.None) ChaosRandomGeneration.Generate(step, ref s, ref cold, rules, scratch, in played);
            else Generate(step, ref s, ref cold, rules, scratch, in played);
            return;
        }
        if (step.Effect is ChaosChoiceEffect.CloneSelf or ChaosChoiceEffect.CloneSelfFree)
        {
            AddClones(ref s, ref cold, rules, scratch, in played, step.Count, HotPileKind.Discard,
                step.Effect == ChaosChoiceEffect.CloneSelfFree, resolved.MaterializedSource);
            return;
        }
        if (step.Effect == ChaosChoiceEffect.LookChooseDiscard)
        {
            LookChooseDiscard(step, ref s, ref cold, rules, scratch, played.CardDefId);
            return;
        }
        if (step.Effect is ChaosChoiceEffect.PlayTop or ChaosChoiceEffect.PlayTopSequential or ChaosChoiceEffect.PlayTopExhaust or
            ChaosChoiceEffect.PlayRandomAttack or ChaosChoiceEffect.PlayCheapest or ChaosChoiceEffect.PlayExhausted)
        {
            AutoPlay(step, ref s, ref cold, rules, scratch, targetEnemySlot, played.CardUid);
            return;
        }
        if (step.Effect is ChaosChoiceEffect.FreeHand or ChaosChoiceEffect.ReduceAttackCost)
        {
            for (int i = 0; i < s.HandCount; i++)
            {
                ref var card = ref s.Cards[i];
                if ((card.Flags & HotCardFlags.CostsX) != 0) continue;
                if (step.Effect == ChaosChoiceEffect.FreeHand) HotCombatEngine.SetCardToFreeThisTurn(ref card, ref cold);
                else if (rules.Cards[card.CardDefId].Type == CardType.Attack)
                    HotCombatEngine.CostAddUntilPlayed(ref card, ref cold, -step.Count);
            }
            return;
        }
        if (step.Effect is ChaosChoiceEffect.ExhaustStatuses or ChaosChoiceEffect.ExhaustShoot)
        {
            // AA snapshots PlayerCombatState.AllPiles in hand/draw/discard/exhaust/play order.
            Span<ushort> targets = stackalloc ushort[s.TotalCardCount];
            int length = 0;
            for (int i = 0; i < s.TotalCardCount; i++)
            {
                if (i >= s.ExhaustStart && i < s.PlayStart) continue;
                var def = rules.Cards[s.Cards[i].CardDefId];
                if (step.Effect == ChaosChoiceEffect.ExhaustStatuses ? def.Type == CardType.Status : def.IsShootTag)
                    targets[length++] = s.Cards[i].CardUid;
            }
            foreach (ushort uid in targets[..length])
            {
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
                int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
                if (i >= 0 && (i < s.ExhaustStart || i >= s.PlayStart))
                {
                    var definition = rules.Cards[s.Cards[i].CardDefId];
                    HotCombatEngine.ExhaustCard(ref s, ref cold, rules, scratch, i);
                    if (step.Effect == ChaosChoiceEffect.ExhaustStatuses || HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Exhaust, uid) >= 0)
                        resolved.ExhaustedCard(uid, definition);
                }
            }
            return;
        }
        if (step.Effect >= ChaosChoiceEffect.Channel)
        {
            ExecuteOrb(step, ref s, ref cold, rules, scratch, targetEnemySlot);
            return;
        }
        int handSpace = Math.Max(0, (s.MaxHandSize > 0 ? s.MaxHandSize : 10) - s.HandCount);
        if (step.Effect == ChaosChoiceEffect.DrawToFull)
        {
            HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, handSpace, fromHandDraw: false);
            return;
        }

        Span<ushort> selected = stackalloc ushort[HotPiles.ZoneCount(in s, step.Source)];
        if (step.Effect == ChaosChoiceEffect.Nightmare) step = step with { Filter = ChaosFilter.Any };
        int count = PickCards(step, ref s, cold, rules, scratch, played.CardDefId, selected);
        if (scratch.NeedsChoice) return;
        ApplySelected(step, ref s, ref cold, rules, scratch, in played, selected[..count], ref resolved);
    }

    private static int PickCards(ChaosChoiceStep step, ref CombatHotState s, HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, ushort source, Span<ushort> selected)
    {
        int pileStart = HotPiles.ZoneStart(in s, step.Source);
        int pileCount = HotPiles.ZoneCount(in s, step.Source);
        Span<ushort> candidates = stackalloc ushort[pileCount];
        int eligible = 0;
        for (int i = pileStart; i < pileStart + pileCount; i++)
            if (Matches(step.Filter, in s, in s.Cards[i], rules)) candidates[eligible++] = s.Cards[i].CardUid;
        candidates = candidates[..eligible];
        int max = step.Pick == ChaosPick.All ? eligible : Math.Min(step.Count, eligible);
        if (step.Effect == ChaosChoiceEffect.ToHandIfSpace) max = Math.Min(max, Math.Max(0, (s.MaxHandSize > 0 ? s.MaxHandSize : 10) - s.HandCount));
        // AA's TakeRandom shuffles even an empty filtered pile or a zero-card request.
        if (step.Pick == ChaosPick.Shuffled)
            HotRng.UnstableShuffle(candidates, ref s.Rng[(int)HotRngStream.CombatCardSelection]);
        if (max == 0) return 0;

        selected = selected[..max];
        int count = max;
        if (step.Pick == ChaosPick.Random)
        {
            for (int i = 0; i < max; i++)
            {
                int j = HotRng.NextInt(ref s.Rng[(int)HotRngStream.CombatCardSelection], candidates.Length);
                selected[i] = candidates[j];
                candidates[(j + 1)..].CopyTo(candidates[j..]);
                candidates = candidates[..^1];
            }
        }
        else if (step.Pick is ChaosPick.All or ChaosPick.First or ChaosPick.Shuffled ||
            (step.Pick == ChaosPick.Exact && max == eligible &&
                (eligible == 1 || step.Source != HotPileKind.Draw || scratch.VakuuAutoSelectRules == null)))
            candidates[..max].CopyTo(selected);
        else
        {
            count = RequestSelection(step, ref s, cold, scratch, source, candidates, selected);
        }
        return count;
    }

    private static void ApplySelected(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard played, ReadOnlySpan<ushort> selected, ref ChaosResolutionCards resolved, bool bound = false)
    {
        if (step.Effect is ChaosChoiceEffect.TransformRandom or ChaosChoiceEffect.TransformToCopy ||
            step.Effect == ChaosChoiceEffect.Transform && (step.Token.Enchantment != null || step.Token.Ancient))
        {
            TransformSelected(step, ref s, ref cold, rules, scratch, selected, in played, bound, resolved.MaterializedSource);
            resolved.RememberTransformed(selected);
            return;
        }
        if (step.Effect == ChaosChoiceEffect.Transform)
        {
            if (selected.IsEmpty) return;
            Span<int> indices = stackalloc int[selected.Length];
            for (int i = 0; i < selected.Length; i++) indices[i] = FindSelection(in s, step.Source, selected[i], bound);
            HotCombatEngine.TransformCardsBatch(ref s, ref cold, rules, scratch, indices, TokenDef(rules, step.Token.Card), step.Token.Upgraded);
            resolved.RememberTransformed(selected);
            return;
        }
        if (step.Effect is ChaosChoiceEffect.Discard or ChaosChoiceEffect.DiscardAndRedraw)
        {
            // AA completes the discard command (including Sly auto-plays) before its separate draw.
            HotCombatEngine.DiscardCardsAndDraw(ref s, ref cold, rules, scratch, selected, 0);
            resolved.RecordDiscarded(selected);
            if (step.Effect == ChaosChoiceEffect.DiscardAndRedraw && !scratch.NeedsChoice)
                HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, selected.Length, fromHandDraw: false);
            return;
        }
        foreach (ushort uid in selected)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
            // CardPileCmd.Add returns an unsuccessful result for an original marked removed by CardCmd.Transform.
            if (bound && resolved.WasTransformed(uid) && step.Effect is ChaosChoiceEffect.ToDrawTop or ChaosChoiceEffect.ToDiscard
                or ChaosChoiceEffect.ToHand or ChaosChoiceEffect.ToHandIfSpace or ChaosChoiceEffect.ToHandTop) continue;
            int index = FindSelection(in s, step.Source, uid, bound);
            if (index < 0 && step.Effect == ChaosChoiceEffect.Exhaust && step.Source == HotPileKind.Hand)
            {
                index = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
                if (step.Filter == ChaosFilter.Sadness && index >= s.ExhaustStart && index < s.PlayStart) continue;
            }
            if (index < 0) continue;
            switch (step.Effect)
            {
                case ChaosChoiceEffect.Exhaust:
                    var exhaustedDef = rules.Cards[s.Cards[index].CardDefId];
                    if (step.ReadAttackDamage) resolved.LastExhaustedAttackDamage = CurrentDamage(ref s, ref cold, rules, scratch, index);
                    if (index >= s.PlayStart) MarkMoved(uid);
                    HotCombatEngine.ExhaustCard(ref s, ref cold, rules, scratch, index);
                    if (step.RecordExhaust && (step.Filter != ChaosFilter.Sadness || HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Exhaust, uid) >= 0))
                        resolved.ExhaustedCard(uid, exhaustedDef);
                    break;
                case ChaosChoiceEffect.Upgrade:
                    HotCombatEngine.UpgradeCard(ref s, rules, index, ref cold);
                    break;
                case ChaosChoiceEffect.Transfigure:
                    ref var transfigured = ref s.Cards[index];
                    if ((transfigured.Flags & HotCardFlags.CostsX) == 0 && transfigured.BaseEnergyCost >= 0)
                        HotCombatEngine.CostAddThisCombat(ref transfigured, ref cold, step.Copies);
                    transfigured.BaseReplayCount = checked((byte)(transfigured.BaseReplayCount + 1));
                    break;
                case ChaosChoiceEffect.CloneSelected:
                    AddClones(ref s, ref cold, rules, scratch, in s.Cards[index], step.Copies,
                        step.Operation?.RuntimeSpec?.DestinationZone == "discard" ? HotPileKind.Discard : HotPileKind.Hand, false);
                    break;
                case ChaosChoiceEffect.Nightmare:
                    ApplyNightmare(ref s, ref cold, rules, scratch, index, step.Copies);
                    break;
                case ChaosChoiceEffect.PlaySelected:
                    for (int i = 0; i < step.Copies && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
                    {
                        int position = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
                        if (position < 0) throw new HotCapacityExceededException("AA's repeated skill is no longer represented in a combat pile.");
                        HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, position);
                    }
                    break;
                case ChaosChoiceEffect.ToDrawTop:
                    if (index >= s.PlayStart) MarkMoved(uid);
                    HotPiles.MoveCard(ref s, index, HotPileKind.Draw, 0);
                    break;
                case ChaosChoiceEffect.ToDiscard:
                    HotPiles.MoveCard(ref s, index, HotPileKind.Discard, s.DiscardCount);
                    break;
                case ChaosChoiceEffect.ToHand:
                case ChaosChoiceEffect.ToHandIfSpace:
                    HotCombatEngine.MoveCardToHandOrDiscard(ref s, index);
                    if (step.Operation?.Template == "N:Move" && step.Operation.RuntimeSpec?.Variant == "random" &&
                        HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Hand, uid) >= 0)
                        resolved.RememberMoved(step.Operation.CardTargetSlot, uid);
                    break;
                case ChaosChoiceEffect.ToHandTop:
                    HotCombatEngine.MoveCardToHandOrDiscardTop(ref s, index);
                    break;
                case ChaosChoiceEffect.Retain:
                    if (!HotCombatEngine.HasEffectiveRetainKeyword(in s, in s.Cards[index], rules))
                        HotCombatEngine.ApplyCardKeywordOutsideUpgrade(ref s.Cards[index], HotCardKeywordMask.Retain);
                    break;
                case ChaosChoiceEffect.SlyThisTurn:
                    s.Cards[index].Flags |= HotCardFlags.IsSlyThisTurn;
                    break;
                case ChaosChoiceEffect.Ethereal:
                    if ((s.Cards[index].LocalKeywordsMask & HotCardKeywordMask.Ethereal) == 0)
                        HotCombatEngine.ApplyCardKeywordOutsideUpgrade(ref s.Cards[index], HotCardKeywordMask.Ethereal);
                    break;
            }
        }
    }

    private static void Shuffle(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch)
    {
        HotPiles.ShuffleDiscardIntoDraw(ref s, rules, scratch, cold);
        if ((s.ActiveHookMask & (ulong)HotHookMask.AfterShuffle) != 0)
        {
            HotHookArgs args = new() { ActorSlot = 0 };
            HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterShuffle, ref args);
        }
    }

    private static void LookChooseDiscard(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, ushort source)
    {
        if (step.Count <= 0) return;
        if (s.DrawCount < step.Count && s.DiscardCount > 0)
        {
            Span<ushort> original = stackalloc ushort[s.DrawCount];
            for (int i = 0; i < original.Length; i++) original[i] = s.Cards[s.DrawStart + i].CardUid;
            Shuffle(ref s, ref cold, rules, scratch);
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
            for (int i = original.Length - 1; i >= 0; i--)
            {
                int idx = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Draw, original[i]);
                if (idx >= 0) HotPiles.MoveCard(ref s, idx, HotPileKind.Draw, 0);
            }
        }
        int length = Math.Min(step.Count, (int)s.DrawCount);
        if (length == 0) return;
        Span<ushort> revealed = stackalloc ushort[length];
        for (int i = 0; i < length; i++) revealed[i] = s.Cards[s.DrawStart + i].CardUid;
        ushort picked = revealed[0];
        if (length > 1)
        {
            Span<ushort> candidates = stackalloc ushort[length];
            revealed.CopyTo(candidates);
            Span<ushort> choice = stackalloc ushort[1];
            RequestSelection(step, ref s, cold, scratch, source, candidates, choice);
            if (scratch.NeedsChoice) return;
            picked = choice[0];
        }
        int index = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Draw, picked);
        if (index >= 0) HotCombatEngine.MoveCardToHandOrDiscard(ref s, index);
        int discard = 0;
        foreach (ushort uid in revealed)
            if (uid != picked && HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Draw, uid) >= 0) revealed[discard++] = uid;
        HotCombatEngine.DiscardCardsAndDraw(ref s, ref cold, rules, scratch, revealed[..discard], 0);
    }

    private static bool Matches(ChaosFilter filter, in CombatHotState s, in HotCard card, HotRules rules)
    {
        var def = rules.Cards[card.CardDefId];
        return filter switch
        {
            ChaosFilter.Attack => def.Type == CardType.Attack,
            ChaosFilter.NonAttack => def.Type != CardType.Attack,
            ChaosFilter.Status => def.Type == CardType.Status,
            ChaosFilter.Skill => def.Type == CardType.Skill,
            ChaosFilter.PlayableSkill => def.Type == CardType.Skill && (card.LocalKeywordsMask & HotCardKeywordMask.Unplayable) == 0,
            ChaosFilter.SkillWithoutSly => def.Type == CardType.Skill && (card.Flags & HotCardFlags.IsSlyThisTurn) == 0,
            ChaosFilter.Colorless => def.IsVisualColorless,
            ChaosFilter.Upgradable => card.UpgradeLevel < def.MaxUpgradeLevel,
            ChaosFilter.Shoot => def.IsShootTag,
            ChaosFilter.Sadness => def.CardId == HotCustomCardId.Sadness,
            ChaosFilter.WithoutRetain => !HotCombatEngine.HasEffectiveRetainKeyword(in s, in card, rules),
            ChaosFilter.WithoutEthereal => (card.LocalKeywordsMask & HotCardKeywordMask.Ethereal) == 0,
            _ => true
        };
    }

    private static int RequestSelection(ChaosChoiceStep step, ref CombatHotState s, HotColdSidecar? cold,
        HotExecScratch scratch, ushort source, Span<ushort> candidates, Span<ushort> selected)
    {
        var kind = step.Source switch
        {
            HotPileKind.Hand => HotChoiceKind.HandCard, HotPileKind.Draw => HotChoiceKind.DrawPile,
            HotPileKind.Discard => HotChoiceKind.DiscardPile, _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
        var intent = step.Effect switch
        {
            ChaosChoiceEffect.Discard => HotChoiceIntent.Discard,
            ChaosChoiceEffect.Exhaust => HotChoiceIntent.Exhaust,
            ChaosChoiceEffect.Upgrade => HotChoiceIntent.Upgrade,
            ChaosChoiceEffect.Transform or ChaosChoiceEffect.TransformRandom => HotChoiceIntent.Transform,
            ChaosChoiceEffect.CloneSelected or ChaosChoiceEffect.Nightmare => HotChoiceIntent.Copy,
            ChaosChoiceEffect.PlaySelected => HotChoiceIntent.AutoPlay,
            ChaosChoiceEffect.ToDrawTop => HotChoiceIntent.PutOnDrawTop,
            ChaosChoiceEffect.Ethereal => HotChoiceIntent.MakeEthereal,
            ChaosChoiceEffect.Retain => HotChoiceIntent.Retain,
            ChaosChoiceEffect.SlyThisTurn => HotChoiceIntent.MakeSly,
            ChaosChoiceEffect.ToHand or ChaosChoiceEffect.ToHandIfSpace => HotChoiceIntent.ToHand,
            _ => HotChoiceIntent.Unknown
        };
        bool optional = step.Pick == ChaosPick.Optional;
        if (scratch.VakuuAutoSelectRules is null && scratch.ChoiceCursor + selected.Length > scratch.Choices.Length)
            throw new HotCapacityExceededException("AA selection exceeds the solver's replay capacity.");
        if (selected.Length > 1)
            scratch.BeginChoiceGroup(HotChoiceGroupFlags.MultiPick | (optional ? HotChoiceGroupFlags.Optional : 0));
        int count = 0;
        while (count < selected.Length)
        {
            if (!HotCombatEngine.RequestChoiceFiltered(ref s, scratch, kind, source, optional ? (byte)0 : (byte)1,
                    1, candidates, out var choice, cold, intent))
            {
                var prompt = Prompts.GetOrCreateValue(scratch);
                prompt.Source = source;
                prompt.Group = scratch.PendingChoiceGroupSeq;
                prompt.Cursor = scratch.ChoiceCursor;
                prompt.Kind = kind;
                prompt.Max = selected.Length;
                prompt.Effect = step.Effect switch
                {
                    ChaosChoiceEffect.Discard => PlanChoiceEffect.Discard,
                    ChaosChoiceEffect.Exhaust => PlanChoiceEffect.Exhaust,
                    ChaosChoiceEffect.Upgrade => PlanChoiceEffect.Upgrade,
                    ChaosChoiceEffect.Transform => PlanChoiceEffect.Transform,
                    ChaosChoiceEffect.TransformRandom => PlanChoiceEffect.Transform,
                    ChaosChoiceEffect.Transfigure => PlanChoiceEffect.Modify,
                    ChaosChoiceEffect.CloneSelected => PlanChoiceEffect.Duplicate,
                    ChaosChoiceEffect.Nightmare => PlanChoiceEffect.Nightmare,
                    ChaosChoiceEffect.PlaySelected => PlanChoiceEffect.AutoPlayRepeated,
                    ChaosChoiceEffect.ToDrawTop => PlanChoiceEffect.MoveToDrawTop,
                    ChaosChoiceEffect.Ethereal => PlanChoiceEffect.ApplyEthereal,
                    ChaosChoiceEffect.Retain => PlanChoiceEffect.ApplyRetain,
                    ChaosChoiceEffect.SlyThisTurn => PlanChoiceEffect.ApplySly,
                    _ => PlanChoiceEffect.MoveToHand
                };
                return count;
            }
            if (optional && choice.Kind == HotChoiceKind.None) break;
            int pick = candidates.IndexOf(choice.CardUidOrIndex);
            if (choice.Kind != kind || pick < 0)
                throw new HotCapacityExceededException("AA selection does not match the available instances.");
            selected[count++] = candidates[pick];
            candidates[(pick + 1)..].CopyTo(candidates[pick..]);
            candidates = candidates[..^1];
        }
        if (selected.Length > 1) scratch.EndChoiceGroup();
        return count;
    }

    private static void ExecuteOrb(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, int targetEnemySlot)
    {
        switch (step.Effect)
        {
            case ChaosChoiceEffect.Channel:
                for (int i = 0; i < step.Count && !scratch.NeedsChoice; i++)
                {
                    // OrbModel.GetRandomOrb samples Lightning, Frost, Dark, Plasma, Glass in this order.
                    var orb = step.Orb != HotOrbId.None ? step.Orb :
                        (HotOrbId)(1 + HotRng.NextInt(ref s.Rng[(int)HotRngStream.CombatOrbGeneration], 5));
                    HotCombatEngine.ChannelOrb(ref s, ref cold, rules, scratch, orb);
                }
                break;
            case ChaosChoiceEffect.EvokeFirst:
            case ChaosChoiceEffect.EvokeLast:
            case ChaosChoiceEffect.EvokeAll:
                int initial = step.Effect == ChaosChoiceEffect.EvokeAll ? s.OrbCount : 1;
                for (int i = 0; i < initial && s.OrbCount > 0 && !scratch.NeedsChoice; i++)
                    for (int j = 0; j < step.Count && !scratch.NeedsChoice; j++)
                        HotCombatEngine.EvokeOrb(ref s, ref cold, rules, scratch,
                            step.Effect == ChaosChoiceEffect.EvokeLast ? s.OrbCount - 1 : 0, 1, j + 1 == step.Count);
                break;
            case ChaosChoiceEffect.PassiveFirst:
                for (int i = 0; i < step.Count && s.OrbCount > 0 && !scratch.NeedsChoice; i++)
                    HotCombatEngine.TriggerOrbPassive(ref s, ref cold, rules, scratch, 0, applyTriggerCountMods: false);
                break;
            case ChaosChoiceEffect.PassiveMatching:
            case ChaosChoiceEffect.PassiveLightningAtTarget:
                if (step.Effect == ChaosChoiceEffect.PassiveLightningAtTarget && !HotCombatEngine.IsValidEnemyTarget(in s, targetEnemySlot)) break;
                for (int repeat = 0; repeat < step.Count && !scratch.NeedsChoice; repeat++)
                    for (int i = 0; i < s.OrbCount && !scratch.NeedsChoice; i++)
                        if (HotCombatEngine.GetOrbId(rules, s.Orbs[i].OrbTypeId) == step.Orb)
                            HotCombatEngine.TriggerOrbPassive(ref s, ref cold, rules, scratch, i,
                                step.Effect == ChaosChoiceEffect.PassiveLightningAtTarget ? targetEnemySlot : -1, applyTriggerCountMods: false);
                break;
            case ChaosChoiceEffect.AddSlots:
                HotCombatEngine.AddOrbSlots(ref s, step.Count);
                break;
            case ChaosChoiceEffect.RemoveSlots:
                HotCombatEngine.RemoveOrbSlots(ref s, step.Count);
                break;
            case ChaosChoiceEffect.DrawPerOrbType:
                HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, HotCombatEngine.CountDistinctOrbTypes(in s), fromHandDraw: false);
                break;
        }
    }
}
