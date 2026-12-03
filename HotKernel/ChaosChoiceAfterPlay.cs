using CombatSolver.HotKernel;
using ChaosCardGenerator;
using HarmonyLib;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    private sealed class ResultFrame
    {
        internal ushort Uid;
        internal ResultFrame? Outer;
        internal bool Last;
        internal bool Moved;
        internal HotPileKind? Destination;
        internal HotCard? Sadness;
        internal bool AfterExhaust;
    }

    [ThreadStatic] private static ResultFrame? frame;
    [ThreadStatic] private static ResultFrame? available;
    private static readonly ConditionalWeakTable<HotCardDef, object> returnsSadness = new();
    private static readonly object handResult = new();

    internal static void CaptureBaseResult(HotCardDef def, GeneratedCard card)
    {
        if (card.Operations.Any(op => op.Template == "F:TransformThisToSadness"))
            returnsSadness.AddOrUpdate(def, handResult);
    }

    private static void InstallResultMoves(Harmony harmony)
    {
        var resolve = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.ResolveMovedCardInPlay));
        harmony.Patch(resolve, prefix: new(typeof(ChaosChoices), nameof(BeginResult)),
            transpiler: new(typeof(ChaosChoices), nameof(RouteResult)), finalizer: new(typeof(ChaosChoices), nameof(EndResult)));
        var exhausted = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.FireAfterCardExhausted));
        harmony.Patch(exhausted, prefix: new(typeof(ChaosChoices), nameof(BeginExhaustMove)),
            postfix: new(typeof(ChaosChoices), nameof(FinishExhaustMove)));
    }

    private static void BeginResult(ref CombatHotState s, int playOffsetInPlay, out ResultFrame? __state)
    {
        __state = frame;
        var next = available ?? new ResultFrame();
        available = next.Outer;
        next.Uid = HotCombatEngine.EnsureCardUid(ref s, s.PlayStart + playOffsetInPlay);
        next.Outer = frame;
        frame = next;
    }

    private static void EndResult(ResultFrame? __state)
    {
        if (frame is { } finished && !ReferenceEquals(frame, __state))
        {
            finished.Last = finished.AfterExhaust = finished.Moved = false;
            finished.Destination = null;
            finished.Sadness = null;
            finished.Outer = available;
            available = finished;
        }
        frame = __state;
    }

    private static IEnumerable<CodeInstruction> RouteResult(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var resultField = AccessTools.Field(typeof(HotHookArgs), nameof(HotHookArgs.ResultPile));
        var countField = AccessTools.Field(typeof(HotHookArgs), nameof(HotHookArgs.PlayCount));
        var indexField = AccessTools.Field(typeof(HotExecScratch), nameof(HotExecScratch.CurrentPlayIndex));
        var mourning = AccessTools.DeclaredMethod(typeof(HotFoolTarot), nameof(HotFoolTarot.TransformMourningBlowAfterPlay));
        var lookup = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.FindCardIndexByUid));
        var play = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.ExecuteCardEffects));
        var enchant = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.ExecuteEnchantmentOnPlay));
        var expire = AccessTools.DeclaredMethod(typeof(HotCostModifiers), nameof(HotCostModifiers.ExpireAfterPlay));
        int readResult = code.FindIndex(x => x.LoadsField(resultField));
        int readCount = code.FindIndex(x => x.LoadsField(countField));
        int writeIndex = code.FindIndex(x => x.StoresField(indexField));
        int stockTransform = code.FindIndex(x => x.Calls(mourning));
        if (readResult < 0 || readCount < 0 || writeIndex < 0 || stockTransform < 0)
            throw new InvalidOperationException("The hot solver's replay/result hooks changed.");
        int resultSlot = code[readResult + 1].LocalIndex();
        int countSlot = code[readCount + 2].LocalIndex();
        int finalFind = code.FindIndex(stockTransform + 1, x => x.Calls(lookup));
        if (finalFind < 0) throw new InvalidOperationException("The hot solver's card-result lookup changed.");
        for (int i = 0; i < code.Count; i++)
        {
            var instruction = code[i];
            if (instruction.Calls(play)) instruction.operand = AccessTools.DeclaredMethod(typeof(ChaosChoices), nameof(PlaySource));
            if (instruction.Calls(enchant)) instruction.operand = AccessTools.DeclaredMethod(typeof(ChaosChoices), nameof(EnchantSource));
            if (instruction.Calls(expire)) instruction.operand = AccessTools.DeclaredMethod(typeof(ChaosChoices), nameof(ExpirePlayed));
            if (i < readResult && instruction.IsStloc() && instruction.LocalIndex() == resultSlot)
            {
                yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(instruction);
                yield return CodeInstruction.LoadArgument(2);
                yield return CodeInstruction.LoadArgument(4);
                yield return CodeInstruction.Call(typeof(ChaosChoices), nameof(BaseResult));
            }
            yield return instruction;
            if (i == writeIndex)
            {
                yield return CodeInstruction.LoadLocal(countSlot);
                yield return CodeInstruction.LoadArgument(3);
                yield return CodeInstruction.Call(typeof(ChaosChoices), nameof(SetReplay));
            }
            if (i == finalFind)
            {
                for (int arg = 0; arg < 4; arg++) yield return CodeInstruction.LoadArgument(arg);
                yield return CodeInstruction.LoadLocal(resultSlot, useAddress: true);
                yield return CodeInstruction.Call(typeof(ChaosChoices), nameof(ApplyResult));
            }
        }
    }

    private static byte BaseResult(byte pile, ref CombatHotState s, HotRules rules, int offset)
    {
        if (pile != 2) return pile;
        ref readonly var card = ref s.Cards[s.PlayStart + offset];
        var def = rules.Cards[card.CardDefId];
        return returnsSadness.TryGetValue(rules.Cards[def.CanonicalDefId], out _) ? (byte)0 : pile;
    }

    private static void SetReplay(int count, HotExecScratch scratch)
    {
        if (frame != null) frame.Last = scratch.CurrentPlayIndex + 1 == count;
    }

    private static ResultFrame? ForSource(ushort uid)
    {
        for (var found = frame; found != null; found = found.Outer)
            if (found.Uid == uid) return found;
        return null;
    }

    private static void MarkMoved(ushort uid)
    {
        if (ForSource(uid) is { } playing) playing.Moved = true;
    }

    private static int PlayedOffset(in CombatHotState s, int offset)
    {
        if (frame is not { Moved: true } playing) return offset;
        int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, playing.Uid);
        if (i < 0) throw new HotCapacityExceededException("AA's replayed source card left combat.");
        return i - s.PlayStart;
    }

    private static void PlaySource(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        int offset, int target, int energy)
        => HotCombatEngine.ExecuteCardEffects(ref s, ref cold, rules, scratch, PlayedOffset(in s, offset), target, energy);

    private static void EnchantSource(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        int offset, int target)
        => HotCombatEngine.ExecuteEnchantmentOnPlay(ref s, ref cold, rules, scratch, PlayedOffset(in s, offset), target);

    private static void ExpirePlayed(ref HotCard card, ref HotColdSidecar? cold)
    {
        if (frame?.Sadness?.CardUid != card.CardUid) HotCostModifiers.ExpireAfterPlay(ref card, ref cold);
    }

    internal static void MoveSourceAfterPlayOrNow(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source, HotPileKind destination, bool triggered)
    {
        int index = HotCombatEngine.FindCardIndexByUidAnyPile(in s, source.CardUid);
        if (index < 0) return;
        if (index >= s.PlayStart)
        {
            var pending = ForSource(source.CardUid) ?? throw new HotCapacityExceededException("AA's pending card move has no active play.");
            pending.Destination = destination;
        }
        else if (triggered)
        {
            if (destination == HotPileKind.Hand) HotCombatEngine.MoveCardToHandOrDiscardTop(ref s, index);
            else HotPiles.MoveCard(ref s, index, destination, 0);
        }
    }

    private static void TransformAfterPlay(ref CombatHotState s, HotRules rules, in HotCard source)
    {
        var pending = ForSource(source.CardUid) ?? throw new HotCapacityExceededException("AA's pending transformation has no active play.");
        if (pending.Last) pending.Sadness = HotCombatEngine.CreateFreshCard(ref s, rules.Cards[TokenDef(rules, HotCustomCardId.Sadness)], false);
    }

    private static int ApplyResult(int index, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, ref byte result)
    {
        if (frame == null) return index;
        if (index < 0)
        {
            if (frame.Moved)
            {
                int moved = HotCombatEngine.FindCardIndexByUidAnyPile(in s, frame.Uid);
                if (moved >= 0) HotCostModifiers.ExpireAfterPlay(ref s.Cards[moved], ref cold);
            }
            return index;
        }
        if (frame.Sadness is { } sadness)
        {
            HotFoolTarot.TransformCardInPlaceWithInstance(ref s, ref cold, rules, scratch, index, in sadness);
            return HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Play, sadness.CardUid);
        }
        if (frame.Destination is { } destination)
        {
            if (result == 3) frame.AfterExhaust = true;
            else if (result != byte.MaxValue) result = destination == HotPileKind.Draw ? (byte)254 : (byte)0;
        }
        return index;
    }

    private static void BeginExhaustMove(ref CombatHotState s, int exhaustedIdx, out ushort __state)
        => __state = (uint)exhaustedIdx < s.TotalCardCount ? s.Cards[exhaustedIdx].CardUid : (ushort)0;

    private static void FinishExhaustMove(ref CombatHotState s, bool causedByEthereal, ushort __state)
    {
        if (causedByEthereal || frame is not { AfterExhaust: true } pending || pending.Uid != __state) return;
        int index = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Exhaust, pending.Uid);
        if (index < 0) return;
        pending.AfterExhaust = false;
        if (pending.Destination == HotPileKind.Draw) HotPiles.MoveCard(ref s, index, HotPileKind.Draw, 0);
        else HotCombatEngine.MoveCardToHandOrDiscard(ref s, index);
    }
}
