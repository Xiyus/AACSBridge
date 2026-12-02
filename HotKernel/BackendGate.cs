using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AutoAnthony;
using CombatSolver;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class BackendGate
{
    private static Func<ChaosCardModel, bool>? _canImport;
    private static readonly ConditionalWeakTable<CombatState, string> ImportedRoots = new();

    // Root capture and the vanilla model walk are synchronous. Limit permission to this walk
    // so the Rust eligibility probe can still run the very same vanilla validator.
    [ThreadStatic] private static bool _managedValidation;

    internal static void Install(Harmony harmony, Func<ChaosCardModel, bool> canImport)
    {
        ArgumentNullException.ThrowIfNull(canImport);
        var checkModel = Target(typeof(VanillaRootGate), "CheckModel",
            [typeof(AbstractModel), typeof(string)]);
        var buildRoot = Target(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive),
            [typeof(CombatState)]);
        var capture = Target(typeof(CombatRootSnapshot), nameof(CombatRootSnapshot.Capture));
        var assess = Target(typeof(InCombatRustKernelEligibility), nameof(InCombatRustKernelEligibility.AssessHostEligibility));
        harmony.Patch(checkModel, prefix: new HarmonyMethod(typeof(BackendGate), nameof(CheckModelPrefix)));
        harmony.Patch(buildRoot, transpiler: new HarmonyMethod(typeof(BackendGate), nameof(RouteManagedValidation)));
        harmony.Patch(capture, postfix: new HarmonyMethod(typeof(BackendGate), nameof(RecordCapturedRoot)));
        harmony.Patch(assess, postfix: new HarmonyMethod(typeof(BackendGate), nameof(RestrictRustEligibility)));
        _canImport = canImport;
    }

    private static MethodInfo Target(Type owner, string name, Type[]? parameters = null)
    {
        if (AccessTools.DeclaredMethod(owner, name, parameters) is { } method) return method;
        static string Identity(Type type) => $"{type.FullName} [{type.Assembly.GetName().Name}, {AssemblyLoadContext.GetLoadContext(type.Assembly)}]";
        var requested = parameters == null ? "*" : string.Join(", ", parameters.Select(Identity));
        var candidates = AccessTools.GetDeclaredMethods(owner).Where(m => m.Name == name)
            .Select(m => string.Join(", ", m.GetParameters().Select(p => Identity(p.ParameterType))));
        throw new MissingMethodException($"{Identity(owner)}.{name}({requested}); available signatures: {string.Join(" | ", candidates)}");
    }

    private static IEnumerable<CodeInstruction> RouteManagedValidation(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo stock = ((Action<CombatState>)VanillaRootGate.ValidateVanillaOnly).Method;
        MethodInfo managed = ((Action<CombatState>)ValidateManagedRoot).Method;
        var replacements = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(stock))
            {
                instruction.operand = managed;
                replacements++;
            }
            yield return instruction;
        }
        if (replacements != 1)
            throw new InvalidOperationException($"Expected one vanilla model check in HotRootBuilder.BuildFromLive, found {replacements}.");
    }

    internal static void ValidateManagedRoot(CombatState state)
    {
        var previous = _managedValidation;
        _managedValidation = true;
        try { VanillaRootGate.ValidateVanillaOnly(state); }
        finally { _managedValidation = previous; }
    }

    private static bool CheckModelPrefix(AbstractModel? __0, string __1)
    {
        if (!_managedValidation || __1 != "card" || __0 is not ChaosCardModel card || _canImport is null)
            return true;

        // Compilation may inspect mod code. Any nested call to the stock validator must
        // retain its normal semantics, including on the same thread.
        _managedValidation = false;
        try { return !_canImport(card); }
        finally { _managedValidation = true; }
    }

    // The live Rust probe does not enumerate every generator pool or retained history card.
    // Capture runs on the main thread, including when the controller reuses a prebuilt root.
    internal static void RecordCapturedRoot(CombatState state, CombatRootSnapshot __result)
    {
        var imported = Array.Find(__result.HotRoot.Rules.Cards, ChaosHotImport.IsImported);
        if (imported is null)
            ImportedRoots.Remove(state);
        else
            ImportedRoots.AddOrUpdate(state, imported.Entry);
    }

    internal static void RestrictRustEligibility(CombatState state, ref RustKernelEligibilityResult __result)
    {
        if (__result.IsEligible && ImportedRoots.TryGetValue(state, out var entry))
            __result = RustKernelEligibilityResult.Ineligible("model_unmapped", $"AutoAnthony card {entry} requires the C# HotKernel.");
    }
}
