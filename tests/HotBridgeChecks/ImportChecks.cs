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
        // Establish the real AA contract before replacing definition lookup with the test pool.
        check(ChaosHotCompiler.TryCompile(ChoiceChecks.Card(ChoiceChecks.Atom("N:E")), false, out _, out _),
            "the installed energy operation is executable before importing its model");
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
            check(ChaosHotImport.GetCanonical(first, energy) == id && first.Cards.Count == 2,
                "repeated registration in one root reuses its canonical definition");
            var second = new Context();
            var other = Card("R:GainStars", "SLOT_A");
            ushort secondId = ChaosHotImport.GetCanonical(second, other);
            check(second.Cards[secondId].Entry == def.Entry && first.EffectOps.Single().Op == HotCardOpKind.GainEnergy
                && second.EffectOps.Single().Op == HotCardOpKind.GainStars && !ReferenceEquals(def, second.Cards[secondId]),
                "consecutive runs can change the program for the exact same generated slot");
            var excluded = Card("I:AddCardReward", "SLOT_B");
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
            var costs = new int[2];
            int costCount = HotCombatEngine.EnumerateLegalActionsWithCosts(in state, null, rules, actions, costs, new int[2]);
            check(actions.Take(costCount).SequenceEqual(legal),
                "cost-aware search excludes the same unsupported card as ordinary search");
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
            check(ReferenceEquals(guarded.Invoke(null, [rules.CombatCharacterSkillPool]), rules.CombatCharacterSkillPool)
                && rules.CombatCharacterSkillPool.SequenceEqual(new ushort[] { id, opaque }),
                "a safe-to-hold option retains its exact place in generation pools; forced plays still stop");
            var unknown = Card("N:E", "SLOT_C", unknown: true);
            var unsafeId = ChaosHotImport.GetCanonical(first, unknown);
            Set(rules, nameof(HotRules.Cards), first.Cards.ToArray());
            Set(rules, nameof(HotRules.CombatCharacterSkillPool), new ushort[] { id, unsafeId });
            AccessTools.DeclaredMethod(typeof(ChaosHotImport), "FreezePools").Invoke(null, [bundle]);
            check(Interrupted(() => guarded.Invoke(null, [rules.CombatCharacterSkillPool]), "SLOT_C"),
                "vanilla pool consumers keep their whole-pool guard for an unknown held effect");
            CheckMixedRandomPool(check, rules, branch, id, unsafeId);
            var partial = Card("N:E", "SLOT_PARTIAL", partialUpgrade: true);
            ushort partialId = ChaosHotImport.GetCanonical(first, partial);
            bool buildsBase = ChaosHotCompiler.TryCompile(partial.Generated, false, out _, out var baseReason);
            bool buildsPlus = ChaosHotCompiler.TryCompile(partial.Generated, true, out _, out var plusReason);
            bool held = ChaosHotCompiler.IsManualOnly(partial.Generated);
            check(buildsBase && !buildsPlus && held, $"only the base can execute ({baseReason}/{plusReason}, held={held})");
            Set(rules, nameof(HotRules.Cards), first.Cards.ToArray());
            Set(rules, nameof(HotRules.EffectOps), first.EffectOps.ToArray());
            var regular = state;
            regular.HandCount = 2;
            regular.Cards[0].CardDefId = partialId;
            regular.Cards[1].CardDefId = opaque;
            bool Offered(in CombatHotState s)
            {
                int n = HotCombatEngine.EnumerateLegalActions(in s, null, rules, actions);
                return actions.Take(n).Any(a => a.Kind == HotActionKind.PlayCard && a.SlotOrHandIdx == 0);
            }
            check(ChaosHotImport.CanPreview(first.Cards[partialId], 0) && !ChaosHotImport.CanPreview(first.Cards[partialId], 1)
                && !ChaosHotImport.CanPreview(first.Cards[opaque], 0) && !ChaosHotImport.CanPreview(first.Cards[unsafeId], 0),
                "previews distinguish a missing upgrade, a passive-only card and an unsafe definition");
            bool offeredBase = Offered(in regular);
            regular.Cards[0].UpgradeLevel = 1;
            bool offeredPlus = Offered(in regular);
            check(offeredBase && !offeredPlus, $"an opaque upgrade only suppresses the upgraded card in hand (base={offeredBase}, plus={offeredPlus})");
            regular.HandCount = 0;
            regular.PlayCount = 1;
            check(Interrupted(() => HotCombatEngine.ExecuteCardEffects(ref regular, ref cold, rules, new HotExecScratch(), 0, -1), "SLOT_PARTIAL"),
                "autoplay guards the same opaque upgrade even though its base form is playable");
            CardUpgradeEffect[] effects = [new(CardUpgradeKind.ReduceCost, Delta: 1)];
            var mutable = Card(energy.Generated with { Upgrade = new(1, effects, "", [], "") }, "SLOT_EDIT");
            check(ChaosHotImport.CanImport(mutable), "an ordinary upgrade is admitted before a live edit");
            effects[0] = new((CardUpgradeKind)int.MaxValue, Delta: 1);
            bool refusedUpgrade = false;
            try { ChaosHotImport.CanImport(mutable); }
            catch (IncompatibleGameplayModException) { refusedUpgrade = true; }
            check(refusedUpgrade, "an unmodified base form cannot hide an invalid upgrade in the same definition");
            energy._requestedPostPlayPile = 0;
            bool refusedMove = false;
            try { AccessTools.DeclaredMethod(typeof(ChaosHotImport), "ImportInstance").Invoke(null, [first, energy, null, null, null, null, null]); }
            catch (TargetInvocationException e) when (e.InnerException is IncompatibleGameplayModException) { refusedMove = true; }
            check(refusedMove && ChaosHotImport.GetProgram(def, 0) != null,
                "a pending pile move cannot reuse or invalidate a previously admitted program");
            var edited = Card("N:E", "SLOT_A");
            AccessTools.Field(typeof(ChaosCardModel), "_tinkeredDefinition").SetValue(edited, edited.Generated);
            bool rejected = false;
            try { ChaosHotImport.CanImport(edited); }
            catch (IncompatibleGameplayModException) { rejected = true; }
            check(rejected && first.Cards[id].Entry == "SLOT_A", "a different instance definition cannot borrow the canonical program");
            CheckGrowthKeys(check);
            var foreign = (ForeignCard)RuntimeHelpers.GetUninitializedObject(typeof(ForeignCard));
            AccessTools.Field(typeof(AbstractModel), "<Id>k__BackingField").SetValue(foreign, energy.Id);
            bool active = ChaosRunDefinitions._runActive;
            try
            {
                ChaosRunDefinitions._runActive = true;
                check(ChaosHotImport.GetCanonical(first, foreign) == id && !ChaosHotImport.CanPreview(def, 0)
                    && !ChaosHotImport.IsImported(def) && Interrupted(() => ChaosHotImport.CheckGeneratedDefinition(rules, def), "SLOT_A"),
                    "a foreign card reusing an AA slot blocks that entry even after successful capture");
            }
            finally { ChaosRunDefinitions._runActive = active; }
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }
    }

    private sealed class ForeignCard() : CardModel(0, CardType.Skill, CardRarity.Common, TargetType.Self, true)
    {
        protected override Task OnPlay(MegaCrit.Sts2.Core.GameActions.Multiplayer.PlayerChoiceContext context, CardPlay play)
            => Task.CompletedTask;
    }

    private static ChaosCard000 Card(string template, string entry, bool unknown = false, bool partialUpgrade = false)
    {
        var atom = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms)
            .First(a => a.Template == template);
        var op = new GeneratorOperation(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(),
            RequiresSingleTarget: atom.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom),
            LocalizedText: atom.LocalizedText);
        var generated = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "", [], [op]);
        if (unknown) generated = generated with { Operations = [op with {
            RuntimeSpec = op.RuntimeSpec! with { Flags = [..op.RuntimeSpec!.Flags, "unknown_listener"] } }] };
        if (partialUpgrade) generated = generated with {
            // An external repeat without an operation has no passive effect to project.
            Upgrade = new(1, [new(CardUpgradeKind.RepeatOperation, Delta: 1)], "", [], "") };
        return Card(generated, entry);
    }

    private static ChaosCard000 Card(GeneratedCard generated, string entry)
    {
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
        if (sample.Id.Entry == "GROWTH_KEY_TEST")
        {
            Set(__result, nameof(Template.OrderedVarNames), new[] { "Damage0" });
            Set(__result, nameof(Template.BaseVarValues), new[] { 6m });
            Set(__result, nameof(Template.UpgradedVarValues), new[] { 7m });
            Set(__result, nameof(Template.Var0Index), (byte)0);
        }
        return false;
    }

    private static void CheckGrowthKeys(Action<bool, string> check)
    {
        var live = Card(RegressionCards.At(GeneratedCharacter.Ironclad, 614, 38), "GROWTH_KEY_TEST");
        var context = new Context();
        ushort id = ChaosHotImport.GetCanonical(context, live);
        var rules = ChoiceChecks.Rules();
        Set(rules, nameof(HotRules.Cards), context.Cards.ToArray());
        var hot = new HotCard { CardUid = 11, CardDefId = id, UpgradeLevel = 1, BaseStarCost = -1 };
        string original = HotContinuationStamp.FormatChoiceCardKey(in hot, null, rules);
        string liveKey = original;
        hot.Var0Delta = 6;
        AccessTools.Field(typeof(ChaosCardModel), "_extraDamage").SetValue(live, 6);
        ChaosInstanceGrowth.StampLive(live, ref liveKey);
        string grown = HotContinuationStamp.FormatChoiceCardKey(in hot, null, rules);
        check(grown == liveKey && grown != original && grown.Contains("|vars=Damage0=7|") && grown.EndsWith("|aaGrowth=6,0"),
            "Ironclad 38+ keeps its printed damage and its private six-point gain distinct in hot and live card keys");
        hot.Var0Delta = 0;
        hot.Var1Delta = 6;
        check(HotContinuationStamp.FormatChoiceCardKey(in hot, null, rules).EndsWith("|aaGrowth=0,6"),
            "a private Block gain has its own identity and does not collide with the same Damage gain");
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
    private static void CheckMixedRandomPool(Action<bool, string> check, HotRules rules, CombatHotState state, ushort known, ushort unknown)
    {
        state.HandCount = 0;
        state.PlayCount = 1;
        state.EnemyCount = state.RosterCount = 1;
        state.Enemies[0].Vital = new() { Flags = HotCreatureFlags.Alive | HotCreatureFlags.ActiveInRoster, CurrentHp = 20, MaxHp = 20 };
        state.Cards[0].CardDefId = known;
        state.NextCardUid = 12;
        const int stream = (int)HotRngStream.CombatCardGeneration;
        var rng = HotRng.CreateFromSeed(614);
        state.Rng[stream] = rng;
        int roll = HotRng.NextInt(ref rng, 2);
        var pool = new ushort[2];
        pool[roll] = known;
        pool[1 - roll] = unknown;
        Set(rules, nameof(HotRules.CombatCharacterAttackPool), pool);
        AccessTools.DeclaredMethod(typeof(ChaosHotImport), "FreezePools").Invoke(null, [new HotRootBundle(rules, state, null)]);
        var step = new ChaosChoiceStep(ChaosChoiceEffect.Generate, Random: new(ChaosRandomPool.Attack, false));
        var branch = state;
        HotColdSidecar? cold = null;
        ChaosRandomGeneration.Generate(step, ref branch, ref cold, rules, new HotExecScratch(), 0);
        check(branch.HandCount == 1 && branch.Cards[0].CardDefId == known && branch.Rng[stream].Counter == rng.Counter,
            "an opaque unrolled option preserves the real pool, roll and generated card");
        Array.Reverse(pool);
        branch = state;
        check(Interrupted(() => ChaosRandomGeneration.Generate(step, ref branch, ref cold, rules, new HotExecScratch(), 0), "SLOT_C")
            && branch.HandCount == 0 && state.Rng[stream].Counter == 0,
            "an actually rolled opaque passive ends only that generation branch before adding the card");
    }

    private static void Set(object target, string property, object value)
        => AccessTools.Property(target.GetType(), property).SetValue(target, value);
    private static bool Interrupted(Action action, string slot = "SLOT_B")
    {
        try { action(); }
        catch (Exception e) when (e.GetBaseException() is HotCapacityExceededException reason && reason.Message.Contains(slot)) { return true; }
        return false;
    }
}
