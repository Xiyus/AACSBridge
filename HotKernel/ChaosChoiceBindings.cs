using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

// The live executor creates this state for one card resolution, including one trigger payout.
// Its references are combat UIDs, so reordering piles cannot change the user's choice.
internal partial struct ChaosResolutionCards
{
    internal void RememberMoved(string? slot, ushort uid)
    {
        (Slots ??= [])[slot ?? "movedCard"] = LastMoved = uid;
    }

    internal void ExhaustedCard(ushort uid, HotCardDef def)
    {
        RecordExhaust(def.Type);
        (exhaustedCards ??= []).Add((uid, def.Type, def.CardId == HotCustomCardId.Sadness));
    }

    internal void FinishExhaust(ChaosChoiceStep step, int before)
    {
        if (step.Index < 0 || before == Exhausted && step.Operation?.Template is not ("F:ExhaustSadness" or "F:ExhaustShoot")) return;
        int sadness = 0;
        for (int i = before; i < Exhausted; i++) if (exhaustedCards![i].Sadness) sadness++;
        (exhaustedByOperation ??= [])[step.Index] = (step.Parent, sadness);
    }

    internal readonly int SadnessFromLastExhaust(int index, int parent, in CombatHotState s, HotRules rules)
    {
        int count = 0;
        if (exhaustedByOperation == null)
        {
            for (int i = 0; i < s.HandCount; i++) if (rules.Cards[s.Cards[i].CardDefId].CardId == HotCustomCardId.Sadness) count++;
            return count;
        }
        int latest = -1;
        foreach (var (key, entry) in exhaustedByOperation)
            if (key < index && key > latest && entry.Parent == parent) { latest = key; count = entry.Sadness; }
        return count;
    }

    internal void RecordDiscarded(ReadOnlySpan<ushort> selected)
    {
        Discarded += selected.Length;
        foreach (var uid in selected) (discardedCards ??= []).Add(uid);
    }

    internal void RememberTransformed(ReadOnlySpan<ushort> selected)
    {
        foreach (ushort uid in selected) (transformed ??= []).Add(uid);
    }

    internal readonly bool WasTransformed(ushort uid) => transformed?.Contains(uid) == true;

    internal readonly ushort[]? IterationCards(string kind) => kind switch
    {
        "C:forEach" or "C:forEachExhaustedCard" => exhaustedCards?.Select(c => c.Uid).ToArray(),
        "C:forEachExhaustedNonAttack" => exhaustedCards?.Where(c => c.Type != CardType.Attack).Select(c => c.Uid).ToArray(),
        "D:ForEachExhaustedStatus" => exhaustedCards?.Where(c => c.Type == CardType.Status).Select(c => c.Uid).ToArray(),
        "C:forEachDiscarded" => discardedCards?.ToArray(),
        _ => null
    };
}

internal static partial class ChaosChoices
{
    internal static bool CopiesSource(GeneratorOperation op) =>
        op.Template is "NCR:CreateCopyInDiscard" or "D:CreateZeroCostCopyInDiscard" or "F:TransformSadnessToCopy" ||
        op.Template == "N:Create" && op.RuntimeSpec is { Opcode:"create_copy", Variant:"this_card" };

    internal static void IncludeTriggeredSelectors(IReadOnlyList<GeneratorOperation> ops, List<int> body, List<int> immediate)
    {
        foreach (int marker in Enumerable.Range(0, ops.Count).Where(i => IsSelectorMarker(ops[i])))
        {
            string slot = $"card{ops[marker].Parameters["slotIndex"]}";
            if (!body.Any(i => ops[i].CardTargetSlot == slot)) continue;
            if (!body.Contains(marker)) body.Add(marker);
            if (!immediate.Any(i => ops[i].CardTargetSlot == slot)) immediate.Remove(marker);
        }
        body.Sort();
    }

    private static ChaosChoiceStep WithOperation(ChaosChoiceStep step, IReadOnlyList<GeneratorOperation> ops, int index)
    {
        var op = ops[index];
        int printed = PrintedAmount(op);
        int selection = op.CardTargetSlot != null && ChaosOperationExecutor.CardSelectorForSlot(ops, op.CardTargetSlot) != null
            ? ChaosOperationExecutor.SelectionCountForEffect(op, printed) : -1;
        return step with { Operation = op, Printed = printed, Index = index,
            Parent = op.Parameters.GetValueOrDefault("triggerIndex", -1), SlotCount = selection };
    }

    private static int PrintedAmount(GeneratorOperation op)
    {
        var values = op.RuntimeSpec!.Values;
        string? primary = OperationRuntimeSpecCompiler.UpgradeValueSlot(op);
        var value = (primary == null ? values.FirstOrDefault(v => v.Upgradable) : values.FirstOrDefault(v => v.Id == primary)) ??
            values.FirstOrDefault(v => v.Explicit);
        return value == null ? 0 : Math.Max(0, value.BaseValue + value.Offset);
    }

    private static int FindSelection(in CombatHotState s, HotPileKind pile, ushort uid, bool bound)
    {
        if (!bound) return HotCombatEngine.FindCardIndexByUid(in s, pile, uid);
        int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
        if (i < 0) throw new HotCapacityExceededException("AA selected a card that subsequently left the represented combat piles.");
        return i;
    }

    private static bool ResolveReferences(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source, int target, ushort eventUid, bool triggered, ref ChaosResolutionCards state)
    {
        var op = step.Operation;
        if (op == null) return false; // Native test/direct steps can already carry an explicit event UID.
        if (step.Effect == ChaosChoiceEffect.PlaySourceCard)
        {
            if (triggered && source.CardUid != 0 && HotCombatEngine.FindCardIndexByUidAnyPile(in s, source.CardUid) is >= 0 and var i)
                HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i);
            return true;
        }

        BindSelection(step, ref s, cold, rules, scratch, source.CardDefId, eventUid, ref state, out ushort single, out var many);
        if (scratch.NeedsChoice) return true;
        return ApplyReference(step, ref s, ref cold, rules, scratch, in source, target, eventUid, triggered, ref state, single, many);
    }

    internal static void BindSelection(ChaosChoiceStep step, ref CombatHotState s, HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, ushort sourceDef, ushort eventUid, ref ChaosResolutionCards state, out ushort single, out ushort[]? many)
    {
        single = 0;
        many = null;
        if (step.Operation is not { CardTargetSlot: { } slot } op) return;
        if (slot != "thisCard")
        {
            if (state.BindIteration && state.Iteration != 0) (state.Slots ??= [])[slot] = state.Iteration;
            if (state.Selections != null) state.Selections.TryGetValue(slot, out many);
            if (state.Slots != null) state.Slots.TryGetValue(slot, out single);
            if (many == null && single == 0)
            {
                if (ChaosOperationExecutor.SkipsCardSelectionAtZero(op,step.Printed))
                {
                    (state.Selections ??= [])[slot] = many = [];
                    return;
                }
                if (step.SlotCount >= 0)
                {
                    Span<ushort> choices = stackalloc ushort[s.HandCount];
                    var prompt = step with { Count = step.SlotCount, Source = HotPileKind.Hand,
                        Pick = op.Template == "I:ProxyAtomic_Guards" ? ChaosPick.Optional : ChaosPick.Exact };
                    int n = PickCards(prompt, ref s, cold, rules, scratch, sourceDef, choices);
                    if (scratch.NeedsChoice) return;
                    many = choices[..n].ToArray();
                    (state.Selections ??= [])[slot] = many;
                    if (n > 0) (state.Slots ??= [])[slot] = single = many[0];
                }
                else if (eventUid != 0) (state.Slots ??= [])[slot] = single = eventUid;
            }
        }
    }

    private static bool ApplyReference(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source, int target, ushort eventUid, bool triggered, ref ChaosResolutionCards state, ushort single, ushort[]? many)
    {
        var op = step.Operation!;
        string? slot = op.CardTargetSlot;
        ushort referenced = single != 0 ? single : state.LastMoved != 0 ? state.LastMoved : state.Iteration != 0 ? state.Iteration : eventUid;
        if (step.Effect is ChaosChoiceEffect.EventToHand or ChaosChoiceEffect.EventToDraw or ChaosChoiceEffect.EventPlay)
        {
            if (step.Effect == ChaosChoiceEffect.EventPlay)
                referenced = eventUid != 0 ? eventUid : state.Iteration != 0 ? state.Iteration : state.Slots?.Values.FirstOrDefault() ?? 0;
            return ExecuteExtended(step, ref s, ref cold, rules, scratch, in source, target, referenced, triggered);
        }
        if (op.Template == "N:Move" || step.Effect == ChaosChoiceEffect.Nightmare || slot == "thisCard") return false;
        bool takesReference = op.Template == "I:UpgradeThatCard" || op.Template == "N:Create" && step.Effect == ChaosChoiceEffect.CloneSelected ||
            step.Effect == ChaosChoiceEffect.ExhaustReferenced;
        if (slot == null && !takesReference) return false;
        if (takesReference) single = referenced;
        if (step.Effect == ChaosChoiceEffect.ExhaustReferenced && single == 0)
        {
            var fallback = step with { Effect = ChaosChoiceEffect.Exhaust, Count = step.Copies, Filter = ChaosFilter.Any, Operation = null };
            Run(fallback, ref s, ref cold, rules, scratch, in source, target, eventUid, triggered, ref state);
            return true;
        }
        if (step.Effect == ChaosChoiceEffect.ExhaustReferenced) step = step with { Effect = ChaosChoiceEffect.Exhaust };
        ReadOnlySpan<ushort> selected = single == 0 ? [] : [single];
        if (op.Template is "R:PutSelectedHandCardsOnDraw" or "R:PutSelectedHandCardOnDraw" or "CL:TransformSelectedHandCards" or "NCR:AddVoidToSelectedHandCard")
        {
            if (many != null) selected = many;
            if (step.Count == 0 && op.Template != "CL:TransformSelectedHandCards") return true;
        }
        if (op.Template is "I:ProxyAtomic_Begone" or "I:ProxyAtomic_Guards" || op.Template == "N:Exhaust" && op.RuntimeSpec!.Variant == "selected")
        {
            if (many == null)
            {
                if (op.Template != "N:Exhaust") return false;
                var fallback = step with { Count = Math.Max(1, step.Copies), Filter = ChaosFilter.Any, Operation = null };
                Run(fallback, ref s, ref cold, rules, scratch, in source, target, eventUid, triggered, ref state);
                return true;
            }
            selected = many;
            if (op.Template == "N:Exhaust") selected = selected[..Math.Min(selected.Length, Math.Max(1, step.Copies))];
        }
        ApplySelected(step, ref s, ref cold, rules, scratch, in source, selected, ref state, bound:true);
        return true;
    }

    private static void ApplyNightmare(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        int selected, int count)
    {
        if (count <= 0) return;
        ushort powerId = rules.GetPowerDefId(HotPowerId.NightmarePower);
        if (powerId == 0) throw new HotCapacityExceededException("AA delayed copies require the native Nightmare power.");
        ushort selectedUid = s.Cards[selected].CardUid;
        if (HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, 0, 0, powerId, count, isCardSource:true) == 0 || scratch.NeedsChoice) return;
        int i = s.PowerCount - 1;
        while (i >= 0 && (s.Powers[i].PowerDefId != powerId || s.Powers[i].OwnerSlot != 0)) i--;
        if (i < 0 || (s.Powers[i].Flags & HotPowerFlags.Instanced) == 0)
            throw new HotCapacityExceededException("AA could not attach its selected card to the applied Nightmare instance.");
        int live = HotCombatEngine.FindCardIndexByUidAnyPile(in s, selectedUid);
        if (live < 0) throw new HotCapacityExceededException("AA's Nightmare source left combat during power application.");
        HotCard template = s.Cards[CloneOriginal(in s, rules, live)];
        ushort uid = template.CardUid;
        template.CardUid = (template.Flags & HotCardFlags.HasCostOverflow) != 0 || HotColdSidecar.GetDecimalVarDelta(cold, uid) != 0
            ? s.NextCardUid++ : (ushort)0;
        HotColdSidecar.CloneDecimalVar(ref cold, uid, template.CardUid);
        template.DampenOrigUpg = template.AfflId = 0;
        template.AfflAmt = 0;
        template.ExtraReplayThisTurn = 0;
        template.Flags &= ~(HotCardFlags.ExhaustOnNextPlay | HotCardFlags.IsSlyThisTurn | HotCardFlags.SingleTurnRetain |
            HotCardFlags.HasDeckVersion | HotCardFlags.RemovedFromState | HotCardFlags.IsDupe | HotCardFlags.FetchPlayedThisTurn);
        if (((template.LocalKeywordsMask | template.KeywordsAddedOutsideMask) & ~template.KeywordsRemovedOutsideMask & HotCardKeywordMask.Sly) != 0)
            template.Flags |= HotCardFlags.IsSlyThisTurn;
        template.Flags |= HotCardFlags.IsClone;
        HotCombatEngine.ClearPerInstanceHistoryOnClone(ref template, rules);
        HotCombatEngine.CleanupDetachedCardTurnEndCosts(ref template, uid, ref cold);
        s.Powers[i].Aux0 = HotCombatEngine.AddDetachedCard(ref cold, in template);
        s.Powers[i].Aux1 = 1; // Native Nightmare has no second auxiliary field.
    }

    // NightmarePower.BeforeHandDraw generates every copy while its power is still active.
    // The native detached-card path removes the power first and omits per-UID decimal vars.
    private static bool ResolveNightmare(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, int powerIdx, int amount)
    {
        var p = s.Powers[powerIdx];
        if (p.Aux1 != 1) return true;
        if (cold?.DetachedCards == null || (uint)p.Aux0 >= cold.DetachedCards.Length)
            throw new HotCapacityExceededException("AA's Nightmare template is absent from this branch.");
        var detached = cold.DetachedCards[p.Aux0];
        for (int copy = 0; copy < amount && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); copy++)
        {
            var card = HotFoolTarot.CloneCardForTransform(ref s, ref cold, rules, in detached);
            HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in card, HotPileKind.Hand);
        }
        if (!scratch.NeedsChoice)
        {
            for (int i = 0; i < s.PowerCount; i++)
            {
                var candidate = s.Powers[i];
                if (candidate.PowerDefId != p.PowerDefId || candidate.Aux1 != 1 || candidate.Aux0 != p.Aux0) continue;
                HotCombatEngine.RemovePowerAt(ref s, i);
                s.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in s, rules);
                break;
            }
        }
        return false;
    }
}
