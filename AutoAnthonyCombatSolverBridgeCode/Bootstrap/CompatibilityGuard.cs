using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using HarmonyLib;

namespace AutoAnthonyCombatSolverBridge.Bootstrap;

/// <summary>守卫对其中一个被适配 Mod 观察到的全部事实。</summary>
public sealed record BridgeModFacts(
    string DisplayName,
    string? AssemblyPath,
    Version? ManifestVersion,
    Guid? Mvid,
    string? Sha256,
    int? SpecSchemaVersion,
    int? ComponentApiVersion,
    IReadOnlyList<string> MissingTypes,
    IReadOnlyList<string> MissingMembers);

/// <summary>必要接口检查结果；版本/行为漂移只触发强制保守模式。</summary>
public sealed record CompatibilityReport(
    bool IsCompatible,
    BridgeModFacts AutoAnthony,
    BridgeModFacts CombatSolver,
    IReadOnlyList<string> Failures,
    IReadOnlyList<string> Notes)
{
    public bool ForceConservativePlayability { get; init; }
    public const string MinimumAutoAnthonyVersion = "0.3.165";
    public const string TestedAutoAnthonyVersion = "0.3.139";
    public const string MinimumCombatSolverVersion = "0.51.9";
    public const string TestedCombatSolverVersion = "0.50.1";
}

/// <summary>
/// 启动期兼容性自检。在任何 Harmony 补丁应用之前、任何 CombatSolver 注册表被触碰之前运行，
/// 且全程纯反射（对两个 Mod 零编译期引用）——这样在 Mod 缺失时能安全报告"未加载"，
/// 而不是抛 TypeLoadException 崩掉。
///
/// 纪律（来自 CombatSolver 第三方适配文档与 AutoAnthony 的 COMPONENT_API）：
///  - 保存已审计参考版本，并在运行期核对接口/schema/行为契约；
///  - 必要接口不兼容时不注册；版本/行为漂移继续加载并排除未适配卡；
///  - 记录程序集 MVID + SHA256，让玩家和开发者能核对桥实际运行的二进制。
/// </summary>
public static class CompatibilityGuard
{
    // --- AutoAnthony 契约：桥依赖的类型与成员 -----------------------------------------------
    private static readonly (string Type, string[] Members)[] AutoAnthonyContract =
    [
        ("AutoAnthony.ChaosCardModel", ["Generated", "Definition", "AfterCardEnteredCombat", "OnPlay", "IsClone",
            "ExtraAim", "_requestedPostPlayPile", "_postPlayExhaustMovePile", "RequestPostPlayMove", "SetPostPlayTransformation",
            "OperationAmount", "CapturedExternalDamageBonus", "ExtraDamage", "ExtraBlock", "IsUpgraded", "HasStarCostX", "EnergyCost",
            "SetResolvedXValues", "ResolvedEnergyXValue", "ResolvedStarXValue"]),
        ("AutoAnthony.Patches.CharacterPoolPatchRouting", ["ActivePoolFor"]),
        ("ChaosCardGenerator.FoolComponentRules", ["FindTheShotExhaustSource"]),
        ("AutoAnthony.ChaosCardDefinition", ["Slot", "Card", "RuntimeSpecs", "UpgradeValueSlots"]),
        ("AutoAnthony.ChaosCardRegistry", ["IsGeneratedCardId", "TryGetGeneratedCardSlot", "Types", "TypesFor"]),
        ("AutoAnthony.ChaosRunDefinitions", ["ForSlot", "GetCards", "GetAllCards"]),
        ("AutoAnthony.ChaosOperationExecutor", ["Play", "EffectiveRuntimeSpec", "RequiresCompositePower",
            "RuntimeSpecValue", "DamagePropsForCardEffect", "BlockPropsForCardEffect", "ExecutableOperationCount",
            "CanBeRandomlyGeneratedInCombat", "OrbEvokeRepeatCount", "DerivativeIsUpgraded", "SimpleHandDerivativeProducerTemplates",
            "DependencyPrefix", "IsRepeatedDependencyDamagePayoff", "CardSelectorForSlot", "SelectionCountForEffect",
            "SkipsCardSelectionAtZero", "UpgradedOperationRepeatCount", "GeneratedCardsAreUpgraded", "DamageModifierSharesResolution",
            "RollingGrowthOwner", "DoomThresholdMultiplier", "GeneratedCardChoiceCandidateCount",
            "ExecutableDerivativeDiscardCount"]),
        ("AutoAnthony.ChaosDerivativeResolver", ["Create", "Definition", "Matches"]),
        ("AutoAnthony.ChaosCompositePower", ["ActivationRootIndex", "ConsumedFoolDeathTriggers", "FoolFirstArrowDislodged", "FoolAllMelodiesTriggered",
            "OwnedOperations", "OwnsOperation", "Definition", "Configure", "FireTriggers", "ConfigureTinkered",
            "CaptureMultiplayerState", "HasLiveEffects", "CapturedOperationValues", "WaitForNextTurn", "RemainingTurnTriggers",
            "IgnoreArmingCardPlay", "SourceTinkeredDefinitionPayload", "SourceUpgraded", "Permanent", "EffectiveOperationAmount",
            "HasRule", "RuleAmount", "TurnLimitedTriggerExpired", "EffectivePowerOperations", "EffectiveDescriptionOperations",
            "EffectiveDefinitionOperationAmount", "StartTriggerNeedsPlayerChoice", "LinkedEffectAmount", "HasTriggerWithLinkedEffect",
            "IsNthAttackPlayedThisTurnTrigger", "NthAttackPlayedThisTurnThreshold", "AdvanceRollingDamage"]),
        ("AutoAnthony.ComponentRuntimeApi", ["Register", "RegisterPackage", "ApiVersion"]),
        ("ChaosCardGenerator.GeneratedCard", ["Operations", "Cost", "Type", "Target", "Rarity", "Character", "StarCost", "HasStarCostX", "Tags"]),
        ("ChaosCardGenerator.GeneratorOperation", ["Template", "Scope", "Parameters", "RuntimeSpec", "CardTargetSlot", "RequiresSingleTarget", "OrbOutputId"]),
        ("ChaosCardGenerator.OrbSlotCatalog", ["ResolveOutput"]),
        ("ChaosCardGenerator.OperationRuntimeSpec",
            ["SchemaVersion", "Opcode", "Variant", "Target", "SourceZone", "DestinationZone", "CardFilter", "Flags", "Values", "Condition", "Trigger", "CurrentSchemaVersion", "Validate", "StableSignature"]),
        ("ChaosCardGenerator.RuntimeValueSlot", ["Id", "BaseValue", "Source", "Offset", "Upgradable", "Explicit"]),
        ("ChaosCardGenerator.RuntimeConditionSpec", ["Kind", "Subject", "ValueSlot"]),
        ("ChaosCardGenerator.RuntimeTriggerSpec", ["Kind", "Lifetime", "ThresholdSlot", "DurationSlot"]),
        ("ChaosCardGenerator.ComponentApi", ["ApiVersion"]),
        ("ChaosCardGenerator.OperationRuntimeSpecCompiler", ["RequireStructured", "GetOrCompile"]),
        ("ChaosCardGenerator.GeneratedCharacter", []),
    ];

    // --- CombatSolver 契约：0.1.0 注册将要写入的适配面 ---------------------------------------
    private static readonly (string Type, string[] Members)[] CombatSolverContract =
    [
        ("CombatSolver.Entry", ["ModId", "Initialize"]),
        ("CombatSolver.AdaptedCardOnPlayMirrors", ["Register", "Seal", "DescribeRegisteredCompositions"]),
        ("CombatSolver.ModelPredictionStateMirrors", ["RegisterRelic", "RegisterModifier", "Get"]),
        ("CombatSolver.PredictionModHookSubscriberCapture", ["Capture", "KnownPreRootSubscriberTypeNames"]),
        ("CombatSolver.PredictionModPatchAudit", ["CaptureCardOnPlay", "RegisterAdaptedMonsterMachine"]),
        ("CombatSolver.SimulatedCombatState", ["Apply", "ApplyPower", "GetPower", "GetAmount", "ResolveActionCardChoice",
            "ContinueAutoPrePlay", "ContinueScheduledAutoPlays", "ContinueBeforeHandDraw", "ReturnsToHandAfterPlaying",
            "ApplyReturningCardBeforeHandDraw", "MelodyCount", "PlayedMelody", "IsFirstMelodyPlay", "TarotPool", "Rules", "GetSadnessGeneratedBeforePrediction",
            "ApplyTemporaryStrengthLoss", "ApplyTemporaryStrengthGain", "ApplyTemporaryDexterity", "BeginCardPowerApplication", "CompleteCardPowerApplication",
            "AfterCardEnteredCombat", "_rootHistory", "_activeCardExecutionDeaths", "_returnToHandNextTurn"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Hooks.TurnStart.BeforeHandDrawMirrors", ["Register"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Hooks.ArrowMirrors", ["Shot", "Dislodged", "Impaled"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Hooks.Attack.AimPowerMirrors", ["ModifyDamageAdditive"]),
        ("CombatSolver.Engine.InCombat.Simulation.SimPlayerCombatState", ["GainArrowSlot"]),
        ("CombatSolver.Engine.Common.PredictionUtils", ["CloneCardStateForSimulation"]),
        ("CombatSolver.CardChoiceSupport", ["Apply", "Find", "RemoveTransformedCard", "AddTransformedCard"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Cards.CardResultLocationMirrors", ["Registry"]),
        ("CombatSolver.HandObservationPatch", ["Prefix"]),
        ("CombatSolver.NativeChoiceRuntime", ["Observe"]),
        ("CombatSolver.Engine.Common.ICombatPredictionEffectSink", ["ApplyPower", "ApplyPowerFromSource"]),
        ("CombatSolver.StrategicEffectMirrors", ["Register"]),
        ("CombatSolver.PowerHiddenStateMirrors", ["Register", "RegisterRootCapture"]),
        ("CombatSolver.PersistentPowerSupport", ["TriggerAfterSideTurnStart"]),
        ("CombatSolver.EndTurnPowerSupport", ["TriggerRegular"]),
        ("CombatSolver.ContinuationStamp", ["AppendPowers"]),
        ("CombatSolver.CombatBeamSolver", ["CaptureCardStateFingerprintForTesting"]),
        ("CombatSolver.StateFingerprint", ["First", "Second"]),
        ("CombatSolver.StateFingerprintBuilder", ["Add", "Finish"]),
        ("CombatSolver.CardChoiceMirrors", ["Register"]),
        ("CombatSolver.PowerDynamicVarWarmup", ["RegisterAdaptedCanonicalPower"]),
        ("CombatSolver.IncompatibleGameplayModException", []),
        ("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrors", ["Registry"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Cards.OnPlay.CardOnPlayMirrorContext", ["CardPlay", "Target", "OwnerState"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Cards.CardIsPlayableMirrors", ["Registry"]),
        ("CombatSolver.Engine.InCombat.Mirrors.Cards.CardIsPlayableMirrorContext", []),
        ("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator",
            ["Damage", "GainBlock", "GainEnergy", "LoseEnergy", "GainStars", "Draw", "Shuffle", "Discard", "Exhaust", "Heal", "Kill", "Upgrade",
             "AvailableArrows", "ImpaledBy", "ShootArrowAt", "DislodgeArrow", "AddGeneratedCardToCombat", "AddGeneratedCardsToCombat", "GetMaxHandSize"]),
        ("CombatSolver.Engine.Common.PredictedCard", ["Original", "Preview", "MutablePreview"]),
        ("CombatSolver.Engine.InCombat.Extensions.CombatCardGenerationExtensions",
            ["TransformationOptionPool", "GetForCombat", "GetDistinctUnlockedColorlessForCombat", "GetDistinctUnlockedCharacterCardsForCombat", "GetUnlockedCharacterCardsForCombat", "GetDistinctForCombat", "CreateRandomCardForTransform"]),
        // 扩展方法不在类型成员上，必须挂在其静态类的契约条目里检查（CreateClone/Simulate/SetToFreeThisTurn
        // 均为扩展方法——前三次实机测试各抓过一次此类契约错误）
        ("CombatSolver.Engine.InCombat.Simulation.CombatPredictedCardExtensions", ["CreateClone", "SetToFreeThisTurn", "SetToFreeThisCombat"]),
        ("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulatorExtensions", ["Simulate"]),
        ("CombatSolver.CardChoiceMirrors", ["Register", "TryGetSpec", "TryApply"]),
        ("CombatSolver.CardChoiceSpec", ["Effect", "SourcePile", "MinCount", "MaxCount", "Options"]),
        ("CombatSolver.Engine.InCombat.Simulation.CombatPredictionRngSet", []),
        ("CombatSolver.Engine.Common.Mirrors.MethodMirrorRegistry`2", ["Register", "RegisterIgnored", "RegisterInferrer", "TryInvokeRegistered", "Invoke"]),
        ("CombatSolver.Engine.Common.Mirrors.MethodMirrorRegistry`3", ["Register", "TryInvokeRegistered", "Invoke"]),
        ("CombatSolver.Engine.Common.Mirrors.ThirdPartyMirrorRegistration", ["Register", "RegisterResult"]),
        ("CombatSolver.Engine.InCombat.Mirrors.CombatMirrorContext`1", ["Simulator", "State", "Rng", "StateStore", "History", "CombatState"]),
        ("CombatSolver.Engine.Common.PredictionUnsupportedException", ["ForContent"]),
    ];

    private const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

    public static CompatibilityReport Run()
    {
        var failures = new List<string>();
        var notes = new List<string>();

        var aaAssembly = FindLoadedAssembly("AutoAnthony");
        var csAssembly = FindLoadedAssembly("CombatSolver");

        var aa = InspectMod("AutoAnthony", aaAssembly, "AutoAnthony.json", AutoAnthonyContract, failures, notes);
        var cs = InspectMod("CombatSolver", csAssembly, "CombatSolver.json", CombatSolverContract, failures, notes);
        VerifyGrowthContract(aaAssembly, failures);

        aa = VerifyAutoAnthonyVersions(aaAssembly, aa, failures, notes);
        VerifyCombatSolverVersions(csAssembly, cs, failures, notes);
        VerifyGameContract(failures, notes);
        AuditChaosCardOnPlayPatches(aaAssembly, notes);
        VerifyCompositeSeams(aa, cs, csAssembly, failures);
        var drift = new List<string>();
        DetectBehaviorDrift(aa, cs, csAssembly, drift);
        foreach (var warning in drift.Take(12)) notes.Add($"兼容性提示：{warning}");
        if (drift.Count > 12) notes.Add($"行为基线共 {drift.Count} 处差异，启动日志列出前 12 处。");
        var conservative = RequiresConservativeMode(aa.ManifestVersion, cs.ManifestVersion, drift.Count);
        if (conservative) notes.Add("依赖版本或行为基线不匹配：桥继续加载，强制保守排除未适配卡；AA_BRIDGE_STRICT 不覆盖此模式。行为等价仍需复测。");
        return new CompatibilityReport(failures.Count == 0, aa, cs, failures, notes)
        { ForceConservativePlayability = conservative };
    }

    internal static bool RequiresConservativeMode(Version? anthony, Version? solver, int behaviorDrifts)
        => anthony != Version.Parse(CompatibilityReport.TestedAutoAnthonyVersion)
            || solver != Version.Parse(CompatibilityReport.TestedCombatSolverVersion) || behaviorDrifts > 0;

    private static void VerifyGrowthContract(Assembly? assembly, List<string> failures)
    {
        if (assembly is null) return;
        var card = assembly.GetType("AutoAnthony.ChaosCardModel");
        var power = assembly.GetType("AutoAnthony.ChaosCompositePower");
        var executor = assembly.GetType("AutoAnthony.ChaosOperationExecutor");
        var operation = assembly.GetType("ChaosCardGenerator.GeneratorOperation");
        if (card is null || power is null || executor is null || operation is null) return; // Common contract reports these.
        var operations = typeof(IReadOnlyList<>).MakeGenericType(operation);
        bool Method(Type type, string name, bool isStatic, Type returns, params Type[] parameters)
        {
            var method = type.GetMethod(name, AllMembers, parameters);
            return method is not null && method.IsStatic == isStatic && method.ReturnType == returns;
        }
        bool Property(Type type, string name, Type valueType) => type.GetProperty(name, AllMembers) is { } property
            && property.PropertyType == valueType && property.GetMethod is not null && property.SetMethod is not null;

        // A partially changed new API must not accidentally select legacy semantics.
        var hasNewApi = card.GetMember("OperationDamageBonus", AllMembers).Length > 0
            || power.GetMember("RollingDamageGrowth", AllMembers).Length > 0;
        var valid = hasNewApi
            ? Method(card, "OperationDamageBonus", false, typeof(int), typeof(int))
                && Method(card, "IncreaseOperationDamage", false, typeof(void), typeof(int), typeof(int))
                && Property(card, "OperationDamageGrowth", typeof(int[]))
                && Method(executor, "RollingGrowthDamageIndex", true, typeof(int), operations, typeof(int))
                && Property(power, "RollingDamageGrowth", typeof(int[]))
                && Property(power, "SourceCombatCard", card)
                && Method(power, "EnsureLegacyRollingGrowth", false, typeof(void))
                && Method(power, "IncreaseRollingDamage", false, typeof(void), typeof(int), typeof(int))
            : Method(executor, "ResolveTriggeredRollingDamage", true, typeof(decimal),
                operations, typeof(int), typeof(decimal), typeof(decimal), typeof(bool));
        if (!valid) failures.Add("AutoAnthony 伤害成长必要接口不兼容：需要完整的逐项成长接口或旧版 ResolveTriggeredRollingDamage 接口。");
    }

    private static void VerifyCompositeSeams(BridgeModFacts aa, BridgeModFacts cs, Assembly? solver, List<string> failures)
    {
        if (solver is null) return;
        VerifySeamSignatures(solver, failures);
    }

    private static void DetectBehaviorDrift(BridgeModFacts aa, BridgeModFacts cs, Assembly? solver, List<string> warnings)
    {
        // Drift is diagnostic, not an initialization failure. Card support remains
        // guarded by the per-card RuntimeSpec matrix in forced conservative mode.
        if (!string.Equals(aa.Sha256, "333172b28e5095b400b806a583b7b6e635f5660e92938bccff433868bfefcb58", StringComparison.OrdinalIgnoreCase))
        {
            var anthony = FindLoadedAssembly("AutoAnthony");
            if (anthony is not null) VerifyBehavior(anthony, warnings);
        }
        if (!string.Equals(cs.Sha256, "832060172aa5eae8d79546f120a10e4571c324b7c0d6ab2c6abc2bcad24323cd", StringComparison.OrdinalIgnoreCase))
        {
            if (solver is not null) VerifyBehavior(solver, warnings);
        }
    }

    private static void VerifySeamSignatures(Assembly solver, List<string> failures)
    {
        var seams = new[]
        {
            ("CombatSolver.PersistentPowerSupport", "TriggerAfterSideTurnStart", "System.Boolean", 5),
            ("CombatSolver.EndTurnPowerSupport", "TriggerRegular", "System.Boolean", 5),
            ("CombatSolver.ContinuationStamp", "AppendPowers", "System.Void", 3),
            ("CombatSolver.CombatBeamSolver", "CaptureCardStateFingerprintForTesting", "CombatSolver.StateFingerprint", 1),
            ("CombatSolver.Engine.InCombat.Mirrors.HookMirrors", "AfterCardExhausted", "System.Void", 3),
            ("CombatSolver.PowerLifecycleSupport", "ResolvePowerAmountChanges", "System.Void", 2),
            ("CombatSolver.PowerLifecycleSupport", "AfterEnergySpent", "System.Void", 4),
            ("CombatSolver.PowerLifecycleSupport", "AfterStarsSpent", "System.Void", 4),
            ("CombatSolver.PersistentPowerSupport", "TriggerOwnerAfterSideTurnStart", "System.Boolean", 3),
            ("CombatSolver.MonsterMoveSemantics", "ApplyForecastMove", "System.Boolean", 6)
        };
        foreach (var (typeName, name, returns, count) in seams)
        {
            var methods = solver.GetType(typeName)?.GetMethods(AllMembers)
                .Where(m => m.Name == name && m.IsStatic && m.ReturnType.FullName == returns
                            && m.GetParameters().Length == count).ToArray();
            if (methods?.Length != 1) failures.Add($"0.6.0 接缝签名不匹配：{typeName}.{name}。");
        }
        if (FindContinuationCardMethod(solver) is null)
            failures.Add("求解器缺少续算接口 ContinuationStamp.AppendCard(StringBuilder, CardModel, bool, CardModel)。");
    }

    internal static MethodInfo? FindContinuationCardMethod(Assembly solver)
    {
        var card = FindLoadedAssembly("sts2")?.GetType("MegaCrit.Sts2.Core.Models.CardModel");
        if (card is null) return null;
        var method = solver.GetType("CombatSolver.ContinuationStamp")?.GetMethod("AppendCard", AllMembers,
            [typeof(System.Text.StringBuilder), card, typeof(bool), card]);
        return method is { IsStatic: true } && method.ReturnType == typeof(void) ? method : null;
    }

    private static void VerifyBehavior(Assembly assembly, List<string> failures)
    {
        try { BehaviorContract.Verify(assembly, failures); }
        catch (Exception exception)
        { failures.Add($"{assembly.GetName().Name}：无法核验行为契约：{exception.GetType().Name}: {exception.Message}"); }
    }

    // Explicit offline maintenance command only; runtime never refreshes its own baseline.
    internal static object CaptureBehaviorBaseline(Assembly anthony, Assembly solver) =>
        new Dictionary<string, SortedDictionary<string, string>>
        {
            ["AutoAnthony"] = BehaviorContract.Capture(anthony, AutoAnthonyContract.Select(c => c.Type)
                .Concat(["ChaosCardGenerator.CardEffectRules", "AutoAnthony.ChaosTemporaryFocusPower"])),
            ["CombatSolver"] = BehaviorContract.Capture(solver, CombatSolverContract.Select(c => c.Type)
                .Concat(["CombatSolver.PowerLifecycleSupport", "CombatSolver.MonsterMoveSemantics",
                    "CombatSolver.Engine.InCombat.Mirrors.HookMirrors", "CombatSolver.BeforeCardPlaySupport",
                    "CombatSolver.CardPlaySupport"]))
        };

    // --- 程序集发现 --------------------------------------------------------------------------

    private static Assembly? FindLoadedAssembly(string simpleName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, simpleName, StringComparison.Ordinal))
                return assembly;
        }
        return null;
    }

    // --- 单 Mod 检查 -------------------------------------------------------------------------

    private static BridgeModFacts InspectMod(
        string displayName,
        Assembly? assembly,
        string manifestFileName,
        (string Type, string[] Members)[] contract,
        List<string> failures,
        List<string> notes)
    {
        if (assembly is null)
        {
            failures.Add($"{displayName} 程序集未加载。桥要求该 Mod 已安装并先行加载（manifest 依赖应保证这一点）。");
            return new BridgeModFacts(displayName, null, null, null, null, null, null, [], []);
        }

        var missingTypes = new List<string>();
        var missingMembers = new List<string>();
        foreach (var (typeName, members) in contract)
        {
            var type = assembly.GetType(typeName, throwOnError: false);
            if (type is null)
            {
                missingTypes.Add(typeName);
                continue;
            }
            foreach (var member in members)
            {
                if (type.GetMember(member, AllMembers).Length == 0)
                    missingMembers.Add($"{typeName}.{member}");
            }
        }

        foreach (var missing in missingTypes)
            failures.Add($"{displayName}：类型缺失：{missing}");
        foreach (var missing in missingMembers)
            failures.Add($"{displayName}：成员缺失：{missing}");

        var path = SafeLocation(assembly);
        return new BridgeModFacts(
            displayName,
            path,
            ReadManifestVersion(path, manifestFileName),
            SafeMvid(assembly),
            path is null ? null : ComputeSha256(path),
            null,
            null,
            missingTypes,
            missingMembers);
    }

    // --- 参考版本与 schema --------------------------------------------------------------------

    private static BridgeModFacts VerifyAutoAnthonyVersions(Assembly? assembly, BridgeModFacts facts, List<string> failures, List<string> notes)
    {
        if (assembly is null) return facts;

        int? schemaVersion = null;
        int? componentApiVersion = null;

        // RuntimeSpec schema：转储和后续所有翻译步骤都假设 schema 1。
        var specType = assembly.GetType("ChaosCardGenerator.OperationRuntimeSpec", throwOnError: false);
        var schemaField = specType?.GetField("CurrentSchemaVersion", BindingFlags.Public | BindingFlags.Static);
        if (schemaField?.GetValue(null) is int schema)
        {
            schemaVersion = schema;
            if (schema != 1)
                failures.Add($"AutoAnthony：OperationRuntimeSpec.CurrentSchemaVersion 为 {schema}，预期为 1。RuntimeSpec 契约已变化，桥需要复查后才能安全读取 spec。");
            notes.Add($"AutoAnthony RuntimeSpec schema = {schema}。");
        }
        else failures.Add("AutoAnthony：无法读取 RuntimeSpec schema，拒绝启用。");

        // 组件创作 API：仅供参考——桥读取 spec，不创作组件。
        var apiType = assembly.GetType("ChaosCardGenerator.ComponentApi", throwOnError: false);
        var apiField = apiType?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
        if (apiField?.GetValue(null) is int api)
        {
            componentApiVersion = api;
            if (api != 3)
                notes.Add($"AutoAnthony ComponentApi.ApiVersion = {api}（桥基于版本 3 开发）：请复查组件目录契约。");
            else
                notes.Add($"AutoAnthony ComponentApi.ApiVersion = {api}。");
        }

        CompareVersion(facts, CompatibilityReport.MinimumAutoAnthonyVersion, CompatibilityReport.TestedAutoAnthonyVersion, "AutoAnthony", failures, notes);
        return facts with { SpecSchemaVersion = schemaVersion, ComponentApiVersion = componentApiVersion };
    }

    private static void VerifyCombatSolverVersions(Assembly? assembly, BridgeModFacts facts, List<string> failures, List<string> notes)
    {
        if (assembly is null) return;
        CompareVersion(facts, CompatibilityReport.MinimumCombatSolverVersion, CompatibilityReport.TestedCombatSolverVersion, "CombatSolver", failures, notes);
    }

    private static void CompareVersion(BridgeModFacts facts, string minimum, string tested, string displayName, List<string> failures, List<string> notes)
    {
        if (facts.ManifestVersion is null)
        {
            notes.Add($"{displayName}：无法读取 manifest 版本，改由接口/schema/行为契约核验兼容性。");
            return;
        }

        if (facts.ManifestVersion < Version.Parse(minimum))
        {
            notes.Add($"{displayName}：版本 {facts.ManifestVersion} 早于参考下限 {minimum}；仍须通过完整接口/schema/行为契约核验。");
        }

        if (facts.ManifestVersion != Version.Parse(tested))
            notes.Add($"{displayName}：版本 {facts.ManifestVersion} 不同于已测试的 {tested}；兼容性由接口/schema/行为契约核验，版本变化不单独阻止启用。");
        else
            notes.Add($"{displayName}：版本 {facts.ManifestVersion} 与已测试版本一致。");
    }

    // --- 游戏侧契约 ------------------------------------------------------------------------------

    /// <summary>
    /// 桥的转储补丁目标是游戏自己的 CombatState.AddCard（每张进入战斗的卡必经，含开局牌组建战斗）。
    /// 游戏更新可能移动或重载它——这里按成员签名核对，失败即禁用桥（fail-closed）。
    /// </summary>
    private static void VerifyGameContract(List<string> failures, List<string> notes)
    {
        var game = FindLoadedAssembly("sts2");
        if (game is null)
        {
            failures.Add("游戏程序集 sts2 未加载（这不应该发生——桥正运行在游戏进程里）。");
            return;
        }

        var combatState = game.GetType("MegaCrit.Sts2.Core.Combat.CombatState", throwOnError: false);
        if (combatState is null)
        {
            failures.Add("游戏：类型缺失：MegaCrit.Sts2.Core.Combat.CombatState。");
            return;
        }

        var cardModelType = game.GetType("MegaCrit.Sts2.Core.Models.CardModel", throwOnError: false);
        var rngType = game.GetType("MegaCrit.Sts2.Core.Random.Rng", throwOnError: false);
        var randomTransform = game.GetType("MegaCrit.Sts2.Core.Factories.CardFactory")?.GetMethods(AllMembers)
            .Any(method => method.Name == "CreateRandomCardForTransform" && method.IsStatic && method.ReturnType == cardModelType
                && method.GetParameters().Select(parameter => parameter.ParameterType)
                    .SequenceEqual(new[] { cardModelType, typeof(bool), rngType }));
        if (randomTransform != true)
            failures.Add("游戏：CardFactory.CreateRandomCardForTransform(CardModel, bool, Rng) 接口缺失——无法保留本局变形卡池策略。");
        var addCard = combatState.GetMethods(AllMembers)
            .Where(method => method.Name == "AddCard")
            .FirstOrDefault(method => method.GetParameters().FirstOrDefault()?.ParameterType == cardModelType);
        if (addCard is null)
        {
            failures.Add("游戏：CombatState.AddCard(CardModel) 重载缺失——转储补丁目标不存在。");
            return;
        }

        notes.Add($"游戏 CombatState.AddCard 目标核验通过（{(addCard.IsPrivate ? "private" : "public")} 重载）。");
    }

    // --- Harmony 补丁审计 ---------------------------------------------------------------------

    /// <summary>
    /// CombatSolver 会审计根可达卡牌 OnPlay 上的 Harmony 补丁。AutoAnthony 本体不打
    /// ChaosCardModel.OnPlay 补丁（它直接重写虚方法），但伴侣 Mod（如 AutoAnthonyCardTinkering）
    /// 会补丁相关方法。一旦 OnPlay 上出现补丁，0.1.0 的注册就必须改走 AdaptedCardOnPlayMirrors
    /// 并声明完整补丁组合，而不是普通 CardOnPlayMirrors 注册表——所以现在先记录状态。
    /// </summary>
    private static void AuditChaosCardOnPlayPatches(Assembly? aaAssembly, List<string> notes)
    {
        if (aaAssembly is null) return;
        try
        {
            var chaosType = aaAssembly.GetType("AutoAnthony.ChaosCardModel", throwOnError: false);
            var onPlay = chaosType is null ? null : AccessTools.Method(chaosType, "OnPlay");
            if (onPlay is null)
            {
                notes.Add("未找到 ChaosCardModel.OnPlay，无法进行 Harmony 补丁审计。");
                return;
            }

            var patches = Harmony.GetPatchInfo(onPlay);
            if (patches is null || patches.Owners.Count == 0)
            {
                notes.Add("ChaosCardModel.OnPlay 无任何 Harmony 补丁（纯虚方法重写）——0.1.0 仍可走普通 CardOnPlayMirrors 注册。");
                return;
            }

            var owners = string.Join(", ", patches.Owners);
            notes.Add($"ChaosCardModel.OnPlay 被以下 owner 补丁：{owners}。0.1.0 必须改走 AdaptedCardOnPlayMirrors 并声明这个精确组合。");
        }
        catch (Exception exception)
        {
            notes.Add($"ChaosCardModel.OnPlay 补丁审计失败：{exception.GetType().Name}: {exception.Message}");
        }
    }

    // --- 辅助方法 ------------------------------------------------------------------------------

    private static string? SafeLocation(Assembly assembly)
    {
        try { return assembly.Location; }
        catch { return null; }
    }

    private static Guid? SafeMvid(Assembly assembly)
    {
        try { return assembly.ManifestModule.ModuleVersionId; }
        catch { return null; }
    }

    private static Version? ReadManifestVersion(string? assemblyPath, string manifestFileName)
    {
        if (assemblyPath is null) return null;
        try
        {
            var directory = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrEmpty(directory)) return null;
            var manifestPath = Path.Combine(directory, manifestFileName);
            if (!File.Exists(manifestPath)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.TryGetProperty("version", out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString() is { } raw)
            {
                var trimmed = raw.Trim().TrimStart('v', 'V');
                return Version.TryParse(trimmed, out var version) ? version : null;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ComputeSha256(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }
}
