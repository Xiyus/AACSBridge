using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using CombatSolver;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

internal static class BackendChecks
{
    internal static void CheckCapturedDefinition(HotCardDef imported, Action<bool, string> check)
    {
        var state = new CombatState();
        var rules = Empty<HotRules>();
        var snapshot = Empty<CombatRootSnapshot>();
        typeof(HotRules).GetProperty(nameof(HotRules.Cards))!.SetValue(rules, new[] { imported });
        AccessTools.Field(typeof(CombatRootSnapshot), "<HotRoot>k__BackingField")
            .SetValue(snapshot, new HotRootBundle(rules, default, null));
        BackendGate.RecordCapturedRoot(state, snapshot);
        var result = RustKernelEligibilityResult.Eligible();
        BackendGate.RestrictRustEligibility(state, ref result);
        check(!result.IsEligible && result.FailureCode == "model_unmapped"
            && result.Detail!.Contains(imported.Entry, StringComparison.Ordinal),
            "pooled or historical generated definition forces managed search even outside Rust's live gate");
        var prior = RustKernelEligibilityResult.Ineligible("partial_unlocks", "existing solver exclusion");
        result = prior;
        BackendGate.RestrictRustEligibility(state, ref result);
        check(result == prior, "an existing native exclusion retains its reason");
        typeof(HotRules).GetProperty(nameof(HotRules.Cards))!.SetValue(rules, Array.Empty<HotCardDef>());
        BackendGate.RecordCapturedRoot(state, snapshot);
        result = RustKernelEligibilityResult.Eligible();
        BackendGate.RestrictRustEligibility(state, ref result);
        check(result.IsEligible, "recapturing a vanilla root restores its own Rust eligibility");
    }

    internal static void Run(Action<bool, string> check)
    {
        var stockGate = AccessTools.Method("CombatSolver.HotKernel.VanillaRootGate:ValidateVanillaOnly")
            .CreateDelegate<Action<CombatState>>();
        var buildRoot = AccessTools.Method("CombatSolver.HotKernel.HotRootBuilder:BuildFromLive");
        var card = Empty<ChaosCard000>();
        var held = Hold(card);
        var harmony = new Harmony("AutoAnthonyCombatSolverBridge.Tests.BackendGate");
        var admitted = true;
        var calls = 0;
        try
        {
            HotPatchScope.Run(harmony, () => BackendGate.Install(harmony, candidate =>
            {
                calls++;
                return admitted && ReferenceEquals(candidate, card);
            }));
            check(FailedAt(() => stockGate(held), "card", nameof(ChaosCard000)) && calls == 0,
                "Rust's stock root gate still rejects a Nightmare-held generated card");
            BackendGate.ValidateManagedRoot(held);
            check(calls == 1, "managed gate checks the exact generated card held by a vanilla power");
            admitted = false;
            check(FailedAt(() => BackendGate.ValidateManagedRoot(held), "card", nameof(ChaosCard000)),
                "managed gate rejects an unsupported generated card");
            admitted = true;
            check(FailedAt(() => stockGate(held), "card", nameof(ChaosCard000)) && calls == 2,
                "failed managed validation leaves the stock gate intact");

            var mixed = Hold(card, Empty<ChaosCompositePower>());
            check(FailedAt(() => buildRoot.Invoke(null, [mixed]), "power", nameof(ChaosCompositePower)) && calls == 3,
                "real managed root admits the checked card then rejects an unmodelled power");
            check(FailedAt(() => stockGate(mixed), "card", nameof(ChaosCard000)) && calls == 3,
                "stock validation of that same mixed root still stops at the generated card");
            BackendGate.ValidateManagedRoot(Hold(Empty<StrikeIronclad>()));
            check(calls == 3, "vanilla cards use the original model checks");
        }
        finally
        {
            HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id));
        }
    }

    private static CombatState Hold(CardModel card, params PowerModel[] following)
    {
        var combat = new CombatState();
        var nightmare = Empty<NightmarePower>();
        var dataType = typeof(NightmarePower).GetNestedType("Data", BindingFlags.NonPublic)!;
        var data = RuntimeHelpers.GetUninitializedObject(dataType);
        dataType.GetField("selectedCard")!.SetValue(data, card);
        AccessTools.Field(typeof(PowerModel), "_internalData").SetValue(nightmare, data);
        var creature = Empty<Creature>();
        AccessTools.Field(typeof(Creature), "_powers").SetValue(creature, new List<PowerModel> { nightmare });
        ((List<PowerModel>)creature.Powers).AddRange(following);
        ((List<Creature>)combat.Enemies).Add(creature);
        return combat;
    }

    private static bool FailedAt(Action action, string scope, string typeName)
    {
        try { action(); }
        catch (Exception error)
        {
            var cause = error.GetBaseException();
            if (cause.GetType().FullName != "CombatSolver.IncompatibleGameplayModException") throw;
            return (string?)cause.GetType().GetProperty("Scope")!.GetValue(cause) == scope
                && cause.Message.Contains(typeName, StringComparison.Ordinal);
        }
        return false;
    }

    private static T Empty<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
}
