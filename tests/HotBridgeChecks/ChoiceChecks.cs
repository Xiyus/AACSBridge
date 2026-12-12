using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Random;

internal static class ChoiceChecks
{
    private static readonly ComponentAtom[] Atoms = Enum.GetValues<GeneratedCharacter>()
        .SelectMany(character => CharacterComponentCatalogs.Get(character).Atoms).ToArray();

    internal static GeneratorOperation Atom(string template, string? variant = null)
    {
        var atom = Atoms.First(a => a.Template == template &&
            (variant is null || OperationRuntimeSpecCompiler.GetOrCompile(a).Variant == variant));
        return new(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(),
            RequiresSingleTarget: atom.RequiresSingleTarget,
            RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom), LocalizedText: atom.LocalizedText);
    }

    internal static GeneratedCard Card(params GeneratorOperation[] operations)
        => new(1, GeneratedCardType.Skill, TargetMode.SingleEnemy, GeneratedRarity.Common, "", [], operations);

    private static GeneratorOperation Selector(bool attack = false) =>
        new(attack ? "N_SELECT_HAND_ATTACK" : "N_SELECT_HAND_CARD", OperationScope.NonTargeted, "",
            new Dictionary<string, int> { ["slotIndex"] = 1 }, RuntimeSpec: OperationRuntimeSpecCompiler.GeneratedHandSelection(attack));

    internal static GeneratorOperation Amount(GeneratorOperation op, int amount)
        => op with { RuntimeSpec = op.RuntimeSpec! with { Values = op.RuntimeSpec!.Values.Select(v =>
            v.Upgradable ? v with { BaseValue = amount } : v).ToArray() } };

    internal static ChaosChoiceStep Step(GeneratorOperation op)
        => ChaosChoices.TryCompile(Card(op), false, 0, [op], out var step) ? step :
            throw new InvalidOperationException($"Missing step {op.Template}");

    internal static HotRules Rules()
    {
        var defs = new[] { CardType.Skill, CardType.Skill, CardType.Attack, CardType.Skill, CardType.Status, CardType.Skill }
            .Select((type, i) => ChaosHotImport.MakeDefinition((ushort)i, (ushort)i, $"CHOICE_{i}", HotCardDomain.Regent,
                type, CardRarity.Common, TargetType.Self, null, null, null, 0, null)).ToArray();
        foreach (var def in defs) typeof(HotCardDef).GetProperty(nameof(HotCardDef.MaxUpgradeLevel))!.SetValue(def, (byte)1);
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.CardId))!.SetValue(defs[5], HotCustomCardId.Soul);
        var rules = Activator.CreateInstance<HotRules>();
        typeof(HotRules).GetProperty(nameof(HotRules.Cards))!.SetValue(rules, defs);
        var cardIds = new ushort[(int)HotCustomCardId.Soul + 1];
        cardIds[(int)HotCustomCardId.Soul] = 5;
        typeof(HotRules).GetProperty(nameof(HotRules.CardDefIdByCardId))!.SetValue(rules, cardIds);
        var coverage = Activator.CreateInstance<HotCoverageManifest>();
        typeof(HotCoverageManifest).GetProperty(nameof(HotCoverageManifest.SupportedCardDefs))!.SetValue(coverage,
            Enumerable.Repeat(true, defs.Length).ToArray());
        typeof(HotRules).GetProperty(nameof(HotRules.CoverageManifest))!.SetValue(rules, coverage);
        typeof(HotRules).GetProperty(nameof(HotRules.Orbs))!.SetValue(rules, Enum.GetValues<HotOrbId>().Select(id =>
            new HotOrbDef { DefId = (byte)id, OrbId = id, Entry = id.ToString(), BasePassiveVal = 0, BaseEvokeVal = 0 }).ToArray());
        return rules;
    }

    internal static CombatHotState State(params (ushort uid, ushort def, HotPileKind pile)[] cards)
    {
        var s = new CombatHotState { CombatFlags = HotCombatFlags.IsInProgress, MaxHandSize = 10,
            EnemyCount = 1, RosterCount = 1, OrbCapacity = 5, NextCardUid = 100,
            Player = new() { CurrentHp = 50, MaxHp = 50, Flags = HotCreatureFlags.Alive } };
        s.Enemies[0].Vital = new() { CurrentHp = 50, MaxHp = 50, Flags = HotCreatureFlags.Alive | HotCreatureFlags.ActiveInRoster };
        foreach (var (uid, def, pile) in cards)
            HotPiles.AddCard(ref s, new HotCard { CardUid = uid, CardDefId = def }, pile, HotPiles.ZoneCount(in s, pile));
        HotPiles.AddCard(ref s, new HotCard { CardUid = 99, CardDefId = 1 }, HotPileKind.Play, 0);
        return s;
    }

    internal static ushort[] Uids(in CombatHotState s, HotPileKind pile)
    {
        var uids = new ushort[HotPiles.ZoneCount(in s, pile)];
        for (int i = 0; i < uids.Length; i++) uids[i] = s.Cards[HotPiles.ZoneStart(in s, pile) + i].CardUid;
        return uids;
    }

    internal static void Run(Action<bool, string> check)
    {
        check(ChaosHotCompiler.TryCompile(Card(Atom("N:Discard")), false, out _, out _),
            "AA hand discard is an executable selection");
        var exhaustDraw = Atom("NCR:ExhaustSelectedDrawCard");
        var fromDiscard = exhaustDraw with { Template = "N:NewExhaustFromDiscard",
            RuntimeSpec = exhaustDraw.RuntimeSpec! with { SourceZone = "discard" } };
        var scaled = Step(fromDiscard) with { DynamicCount = new(0, EnergyX: true) };
        check(ChaosChoices.ResolveAmount(scaled, 3, 0, 2) is { Count: 3, Source: HotPileKind.Discard } &&
            ChaosChoices.ResolveAmount(scaled, 0, 0, 2).Count == 1,
            "a renamed pile action rereads its selected count at payment, including the one-card minimum");
        var offer = Step(Atom("CL:ProxyAtomic_Discovery")) with { DynamicCount = new(0, EnergyX: true) };
        var freePower = Step(Atom("I:ProxyAtomic_WhiteNoise"));
        check(ChaosChoices.ResolveAmount(offer, 7, 0, 1).Count == 7 && ChaosChoices.ResolveAmount(offer, 12, 0, 1).Count == 10 && ChaosChoices.ResolveAmount(offer, 0, 0, 1).Count == 0 &&
            ChaosChoices.ResolveAmount(freePower, 0, 0, 3).Count == 1,
            "scaled generation preserves the offer cap, zero payment and the single free Power");
        check(ChaosHotCompiler.TryCompile(Card(Atom("D:ChannelFrost") with { OrbOutputId = "plasma" }), false, out _, out _),
            "AA orb slot substitutions enter the executable program");
        var top = Atom("R:PutSelectedHandCardOnDraw") with { CardTargetSlot = "card1" };
        var regent = Card(Selector(), top, Atom("T:D"));
        check(ChaosHotCompiler.TryCompile(regent, false, out _, out _) &&
            ChaosChoices.TryCompile(regent, false, 1, regent.Operations, out _),
            "Regent's native selector, put-on-draw and attack compile together");
        check(ChaosHotCompiler.TryCompile(Card(Selector(), top, top), false, out _, out _) &&
            !ChaosHotCompiler.TryCompile(Card(top with { CardTargetSlot = "card2" }, Selector()), false, out _, out _),
            "shared references bind to an earlier matching selector and malformed future references stay excluded");
        check(ChaosChoices.IsSelectorMarker(Selector(true)) &&
            !ChaosChoices.IsSelectorMarker(Selector() with { RuntimeSpec = OperationRuntimeSpecCompiler.GeneratedHandSelection(true) }) &&
            !ChaosChoices.IsSelectorMarker(Selector() with { Parameters = new Dictionary<string,int> { ["slotIndex"] = 0 } }),
            "synthetic selectors verify the native filter, schema and numbered slot");
        var exhaustion = Card(Atom("I:ExhaustRandomAttack")) with
            { Upgrade = new(1, [new(CardUpgradeKind.ChooseExhaust, 0)], "", [], "") };
        check(ChaosHotCompiler.TryCompile(exhaustion, true, out _, out _) &&
            ChaosChoices.IsGeneratedUpgradeShape(exhaustion, 0, CardUpgradeGenerator.GetUpgradedOperations(exhaustion)[0]),
            "native ChooseExhaust upgrades use their runtime-only selected forms");
        RuntimeChecks(check, regent);
        ChoiceBindingChecks.Run(check);
    }

    private static void RuntimeChecks(Action<bool, string> check, GeneratedCard regent)
    {
        var rules = Rules();
        var scratch = new HotExecScratch();
        var start = State((11, 2, HotPileKind.Hand), (12, 3, HotPileKind.Hand), (13, 2, HotPileKind.Hand), (31, 3, HotPileKind.Draw));
        start.Cards[2].UpgradeLevel = 1;
        start.Cards[2].LocalKeywordsMask = HotCardKeywordMask.Retain;
        HotChoiceSelection Hand(ushort uid, ushort def) => new(HotChoiceKind.HandCard, uid, def);
        CombatHotState Execute(ChaosChoiceStep step, in CombatHotState before, params HotChoiceSelection[] choices)
        {
            var branch = before;
            HotColdSidecar? cold = null;
            scratch.BeginAction(choices);
            ChaosChoices.Execute(step, ref branch, ref cold, rules, scratch, 0, -1);
            return branch;
        }

        var harmony = new Harmony("AutoAnthonyCombatSolverBridge.Tests.ChoicePrompts");
        try
        {
            HotPatchScope.Run(harmony, () => ChaosChoices.Install(harmony));
            HotPlanMaterializer.ChoicePromptMeta Metadata(in CombatHotState paused)
            {
                bool seen = false;
                return HotPlanMaterializer.ResolvePromptMetadata(in start, in paused, null, rules, scratch,
                    HotAction.PlayCard(0), scratch.PendingChoiceKind, scratch.PendingChoiceSourceCardDefId,
                    PlanChoiceTiming.Action, 0, ref seen);
            }
            ChaosChoices.TryCompile(regent, false, 1, regent.Operations, out var putOnDraw);
            var paused = Execute(putOnDraw, in start);
            Span<HotChoiceSelection> options = stackalloc HotChoiceSelection[8];
            int count = HotCombatEngine.EnumerateChoiceOptions(in paused, null, rules, scratch, options);
            var meta = Metadata(in paused);
            check(scratch.NeedsChoice && count == 3 && meta.Effect == PlanChoiceEffect.MoveToDrawTop &&
                meta.MaxSelect == 1 && meta.SourceId == "CHOICE_1" && paused.HandCount == 3,
                "Regent exposes all distinct hand instances and stamps a topdeck prompt for deployment");
            var played = Execute(putOnDraw, in start, Hand(13, 2));
            check(!scratch.NeedsChoice && Uids(in played, HotPileKind.Draw).SequenceEqual((ushort[])[13, 31]) &&
                played.Cards[played.DrawStart].UpgradeLevel == 1 && played.Cards[played.DrawStart].LocalKeywordsMask == HotCardKeywordMask.Retain &&
                Uids(in start, HotPileKind.Hand).SequenceEqual((ushort[])[11, 12, 13]),
                "Regent replay moves the selected duplicate UID with its upgrade and keywords, preserving the parent branch");
            var discardTwo = Step(Amount(Atom("N:Discard"), 2));
            paused = Execute(discardTwo, in start, Hand(13, 2));
            count = HotCombatEngine.EnumerateChoiceOptions(in paused, null, rules, scratch, options);
            meta = Metadata(in paused);
            check(count == 2 && !options[..count].Contains(Hand(13, 2)) && paused.HandCount == 3 &&
                meta.Effect == PlanChoiceEffect.Discard && meta.MaxSelect == 2 && !meta.IsOptional,
                "a two-card discard stamps one prompt and excludes the first UID before any card moves");
            played = Execute(discardTwo, in start, Hand(13, 2), Hand(11, 2));
            check(!scratch.NeedsChoice && Uids(in played, HotPileKind.Discard).SequenceEqual((ushort[])[13, 11]) &&
                played.Counters[8] == 2 && played.HandCount == 1, "multi-discard applies chosen instances and discard hooks in order");
            played = Execute(Step(Amount(Atom("N:Discard"), 5)), in start);
            check(!scratch.NeedsChoice && Uids(in played, HotPileKind.Discard).SequenceEqual((ushort[])[11, 12, 13]),
                "a mandatory choice covering every candidate is implicit and retains pile order");
            var optional = Step(Amount(Atom("CL:ExhaustUpToHandCards"), 2));
            paused = Execute(optional, in start);
            meta = Metadata(in paused);
            check(meta.Effect == PlanChoiceEffect.Exhaust && meta.IsOptional && meta.MaxSelect == 2 &&
                HotCombatEngine.EnumerateChoiceOptions(in paused, null, rules, scratch, options) == 4,
                "optional exhaust offers skipping alongside all three cards");
            played = Execute(optional, in start, Hand(12, 3), default);
            check(!scratch.NeedsChoice && played.ExhaustCount == 1 && played.Cards[played.ExhaustStart].CardUid == 12 &&
                played.Counters[7] == 1, "optional exhaust can stop after one card and fires the exhaust event");
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }

        var mixed = State((51, 3, HotPileKind.Draw), (52, 2, HotPileKind.Draw), (53, 3, HotPileKind.Draw));
        var fetched = Execute(Step(Atom("CL:MoveSelectedAttackDrawToHand")), in mixed);
        check(!scratch.NeedsChoice && fetched.HandCount == 1 && fetched.Cards[0].CardUid == 52 && fetched.Counters[8] == 0,
            "draw-pile tutor sees the sole matching Attack and moves it without discard or draw history");
        mixed = State((41, 3, HotPileKind.Hand), (52, 2, HotPileKind.Discard), (53, 3, HotPileKind.Discard));
        mixed.MaxHandSize = 1;
        fetched = Execute(Step(Atom("N:MoveDiscardCardToHand")), in mixed);
        check(!scratch.NeedsChoice && fetched.DiscardCount == 2 && fetched.HandCount == 1,
            "discard retrieval with a full hand skips its selection entirely");

        const ulong seed = 1729;
        start.Rng[(int)HotRngStream.CombatCardSelection] = HotRng.CreateFromSeed(seed);
        var rng = new Rng(seed);
        var ordered = new List<ushort> { 11, 12, 13 };
        ushort first = rng.NextItem(ordered);
        ordered.Remove(first);
        ushort second = rng.NextItem(ordered);
        var exhausted = Execute(Step(Amount(Atom("N:Exhaust", "random"), 2)), in start);
        check(Uids(in exhausted, HotPileKind.Exhaust).SequenceEqual((ushort[])[first, second]) &&
            HotRng.NextInt(ref exhausted.Rng[(int)HotRngStream.CombatCardSelection], 9999) == rng.NextInt(9999),
            "random exhaustion matches the game's stream, no-replacement order, and following RNG value");
        var empty = State();
        empty.Rng[(int)HotRngStream.CombatCardSelection] = HotRng.CreateFromSeed(seed);
        var upgraded = Execute(Step(Atom("NCR:UpgradeRandomDiscardCards")), in empty);
        check(upgraded.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1 && !scratch.NeedsChoice,
            "TakeRandom advances a shuffle seed even when the discard upgrade pool is empty");

        var plasma = Execute(Step(Atom("D:ChannelFrost") with { OrbOutputId = "plasma" }), in empty);
        check(plasma.OrbCount == 1 && rules.Orbs[plasma.Orbs[0].OrbTypeId].OrbId == HotOrbId.Plasma,
            "Defect channel uses the generated slot override and native orb state");
        var passive = Atom("D:TriggerDarkPassives") with { OrbSourceId = "plasma" };
        var repeat = new CardUpgradeEffect(CardUpgradeKind.RepeatOperation, 0, 2);
        var repeats = Card(passive) with { Upgrade = new(1, [repeat], "", [], "") };
        check(ChaosChoices.SupportsUpgradeEffect(repeats, repeat) &&
            !ChaosChoices.SupportsUpgradeEffect(Card(Atom("D:ChannelPlasma")), repeat),
            "repeat upgrades are confined to the two native repeatable orb passives");
        ChaosChoices.TryCompile(repeats, true, 0, [passive], out var repeatStep);
        var triggered = Execute(repeatStep, in plasma);
        check(triggered.OrbCount == 1 && triggered.Energy == 3,
            "repeat upgrade fires each matching passive once plus its exact operation delta");
        plasma = Execute(Step(Amount(Atom("D:EvokeRightmostOrb"), 2)), in plasma);
        check(plasma.OrbCount == 0 && plasma.Energy == 4,
            "two rightmost evocations activate the same Plasma twice and remove it once");
        empty.Rng[(int)HotRngStream.CombatOrbGeneration] = HotRng.CreateFromSeed(seed);
        var randomOrbs = Execute(Step(Amount(Atom("D:ChannelRandom"), 3)), in empty);
        var nativeRng = new Rng(seed);
        HotOrbId[] nativeIds = [HotOrbId.Lightning, HotOrbId.Frost, HotOrbId.Dark, HotOrbId.Plasma, HotOrbId.Glass];
        check(randomOrbs.OrbCount == 3 &&
            Enumerable.Range(0, 3).All(i => rules.Orbs[randomOrbs.Orbs[i].OrbTypeId].OrbId == nativeRng.NextItem(nativeIds)) &&
            HotRng.NextInt(ref randomOrbs.Rng[(int)HotRngStream.CombatOrbGeneration], 500) == nativeRng.NextInt(500),
            "random channel matches the installed game's orb order and dedicated RNG stream");
        var statuses = State((1, 4, HotPileKind.Hand), (2, 4, HotPileKind.Draw), (3, 4, HotPileKind.Discard), (4, 4, HotPileKind.Exhaust));
        var cleared = Execute(Step(Atom("D:ExhaustAllStatuses")), in statuses);
        check(Uids(in cleared, HotPileKind.Exhaust).SequenceEqual((ushort[])[4, 1, 2, 3]) && cleared.Counters[7] == 3,
            "Defect exhausts statuses across native pile order and leaves already exhausted cards in place");
        var generator = Atom("N:CreateShiv") with { DerivativeId = "soul" };
        var soul = Execute(Step(Amount(generator, 2)), in empty);
        check(soul.HandCount == 2 && soul.HistoryCardsGenerated == 2 && soul.Cards[0].CardDefId == 5 &&
            soul.Cards[1].CardDefId == 5 && soul.Cards[0].CardUid != soul.Cards[1].CardUid,
            "fixed generation uses the AA derivative override, creates distinct instances and records player generation");
        var placement = State((51, 3, HotPileKind.Draw));
        placement.Rng[(int)HotRngStream.Shuffle] = HotRng.CreateFromSeed(seed);
        var drawSoul = Execute(Step(Amount(Atom("NCR:CreateSoulInDraw"), 2)), in placement);
        var drawRng = new Rng(seed);
        var drawOrder = new List<ushort> { 51 };
        drawOrder.Insert(drawRng.NextInt(2), 100);
        drawOrder.Insert(drawRng.NextInt(3), 101);
        check(Uids(in drawSoul, HotPileKind.Draw).SequenceEqual(drawOrder) && drawSoul.HistoryCardsGenerated == 2 &&
            HotRng.NextInt(ref drawSoul.Rng[(int)HotRngStream.Shuffle], 1009) == drawRng.NextInt(1009),
            "random draw-pile placement uses the game's Shuffle RNG for each new instance");
        var fixedUpgrade = new CardUpgradeEffect(CardUpgradeKind.UpgradeDerivative, 0);
        var upgradedToken = Card(generator) with { Upgrade = new(1, [fixedUpgrade], "", [], "") };
        check(ChaosChoices.SupportsUpgradeEffect(upgradedToken, fixedUpgrade) &&
            ChaosChoices.TryCompile(upgradedToken, true, 0, [generator], out var upgradeStep) &&
            Execute(upgradeStep, in empty).Cards[0].UpgradeLevel == 1,
            "a derivative upgrade applies to the resolved card before generation");
        var copySource = State();
        copySource.Cards[copySource.PlayStart].BaseEnergyCost = 2;
        copySource.Cards[copySource.PlayStart].UpgradeLevel = 1;
        copySource.Cards[copySource.PlayStart].Flags |= HotCardFlags.HasDeckVersion;
        var copied = Execute(Step(Atom("D:CreateZeroCostCopyInDiscard")), in copySource);
        check(copied.DiscardCount == 1 && copied.HistoryCardsGenerated == 1 && copied.Cards[0].CardUid != 99 &&
            copied.Cards[0].UpgradeLevel == 1 && (copied.Cards[0].Flags & HotCardFlags.IsClone) != 0 &&
            (copied.Cards[0].Flags & HotCardFlags.HasDeckVersion) == 0 && HotCostModifiers.GetLocalEnergyCost(in copied.Cards[0], null) == 0 &&
            HotCostModifiers.GetLocalEnergyCost(in copied.Cards[copied.PlayStart], null) == 2,
            "zero-cost copy clones the played instance and sets only the clone's combat cost before insertion");
        copySource.Cards[copySource.PlayStart].Flags |= HotCardFlags.IsDupe;
        bool unresolvedDupe = false;
        try { Execute(Step(Atom("D:CreateZeroCostCopyInDiscard")), in copySource); }
        catch (HotCapacityExceededException) { unresolvedDupe = true; }
        check(unresolvedDupe && copySource.DiscardCount == 0, "cloning a dupe requires the original live instance before any branch changes");
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.IsVisualColorless))!.SetValue(rules.Cards[2], true);
        var colorless = Execute(Step(Atom("R:CopySelectedColorlessCard")), in start, Hand(13, 2));
        check(colorless.HandCount == 4 && colorless.Cards[3].CardUid == 100 && colorless.Cards[3].UpgradeLevel == 1 &&
            colorless.Cards[3].LocalKeywordsMask == HotCardKeywordMask.Retain && colorless.Cards[2].CardUid == 13,
            "Regent duplicates the chosen visual-colorless UID and keeps its upgraded original in hand");
        var modified = State((31, 2, HotPileKind.Hand), (32, 3, HotPileKind.Hand), (33, 2, HotPileKind.Hand));
        for (int i = 0; i < 3; i++) { modified.Cards[i].BaseEnergyCost = 3; modified.Cards[i].BaseStarCost = 2; }
        modified.Cards[2].Flags |= HotCardFlags.CostsX;
        var reduced = Execute(Step(Amount(Atom("N:ReduceHandAttackCostUntilPlayed"), 2)), in modified);
        var free = Execute(Step(Atom("I:FreeHandThisTurn")), in modified);
        check(HotCostModifiers.GetLocalEnergyCost(in reduced.Cards[0], null) == 1 && HotCostModifiers.GetLocalEnergyCost(in reduced.Cards[1], null) == 3 &&
            HotCostModifiers.GetLocalEnergyCost(in free.Cards[1], null) == 0 && HotCostModifiers.GetEffectiveStarCost(in free.Cards[0], null) == 0 &&
            HotCostModifiers.GetTempStarCostCount(in free.Cards[2], null) == 0,
            "hand cost modifiers select non-X cards, and Free This Turn affects star costs as well as energy");
        var look = Step(Amount(Atom("F:LookChooseDiscard"), 3));
        var partialDraw = State((21, 2, HotPileKind.Draw), (22, 3, HotPileKind.Draw), (23, 2, HotPileKind.Discard), (24, 3, HotPileKind.Discard));
        partialDraw.Rng[(int)HotRngStream.Shuffle] = HotRng.CreateFromSeed(seed);
        var revealed = Execute(look, in partialDraw);
        Span<HotChoiceSelection> revealedOptions = stackalloc HotChoiceSelection[5];
        check(scratch.NeedsChoice && HotCombatEngine.EnumerateChoiceOptions(in revealed, null, rules, scratch, revealedOptions) == 3 &&
            revealed.Cards[revealed.DrawStart].CardUid == 21 && revealed.Cards[revealed.DrawStart + 1].CardUid == 22 &&
            revealed.Rng[(int)HotRngStream.Shuffle].Counter == 1,
            "Fool reveals only the top window and keeps the original draw cards first when a partial pile must shuffle");
        var remaining = revealed.Cards[revealed.DrawStart + 3].CardUid;
        var alsoDiscarded = revealed.Cards[revealed.DrawStart + 2].CardUid;
        var resolved = Execute(look, in partialDraw, new HotChoiceSelection(HotChoiceKind.DrawPile, 22, 3));
        check(!scratch.NeedsChoice && Uids(in resolved, HotPileKind.Hand).SequenceEqual((ushort[])[22]) &&
            Uids(in resolved, HotPileKind.Discard).SequenceEqual((ushort[])[21, alsoDiscarded]) && resolved.Counters[8] == 2 &&
            Uids(in resolved, HotPileKind.Draw).SequenceEqual((ushort[])[remaining]),
            "Fool replays the chosen draw UID and discards the other revealed cards in order with native discard events");
        var autoplay = State((31, 2, HotPileKind.Hand), (32, 3, HotPileKind.Hand), (33, 2, HotPileKind.Hand), (34, 2, HotPileKind.Draw));
        autoplay.Cards[2].LocalKeywordsMask = HotCardKeywordMask.Unplayable;
        autoplay.Rng[(int)HotRngStream.Shuffle] = HotRng.CreateFromSeed(seed);
        autoplay.Rng[(int)HotRngStream.CombatCardSelection] = HotRng.CreateFromSeed(seed);
        var handPlay = Execute(Step(Amount(Atom("I:AutoPlayRandomAttackFromHand"), 2)), in autoplay);
        check(Uids(in handPlay, HotPileKind.Discard).SequenceEqual((ushort[])[31]) && handPlay.HistoryFinishedPlays == 1 &&
            handPlay.Rng[(int)HotRngStream.Shuffle].Counter == 1 && handPlay.Rng[(int)HotRngStream.CombatCardSelection].Counter == 0,
            "random hand autoplay filters unplayables and advances only Shuffle, including singleton pools");
        var drawPlay = Execute(Step(Amount(Atom("D:AutoPlayRandomAttackFromDraw"), 2)), in autoplay);
        check(Uids(in drawPlay, HotPileKind.Discard).SequenceEqual((ushort[])[34]) && drawPlay.HistoryFinishedPlays == 1 &&
            drawPlay.Rng[(int)HotRngStream.Shuffle].Counter == 0 && drawPlay.Rng[(int)HotRngStream.CombatCardSelection].Counter == 1,
            "Defect's random draw autoplay uses CombatCardSelection and never refills an empty draw pile");
        var forced = Execute(Step(Atom("I:PlayTopCardAndExhaust")), in autoplay);
        check(forced.HistoryFinishedPlays == 1 && Uids(in forced, HotPileKind.Exhaust).SequenceEqual((ushort[])[34]),
            "top-deck autoplay executes its complete nested card and sends that instance to exhaust");
        var repeatedSkill = Card(Selector(), Amount(Atom("R:PlaySelectedSkillMultipleTimes"), 2) with { CardTargetSlot = "card1" });
        ChaosChoices.TryCompile(repeatedSkill, false, 1, repeatedSkill.Operations, out var repeatSkill);
        var repeatedPlay = Execute(repeatSkill, in autoplay);
        check(repeatedPlay.HistoryFinishedPlays == 2 && Uids(in repeatedPlay, HotPileKind.Discard).SequenceEqual((ushort[])[32]),
            "Regent plays the same filtered skill UID twice, including its second play from discard");
        var cheapest = State((41, 3, HotPileKind.Hand), (42, 2, HotPileKind.Hand), (43, 3, HotPileKind.Hand));
        cheapest.Energy = 4;
        cheapest.Cards[0].BaseEnergyCost = 1;
        cheapest.Cards[1].BaseEnergyCost = 1;
        cheapest.Cards[2].BaseEnergyCost = -1;
        cheapest.Cards[2].Flags |= HotCardFlags.CostsX;
        var cheap = Execute(Step(Amount(Atom("F:PlayCheapest"), 2)), in cheapest);
        check(Uids(in cheap, HotPileKind.Discard).SequenceEqual((ushort[])[43, 41]) && cheap.HistoryFinishedPlays == 2,
            "Fool orders X by printed cost and keeps hand order for ties in its original snapshot");
        var grantSly = Execute(Step(Atom("I:GrantSlyToHandSkillThisTurn")), in autoplay);
        check((grantSly.Cards[1].Flags & HotCardFlags.IsSlyThisTurn) != 0 && (autoplay.Cards[1].Flags & HotCardFlags.IsSlyThisTurn) == 0,
            "one-turn Sly grants the eligible skill a branch-local flag");
        var exhaustPlay = Atom("I:PlayExhaustedShivsAtTarget");
        var exhaustUpgrade = Card(exhaustPlay) with { Upgrade = new(1, [new(CardUpgradeKind.UpgradeReferencedCards, 0)], "", [], "") };
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.IsShivTag))!.SetValue(rules.Cards[2], true);
        var daggers = State((51, 2, HotPileKind.Exhaust), (52, 3, HotPileKind.Exhaust), (53, 2, HotPileKind.Exhaust));
        ChaosChoices.TryCompile(exhaustUpgrade, true, 0, [exhaustPlay], out var exhaustPlayStep);
        HotColdSidecar? cardCold = null;
        scratch.BeginAction([]);
        ChaosChoices.Execute(exhaustPlayStep, ref daggers, ref cardCold, rules, scratch, 0, 0);
        check(daggers.HistoryFinishedPlays == 2 && Uids(in daggers, HotPileKind.Discard).SequenceEqual((ushort[])[51, 53]) &&
            daggers.Cards[daggers.DiscardStart].UpgradeLevel == 1 && Uids(in daggers, HotPileKind.Exhaust).SequenceEqual((ushort[])[52]),
            "exhaust autoplay finds Shiv-tagged instances and upgrades each before its play on the original target");
        var toSoul = Atom("I:Transform") with { DerivativeId = "soul" };
        var originals = State((61, 2, HotPileKind.Hand), (62, 3, HotPileKind.Hand), (63, 2, HotPileKind.Hand));
        originals.Cards[0].LocalKeywordsMask = HotCardKeywordMask.Retain;
        var transformed = Execute(Step(toSoul), in originals);
        check(transformed.HistoryCardsGenerated == 2 && transformed.HandCount == 3 && transformed.Cards[0].CardDefId == 5 &&
            transformed.Cards[1].CardDefId == 5 && transformed.Cards[0].CardUid == 100 && transformed.Cards[1].CardUid == 101 &&
            transformed.Cards[0].LocalKeywordsMask == HotCardKeywordMask.None && transformed.Cards[2].CardUid == 62 && originals.Cards[0].CardUid == 61,
            "fixed transformations use native batch position and UID allocation, leave non-Attacks in hand, and honor the AA token binding");
        var seance = Atom("I:ProxyAtomic_Seance") with { DerivativeId = "soul" };
        var drawPool = State((71, 2, HotPileKind.Draw), (72, 3, HotPileKind.Draw));
        var tarot = Execute(Step(Amount(seance, 1)), in drawPool, new HotChoiceSelection(HotChoiceKind.DrawPile, 72, 3));
        check(tarot.DrawCount == 2 && tarot.Cards[tarot.DrawStart].CardUid == 71 && tarot.Cards[tarot.DrawStart + 1].CardDefId == 5 &&
            tarot.Cards[tarot.DrawStart + 1].CardUid == 100 && tarot.HistoryCardsGenerated == 1,
            "Seance transforms the selected draw-pile UID in its original pile without drawing or consuming card RNG");
        var xPlay = Atom("I:PlayTopXCards");
        var xCard = Card(xPlay) with { Cost = -1 };
        check(ChaosHotCompiler.TryCompile(xCard, false, out var xProgram, out _) && xProgram.Direct != null,
            "AA top-X autoplay compiles the native captured-energy slot");
        var xState = State((81, 3, HotPileKind.Draw));
        xState.Cards[xState.PlayStart].Flags |= HotCardFlags.CostsX;
        xState.Cards[xState.PlayStart].CapturedEnergy = 2;
        xState.Rng[(int)HotRngStream.Shuffle] = HotRng.CreateFromSeed(seed);
        scratch.BeginAction([]);
        ChaosDirect.Execute(ref xState, ref cardCold, rules, scratch, 0, -1, 0, xProgram);
        check(xState.HistoryFinishedPlays == 2 && xState.Rng[(int)HotRngStream.Shuffle].Counter == 1 &&
            Uids(in xState, HotPileKind.Discard).SequenceEqual((ushort[])[81]),
            "AA top-X resolves one play at a time and can shuffle the just-played card back for the next repetition");
    }
}
