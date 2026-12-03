using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosUpgrade
{
    private sealed record Form(HotCardKeywordMask Add, HotCardKeywordMask Remove, int StarDelta, HotCardFlags CostFlags);
    private static readonly ConditionalWeakTable<HotCardDef, Form> Forms = new();

    internal static bool CanCapture(GeneratedCard card)
    {
        var upgrade = card.Upgrade;
        return card.Cost is >= -1 and <= sbyte.MaxValue && card.StarCost is >= -1 and <= sbyte.MaxValue
            && CardUpgradeGenerator.UpgradedEnergyCost(card) is >= -1 and <= sbyte.MaxValue
            && CardUpgradeGenerator.UpgradedStarCost(card) is >= -1 and <= sbyte.MaxValue
            && GeneratedCardTagPolicy.AddedCustomKeywords(upgrade).Count == 0
            && GeneratedCardTagPolicy.RemovedCustomKeywords(upgrade).Count == 0
            && GeneratedCardTagPolicy.AddedKeywords(upgrade).All(SupportedKeyword)
            && GeneratedCardTagPolicy.RemovedKeywords(upgrade).All(SupportedKeyword);
    }

    // Sly also changes per-turn flags. Only admit the keyword transitions we can apply in all constructors.
    private static bool SupportedKeyword(ChaosCardGenerator.CardTag tag) => tag is
        ChaosCardGenerator.CardTag.Exhaust or ChaosCardGenerator.CardTag.Ethereal
        or ChaosCardGenerator.CardTag.Retain or ChaosCardGenerator.CardTag.Innate;

    private static HotCardKeywordMask Mask(IEnumerable<ChaosCardGenerator.CardTag> tags)
    {
        HotCardKeywordMask mask = 0;
        foreach (var tag in tags)
        {
            if (!ChaosCardTagAdapter.TryKeyword(tag, out var keyword)) throw new InvalidOperationException($"Unmapped AA keyword {tag}");
            mask |= HotKeywords.ToMask(keyword);
        }
        return mask;
    }

    internal static void Capture(HotCardDef def, GeneratedCard card)
    {
        var add = Mask(GeneratedCardTagPolicy.AddedKeywords(card.Upgrade));
        var remove = Mask(GeneratedCardTagPolicy.RemovedKeywords(card.Upgrade));
        int stars = card.HasStarCostX || card.StarCost < 0 ? 0 : CardUpgradeGenerator.UpgradedStarCost(card) - card.StarCost;
        var flags = (card.Cost == -1 ? HotCardFlags.CostsX : 0) | (card.HasStarCostX ? HotCardFlags.HasStarCostX : 0);
        if (add != 0 || remove != 0 || stars != 0 || flags != 0)
            Forms.Add(def, new(add, remove, stars, flags));
    }

    internal static void Copy(HotCardDef original, HotCardDef dupe)
    {
        if (Forms.TryGetValue(original, out var form)) Forms.Add(dupe, form);
    }

    internal static void Install(Harmony harmony)
    {
        var engine = typeof(HotCombatEngine);
        var upgrade = engine.GetMethods(AccessTools.allDeclared).Single(m =>
            m.Name == nameof(HotCombatEngine.UpgradeCard) && m.GetParameters().Length == 4);
        MethodInfo[] methods = [upgrade, AccessTools.DeclaredMethod(engine, "CreateFreshCard"),
            engine.GetMethods(AccessTools.allDeclared).Single(m => m.Name == "TransformCardInPlace" && m.GetParameters().Length == 7),
            AccessTools.DeclaredMethod(engine, "TransformCardsBatch"),
            AccessTools.DeclaredMethod(typeof(HotFoolTarot), "CreateFreshCard"),
            AccessTools.DeclaredMethod(typeof(HotPotions), "AddGeneratedFreeThisTurnToHand"),
            AccessTools.DeclaredMethod(typeof(CombatSolver.HotSearch.HotPlanMaterializer), "BuildSyntheticGeneratedChoiceCard")];
        foreach (var method in methods)
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ChaosUpgrade), nameof(RouteUpgrade)));
        foreach (var method in new[] { AccessTools.DeclaredMethod(engine, nameof(HotCombatEngine.ExecuteCoreCustomCard)),
            AccessTools.DeclaredMethod(typeof(HotFoolTarot), nameof(HotFoolTarot.TransformMourningBlowAfterPlay)) })
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ChaosUpgrade), nameof(RouteInitialCosts)));
    }

    // The native getter is aggressively inlined. Bind the definition's generated X costs
    // at each constructor call site, including transforms and UI choice materialization.
    private static HotCardFlags InitialCosts(HotCardDef def)
    {
        var flags = HotCombatEngine.GetInitialCardFlags(def);
        return Forms.TryGetValue(def, out var form) ? flags | form.CostFlags : flags;
    }

    private static IEnumerable<CodeInstruction> RouteInitialCosts(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var original = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.GetInitialCardFlags));
        int count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(original))
            {
                instruction.operand = AccessTools.DeclaredMethod(typeof(ChaosUpgrade), nameof(InitialCosts));
                count++;
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException($"Unexpected initial cost path in {__originalMethod.Name}");
    }

    private static IEnumerable<CodeInstruction> RouteUpgrade(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var code = instructions.ToList();
        var getId = AccessTools.PropertyGetter(typeof(HotCardDef), nameof(HotCardDef.CardId));
        var apply = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.ApplyUpgradeKeywords));
        bool inCombatUpgrade = __originalMethod.Name == nameof(HotCombatEngine.UpgradeCard);
        int count = 0;
        for (int i = 1; i < code.Count; i++)
        {
            if (!code[i].Calls(apply) || !code[i - 1].Calls(getId)) continue;
            // Keep the root-local definition on the stack instead of reducing it to a vanilla ID.
            code[i - 1].opcode = inCombatUpgrade ? OpCodes.Ldarg_3 : OpCodes.Nop;
            code[i - 1].operand = null;
            code[i].operand = AccessTools.DeclaredMethod(typeof(ChaosUpgrade), inCombatUpgrade ? nameof(Apply) : nameof(ApplyFresh));
            count++;
        }
        if (count != 1) throw new InvalidOperationException($"Unexpected upgrade path in {__originalMethod.Name}");
        return inCombatUpgrade ? code : RouteInitialCosts(code, __originalMethod);
    }

    private static void ApplyFresh(ref HotCard card, HotCardDef def)
    {
        HotColdSidecar? cold = null;
        Apply(ref card, def, ref cold);
    }

    private static void Apply(ref HotCard card, HotCardDef def, ref HotColdSidecar? cold)
    {
        if (!Forms.TryGetValue(def, out var form))
        {
            HotCombatEngine.ApplyUpgradeKeywords(ref card, def.CardId);
            return;
        }
        card.LocalKeywordsMask = (card.LocalKeywordsMask | form.Add) & ~form.Remove;
        if (form.StarDelta == 0) return;
        var old = card.BaseStarCost;
        card.BaseStarCost = checked((sbyte)Math.Max(0, old + form.StarDelta));
        int count = HotCostModifiers.GetTempStarCostCount(in card, cold);
        if (card.BaseStarCost >= old || count == 0) return;
        var kept = new List<HotTempStarCost>(count);
        for (int i = 0; i < count; i++)
        {
            var cost = HotCostModifiers.GetTempStarCostAt(in card, cold, i);
            if (cost.Cost <= card.BaseStarCost) kept.Add(cost);
        }
        if (kept.Count == count) return;
        var energy = new HotEnergyCostMod[HotCostModifiers.GetEnergyModifierCount(in card, cold)];
        for (int i = 0; i < energy.Length; i++) energy[i] = HotCostModifiers.GetEnergyModifierAt(in card, cold, i);
        HotCostModifiers.CommitOverflowOrDemote(ref card, ref cold, energy, kept.ToArray());
    }
}
