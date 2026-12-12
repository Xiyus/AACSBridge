using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CombatSolver.HotKernel;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    // AA's repeated area attack consumes DamageResult.WasTargetKilled before death/revival hooks
    // settle. A before/after roster comparison would also count enemies killed by unrelated effects.
    // Keep the stock hit routine and read the final result before it discards the kill flag.
    internal static void Install(Harmony harmony)
    {
        Harmony.ReversePatch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.DealDamageInternal)),
            new HarmonyMethod(typeof(ChaosDirect), nameof(DealHitReturningKill)),
            AccessTools.DeclaredMethod(typeof(ChaosDirect), nameof(ReturnKillResult)));
        ChaosDirectHistory.Install(harmony);
        ChaosInstanceGrowth.Install(harmony);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotFoolTarot), nameof(HotFoolTarot.TryDispatchPowerHook)),
            postfix: new HarmonyMethod(typeof(ChaosDirect), nameof(ApplyArrowAimMultiplier)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int DealHitReturningKill(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, byte dealerSlot, byte targetSlot, int baseDamage, bool powered, bool unblockable,
        int cardIdx, ushort cardDefId, bool deferKill, bool capOnlyModifiers)
        => throw new InvalidOperationException("AA damage result reader has not been installed");

    private static IEnumerable<CodeInstruction> ReturnKillResult(IEnumerable<CodeInstruction> instructions)
    {
        var unblocked = AccessTools.PropertyGetter(typeof(HotCombatEngine.HotDamageResult), "Unblocked");
        var encode = AccessTools.DeclaredMethod(typeof(ChaosDirect), nameof(EncodeDamage));
        var code = instructions.ToList();
        int returns = 0;
        for (int i = 1; i < code.Count; i++)
            if (code[i].opcode == OpCodes.Ret && code[i - 1].Calls(unblocked))
            {
                code[i - 1].operand = encode;
                returns++;
            }
        if (returns != 1) throw new NotSupportedException("Cannot locate the solver's final damage result");
        return code;
    }

    private static int EncodeDamage(in HotCombatEngine.HotDamageResult hit)
    {
        int total = hit.Blocked + hit.Unblocked;
        return hit.Killed ? ~total : total;
    }

    private static bool DrewSkill(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, int amount, bool fromHandDraw)
    {
        Span<ushort> uids = stackalloc ushort[256];
        int count = HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, amount, fromHandDraw, out _, uids);
        if (count > uids.Length) throw new HotCapacityExceededException("AA draw exceeds the card buffer.");
        foreach (ushort uid in uids[..count])
        {
            int index = HotCombatEngine.FindCardIndexByUidAnyPile(in s, uid);
            if (index >= 0 && rules.Cards[s.Cards[index].CardDefId].Type == MegaCrit.Sts2.Core.Entities.Cards.CardType.Skill)
                return true;
        }
        return false;
    }

    private static void Damage(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int cardIndex, DirectTarget targeting, int selected, int amount, int hits, ChaosDirectPlan plan,
        bool triggeredUnpowered, ref bool attackKilled, ref int lastDamage)
    {
        bool osty = targeting is DirectTarget.OstySingle or DirectTarget.OstyAll;
        if (osty && !HotRegentNecro.IsOstyAlive(in s)) return;
        if (targeting == DirectTarget.Unpowered)
        {
            // NCR:UnpoweredDamage does not store its results in the AA card's resolution state.
            for (int h = 0; h < hits && TargetSlot(in s, selected) is byte unpoweredTarget &&
                !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); h++)
            {
                cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                HotCombatEngine.DealDamageInternal(ref s, ref cold, rules, scratch, 0, unpoweredTarget,
                    amount, false, false, cardIndex, card.CardDefId);
            }
            return;
        }
        if (targeting == DirectTarget.Lowest)
        {
            selected = LowestLiving(in s);
            targeting = DirectTarget.Selected;
        }
        if (targeting is DirectTarget.Selected or DirectTarget.OstySingle && TargetSlot(in s,selected) == null) return;
        if (plan.TrackDamage) lastDamage = 0;
        if (plan.Power || triggeredUnpowered && !osty)
        {
            // The power executes CreatureCmd.Damage directly. No attack command, attack counters or Vigor consumption.
            Span<byte> enemies = stackalloc byte[16];
            for (int h = 0; h < hits && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); h++)
            {
                if (targeting is DirectTarget.All or DirectTarget.OstyAll)
                {
                    int count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
                    for (int i = 0; i < count && !scratch.NeedsChoice; i++)
                    {
                        cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                        RecordHit(ref s, ref cold, rules, scratch, (byte)(osty ? 1 : 0), (byte)(3+enemies[i]),
                            amount, cardIndex, card.CardDefId,false,true,osty,plan,ref attackKilled,ref lastDamage);
                    }
                    FinishAreaDeaths(ref s, ref cold, rules, scratch, in card, enemies[..count]);
                }
                else
                {
                    int enemy = targeting == DirectTarget.Random ? HotCombatEngine.PickRandomLivingEnemySlot(ref s) : selected;
                    if (TargetSlot(in s,enemy) is not byte slot) break;
                    cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                    RecordHit(ref s, ref cold, rules, scratch, (byte)(osty ? 1 : 0), slot, amount, cardIndex,
                        card.CardDefId, false,false,osty,plan,ref attackKilled,ref lastDamage);
                }
            }
        }
        else if (targeting == DirectTarget.All && plan.RepeatOnKill)
        {
            // Each repeat is a fresh single-hit attack command. Multi-hit relic bonuses, Vigor and attack hooks
            // therefore see exactly the same command boundaries as ChaosOperationExecutor.
            for (int pending = hits; pending > 0 && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); pending--)
            {
                cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                int kills = AttackWithResults(ref s, ref cold, rules, scratch, in card, cardIndex, targeting, selected, amount, 1, plan.TrackDamage, ref lastDamage);
                attackKilled |= kills > 0;
                pending = checked(pending + kills);
            }
        }
        else if (!osty && (plan.TrackKills || plan.TrackDamage || selected < -1))
            attackKilled |= AttackWithResults(ref s, ref cold, rules, scratch, in card, cardIndex, targeting, selected, amount, hits, plan.TrackDamage, ref lastDamage) > 0;
        else if (osty)
        {
            // ExecuteOstyAttackHits builds one attack command per hit, unlike ordinary player multi-hit attacks.
            for (int h = 0; h < hits && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s) &&
                HotRegentNecro.IsOstyAlive(in s); h++)
            {
                cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                if (plan.TrackKills || plan.TrackDamage || selected < -1)
                {
                    attackKilled |= AttackWithResults(ref s,ref cold,rules,scratch,in card,cardIndex,targeting,selected,amount,1,plan.TrackDamage,ref lastDamage) > 0;
                    if (!scratch.NeedsChoice) HotRegentNecro.NotifyOstyAttacked(ref s,ref cold,rules);
                }
                else if (targeting == DirectTarget.OstySingle)
                    HotCombatEngine.ExecuteOstyAttack(ref s, ref cold, rules, scratch, cardIndex, selected, amount, 1, true);
                else
                {
                    HotCombatEngine.ExecuteDealerAllEnemiesAttack(ref s, ref cold, rules, scratch, 1, cardIndex, card.CardDefId, amount, 1, true);
                    if (scratch.NeedsChoice) return;
                    s.Counters[(int)HotCounterSlot.OstyAttacksThisTurn]++;
                    HotRegentNecro.NotifyOstyAttacked(ref s, ref cold, rules);
                }
            }
        }
        else if (targeting == DirectTarget.All)
            HotCombatEngine.ExecuteAllEnemiesAttack(ref s, ref cold, rules, scratch, cardIndex, amount, hits, true);
        else if (targeting == DirectTarget.Random)
            HotCombatEngine.ExecuteRandomEnemiesAttack(ref s, ref cold, rules, scratch, cardIndex, amount, hits, true);
        else
            HotCombatEngine.ExecuteSingleTargetAttack(ref s, ref cold, rules, scratch, cardIndex, selected, amount, hits, true);
    }

    private static void RecordHit(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        byte dealer, byte target, int damage, int cardIndex, ushort cardDefId, bool powered, bool deferKill, bool osty,
        ChaosDirectPlan plan, ref bool attackKilled, ref int lastDamage)
    {
        int result = DealHitReturningKill(ref s,ref cold,rules,scratch,dealer,target,damage,powered,false,cardIndex,cardDefId,deferKill,false);
        if (plan.TrackKills) attackKilled |= result < 0;
        if (plan.TrackDamage) lastDamage = checked(lastDamage + (osty ? result < 0 ? ~result : result : HotCombatEngine.LastHitTotalPlusOverkill));
    }

    private static int AttackWithResults(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int cardIndex, DirectTarget targeting, int selected, int damage, int hits, bool trackDamage, ref int lastDamage)
    {
        bool osty = targeting is DirectTarget.OstySingle or DirectTarget.OstyAll;
        byte dealer = (byte)(osty ? 1 : 0);
        var scope = HotCombatEngine.EnterAttackCommand(scratch, dealer);
        try
        {
            HotCombatEngine.BeginAttackHooks(ref s, ref cold, rules, scratch, dealer, cardIndex, card.CardDefId, true,
                targeting is DirectTarget.Selected or DirectTarget.OstySingle && TargetSlot(in s, selected) is byte target ? target : byte.MaxValue);
            scratch.AttackActive = true;
            Span<byte> enemies = stackalloc byte[16];
            int killed = 0;
            hits = HotCombatEngine.ApplyModifyAttackHitCount(rules, card.CardDefId, hits);
            for (int h = 0; h < hits && !HotCombatEngine.IsOverOrEnding(in s) && !scratch.NeedsChoice; h++)
            {
                bool all = targeting is DirectTarget.All or DirectTarget.OstyAll;
                int count = 1;
                byte slot = 0;
                if (all) count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
                else
                {
                    int enemy = targeting == DirectTarget.Random ? HotCombatEngine.PickRandomLivingEnemySlot(ref s) : selected;
                    if (TargetSlot(in s,enemy) is not byte single) break;
                    slot = single;
                }
                for (int i = 0; i < count && !scratch.NeedsChoice && (s.Player.Flags & HotCreatureFlags.Alive) != 0; i++)
                {
                    cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                    if (osty && !HotRegentNecro.IsOstyAlive(in s)) break;
                    int result = DealHitReturningKill(ref s, ref cold, rules, scratch, dealer, all ? (byte)(3 + enemies[i]) : slot,
                        damage,true,false,cardIndex,card.CardDefId,all,false);
                    if (result < 0) killed++;
                    if (trackDamage) lastDamage = checked(lastDamage + (osty ? result < 0 ? ~result : result : HotCombatEngine.LastHitTotalPlusOverkill));
                }
                if (all) FinishAreaDeaths(ref s, ref cold, rules, scratch, in card, enemies[..count]);
            }
            scratch.AttackActive = false;
            if (targeting == DirectTarget.OstySingle) s.Counters[(int)HotCounterSlot.OstyAttacksThisTurn]++;
            if (!scratch.NeedsChoice)
            {
                cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                HotCombatEngine.EndAttackHooks(ref s, ref cold, rules, scratch, dealer, cardIndex, card.CardDefId, true);
                if (targeting == DirectTarget.OstyAll) s.Counters[(int)HotCounterSlot.OstyAttacksThisTurn]++;
            }
            return killed;
        }
        finally { HotCombatEngine.ExitAttackCommand(ref s, rules, scratch, in scope); }
    }

    private static void DamageOtherEnemies(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int cardIndex, int excludedTarget, int damage, bool unpowered)
    {
        Span<byte> enemies = stackalloc byte[16];
        int count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
        for (int i = 0; i < count && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s) &&
            (s.Player.Flags & HotCreatureFlags.Alive) != 0; i++)
        {
            byte enemy = enemies[i];
            if (enemy == excludedTarget) continue;
            cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
            HotCombatEngine.DealDamageInternal(ref s, ref cold, rules, scratch, 0, (byte)(3 + enemy), damage,
                !unpowered, false, cardIndex, card.CardDefId, deferKill: !unpowered, capOnlyModifiers: !unpowered);
        }
        if (!unpowered) FinishAreaDeaths(ref s, ref cold, rules, scratch, in card, enemies[..count]);
    }

    private static void FinishAreaDeaths(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, ReadOnlySpan<byte> enemies)
    {
        foreach (byte enemy in enemies)
        {
            if (scratch.NeedsChoice) return;
            var vital = s.Enemies[enemy].Vital;
            if ((vital.Flags & HotCreatureFlags.Alive) != 0 && vital.CurrentHp <= 0)
                HotCombatEngine.KillCreature(ref s, ref cold, rules, scratch, (byte)(3 + enemy), false, card.CardDefId, card.CardUid);
        }
    }
}
