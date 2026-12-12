using System.Reflection.Emit;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosPassiveRules
{
    private static void InstallCardPhases(Harmony harmony)
    {
        var patches = new HotPatchScope.Patches(harmony, typeof(ChaosPassiveRules));
        patches.Add(typeof(HotCombatEngine), "DispatchHooksCore", transpiler: nameof(InsertCardPhase));
        foreach (var method in new[] { "RunPlayerTurnEnd", "RunPlayerTurnSetupBody" })
            patches.Add(typeof(HotCombatEngine), method, transpiler: nameof(MergeStockCardPhases));
    }

    // The game snapshots all listeners before the first callback. Card callbacks run
    // after the player's powers and relics and before the non-player powers.
    private static IEnumerable<CodeInstruction> InsertCardPhase(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var relic = AccessTools.DeclaredMethod(typeof(HotRelics), nameof(HotRelics.DispatchRelicHook));
        int lastRelic = code.FindLastIndex(ins => ins.Calls(relic));
        int endLoop = code.FindIndex(lastRelic + 1, ins => ins.opcode == OpCodes.Blt || ins.opcode == OpCodes.Blt_S);
        int leave = code.FindIndex(lastRelic + 1, ins => ins.opcode == OpCodes.Leave || ins.opcode == OpCodes.Leave_S);
        if (lastRelic < 0 || endLoop < 0 || leave < 0 || leave >= endLoop || !code[endLoop + 1].IsLdloc() ||
            code[endLoop + 1].labels.Count == 0)
            throw new InvalidOperationException("CombatSolver's non-player power pass changed");
        var cards = generator.DeclareLocal(typeof(ushort[]));
        yield return new(OpCodes.Ldarg_0);
        yield return new(OpCodes.Ldarg_2);
        yield return new(OpCodes.Ldarg_S, (byte)4);
        yield return new(OpCodes.Ldarg_S, (byte)5);
        yield return new(OpCodes.Ldarg_S, (byte)7);
        yield return CodeInstruction.Call(typeof(ChaosPassiveRules), nameof(SnapshotCardPhase));
        yield return new(OpCodes.Stloc, cards);
        for (int i = 0; i < code.Count; i++)
        {
            if (i == endLoop + 1)
            {
                var resume = generator.DefineLabel();
                yield return new CodeInstruction(OpCodes.Ldloc, cards).MoveLabelsFrom(code[i]);
                yield return new(OpCodes.Brfalse, resume);
                for (int arg = 0; arg < 6; arg++) yield return new(OpCodes.Ldarg_S, (byte)arg);
                yield return new(OpCodes.Ldloc, cards);
                yield return CodeInstruction.Call(typeof(ChaosPassiveRules), nameof(FireCardPhase));
                yield return new(OpCodes.Brfalse, resume);
                yield return new(OpCodes.Leave, code[leave].operand);
                code[i].labels.Add(resume);
            }
            yield return code[i];
        }
    }

    private static bool StockEnd(HotCustomCardId id) => id is HotCustomCardId.IAmInvincible or HotCustomCardId.HowlFromBeyond;
    private static bool StockReturn(HotCustomCardId id) => id is HotCustomCardId.Bounce or HotCustomCardId.Bolas or HotCustomCardId.ThrummingHatchet;

    private static bool KeepStockLate(HotRules rules) => !Index(rules).Late;

    private static bool ReturnsLate(Entry[] entries, bool discard, int energy, int skills)
    {
        foreach (var entry in entries)
            if (entry.Rule == Rule.HighCostReturn && discard && energy >= entry.Amount ||
                entry.Rule == Rule.SkillReturn && skills > 0 && skills % Math.Max(2, entry.Amount) == 0) return true;
        return false;
    }

    // The game's separate late pass takes a fresh snapshot, after all regular hooks.
    // All returning cards share it, including stock cards competing for the last slot.
    private static void FireLateReturns(ref CombatHotState s, HotRules rules, HotExecScratch scratch, HotHookMask hook, ref HotHookArgs args)
    {
        if (hook != HotHookMask.AfterCardPlayed || args.ActorSlot != 0) return;
        var index = Index(rules);
        if (!index.Late || scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s) || args.CardDefId == 0 || args.CardDefId >= rules.Cards.Length) return;
        int skills = rules.Cards[args.CardDefId].Type == CardType.Skill ? s.Counters[(int)HotCounterSlot.SkillsPlayedThisTurn] : 0;
        int energy = args.EnergySpent;
        Span<ushort> order = stackalloc ushort[256];
        int count = 0;
        for (int i = s.HandCount; i < s.TotalCardCount; i++)
        {
            ref readonly var card = ref s.Cards[i];
            var def = rules.Cards[card.CardDefId];
            bool discard = i >= s.DiscardStart && i < s.ExhaustStart;
            bool shouldReturn = def.CardId switch
            {
                HotCustomCardId.RightHandHand => discard && energy >= HotCombatEngine.GetNamedVarInt(in card, def, "Energy", 2),
                HotCustomCardId.MakeItSo => i < s.PlayStart && skills > 0 && skills % Math.Max(1, HotRegentNecro.GetVarInt(in card, def, "Cards", 3)) == 0,
                _ => ReturnsLate(index.Entries(in card), discard, energy, skills)
            };
            if (shouldReturn) order[count++] = card.CardUid;
        }
        foreach (ushort uid in order[..count])
        {
            int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
            if (i < s.HandCount) continue;
            if (rules.Cards[s.Cards[i].CardDefId].CardId is HotCustomCardId.MakeItSo or HotCustomCardId.RightHandHand)
                HotCombatEngine.MoveCardToHandOrDiscard(ref s, i);
            else if (s.HandCount < (s.MaxHandSize == 0 ? 10 : s.MaxHandSize)) HotPiles.MoveCard(ref s, i, HotPileKind.Hand, s.HandCount);
        }
    }

    // The stock kernel batches these stock cards after all powers. With AA listeners
    // present they share the game's one card snapshot and are dispatched there once.
    private static IEnumerable<CodeInstruction> MergeStockCardPhases(IEnumerable<CodeInstruction> instructions,
        System.Reflection.MethodBase original)
    {
        var code = instructions.ToList();
        var cardId = AccessTools.PropertyGetter(typeof(HotCardDef), nameof(HotCardDef.CardId));
        bool end = original.Name == "RunPlayerTurnEnd";
        int matches = 0;
        for (int i = 0; i < code.Count; i++)
        {
            if (code[i].Calls(cardId) && (end ? i + 1 < code.Count && (code[i + 1].LoadsConstant((int)HotCustomCardId.IAmInvincible) ||
                    code[i + 1].LoadsConstant((int)HotCustomCardId.HowlFromBeyond)) :
                code.Skip(i + 1).Take(5).Any(ins => ins.LoadsConstant((int)HotCustomCardId.Bounce))))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(code[i]);
                yield return CodeInstruction.Call(typeof(ChaosPassiveRules), nameof(BatchedCardId));
                matches++;
            }
            else yield return code[i];
        }
        if (matches != (end ? 2 : 1)) throw new InvalidOperationException("CombatSolver's stock card phase changed in " + original.Name);
    }

    private static HotCustomCardId BatchedCardId(HotCardDef def, HotRules rules) =>
        StockEnd(def.CardId) && Index(rules).End || StockReturn(def.CardId) && Index(rules).Has(Rule.LastTurnReturn) ? HotCustomCardId.None : def.CardId;

    private static ushort[]? SnapshotCardPhase(in CombatHotState s, HotRules rules, HotHookMask hook, ref HotHookArgs args, byte phases)
    {
        if ((phases & 1) == 0 || hook is not (HotHookMask.BeforeCardPlayed or HotHookMask.AfterCardDrawn or
            HotHookMask.BeforeHandDraw or HotHookMask.AfterCardPlayed or HotHookMask.AfterAutoPostPlay)) return null;
        var index = Index(rules);
        if (index.Cards.Length == 0 || hook == HotHookMask.BeforeHandDraw && (s.PlayerTurnNumber <= 1 || !index.Has(Rule.LastTurnReturn)) ||
            hook == HotHookMask.AfterAutoPostPlay && !index.End) return null;
        Span<ushort> cards = s.TotalCardCount <= 256 ? stackalloc ushort[s.TotalCardCount] : new ushort[s.TotalCardCount];
        int count = 0;
        for (int i = 0; i < s.TotalCardCount; i++)
        {
            ref readonly var card = ref s.Cards[i];
            var def = rules.Cards[card.CardDefId];
            bool stock = hook == HotHookMask.BeforeHandDraw && StockReturn(def.CardId) || hook == HotHookMask.AfterAutoPostPlay && StockEnd(def.CardId);
            if (!stock && (def.HookMask & hook) == 0) continue;
            if (hook is HotHookMask.AfterCardPlayed or HotHookMask.AfterCardDrawn && card.CardUid != args.CardUid) continue;
            if (stock || index.Entries(in card).Length != 0) cards[count++] = card.CardUid;
        }
        return count == 0 ? null : cards[..count].ToArray();
    }

    private static bool FireCardPhase(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, ref HotHookArgs args, ushort[] cards)
    {
        int played = hook == HotHookMask.BeforeCardPlayed ? HotCombatEngine.FindCardIndexByUidAnyPile(in s, args.CardUid) : -1;
        var type = played < 0 ? default : rules.Cards[s.Cards[played].CardDefId].Type;
        bool ethereal = played >= 0 && HotCombatEngine.IsCardEthereal(in s, in s.Cards[played], rules);
        var index = Index(rules);
        foreach (ushort uid in cards)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
            int i = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
            if (i < 0) continue;
            var card = s.Cards[i];
            var def = rules.Cards[card.CardDefId];
            var entries = index.Entries(in card);
            switch (hook)
            {
                case HotHookMask.AfterCardDrawn: ApplyDrawn(ref s.Cards[i], ref cold, rules, entries); break;
                case HotHookMask.BeforeCardPlayed when args.ActorSlot == 0 && played >= 0:
                    ApplyBeforePlay(ref s.Cards[i], ref cold, entries, type, ethereal);
                    break;
                case HotHookMask.AfterCardPlayed when args.ActorSlot == 0:
                    if (entries.Any(e => e.Rule == Rule.LastTurnReturn))
                        ChaosInstanceGrowth.SetLastPlayTurn(rules,ref s.Cards[i],s.PlayerTurnNumber);
                    break;
                case HotHookMask.BeforeHandDraw when i >= s.HandCount && ChaosInstanceGrowth.LastPlayTurn(rules,in card) == s.PlayerTurnNumber - 1:
                    if (StockReturn(def.CardId)) HotCombatEngine.MoveCardToHandOrDiscard(ref s, i);
                    else if (s.HandCount < (s.MaxHandSize == 0 ? 10 : s.MaxHandSize)) HotPiles.MoveCard(ref s, i, HotPileKind.Hand, s.HandCount);
                    break;
                case HotHookMask.AfterAutoPostPlay:
                    if (i >= s.ExhaustStart && i < s.PlayStart)
                    {
                        if (def.CardId == HotCustomCardId.HowlFromBeyond) HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i);
                        else if (entries.Any(e => e.Rule == Rule.ExhaustEnd))
                            ChaosTurnRules.FirePile(ref s, ref cold, rules, scratch, in card, "turn_end_if_self_in_exhaust", -1, uid);
                    }
                    if (!scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s) && s.DrawCount > 0 && s.Cards[s.DrawStart].CardUid == uid &&
                        (def.CardId == HotCustomCardId.IAmInvincible || entries.Any(e => e.Rule == Rule.TopEnd)))
                        HotCombatEngine.AutoPlayFromDrawPile(ref s, ref cold, rules, scratch, 1);
                    break;
            }
        }
        return scratch.NeedsChoice;
    }
}
