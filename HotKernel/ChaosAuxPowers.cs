using System.Runtime.CompilerServices;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosAuxPowers
{
    internal enum Kind { PositiveFocus, NegativeFocus, Melody }
    private sealed record Model(Kind Kind);
    private static readonly ConditionalWeakTable<HotPowerDef, Model> Models = new();
    private static Type TypeFor(Kind kind) => kind switch
    {
        Kind.PositiveFocus => typeof(ChaosTemporaryFocusPower),
        Kind.NegativeFocus => typeof(ChaosTemporaryFocusDownPower),
        _ => typeof(ChaosMelodyReplayPower)
    };
    private static Kind? LiveKind(PowerModel power) => power switch
    {
        ChaosTemporaryFocusPower => Kind.PositiveFocus,
        ChaosTemporaryFocusDownPower => Kind.NegativeFocus,
        ChaosMelodyReplayPower { Mask: >= 1 and <= 7 } => Kind.Melody,
        _ => null
    };

    internal static bool CanImport(PowerModel power) => LiveKind(power) is { } kind && power.Owner?.Player != null &&
        ChaosCallbackRoutes.AcceptsAuxiliary(kind);
    internal static bool IsRegistered(HotPowerDef def) => Models.TryGetValue(def, out _);

    internal static ushort Register(Context ctx, Kind kind)
    {
        if (!ChaosCallbackRoutes.AcceptsAuxiliary(kind))
            throw new HotCapacityExceededException("Unrecognized AutoAnthony auxiliary power behavior.");
        string entry = ModelDb.GetId(TypeFor(kind)).Entry;
        if (ctx.PowerDefIdByEntry.TryGetValue(entry, out var existing)) return existing;
        var model = new HotPowerDef
        {
            DefId = checked((ushort)ctx.Powers.Count), Entry = entry,
            Type = kind == Kind.NegativeFocus ? PowerType.Debuff : PowerType.Buff,
            InstanceType = kind == Kind.Melody ? PowerInstanceType.Instanced : PowerInstanceType.None,
            StackType = PowerStackType.Counter, HookMask = HotHookMask.AfterTurnEnd |
                (kind == Kind.Melody ? HotHookMask.ModifyCardPlayCount : 0),
            OrderedVarNames = [], DefaultVarValues = [], CanHealPlayer = false, HasRelevantTurnStartAmount = false,
            HasRelevantSkipDurationTick = false, SetupWeight = 0
        };
        ctx.Powers.Add(model);
        ctx.PowerDefIdByEntry.Add(entry, model.DefId);
        Models.Add(model, new(kind));
        return model.DefId;
    }

    internal static bool TryCompile(GeneratorOperation op, Func<HotPowerId,ushort>? ensurePower, out ChaosDirectStep step)
    {
        step = null!;
        Kind? custom = null;
        int amount = 1, mask = 0;
        HotPowerId power;
        var spec = op.RuntimeSpec;
        if (spec is not { Trigger: null, Condition: null } || spec.Values.Any(v => v.Source != "fixed")
            || op.Parameters.Keys.Any(k => k != "triggerIndex") || op.CardTargetSlot != null || op.OrbSourceId != null ||
            op.OrbOutputId != null || op.DerivativeId != null || op.DerivativeEnchantmentId != null ||
            op.DerivativeEnchantmentAmount.HasValue) return false;
        switch (op.Template)
        {
            case "D:GainTemporaryFocus": custom = Kind.PositiveFocus; power = HotPowerId.FocusPower; break;
            case "D:LoseTemporaryFocus": custom = Kind.NegativeFocus; power = HotPowerId.FocusPower; break;
            case "F:ReplayMelodyCards" or "F:MelodyReplay" or "F:ReplayWahCho":
                mask = FoolMelodySubset.Mask(op);
                if (mask is < 1 or > 7 || !ChaosCallbackRoutes.AcceptsAuxiliary(Kind.Melody)) return false;
                custom = Kind.Melody; power = HotPowerId.None; break;
            case "F:LoseAllMelodies": power = HotPowerId.None; break;
            case "NCR:IncreaseAllCardCostsThisTurn": power = HotPowerId.None; break;
            case "NCR:ApplyPower_SicEmPower": power = HotPowerId.SicEmPower; break;
            case "I:AddCardReward": power = HotPowerId.TheHuntPower; break;
            default: return false;
        }
        if (op.Template is not ("I:AddCardReward" or "F:LoseAllMelodies"))
        {
            var value = spec.Values.FirstOrDefault(v => v.Id == "amount");
            if (value == null || (long)value.BaseValue + value.Offset is < 0 or > short.MaxValue) return false;
            amount = value.BaseValue + value.Offset;
            if (op.Template == "NCR:ApplyPower_SicEmPower") amount = ChaosOperationExecutor.ExecutableOperationCount(op, amount <= 0 ? 3 : amount);
        }
        ushort id = power == HotPowerId.None ? (ushort)0 : ensurePower?.Invoke(power) ?? (ushort)power;
        if (power != HotPowerId.None && id == 0) return false;
        if (custom != null && ensurePower?.Target is Context ctx) id = Register(ctx, custom.Value);
        step = new(DirectKind.Aux, new(amount), Target: power == HotPowerId.SicEmPower ? DirectTarget.Selected : DirectTarget.Self,
            Variant: op.Template, Native: new(HotCardOpKind.Nop, (byte)mask, checked((short)id)));
        return true;
    }

    internal static void Execute(ChaosDirectStep op, ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, in HotCard source, int target, int amount)
    {
        ushort id = (ushort)op.Native.Arg0;
        switch (op.Variant)
        {
            case "F:LoseAllMelodies":
                HotFoolTarot.LoseAllMelodies(ref s);
                return;
            case "NCR:IncreaseAllCardCostsThisTurn":
                for (int i = 0; i < s.HandCount; i++)
                    HotCostModifiers.AddEnergyModifierExact(ref s.Cards[i], ref cold, checked((short)amount), false, 2, false);
                return;
            case "D:GainTemporaryFocus" or "D:LoseTemporaryFocus":
                if (amount <= 0) return;
                int delta = HotCombatEngine.TryResolvePowerPreHooksAndArtifact(ref s, ref cold, rules, scratch, 0, 0, id,
                    rules.Powers[id], HotPowerId.None, amount, true);
                if (delta == 0) return;
                HotCombatEngine.ApplyPowerById(ref s, ref cold, rules, scratch, 0, 0, HotPowerId.FocusPower,
                    op.Variant == "D:GainTemporaryFocus" ? delta : -delta);
                HotCombatEngine.ApplyPowerRaw(ref s, ref cold, rules, scratch, 0, 0, id, delta, false, true);
                return;
            case "F:ReplayMelodyCards" or "F:MelodyReplay" or "F:ReplayWahCho":
                if (amount <= 0) return;
                int persistent = op.Variant == "F:ReplayMelodyCards" ? 1 : 0;
                for (int i = 0; i < s.PowerCount; i++)
                    if (s.Powers[i].Aux1 == persistent && s.Powers[i].PowerDefId == id && s.Powers[i].OwnerSlot == 0 && s.Powers[i].Aux0 == op.Native.Flags)
                    {
                        s.Powers[i].Amount = (int)Math.Min(999999999L, (long)s.Powers[i].Amount + amount);
                        return;
                    }
                int index = HotCombatEngine.AddPowerInstance(ref s, rules, 0, 0, id, amount, op.Native.Flags);
                if (index >= 0)
                {
                    s.Powers[index].TargetSlot = byte.MaxValue;
                    s.Powers[index].Aux1 = persistent;
                }
                return;
            case "NCR:ApplyPower_SicEmPower":
                if (HotCombatEngine.IsValidEnemyTarget(in s, target))
                    HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, (byte)(3 + target), 0, id, amount, true);
                return;
            case "I:AddCardReward":
                s.Growth[1]++;
                s.LongTermResourceValue += 25;
                break;
            default: throw new InvalidOperationException("Unknown AA auxiliary operation");
        }
        HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, 0, 0, id, amount, true);
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), "BuildLivePower"),
            prefix: new HarmonyMethod(typeof(ChaosAuxPowers), nameof(ImportLive)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "DispatchSinglePowerHook"),
            prefix: new HarmonyMethod(typeof(ChaosAuxPowers), nameof(Fire)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendPowersForOwner"),
            postfix: new HarmonyMethod(typeof(ChaosAuxPowers), nameof(StampMasks)));
        ChaosCombatRules.Install(harmony);
    }

    private static bool ImportLive(Context ctx, PowerModel power, byte ownerSlot, Dictionary<Creature,byte> creatureToOwnerSlot, ref HotPower __result)
    {
        if (LiveKind(power) is not { } kind) return true;
        if (ownerSlot != 0 || !CanImport(power)) throw new HotCapacityExceededException("Unexpected owner for an AutoAnthony player power.");
        __result = new() { PowerDefId = Register(ctx, kind), Amount = power.Amount, OwnerSlot = ownerSlot,
            ApplierSlot = power.Applier != null ? creatureToOwnerSlot.GetValueOrDefault(power.Applier, byte.MaxValue) : byte.MaxValue,
            TargetSlot = power.Target != null ? creatureToOwnerSlot.GetValueOrDefault(power.Target, byte.MaxValue) : byte.MaxValue,
            Aux0 = power is ChaosMelodyReplayPower melody ? melody.Mask : 0,
            Aux1 = power is ChaosMelodyReplayPower { ThisTurn: false } ? 1 : 0,
            Flags = kind == Kind.Melody ? HotPowerFlags.Instanced : 0 };
        return false;
    }

    private static bool Fire(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, int powerIdx, HotPowerDef def, ref HotHookArgs args)
    {
        if (!Models.TryGetValue(def, out var model)) return true;
        var p = s.Powers[powerIdx];
        if (hook == HotHookMask.AfterTurnEnd && args.Side == HotCombatSide.Player)
        {
            if (model.Kind == Kind.Melody && p.Aux1 != 0) return false;
            HotCombatEngine.RemovePowerAt(ref s, powerIdx);
            s.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in s, rules);
            if (model.Kind != Kind.Melody)
                HotCombatEngine.ApplyPowerById(ref s, ref cold, rules, scratch, 0, 0,
                    HotPowerId.FocusPower, model.Kind == Kind.PositiveFocus ? -p.Amount : p.Amount);
        }
        else if (hook == HotHookMask.ModifyCardPlayCount && model.Kind == Kind.Melody && args.CardDefId > 0
            && (rules.Cards[args.CardDefId].MelodyTagMask & p.Aux0) != 0)
        {
            args.PlayCount = checked(args.PlayCount + ChaosCallbackRoutes.AddedMelodyPlays);
            HotCombatEngine.DecrementPowerAt(ref s, rules, powerIdx);
        }
        return false;
    }

    private static void StampMasks(System.Text.StringBuilder text, in CombatHotState state, HotRules rules, byte ownerSlot)
    {
        for (int i = 0; i < state.PowerCount; i++)
        {
            var p = state.Powers[i];
            if (p.OwnerSlot == ownerSlot && Models.TryGetValue(rules.Powers[p.PowerDefId], out var model) && model.Kind == Kind.Melody)
                text.Append("/aa-melody=").Append(p.Aux0).Append('/').Append(p.Aux1);
        }
    }
}
