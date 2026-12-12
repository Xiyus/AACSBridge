using System.Reflection;
using System.Runtime.InteropServices;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class HotPatchScope
{
    private static readonly object Sync = new();
    [ThreadStatic] private static bool _installing;

    internal readonly struct Patches(Harmony owner, Type hooks, bool throwIfMissing = false)
    {
        private HarmonyMethod? Hook(string? name) => name == null ? null : new(hooks, name);

        internal void Add(Type target, string method, string? prefix = null, string? postfix = null,
            string? transpiler = null, string? finalizer = null)
        {
            var original = AccessTools.DeclaredMethod(target, method);
            if (throwIfMissing && original == null) throw new MissingMethodException(target.FullName, method);
            owner.Patch(original!, Hook(prefix), Hook(postfix), Hook(transpiler), finalizer: Hook(finalizer));
        }
    }

    internal static void Run(Harmony owner, Action install)
    {
        lock (Sync)
        {
            var compat = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "STS2-RitsuLib.Runtime")?
                .GetType("STS2RitsuLib.Patching.Compat.HarmonyInitSetterCompat");
            var target = compat?.GetMethod("ImportReferencePostfix", BindingFlags.Static | BindingFlags.NonPublic);
            if (_installing || target is null)
            {
                InstallOrRollback(owner, install);
                return;
            }

            var scope = new Harmony("AutoAnthonyCombatSolverBridge.HotKernel.RitsuImportScope");
            var prefix = AccessTools.DeclaredMethod(typeof(HotPatchScope), nameof(KeepReturnModifiers));
            try
            {
                scope.Patch(target, prefix: new HarmonyMethod(prefix));
                _installing = true;
                InstallOrRollback(owner, install);
            }
            finally
            {
                _installing = false;
                scope.Unpatch(target, prefix);
            }
        }
    }

    private static bool KeepReturnModifiers(MethodBase __0)
    {
        // RitsuLib repairs init setters by adding return modifiers to Cecil references.
        // DynamicMethod cannot resolve the modified reference for "ref readonly" returns.
        // Leave that single ABI shape to the stock importer while emitting our wrappers.
        if (!_installing || __0 is not MethodInfo method || !method.ReturnType.IsByRef) return true;
        var modifiers = method.ReturnParameter.GetRequiredCustomModifiers();
        return modifiers.Length != 1 || modifiers[0] != typeof(InAttribute)
            || method.ReturnParameter.GetOptionalCustomModifiers().Length != 0;
    }

    private static void InstallOrRollback(Harmony owner, Action install)
    {
        try { install(); }
        catch (Exception failure)
        {
            try { owner.UnpatchAll(owner.Id); }
            catch (Exception rollback) { throw new AggregateException("安装及还原预测补丁失败", failure, rollback); }
            throw;
        }
    }
}
