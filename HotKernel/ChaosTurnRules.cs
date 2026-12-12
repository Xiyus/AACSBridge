using System.Runtime.CompilerServices;
using System.Text;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal sealed record ChaosTurnProgram(HotHookMask Hook, bool Once, string Event = "", int Root = -1,
    HotCombatSide? ExpiresAfter = null, bool DrawsCapturedX = false, int Threshold = 1,
    ChaosHotProgram? Payoff = null, bool NeedsEnemy = false, HotCustomCardId Derivative = default, HotOrbId Orb = default,
    ChaosTurnProgram[]? Additional = null, ChaosCombatRule[]? Rules = null, bool UsesSourceCard = false, ChaosTurnProgram[]? Piles = null,
    bool CapturesStarX = false, int[]? OriginalIndices = null, IReadOnlyDictionary<int,ChaosTurnProgram>? Nested = null, bool Permanent = true,
    GeneratedCard? Definition = null)
{
    internal HotHookMask Listeners => LocalListeners | (Additional?.Aggregate(HotHookMask.None, (v,n) => v | n.LocalListeners) ?? 0)
        | ChaosCombatRules.Listeners(Rules) | (Root >= 0 ? HotHookMask.BeforeTurnEnd | HotHookMask.BeforeSideTurnStart : 0);
    private HotHookMask LocalListeners => (Hook == HotHookMask.AfterPlayerTurnStartEarly ? HotHookMask.AfterSideTurnStart : Hook)
        | (ExpiresAfter.HasValue ? HotHookMask.AfterTurnEnd : 0)
        | (Event == "next_shot_kills" ? HotHookMask.BeforeAttack | HotHookMask.AfterAttack | HotHookMask.AfterCardPlayed : 0)
        | (Event == "stars_spent_or_gained" ? HotHookMask.AfterCardPlayed : 0)
        | (Event is "cards_played_this_turn_threshold" or "first_status_drawn_each_turn" or "first_attack_or_skill_each_turn"
            or "first_zero_cost_attack_played_each_turn" or "first_arrow_dislodged_each_turn" or "all_melodies_gained"
            ? HotHookMask.BeforeSideTurnStart : 0);
    internal IEnumerable<ChaosTurnProgram> Nodes()
    {
        if (Root >= 0) yield return this;
        if (Additional != null) foreach (var node in Additional) yield return node;
    }
}


internal static partial class ChaosTurnRules
{
    private sealed record Forms(ushort PowerId, ChaosTurnProgram? Base, ChaosTurnProgram? Plus, Dictionary<int,ushort> NestedIds,
        CaptureSlot[] Slots)
    {
        internal readonly List<Frame> Frames = [new()];
        internal readonly Dictionary<Frame,int> Ids = new() { [new()] = 0 };
        internal readonly List<(string Key,bool Plus,ChaosHotProgram Program)> Captured = [];
        internal readonly Dictionary<(bool Plus,string Key),int> CapturedIds = [];
        internal readonly Dictionary<(bool Plus,string Key),GeneratedCard> Definitions = [];
        internal ChaosTurnProgram? Program(bool plus,int activation,int snapshot=0)
        {
            var root=plus ? Plus : Base;
            if(snapshot>0) lock(Captured) root=Captured[snapshot-1].Program.Turns;
            return activation<0 ? root : root?.Nested?.GetValueOrDefault(activation);
        }
        internal ushort Id(int activation) => activation < 0 ? PowerId : NestedIds[activation];
    }
    private static readonly ConditionalWeakTable<HotCardDef, Forms> Sources = new();
    private static readonly ConditionalWeakTable<HotPowerDef, object> Powers = new();
    private static readonly ConditionalWeakTable<Context, Dictionary<(HotHookMask, PowerType), ushort>> Shapes = new();
    private static readonly object Registered = new();


    internal static void Capture(Context ctx, HotCardDef def, ChaosTurnProgram? basic, ChaosTurnProgram? plus, ChaosCardModel? source=null)
    {
        if (basic == null && plus == null) return;
        string entry = ModelDb.GetId(typeof(ChaosCompositePower)).Entry;
        var table = Shapes.GetOrCreateValue(ctx);
        ushort Register(ChaosTurnProgram? normal,ChaosTurnProgram? upgraded)
        {
            var mask = (normal?.Listeners ?? 0) | (upgraded?.Listeners ?? 0);
            var type = IsDebuff(normal) || IsDebuff(upgraded) ? PowerType.Debuff : PowerType.Buff;
            if (table.TryGetValue((mask,type),out var existing))
            {
                if (!IsRegistered(ctx.Powers[existing])) throw new HotCapacityExceededException("AA composite power definition conflict");
                return existing;
            }
            var id = checked((ushort)ctx.Powers.Count);
            var d = new HotPowerDef { DefId = id, Entry = entry, Type = type, InstanceType = PowerInstanceType.Instanced,
                StackType = (PowerStackType)2, HookMask = mask,
                OrderedVarNames = [], DefaultVarValues = [], CanHealPlayer = false, HasRelevantTurnStartAmount = false,
                HasRelevantSkipDurationTick = false, SetupWeight = 0 };
            ctx.Powers.Add(d);
            ctx.PowerDefIdByEntry.TryAdd(entry, id);
            table.Add((mask, type), id);
            Powers.Add(d, Registered);
            return id;
        }
        var nested = new Dictionary<int,ushort>();
        foreach (int activation in (basic?.Nested?.Keys ?? []).Concat(plus?.Nested?.Keys ?? []).Distinct())
            nested.Add(activation,Register(basic?.Nested?.GetValueOrDefault(activation),plus?.Nested?.GetValueOrDefault(activation)));
        Sources.Add(def, new(Register(basic,plus), basic, plus,nested,CaptureSlots((basic ?? plus)!.Definition,source)));
    }

    internal static bool IsRegistered(HotPowerDef def) => Powers.TryGetValue(def, out _);
    private static bool IsDebuff(ChaosTurnProgram? turn) => turn?.Rules?.Any(r => r.Kind == CombatRuleKind.FatalHit) == true;

    internal static void Install(Harmony harmony)
    {
        InstallSignals(harmony);
        InstallTurnPhases(harmony);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "DispatchSinglePowerHook"),
            prefix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(Fire)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), "BuildLivePower"),
            prefix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(ImportLivePower)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), "BuildCard"),
            postfix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(ImportCardSnapshot)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendPowersForOwner"),
            postfix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(StampSources)));
        foreach (var method in new[] { nameof(HotCombatEngine.Step), nameof(HotCombatEngine.StepStartPlayerTurn),
            nameof(HotCombatEngine.StepEndTurnBeforePlayerStart) })
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), method),
                prefix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(ResetLimit)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.DispatchHooks)),
            prefix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(PhaseBoundary)),
            finalizer: new HarmonyMethod(typeof(ChaosTurnRules), nameof(RestoreOrdinals)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotMonsters), nameof(HotMonsters.ExecuteMonsterMove)),
            prefix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(ResetLimit)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRegentNecro), nameof(HotRegentNecro.TriggerExhaustedBombardments)),
            postfix: new HarmonyMethod(typeof(ChaosTurnRules), nameof(AutoPrePlay)));
    }
}
