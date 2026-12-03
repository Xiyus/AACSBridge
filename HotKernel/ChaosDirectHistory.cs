using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Globalization;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosDirectHistory
{
    internal const int OstyPlays = 27;
    internal const int CardsPlayed = 28;
    internal const int AttacksPlayed = 29;
    internal const int SkillsPlayed = 30;
    private sealed record StampFlag(bool Enabled);
    private static readonly ConditionalWeakTable<HotRules, StampFlag> StampedRules = new();

    internal static void Seed(ref CombatHotState s, Player? player)
    {
        var combat = player?.Creature.CombatState;
        Reset(ref s);
        if (combat == null || CombatManager.Instance?.History is not { } history) return;
        foreach (var entry in history.CardPlaysFinished)
            if (entry.CardPlay.Player == player && entry.HappenedThisTurn(combat))
                RecordCard(ref s, entry.CardPlay.Card.Type, entry.CardPlay.Card.Tags.Contains(CardTag.OstyAttack));
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "ResetPlayerTurnCounters"),
            postfix: new(typeof(ChaosDirectHistory), nameof(Reset)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "RunEnemyTurn"),
            prefix: new(typeof(ChaosDirectHistory), nameof(BeginEnemyTurn)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "ResolveMovedCardInPlay"),
            transpiler: new(typeof(ChaosDirectHistory), nameof(TrackFinished)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotContinuationStamp), nameof(HotContinuationStamp.CaptureFromHot)),
            postfix: new(typeof(ChaosDirectHistory), nameof(Stamp)));
    }

    private static void BeginEnemyTurn(ref CombatHotState s)
    {
        if (s.CurrentSide != HotCombatSide.Enemy) Reset(ref s);
    }

    private static void Stamp(in CombatHotState state, HotRules rules, ref string __result)
    {
        if (!StampedRules.GetValue(rules, r => new(r.Cards.Any(def => def != null && ChaosHotImport.IsImported(def)))).Enabled) return;
        __result += string.Create(CultureInfo.InvariantCulture,
            $";aaFinished={state.Counters[CardsPlayed]}/{state.Counters[AttacksPlayed]}/{state.Counters[SkillsPlayed]}/{state.Counters[OstyPlays]};aaChannels={state.HistoryLightningChannels}/{ChaosChoices.PreviousChannels(in state,HotOrbId.Frost)}/{ChaosChoices.PreviousChannels(in state,HotOrbId.Dark)}/{ChaosChoices.PreviousChannels(in state,HotOrbId.Plasma)}/{ChaosChoices.PreviousChannels(in state,HotOrbId.Glass)}");
    }

    private static void Reset(ref CombatHotState s)
    {
        s.Counters[OstyPlays] = s.Counters[CardsPlayed] = s.Counters[AttacksPlayed] = s.Counters[SkillsPlayed] = 0;
    }
    private static void Record(ref CombatHotState s, HotCardDef def, ushort uid)
    {
        RecordCard(ref s, def.Type, def.IsOstyAttackTag);
        if (!ChaosInstanceGrowth.FirstPlay(def)) return;
        int index = HotCombatEngine.FindCardIndexByUidAnyPile(in s,uid);
        if (index >= 0) s.Cards[index].Flags |= HotCardFlags.FetchPlayedThisTurn;
    }
    private static void RecordCard(ref CombatHotState s, CardType type, bool ostyAttack)
    {
        s.Counters[CardsPlayed]++;
        if (type == CardType.Attack) s.Counters[AttacksPlayed]++;
        if (type == CardType.Skill) s.Counters[SkillsPlayed]++;
        if (ostyAttack) s.Counters[OstyPlays]++;
    }

    private static IEnumerable<CodeInstruction> TrackFinished(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var shiv = AccessTools.PropertyGetter(typeof(HotCardDef), nameof(HotCardDef.IsShivTag));
        var history = AccessTools.Field(typeof(CombatHotState), nameof(CombatHotState.HistoryFinishedPlays));
        var ensure = AccessTools.DeclaredMethod(typeof(HotCombatEngine),nameof(HotCombatEngine.EnsureCardUid));
        int storeUid = code.FindIndex(ins => ins.Calls(ensure)) + 1;
        if (storeUid <= 0 || !code[storeUid].IsStloc()) throw new NotSupportedException("Cannot locate the played card UID");
        var loadUid = CodeInstruction.LoadLocal(code[storeUid].LocalIndex());
        int inserted = 0;
        for (int i = 0; i < code.Count; i++)
        {
            if (i > 0 && code[i].IsLdloc() && i + 1 < code.Count && code[i + 1].Calls(shiv) &&
                code.Skip(Math.Max(0, i - 10)).Take(Math.Min(i, 10)).Any(ins => Equals(ins.operand, history)))
            {
                yield return new(OpCodes.Ldarg_0);
                yield return new(code[i].opcode, code[i].operand);
                yield return loadUid;
                yield return new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(ChaosDirectHistory), nameof(Record)));
                inserted++;
            }
            yield return code[i];
        }
        if (inserted != 1) throw new InvalidOperationException("Cannot locate the completed card's history update");
    }
}
