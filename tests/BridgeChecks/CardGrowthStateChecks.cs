using System.Reflection;
using System.Text;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

internal static class CardGrowthStateChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var growth = typeof(ChaosCardModel).GetProperty("OperationDamageGrowth");
        var solver = Assembly.Load("CombatSolver");
        var bridge = typeof(CompatibilityGuard).Assembly;
        var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var capture = solver.GetType("CombatSolver.CombatBeamSolver")!
            .GetMethod("CaptureCardStateFingerprintForTesting", BindingFlags.Static | BindingFlags.NonPublic)!;
        var append = solver.GetType("CombatSolver.ContinuationStamp")!
            .GetMethod("AppendCard", BindingFlags.Static | BindingFlags.NonPublic)!;
        GeneratorOperation Damage() => new("N:AllD", OperationScope.NonTargeted, "unused", new Dictionary<string, int>(), RuntimeSpec:
            new(1, "deal_damage", "all", "all_enemies", "none", "none", "any", [], [new("damage", 5)]));
        GeneratorOperation Increase() => new("CL:IncreaseRollingDamage", OperationScope.Modifier, "unused", new Dictionary<string, int>(), RuntimeSpec:
            new(1, "template_modifier", "cl_increaserollingdamage", "self", "none", "none", "any", [], [new("amount", 3)]));
        var card = TestChaosCard.Create([Damage(), Increase(), Damage(), Increase()]);
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
        typeof(AbstractModel).GetField("<Id>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(card, new ModelId("CARD", "AA_GROWTH_FIXTURE"));
        foreach (var field in typeof(ChaosCardModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                     .Where(field => field.FieldType == typeof(string))) field.SetValue(card, "");
        typeof(CardModel).GetField("_dynamicVars", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(card, new DynamicVarSet([]));
        var temporaryStarCosts = typeof(CardModel).GetField("_temporaryStarCosts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        temporaryStarCosts.SetValue(card, Activator.CreateInstance(temporaryStarCosts.FieldType));
        var predicted = Activator.CreateInstance(predictedType, [card, card])!;
        object Fingerprint() => capture.Invoke(null, [predicted])!;
        string Stamp()
        {
            var text = new StringBuilder();
            append.Invoke(null, append.GetParameters().Length == 4 ? [text, card, false, null] : [text, card, false]);
            return text.ToString();
        }
        growth?.SetValue(card, Array.Empty<int>());
        var originalFingerprint = Fingerprint();
        var originalStamp = Stamp();
        var ready = BridgeBootstrap.IsReady;
        var harmony = new Harmony("aa_bridge_card_growth_state_checks");
        try
        {
            foreach (var name in new[] { "ChaosCardGrowthFingerprintPatch", "ChaosCardGrowthContinuationPatch" })
            {
                var patch = bridge.GetType("AutoAnthonyCombatSolverBridge.Patches." + name, throwOnError: true)!;
                check(harmony.CreateClassProcessor(patch).Patch() is { Count: > 0 },
                    name + " installs on the native solver method");
            }
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, true);
            check(Equals(originalFingerprint, Fingerprint()) && originalStamp == Stamp(),
                "empty card growth preserves the native fingerprint and continuation");
            card.ExtraDamage = 3;
            check(!Equals(originalFingerprint, Fingerprint()) && originalStamp != Stamp(),
                "host-card damage growth changes search and continuation even without operation growth");
            var damageFingerprint = Fingerprint();
            var damageStamp = Stamp();
            card.ExtraBlock = 3;
            check(!Equals(damageFingerprint, Fingerprint()) && damageStamp != Stamp(),
                "host-card block growth is distinguished from damage growth");
            card.ExtraDamage = card.ExtraBlock = 0;
            var aim = typeof(ChaosCardModel).GetProperty("ExtraAim");
            if (aim is not null)
            {
                aim.SetValue(card, 2);
                check(!Equals(originalFingerprint, Fingerprint()) && originalStamp != Stamp(),
                    "host aim growth changes the search key and continuation stamp");
                aim.SetValue(card, 0);
                var replace = typeof(ChaosCardModel).GetMethod("SetPostPlayTransformation", BindingFlags.Instance | BindingFlags.NonPublic)!;
                replace.Invoke(card, [System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MegaCrit.Sts2.Core.Models.Cards.Sadness))]);
                check(!Equals(originalFingerprint, Fingerprint()) && originalStamp != Stamp(),
                    "pending Sadness transformation changes search and continuation");
                replace.Invoke(card, [null]);
                foreach (var name in new[] { "_requestedPostPlayPile", "_postPlayExhaustMovePile" })
                {
                    var field = typeof(ChaosCardModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
                    field.SetValue(card, MegaCrit.Sts2.Core.Entities.Cards.PileType.Draw);
                    check(!Equals(originalFingerprint, Fingerprint()) && originalStamp != Stamp(),
                        "pending movement changes search and continuation: " + name);
                    field.SetValue(card, null);
                }
            }
            if (growth is not null)
            {
                growth.SetValue(card, new[] { 0, 3, 2, 5 });
                var firstFingerprint = Fingerprint();
                var firstStamp = Stamp();
                growth.SetValue(card, new[] { 0, 3, 2, 6 });
                check(!Equals(firstFingerprint, Fingerprint()),
                    "secondary card damage growth changes the production search fingerprint");
                check(firstStamp != Stamp(), "secondary card damage growth changes the native continuation stamp");
            }

            var cache = predictedType.GetMethod("SetCachedFingerprint", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var readCache = predictedType.GetMethod("TryGetCachedFingerprint", BindingFlags.Instance | BindingFlags.NonPublic)!;
            cache.Invoke(predicted, [1UL, 2UL]);
            check((bool)readCache.Invoke(predicted, [0UL, 0UL])!, "card fingerprint cache fixture is populated");
            _ = predictedType.GetProperty("MutablePreview")!.GetValue(predicted);
            check(!(bool)readCache.Invoke(predicted, [0UL, 0UL])!, "mutable preview access invalidates cached card growth fingerprints");

            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, false);
            check(Equals(originalFingerprint, Fingerprint()) && originalStamp == Stamp(),
                "disabled bridge does not extend card fingerprints or continuation stamps");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, ready);
        }
    }
}
