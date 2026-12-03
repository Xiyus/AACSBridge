using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using System.Reflection.Emit;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    private sealed record DrawCapture(HotExecScratch Scratch, int Depth, List<ushort> Cards);
    [ThreadStatic] private static DrawCapture? capture;

    private static void InstallExtended(Harmony harmony)
    {
        var draw = AccessTools.GetDeclaredMethods(typeof(HotCombatEngine)).Single(m => m.Name == nameof(HotCombatEngine.DrawCards) &&
            m.GetParameters().Length == 7);
        harmony.Patch(draw, transpiler: new HarmonyMethod(typeof(ChaosChoices), nameof(TraceDirectDraws)));
        InstallResultMoves(harmony);
        InstallGenerationPools(harmony);
    }

    private static IEnumerable<CodeInstruction> TraceDirectDraws(IEnumerable<CodeInstruction> instructions)
    {
        var transfer = AccessTools.DeclaredMethod(typeof(HotPiles), nameof(HotPiles.DrawTopToHand));
        var tracked = AccessTools.DeclaredMethod(typeof(ChaosChoices), nameof(DrawTopTracked));
        int count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(transfer)) { instruction.opcode = OpCodes.Call; instruction.operand = tracked; count++; }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException("The solver's draw-card transfer changed.");
    }

    private static bool DrawTopTracked(ref CombatHotState s)
    {
        bool result = HotPiles.DrawTopToHand(ref s);
        if (result && capture is { } draw && draw.Scratch.ActiveDrawDepth == draw.Depth)
            draw.Cards.Add(s.Cards[s.HandCount - 1].CardUid);
        return result;
    }

    private static int CurrentDamage(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, int index)
    {
        var card = s.Cards[index];
        var def = rules.Cards[card.CardDefId];
        int damage;
        if (ChaosHotImport.IsImported(def))
        {
            if (!ChaosDirect.TryPreviewFirstDamage(in s, rules, in card, def, out damage))
                throw new HotCapacityExceededException($"AA attack preview is unavailable for {def.Entry}.");
        }
        else if (HotCombatEngine.HasCalculatedDamageVar(def) || HotCombatEngine.HasNamedVar(def, "CalculatedDamage"))
            damage = HotCombatEngine.EvaluateCalcVar(in s, rules, scratch, in card, def, -1);
        else damage = HotCombatEngine.HasNamedVar(def, "Damage") ? HotCombatEngine.GetNamedVarInt(in card, def, "Damage", 0) :
                HotCombatEngine.GetNamedVarInt(in card, def, "OstyDamage", 0);
        return decimal.ToInt32(HotCombatEngine.ComputeModifiedDamage(ref s, ref cold, rules, scratch, 0, byte.MaxValue, damage,
            def.Type == CardType.Attack, index, card.CardDefId));
    }

    private static bool ExecuteExtended(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard source, int target, ushort eventUid, bool triggered)
    {
        switch (step.Effect)
        {
            case ChaosChoiceEffect.RandomDrawOffer:
                if (step.Count == 0) return true;
                Span<ushort> options = stackalloc ushort[s.DrawCount];
                for (int d = 0; d < options.Length; d++) options[d] = s.Cards[s.DrawStart + d].CardUid;
                StableShuffle(ref s, rules, cold, options);
                var rolled = options[..Math.Min(options.Length, step.Count)];
                if (rolled.IsEmpty) return true;
                // The UI receives a predicate on the draw pile: enumerate the sampled set in original pile order.
                Span<ushort> offered = stackalloc ushort[rolled.Length];
                for (int pileIndex = s.DrawStart, n = 0; pileIndex < s.DiscardStart; pileIndex++)
                    if (rolled.Contains(s.Cards[pileIndex].CardUid)) offered[n++] = s.Cards[pileIndex].CardUid;
                Span<ushort> choice = stackalloc ushort[1];
                if (offered.Length == 1) choice[0] = offered[0];
                else RequestSelection(step, ref s, cold, scratch, source.CardDefId, offered, choice);
                if (!scratch.NeedsChoice) HotCombatEngine.MoveCardToHandOrDiscard(ref s,
                    HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Draw, choice[0]));
                return true;
            case ChaosChoiceEffect.RecoverZeroCost:
                int free = Math.Max(0, (s.MaxHandSize == 0 ? 10 : s.MaxHandSize) - s.HandCount);
                Span<ushort> zeros = stackalloc ushort[Math.Min(free, s.DiscardCount)];
                int found = 0;
                for (int d = s.DiscardStart; d < s.ExhaustStart && found < zeros.Length; d++)
                {
                    ref readonly var candidate = ref s.Cards[d];
                    if (rules.Cards[candidate.CardDefId].Type is CardType.Attack or CardType.Skill or CardType.Power &&
                        (candidate.Flags & HotCardFlags.CostsX) == 0 &&
                        HotCombatEngine.GetEffectiveEnergyCost(in s, in candidate, cold, rules, false) == 0)
                        zeros[found++] = candidate.CardUid;
                }
                foreach (ushort uid in zeros[..found])
                    HotCombatEngine.MoveCardToHandOrDiscard(ref s, HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Discard, uid));
                return true;
            case ChaosChoiceEffect.EventPlay:
            case ChaosChoiceEffect.EventUpgrade:
            case ChaosChoiceEffect.EventToHand:
            case ChaosChoiceEffect.EventToDraw:
            case ChaosChoiceEffect.EventClone:
                int i = eventUid == 0 ? -1 : HotCombatEngine.FindCardIndexByUidAnyPile(in s, eventUid);
                if (i < 0) return true;
                if (step.Effect == ChaosChoiceEffect.EventPlay) HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i);
                else if (step.Effect == ChaosChoiceEffect.EventUpgrade) HotCombatEngine.UpgradeCard(ref s, rules, i, ref cold);
                else if (step.Effect == ChaosChoiceEffect.EventToDraw)
                {
                    if (i < s.DrawStart || i >= s.DiscardStart)
                    {
                        if (i >= s.PlayStart) MarkMoved(eventUid);
                        HotPiles.MoveCard(ref s, i, HotPileKind.Draw, 0);
                    }
                }
                else if (step.Effect == ChaosChoiceEffect.EventClone)
                    AddClones(ref s, ref cold, rules, scratch, in s.Cards[i], step.Count, step.Source, false);
                else if (i >= s.HandCount && s.HandCount < (s.MaxHandSize > 0 ? s.MaxHandSize : 10))
                {
                    if (i >= s.PlayStart) MarkMoved(eventUid);
                    HotPiles.MoveCard(ref s, i, HotPileKind.Hand, s.HandCount);
                }
                return true;
            case ChaosChoiceEffect.ReturnSource:
            case ChaosChoiceEffect.DrawSource:
                MoveSourceAfterPlayOrNow(ref s, ref cold, rules, scratch, in source,
                    step.Effect == ChaosChoiceEffect.DrawSource ? HotPileKind.Draw : HotPileKind.Hand, triggered);
                return true;
            case ChaosChoiceEffect.ReturnSourceNow:
                int live = HotCombatEngine.FindCardIndexByUidAnyPile(in s, source.CardUid);
                if (live >= s.HandCount && s.HandCount < (s.MaxHandSize > 0 ? s.MaxHandSize : 10))
                {
                    if (live >= s.PlayStart) MarkMoved(source.CardUid);
                    HotPiles.MoveCard(ref s, live, HotPileKind.Hand, s.HandCount);
                }
                return true;
            case ChaosChoiceEffect.AfterPlaySadness:
                if (!triggered) TransformAfterPlay(ref s, rules, in source);
                return true;
            case ChaosChoiceEffect.ShuffleAll:
                while (s.HandCount > 0) HotPiles.MoveCard(ref s, 0, HotPileKind.Draw, s.DrawCount);
                Shuffle(ref s, ref cold, rules, scratch);
                return true;
            case ChaosChoiceEffect.DrawUntilNonAttack:
                while (HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, 1, false, out ushort drawn) > 0 &&
                    !scratch.NeedsChoice && rules.Cards[drawn].Type == CardType.Attack) { }
                return true;
            case ChaosChoiceEffect.DrawDiscardNonZero:
            case ChaosChoiceEffect.DrawRetain:
                var previous = capture;
                var draws = new List<ushort>();
                capture = new(scratch, scratch.ActiveDrawDepth + 1, draws);
                try { HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, step.Count, false); }
                finally { capture = previous; }
                if (scratch.NeedsChoice) return true;
                Span<ushort> discard = stackalloc ushort[draws.Count];
                int count = 0;
                foreach (ushort uid in draws)
                {
                    int idx = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
                    if (idx < 0) continue;
                    ref var card = ref s.Cards[idx];
                    if (step.Effect == ChaosChoiceEffect.DrawRetain) card.Flags |= HotCardFlags.SingleTurnRetain;
                    else if ((card.Flags & HotCardFlags.CostsX) != 0 || HotCombatEngine.GetEffectiveEnergyCost(in s, in card, cold, rules, idx < s.HandCount) != 0)
                        discard[count++] = uid;
                }
                if (count > 0) HotCombatEngine.DiscardCardsAndDraw(ref s, ref cold, rules, scratch, discard[..count], 0);
                return true;
            case ChaosChoiceEffect.RecoverToken:
                RecoverToken(step, ref s, ref cold, rules, scratch, in source);
                return true;
            case ChaosChoiceEffect.PlayMelodies:
            case ChaosChoiceEffect.HiddenGem:
            case ChaosChoiceEffect.BeatDown:
            case ChaosChoiceEffect.Catastrophe:
                PlayExtended(step, ref s, ref cold, rules, scratch, source.CardUid);
                return true;
            default: return false;
        }
    }

    private static void RecoverToken(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source)
    {
        int space = (s.MaxHandSize > 0 ? s.MaxHandSize : 10) - s.HandCount;
        if (space <= 0) return;
        Span<ushort> moves = stackalloc ushort[Math.Min(space, s.TotalCardCount)];
        int matches = 0, selected = 0;
        for (int i = 0; i < s.TotalCardCount; i++)
        {
            var def = rules.Cards[s.Cards[i].CardDefId];
            if (!MatchesDerivative(def, step.Token.Card)) continue;
            matches++;
            if (i >= s.HandCount && selected < moves.Length) moves[selected++] = s.Cards[i].CardUid;
        }
        if (matches == 0) Generate(step with { Count = 1 }, ref s, ref cold, rules, scratch, in source);
        foreach (ushort uid in moves[..selected])
        {
            int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
            if (i >= 0) HotCombatEngine.MoveCardToHandOrDiscard(ref s, i);
        }
    }
}
