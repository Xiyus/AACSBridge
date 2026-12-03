using System.Text.RegularExpressions;
using ChaosCardGenerator;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosEvokeText
{
    internal static bool IsOwnLookupPatch(System.Reflection.MethodBase method)
    {
        if (method.DeclaringType != typeof(ExternalOperationTextRegistry) || method.Name != nameof(ExternalOperationTextRegistry.TryGet))
            return false;
        var patch = Harmony.GetPatchInfo(method);
        return patch is { Prefixes.Count: 0, Finalizers.Count: 0, Transpilers.Count: 0, Postfixes.Count: 1 } &&
            patch.Postfixes[0].PatchMethod == AccessTools.DeclaredMethod(typeof(ChaosEvokeText), nameof(SupplyEvokeCount)) &&
            method == AccessTools.DeclaredMethod(typeof(ExternalOperationTextRegistry), nameof(ExternalOperationTextRegistry.TryGet),
                [typeof(string), typeof(string), typeof(string).MakeByRefType()]);
    }

    private const string StockTwice = "Evoke all Orbs twice.";

    internal static void Install(Harmony owner)
    {
        var lookup = AccessTools.DeclaredMethod(typeof(ExternalOperationTextRegistry), nameof(ExternalOperationTextRegistry.TryGet),
            [typeof(string), typeof(string), typeof(string).MakeByRefType()]);
        var postfix = AccessTools.DeclaredMethod(typeof(ChaosEvokeText), nameof(SupplyEvokeCount));
        if (Harmony.GetPatchInfo(lookup)?.Postfixes.Any(p => p.owner == owner.Id && p.PatchMethod == postfix) != true)
            owner.Patch(lookup, postfix: new HarmonyMethod(postfix) { priority = Priority.Last });
    }

    [GeneratedRegex(@"\A激发所有充能球(?<count>X|(?:X\+)?(?:0|[1-9][0-9]*))次。\z")]
    private static partial Regex EvokeFace();

    private static void SupplyEvokeCount(string template, string chineseText, ref string text, ref bool __result)
    {
        // AA substitutes digits when deriving numeric and Special X translations. The stock word "twice" survives both.
        if (template != "D:EvokeAllTwice" || __result && text != StockTwice) return;
        var match = EvokeFace().Match(chineseText);
        if (!match.Success) return;
        var count = match.Groups["count"].Value;
        if (__result && count == "2") return;

        // Keep any literal understood by AA. Its renderer already tried structured English before consulting this registry.
        try { text = EnglishCardDescriptionRenderer.TranslateLegacyLiteral(chineseText); }
        catch (InvalidOperationException error) when (error.Message == "缺少英文卡面映射：" + chineseText)
        {
            text = $"Evoke all Orbs {count} {(count == "1" ? "time" : "times")}.";
        }
        __result = true;
    }
}
