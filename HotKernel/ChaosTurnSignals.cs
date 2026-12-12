using System.Reflection;
using System.Reflection.Emit;
using CombatSolver.HotKernel;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    internal static void InstallSignals(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.EvokeOrb)),
            transpiler:new HarmonyMethod(typeof(ChaosTurnRules),nameof(TrackGlassTargets)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.GainStars)),
            postfix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(StarsGained)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotFoolTarot), "ShootArrowRaw"),
            postfix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(ArrowShot)));
        foreach (string name in new[] { "ImpaleArrow", "DislodgeAllArrowsFromEnemy", "DislodgeFirstArrowFromPower" })
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HotFoolTarot), name),
                transpiler: new HarmonyMethod(typeof(ChaosTurnRules), nameof(RouteArrowEvents)));
    }

    // Glass returns the creatures targeted before its area hit, then AA visits those still alive.
    // The native solver hook carries a single target slot, which is empty for that area attack.
    private static IEnumerable<CodeInstruction> TrackGlassTargets(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
    {
        var targets=generator.DeclareLocal(typeof(uint[]));
        var damage=AccessTools.DeclaredMethod(typeof(HotCombatEngine),nameof(HotCombatEngine.DamageAllEnemies));
        var dispatch=AccessTools.DeclaredMethod(typeof(HotCombatEngine),nameof(HotCombatEngine.DispatchHooks));
        int hits=0,sends=0;
        foreach(var ins in instructions)
        {
            if(ins.Calls(damage))
            {
                yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(ins);
                yield return CodeInstruction.Call(typeof(ChaosTurnRules),nameof(GlassTargetIds));
                yield return new(OpCodes.Stloc,targets);
                hits++;
            }
            else if(ins.Calls(dispatch))
            {
                yield return new CodeInstruction(OpCodes.Ldloc,targets).MoveLabelsFrom(ins);
                ins.operand=AccessTools.DeclaredMethod(typeof(ChaosTurnRules),nameof(DispatchOrb));
                sends++;
            }
            yield return ins;
        }
        if(hits!=1 || sends!=1) throw new InvalidOperationException("The Glass orb damage or event order changed.");
    }
    private static uint[] GlassTargetIds(in CombatHotState s)
    {
        Span<byte> targets=stackalloc byte[16];
        int n=HotCombatEngine.SnapshotLivingEnemies(in s,targets);
        var ids=new uint[n];
        for(int i=0;i<n;i++) ids[i]=s.Enemies[targets[i]].Vital.CombatId;
        return ids;
    }
    private static void DispatchOrb(ref CombatHotState s,ref HotColdSidecar? cold,HotRules rules,HotExecScratch scratch,
        HotHookMask hook,ref HotHookArgs args,uint[]? targets)
    {
        var run=Executions.GetOrCreateValue(scratch);
        var previous=run.GlassTargets;
        run.GlassTargets=targets;
        try { HotCombatEngine.DispatchHooks(ref s,ref cold,rules,scratch,hook,ref args); }
        finally { run.GlassTargets=previous; }
    }

    private static void StarsGained(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, int amount)
    {
        if (amount <= 0 || scratch.NeedsChoice) return;
        var args = new HotHookArgs { Amount = amount, CardIdx = -1 };
        Signal(ref s, ref cold, rules, scratch, "stars_spent_or_gained", ref args);
    }

    private static void ArrowShot(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, ushort sourceCardDefId, ushort sourceCardUid, int __result)
    {
        if (__result >= 0 && !scratch.NeedsChoice)
            SignalArrow(ref s, ref cold, rules, scratch, sourceCardDefId, -1, "arrow_shot", sourceCardUid);
    }

    private static void SignalArrow(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        ushort def, int enemy, string kind, ushort sourceUid = 0)
    {
        int idx = sourceUid == 0 ? -1 : HotCombatEngine.FindCardIndexByUidAnyPile(in s,sourceUid);
        if (sourceUid == 0 && def != 0)
            for (int i = s.TotalCardCount - 1; i >= s.PlayStart; i--)
                if (s.Cards[i].CardDefId == def) { idx = i; break; }
        var args = new HotHookArgs { CardIdx = idx, CardUid = idx >= 0 ? s.Cards[idx].CardUid : sourceUid,
            CardDefId = def, ActorSlot = 0, TargetSlot = enemy >= 0 ? (byte)(3 + enemy) : byte.MaxValue };
        Signal(ref s, ref cold, rules, scratch, kind, ref args);
    }

    private static int ArrowOwner(in CombatHotState s, int powerIdx) =>
        (uint)powerIdx < s.PowerCount ? s.Powers[powerIdx].OwnerSlot - 3 : -1;

    private static void AfterDislodge(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        ushort sourceCardDefId, byte sourceUpgradeLevel, int enemy)
    {
        HotFoolTarot.FireAfterArrowDislodged(ref s, ref cold, rules, scratch, sourceCardDefId, sourceUpgradeLevel);
        if (scratch.NeedsChoice) return;
        SignalArrow(ref s, ref cold, rules, scratch, sourceCardDefId, enemy, "arrow_dislodged");
        if (!scratch.NeedsChoice) SignalArrow(ref s, ref cold, rules, scratch, sourceCardDefId, enemy, "first_arrow_dislodged_each_turn");
    }

    private static void AfterImpale(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, int enemy)
        => SignalArrow(ref s, ref cold, rules, scratch, 0, enemy, "arrow_impaled");

    // A dislodge removes the last ImpaledPower before dispatch, losing its target.
    // Take the owner at entry and pass it through only on paths that actually release an arrow.
    private static IEnumerable<CodeInstruction> RouteArrowEvents(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase __originalMethod)
    {
        bool fromPower = __originalMethod.Name == "DislodgeFirstArrowFromPower";
        bool impale = __originalMethod.Name == "ImpaleArrow";
        LocalBuilder? owner = null;
        if (fromPower)
        {
            owner = generator.DeclareLocal(typeof(int));
            yield return CodeInstruction.LoadArgument(0);
            yield return CodeInstruction.LoadArgument(4);
            yield return CodeInstruction.Call(typeof(ChaosTurnRules), nameof(ArrowOwner));
            yield return new(OpCodes.Stloc, owner);
        }
        var code = instructions.ToList();
        int released = 0, impaled = 0;
        for (int i = 0; i < code.Count; i++)
        {
            var ins = code[i];
            // The native arrow has been attached (including the fatal-hit path) before
            // Explosive Arrows runs. Capture the common join, ahead of its first argument.
            if (impale && i + 4 < code.Count && code[i + 3].LoadsConstant((long)HotPowerId.ExplosiveArrowsPower)
                && code[i + 4].Calls(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.GetPowerAmountById))))
            {
                yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(ins);
                for (int a = 1; a <= 4; a++) yield return CodeInstruction.LoadArgument(a);
                yield return CodeInstruction.Call(typeof(ChaosTurnRules), nameof(AfterImpale));
                impaled++;
            }
            if (ins.Calls(AccessTools.DeclaredMethod(typeof(HotFoolTarot), "FireAfterArrowDislodged")))
            {
                yield return (owner == null ? CodeInstruction.LoadArgument(4) : new CodeInstruction(OpCodes.Ldloc, owner)).MoveLabelsFrom(ins);
                ins.operand = AccessTools.DeclaredMethod(typeof(ChaosTurnRules), nameof(AfterDislodge));
                released++;
            }
            yield return ins;
        }
        if (released != 1 || impale && impaled != 1) throw new InvalidOperationException("The native arrow callbacks in CombatSolver changed.");
    }
}
