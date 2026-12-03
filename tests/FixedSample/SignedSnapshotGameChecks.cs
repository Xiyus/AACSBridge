using System.Text.Json;
using System.Text.RegularExpressions;
using AutoAnthony;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;

public static partial class FixedSampleGameChecks
{
    private sealed record SignedSnapshotCase(int Operation, int Value, int Damage);
    private sealed record HotPayoff(string Snapshot, int Damage);
    private static HotPayoff? predictedArm, importedPower;
    private static string? signedEntry;
    private static int[]? nativeCaptured;

    private static void InstallSignedSnapshotChecks(Harmony h)
    {
        h.Patch(AccessTools.DeclaredMethod(typeof(CombatHistory), nameof(CombatHistory.CardPlayFinished)),
            postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(ImportArmedPower)));
        h.Patch(AccessTools.DeclaredMethod(typeof(CombatHistory), nameof(CombatHistory.DamageReceived)),
            postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(ObserveDelayedDamage)));
    }

    private static void WriteSigned(string stage, object result) =>
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-signed-snapshot.jsonl"),
            JsonSerializer.Serialize(new { stage, result }) + Environment.NewLine);

    private static void PredictSignedArm(HotRootBundle root)
    {
        if (signedEntry != null) return;
        var state = root.RootState;
        var cold = root.RootCold;
        var actions = new HotAction[512];
        int count = HotCombatEngine.EnumerateLegalActions(in state, cold, root.Rules, actions);
        foreach (var action in actions.AsSpan(0, count))
        {
            if (action.Kind != HotActionKind.PlayCard) continue;
            var source = state.Cards[action.SlotOrHandIdx];
            string entry = root.Rules.Cards[source.CardDefId].Entry;
            if (!entry.StartsWith("CHAOS_", StringComparison.Ordinal) || source.EnchId == 0) continue;
            signedEntry = entry;
            try
            {
                Advance(ref state, ref cold, root.Rules, new HotExecScratch(), action);
                predictedArm = SimulatePayoff(state, cold, root.Rules);
                WriteSigned("predictedArm", predictedArm);
            }
            catch (Exception e) { WriteSigned("armError", e.ToString()); }
            break;
        }
    }

    private static HotPayoff SimulatePayoff(CombatHotState state, HotColdSidecar? cold, HotRules rules)
    {
        var stamp = HotContinuationStamp.CaptureFromHot(in state, cold, rules);
        string snapshot = Regex.Match(stamp, @"\|aaVars(?:/\d+=-?\d+)+").Value;
        int initial = state.Enemies[0].Vital.CurrentHp + state.Enemies[0].Vital.Block;
        var args = new HotHookArgs { Side = HotCombatSide.Player };
        // The fixture has one enemy and one scheduled payoff at the next player-side start.
        HotCombatEngine.DispatchHooks(ref state, ref cold, rules, new HotExecScratch(), HotHookMask.AfterSideTurnStart, ref args);
        return new(snapshot, initial - state.Enemies[0].Vital.CurrentHp - state.Enemies[0].Vital.Block);
    }

    private static void ImportArmedPower(ICombatState combatState, CardPlay cardPlay)
    {
        if (nativeCaptured != null || cardPlay.Card.Id.Entry != signedEntry) return;
        try
        {
            var power = cardPlay.Player.Creature.Powers.OfType<ChaosCompositePower>().Single();
            nativeCaptured = power.CapturedOperationValues.ToArray();
            WriteSigned("nativeArm", nativeCaptured);
            var root = HotRootBuilder.BuildFromLive((CombatState)combatState);
            importedPower = SimulatePayoff(root.RootState, root.RootCold, root.Rules);
            WriteSigned("importedPower", importedPower);
        }
        catch (Exception e) { WriteSigned("importError", e.ToString()); }
    }

    private static void ObserveDelayedDamage(CardModel? cardSource, DamageResult result)
    {
        if (nativeCaptured == null || cardSource is not ChaosCardModel source || source.Id.Entry != signedEntry ||
            source.Owner.PlayerCombatState!.TurnNumber < 2) return;
        var expected = request!.SignedSnapshot!;
        var op = source.Generated.Operations[expected.Operation];
        int restored = source.DynamicVars[ChaosOperationVariables.Name(op, expected.Operation)].IntValue;
        int damage = result.TotalDamage + result.OverkillDamage;
        string pair = $"{expected.Operation}={expected.Value}";
        bool SnapshotMatches(HotPayoff? hot) => hot?.Damage == expected.Damage && hot.Snapshot.Split('/').Contains(pair);
        bool matches = nativeCaptured.Chunk(2).Any(p => p.Length == 2 && p[0] == expected.Operation && p[1] == expected.Value) &&
            restored == expected.Value && damage == expected.Damage && SnapshotMatches(predictedArm) && SnapshotMatches(importedPower);
        WriteSigned("nativePayoff", new { matches, expected, restored, damage, predictedArm, importedPower, nativeCaptured });
    }
}
