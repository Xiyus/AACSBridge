using System.Text.Json;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

// An optional test mod. Its manifest and fixed-sample request are present only in an isolated test profile.
[ModInitializer(nameof(Initialize))]
public static partial class FixedSampleGameChecks
{
    private sealed record Sample(int Seed, int Slot);
    private sealed record Request(int Seed, string Character, int[]? Slots = null, bool PlayGeneratedFirst = false,
        Sample[]? Samples = null, bool Trace = false, int? FirstTarget = null, bool CompareImmediate = false,
        SignedSnapshotCase? SignedSnapshot = null);
    private sealed record Result(int Seed, int Slot, bool Upgraded, string Entry, string Description, int Choices, int FollowupPlays, int EndTurns, string? Error, List<string>? Trace);
    private static Request? request;
    private static string output = "";
    private static bool ran;
    private static Harmony? poolSetup;
    [ThreadStatic] private static bool exercising;
    private static Sample[] cases = [];
    private static readonly Dictionary<(GeneratedCharacter, int), GeneratedCard[]> Cards = new();

    public static void Initialize()
    {
        string folder = Path.Combine(Environment.GetEnvironmentVariable("APPDATA")!, "SlayTheSpire2");
        string config = Path.Combine(folder, "aacs-fixed-test.json");
        if (!File.Exists(config)) return;
        request = JsonSerializer.Deserialize<Request>(File.ReadAllText(config))!;
        cases = request.Samples ?? (request.Slots ?? []).Select(slot => new Sample(request.Seed, slot)).ToArray();
        if (cases.Length == 0 || cases.Any(s => s.Slot is < 0 or >= 70) || cases.Distinct().Count() != cases.Length)
            throw new InvalidDataException("The fixed sample must contain distinct seed/slot pairs between slots 0 and 69.");
        output = Path.Combine(folder, "aacs-fixed-result.json");
        var h = new Harmony("AACS.Tests.FixedSample");
        var bridge = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "AACSBridge.Hot");
        var scope = bridge.GetType("AutoAnthonyCombatSolverBridge.HotKernel.HotPatchScope", true)!;
        AccessTools.DeclaredMethod(scope, "Run").Invoke(null, [h, (Action)(() => Install(h))]);
    }

    private static void Install(Harmony h)
    {
        poolSetup = h;
        h.Patch(AccessTools.DeclaredMethod(typeof(ChaosRunDefinitions), "SetDefinitions"),
            prefix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(UseSample)));
        h.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder.BuilderContext), nameof(HotRootBuilder.BuilderContext.PreRegisterCatalogPowersAndOrbs)),
            postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(IncludeCaseModels)));
        h.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive)),
            prefix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(FinishPoolSetup)) { priority = Priority.First },
            postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(CheckRoot)) { priority = Priority.Last });
        if (request!.PlayGeneratedFirst) h.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.EnumerateLegalActionsCore)),
            postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(ChooseFirstMove)) { priority = Priority.Last });
        if (request.Trace)
        {
            h.Patch(AccessTools.DeclaredMethod(typeof(CombatHistory), nameof(CombatHistory.CardPlayStarted)),
                postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(RecordNativePlay)));
            h.Patch(AccessTools.DeclaredMethod(typeof(CombatHistory), nameof(CombatHistory.DamageReceived)),
                postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(RecordNativeHit)));
            h.Patch(AccessTools.DeclaredMethod(typeof(OrbCmd), nameof(OrbCmd.EvokeNext)),
                prefix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(RecordNativeEvoke)));
        }
        if (request.CompareImmediate)
            h.Patch(AccessTools.DeclaredMethod(typeof(CombatHistory), nameof(CombatHistory.CardPlayFinished)),
                postfix: new HarmonyMethod(typeof(FixedSampleGameChecks), nameof(RecordImmediateOutcome)));
        if (request.SignedSnapshot != null) InstallSignedSnapshotChecks(h);
    }

    // Fixtures install concrete card data during run setup. Combat verifies and executes the
    // original AA code, so remove the data-injection hook before the first live root is built.
    private static void FinishPoolSetup()
    {
        var setup = Interlocked.Exchange(ref poolSetup, null);
        if (setup != null) setup.Unpatch(AccessTools.DeclaredMethod(typeof(ChaosRunDefinitions), "SetDefinitions"),
            AccessTools.DeclaredMethod(typeof(FixedSampleGameChecks), nameof(UseSample)));
    }

    private sealed record Outcome(string Card, bool Upgraded, int Energy, int Block, string[] Hand, int EtherealInHand);
    private static Outcome? prediction;
    private static bool compared;
    private static void PredictImmediate(HotRootBundle root)
    {
        var state = root.RootState;
        var cold = root.RootCold;
        var rules = root.Rules;
        var actions = new HotAction[512];
        int count = HotCombatEngine.EnumerateLegalActions(in state, cold, rules, actions);
        var matches = actions.Take(count).Where(a => a.Kind == HotActionKind.PlayCard &&
            rules.Cards[state.Cards[a.SlotOrHandIdx].CardDefId].Entry.StartsWith("CHAOS_", StringComparison.Ordinal)).ToArray();
        if (matches.Length == 0) return; // The runner can build a root before injecting the test hand.
        var action = matches.Single();
        var card = state.Cards[action.SlotOrHandIdx];
        Advance(ref state, ref cold, rules, new HotExecScratch(), action);
        prediction = new(rules.Cards[card.CardDefId].Entry, card.UpgradeLevel > 0, state.Energy, state.Player.Block,
            Enumerable.Range(0, state.HandCount).Select(i => rules.Cards[state.Cards[i].CardDefId].Entry).ToArray(),
            Enumerable.Range(0, state.HandCount).Count(i => (state.Cards[i].LocalKeywordsMask & HotCardKeywordMask.Ethereal) != 0));
    }

    private static void RecordImmediateOutcome(CardPlay cardPlay)
    {
        if (prediction is not { } expected || cardPlay.Card.Id.Entry != expected.Card) return;
        prediction = null;
        compared = true;
        var player = cardPlay.Player;
        var hand = PileType.Hand.GetPile(player).Cards;
        var actual = new Outcome(cardPlay.Card.Id.Entry, cardPlay.Card.IsUpgraded, player.PlayerCombatState!.Energy,
            player.Creature.Block, hand.Select(c => c.Id.Entry).ToArray(),
            hand.Count(c => c.GetKeywordsWithSources(KeywordSources.Local).Contains(CardKeyword.Ethereal)));
        bool matches = expected.Upgraded == actual.Upgraded && expected.Energy == actual.Energy &&
            expected.Block == actual.Block && expected.Hand.SequenceEqual(actual.Hand) &&
            expected.EtherealInHand == actual.EtherealInHand;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-immediate-outcome.json"),
            JsonSerializer.Serialize(new { matches, expected, actual }));
    }

    private static void RecordNativePlay(CardPlay cardPlay)
    {
        var combat = cardPlay.Player.PlayerCombatState!;
        var play = new { Turn = combat.TurnNumber, Card = cardPlay.Card.Id.Entry,
            Upgraded = cardPlay.Card.IsUpgraded, cardPlay.Resources.EnergySpent, cardPlay.PlayIndex, cardPlay.PlayCount,
            EnglishFace = cardPlay.Card is ChaosCardModel chaos ? ChaosRuntimeDescriptionCache.GetFormatted(chaos, false) : null,
            TargetHp = cardPlay.Target?.CurrentHp, Orbs = combat.OrbQueue.Orbs.Select(orb => orb.Id.Entry).ToArray() };
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-native-plays.jsonl"),
            JsonSerializer.Serialize(play) + Environment.NewLine);
    }

    private static void RecordNativeHit(CardModel? cardSource, DamageResult result)
    {
        if (cardSource is not ChaosCardModel source) return;
        var hit = new { Turn = source.Owner.PlayerCombatState?.TurnNumber, Card = source.Id.Entry,
            Melodies = MelodyCmd.MelodyCount(source.Owner), result.TotalDamage, result.OverkillDamage };
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-native-hits.jsonl"),
            JsonSerializer.Serialize(hit) + Environment.NewLine);
    }

    private static void RecordNativeEvoke(Player player, bool dequeue)
    {
        var combat = player.PlayerCombatState;
        if (combat?.OrbQueue.Orbs.FirstOrDefault() is not { } orb) return;
        var evoke = new { Turn = combat.TurnNumber, Orb = orb.Id.Entry, Dequeued = dequeue };
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-native-evokes.jsonl"),
            JsonSerializer.Serialize(evoke) + Environment.NewLine);
    }

    private static void ChooseFirstMove(in CombatHotState s, HotRules rules, Span<HotAction> dst, ref int __result)
    {
        if (exercising || s.PlayerTurnNumber > 1 || s.Counters[(int)HotCounterSlot.CardPlayStartsThisTurn] != 0) return;
        int found = 0;
        for (int i = 0; i < __result; i++)
        {
            var a = dst[i];
            if (a.Kind == HotActionKind.PlayCard && (request!.FirstTarget == null || a.TargetEnemySlot == request.FirstTarget) &&
                rules.Cards[s.Cards[a.SlotOrHandIdx].CardDefId].Entry.StartsWith("CHAOS_", StringComparison.Ordinal))
                dst[found++] = a;
        }
        if (found != 0) __result = found;
    }

    private static void IncludeCaseModels(HotRootBuilder.BuilderContext __instance)
    {
        if (request == null) return;
        var character = Enum.Parse<GeneratedCharacter>(request.Character, true);
        // Some starters and quest rewards are filtered out of random-generation pools.
        // Supply the case's exact cards through the live instance importer.
        __instance.EnsureCanonicalCardDef(ModelDb.Card<StrikeIronclad>());
        __instance.EnsureCanonicalCardDef(ModelDb.Card<DefendIronclad>());
        for (int slot = 0; slot < cases.Length; slot++)
            __instance.EnsureCardDefForLiveInstance(ChaosCardRegistry.Canonical(character, slot), null, 0, out _, out _, out _);
    }

    private static GeneratedCard At(GeneratedCharacter character, Sample sample)
    {
        if (!Cards.TryGetValue((character, sample.Seed), out var cards))
        {
            var generator = new RandomCardGenerator(character, sample.Seed);
            cards = Enumerable.Range(0, 70).Select(_ => generator.Generate()).ToArray();
            // The signed fixture reuses the generated delayed attack and its damage modifier.
            // An Attack form lets the native injector apply Sharp with a negative amount.
            if (request?.SignedSnapshot != null && string.Equals(character.ToString(), request.Character, StringComparison.OrdinalIgnoreCase))
                foreach (var example in cases.Where(c => c.Seed == sample.Seed))
                    cards[example.Slot] = cards[example.Slot] with { Type = GeneratedCardType.Attack };
            Cards.Add((character, sample.Seed), cards);
        }
        return cards[sample.Slot];
    }

    private static void UseSample(GeneratedCharacter character, ref ChaosRunDefinitions.InstalledPool pool)
    {
        if (request == null) return;
        var defs = pool.Cards.ToArray();
        bool selectedPool = string.Equals(character.ToString(), request.Character, StringComparison.OrdinalIgnoreCase);
        if (selectedPool && cases.Length > defs.Length) throw new InvalidOperationException("Insufficient in-game sample slots.");
        for (int i = 0; i < defs.Length; i++)
        {
            var card = At(character, selectedPool && i < cases.Length ? cases[i] : new(request.Seed, i % 70));
            defs[i] = defs[i] with { Card = card, RuntimeSpecs = card.Operations.Select(OperationRuntimeSpecCompiler.RequireStructured).ToArray(),
                UpgradeValueSlots = card.Upgrade?.Effects.Select(e => e.ValueSlotId).ToArray() ?? [] };
        }
        pool = pool with { Cards = Array.AsReadOnly(defs) };
    }

    private static void CheckRoot(HotRootBundle __result)
    {
        if (request?.SignedSnapshot != null && !exercising) PredictSignedArm(__result);
        if (request?.CompareImmediate == true && !compared && prediction == null && !exercising)
        {
            try { PredictImmediate(__result); }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(Path.GetDirectoryName(output)!, "aacs-prediction-errors.log"), ex + Environment.NewLine);
            }
        }
        if (ran || request == null) return;
        ran = true;
        exercising = true;
        var rows = new List<Result>();
        try
        {
            var character = Enum.Parse<GeneratedCharacter>(request.Character, true);
            for (int liveSlot = 0; liveSlot < cases.Length; liveSlot++)
            {
                var sample = cases[liveSlot];
                var model = (ChaosCardModel)ChaosCardRegistry.Canonical(character, liveSlot);
                foreach (bool upgraded in new[] { false, true })
                {
                    string? error = null;
                    List<string>? trace = request.Trace ? [] : null;
                    int choices = 0, followups = 0, ends = 0;
                    try
                    {
                        if (!ReferenceEquals(model.Generated, At(character, sample)))
                            throw new InvalidOperationException("The installed sample differs from the generator fixture.");
                        var def = __result.Rules.Cards.First(d => d.Entry == model.Id.Entry);
                        Exercise(__result, def, upgraded, model.Generated, ref choices, ref followups, ref ends, trace);
                    }
                    catch (Exception ex) { error = ex.ToString(); }
                    var definition = model.Generated;
                    string english = upgraded && definition.Upgrade is { } upgrade ? upgrade.UpgradedEnglishDescription : definition.EnglishDescription;
                    rows.Add(new(sample.Seed, sample.Slot, upgraded, model.Id.Entry, english, choices, followups, ends, error, trace));
                }
            }
        }
        finally
        {
            exercising = false;
            File.WriteAllText(output, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static void Exercise(HotRootBundle root, HotCardDef def, bool upgraded, GeneratedCard generated,
        ref int choices, ref int followups, ref int ends, List<string>? trace)
    {
        var rules = root.Rules;
        var state = root.RootState;
        var cold = root.RootCold;
        int printedEnergy = upgraded ? CardUpgradeGenerator.UpgradedEnergyCost(generated) : generated.Cost;
        int printedStars = upgraded ? CardUpgradeGenerator.UpgradedStarCost(generated) : generated.StarCost;
        state.Energy = checked((short)Math.Max(8, printedEnergy));
        state.Stars = checked((short)Math.Max(5, printedStars));
        state.Gold = 100;
        state.Player.CurrentHp = state.Player.MaxHp = 500;
        for (int i = 0; i < state.EnemyCount; i++)
            state.Enemies[i].Vital.CurrentHp = state.Enemies[i].Vital.MaxHp = 140;
        var fillers = rules.Cards.Where(d => d.Entry.StartsWith("STRIKE_", StringComparison.Ordinal) ||
            d.Entry.StartsWith("DEFEND_", StringComparison.Ordinal)).OrderBy(d => d.Entry).ToArray();
        if (fillers.Length < 2) throw new InvalidOperationException($"Missing stock sample cards ({fillers.Length} found across {rules.Cards.Length} definitions).");
        while (state.TotalCardCount != 0) HotPiles.RemoveCard(ref state, state.TotalCardCount - 1);
        for (int i = 0; i < 9; i++)
        {
            var filler = HotCombatEngine.CreateFreshCard(ref state, fillers[i % fillers.Length], false);
            var pile = i < 3 ? HotPileKind.Hand : i < 6 ? HotPileKind.Discard : HotPileKind.Draw;
            if (pile == HotPileKind.Draw && generated.Operations.Any(o => o.Template == "C:playableIfDrawPileEmpty")) continue;
            HotPiles.AddCard(ref state, in filler, pile, HotPiles.ZoneCount(in state, pile));
        }
        var source = HotCombatEngine.CreateFreshCard(ref state, def, upgraded);
        int hand = HotPiles.AddCard(ref state, in source, HotPileKind.Hand, 0);
        var actions = new HotAction[512];
        int n = HotCombatEngine.EnumerateLegalActions(in state, cold, rules, actions);
        var plays = actions.Take(n).Where(a => a.Kind == HotActionKind.PlayCard && a.SlotOrHandIdx == hand).ToArray();
        if (plays.Length == 0) throw new InvalidOperationException(
            $"Missing from legal hand actions with {state.Energy} energy and {state.Stars} stars (base costs {source.BaseEnergyCost}/{source.BaseStarCost}).");
        var scratch = new HotExecScratch();
        choices += Advance(ref state, ref cold, rules, scratch, plays[0]);
        trace?.Add(HotContinuationStamp.CaptureFromHot(in state, cold, rules));
        for (int turn = 0; turn < 4 && !HotCombatEngine.IsOverOrEnding(in state); turn++)
        {
            foreach (var type in new[] { CardType.Attack, CardType.Skill })
            {
                n = HotCombatEngine.EnumerateLegalActions(in state, cold, rules, actions);
                foreach (var action in actions.AsSpan(0, n))
                {
                    if (action.Kind != HotActionKind.PlayCard) continue;
                    ushort id = state.Cards[action.SlotOrHandIdx].CardDefId;
                    if (!fillers.Any(d => d.DefId == id && d.Type == type)) continue;
                    choices += Advance(ref state, ref cold, rules, scratch, action);
                    trace?.Add(HotContinuationStamp.CaptureFromHot(in state, cold, rules));
                    followups++;
                    break;
                }
                if (HotCombatEngine.IsOverOrEnding(in state)) return;
            }
            choices += Advance(ref state, ref cold, rules, scratch, HotAction.EndTurn());
            trace?.Add(HotContinuationStamp.CaptureFromHot(in state, cold, rules));
            ends++;
            if (!HotCombatEngine.IsOverOrEnding(in state) && HotCombatEngine.HasPendingTurnSetup(in state))
            {
                choices += Advance(ref state, ref cold, rules, scratch, HotAction.TurnSetup());
                trace?.Add(HotContinuationStamp.CaptureFromHot(in state, cold, rules));
            }
        }
    }

    private static int Advance(ref CombatHotState state, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, HotAction action)
    {
        var prefix = new List<HotChoiceSelection>();
        for (int i = 0; i < scratch.Choices.Length; i++)
        {
            var branch = state;
            var branchCold = cold;
            var result = HotCombatEngine.Step(ref branch, ref branchCold, rules, scratch, action, prefix.ToArray());
            if (!result.NeedsChoice)
            {
                if (!result.Executed) throw new InvalidOperationException($"Action {action.Kind} was not executable.");
                var again = state;
                var againCold = cold;
                var replay = HotCombatEngine.Step(ref again, ref againCold, rules, scratch, action, prefix.ToArray());
                if (!replay.Executed || replay.NeedsChoice ||
                    HotContinuationStamp.CaptureFromHot(in branch, branchCold, rules) != HotContinuationStamp.CaptureFromHot(in again, againCold, rules))
                    throw new InvalidOperationException($"Choice replay diverged on {action.Kind}.");
                state = branch;
                cold = branchCold;
                return prefix.Count;
            }
            var options = new HotChoiceSelection[512];
            int count = HotCombatEngine.EnumerateChoiceOptions(in branch, branchCold, rules, scratch, options);
            if (count == 0) throw new InvalidOperationException($"No replayable option for {scratch.PendingChoiceKind}.");
            prefix.Add(options.Take(count).FirstOrDefault(o => o.Kind != HotChoiceKind.None, options[0]));
        }
        throw new InvalidOperationException("Choice resolution exceeded native scratch capacity.");
    }
}
