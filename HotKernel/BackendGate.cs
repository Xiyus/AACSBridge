using System.Reflection;
using System.Runtime.Loader;
using AutoAnthony;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class BackendGate
{
    private static Func<ChaosCardModel, bool>? _canImport;

    // Only the synchronous managed root walk may admit reviewed mod models.
    [ThreadStatic] private static bool _managedValidation;

    internal static void Install(Harmony harmony, Func<ChaosCardModel, bool> canImport)
    {
        ArgumentNullException.ThrowIfNull(canImport);
        var checkModel = Target(typeof(VanillaRootGate), "CheckModel",
            [typeof(AbstractModel), typeof(string)]);
        var buildRoot = Target(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive),
            [typeof(CombatState)]);
        harmony.Patch(checkModel, prefix: new HarmonyMethod(typeof(BackendGate), nameof(CheckModelPrefix)));
        harmony.Patch(buildRoot, transpiler: new HarmonyMethod(typeof(BackendGate), nameof(RouteManagedValidation)));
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
        if (!_managedValidation || _canImport is null) return true;

        // Compilation may inspect mod code. Any nested call to the stock validator must
        // retain its normal semantics, including on the same thread.
        _managedValidation = false;
        try
        {
            return (__1, __0) switch
            {
                ("card", ChaosCardModel card) => !_canImport(card),
                ("card", AncientFuel) => false,
                ("power", ChaosCompositePower power) => !ChaosTurnRules.CanImport(power),
                ("power", PowerModel power) when ChaosAuxPowers.CanImport(power) => false,
                _ => true
            };
        }
        finally { _managedValidation = true; }
    }
}
