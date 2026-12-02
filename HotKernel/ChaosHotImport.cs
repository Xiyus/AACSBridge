using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthony.Patches;
using ChaosCardGenerator;
using CombatSolver;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;
using Template = CombatSolver.HotKernel.HotRootBuilder.CanonicalCardTemplate;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosHotImport
{
    // The game's generated slot ID is reused between runs. All keys below belong to a
    // single HotRules capture; none of them retain an AA model on a search worker.
    private sealed record Boundary(string Entry, string Reason, bool PassiveSafe);
    private static readonly ConditionalWeakTable<HotCardDef, Boundary> Boundaries = new();
    private static readonly ConditionalWeakTable<Array, Boundary> BlockedPools = new();
    private static readonly ConditionalWeakTable<HotCardDef, object> Imported = new();
    private static readonly object Supported = new();

    internal static bool IsImported(HotCardDef definition) => Imported.TryGetValue(definition, out _);

    internal static void Install(Harmony harmony)
    {
        void Patch(Type target, string method, string? prefix = null, string? postfix = null, string? transpiler = null)
        {
            var original = AccessTools.DeclaredMethod(target, method)
                ?? throw new MissingMethodException(target.FullName, method);
            HarmonyMethod? Hook(string? name) => name == null ? null : new(typeof(ChaosHotImport), name);
            harmony.Patch(original, Hook(prefix), Hook(postfix), Hook(transpiler));
        }
        Patch(typeof(Context), nameof(Context.PreRegisterPoolsAndTokens), transpiler: nameof(RoutePoolRegistration));
        var registerPool = new[] { typeof(Context) }.Concat(typeof(Context).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            .SelectMany(t => t.GetMethods(AccessTools.allDeclared))
            .Single(m => m.Name.StartsWith("<PreRegisterPoolsAndTokens>g__RegisterPool|", StringComparison.Ordinal));
        harmony.Patch(registerPool, transpiler: new HarmonyMethod(typeof(ChaosHotImport), nameof(RoutePoolRegistration)));
        Patch(typeof(Context), nameof(Context.EnsureCardDefForLiveInstance), prefix: nameof(ImportInstance));
        Patch(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildCoverageManifest), postfix: nameof(SetCoverage));
        Patch(typeof(HotRootBuilder), nameof(HotRootBuilder.MapCardPoolToDomain), prefix: nameof(MapPool));
        Patch(typeof(HotRootBuilder), nameof(HotRootBuilder.EnsureMissingVanillaCharacterDomainPool), prefix: nameof(RouteTransformPool));
        Patch(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive), postfix: nameof(FreezePools));
        Patch(typeof(HotCombatEngine), nameof(HotCombatEngine.EnumerateLegalActions), transpiler: nameof(FilterManualCandidates));
        Patch(typeof(HotCombatEngine), nameof(HotCombatEngine.ExecuteCardEffects), prefix: nameof(GuardEffect));

        // Patch the consumers. Small auto-property getters can be inlined. A pool is
        // checked before selection or RNG advances, including when a choice offers cards.
        foreach (var (type, method) in PoolConsumers)
            Patch(type, method, transpiler: nameof(GuardPoolReads));
    }

    private static readonly (Type, string)[] PoolConsumers =
    [
        (typeof(HotCombatEngine), "ExecuteCoreCustomCard"), (typeof(HotCombatEngine), "HandleAfterCardPlayed"),
        (typeof(HotCombatEngine), "HandleBeforeHandDrawPower"), (typeof(HotFoolTarot), "TryExecuteCustomCardBody"),
        (typeof(HotFoolTarot), "TryDispatchPowerHook"), (typeof(HotRegentNecro), "GetColorlessPool"),
        (typeof(HotPotions), "ExecutePotionEffect"), (typeof(HotRelics), "HandleAfterSideTurnStart"),
        (typeof(HotRelics), "HandleBeforeHandDraw"), (typeof(HotRules), "GetUnlockedTransformPool"),
        (typeof(HotRules), "ResolveCharacterDomainTransformPool"),
    ];

    // Leave EnsureCanonicalCardDef and its ref-readonly catalog lookup entirely intact.
    // RitsuLib's init-setter compatibility shim cannot re-emit that lookup in Godot.
    private static IEnumerable<CodeInstruction> RoutePoolRegistration(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        int replaced = 0;
        foreach (var i in instructions)
        {
            if (i.operand is MethodInfo m && m.DeclaringType == typeof(Context) && m.Name == nameof(Context.EnsureCanonicalCardDef))
            {
                i.opcode = OpCodes.Call;
                i.operand = AccessTools.DeclaredMethod(typeof(ChaosHotImport), nameof(GetCanonical));
                replaced++;
            }
            yield return i;
        }
        int expected = __originalMethod.Name == nameof(Context.PreRegisterPoolsAndTokens) ? 7 : 1;
        if (replaced != expected) throw new InvalidOperationException($"CombatSolver pool registration changed in {__originalMethod.Name}.");
    }

    internal static bool CanImport(ChaosCardModel card)
    {
        if (card.IsHistoricalCard || card.HasTinkeredDefinition)
            throw Unsupported(card, "instance-specific definition");
        if (!IsShellSupported(card, out string reason)) throw Unsupported(card, reason);
        // Power definitions are assigned by the real builder after its vanilla powers are registered.
        if (TryPrograms(card, id => checked((ushort)id), out _, out _, out reason)
            || ChaosHotCompiler.IsManualOnly(card)) return true;
        throw Unsupported(card, reason);
    }

    private static IncompatibleGameplayModException Unsupported(ChaosCardModel card, string reason)
        => new("AutoAnthony", "AutoAnthony", $"{card.Id.Entry} ({reason})", "card");

    private static bool IsShellSupported(ChaosCardModel card, out string reason)
    {
        if (card.GetType().Assembly != typeof(ChaosCardModel).Assembly)
        {
            reason = "foreign subclass of an AutoAnthony card";
            return false;
        }
        var generated = card.Generated;
        var upgrade = generated.Upgrade;
        if (GeneratedCardTagPolicy.AddedKeywords(upgrade).Count != 0
            || GeneratedCardTagPolicy.RemovedKeywords(upgrade).Count != 0
            || GeneratedCardTagPolicy.AddedCustomKeywords(upgrade).Count != 0
            || GeneratedCardTagPolicy.RemovedCustomKeywords(upgrade).Count != 0
            || CardUpgradeGenerator.UpgradedStarCost(generated) != generated.StarCost)
        {
            reason = "upgrade changes keywords or star cost";
            return false;
        }
        if (card.MaxUpgradeLevel > 1 || generated.Cost > sbyte.MaxValue
            || CardUpgradeGenerator.UpgradedEnergyCost(generated) > sbyte.MaxValue
            || generated.StarCost > sbyte.MaxValue)
        {
            reason = "card costs or upgrade levels exceed the captured format";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private static bool TryPrograms(ChaosCardModel card, Func<HotPowerId, ushort> powers,
        out ChaosHotProgram basic, out ChaosHotProgram upgraded, out string reason)
    {
        upgraded = default!;
        if (!ChaosHotCompiler.TryCompile(card, false, out basic, out reason, powers)
            || !ChaosHotCompiler.TryCompile(card, true, out upgraded, out reason, powers)) return false;
        if (basic.Ops.Length == 0 || basic.Ops.Length > byte.MaxValue
            || !basic.Ops.AsSpan().SequenceEqual(upgraded.Ops))
        {
            reason = "base and upgraded effect programs need different instructions";
            return false;
        }
        return true;
    }

    internal static ushort GetCanonical(Context ctx, CardModel sample)
    {
        if (sample is not ChaosCardModel aa)
        {
            ushort stock = ctx.EnsureCanonicalCardDef(sample);
            if (sample.GetType().Assembly != typeof(CardModel).Assembly && ChaosRunDefinitions.IsRunActive)
                Boundaries.GetValue(ctx.Cards[stock], _ => new(sample.Id.Entry, "foreign card in an AutoAnthony generation pool", false));
            return stock;
        }
        if (ctx.CardDefIdByEntry.TryGetValue(aa.Id.Entry, out ushort existing)) return existing;
        // Only the definition belonging to the current pool is canonical. Never seed the
        // table (or the solver's cross-run cache) with an edited individual card.
        var card = aa.IsCanonical ? aa : (ChaosCardModel)ModelDb.GetById<CardModel>(aa.Id);
        ushort id = checked((ushort)ctx.Cards.Count);
        string reason;
        bool shellSupported = IsShellSupported(card, out reason);
        ChaosHotProgram basic = default!, upgraded = default!;
        bool compiled = shellSupported && TryPrograms(card, ctx.EnsurePowerDefById, out basic, out upgraded, out reason);
        bool manualOnly = !compiled && shellSupported && ChaosHotCompiler.IsManualOnly(card);
        Template? tpl = compiled || manualOnly ? Context.BuildCanonicalCardTemplate(card) : null;
        HotCardDef def = MakeDefinition(id, id, card.Id.Entry, PoolDomain(card.Pool), card.Type, card.Rarity,
            card.TargetType, tpl, compiled ? basic : null, compiled ? upgraded : null,
            ctx.EffectOps.Count, null);
        if (compiled) ctx.EffectOps.AddRange(basic.Ops);
        else Boundaries.Add(def, new(card.Id.Entry, reason, manualOnly));
        Imported.Add(def, Supported);
        ctx.Cards.Add(def);
        ctx.CardDefIdByEntry.Add(card.Id.Entry, id);
        return id;
    }

    private static bool ImportInstance(Context __instance, CardModel liveCard, CardModel? explicitDupeSource,
        ref short var0Delta, ref short var1Delta, ref decimal var0DecimalDelta, ref ushort __result)
    {
        if (liveCard is not ChaosCardModel card) return true;
        CanImport(card);
        ushort id = GetCanonical(__instance, card);
        HotCardDef def = __instance.Cards[id];
        if (Boundaries.TryGetValue(def, out var boundary) && !boundary.PassiveSafe)
            throw Unsupported(card, boundary.Reason);
        var canonical = (ChaosCardModel)ModelDb.GetById<CardModel>(card.Id);
        if (!ReferenceEquals(card.Generated, canonical.Generated))
            throw Unsupported(card, "live and canonical slot definitions differ");
        // An active instance may gain a temporary AA state not present on the pool
        // model. Never turn a failed instance projection into the canonical on-play.
        if (boundary == null && !TryPrograms(card, __instance.EnsurePowerDefById, out _, out _, out string reason))
            throw Unsupported(card, reason);
        HotRootBuilder.ExtractSemanticVars(card, out var names, out var values, out var strings);
        var expected = card.CurrentUpgradeLevel > 0 ? def.UpgradedVarValues : def.BaseVarValues;
        if (!names.SequenceEqual(def.OrderedVarNames) || values.Length != expected.Length
            || values.Where((value, i) => value != expected[i] || value.Scale != expected[i].Scale).Any()
            || !(strings ?? []).SequenceEqual(def.OrderedVarStrings ?? []))
            throw Unsupported(card, "instance dynamic variables differ from the compiled program");
        // Cost modifiers, enchantments, local keywords, replay count and UID stay in
        // HotRootBuilder.BuildCard. DupeOf also needs its exact source choice stamp.
        var0Delta = 0; var1Delta = 0; var0DecimalDelta = 0;
        if (!card.IsDupe) { __result = id; return false; }
        var source = explicitDupeSource ?? card.DupeOf ?? throw Unsupported(card, "missing duplicate source");
        HotCardDef duplicate = (HotCardDef)CloneDefinition.Invoke(def, null)!;
        ushort duplicateId = checked((ushort)__instance.Cards.Count);
        DefIdProperty.SetValue(duplicate, duplicateId);
        DupeKeyProperty.SetValue(duplicate, HotImportSupport.FormatLiveChoiceCardKey(source));
        if (boundary != null) Boundaries.Add(duplicate, boundary);
        Imported.Add(duplicate, Supported);
        __instance.Cards.Add(duplicate);
        __result = duplicateId;
        return false;
    }

    private static readonly MethodInfo CloneDefinition = AccessTools.DeclaredMethod(typeof(object), "MemberwiseClone");
    private static readonly PropertyInfo DefIdProperty = AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.DefId));
    private static readonly PropertyInfo DupeKeyProperty = AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.RootDupeSourceKey));

    internal static HotCardDef MakeDefinition(ushort id, ushort canonicalId, string entry, HotCardDomain domain,
        CardType type, CardRarity rarity, TargetType target, Template? t, ChaosHotProgram? basic,
        ChaosHotProgram? upgraded, int opStart, string? dupeKey)
        => new()
        {
            DefId = id, CanonicalDefId = canonicalId, Entry = entry, Domain = domain,
            Type = type, Rarity = rarity, Target = target, BaseCost = t?.BaseCost ?? 0,
            UpgradedCost = t?.UpgradedCost ?? 0, BaseStarCost = t?.BaseStarCost ?? -1, BaseKeywords = t?.BaseKeywords ?? 0,
            BaseDamage = basic?.Damage ?? 0, UpgradedDamage = upgraded?.Damage ?? 0,
            BaseBlock = basic?.Block ?? 0, UpgradedBlock = upgraded?.Block ?? 0,
            BaseMagic = basic?.Magic ?? 0, UpgradedMagic = upgraded?.Magic ?? 0,
            BaseHits = basic?.Hits ?? 1, UpgradedHits = upgraded?.Hits ?? 1,
            HookMask = HotHookMask.None, CanHealPlayer = basic?.Ops.Any(op => op.Op == HotCardOpKind.Heal) == true,
            CanGenerateUnknown = false, SetupWeight = 0, OpStart = opStart,
            OpCount = checked((byte)(basic?.Ops.Length ?? 0)), CalcVarKind = 0, CustomHandlerId = 0,
            OrderedVarNames = t?.OrderedVarNames ?? [], BaseVarValues = t?.BaseVarValues ?? [],
            UpgradedVarValues = t?.UpgradedVarValues ?? [], OrderedVarStrings = t?.OrderedVarStrings,
            Var0Index = t?.Var0Index ?? byte.MaxValue, Var1Index = t?.Var1Index ?? byte.MaxValue,
            IsAllowedInBlitz = t?.IsAllowedInBlitz ?? false, GainsBlock = t?.GainsBlock ?? false,
            CanBeGeneratedInCombat = t?.CanBeGeneratedInCombat ?? false, MaxUpgradeLevel = t?.MaxUpgradeLevel ?? 0,
            IsStrikeTag = t?.IsStrikeTag ?? false, IsDefendTag = t?.IsDefendTag ?? false,
            IsShootTag = t?.IsShootTag ?? false, IsOstyAttackTag = t?.IsOstyAttackTag ?? false,
            IsShivTag = t?.IsShivTag ?? false, IsMinionTag = t?.IsMinionTag ?? false,
            MelodyTagMask = t?.MelodyTagMask ?? 0, IsVisualColorless = t?.IsVisualColorless ?? false,
            RootDupeSourceKey = dupeKey,
        };

    private static HotCardDomain PoolDomain(CardPoolModel pool) => pool switch
    {
        ChaosIroncladCardPool => HotCardDomain.Ironclad, ChaosSilentCardPool => HotCardDomain.Silent,
        ChaosDefectCardPool => HotCardDomain.Defect, ChaosRegentCardPool => HotCardDomain.Regent,
        ChaosNecrobinderCardPool => HotCardDomain.Necrobinder, ChaosFoolCardPool => HotCardDomain.Fool,
        ColorlessCardPool => HotCardDomain.Colorless, _ => HotCardDomain.None,
    };

    private static bool MapPool(CardPoolModel pool, ref HotCardDomain __result)
    {
        var domain = PoolDomain(pool);
        if (domain is HotCardDomain.None or HotCardDomain.Colorless) return true;
        __result = domain;
        return false;
    }

    private static void RouteTransformPool(ref CardPoolModel pool) => pool = CharacterPoolPatchRouting.ActivePoolFor(pool);

    private static void SetCoverage(Context ctx, HotCoverageManifest __result)
    {
        foreach (var def in ctx.Cards)
            if (Imported.TryGetValue(def, out _) && !Boundaries.TryGetValue(def, out _))
                __result.SupportedCardDefs[def.DefId] = true;
    }

    private static IEnumerable<CodeInstruction> FilterManualCandidates(IEnumerable<CodeInstruction> instructions)
    {
        int replacements = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(HotCombatEngine)
                && method.Name == nameof(HotCombatEngine.CanPlayCard) && method.GetParameters().Length == 4)
            {
                instruction.operand = ((CanPlay)CanSearchManual).Method;
                replacements++;
            }
            yield return instruction;
        }
        if (replacements != 1) throw new InvalidOperationException("CombatSolver manual action enumeration changed.");
    }

    private delegate bool CanPlay(in CombatHotState s, HotColdSidecar? cold, HotRules rules, int handIdx);
    private static bool CanSearchManual(in CombatHotState s, HotColdSidecar? cold, HotRules rules, int handIdx)
        => !Boundaries.TryGetValue(rules.Cards[s.Cards[handIdx].CardDefId], out _)
            && HotCombatEngine.CanPlayCard(in s, cold, rules, handIdx);

    private static void GuardEffect(ref CombatHotState s, HotRules rules, int playOffsetInPlay)
    {
        var def = rules.Cards[s.Cards[s.PlayStart + playOffsetInPlay].CardDefId];
        if (Boundaries.TryGetValue(def, out var boundary)) StopBranch(boundary);
    }

    private static void StopBranch(Boundary boundary)
        => throw new HotCapacityExceededException($"AutoAnthony unsupported branch: {boundary.Entry} ({boundary.Reason}).");

    private static void FreezePools(HotRootBundle __result)
    {
        var r = __result.Rules;
        ushort[][] pools = [r.UnlockedCharacterCardPool, r.UnlockedColorlessCardPool, r.UnlockedCurseCardPool,
            r.UnlockedStatusCardPool, r.UnlockedTokenCardPool, r.OtherCharacterCardPool, r.TarotCardPool,
            r.CombatCharacterAttackPool, r.CombatCharacterSkillPool, r.CombatCharacterPowerPool, r.CombatColorlessPool];
        foreach (var pool in pools.Concat(r.UnlockedCharacterPoolsByDomain))
        {
            foreach (ushort id in pool)
            {
                if (!Boundaries.TryGetValue(r.Cards[id], out var boundary)) continue;
                BlockedPools.GetValue(pool, _ => boundary);
                if (r.UnlockedCharacterPoolsByDomain.Contains(pool))
                    BlockedPools.GetValue(r.UnlockedCharacterPoolsByDomain, _ => boundary);
                break;
            }
        }
    }

    private static T GuardPool<T>(T pool) where T : class
    {
        if (BlockedPools.TryGetValue((Array)(object)pool, out var boundary)) StopBranch(boundary);
        return pool;
    }

    private static IEnumerable<CodeInstruction> GuardPoolReads(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        int reads = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.operand is not MethodInfo m || m.DeclaringType != typeof(HotRules)
                || !m.Name.StartsWith("get_", StringComparison.Ordinal) || !m.Name.Contains("Pool", StringComparison.Ordinal)
                || m.Name == "get_UnlockedPotionPool"
                || (m.ReturnType != typeof(ushort[]) && m.ReturnType != typeof(ushort[][]))) continue;
            yield return new(OpCodes.Call, AccessTools.DeclaredMethod(typeof(ChaosHotImport), nameof(GuardPool))
                .MakeGenericMethod(m.ReturnType));
            reads++;
        }
        if (reads == 0) throw new InvalidOperationException($"CombatSolver no longer reads a card pool in {__originalMethod}.");
    }
}
