using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Powers;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    private static void ResolveEnemies(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        DirectKind effect, in HotCard source)
    {
        Span<byte> enemies = stackalloc byte[16];
        int count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
        for (int i = 0; i < count && !scratch.NeedsChoice; i++)
        {
            byte slot = (byte)(3 + enemies[i]);
            if (!HotCombatEngine.IsValidEnemyTarget(in s, enemies[i])) continue;
            if (effect == DirectKind.TriggerPoison)
            {
                if (HotCombatEngine.GetPowerAmountById(in s, rules, slot, HotPowerId.PoisonPower) > 0)
                    HotCombatEngine.TriggerPoison(ref s, ref cold, rules, scratch, slot);
            }
            else if (HotCombatEngine.GetPowerAmountById(in s, rules, slot, HotPowerId.DoomPower) >= s.Enemies[enemies[i]].Vital.CurrentHp)
                HotCombatEngine.KillCreature(ref s, ref cold, rules, scratch, slot, false, source.CardDefId, source.CardUid);
        }
    }

    private static int CaptureDebuffs(in CombatHotState s, HotRules rules, int target, Span<HotPower> snapshot)
    {
        if (TargetSlot(in s,target) is not byte owner) return 0;
        int count = 0;
        for (int i = 0; i < s.PowerCount; i++)
        {
            var power = s.Powers[i];
            if (power.OwnerSlot != owner || power.Amount == 0) continue;
            var def = rules.Powers[power.PowerDefId];
            if (power.Amount > 0 ? def.Type == PowerType.Debuff :
                def.PowerId is HotPowerId.StrengthPower or HotPowerId.DexterityPower or HotPowerId.FocusPower or HotPowerId.ShrinkPower)
                snapshot[count++] = power;
        }
        for (int i = 0; i < count; i++)
        {
            if (!HotCombatEngine.TryGetTemporaryStatInfo(rules.Powers[snapshot[i].PowerDefId].PowerId, out var baseStat, out _)) continue;
            for (int j = 0; j < count; j++)
                if (rules.Powers[snapshot[j].PowerDefId].PowerId == baseStat)
                {
                    snapshot[j].Amount = checked(snapshot[j].Amount + snapshot[i].Amount);
                    break;
                }
        }
        return count;
    }

    private static void SpreadDebuffs(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        int target, ReadOnlySpan<HotPower> snapshot)
    {
        if (snapshot.IsEmpty) return;
        Span<byte> enemies = stackalloc byte[16];
        int count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
        foreach (byte enemy in enemies[..count])
        {
            if (enemy == target) continue;
            byte slot = (byte)(3 + enemy);
            foreach (var copy in snapshot)
            {
                if (scratch.NeedsChoice) return;
                if (copy.Amount == 0) continue;
                var instance = rules.Powers[copy.PowerDefId].InstanceType;
                int previous = instance == PowerInstanceType.Instanced ? -1 : FindCopy(in s, rules, slot, in copy);
                int before = s.PowerCount;
                int applied = HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, slot, copy.ApplierSlot, copy.PowerDefId, copy.Amount, true);
                if (previous >= 0 || applied == 0) continue;
                int added = instance != PowerInstanceType.Instanced ? FindCopy(in s, rules, slot, in copy) : -1;
                if (instance == PowerInstanceType.Instanced)
                    for (int i = before; i < s.PowerCount; i++)
                        if (s.Powers[i].OwnerSlot == slot && s.Powers[i].PowerDefId == copy.PowerDefId)
                        { added = i; break; }
                if (added < 0) continue;
                ref var power = ref s.Powers[added];
                power.Aux0 = copy.Aux0;
                power.Aux1 = copy.Aux1;
                power.AuxCardUid = copy.AuxCardUid;
                power.AmountOnTurnStart = copy.AmountOnTurnStart;
                power.TargetSlot = copy.TargetSlot;
                power.Flags |= copy.Flags & (HotPowerFlags.BoolAux | HotPowerFlags.SkipNextDurationTick | HotPowerFlags.WasJustAppliedByEnemy);
            }
        }
    }

    private static int FindCopy(in CombatHotState s, HotRules rules, byte owner, in HotPower source) =>
        rules.Powers[source.PowerDefId].IsInstanced
            ? HotCombatEngine.FindPowerIndexByApplier(in s, owner, source.PowerDefId, source.ApplierSlot)
            : HotCombatEngine.FindPowerIndex(in s, owner, source.PowerDefId);
}
