using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using AutoAnthonyCombatSolverBridge.Translation.Handlers;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

internal static class FoolOperationChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
        var atoms = CharacterComponentCatalogs.Get(fool).Atoms;
        GeneratorOperation Op(string template)
        {
            var atom = atoms.Single(atom => atom.Template == template);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            return new(template, atom.Scope, "unused", new Dictionary<string, int>(), RuntimeSpec:
                spec with { Values = spec.Values.Select(slot => slot with { BaseValue = 3 }).ToArray() });
        }
        var solver = Assembly.Load("CombatSolver");
        object Empty(string name) => RuntimeHelpers.GetUninitializedObject(solver.GetType(name)!);
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var owner = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
        foreach (var field in typeof(Player).GetFields(fields).Where(field => field.FieldType == typeof(Creature))) field.SetValue(player, owner);
        foreach (var field in typeof(Creature).GetFields(fields).Where(field => field.FieldType == typeof(Player))) field.SetValue(owner, player);
        var combat = Empty("CombatSolver.SimulatedCombatState");
        var state = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionState");
        state.GetType().GetField("<CombatState>k__BackingField", fields)!.SetValue(state, combat);
        var playersField = state.GetType().GetField("_playerCombatStates", fields)!;
        var players = (IDictionary)Activator.CreateInstance(playersField.FieldType)!;
        playersField.SetValue(state, players);
        var playerState = RuntimeHelpers.GetUninitializedObject(players.GetType().GetGenericArguments()[1]);
        players.Add(player, playerState);
        var liveField = playerState.GetType().GetField("_liveState", fields)!;
        var liveState = RuntimeHelpers.GetUninitializedObject(liveField.FieldType);
        liveField.FieldType.GetField("_player", fields)!.SetValue(liveState, player);
        liveField.SetValue(playerState, liveState);
        var simulator = Empty("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator");
        simulator.GetType().GetField("<State>k__BackingField", fields)!.SetValue(simulator, state);
        var mirror = Empty("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext");
        mirror.GetType().GetProperty("Simulator")!.SetValue(mirror, simulator);
        OperationExecutionContext Context(GeneratorOperation operation, Creature? target = null, int lastDamage = 0,
            GeneratorOperation[]? preceding = null)
        {
            preceding ??= [];
            var card = TestChaosCard.Create([.. preceding, operation]);
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(card, true);
            card.Owner = player;
            foreach (var field in typeof(ChaosCardModel).GetFields(fields).Where(field => field.FieldType == typeof(string))) field.SetValue(card, "");
            typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(card, new DynamicVarSet([]));
            typeof(ChaosCardModel).GetField("_capturedExternalDamageBonuses", fields)!.SetValue(card, new Dictionary<int, int>());
            var predictedType = solver.GetType("CombatSolver.Engine.Common.PredictedCard")!;
            mirror.GetType().GetProperty("Card")!.SetValue(mirror, Activator.CreateInstance(predictedType, [card, card]));
            mirror.GetType().GetProperty("CardPlay")!.SetValue(mirror, new CardPlay
            {
                Card = card, Player = player, Target = target, Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                PlayCount = 1, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard
            });
            return (OperationExecutionContext)Activator.CreateInstance(typeof(OperationExecutionContext),
                [mirror, card, new OperationShape(preceding.Length, operation.Scope, operation.RuntimeSpec!), target, false,
                    new OperationResolutionState { LastDamageDealt = lastDamage }, 0m, null, false, true])!;
        }

        var routes = new (string Template, Type Power)[]
        {
            ("F:Aim", typeof(AimPower)), ("F:Stretch", typeof(StretchPower)),
            ("F:TemporaryThorns", typeof(ChoBarbsPower)), ("F:OnlyCardsThisTurn", typeof(EncorePower)),
            ("F:MelodyReplay", typeof(KiVersePower)), ("F:Quietus", typeof(QuietusPower)),
            ("F:Honing", typeof(HoningPower)), ("F:Serrated", typeof(SerratedArrowsPower)),
            ("F:NextCardFree", typeof(FreeCardPower)), ("F:ShotVulnerable", typeof(DislikeYouPower))
        };
        var handler = new PowerHandler();
        foreach (var (template, _) in routes)
        {
            var operation = Op(template);
            check(handler.ValidateSupport(new(0, operation.Scope, operation.RuntimeSpec!)) is null,
                "Fool native power route is admitted: " + template);
        }
        var harmony = new Harmony("aa_bridge_fool_native_power_routes");
        var apply = combat.GetType().GetMethod("ApplyPowerFromSource")!;
        harmony.Patch(apply, prefix: new HarmonyMethod(typeof(FoolPowerCallCapture).GetMethod("Prefix")!));
        try
        {
            foreach (var (template, power) in routes.Where(route => route.Template != "F:ShotVulnerable"))
            {
                var context = Context(Op(template));
                FoolPowerCallCapture.Arguments = [];
                handler.Execute(context);
                var captured = FoolPowerCallCapture.Arguments;
                check(captured.Length == 5 && Equals(captured[0], power) && ReferenceEquals(captured[1], owner)
                    && Equals(captured[2], 3) && ReferenceEquals(captured[3], owner) && ReferenceEquals(captured[4], context.Card),
                    "Fool power uses native branch application with amount and source: " + template);
            }
            FoolPowerCallCapture.Arguments = [];
            handler.Execute(Context(Op("F:ShotVulnerable")));
            check(FoolPowerCallCapture.Arguments.Length == 0, "Fool enemy power with no target is a no-op");
            var target = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
            var creaturesField = state.GetType().GetField("_creatures", fields)!;
            var creatures = (IDictionary)Activator.CreateInstance(creaturesField.FieldType)!;
            var victim = RuntimeHelpers.GetUninitializedObject(creatures.GetType().GetGenericArguments()[1]);
            var hp = victim.GetType().GetField("<CurrentHp>k__BackingField", fields)!;
            hp.SetValue(victim, 10);
            creatures.Add(target, victim);
            creaturesField.SetValue(state, creatures);
            var enemyContext = Context(Op("F:ShotVulnerable"), target);
            handler.Execute(enemyContext);
            check(Equals(FoolPowerCallCapture.Arguments[0], typeof(DislikeYouPower))
                && ReferenceEquals(FoolPowerCallCapture.Arguments[1], target)
                && ReferenceEquals(FoolPowerCallCapture.Arguments[4], enemyContext.Card),
                "Fool shot vulnerability uses the living branch target and source card");
            hp.SetValue(victim, 0);
            FoolPowerCallCapture.Arguments = [];
            handler.Execute(enemyContext);
            check(FoolPowerCallCapture.Arguments.Length == 0, "Fool shot vulnerability skips a target killed only in this branch");

            var foolHandler = (IOperationHandler)Activator.CreateInstance(typeof(OperationExecutionContext).Assembly
                .GetType("AutoAnthonyCombatSolverBridge.Translation.Handlers.FoolOperationHandler", throwOnError: true)!)!;
            foreach (var template in new[] { "F:CreateSadness", "F:CreateJoy", "F:ArrowSlots", "F:StretchFromDamage", "F:SplashDamage",
                         "F:TransformSadnessToJoy", "F:ExhaustSadness", "F:ExhaustShoot", "F:Dislodge" })
            {
                var operation = Op(template);
                check(foolHandler.ValidateSupport(new(0, operation.Scope, operation.RuntimeSpec!)) is null,
                    "Fool action native shape is admitted: " + template);
            }
            var shotOperation = Op("F:CreateTheShot");
            check(foolHandler.ValidateSupport(new(0, shotOperation.Scope, shotOperation.RuntimeSpec!)) is null,
                "Fool generated The Shot is admitted with operation-local exhaust lineage");
            var createShot = combat.GetType().GetMethods().Single(method => method.Name == "CreateCard" && method.IsGenericMethod)
                .MakeGenericMethod(typeof(MegaCrit.Sts2.Core.Models.Cards.TheShot));
            harmony.Patch(createShot, prefix: new HarmonyMethod(typeof(FoolShotCallCapture).GetMethod("CreatePrefix")!));
            harmony.Patch(simulator.GetType().GetMethod("AddGeneratedCardToCombat")!,
                prefix: new HarmonyMethod(typeof(FoolShotCallCapture).GetMethod("AddPrefix")!));
            foreach (var exhaustedCount in new[] { 2, 0 })
            {
                var shotContext = Context(shotOperation, preceding: [Op("F:ExhaustSadness"), Op("F:ExhaustShoot")]);
                var byOperation = (IDictionary)typeof(OperationResolutionState).GetProperty("ExhaustedByOperation")!.GetValue(shotContext.Resolution)!;
                var listType = byOperation.GetType().GetGenericArguments()[1];
                IList Exhausted(int count)
                {
                    var list = (IList)Activator.CreateInstance(listType)!;
                    for (var index = 0; index < count; index++) list.Add(mirror.GetType().GetProperty("Card")!.GetValue(mirror)!);
                    return list;
                }
                byOperation.Add(0, Exhausted(5));
                byOperation.Add(1, Exhausted(exhaustedCount));
                var shot = (MegaCrit.Sts2.Core.Models.Cards.TheShot)RuntimeHelpers.GetUninitializedObject(typeof(MegaCrit.Sts2.Core.Models.Cards.TheShot));
                typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(shot, true);
                typeof(CardModel).GetField("_dynamicVars", fields)!.SetValue(shot, new DynamicVarSet([new ExtraDamageVar(10m)]));
                FoolShotCallCapture.Created = shot;
                FoolShotCallCapture.Added = [];
                foolHandler.Execute(shotContext);
                var count = typeof(MegaCrit.Sts2.Core.Models.Cards.TheShot).GetField("_cardsExhaustedByFlorescence", fields)!.GetValue(shot);
                check(Equals(count, (decimal)exhaustedCount) && shot.DynamicVars.ExtraDamage.BaseValue == 3m,
                    "The Shot stores only its matching exhaust operation count and the configured damage multiplier: " + exhaustedCount);
                check(FoolShotCallCapture.Added.Length == 5 && Equals(FoolShotCallCapture.Added[1], PileType.Hand)
                    && ReferenceEquals(FoolShotCallCapture.Added[2], player),
                    "The Shot is handed to native simulated generation for its owner");
            }
            var stretch = Context(Op("F:StretchFromDamage"), lastDamage: 7);
            foolHandler.Execute(stretch);
            check(Equals(FoolPowerCallCapture.Arguments[0], typeof(StretchPower)) && Equals(FoolPowerCallCapture.Arguments[2], 7),
                "Fool damage-derived stretch uses the resolved damage instead of printed amount");
            FoolPowerCallCapture.Arguments = [];
            foolHandler.Execute(Context(Op("F:StretchFromDamage"), lastDamage: 0));
            check(FoolPowerCallCapture.Arguments.Length == 0, "zero resolved damage does not grant stretch");
            var refund = Context(Op("F:RefundStretch"), lastDamage: 99);
            var stretchAtStart = typeof(OperationResolutionState).GetProperty("StretchAtPlayStart")!;
            stretchAtStart.SetValue(refund.Resolution, 6);
            foolHandler.Execute(refund);
            check(Equals(FoolPowerCallCapture.Arguments[0], typeof(StretchPower)) && Equals(FoolPowerCallCapture.Arguments[2], 6),
                "Fool stretch refund uses play-start Stretch rather than damage or printed amount");
            stretchAtStart.SetValue(refund.Resolution, 0);
            FoolPowerCallCapture.Arguments = [];
            foolHandler.Execute(refund);
            check(FoolPowerCallCapture.Arguments.Length == 0, "Fool stretch refund without captured Stretch is a no-op");

            var createSadness = combat.GetType().GetMethods().Single(method => method.Name == "CreateCard" && method.IsGenericMethod)
                .MakeGenericMethod(typeof(MegaCrit.Sts2.Core.Models.Cards.Sadness));
            harmony.Patch(createSadness, prefix: new HarmonyMethod(typeof(FoolShotCallCapture).GetMethod("SadnessPrefix")!));
            FoolShotCallCapture.Sadness = (MegaCrit.Sts2.Core.Models.Cards.Sadness)RuntimeHelpers.GetUninitializedObject(typeof(MegaCrit.Sts2.Core.Models.Cards.Sadness));
            var transformation = Context(Op("F:TransformThisToSadness"));
            foolHandler.Execute(transformation);
            check(ReferenceEquals(transformation.Card.TransformIntoAfterPlay, FoolShotCallCapture.Sadness),
                "Fool final ordinary play schedules the native branch Sadness transformation");
            check(Equals(typeof(ChaosCardModel).GetField("_requestedPostPlayPile", fields)!.GetValue(transformation.Card), PileType.Hand),
                "Fool Sadness transformation records the native request to return to hand");
            var triggeredTransformation = Context(Op("F:TransformThisToSadness")) with { IsTriggered = true };
            foolHandler.Execute(triggeredTransformation);
            check(triggeredTransformation.Card.TransformIntoAfterPlay is null, "Fool triggered effects do not transform their source after play");
            var seriesTransformation = Context(Op("F:TransformThisToSadness"));
            mirror.GetType().GetProperty("CardPlay")!.SetValue(mirror, new CardPlay
            {
                Card = seriesTransformation.Card, Player = player, Target = null,
                Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                PlayCount = 2, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard
            });
            foolHandler.Execute(seriesTransformation);
            check(seriesTransformation.Card.TransformIntoAfterPlay is null, "Fool earlier replay leaves transformation for the final play in the series");

            var arrows = Context(Op("F:ArrowSlots"));
            foolHandler.Execute(arrows);
            var available = simulator.GetType().GetMethod("AvailableArrows")!;
            check(Equals(available.Invoke(simulator, [player]), 3), "Fool arrow slots update real simulated arrow state");
            var conditionType = typeof(OperationExecutionContext).Assembly.GetType("AutoAnthonyCombatSolverBridge.Translation.ConditionEvaluator")!;
            var evaluate = conditionType.GetMethod("Evaluate", methods)!;
            var impaledContext = Context(Op("F:IfImpaled"), target);
            var snapshot = new OperationResolutionState();
            var wasImpaled = typeof(OperationResolutionState).GetProperty("TargetWasImpaled")!;
            var shotArrow = typeof(OperationResolutionState).GetProperty("ShotArrow")!;
            bool ArrowCondition(string template) => (bool)evaluate.Invoke(null, [impaledContext.Card, Op(template), mirror, snapshot])!;
            combat.GetType().GetField("_effectivePowers", fields)!.SetValue(combat, Array.Empty<PowerModel>());
            check(!ArrowCondition("F:IfImpaled"), "Fool Impaled condition starts false without a current or snapshotted arrow");
            wasImpaled.SetValue(snapshot, true);
            check(ArrowCondition("F:IfImpaled"), "Fool Impaled condition preserves the play-start snapshot after arrows are removed");
            wasImpaled.SetValue(snapshot, false);
            var impaled = (ImpaledPower)RuntimeHelpers.GetUninitializedObject(typeof(ImpaledPower));
            typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(impaled, true);
            typeof(PowerModel).GetField("_owner", fields)!.SetValue(impaled, target);
            typeof(PowerModel).GetField("_amount", fields)!.SetValue(impaled, 1);
            combat.GetType().GetField("_effectivePowers", fields)!.SetValue(combat, new PowerModel[] { impaled });
            check(ArrowCondition("F:IfImpaled"), "Fool Impaled condition sees arrows newly added to the branch");
            check(!ArrowCondition("F:IfOwnImpaled"), "Fool own-arrow condition rejects an arrow without this owner's applier");
            typeof(PowerModel).GetField("_applier", fields)!.SetValue(impaled, owner);
            check(ArrowCondition("F:IfOwnImpaled"), "Fool own-arrow condition uses the branch power's applier");
            check(!ArrowCondition("F:IfShotSucceeded"), "Fool shot-success condition starts false");
            shotArrow.SetValue(snapshot, true);
            check(ArrowCondition("F:IfShotSucceeded"), "Fool shot-success condition uses this play's resolved arrow result");
            // Restore the card currently inspected by the remaining condition checks.
            arrows = Context(Op("F:ArrowSlots"));
            var arrowCondition = Op("F:IfArrow");
            check((bool)evaluate.Invoke(null, [arrows.Card, arrowCondition, mirror, new OperationResolutionState()])!,
                "Fool arrow condition sees arrows added to the branch");
            var arrowsField = playerState.GetType().GetField("_arrows", fields)!;
            ((IList)arrowsField.GetValue(playerState)!).Clear();
            check(!(bool)evaluate.Invoke(null, [arrows.Card, arrowCondition, mirror, new OperationResolutionState()])!,
                "Fool arrow condition does not reuse stale availability");

            bool Condition(string template) => (bool)evaluate.Invoke(null,
                [arrows.Card, Op(template), mirror, new OperationResolutionState()])!;
            check(!Condition("F:IfKi") && !Condition("F:IfWahCho") && !Condition("F:IfChoKi"),
                "Fool melody conditions start false without finished melodies");
            void FinishMelody(Player actor, MegaCrit.Sts2.Core.Entities.Cards.CardTag tag)
            {
                var melody = (FoolMelodyFixtureCard)RuntimeHelpers.GetUninitializedObject(typeof(FoolMelodyFixtureCard));
                melody.Melody = tag;
                var play = new CardPlay { Card = melody, Player = actor, Target = null, Resources = new ResourceInfo { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                    PlayCount = 1, PlayIndex = 0, IsAutoPlay = false, ResultPile = PileType.Discard };
                combat.GetType().GetMethod("RecordMelodyFinished", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(combat, [play]);
            }
            FinishMelody((Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)), MegaCrit.Sts2.Core.Entities.Cards.CardTag.Ki);
            check(!Condition("F:IfKi"), "another player's melody does not satisfy this card's condition");
            FinishMelody(player, MegaCrit.Sts2.Core.Entities.Cards.CardTag.Ki);
            check(Condition("F:IfKi") && Condition("F:IfChoKi") && !Condition("F:IfWahCho"),
                "Fool conditions read the real simulated finished melody state");
            FinishMelody(player, MegaCrit.Sts2.Core.Entities.Cards.CardTag.Wah);
            check(Condition("F:IfWahCho"), "Fool either-melody condition accepts its first alternative");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}

internal sealed class FoolMelodyFixtureCard : CardModel
{
    private FoolMelodyFixtureCard() : base(0, CardType.Skill, CardRarity.Common, TargetType.Self) { }
    internal MegaCrit.Sts2.Core.Entities.Cards.CardTag Melody;
    public override IEnumerable<MegaCrit.Sts2.Core.Entities.Cards.CardTag> Tags => [Melody];
}

internal static class FoolPowerCallCapture
{
    internal static object[] Arguments = [];
    public static bool Prefix(object[] __args) { Arguments = __args; return false; }
}

internal static class FoolShotCallCapture
{
    internal static MegaCrit.Sts2.Core.Models.Cards.TheShot Created = null!;
    internal static MegaCrit.Sts2.Core.Models.Cards.Sadness Sadness = null!;
    internal static object[] Added = [];
    public static bool CreatePrefix(ref MegaCrit.Sts2.Core.Models.Cards.TheShot __result) { __result = Created; return false; }
    public static bool SadnessPrefix(ref MegaCrit.Sts2.Core.Models.Cards.Sadness __result) { __result = Sadness; return false; }
    public static bool AddPrefix(object[] __args) { Added = __args; return false; }
}
