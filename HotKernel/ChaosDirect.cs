using global::AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

// A root owns these value-only instructions. Each invocation reads only the current search branch.
internal sealed record ChaosDirectPlan(ChaosDirectStep[] Steps, bool Power, bool TrackKills, bool RepeatOnKill, bool TrackDamage, bool CopiesDebuffs,
    int DoubleXThreshold = 0, bool ReadDraws = false, int[]? OriginalIndices = null);
internal enum DirectKind
{
    Skip, Native, Power, Damage, Block, LoseTargetHp, Condition, Repeat, Prefix, Modifier, Choice, Proxy,
    HealOsty, SummonX, GainMaxHp, EndTurn, ArrowSlots, DamageOtherEnemies, RemoveBlockAndArtifact, GrowDamage, GrowBlock, ChangeOwnCost,
    Aux, KillDoomed, KillOsty, TriggerPoison, Dislodge, GainGold, CopyDebuffs, GrowClaws, RollingGrowth, ArmTrigger
}
internal enum DirectTarget { Self, Selected, All, Random, Lowest, OstySingle, OstyAll, Arrow, LowestArrow, Unpowered }
internal readonly record struct DirectValue(int Value, bool EnergyX = false, bool StarX = false)
{
    internal int Resolve(int energyX, int starX) => EnergyX ? Math.Max(0, checked(energyX + Value))
        : StarX ? Math.Max(0, checked(starX + Value)) : Value;
}
internal sealed record ChaosDirectStep(DirectKind Kind, DirectValue Amount = default, DirectValue Hits = default,
    DirectTarget Target = DirectTarget.Self, string Variant = "", HotCardEffectOp Native = default,
    int Parent = -1, int Anchor = -1, bool RollTarget = false, ChaosChoiceStep Choice = default, int Dependency = -1,
    bool GateOnly = false, bool NativeScalar = false, bool FromHandDraw = false, bool ReadCurrentEnergy = false,
    bool? UnpoweredBlock = null, MegaCrit.Sts2.Core.ValueProps.ValueProp? DamageProps = null);

internal static partial class ChaosDirect
{
    internal static bool TryCompile(GeneratedCard card, bool upgraded, out ChaosHotProgram program,
        out string reason, Func<HotPowerId, ushort>? ensurePower, bool triggered = false, bool allowUnspentX = false,
        IReadOnlyDictionary<int,int>? nestedRoots = null, bool captured = false)
    {
        program = null!;
        reason = "AA card type, keyword, cost, tag or upgrade cannot be executed by HotKernel";
        if (!Enum.IsDefined(card.Type) || !Enum.IsDefined(card.Target) || card.Cost < -1 ||
            card.CustomKeywords is { Count: > 0 } || card.Tags.Any(t => !Enum.IsDefined(t)) ||
            upgraded && card.Upgrade is { } upgrade && (upgrade.AddedCustomKeywords is { Count: > 0 } ||
                upgrade.RemovedCustomKeywords is { Count: > 0 } || upgrade.Effects.Any(e => e.Kind is not
                (CardUpgradeKind.IncreaseNumber or CardUpgradeKind.ReduceThreshold or CardUpgradeKind.IncreaseAllX
                or CardUpgradeKind.ReduceNegativeNumber or CardUpgradeKind.ReduceSelfDamage or CardUpgradeKind.ReduceCost
                or CardUpgradeKind.ReduceStarCost or CardUpgradeKind.GrantInnate or CardUpgradeKind.GrantRetain
                or CardUpgradeKind.RemoveEthereal or CardUpgradeKind.RemoveExhaust) &&
                !ChaosChoices.SupportsUpgradeEffect(card, e) && !IsChannelOnPlayUpgrade(card, e)))) return false;
        var operations = upgraded ? CardUpgradeGenerator.GetUpgradedOperations(card) : card.Operations;
        if (operations.Count == 0 || operations.Count > byte.MaxValue || operations.Count != card.Operations.Count)
            return false;
        var steps = new ChaosDirectStep[operations.Count];
        bool usesEnergyX = false, usesStarX = false;
        for (int i = 0; i < steps.Length; i++)
        {
            var op = operations[i];
            var spec = op.RuntimeSpec;
            reason = $"AA operation {i} ({op.Template}) has no complete HotKernel execution";
            if (spec is not { SchemaVersion: 1 }) return false;
            int parent = op.Parameters.GetValueOrDefault("triggerIndex", -1);
            if (ChaosPassiveCatalog.IsRuntimeMarker(operations, i))
            {
                steps[i] = new(DirectKind.Skip, Parent: parent);
                continue;
            }
            if (op.Parameters.ContainsKey("triggerIndex") &&
                (parent < 0 || parent >= i || steps[parent].Kind is not (DirectKind.Condition or DirectKind.Repeat))) return false;
            if (nestedRoots != null && nestedRoots.TryGetValue(i, out int nested))
            {
                if (!ChaosOperationExecutor.RequiresCompositePower(op) || !ChaosPassiveCatalog.IsKnown(op) && !ChaosHotCompiler.IsCatalogShape(op)) return false;
                steps[i] = new(DirectKind.ArmTrigger, Parent: parent, Anchor: nested);
                continue;
            }
            if (TrySpecialX(card, op, upgraded, out var fixedOp, out var special,captured))
            {
                usesEnergyX |= special.EnergyX;
                usesStarX |= special.StarX;
                bool roll = CardEffectRules.UsesExplicitRandomEnemyTarget(op);
                if (op.Scope is not (OperationScope.Modifier or OperationScope.ConditionalTrigger) &&
                    (spec.Target == "selected_enemy" || CardEffectRules.RequiresSingleEnemyTarget(op))
                    && !triggered && !roll && card.Target != TargetMode.SingleEnemy) return false;
                var stepX = CompileSpecialX(card, upgraded, i, operations, fixedOp, special, ensurePower, triggered);
                if (stepX == null) return false;
                steps[i] = stepX with { Parent = parent, RollTarget = roll };
                continue;
            }
            if (ChaosImmediateEffects.Handles(spec))
            {
                if (!ChaosEffectContract.IsImmediate(op))
                {
                    reason += ": " + ChaosEffectContract.Rejection(op);
                    return false;
                }
                if ((spec.Target == "selected_enemy" || CardEffectRules.RequiresSingleEnemyTarget(op)) &&
                    !triggered && !CardEffectRules.UsesExplicitRandomEnemyTarget(op) && card.Target != TargetMode.SingleEnemy) return false;
                var supplied = spec.Values.Count == 0 ? default : Value(spec, spec.Values[0].Id);
                var immediate = ChaosImmediateEffects.Compile(card.Type, op, supplied, triggered, ensurePower);
                if (immediate == null) return false;
                steps[i] = immediate with { Parent = parent };
                continue;
            }
            bool catalog = ChaosHotCompiler.IsCatalogShape(op) || ChaosPassiveCatalog.IsKnown(op) ||
                upgraded && ChaosChoices.IsGeneratedUpgradeShape(card, i, op);
            if (!catalog && !ChaosChoices.IsSelectorMarker(op)) return false;
            if (spec.Values.Any(v => v.Source switch
                {
                    "fixed" => !ValidFixedValue(op,v,captured),
                    "energy_x" => card.Cost != -1 || v.BaseValue != 0,
                    "star_x" => !card.HasStarCostX || v.BaseValue != 0,
                    _ => true
                })) return false;
            usesEnergyX |= spec.Values.Any(v => v.Source == "energy_x");
            usesStarX |= spec.Values.Any(v => v.Source == "star_x");
            if (catalog && ChaosAuxPowers.TryCompile(op, ensurePower, out var aux))
            {
                steps[i] = aux with { Parent = parent };
                continue;
            }
            if (catalog && ChaosProxyEffects.TryCompile(card, upgraded, i, operations, out var proxy))
            {
                steps[i] = proxy with { Parent = parent };
                continue;
            }
            if ((catalog || ChaosChoices.IsSelectorMarker(op)) && (triggered
                ? ChaosChoices.TryCompileTriggered(card, upgraded, i, operations, out var choice)
                : ChaosChoices.TryCompile(card, upgraded, i, operations, out choice)))
            {
                if (choice.Effect == ChaosChoiceEffect.Nightmare && ensurePower?.Invoke(HotPowerId.NightmarePower) == 0) return false;
                steps[i] = new(DirectKind.Choice, Parent: parent, Choice: choice,
                    RollTarget: CardEffectRules.UsesExplicitRandomEnemyTarget(op));
                continue;
            }
            bool frost = op.Template == "D:IfHasFrost" && (op.OrbSourceId == null || OrbSlotCatalog.IsKnownId(op.OrbSourceId));
            bool souls = op.Template == "NCR:ForEachExhaustedSoul" && (op.DerivativeId == null || DerivativeSlotCatalog.IsKnownId(op.DerivativeId));
            if (op.Parameters.Keys.Any(k => k != "triggerIndex") || op.CardTargetSlot != null ||
                op.OrbSourceId != null && !frost || op.OrbOutputId != null || op.DerivativeId != null && !souls ||
                op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue) return false;
            bool rollTarget = CardEffectRules.UsesExplicitRandomEnemyTarget(op);
            if (op.Scope is not (OperationScope.Modifier or OperationScope.ConditionalTrigger) &&
                (spec.Target == "selected_enemy" || CardEffectRules.RequiresSingleEnemyTarget(op)) &&
                !triggered && !rollTarget && card.Target != TargetMode.SingleEnemy) return false;
            ChaosDirectStep? step = null;
            if (ChaosNativePowers.TryCompile(op, ensurePower, out var powerOp, out short powerAmount))
                step = new(DirectKind.Power, new(powerAmount), Target: PowerTarget(powerOp.Op), Native: powerOp,
                    Variant: op.Template == "F:Aim" ? "aim" : "", NativeScalar: ChaosHotCompiler.NativeEffect(spec).Kind == powerOp.Op);
            else if (catalog && (spec.Trigger == null || CardEffectRules.IsDependencyPrefix(op) || IsImmediateRepeat(op)))
                step = CompileStep(card, operations, i, ensurePower);
            if (step == null) return false;
            steps[i] = step with { Parent = parent, RollTarget = rollTarget };
        }
        if (!triggered && !allowUnspentX && (card.Cost == -1 && !usesEnergyX || card.HasStarCostX && !usesStarX)) return false;
        for (int i = 1; i < steps.Length; i++)
        {
            if (steps[i - 1].Kind != DirectKind.Prefix || steps[i].Parent != steps[i - 1].Parent ||
                !CardEffectRules.IsLegalDependencyPayoff(card.Operations[i - 1], card.Operations[i])) continue;
            var consumer = steps[i];
            if (consumer.Variant == "doom_per_threshold" && operations[i - 1].Template == "NCR:ForEachDoomThreshold") continue;
            // These source handlers resolve a separate fixed or X amount after testing the prefix.
            if (consumer.Kind != DirectKind.Modifier || CardEffectRules.IsMultiplicativeDependencyPrefix(operations[i - 1]) &&
                (CardEffectRules.IsRepeatableDependencyModifier(operations[i]) || CardEffectRules.IsDependencyCountRepeatModifier(operations[i])))
                steps[i] = consumer with { Dependency = i - 1, GateOnly = consumer.GateOnly || consumer.Kind == DirectKind.Proxy ||
                    consumer.Kind != DirectKind.Choice && (ChaosOperationExecutor.RequiresOriginalOperationRoute(operations[i].Template) ||
                    operations[i].Template is "N:KeepBlockNextTurn" or "N:RetainHandThisTurn" or "I:DoubleAttackDamageNextTurn" or
                    "I:DoubleBlockThisTurn" or "I:PreventDrawThisTurn" or "R:ReflectBlockedDamageThisTurn" or
                    "R:KingsSwordDoubleDamageThisTurn" or "R:KingsSwordHitsAllEnemies" or "T:XWeak" or "T:XStrengthLoss" ||
                    consumer.Variant == "vulnerable_double") };
        }
        // AA keeps a loose Osty tag on generated definitions. Attack commands follow the actual
        // operations, while play-history queries independently use the card's imported game tag.
        // AA's triggered executor skips ordinary modifiers in the child list. A valid
        // deferred modifier remains available to matching actions in this resolution.
        if (!triggered && steps.Any(s => s.Kind == DirectKind.Modifier && !steps.Any(a => s.Variant == "strength_scaled"
            ? a.Kind == DirectKind.Block : s.Variant == "doom_per_threshold" ? a.Variant == "apply_doom" : a.Kind == DirectKind.Damage))) return false;
        if (!triggered && steps.Any(s => s.Variant == "m_repeatareaonkill") && !steps.Any(s =>
            s.Kind == DirectKind.Damage && s.Target == DirectTarget.All)) return false;
        for (int i = 0; i < steps.Length; i++)
        {
            if (steps[i].Kind != DirectKind.Repeat) continue;
            int end = Array.FindLastIndex(steps,step => step.Parent == i);
            if (end <= i || steps.Any(step => step.Parent == i && step.Kind is DirectKind.Repeat or DirectKind.Condition)) return false;
            steps[i] = steps[i] with { Anchor = end };
        }
        bool shoot = operations.Any(FoolComponentRules.IsShootModifier);
        if (!shoot && (steps.Any(s => s.Variant is "aimmultiplier" or "this_card_shot_arrow") ||
            !triggered && card.Tags.Contains(CardTag.Shoot))) return false;
        if (shoot)
        {
            if (ensurePower?.Invoke(HotPowerId.ImpaledPower) == 0) return false;
            for (int i = 0; i < steps.Length; i++)
                if (steps[i].Kind == DirectKind.Damage && steps[i].Target is DirectTarget.Selected or DirectTarget.Lowest &&
                    operations[i].RuntimeSpec?.Opcode == "deal_damage" && !ChaosOperationExecutor.RequiresOriginalOperationRoute(operations[i].Template))
                    steps[i] = steps[i] with { Target = steps[i].Target == DirectTarget.Lowest ? DirectTarget.LowestArrow : DirectTarget.Arrow };
        }
        bool trackKills = steps.Any(s => s.Kind == DirectKind.Condition && s.Variant == "fatal");
        bool trackDamage = steps.Any(s => s.Variant == "last_damage" || s.Kind == DirectKind.DamageOtherEnemies);
        if (upgraded && card.Upgrade != null)
        {
            var added = new List<ChaosDirectStep>();
            foreach (var effect in card.Upgrade.Effects.Where(e => e.Kind == CardUpgradeKind.ExecuteOperationOnPlay))
            {
                var step = steps[effect.OperationIndex!.Value];
                if (step.Kind != DirectKind.Choice || step.Choice.Effect != ChaosChoiceEffect.Channel || step.Dependency >= 0)
                    return false;
                added.Add(step with { Parent = -1 });
            }
            if (added.Count > byte.MaxValue - steps.Length) return false;
            if (added.Count != 0) steps = [.. steps, .. added];
        }
        var attack = steps.FirstOrDefault(s => s.Kind == DirectKind.Damage);
        var block = steps.FirstOrDefault(s => s.Kind == DirectKind.Block);
        var markers = steps.Select(s => s.Native).ToArray();
        // HotCardDef's preview fields are 16-bit; direct execution retains each full AA integer.
        program = new(markers, (short)Math.Clamp(attack?.Amount.Value ?? 0,0,short.MaxValue),
            (short)Math.Clamp(block?.Amount.Value ?? 0,0,short.MaxValue), 0,
            (byte)Math.Clamp(attack?.Hits.Value ?? 1, 1, byte.MaxValue), new(steps, card.Type == GeneratedCardType.Power,
                trackKills, steps.Any(s => s.Variant == "m_repeatareaonkill"), trackDamage,
                steps.Any(s => s.Kind == DirectKind.CopyDebuffs),
                DoubleXThreshold(card), steps.Any(s => s.Variant == "last_drawn_card_is_skill")));
        reason = "";
        return true;
    }

    private static bool IsChannelOnPlayUpgrade(GeneratedCard card, CardUpgradeEffect effect) =>
        effect.Kind == CardUpgradeKind.ExecuteOperationOnPlay && effect.OperationIndex is int i &&
        (uint)i < card.Operations.Count && card.Operations[i].Template == "D:ChannelGlass" &&
        card.Operations.Count(op => op.Template == "D:ChannelGlass") == 1;

    private static bool IsImmediateRepeat(GeneratorOperation op) => op.Scope == OperationScope.ConditionalTrigger &&
        op.Template is "D:ForEachEnergySpentThisTurn" or "F:ForEachMelody" or "F:ForEachEnergyX" or "F:ForEachSadnessExhausted" or
        "C:forEach" or "C:forEachExhaustedCard" or "C:forEachExhaustedNonAttack" or "C:forEachDiscarded" or "D:ForEachExhaustedStatus";

    private static DirectTarget PowerTarget(HotCardOpKind kind) => kind switch
    {
        HotCardOpKind.ApplyPowerSelf => DirectTarget.Self,
        HotCardOpKind.ApplyPowerTarget => DirectTarget.Selected,
        HotCardOpKind.ApplyPowerAllEnemies => DirectTarget.All,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static ChaosDirectStep NativeScalar(GeneratedCard card, HotCardOpKind kind, DirectValue value)
    {
        if (kind != HotCardOpKind.GainBlock)
            return new(DirectKind.Native, value, Native: new(kind), NativeScalar: true);
        var flags = HotCardOpFlags.UseCardBlock;
        if (card.Type == GeneratedCardType.Power) flags |= HotCardOpFlags.Unpowered;
        return new(DirectKind.Block, value, Native: new(kind, flags), NativeScalar: true);
    }

    private static bool ValidFixedValue(GeneratorOperation op, RuntimeValueSlot v, bool captured) =>
        v.BaseValue >= 0 && (long)v.BaseValue + v.Offset is >= 0 and <= int.MaxValue ||
        captured && v.BaseValue < 0 && v.Offset == 0 && ChaosTurnRules.IsCapturedBaseDamage(op,v.Id);

    private static DirectValue Value(OperationRuntimeSpec spec, string id, int fallback = 0)
    {
        var slot = spec.Values.FirstOrDefault(v => v.Id == id);
        return slot?.Source switch
        {
            null => new(fallback), "fixed" => new(slot.BaseValue + slot.Offset),
            "energy_x" => new(slot.Offset, EnergyX: true), "star_x" => new(slot.Offset, StarX: true),
            _ => throw new ArgumentOutOfRangeException(id)
        };
    }

    internal static ChaosDirectStep? CompileStep(GeneratedCard card, IReadOnlyList<GeneratorOperation> operations, int i,
        Func<HotPowerId, ushort>? ensurePower)
    {
        var op = operations[i];
        var spec = op.RuntimeSpec!;
        if (op.Scope == OperationScope.ConditionalTrigger)
        {
            if (IsImmediateRepeat(op))
                return new(DirectKind.Repeat, Value(spec, op.Template == "F:ForEachEnergyX" ? "count" : "threshold", 1),
                    Variant: op.Template);
            var condition = spec.Condition?.Kind;
            if (condition is not ("fatal" or "exhaust_pile_minimum" or "card_exhausted_this_turn" or "owner_lost_hp_this_turn"
                or "target_has_vulnerable" or "target_has_poison" or "draw_pile_empty" or "hand_empty" or "no_attacks_in_hand"
                or "cards_played_this_turn_below" or "enemy_intends_attack" or "doom_applied_this_turn"
                or "osty_alive" or "osty_attacked_this_turn" or "arrow_available" or "melody_subset"
                or "target_impaled" or "target_own_arrow" or "this_card_shot_arrow" or "last_drawn_card_is_skill" or "first_play_of_this_card_this_turn")) return null;
            // ConditionMatches reads the original operation's literal, independently of upgraded effect amounts.
            var original = card.Operations[i].RuntimeSpec!;
            return new(DirectKind.Condition, new(condition == "melody_subset" ? FoolMelodySubset.Mask(card.Operations[i])
                : original.Values.FirstOrDefault(v => v.Id == "threshold")?.BaseValue ?? 1),
                Variant: condition);
        }
        if (op.Scope == OperationScope.Modifier)
        {
            string variant = spec.Variant;
            if (op.Template == "CL:IncreaseRollingDamage")
            {
                int source = ChaosOperationExecutor.RollingGrowthDamageIndex(operations,i);
                // ExecuteColorlessOperation ignores this growth when the preceding operation cannot receive it.
                return source < 0 ? new(DirectKind.Skip) : new(DirectKind.RollingGrowth, Value(spec,"amount"), Anchor: source);
            }
            if (op.Template == "M:TriggeredAttackDamagePercent")
            {
                // Only a composite power with a linked attack event applies this modifier in its damage hook.
                int trigger = op.Parameters.GetValueOrDefault("triggerIndex",-1);
                return trigger < 0 || !CardEffectRules.SuppliesEventAttackForDamageModifier(operations[trigger])
                    ? new(DirectKind.Skip) : null;
            }
            if (op.Template == "R:DoubleEitherXAtThreshold")
                return new(DirectKind.Skip, Variant: "global_double_x");
            if (op.Template == "R:DoubleEnergyX" && i > 0 && operations[i - 1].Template == "R:IfEnergyXAtLeast")
                return new(DirectKind.Skip, Variant: "double_hits_x");
            if (op.Template == "F:RefundStretch")
                return BoundPower(HotCardOpKind.ApplyPowerSelf, HotPowerId.StretchPower, default, "refundstretch");
            if (op.Template == "D:IfHasFrost" && Enum.TryParse<HotOrbId>(OrbSlotCatalog.ResolveSource(op.OrbSourceId, op.Template)?.Id, true, out var orb) && orb != HotOrbId.None)
                return new(DirectKind.Prefix, new((int)orb), Variant: op.Template);
            if (op.Template == "R:IfEnergyXAtLeast" && i + 1 < operations.Count && operations[i + 1].Template == "R:DoubleEnergyX")
                return new(DirectKind.Prefix, Value(spec, "threshold", 1), Variant: op.Template);
            if (op.Template == "NCR:ForEachExhaustedSoul")
            {
                var token = ChaosChoices.DerivativeCardId(DerivativeSlotCatalog.Resolve(op.DerivativeId, op.Template)?.Id);
                return token == HotCustomCardId.None ? null : new(DirectKind.Prefix, new((int)token), Variant: op.Template);
            }
            if (CardEffectRules.IsDependencyPrefix(op))
                return op.Template is ("CL:ForEachGoldThreshold" or "D:ForEachOrb" or "D:ForEachEnemy" or "D:ForEachUniqueOrb"
                    or "NCR:ForEachExhaustedSoul" or "NCR:ForEachOstyAttackThisTurn" or "R:IfCardsPlayedAtLeastThisTurn"
                    or "NCR:ForEachEtherealPlayedCombat" or "NCR:ForEachCardDrawnThisTurn" or "NCR:ForEachDoomThreshold"
                    or "NCR:ForEachOstyAttackCard" or "R:ForEachPriorAttackHitOnTarget" or "R:ForEachStarCostCard"
                    or "R:ForEachSkillPlayedThisTurn" or "R:ForEachStarGainedThisTurn" or "R:ForEachGeneratedCardCombat"
                    or "CL:ForEachCardPlayedCombat" or "CL:ForEachDrawPileCard")
                    ? new(DirectKind.Prefix, Value(spec, "threshold", 1), Variant: op.Template) : null;
            string? id = variant switch
            {
                "flat_extra" => "extra_hits", "hp_loss_scaled" => "hits_per_hp_loss_event",
                "ncr_damageperexhaustedsoul" => "amount", "ncr_repeatperostyattackthisturn" => "",
                "doom_per_threshold" => "bonus", "aimmultiplier" => "amount",
                "strike_count_scaled" => "damage_per_strike", "vulnerable_scaled" => "damage_per_vulnerable",
                "strength_scaled" => "block_per_interval", "extrahitspermelody" => "hits",
                "m_damageperexhaustcard" or "exhaust_pile_scaled" or "m_damageminuspercardinhand" or
                "m_damagepercarddrawncombat" or "m_damageperdiscardthisturn" or "ncr_damagepercarddrawnthisturn" or
                "r_bonuspergeneratedcardthiscombat" or "r_bonusperstarcostcardinhand" or "ncr_damageperostyattackcard"
                or "cl_bonusperuniquedebuff" or "damagepersadnesscreated" or "damageperchokicard" or "damagepermelodycard" => "amount",
                "m_repeatperattackthisturn" or "m_repeatperskillinhand" or "d_repeatperorb" or
                "r_repeatperskillplayedthisturn" or "r_repeatperstargainedthisturn" or "ncr_repeatpervoidplayedcombat" or
                "ncr_ostymaxhpbonusdamage" or "ncr_ostycurrenthpbonusdamage" or
                "doubleagainstimpaled" or "current_block" or "m_repeatareaonkill" or "shoot_arrow" => "",
                _ => null
            };
            if (id == null) return null;
            int anchor = variant == "current_block" ? CardEffectRules.CurrentBlockDamageAnchorIndex(card.Operations, i) : -1;
            // DamageAndHits checks this index against the original definition for each attack.
            // AA's special-X conversion can make the preceding T:D intrinsically multi-hit.
            if (variant == "current_block" && anchor < 0) return new(DirectKind.Skip);
            var secondary = variant is "damageperchokicard" or "damagepermelodycard"
                ? new DirectValue(FoolMelodySubset.Mask(op)) : Value(spec, "strength_interval", 1);
            return new(DirectKind.Modifier, Value(spec, id), secondary,
                Variant: variant, Anchor: anchor);
        }
        if (spec.Condition != null) return null;
        var (kind, amountId, power) = ChaosHotCompiler.NativeEffect(spec);
        if (kind != HotCardOpKind.Nop)
        {
            bool damage = kind is HotCardOpKind.Attack or HotCardOpKind.AttackAll;
            if (damage && Value(spec, "hits", 1) is { EnergyX: false, StarX: false, Value: <= 0 }) return null;
            if (power != HotPowerId.None)
            {
                var bound = BoundPower(kind, power, Value(spec, amountId), op.Template == "NCR:ApplyDoom" ? "apply_doom" : "");
                return bound == null ? null : bound with { NativeScalar = true };
            }
            if (damage) return new(DirectKind.Damage, Value(spec, amountId), Value(spec, "hits", 1),
                kind == HotCardOpKind.Attack ? DirectTarget.Selected : DirectTarget.All, Native: new(kind), NativeScalar: true);
            return NativeScalar(card, kind, Value(spec, amountId));
        }
        var amount = Value(spec, "amount");
        return op.Template switch
        {
            "T:D" when spec.Opcode == "deal_damage" && spec.Target == "event_enemy" =>
                new(DirectKind.Damage, Value(spec,"damage"), Value(spec,"hits",1), DirectTarget.Selected),
            "N:LowestHpD" or "N:RandomD" or "T:DX" or "T:D_EnergyX" or "CL:DamageEqualCardsPlayedCombat" or "NCR:DoomScaledDamage"
                or "T:ProxyDamage_Atomic_EnergyX_Eradicate" or "N:ProxyDamage_Atomic_StarX_Stardust" or "CL:RollingAllDamage"
                or "NCR:OstyDamage" or "NCR:OstyAllDamage" or "T:ProxyDamage_Atomic_Poke" => new(DirectKind.Damage, Value(spec, "damage"), Value(spec, "hits", 1),
                op.Template switch
                {
                    "N:LowestHpD" => DirectTarget.Lowest, "N:RandomD" or "N:ProxyDamage_Atomic_StarX_Stardust" => DirectTarget.Random,
                    "CL:RollingAllDamage" => DirectTarget.All,
                    "NCR:OstyDamage" or "T:ProxyDamage_Atomic_Poke" => DirectTarget.OstySingle, "NCR:OstyAllDamage" => DirectTarget.OstyAll,
                    _ => DirectTarget.Selected
                }, op.Template, Anchor: op.Template == "T:D_EnergyX" ? DoubleHitsThreshold(operations, spec) : -1),
            "T:LoseHp" or "NCR:TargetHpLoss" => new(DirectKind.LoseTargetHp, amount),
            "I:ApplyToAllEnemies" => BoundPower(HotCardOpKind.ApplyPowerAllEnemies, HotPowerId.VulnerablePower, amount),
            "I:AddExhaustedAttackDamage" => new(DirectKind.GrowDamage, Variant: "exhausted_attack_damage"),
            "D:IncreaseAllClaws" => new(DirectKind.GrowClaws, amount),
            "F:IncreaseAimRun" => new(DirectKind.GrowDamage, amount, Variant: op.Template),
            "NCR:AllEnemiesLoseEventHp" => new(DirectKind.LoseTargetHp, Target: DirectTarget.All, Variant: "event_damage"),
            "NCR:DoubleHangDamage" => BoundPower(HotCardOpKind.ApplyPowerTarget, HotPowerId.HangPower, default, "double_hang"),
            "F:StretchFromDamage" => BoundPower(HotCardOpKind.ApplyPowerSelf, HotPowerId.StretchPower, default, "last_damage"),
            "F:SplashDamage" => new(DirectKind.DamageOtherEnemies, Variant: "unpowered_splash"),
            "I:TriggerPoisonNow" => new(DirectKind.TriggerPoison),
            "NCR:KillEnemiesAtDoomThreshold" => new(DirectKind.KillDoomed),
            "NCR:KillOsty" => new(DirectKind.KillOsty),
            "NCR:ApplyEventDamageAsDoom" => BoundPower(HotCardOpKind.ApplyPowerTarget, HotPowerId.DoomPower, default, "event_damage"),
            "NCR:DoubleVulnerableWeak" => BoundPower(HotCardOpKind.ApplyPowerTarget, HotPowerId.DebilitatePower, amount),
            "NCR:CopyTargetDebuffsToOthers" => new(DirectKind.CopyDebuffs),
            "F:Dislodge" or "F:DislodgeAll" => new(DirectKind.Dislodge),
            "CL:GainGold" => new(DirectKind.GainGold, amount),
            "T:RemoveBlockAndArtifact" => new(DirectKind.RemoveBlockAndArtifact),
            "NCR:UnpoweredDamage" => new(DirectKind.Damage, amount, new(1), DirectTarget.Unpowered),
            "NCR:SummonX" when Value(spec, "hits").EnergyX => new(DirectKind.SummonX, amount, Value(spec, "hits"),
                Native: new(HotCardOpKind.SummonOsty)),
            "T:XWeak" or "T:XStrengthLoss" when amount.EnergyX => BoundPower(HotCardOpKind.ApplyPowerTarget,
                op.Template == "T:XWeak" ? HotPowerId.WeakPower : HotPowerId.StrengthPower, amount,
                op.Template == "T:XStrengthLoss" ? "negative_x" : ""),
            "CL:GainBlockEqualDamage" => new(DirectKind.Block, Variant: "last_damage", Native: new(HotCardOpKind.GainBlock)),
            "NCR:ApplyDoomEqualDamage" => BoundPower(HotCardOpKind.ApplyPowerTarget, HotPowerId.DoomPower, default, "last_damage"),
            "CL:DamageOtherEnemiesEqual" => new(DirectKind.DamageOtherEnemies),
            "I:IncreaseDamageThisCombat" or "NCR:IncreaseThisCardDamageRun" => new(DirectKind.GrowDamage, amount, Variant: op.Template),
            "D:IncreaseThisCardBlockRun" => new(DirectKind.GrowBlock, amount),
            "I:ReduceThisCardCostCombat" or "D:IncreaseThisCardCost" or "D:SetThisCardCostZero" when card.Cost >= 0 =>
                new(DirectKind.ChangeOwnCost, amount, Variant: op.Template),
            "T:Apply" when spec.Variant == "vulnerable_double" => BoundPower(HotCardOpKind.ApplyPowerTarget,
                HotPowerId.VulnerablePower, new(1), "vulnerable_double"),
            "N:StrengthPerTargetVulnerable" => BoundPower(HotCardOpKind.ApplyPowerSelf, HotPowerId.StrengthPower,
                amount, "target_vulnerable"),
            "N:RandomPoison" => BoundPower(HotCardOpKind.ApplyPowerTarget, HotPowerId.PoisonPower, amount,
                "random_poison") is { } poison ? poison with { Hits = Value(spec, "hits", 1), Target = DirectTarget.Random } : null,
            "N:BlockEqualAllPoison" or "NCR:BlockTripleOstyMaxHp" => new(DirectKind.Block, amount, Variant: op.Template),
            "NCR:HealOsty" => new(DirectKind.HealOsty, amount),
            "R:ForgePerPriorHit" => new(DirectKind.Native, amount, Variant: op.Template, Native: new(HotCardOpKind.Forge)),
            "I:GainMaxHp" => new(DirectKind.GainMaxHp, amount, Native: new(HotCardOpKind.Heal)),
            "CL:GainNextTurnBlockEqualCurrent" => BoundPower(HotCardOpKind.ApplyPowerSelf, HotPowerId.BlockNextTurnPower,
                default, "current_block"),
            "R:EndTurn" => new(DirectKind.EndTurn),
            "F:ArrowSlots" => new(DirectKind.ArrowSlots, amount),
            _ => null
        };

        ChaosDirectStep? BoundPower(HotCardOpKind instruction, HotPowerId id, DirectValue value, string variant = "")
        {
            ushort def = ensurePower?.Invoke(id) ?? 0;
            if (ensurePower != null && (def == 0 || def > short.MaxValue)) return null;
            return new(DirectKind.Power, value, Target: PowerTarget(instruction), Variant: variant,
                Native: new(instruction, HotCardOpFlags.None, (short)def));
        }
    }

    private static int DoubleHitsThreshold(IReadOnlyList<GeneratorOperation> operations, OperationRuntimeSpec damage)
    {
        if (!damage.Flags.Contains("legacy_inline_double_x") && !operations.Any(o => o.RuntimeSpec?.Variant == "r_doubleenergyx")) return 0;
        var condition = operations.FirstOrDefault(o => o.RuntimeSpec?.Condition?.Kind == "energy_x_at_least");
        return Value(condition?.RuntimeSpec ?? damage, "threshold").Value;
    }

    internal static int DoubleXThreshold(GeneratedCard card) =>
        card.Operations.FirstOrDefault(o => o.Template == "R:DoubleEitherXAtThreshold") is { } doubleX
            ? Math.Max(1, OperationRuntimeSpecCompiler.StaticLiteralValue(doubleX,"threshold",4)) : 0;
}
