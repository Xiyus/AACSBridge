using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Random;

internal static class RandomGenerationChecks
{
    private const ulong Seed = 614;
    private static readonly int Stream = (int)HotRngStream.CombatCardGeneration;

    internal static void Run(Action<bool, string> check)
    {
        var generator = new RandomCardGenerator(GeneratedCharacter.Regent, 614);
        var host = Enumerable.Range(0, 5).Select(_ => generator.Generate()).ToArray()[4];
        if (!ChaosHotCompiler.TryCompile(host, false, out var basic, out _) ||
            !ChaosHotCompiler.TryCompile(host, true, out var plus, out _))
            throw new InvalidOperationException("Regent seed 614 card 4 must compile both random Colorless forms");
        var rules = Rules(basic, plus);
        var state = State();
        HotColdSidecar? cold = null;
        var scratch = new HotExecScratch();
        // This actual Regent generates two distinct Colorless cards. Its upgrade specifically upgrades them.
        var gameRng = new Rng(Seed);
        ushort[] allowed = [4, 3, 5];
        var expected = allowed.TakeRandom(2, gameRng).ToArray();
        var branch = state;
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, plus);
        check(rules.Cards[1].CanGenerateUnknown && branch.HandCount == 1 && branch.DiscardCount == 1 &&
            branch.HistoryCardsGenerated == 2 && branch.Cards[0].CardDefId == expected[0] && branch.Cards[1].CardDefId == expected[1] &&
            branch.Cards[0].UpgradeLevel == 1 && branch.Cards[1].UpgradeLevel == 1 && branch.Cards[0].CardUid != branch.Cards[1].CardUid,
            "upgraded Regent random Colorless matches game pool order, skips its own ID and AA-restricted healing, and records hand overflow");
        check(HotRng.NextInt(ref branch.Rng[Stream], 500) == gameRng.NextInt(500) && state.Rng[Stream].Counter == 0 &&
            state.TotalCardCount == 1, "generation consumes exactly the game shuffle seed on its own branch");
        branch = state;
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, basic);
        check(branch.Cards[0].UpgradeLevel == 0 && branch.Cards[1].UpgradeLevel == 0,
            "the unupgraded Regent produces the same distinct cards in their base form");

        // CL's zero-cost generator uses CardFactory.GetForCombat with replacement. Run the exact game selection.
        var zero = Atom("CL:AddRandomZeroCostCardsToHand");
        var zeroHost = host with { Operations = [zero], Upgrade = null };
        if (!ChaosHotCompiler.TryCompile(zeroHost, false, out var zeroProgram, out _)) throw new InvalidOperationException(zero.Template);
        branch = state;
        gameRng = new Rng(Seed);
        ushort[] zeroPool = [3];
        var zeroExpected = Enumerable.Range(0, 3).Select(_ => gameRng.NextItem(zeroPool)).ToArray();
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, zeroProgram);
        check(branch.HandCount == 1 && branch.DiscardCount == 2 && Enumerable.Range(0, 3).All(i => branch.Cards[i].CardDefId == zeroExpected[i]) &&
            branch.HistoryCardsGenerated == 3 && HotRng.NextInt(ref branch.Rng[Stream], 500) == gameRng.NextInt(500),
            "zero-cost rolls sample with replacement, skip X and nonzero costs, and consume the game's RNG for every copy");

        var freeHost = host with { Operations = [Atom("I:Create")], Upgrade = null };
        if (!ChaosHotCompiler.TryCompile(freeHost, false, out var freePlan, out _)) throw new InvalidOperationException("I:Create");
        branch = state;
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, freePlan);
        check(branch.Cards[0].CardDefId == 4 && HotCostModifiers.GetLocalEnergyCost(in branch.Cards[0], cold) == 0 &&
            HotCostModifiers.GetTempStarCostCount(in branch.Cards[0], cold) == 1,
            "a randomly generated Ironclad attack receives AA's temporary Energy and Star cost modifiers before entering hand");
        HotCostModifiers.ExpireTurnEnd(ref branch, ref cold);
        check(HotCostModifiers.GetLocalEnergyCost(in branch.Cards[0], cold) == 2,
            "the random attack's free turn expires at the native turn boundary");
        var etherealHost = host with { Operations = [Atom("NCR:AddRandomEtherealCardToHand")], Upgrade = null };
        if (!ChaosHotCompiler.TryCompile(etherealHost, false, out var etherealPlan, out _)) throw new InvalidOperationException("NCR:Ethereal");
        branch = state;
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, etherealPlan);
        check(branch.HandCount == 1 && branch.Cards[0].KeywordsAddedOutsideMask.HasFlag(HotCardKeywordMask.Ethereal) &&
            branch.Cards[0].LocalKeywordsMask.HasFlag(HotCardKeywordMask.Ethereal),
            "the Necrobinder's random card gains the external Ethereal keyword before generated-card hooks");
        // Empty distinct pools still advance the forked shuffle. They produce zero cards.
        typeof(HotRules).GetProperty(nameof(HotRules.CombatColorlessPool))!.SetValue(rules, (ushort[])[1, 2]);
        branch = state;
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, basic);
        check(branch.HandCount == 0 && branch.HistoryCardsGenerated == 0 && branch.Rng[Stream].Counter == 1,
            "an empty filtered Colorless pool retains native empty-shuffle RNG consumption");
        var owner = new Harmony("AACS.Tests.GeneratedChoice");
        try
        {
            HotPatchScope.Run(owner, () => { ChaosUpgrade.Install(owner); ChaosRandomGeneration.Install(owner); });
            CheckOffers(check);
        }
        finally { HotPatchScope.Run(owner, () => owner.UnpatchAll(owner.Id)); }
    }

    private static void CheckOffers(Action<bool, string> check)
    {
        var generator = new RandomCardGenerator(GeneratedCharacter.Regent, 614);
        var quasar = Enumerable.Range(0, 8).Select(_ => generator.Generate()).ToArray()[7];
        if (!ChaosHotCompiler.TryCompile(quasar, true, out var plus, out var reason))
            throw new InvalidOperationException(reason);
        var rules = Rules(plus, plus);
        var state = State();
        state.Cards[0].UpgradeLevel = 1;
        // The actual upgraded Quasar offers up to four upgraded Colorless cards, including its own slot.
        var gameRng = new Rng(Seed);
        var expected = ((ushort[])[1, 4, 3, 5]).TakeRandom(4, gameRng).ToArray();
        var scratch = new HotExecScratch();
        HotColdSidecar? cold = null;
        CombatHotState Replay(ChaosHotProgram program, params HotChoiceSelection[] selections)
        {
            var branch = state;
            cold = null;
            scratch.BeginAction(selections);
            ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, program);
            return branch;
        }
        var paused = Replay(plus);
        Span<HotChoiceSelection> candidates = stackalloc HotChoiceSelection[9];
        int count = HotCombatEngine.EnumerateChoiceOptions(in paused, cold, rules, scratch, candidates);
        check(scratch.NeedsChoice && count == 5 && candidates[0].Kind == HotChoiceKind.None &&
            candidates[1..count].ToArray().Select(c => c.CardDefId).SequenceEqual(expected) && paused.HistoryCardsGenerated == 0,
            "the real upgraded Quasar offers four candidates in game order plus skip, with its own slot eligible");
        int index = Array.IndexOf(expected, (ushort)4);
        var chosen = candidates[index + 1];
        var form = quasar with { Tags = [], StarCost = 2, Upgrade = new CardUpgradePlan(1,
            [new(CardUpgradeKind.GrantRetain), new(CardUpgradeKind.ReduceStarCost, Delta: 1)], "", [ChaosCardGenerator.CardTag.Retain],
            "", UpgradedStarCost: 1) };
        ChaosUpgrade.Capture(rules.Cards[4], form);
        var names = new SolverDisplayNames(new Dictionary<(string, int), string>(), new(), default!,
            new(), new(), new Dictionary<string, string>(), new(), new(), false, true);
        var token = HotPlanMaterializer.BuildPlanCardToken(in state, in paused, cold, rules, names,
            HotAction.PlayCard(0), chosen, HotChoiceKind.GeneratedCard, 1, false, false, 0, [],
            out int optionIndex, out int candidateCount);
        var accepted = Replay(plus, chosen);
        check(accepted.HistoryCardsGenerated == 1 && accepted.Cards[0].CardDefId == 4 &&
            accepted.Cards[0].UpgradeLevel == 1 && accepted.Cards[0].BaseStarCost == 1 &&
            accepted.Cards[0].LocalKeywordsMask.HasFlag(HotCardKeywordMask.Retain) &&
            HotCostModifiers.GetLocalEnergyCost(in accepted.Cards[0], cold) == 2 &&
            optionIndex == index && candidateCount == 4 && token.UpgradeLevel == 1 && token.CardId == "GEN_4" &&
            token.StateKey == HotContinuationStamp.FormatChoiceCardKey(in accepted.Cards[0], cold, rules),
            "native plan materialization matches the picked Quasar candidate's real upgrade, keyword, stars, state key, and option index");
        var skipped = Replay(plus, default(HotChoiceSelection));
        check(!scratch.NeedsChoice && skipped.HistoryCardsGenerated == 0 && skipped.HandCount == 0 &&
            HotRng.NextInt(ref skipped.Rng[Stream], 500) == gameRng.NextInt(500), "skipping Quasar preserves the pending branch's RNG and adds no card");
        HotCombatEngine.SetPendingGeneratedChoiceOptions((ushort[])[4]);
        check(!HotPlanMaterializer.ShouldUpgradeGeneratedChoiceOptions(in state, in paused, rules, HotAction.PlayCard(0), 1),
            "a subsequent native offer clears the AA upgraded-choice stamp");

        var splash = quasar with { Operations = [Atom("CL:ProxyAtomic_Splash")], Upgrade = null };
        if (!ChaosHotCompiler.TryCompile(splash, false, out var splashProgram, out reason))
            throw new InvalidOperationException(reason);
        typeof(HotRules).GetProperty(nameof(HotRules.OtherCharacterCardPool))!.SetValue(rules, (ushort[])[3, 4]);
        paused = Replay(splashProgram);
        count = HotCombatEngine.EnumerateChoiceOptions(in paused, cold, rules, scratch, candidates);
        accepted = Replay(splashProgram, candidates[1]);
        check(count == 2 && candidates[1].CardDefId == 4 && accepted.Cards[0].UpgradeLevel == 0 &&
            HotCostModifiers.GetLocalEnergyCost(in accepted.Cards[0], cold) == 0,
            "Splash offers Attacks from the other-character pool and applies the free cost only to the chosen card");
        var discovery = quasar with { Operations = [Atom("CL:ProxyAtomic_Discovery")], Upgrade = null };
        if (!ChaosHotCompiler.TryCompile(discovery, false, out var discoveryProgram, out reason))
            throw new InvalidOperationException(reason);
        paused = Replay(discoveryProgram);
        count = HotCombatEngine.EnumerateChoiceOptions(in paused, cold, rules, scratch, candidates);
        accepted = Replay(discoveryProgram, candidates[1]);
        check(count == 4 && accepted.HistoryCardsGenerated == 1 && accepted.Cards[0].CardDefId == candidates[1].CardDefId &&
            HotCostModifiers.GetLocalEnergyCost(in accepted.Cards[0], cold) == 0,
            "Discovery selects one current-character option at zero Energy and preserves the rejected offers");
        bool refused = false;
        try { Replay(discoveryProgram, new HotChoiceSelection(HotChoiceKind.GeneratedCard, 0, 2)); }
        catch (HotCapacityExceededException) { refused = true; }
        check(refused, "a generated-choice replay cannot inject an unoffered restricted card");

        typeof(HotRules).GetProperty(nameof(HotRules.CombatColorlessPool))!.SetValue(rules, (ushort[])[2, 4]);
        paused = Replay(plus);
        count = HotCombatEngine.EnumerateChoiceOptions(in paused, cold, rules, scratch, candidates);
        check(count == 2 && candidates[0].Kind == HotChoiceKind.None && candidates[1] == new HotChoiceSelection(HotChoiceKind.GeneratedCard, 0, 4),
            "one eligible upgraded option still has two branches, with the real card at offer index zero");
        token = HotPlanMaterializer.BuildPlanCardToken(in state, in paused, cold, rules, names,
            HotAction.PlayCard(0), candidates[1], HotChoiceKind.GeneratedCard, 1, false, false, 0, [], out optionIndex, out candidateCount);
        var single = Replay(plus, candidates[1]);
        var singleSkip = Replay(plus, candidates[0]);
        check(candidateCount == 1 && optionIndex == 0 && token.SourceOccurrence == 0 && token.OptionOccurrence == 0 &&
            token.UpgradeLevel == 1 && token.StateKey == HotContinuationStamp.FormatChoiceCardKey(in single.Cards[0], null, rules) &&
            single.Cards[0].CardDefId == 4 && singleSkip.HandCount == 0 && !scratch.NeedsChoice,
            "single-option selection replays its exact index-zero state key and skip independently adds nothing");
        Replay(plus); // Replace a live upgraded prompt with an empty candidate list on a new branch.
        typeof(HotRules).GetProperty(nameof(HotRules.CombatColorlessPool))!.SetValue(rules, (ushort[])[2]);
        var empty = Replay(plus);
        check(!scratch.NeedsChoice && empty.HistoryCardsGenerated == 0 && empty.Rng[Stream].Counter == 1 &&
            HotCombatEngine.GetPendingGeneratedChoiceOptions().IsEmpty &&
            !HotPlanMaterializer.ShouldUpgradeGeneratedChoiceOptions(in state, in empty, rules, HotAction.PlayCard(0), 1),
            "zero eligible options consume the game's shuffle and leave neither a selectable token nor an old upgrade stamp");
    }

    private static GeneratorOperation Atom(string template)
    {
        var atom = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms)
            .First(a => a.Template == template);
        return new(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(),
            RequiresSingleTarget: atom.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom), LocalizedText: atom.LocalizedText);
    }

    private static HotRules Rules(ChaosHotProgram basic, ChaosHotProgram plus)
    {
        var rules = Activator.CreateInstance<HotRules>();
        foreach (var p in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
            p.SetValue(rules, Array.CreateInstance(p.PropertyType.GetElementType()!, 0));
        var defs = Enumerable.Range(0, 6).Select(i => ChaosHotImport.MakeDefinition((ushort)i, (ushort)i, $"GEN_{i}",
            HotCardDomain.Colorless, i == 4 ? CardType.Attack : CardType.Skill, CardRarity.Common, TargetType.Self,
            null, i == 1 ? basic : null, i == 1 ? plus : null, 0, null)).ToArray();
        foreach (var def in defs)
        {
            int cost = def.DefId == 3 ? 0 : def.DefId == 5 ? -1 : 2;
            typeof(HotCardDef).GetProperty(nameof(HotCardDef.BaseCost))!.SetValue(def, (sbyte)cost);
            typeof(HotCardDef).GetProperty(nameof(HotCardDef.UpgradedCost))!.SetValue(def, (sbyte)cost);
            typeof(HotCardDef).GetProperty(nameof(HotCardDef.MaxUpgradeLevel))!.SetValue(def, 1);
            typeof(HotCardDef).GetProperty(nameof(HotCardDef.BaseStarCost))!.SetValue(def, (sbyte)2);
        }
        var heal = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common,
            "", [], [Atom("N:Heal")]);
        ChaosRandomGeneration.Capture(defs[2], heal);
        typeof(HotRules).GetProperty(nameof(HotRules.Cards))!.SetValue(rules, defs);
        typeof(HotRules).GetProperty(nameof(HotRules.CombatColorlessPool))!.SetValue(rules, (ushort[])[1, 4, 2, 3, 5]);
        typeof(HotRules).GetProperty(nameof(HotRules.UnlockedCharacterCardPool))!.SetValue(rules, (ushort[])[2, 4, 3, 5]);
        typeof(HotRules).GetProperty(nameof(HotRules.CombatCharacterAttackPool))!.SetValue(rules, (ushort[])[4]);
        var manifest = Activator.CreateInstance<HotCoverageManifest>();
        typeof(HotCoverageManifest).GetProperty(nameof(HotCoverageManifest.SupportedCardDefs))!.SetValue(manifest,
            Enumerable.Repeat(true, defs.Length).ToArray());
        typeof(HotRules).GetProperty(nameof(HotRules.CoverageManifest))!.SetValue(rules, manifest);
        return rules;
    }

    private static CombatHotState State()
    {
        var state = new CombatHotState { CombatFlags = HotCombatFlags.IsInProgress, MaxHandSize = 1, NextCardUid = 100,
            Player = new() { CurrentHp = 30, MaxHp = 30, Flags = HotCreatureFlags.Alive }, EnemyCount = 1, RosterCount = 1 };
        state.Enemies[0].Vital = new() { CurrentHp = 30, MaxHp = 30, Flags = HotCreatureFlags.Alive };
        HotPiles.AddCard(ref state, new HotCard { CardDefId = 1, CardUid = 50 }, HotPileKind.Play, 0);
        state.Rng[Stream] = HotRng.CreateFromSeed(Seed);
        return state;
    }
}
