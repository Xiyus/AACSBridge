using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Orbs;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using Builder = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    private sealed class ChoiceRoot(Player player)
    {
        internal readonly Player Player = player;
        internal ushort[] Shoots = [];
        internal readonly Dictionary<ChaosFixedCard, GeneratorOperation> Derivatives = [];
        internal readonly Dictionary<ChaosFixedCard, HotCard> Prototypes = [];
        internal Dictionary<CardModel, ushort>? LiveUids;
    }

    [ThreadStatic] private static ChoiceRoot? root;
    [ThreadStatic] private static (HotRules? Rules, ushort Dupe, ushort Original) transientDupe;
    private static readonly ConditionalWeakTable<HotRules, ushort[]> shoots = new();
    private static readonly ConditionalWeakTable<HotRules, Dictionary<ChaosFixedCard, HotCard>> derivatives = new();
    private static readonly ConditionalWeakTable<HotRules, Dictionary<ushort, ushort>> dupeOrigins = new();

    internal static ushort[] ShootPool(HotRules rules) => shoots.TryGetValue(rules, out var ids) ? ids :
        throw new HotCapacityExceededException("AA's unlocked Fool Shoot pool has not been captured.");

    internal static void SetShootPool(HotRules rules, ushort[] ordered) => shoots.AddOrUpdate(rules, ordered);

    private static void InstallGenerationPools(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive)),
            prefix: new(typeof(ChaosChoices), nameof(BeginChoiceRoot)), postfix: new(typeof(ChaosChoices), nameof(InstallChoiceRoot)),
            finalizer: new(typeof(ChaosChoices), nameof(EndChoiceRoot)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Builder), nameof(Builder.PreRegisterPoolsAndTokens)),
            postfix: new(typeof(ChaosChoices), nameof(RegisterShootPool)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), nameof(HotRootBuilder.ImportLivePile)),
            postfix: new(typeof(ChaosChoices), nameof(CaptureLiveUids)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.TriggerNightmarePower)),
            prefix: new(typeof(ChaosChoices), nameof(ResolveNightmare)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.RunAutoPrePlayPhase)),
            transpiler: new(typeof(ChaosChoices), nameof(TraceHistoryDupe)));
        var channel = AccessTools.GetDeclaredMethods(typeof(HotCombatEngine)).Single(m =>
            m.Name == nameof(HotCombatEngine.ChannelOrb) && m.GetParameters()[4].ParameterType == typeof(byte));
        harmony.Patch(channel, transpiler: new(typeof(ChaosChoices), nameof(TraceChannel)));
    }

    private static void BeginChoiceRoot(CombatState state, out ChoiceRoot? __state)
    {
        __state = root;
        root = ChaosRunDefinitions.IsRunActive && LocalContext.GetMe(state) is { } player ? new(player) : null;
    }

    private static void EndChoiceRoot(ChoiceRoot? __state) => root = __state;

    private static void CaptureLiveUids(Dictionary<CardModel,ushort> cardToUid)
    {
        if (root != null) root.LiveUids = cardToUid;
    }

    private static int CloneOriginal(in CombatHotState s, HotRules rules, int selected)
    {
        ref readonly var chosen = ref s.Cards[selected];
        if ((chosen.Flags & HotCardFlags.IsDupe) == 0) return selected;
        if (DupeSourceUid(rules,in chosen) is not 0 and var original)
        {
            int actual = HotCombatEngine.FindCardIndexByUidAnyPile(in s, original);
            if (actual >= 0) return actual;
        }
        throw new HotCapacityExceededException("AA cannot locate the exact live original of a duplicated card to clone.");
    }

    private static ushort DupeSourceUid(HotRules rules, in HotCard card)
    {
        ushort saved = ChaosInstanceGrowth.DupeOrigin(rules.Cards[card.CardDefId], in card);
        if (saved != 0) return saved;
        if (ReferenceEquals(transientDupe.Rules, rules) && transientDupe.Dupe == card.CardUid) return transientDupe.Original;
        return dupeOrigins.TryGetValue(rules,out var origins) ? origins.GetValueOrDefault(card.CardUid) : (ushort)0;
    }

    private static IEnumerable<CodeInstruction> TraceHistoryDupe(IEnumerable<CodeInstruction> instructions)
    {
        var play = AccessTools.DeclaredMethod(typeof(HotCombatEngine),nameof(HotCombatEngine.AutoPlayTransientCard));
        int matches = 0;
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(play)) { yield return instruction; continue; }
            matches++;
            yield return CodeInstruction.LoadArgument(6).MoveLabelsFrom(instruction); // prevHcUid
            yield return CodeInstruction.Call(typeof(ChaosChoices),nameof(PlayHistoryDupe));
        }
        if (matches != 1) throw new InvalidOperationException("The native History Course duplicate call has changed.");
    }

    private static bool PlayHistoryDupe(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int targetEnemySlot, bool forceExhaust, ushort original)
    {
        var previous = transientDupe;
        transientDupe = (rules, card.CardUid, original);
        try { return HotCombatEngine.AutoPlayTransientCard(ref s, ref cold, rules, scratch, in card, targetEnemySlot, forceExhaust); }
        finally { transientDupe = previous; }
    }

    private static void RegisterShootPool(Builder __instance)
    {
        if (root is not { } captureRoot) return;
        var player = captureRoot.Player;
        var pool = ModelDb.Character<Fool>().CardPool;
        CardModel[] Candidates(CardPoolModel p) => CardFactory.FilterForCombat(p.GetUnlockedCards(player.UnlockState,
            player.RunState.CardMultiplayerConstraint).Where(ChaosOperationExecutor.CanBeRandomlyGeneratedInCombat))
            .Where(c => c.Tags.Contains(MegaCrit.Sts2.Core.Entities.Cards.CardTag.Shoot) && c.IsAllowedInRun(player.RunState)).ToArray();
        var options = Candidates(pool);
        if (options.Length == 0 && pool is not FoolCardPool) options = Candidates(ModelDb.CardPool<FoolCardPool>());
        captureRoot.Shoots = options.Select(c => ChaosHotImport.GetCanonical(__instance, c)).ToArray();
        if (ChaosRunDefinitions.AncientFuelActive) ChaosHotImport.GetCanonical(__instance, ModelDb.Card<AncientFuel>());
        foreach (var (token, op) in captureRoot.Derivatives)
        {
            var preview = ChaosDerivativeResolver.CreatePreview(op, token.Upgraded, token.Ancient);
            ushort next = 1;
            HotColdSidecar? cold = null;
            var prototype = HotRootBuilder.BuildCard(__instance, preview, null, 0, ref next, ref cold);
            if (cold != null) throw new HotCapacityExceededException("AA derived card requires per-instance overflow data.");
            captureRoot.Prototypes.Add(token, prototype);
        }
    }

    private static void InstallChoiceRoot(ref HotRootBundle __result)
    {
        if (root is not { } captureRoot) return;
        SetShootPool(__result.Rules, captureRoot.Shoots);
        derivatives.AddOrUpdate(__result.Rules, captureRoot.Prototypes);
        var state = __result.RootState;
        if (captureRoot.LiveUids is { } uids)
        {
            var origins = new Dictionary<ushort,ushort>();
            foreach (var (card, uid) in uids)
                if (card.IsDupe && card.DupeOf != null && uids.TryGetValue(card.DupeOf, out ushort original)) origins.Add(uid, original);
            if (origins.Count > 0) dupeOrigins.AddOrUpdate(__result.Rules, origins);
        }
        for (int i = 0; i < state.PowerCount; i++)
        {
            ref var power = ref state.Powers[i];
            if (__result.Rules.Powers[power.PowerDefId].PowerId == HotPowerId.NightmarePower && power.AuxCardUid == 0 && power.Aux0 >= 0)
                power.Aux1 = 1;
        }
        foreach (var entry in CombatManager.Instance.History.Entries.OfType<OrbChanneledEntry>())
        {
            if (entry.Actor != captureRoot.Player.Creature) continue;
            var id = entry.Orb switch { FrostOrb => HotOrbId.Frost, DarkOrb => HotOrbId.Dark, PlasmaOrb => HotOrbId.Plasma,
                GlassOrb => HotOrbId.Glass, _ => HotOrbId.None };
            RecordChannel(ref state, id);
        }
        __result = __result with { RootState = state };
    }

    private static IEnumerable<CodeInstruction> TraceChannel(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var history = AccessTools.Field(typeof(CombatHotState), nameof(CombatHotState.HistoryLightningChannels));
        int addr = code.FindIndex(x => Equals(x.operand, history));
        int idx = addr < 0 ? -1 : code.FindIndex(addr, x => x.StoresField(history) || x.opcode == OpCodes.Stind_I4);
        if (idx < 0 || idx + 1 >= code.Count) throw new InvalidOperationException("Hot orb channel history changed.");
        for (int i = 0; i < code.Count; i++)
        {
            var instruction = code[i];
            if (i == idx + 1)
            {
                yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(instruction);
                yield return CodeInstruction.LoadArgument(2);
                yield return CodeInstruction.LoadArgument(4);
                yield return CodeInstruction.Call(typeof(ChaosChoices), nameof(RecordChannelType));
            }
            yield return instruction;
        }
    }

    private static void RecordChannelType(ref CombatHotState s, HotRules rules, byte id) => RecordChannel(ref s, HotCombatEngine.GetOrbId(rules, id));

    private static void RecordChannel(ref CombatHotState s, HotOrbId id)
    {
        if (id is >= HotOrbId.Frost and <= HotOrbId.Glass) s.Counters[36 + id - HotOrbId.Frost]++;
    }

    internal static int PreviousChannels(in CombatHotState s, HotOrbId id) => id == HotOrbId.Lightning
        ? s.HistoryLightningChannels : s.Counters[36 + id - HotOrbId.Frost];
}
