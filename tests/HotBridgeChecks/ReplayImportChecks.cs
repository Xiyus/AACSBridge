using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

internal static class ReplayImportChecks
{
    private static ChaosDefectCard011? canonical;

    // Supply the run's canonical slot without initializing the Godot model database.
    private static bool CanonicalSlot(GeneratedCharacter character, int slot, ref CardModel __result)
    {
        if (canonical == null || character != GeneratedCharacter.Defect || slot != 11) return true;
        __result = canonical;
        return false;
    }

    internal static void Run(Action<bool,string> check, Context ctx, HotRules rules, CombatHotState initial,
        GeneratedCard sample, Func<GeneratedCard,ushort> install)
    {
        var fixture = new Harmony("AACS.Tests.FirstReplayImport");
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        AccessTools.Field(typeof(Player), "<Creature>k__BackingField").SetValue(player, owner);
        AccessTools.Field(typeof(Player), "<Deck>k__BackingField").SetValue(player, new CardPile(PileType.Deck));
        var played = (ChaosDefectCard011)RuntimeHelpers.GetUninitializedObject(typeof(ChaosDefectCard011));
        played._editorDefinition = sample;
        AccessTools.Property(typeof(AbstractModel), nameof(AbstractModel.IsMutable)).SetValue(played, true);
        played.Owner = player;
        var fixedReplay = ChoiceChecks.Amount(ChoiceChecks.Atom("D:ReplayEventCard"), 2) with {
            Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
        var source = sample with { Operations = [sample.Operations[0], sample.Operations[1], fixedReplay, sample.Operations[2]],
            Upgrade = new(-1, [new(CardUpgradeKind.IncreaseAllX, Delta:1)], "", [], "") };
        ushort id = install(source);
        canonical = (ChaosDefectCard011)RuntimeHelpers.GetUninitializedObject(typeof(ChaosDefectCard011));
        canonical._editorDefinition = source;
        AccessTools.Field(typeof(AbstractModel), "<Id>k__BackingField").SetValue(canonical, new ModelId("CARD", rules.Cards[id].Entry));
        ctx.CardDefIdByEntry.Add(canonical.Id.Entry, id);
        try
        {
            HotPatchScope.Run(fixture, () => fixture.Patch(AccessTools.DeclaredMethod(typeof(ChaosCardRegistry),
                nameof(ChaosCardRegistry.Canonical), [typeof(GeneratedCharacter),typeof(int)]),
                prefix: new(typeof(ReplayImportChecks), nameof(CanonicalSlot))));
            var saved = new ChaosCompositePower { _character = GeneratedCharacter.Defect, _slot = 11, _permanent = true,
                _sourceUpgraded = true, _specialXValue = 5, _resolvedEnergyXValue = 2, _capturedOperationValues = [2,9],
                _cachedDefinition = new(11, source, "", "", "", "", "") };
            AccessTools.Property(typeof(AbstractModel), nameof(AbstractModel.IsMutable)).SetValue(saved, true);
            AccessTools.Field(typeof(PowerModel), "_amount").SetValue(saved, 1);
            AccessTools.Field(typeof(PowerModel), "_applier").SetValue(saved, owner);
            AccessTools.Field(typeof(PowerModel), "_owner").SetValue(saved, owner);
            foreach (bool ready in new[] { true, false })
            {
                saved._firstCardReplayAvailable = ready;
                var state = initial;
                HotColdSidecar? cold = null;
                ushort nextUid = state.NextCardUid;
                state.Powers[0] = HotRootBuilder.BuildLivePower(ctx, null!, saved, 0, 0, [], [], [], ref state, ref nextUid, ref cold);
                state.PowerCount = 1;
                state.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in state, rules);
                var args = new HotHookArgs { ActorSlot = 0, CardDefId = 1, CardUid = 10, PlayCount = 1 };
                var scratch = new HotExecScratch();
                int native = saved.ModifyCardPlayCount(played, null, 1);
                HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.ModifyCardPlayCount, ref args);
                check(native == (ready ? 9 : 1) && args.PlayCount == native,
                    $"a live composite with ready={ready} uses its saved SpecialX, printed offset and fixed replay despite a captured 9");
                args.PlayCount = 1;
                args.Side = HotCombatSide.Player;
                HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.BeforeSideTurnStart, ref args);
                HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.ModifyCardPlayCount, ref args);
                check(args.PlayCount == 9, "a reimported replay power recharges with its saved source values");
            }
            CheckSavedDamage(check, ctx, rules, initial, sample, install, saved, played);
        }
        finally
        {
            canonical = null;
            HotPatchScope.Run(fixture, () => fixture.UnpatchAll(fixture.Id));
        }
    }

    private static void CheckSavedDamage(Action<bool,string> check, Context ctx, HotRules rules, CombatHotState initial,
        GeneratedCard sample, Func<GeneratedCard,ushort> install, ChaosCompositePower saved, ChaosCardModel temporary)
    {
        GeneratorOperation Linked(string template) => ChoiceChecks.Atom(template) with {
            Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
        var source = sample with { Cost = 1, Type = GeneratedCardType.Power,
            Operations = [ChoiceChecks.Atom("A:turnStart"), Linked("N:AllD"), Linked("CL:IncreaseRollingDamage"), Linked("N:B")],
            Upgrade = new(1, [new(CardUpgradeKind.IncreaseNumber, OperationIndex:1, Delta:3, ValueSlotId:"damage")], "", [], "") };
        ushort id = install(source);
        canonical!._editorDefinition = temporary._editorDefinition = source;
        AccessTools.Field(typeof(AbstractModel), "<Id>k__BackingField").SetValue(canonical, new ModelId("CARD", rules.Cards[id].Entry));
        ctx.CardDefIdByEntry.Add(canonical.Id.Entry, id);
        temporary._capturedExternalDamageBonuses = [];
        saved._cachedDefinition = new(11, source, "", "", "", "", "");
        saved.CapturedOperationValues = [3, -2];
        check(!ChaosTurnRules.CanImport(saved), "a negative saved Block stays outside the signed base-damage import path");
        saved.CapturedOperationValues = [-1, 4];
        check(!ChaosTurnRules.CanImport(saved), "negative operation indices retain AA's separate external-bonus meaning");

        var stamps = new HashSet<string>();
        foreach (var (plus, damage, growth) in new[] { (false, -1, 8), (true, -5, 8), (false, -65_537, 65_546) })
        {
            saved.SourceUpgraded = plus;
            saved.RollingDamageGrowth = [1, growth];
            saved.CapturedOperationValues = [1, damage];
            AccessTools.Property(typeof(CardModel), nameof(CardModel.CurrentUpgradeLevel)).SetValue(temporary, plus ? 1 : 0);
            temporary.ApplyCapturedOperationValues(saved.CapturedOperationValues);
            temporary.OperationDamageGrowth = saved.RollingDamageGrowth;
            check(ChaosTurnRules.HasLiveSnapshot(temporary) && ChaosTurnRules.LiveSnapshotStamp(temporary).Contains($"/1={damage}"),
                "the restored card preserves its signed DynamicVar before it arms another effect");
            int nativeBase = temporary.OperationAmount(1);
            int baseHits = ChaosOperationExecutor.TryGetRuntimeSpecValue(temporary, 1, source.Operations[1].RuntimeSpec!, "hits", out int hits) ? hits : 1;
            var native = ChaosOperationExecutor.DamageAndHits(temporary, nativeBase, new ChaosExecutionState(), baseHits, 1);
            check(nativeBase == damage && saved.EffectiveOperationAmount(1, 99) == damage && native.Damage == damage + growth,
                $"AA restores signed base damage {damage} on form {plus} before applying saved growth");
            check(ChaosTurnRules.CanImport(saved), $"the root importer accepts saved base damage {damage} on form {plus}");
            var state = initial;
            state.Enemies[0].Vital.CurrentHp = state.Enemies[0].Vital.MaxHp = 100;
            HotColdSidecar? cold = null;
            ushort nextUid = state.NextCardUid;
            state.Powers[0] = HotRootBuilder.BuildLivePower(ctx, null!, saved, 0, 0, [], [], [], ref state, ref nextUid, ref cold);
            state.PowerCount = 1;
            state.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in state, rules);
            var stamp = new System.Text.StringBuilder();
            AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendPowersForOwner")
                .Invoke(null, [stamp, state, cold, rules, (byte)0, 1u]);
            check(stamp.ToString().Contains($"|aaVars/1={damage}/g1={growth}") && stamps.Add(stamp.ToString()),
                $"the restored power stamp distinguishes signed base damage {damage} from its growth");
            var sibling = state;
            var args = new HotHookArgs { Side = HotCombatSide.Player };
            var scratch = new HotExecScratch();
            int expectedHp = 100 - (int)native.Damage * native.Hits;
            HotCombatEngine.DispatchHooks(ref state, ref cold, rules, scratch, HotHookMask.AfterSideTurnStart, ref args);
            check(state.Enemies[0].Vital.CurrentHp == expectedHp && sibling.Enemies[0].Vital.CurrentHp == 100 &&
                ChaosTurnRules.RollingDamage(in sibling, rules, sibling.Powers[0].AmountOnTurnStart, 1) == growth,
                $"triggering imported base damage {damage} with growth matches AA and preserves the sibling state");
            HotCombatEngine.DispatchHooks(ref sibling, ref cold, rules, scratch, HotHookMask.AfterSideTurnStart, ref args);
            check(sibling.Enemies[0].Vital.CurrentHp == expectedHp && sibling.Powers[0].Aux1 == state.Powers[0].Aux1,
                "triggering the other search branch independently produces the same damage and growth");
        }
    }
}
