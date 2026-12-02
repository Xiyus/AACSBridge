using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthonyCombatSolverBridge.HotKernel;
using HarmonyLib;

internal static class PatchScopeChecks
{
    private static int _value = 1;
    private static ref readonly int ReadOnlyValue() => ref _value;
    private sealed record Example(int Value);

    internal static void InstallRitsuFixture()
    {
        // Run the shipped import/annotation logic. The game's final install message calls a
        // native Godot logger which is unavailable in the standalone .NET process.
        var runtime = Assembly.Load("STS2-RitsuLib.Runtime");
        var compat = runtime.GetType("STS2RitsuLib.Patching.Compat.HarmonyInitSetterCompat", true)!;
        var importerAccess = compat.GetNestedType("ImporterAccess", BindingFlags.NonPublic)!;
        var args = new object?[] { typeof(Harmony).Assembly, null };
        var access = AccessTools.DeclaredMethod(importerAccess, "TryCreate").Invoke(null, args)
            ?? throw new InvalidOperationException($"RitsuLib importer setup failed: {args[1]}");
        AccessTools.Field(compat, "_access").SetValue(null, access);
        var patch = AccessTools.DeclaredMethod(compat, "TryPatchImporter");
        var harmony = new Harmony("com.ritsukage.sts2-RitsuLib.harmony-init-setter-compat");
        foreach (var name in new[] { "MonoMod.Utils.MMReflectionImporter", "Mono.Cecil.DefaultReflectionImporter" })
        {
            var importer = typeof(Harmony).Assembly.GetType(name, true)!;
            if ((int)patch.Invoke(null, [harmony, access, importer, name])! != 1)
                throw new InvalidOperationException($"RitsuLib did not patch {name}.");
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        var readOnly = AccessTools.DeclaredMethod(typeof(PatchScopeChecks), nameof(ReadOnlyValue));
        var setter = typeof(Example).GetProperty(nameof(Example.Value))!.SetMethod!;
        bool HasIn() => ImportSignature(readOnly).Contains("System.Runtime.InteropServices.InAttribute", StringComparison.Ordinal);
        bool HasInit() => ImportSignature(setter).Contains("System.Runtime.CompilerServices.IsExternalInit", StringComparison.Ordinal);
        check(HasIn() && HasInit(), "real Ritsu importer preserves both original return modifiers");
        var owner = new Harmony("AutoAnthonyCombatSolverBridge.Tests.HotPatchScope");
        HotPatchScope.Run(owner, () =>
        {
            check(!HasIn() && HasInit(), "only readonly references use the stock importer during bridge installation");
            check(Task.Run(HasIn).GetAwaiter().GetResult(), "another thread retains the Ritsu importer during installation");
        });
        check(HasIn() && HasInit(), "successful installation restores the normal Ritsu importer");
        var failure = new InvalidOperationException("test partial bridge installation");
        try
        {
            HotPatchScope.Run(owner, () =>
            {
                owner.Patch(AccessTools.DeclaredMethod(typeof(PatchScopeChecks), nameof(Value)),
                    postfix: new HarmonyMethod(typeof(PatchScopeChecks), nameof(OverrideValue)));
                check(Value() == 2, "the partially installed test patch is active before rollback");
                throw failure;
            });
            throw new InvalidOperationException("Failed installation unexpectedly succeeded.");
        }
        catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { }
        check(Value() == 1 && HasIn() && HasInit(), "failed installation restores both the owner patches and Ritsu importer");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Value() => 1;

    private static void OverrideValue(ref int __result) => __result = 2;

    private static string ImportSignature(MethodInfo method)
    {
        var assembly = typeof(Harmony).Assembly;
        var type = assembly.GetType("Mono.Cecil.ModuleDefinition", true)!;
        var kind = assembly.GetType("Mono.Cecil.ModuleKind", true)!;
        using var module = (IDisposable)type.GetMethod("CreateModule", [typeof(string), kind])!
            .Invoke(null, ["PatchScopeChecks", Enum.Parse(kind, "Dll")])!;
        var importerType = assembly.GetType("MonoMod.Utils.MMReflectionImporter", true)!;
        var importer = Activator.CreateInstance(importerType, module);
        var context = assembly.GetType("Mono.Cecil.IGenericParameterProvider", true)!;
        var reference = importerType.GetMethod("ImportReference", [typeof(MethodBase), context])!.Invoke(importer, [method, null]);
        return reference!.ToString()!;
    }
}
