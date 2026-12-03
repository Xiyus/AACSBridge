using System.Reflection;
using System.Reflection.Emit;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using HarmonyLib;

internal static class DispatchRouteChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms).ToArray();
        string? Read(string member, string template, string? alias = null)
        {
            var atom = atoms.First(a => a.Template == template);
            var op = new GeneratorOperation(alias ?? template,atom.Scope,atom.ChineseText,new Dictionary<string,int>(),
                RequiresSingleTarget:atom.RequiresSingleTarget,RuntimeSpec:OperationRuntimeSpecCompiler.GetOrCompile(atom));
            return ChaosDispatchRoutes.TryFingerprint("Executor."+member,op,out var digest) ? digest : null;
        }
        const string defect = "ExecuteDefectOperation", colorless = "ExecuteColorlessOperation";
        var gain = Read(defect,"D:GainOrbSlots");
        var lose = Read(defect,"D:LoseOrbSlots");
        var entryGain = Read("Execute","D:GainOrbSlots");
        var entryLose = Read("Execute","D:LoseOrbSlots");
        var choice = Read(colorless,"CL:TransformSelectedHandCards");
        var block = Read(colorless,"CL:GainBlockEqualDamage");
        var entry = Read("StructuredEntry","N:E");
        check(entry != null && entry == Read("StructuredEntry","N:Draw") && entry == Read("StructuredEntry","N:E","N:AliasEnergy"),
            "different decoded common primitives and ordinary template aliases share the same AA entry path");
        check(gain != null && lose != null && gain != lose && choice != null && block != null && choice != block,
            "the installed orb and card-choice branches have independent executable paths");
        var patch = new Harmony("AACS.Tests.DispatchRoutes");
        try
        {
            var body = AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor),defect));
            patch.Patch(body,transpiler:new HarmonyMethod(typeof(DispatchRouteChecks),nameof(ChangeGainContinuation)));
            check(Read(defect,"D:GainOrbSlots") is { } changed && gain != changed,
                "an extra command reached only after a suspended gain-orb command changes the matching path");
            check(lose != null && lose == Read(defect,"D:LoseOrbSlots"),
                "the same async dispatcher still verifies the sibling lose-orb path");
            check(entryGain != null && entryGain != Read("Execute","D:GainOrbSlots") &&
                entryLose != null && entryLose == Read("Execute","D:LoseOrbSlots"),
                "the top-level execution route keeps its dispatch order and isolates the changed orb continuation");
            var helper = AccessTools.Method(typeof(ChaosOperationExecutor),"TransformPreviewStyle");
            patch.Patch(helper,postfix:new HarmonyMethod(typeof(DispatchRouteChecks),nameof(ExtraWork)));
            check(Read(colorless,"CL:TransformSelectedHandCards") == null && block != null && block == Read(colorless,"CL:GainBlockEqualDamage"),
                "an opaque change inside the selected-hand transformation helper excludes only its consumers");
            check(entry != null && entry == Read("StructuredEntry","N:Draw"),
                "changes to unreachable fallback branches leave a decoded common command's entry usable");
            var execute = AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor),"Execute"));
            patch.Patch(execute,transpiler:new HarmonyMethod(typeof(DispatchRouteChecks),nameof(ChangeHandoff)));
            check(entry != null && Read("StructuredEntry","N:E") is { } intercepted && intercepted != entry,
                "unknown work surrounding the common-command handoff changes its entry contract");
        }
        finally { patch.UnpatchAll(patch.Id); }
    }

    private static IEnumerable<CodeInstruction> ChangeGainContinuation(IEnumerable<CodeInstruction> instructions)
    {
        bool awaiting = false, changed = false;
        foreach (var ins in instructions)
        {
            yield return ins;
            if (ins.operand is MethodInfo { Name: "AddSlots", DeclaringType.Name: "OrbCmd" }) awaiting = true;
            // The completed-task fast path jumps over the field reload/clear. Only a
            // resumption through the state dispatcher can reach the injected callback.
            else if (awaiting && ins.opcode == OpCodes.Initobj && ins.operand is Type t &&
                t.Namespace == "System.Runtime.CompilerServices" && t.Name.StartsWith("TaskAwaiter",StringComparison.Ordinal))
            {
                yield return new(OpCodes.Call,AccessTools.Method(typeof(DispatchRouteChecks),nameof(ExtraWork)));
                awaiting = false;
                changed = true;
            }
        }
        if (!changed) throw new InvalidOperationException("Missing installed AddSlots continuation");
    }

    private static void ExtraWork() { }

    private static IEnumerable<CodeInstruction> ChangeHandoff(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var ins in instructions)
        {
            if (ins.operand is MethodInfo { Name:"TryExecuteStructuredCommon" })
            {
                yield return new(OpCodes.Call,AccessTools.Method(typeof(DispatchRouteChecks),nameof(ExtraWork)));
                yield return ins;
                yield return new(OpCodes.Call,AccessTools.Method(typeof(DispatchRouteChecks),nameof(ExtraWork)));
            }
            else yield return ins;
        }
    }
}
