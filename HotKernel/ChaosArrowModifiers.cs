using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    [ThreadStatic] private static (ushort Definition, decimal Multiplier) currentAim;

    private static int LowestLiving(in CombatHotState state)
    {
        Span<byte> enemies = stackalloc byte[16];
        int count = HotCombatEngine.SnapshotLivingEnemies(in state, enemies);
        int selected = -1;
        foreach (var enemy in enemies[..count])
            if (selected < 0 || state.Enemies[enemy].Vital.CurrentHp < state.Enemies[selected].Vital.CurrentHp) selected = enemy;
        return selected;
    }

    private static bool Shoot(ref CombatHotState state, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int cardIndex, int target, int damage, int hits, ChaosDirectPlan plan, int energyX, int starX,
        ref bool killed, ref int lastDamage)
    {
        var previous = currentAim;
        decimal multiplier = 1;
        foreach (var step in plan.Steps)
            if (step.Variant == "aimmultiplier") multiplier *= Math.Max(1, step.Amount.Resolve(energyX, starX));
        currentAim = (card.CardDefId, multiplier);
        try
        {
            if (!plan.TrackKills && !plan.TrackDamage)
                return HotFoolTarot.ExecuteShootArrowCard(ref state, ref cold, rules, scratch, card.CardDefId, damage, hits, target, cardIndex, card.CardUid);

            // The ordinary arrow command discards DamageResults. Its three native phases are
            // publicized so the shared attack implementation can retain the exact hit results.
            lastDamage = 0;
            int arrow = HotFoolTarot.ShootArrowRaw(ref state, ref cold, rules, scratch, card.CardDefId, card.CardUid);
            if (scratch.NeedsChoice || arrow < 0) return false;
            if (!HotCombatEngine.IsValidEnemyTarget(in state, target))
            {
                HotFoolTarot.RetrieveArrow(ref state, arrow);
                return true;
            }
            bool priorActive = HotFoolTarot.t_isArrowAttackActive;
            int priorDefinition = HotFoolTarot.t_activeArrowCardDefId;
            HotFoolTarot.t_isArrowAttackActive = true;
            HotFoolTarot.t_activeArrowCardDefId = card.CardDefId;
            try
            {
                if (hits > 0)
                    killed |= AttackWithResults(ref state, ref cold, rules, scratch, in card, cardIndex, DirectTarget.Selected,
                        target, damage, hits, plan.TrackDamage, ref lastDamage) > 0;
            }
            finally
            {
                HotFoolTarot.t_isArrowAttackActive = priorActive;
                HotFoolTarot.t_activeArrowCardDefId = priorDefinition;
            }
            if (scratch.NeedsChoice) return false;
            HotFoolTarot.ImpaleArrow(ref state, ref cold, rules, scratch, target, arrow, card.CardDefId);
            return true;
        }
        finally { currentAim = previous; }
    }

    // AA multiplies only the Aim power's additive contribution on the current arrow attack.
    private static void ApplyArrowAimMultiplier(ref CombatHotState s, HotRules rules, HotHookMask hook, int powerIdx, ref HotHookArgs args)
    {
        if (currentAim.Multiplier <= 1 || hook != HotHookMask.ModifyDamageAdditive ||
            !HotFoolTarot.t_isArrowAttackActive || HotFoolTarot.t_activeArrowCardDefId != currentAim.Definition ||
            args.ActorSlot != 0 || !args.IsPoweredAttack || (uint)powerIdx >= s.PowerCount) return;
        var power = s.Powers[powerIdx];
        if (power.OwnerSlot == 0 && power.Amount > 0 && power.PowerDefId < rules.Powers.Length &&
            rules.Powers[power.PowerDefId].PowerId == HotPowerId.AimPower)
            args.DecimalValue += power.Amount * (currentAim.Multiplier - 1);
    }
}
