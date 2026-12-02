using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;
using Template = CombatSolver.HotKernel.HotRootBuilder.CanonicalCardTemplate;

internal static class ImportChecks
{
    // This AA instance carries an actual RuntimeSpec from the installed catalog.
    // Supply the canonical STS2 display metadata separately in this non-Godot process.
    private static readonly ConditionalWeakTable<ChaosCardModel, ChaosCardDefinition> Definitions = new();
    private static readonly CardPoolModel TestPool =
        (CardPoolModel)RuntimeHelpers.GetUninitializedObject(typeof(ChaosIroncladCardPool));

    internal static void Run(Action<bool, string> check)
    {
        var harmony = new Harmony("AutoAnthonyCombatSolverBridge.Tests.HotImport");
        try
        {
            HotPatchScope.Run(harmony, () =>
            {
                ChaosHotImport.Install(harmony);
                harmony.Patch(AccessTools.DeclaredMethod(typeof(ChaosCardModel), "ResolveDefinition"),
                    prefix: new HarmonyMethod(typeof(ImportChecks), nameof(DefinitionFixture)));
                harmony.Patch(AccessTools.PropertyGetter(typeof(ChaosCardModel), "Pool"),
                    prefix: new HarmonyMethod(typeof(ImportChecks), nameof(PoolFixture)));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(Context), "BuildCanonicalCardTemplate"),
                    prefix: new HarmonyMethod(typeof(ImportChecks), nameof(TemplateFixture)));
            });
            var energy = Card("N:E", "SLOT_A");
            var first = new Context();
            ushort id = ChaosHotImport.GetCanonical(first, energy);
            var def = first.Cards[id];
            check(id != 0 && def.Entry == "SLOT_A" && def.CanonicalDefId == id
                && def.CardId == HotCustomCardId.None && def.Domain == HotCardDomain.Ironclad
                && def.BaseCost == 1 && def.UpgradedCost == 0 && def.OpCount == 1
                && HotRootBuilder.BuildCoverageManifest(first).SupportedCardDefs[id],
                "real C# builder imports an AA card with its slot identity, cost, bytecode and coverage");
            BackendChecks.CheckCapturedDefinition(def, check);
            check(ChaosHotImport.GetCanonical(first, energy) == id && first.Cards.Count == 2,
                "repeated registration in one root reuses its canonical definition");
            var second = new Context();
            var other = Card("R:GainStars", "SLOT_A");
            ushort secondId = ChaosHotImport.GetCanonical(second, other);
            check(second.Cards[secondId].Entry == def.Entry && first.EffectOps.Single().Op == HotCardOpKind.GainEnergy
                && second.EffectOps.Single().Op == HotCardOpKind.GainStars && !ReferenceEquals(def, second.Cards[secondId]),
                "consecutive runs can change the program for the exact same generated slot");
            var excluded = Card("N:RandomD", "SLOT_B");
            ushort opaque = ChaosHotImport.GetCanonical(first, excluded);
            check(ChaosHotImport.CanImport(excluded) && !HotRootBuilder.BuildCoverageManifest(first).SupportedCardDefs[opaque],
                "a verified OnPlay-only unsupported card is admitted as an opaque card");
            var rules = Activator.CreateInstance<HotRules>();
            Set(rules, nameof(HotRules.Cards), first.Cards.ToArray());
            Set(rules, nameof(HotRules.EffectOps), first.EffectOps.ToArray());
            Set(rules, nameof(HotRules.CombatCharacterSkillPool), new ushort[] { id, opaque });
            var state = new CombatHotState { CombatFlags = HotCombatFlags.IsInProgress,
                CurrentSide = HotCombatSide.Player, Player = new() { Flags = HotCreatureFlags.Alive }, HandCount = 2, Energy = 3 };
            state.Cards[0] = new() { CardUid = 5, CardDefId = opaque, BaseStarCost = -1 };
            state.Cards[1] = new() { CardUid = 6, CardDefId = id, BaseStarCost = -1 };
            var actions = new HotAction[10];
            int count = HotCombatEngine.EnumerateLegalActions(in state, null, rules, actions);
            var legal = actions.Take(count).ToArray();
            check(!legal.Any(a => a.Kind == HotActionKind.PlayCard && a.SlotOrHandIdx == 0)
                && legal.Any(a => a.Kind == HotActionKind.PlayCard && a.SlotOrHandIdx == 1)
                && legal.Any(a => a.Kind == HotActionKind.EndTurn), "ordinary search retains the other playable card and End Turn");
            HotColdSidecar? cold = null;
            var branch = state;
            branch.HandCount = 0; branch.PlayCount = 1;
            branch.Cards[0] = state.Cards[1];
            HotCombatEngine.ExecuteCardEffects(ref branch, ref cold, rules, new HotExecScratch(), 0, -1);
            check(branch.Energy > state.Energy && state.Energy == 3, "the captured AA program executes on a real solver branch");
            branch.Cards[0] = state.Cards[0];
            check(Interrupted(() => HotCombatEngine.ExecuteCardEffects(ref branch, ref cold, rules, new HotExecScratch(), 0, -1)),
                "forced execution of the inactive manual candidate terminates this branch");
            var bundle = new HotRootBundle(rules, state, null);
            AccessTools.DeclaredMethod(typeof(ChaosHotImport), "FreezePools").Invoke(null, [bundle]);
            var guarded = AccessTools.DeclaredMethod(typeof(ChaosHotImport), "GuardPool").MakeGenericMethod(typeof(ushort[]));
            check(Interrupted(() => guarded.Invoke(null, [rules.CombatCharacterSkillPool]))
                && rules.CombatCharacterSkillPool.SequenceEqual(new ushort[] { id, opaque }),
                "an unresolved generated option stops before consuming RNG while preserving exact pool order");
            var edited = Card("N:E", "SLOT_A");
            AccessTools.Field(typeof(ChaosCardModel), "_tinkeredDefinition").SetValue(edited, edited.Generated);
            bool rejected = false;
            try { ChaosHotImport.CanImport(edited); }
            catch (IncompatibleGameplayModException) { rejected = true; }
            check(rejected && first.Cards[id].Entry == "SLOT_A", "a different instance definition cannot borrow the canonical program");
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }
    }

    private static ChaosCard000 Card(string template, string entry)
    {
        var atom = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms)
            .First(a => a.Template == template);
        var op = new GeneratorOperation(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(),
            RequiresSingleTarget: atom.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom),
            LocalizedText: atom.LocalizedText);
        var generated = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "", [], [op]);
        var card = (ChaosCard000)RuntimeHelpers.GetUninitializedObject(typeof(ChaosCard000));
        Definitions.Add(card, new(0, generated, "", "", "", "", ""));
        var idField = AccessTools.Field(typeof(AbstractModel), "<Id>k__BackingField");
        idField.SetValue(card, Activator.CreateInstance(idField.FieldType, "CARD", entry));
        return card;
    }

    private static bool TemplateFixture(CardModel sample, ref Template __result)
    {
        if (sample is not ChaosCardModel chaos || !Definitions.TryGetValue(chaos, out _)) return true;
        __result = Activator.CreateInstance<Template>();
        Set(__result, nameof(Template.BaseCost), (sbyte)1);
        Set(__result, nameof(Template.UpgradedCost), (sbyte)0);
        Set(__result, nameof(Template.BaseStarCost), (sbyte)-1);
        Set(__result, nameof(Template.BaseHits), (byte)1);
        Set(__result, nameof(Template.UpgradedHits), (byte)1);
        Set(__result, nameof(Template.CanBeGeneratedInCombat), true);
        Set(__result, nameof(Template.MaxUpgradeLevel), 1);
        return false;
    }
    private static bool DefinitionFixture(ChaosCardModel __instance, ref ChaosCardDefinition __result)
    {
        if (!Definitions.TryGetValue(__instance, out var definition)) return true;
        __result = definition;
        return false;
    }
    private static bool PoolFixture(ChaosCardModel __instance, ref CardPoolModel __result)
    {
        if (!Definitions.TryGetValue(__instance, out _)) return true;
        __result = TestPool;
        return false;
    }
    private static void Set(object target, string property, object value)
        => AccessTools.Property(target.GetType(), property).SetValue(target, value);
    private static bool Interrupted(Action action)
    {
        try { action(); }
        catch (Exception e) when (e.GetBaseException() is HotCapacityExceededException reason && reason.Message.Contains("SLOT_B")) { return true; }
        return false;
    }
}
