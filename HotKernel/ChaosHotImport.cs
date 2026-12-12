using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AutoAnthony.Patches;
using CombatSolver;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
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
    internal sealed record Programs(ChaosHotProgram? Base = null, ChaosHotProgram? Upgraded = null, string Reason = "",
        string? ExcludedEntry = null, bool PassiveSafe = true, bool Foreign = false)
    {
        internal bool IsNative => ExcludedEntry == null && Base == null && Upgraded == null;
        internal ChaosHotProgram? At(byte level) => level == 0 ? Base : Upgraded;
    }
    private static readonly ConditionalWeakTable<HotCardDef, Programs> Imported = new();
    private static readonly ConditionalWeakTable<Array, Programs> BlockedPools = new();

    internal static bool IsImported(HotCardDef def) => Imported.TryGetValue(def, out var p) && !p.Foreign;
    internal static ChaosHotProgram? GetProgram(HotCardDef def, byte level)
        => Imported.TryGetValue(def, out var p) ? p.At(level) : null;
    internal static bool CanPreview(HotCardDef def, byte level)
        => !Imported.TryGetValue(def, out var p) || p.IsNative || p.At(level) != null;

    internal static void Install(Harmony harmony)
    {
        ChaosUpgrade.Install(harmony);
        ChaosChoices.Install(harmony);
        ChaosRandomGeneration.Install(harmony);
        ChaosPassiveRules.Install(harmony);
        ChaosDirect.Install(harmony);
        ChaosAuxPowers.Install(harmony);
        ChaosTurnRules.Install(harmony);
        var patches = new HotPatchScope.Patches(harmony, typeof(ChaosHotImport), throwIfMissing: true);
        patches.Add(typeof(Context), nameof(Context.PreRegisterPoolsAndTokens), transpiler: nameof(RoutePoolRegistration));
        var registerPool = new[] { typeof(Context) }.Concat(typeof(Context).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            .SelectMany(t => t.GetMethods(AccessTools.allDeclared))
            .Single(m => m.Name.StartsWith("<PreRegisterPoolsAndTokens>g__RegisterPool|", StringComparison.Ordinal));
        harmony.Patch(registerPool, transpiler: new HarmonyMethod(typeof(ChaosHotImport), nameof(RoutePoolRegistration)));
        patches.Add(typeof(Context), nameof(Context.EnsureCardDefForLiveInstance), prefix: nameof(ImportInstance));
        patches.Add(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildCoverageManifest), postfix: nameof(SetCoverage));
        patches.Add(typeof(HotRootBuilder), nameof(HotRootBuilder.MapCardPoolToDomain), prefix: nameof(MapPool));
        patches.Add(typeof(HotRootBuilder), nameof(HotRootBuilder.EnsureMissingVanillaCharacterDomainPool),
            prefix: nameof(RouteTransformPool));
        patches.Add(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive), postfix: nameof(FreezePools));
        patches.Add(typeof(HotRootBuilder), nameof(HotRootBuilder.BuildFromLive), postfix: nameof(SeedHistory));
        patches.Add(typeof(HotCombatEngine), nameof(HotCombatEngine.EnumerateLegalActionsCore),
            postfix: nameof(FilterManualCandidates));
        patches.Add(typeof(HotCombatEngine), nameof(HotCombatEngine.ExecuteCardEffects), prefix: nameof(GuardEffect));

        // Patch the consumers. Small auto-property getters can be inlined. A pool is
        // checked before selection or RNG advances, including when a choice offers cards.
        foreach (var (type, method) in PoolConsumers)
            patches.Add(type, method, transpiler: nameof(GuardPoolReads));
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
        // The gate runs before the builder assigns real power IDs.
        ValidateLive(card);
        var forms = Compile(card, id => checked((ushort)id));
        if (!forms.PassiveSafe) throw Unsupported(card, forms.Reason);
        return true;
    }

    private static void ValidateLive(ChaosCardModel card)
    {
        if (card.IsHistoricalCard || card.HasTinkeredDefinition) throw Unsupported(card, "instance-specific definition");
        if (!IsShellSupported(card, out string reason)) throw Unsupported(card, reason);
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
        if (card.MaxUpgradeLevel > 1 || !ChaosUpgrade.CanCapture(generated))
        {
            reason = "unmodeled changes to keywords, costs or upgrade levels";
            return false;
        }
        return ChaosHotCompiler.ValidateInstance(card, out reason);
    }

    private static Programs Compile(ChaosCardModel card, Func<HotPowerId, ushort> powers)
    {
        var generated = card.Generated;
        bool b = ChaosHotCompiler.TryCompile(generated, false, out var basic, out var reason, powers);
        bool u = ChaosHotCompiler.TryCompile(generated, true, out var plus, out var plusReason, powers);
        if (b) reason = plusReason;
        bool overflow = b && basic.Ops.Length is (0 or > byte.MaxValue) || u && plus.Ops.Length is (0 or > byte.MaxValue);
        if (!overflow && b && u) return new(basic, plus);
        bool held = CanHold(generated);
        if (overflow) reason = "base or upgraded program exceeds hot bytecode bounds";
        else if (held && (b || u)) return new(b ? basic : null, u ? plus : null, reason);
        return new(Reason: reason, ExcludedEntry: card.Id.Entry, PassiveSafe: held);
    }

    private static bool CanHold(GeneratedCard card)
    {
        try { return ChaosHotCompiler.IsManualOnly(card); }
        catch { return false; }
    }

    internal static ushort GetCanonical(Context ctx, CardModel sample)
    {
        if (sample is AncientFuel fuel)
        {
            if (ctx.CardDefIdByEntry.TryGetValue(fuel.Id.Entry, out var found)) return found;
            ushort fuelId = checked((ushort)ctx.Cards.Count);
            var definition = ChaosChoices.MakeAncientFuelDefinition(ctx, fuel, fuelId);
            Imported.Add(definition, new());
            ctx.Cards.Add(definition);
            ctx.CardDefIdByEntry.Add(fuel.Id.Entry, fuelId);
            return fuelId;
        }
        if (sample is not ChaosCardModel aa)
        {
            ushort stock = ctx.EnsureCanonicalCardDef(sample);
            if (sample.GetType().Assembly != typeof(CardModel).Assembly && ChaosRunDefinitions.IsRunActive)
                Imported.AddOrUpdate(ctx.Cards[stock], new(Reason: "foreign card in an AutoAnthony generation pool",
                    ExcludedEntry: sample.Id.Entry, PassiveSafe: false, Foreign: true));
            return stock;
        }
        if (ctx.CardDefIdByEntry.TryGetValue(aa.Id.Entry, out ushort existing)) return existing;
        // Only the definition belonging to the current pool is canonical. Never seed the
        // table (or the solver's cross-run cache) with an edited individual card.
        var card = aa.IsCanonical ? aa : (ChaosCardModel)ModelDb.GetById<CardModel>(aa.Id);
        ushort id = checked((ushort)ctx.Cards.Count);
        var forms = IsShellSupported(card, out var reason) ? Compile(card, ctx.EnsurePowerDefById) :
            new Programs(Reason: reason, ExcludedEntry: card.Id.Entry, PassiveSafe: false);
        var tpl = forms.PassiveSafe ? Context.BuildCanonicalCardTemplate(card) : null;
        var def = MakeDefinition(id, id, card.Id.Entry, PoolDomain(card.Pool), card.Type, card.Rarity,
            card.TargetType, tpl, forms.Base, forms.Upgraded, ctx.EffectOps.Count, null);
        if (forms.Base != null) ctx.EffectOps.AddRange(forms.Base.Ops);
        if (forms.ExcludedEntry == null) ChaosTurnRules.Capture(ctx, def, forms.Base?.Turns, forms.Upgraded?.Turns, card);
        if (forms.PassiveSafe)
        {
            ChaosDirect.CapturePreview(def, card.Generated);
            ChaosUpgrade.Capture(def, card.Generated);
            ChaosPassiveRules.Capture(def, card.Generated);
        }
        ChaosRandomGeneration.Capture(def, card.Generated);
        Imported.Add(def, forms);
        ctx.Cards.Add(def);
        ctx.CardDefIdByEntry.Add(card.Id.Entry, id);
        return id;
    }

    private static bool ImportInstance(Context __instance, CardModel liveCard, CardModel? explicitDupeSource,
        ref short var0Delta, ref short var1Delta, ref decimal var0DecimalDelta, ref ushort __result)
    {
        if (liveCard is AncientFuel)
        {
            GetCanonical(__instance, liveCard);
            return true;
        }
        if (liveCard is not ChaosCardModel card) return true;
        ValidateLive(card);
        ushort id = GetCanonical(__instance, card);
        HotCardDef def = __instance.Cards[id];
        if (!Imported.TryGetValue(def, out var forms) || forms.Foreign || forms.IsNative)
            throw Unsupported(card, "missing canonical AutoAnthony definition");
        if (!forms.PassiveSafe) throw Unsupported(card, forms.Reason);
        var canonical = (ChaosCardModel)ModelDb.GetById<CardModel>(card.Id);
        if (!ReferenceEquals(card.Generated, canonical.Generated))
            throw Unsupported(card, "live and canonical slot definitions differ");
        // The same Generated object can acquire different routes or have its upgrade list edited in place.
        var live = Compile(card, __instance.EnsurePowerDefById);
        if (!live.PassiveSafe) throw Unsupported(card, live.Reason);
        if ((forms.Base == null) != (live.Base == null) || (forms.Upgraded == null) != (live.Upgraded == null))
            throw Unsupported(card, "live operation route changed after capture");
        HotRootBuilder.ExtractSemanticVars(card, out var names, out var values, out var strings);
        var expected = card.CurrentUpgradeLevel > 0 ? def.UpgradedVarValues : def.BaseVarValues;
        if (!names.SequenceEqual(def.OrderedVarNames) || values.Length != expected.Length
            || values.Where((value, i) => !MatchesDisplayedValue(card, names[i], value, expected[i])).Any()
            || !(strings ?? []).SequenceEqual(def.OrderedVarStrings ?? []))
            throw Unsupported(card, "instance dynamic variables differ from the compiled program");
        // Cost modifiers, enchantments, local keywords, replay count and UID stay in
        // HotRootBuilder.BuildCard. DupeOf also needs its exact source choice stamp.
        if (!ChaosInstanceGrowth.TryGet(card, out var0Delta, out var1Delta))
            throw Unsupported(card, "unrepresentable AA instance damage or block growth");
        var0DecimalDelta = 0;
        if (!card.IsDupe) { __result = id; return false; }
        var source = explicitDupeSource ?? card.DupeOf ?? throw Unsupported(card, "missing duplicate source");
        HotCardDef duplicate = (HotCardDef)CloneDefinition.Invoke(def, null)!;
        ushort duplicateId = checked((ushort)__instance.Cards.Count);
        DefIdProperty.SetValue(duplicate, duplicateId);
        DupeKeyProperty.SetValue(duplicate, HotImportSupport.FormatLiveChoiceCardKey(source));
        ChaosUpgrade.Copy(def, duplicate);
        ChaosTurnRules.CopyCapture(def, duplicate);
        ChaosDirect.CopyPreview(def, duplicate);
        Imported.Add(duplicate, forms);
        __instance.Cards.Add(duplicate);
        __result = duplicateId;
        return false;
    }

    private static readonly MethodInfo CloneDefinition = AccessTools.DeclaredMethod(typeof(object), "MemberwiseClone");

    private static bool MatchesDisplayedValue(ChaosCardModel card, string name, decimal live, decimal expected)
    {
        if (card.ExtraAim != 0)
        {
            var ops = card.Generated.Operations;
            for (int i = 0; i < ops.Count; i++)
                if (ops[i].Template == "F:Aim" && ChaosOperationVariables.Name(ops[i], i) == name)
                {
                    expected += card.ExtraAim;
                    break;
                }
        }
        return live == expected && live.Scale == expected.Scale;
    }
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
            HookMask = HotHookMask.None, CanHealPlayer = basic?.Ops.Any(op => op.Op == HotCardOpKind.Heal) == true
                || upgraded?.Ops.Any(op => op.Op == HotCardOpKind.Heal) == true,
            CanGenerateUnknown = basic?.Direct?.Steps.Any(s => s.Choice.Random.Pool != ChaosRandomPool.None) == true
                || upgraded?.Direct?.Steps.Any(s => s.Choice.Random.Pool != ChaosRandomPool.None) == true, SetupWeight = 0, OpStart = opStart,
            OpCount = checked((byte)(basic?.Ops.Length ?? 0)), CalcVarKind = 0, CustomHandlerId = 0,
            OrderedVarNames = t?.OrderedVarNames ?? [], BaseVarValues = t?.BaseVarValues ?? [],
            UpgradedVarValues = t?.UpgradedVarValues ?? [], OrderedVarStrings = t?.OrderedVarStrings,
            // AutoAnthony stores per-instance growth separately from the displayed DynamicVars.
            Var0Index = byte.MaxValue, Var1Index = byte.MaxValue,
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
        foreach (var power in ctx.Powers)
            if (power != null && (ChaosTurnRules.IsRegistered(power) || ChaosAuxPowers.IsRegistered(power)))
                __result.SupportedPowerDefs[power.DefId] = true;
        foreach (var def in ctx.Cards)
            if (Imported.TryGetValue(ctx.Cards[def.CanonicalDefId], out var p) && p.ExcludedEntry == null)
                __result.SupportedCardDefs[def.DefId] = true;
    }

    // Both entry points use the same action buffer. Costs are indexed by hand slot.
    private static void FilterManualCandidates(in CombatHotState s, HotRules rules, Span<HotAction> dst, ref int __result)
    {
        int count = 0;
        for (int i = 0; i < __result; i++)
        {
            var action = dst[i];
            if (action.Kind == HotActionKind.PlayCard)
            {
                ref readonly var card = ref s.Cards[action.SlotOrHandIdx];
                if (!CanPreview(rules.Cards[card.CardDefId], card.UpgradeLevel)) continue;
            }
            if (count != i) dst[count] = action;
            count++;
        }
        __result = count;
    }

    private static bool GuardEffect(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, int playOffsetInPlay, int targetEnemySlot, int energySpent)
    {
        var played = s.Cards[s.PlayStart + playOffsetInPlay];
        var def = rules.Cards[played.CardDefId];
        if (!Imported.TryGetValue(def, out var forms) || forms.IsNative) return true;
        if (forms.ExcludedEntry != null) StopBranch(forms);
        var program = forms.At(played.UpgradeLevel) ?? throw new HotCapacityExceededException($"AutoAnthony {def.Entry} upgrade {played.UpgradeLevel}: {forms.Reason}");
        program = ChaosTurnRules.BoundCardProgram(rules, in played, program);
        int paidStars = scratch.LastStarsSpent;
        ChaosDirect.Execute(ref s, ref cold, rules, scratch, playOffsetInPlay, targetEnemySlot, energySpent, program);
        if (program.Turns != null)
            ChaosTurnRules.Arm(ref s, ref cold, rules, scratch, in played, energySpent, targetEnemySlot, starsSpent: paidStars);
        return false;
    }

    private static void StopBranch(Programs boundary)
        => throw new HotCapacityExceededException($"AutoAnthony unsupported branch: {boundary.ExcludedEntry} ({boundary.Reason}).");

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
                if (!Imported.TryGetValue(r.Cards[id], out var boundary) || boundary.PassiveSafe) continue;
                BlockedPools.GetValue(pool, _ => boundary);
                if (r.UnlockedCharacterPoolsByDomain.Contains(pool))
                    BlockedPools.GetValue(r.UnlockedCharacterPoolsByDomain, _ => boundary);
                break;
            }
        }
    }

    private static void SeedHistory(CombatState state, ref HotRootBundle __result)
    {
        var hot = __result.RootState;
        ChaosDirectHistory.Seed(ref hot, LocalContext.GetMe(state)!);
        __result = __result with { RootState = hot };
    }

    internal static T GuardPool<T>(T pool) where T : class
    {
        if (BlockedPools.TryGetValue((Array)(object)pool, out var boundary)) StopBranch(boundary);
        return pool;
    }

    internal static void CheckGeneratedDefinition(HotRules rules, HotCardDef def)
    {
        if (Imported.TryGetValue(def, out var forms))
        {
            if (!forms.PassiveSafe) StopBranch(forms);
            return;
        }
        if (!rules.CoverageManifest.IsCardSupported(def.DefId))
            throw new HotCapacityExceededException($"AA random generation selected an unsupported card: {def.Entry}.");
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
