using global::AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal sealed record ChaosHotProgram(HotCardEffectOp[] Ops, short Damage, short Block, short Magic, byte Hits);

internal static class ChaosHotCompiler
{
    // These flags describe printed values and terminology. In particular, random_enemy_reference
    // is executable: AA draws a target before entering the attack command, consuming extra RNG.
    private static readonly HashSet<string> DescriptiveFlags = new(StringComparer.Ordinal)
    {
        "has_numeric_literal", "scalable_reward_wording", "count_unit_reference", "printed_damage_value",
        "printed_block_value", "block_reference", "immediate_block_gain", "all_enemies_reference",
        "draw_reference", "effect_family_draw", "leading_draw_reference", "legacy_direct_draw_center",
        "star_gain_reference", "effect_family_stars", "heal_reference", "leading_heal_reference",
        "apply_status_reference", "vulnerable_reference", "weak_reference", "dexterity_reference",
        "strength_reference", "positive_strength_dexterity_reference", "plating_reference",
        "legacy_enemy_strength_one", "event_enemy_reference", "hit_enemy_reference", "requires_selected_enemy",
        "doom_reference", "summon_reference", "forge_reference", "positive_focus_reference",
        "poison_reference", "intangible_reference", "thorns_reference", "focus_reference", "requires_single_target"
    };

    // AA 0.3.174's card-owned hooks inspect these templates even if the card is never chosen.
    // Other built-in ability triggers are armed by ChaosOperationExecutor.Play; an already armed
    // ChaosCompositePower is separately refused by the solver's non-vanilla power gate.
    private static readonly HashSet<string> OffPlayTemplates = new(StringComparer.Ordinal)
    {
        "R:AtTurnStartIfInExhaust", "R:PlayAtTurnEndIfTopOfDraw", "R:CostDownWhenDrawn", "R:DamageUpWhenDrawn",
        "CL:ReturnThisToHand", "NCR:CostDownPerVoidPlayed", "NCR:SetCostZeroIfOstyAttacked",
        "NCR:CostDownWhenCreatureDies", "NCR:ReturnFromDiscardOnHighCostPlay", "R:ReturnAfterSkillsPlayed",
        "D:CostDownWhenStatusGenerated", "C:whileInCombat", "C:whileInCombatSkillCostReduction",
        "F:WhileDiscardArrowShot", "F:WhenThisDislodgesArrow", "F:CostPerMelody", "F:CostIfWahKi",
        "C:playableIfDrawPileEmpty"
    };

    // ShapeSignature excludes certain wording flags. Include the exact flag set so an unreviewed
    // flag cannot slip through on an otherwise familiar operation. CharacterComponentCatalogs.Get
    // reads AA's embedded structured catalog, independent of third-party component registrations.
    private static (string, OperationScope, bool, string, string) CatalogKey(string template, OperationScope scope, bool requiresTarget, OperationRuntimeSpec spec)
        => (template, scope, requiresTarget, spec.ShapeSignature(), string.Join("|", spec.Flags.Order(StringComparer.Ordinal)));

    private static readonly Lazy<HashSet<(string, OperationScope, bool, string, string)>> OnPlayShapes = new(() =>
    {
        if (typeof(ChaosCardModel).Module.ModuleVersionId != Guid.Parse("35b931d6-3f78-4ff6-ba3e-91eac1a922de"))
            return [];
        return Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms)
            .Where(a => !OffPlayTemplates.Contains(a.Template) && a.Scope != OperationScope.AbilityRule)
            .Select(a => (Atom: a, Spec: OperationRuntimeSpecCompiler.GetOrCompile(a)))
            .Where(x => x.Spec.Opcode != "combat_rule" && x.Spec.Trigger?.Kind is not
                ("self_exhausted" or "turn_end_if_self_in_exhaust" or "turn_start_if_self_in_exhaust" or "arrow_shot_if_self_in_discard"))
            .Select(x => CatalogKey(x.Atom.Template, x.Atom.Scope, x.Atom.RequiresSingleTarget, x.Spec)).ToHashSet();
    });

    internal static bool IsManualOnly(ChaosCardModel card)
    {
        try { return !HasUnmodeledState(card) && IsManualOnly(card.Generated) && HasDefinitionValues(card); }
        catch { return false; }
    }

    internal static bool IsManualOnly(GeneratedCard card)
    {
        if (!Enum.IsDefined(card.Type) || card.Tags.Any(t => !Enum.IsDefined(t)) ||
            card.CustomKeywords is { Count: > 0 } || card.Operations.Count == 0 ||
            card.Upgrade?.AddedCustomKeywords is { Count: > 0 } || card.Upgrade?.RemovedCustomKeywords is { Count: > 0 } ||
            card.Upgrade?.Effects.Any(e => !Enum.IsDefined(e.Kind) ||
                e.Kind is CardUpgradeKind.AddCustomKeyword or CardUpgradeKind.RemoveCustomKeyword) == true)
            return false;
        return KnownOperations(card.Operations) && KnownOperations(CardUpgradeGenerator.GetUpgradedOperations(card));
    }

    private static bool KnownOperations(IReadOnlyList<GeneratorOperation> ops)
    {
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            if (op.RuntimeSpec is not { SchemaVersion: 1 } spec ||
                !OnPlayShapes.Value.Contains(CatalogKey(op.Template, op.Scope, op.RequiresSingleTarget, spec)) ||
                op.Parameters.Any(p => p.Key switch {
                    "triggerIndex" => p.Value < 0 || p.Value >= i,
                    "slotIndex" => p.Value < 0 || p.Value > ops.Count,
                    _ => true
                }) ||
                op.CardTargetSlot is { } slot && slot != "thisCard" && !(slot.StartsWith("card", StringComparison.Ordinal)
                    && int.TryParse(slot.AsSpan(4), out int n) && n >= 0 && n <= ops.Count) ||
                op.OrbSourceId is { } source && !OrbSlotCatalog.IsKnownId(source) ||
                op.OrbOutputId is { } output && !OrbSlotCatalog.IsKnownId(output) ||
                op.DerivativeId is { } derivative && !DerivativeSlotCatalog.IsKnownId(derivative) ||
                op.DerivativeEnchantmentId is { } enchantment && !DerivativeEnchantmentCatalog.IsKnownId(enchantment) ||
                op.DerivativeEnchantmentAmount.HasValue && op.DerivativeEnchantmentId is null) return false;
        }
        return true;
    }
    private static bool HasUnmodeledState(ChaosCardModel card) =>
        card.ExtraDamage != 0 || card.ExtraBlock != 0 || card.OperationDamageGrowth.Length != 0 ||
        card._capturedExternalDamageBonuses is { Count: > 0 } || card._requestedPostPlayPile.HasValue ||
        card._postPlayExhaustMovePile.HasValue || card.TransformIntoAfterPlay is not null ||
        ComponentKeywordRuntimeApi.HasActiveAdapters(card);

    // The live executor reads a per-operation DynamicVar before its projected literal.
    // An external modification must never disappear into a shared canonical definition.
    private static bool HasDefinitionValues(ChaosCardModel card)
    {
        if (card.IsCanonical) return true;
        var generated = card.Generated;
        var current = card.IsUpgraded ? CardUpgradeGenerator.GetUpgradedOperations(generated) : generated.Operations;
        for (var i = 0; i < current.Count; i++)
        {
            if (!ChaosOperationVariables.TryGetInitialSlot(generated.Operations[i], out var slot)) continue;
            var expected = OperationRuntimeSpecCompiler.RequireStructured(current[i]).Values.First(v => v.Id == slot);
            var name = ChaosOperationVariables.Name(generated.Operations[i], i);
            if (!card.DynamicVars.TryGetValue(name, out var value) ||
                value.IntValue != checked(expected.BaseValue + expected.Offset)) return false;
        }
        return true;
    }

    internal static bool TryCompile(ChaosCardModel card, out ChaosHotProgram program, out string reason,
        Func<HotPowerId, ushort>? ensurePowerDef = null)
        => TryCompile(card, card.IsUpgraded, out program, out reason, ensurePowerDef);

    internal static bool TryCompile(ChaosCardModel card, bool upgraded, out ChaosHotProgram program,
        out string reason, Func<HotPowerId, ushort>? ensurePowerDef = null)
    {
        program = null!;
        try
        {
            var generated = card.Generated;
            if (HasUnmodeledState(card))
                return Reject("AA card has modified combat values or a pending pile move/transformation", out reason);
            if (!TryCompile(generated, upgraded, out var compiled, out reason, ensurePowerDef)) return false;

            if (!HasDefinitionValues(card)) return Reject("AA instance values differ from its definition", out reason);
            program = compiled;
            return true;
        }
        catch (Exception e)
        {
            return Reject($"AA card definition could not be projected: {e.GetBaseException().Message}", out reason);
        }
    }

    internal static bool TryCompile(GeneratedCard card, bool upgraded, out ChaosHotProgram program,
        out string reason, Func<HotPowerId, ushort>? ensurePowerDef = null)
    {
        program = null!;
        if (!Enum.IsDefined(card.Type) ||
            card.Cost < 0 || card.HasStarCostX || card.CustomKeywords is { Count: > 0 } ||
            card.Tags.Any(t => t is CardTag.OstyAttack or CardTag.Shoot))
            return Reject("AA power, X cost, custom keyword or special attack tag", out reason);
        if (upgraded && card.Upgrade is { } upgrade &&
            (upgrade.AddedCustomKeywords is { Count: > 0 } || upgrade.RemovedCustomKeywords is { Count: > 0 } ||
             upgrade.Effects.Any(e => e.Kind is not (CardUpgradeKind.IncreaseNumber or CardUpgradeKind.ReduceSelfDamage
                 or CardUpgradeKind.ReduceNegativeNumber or CardUpgradeKind.ReduceCost or CardUpgradeKind.ReduceStarCost
                 or CardUpgradeKind.GrantInnate or CardUpgradeKind.GrantRetain or CardUpgradeKind.RemoveEthereal
                 or CardUpgradeKind.RemoveExhaust))))
            return Reject("AA upgrade changes execution or custom keywords", out reason);

        var operations = upgraded ? CardUpgradeGenerator.GetUpgradedOperations(card) : card.Operations;
        if (operations.Count is 0 or > byte.MaxValue || operations.Count != card.Operations.Count)
            return Reject("AA operation count is outside hot bytecode bounds", out reason);

        var ops = new HotCardEffectOp[operations.Count];
        short? damage = null, block = null, magic = null;
        byte hits = 1;
        var extraHits = 0;
        // Power ops reserve Arg0 for the root-local PowerDefId, so they get the shared magic scalar.
        bool hasPower = operations.Any(o => o.RuntimeSpec?.Opcode == "apply_power" || o.Template is
            "T:Poison" or "N:AllPoison" or "N:Thorns" or "N:Intangible" or "NCR:ApplyDoomAll" or "NCR:ApplyDoom" or "D:GainFocus");
        for (var i = 0; i < operations.Count; i++)
        {
            var op = operations[i];
            var spec = op.RuntimeSpec;
            if (spec is null || spec.SchemaVersion != 1 || spec.Trigger is not null || spec.Condition is not null ||
                spec.SourceZone != "none" || spec.DestinationZone != "none" || spec.CardFilter != "any" ||
                op.CardTargetSlot is not null || op.OrbSourceId is not null || op.OrbOutputId is not null ||
                op.DerivativeId is not null || op.DerivativeEnchantmentId is not null || op.DerivativeEnchantmentAmount.HasValue ||
                op.Parameters.Count != 0)
                return Reject($"AA operation {i} ({op.Template}) has an unsupported shape or execution flag", out reason);

            // AA's DamageAndHits adds max(1, extra_hits) per unlinked flat modifier to the single
            // attack command. Keeping it as one multi-hit attack preserves Vigor and attack hooks.
            if (op.Template == "M:repeat" && op.Scope == OperationScope.Modifier &&
                spec is { Opcode: "modify_hits", Variant: "flat_extra", Target: "selected_enemy" })
            {
                if (!OnPlayShapes.Value.Contains(CatalogKey(op.Template, op.Scope, op.RequiresSingleTarget, spec)) ||
                    spec.Values.Count != 2 || spec.Values.FirstOrDefault(v => v.Id == "repeat_count") is not
                        { BaseValue: 1, Source: "fixed", Offset: 0 } ||
                    spec.Values.FirstOrDefault(v => v.Id == "extra_hits") is not
                        { BaseValue: >= 0 and < byte.MaxValue, Source: "fixed", Offset: 0 } extra)
                    return Reject("unsupported AA extra hit modifier", out reason);
                extraHits += Math.Max(1, extra.BaseValue);
                continue;
            }
            if (spec.Flags.Any(f => !DescriptiveFlags.Contains(f)))
                return Reject($"AA operation {i} ({op.Template}) has an unsupported execution flag", out reason);
            bool targeted = spec.Target == "selected_enemy";
            if (op.Scope != (targeted ? OperationScope.SingleEnemyOnly : OperationScope.NonTargeted) ||
                targeted && card.Target != TargetMode.SingleEnemy || op.RequiresSingleTarget && !targeted)
                return Reject($"AA target or scope cannot be represented for {op.Template}", out reason);

            var shape = (op.Template, spec.Opcode, spec.Variant, spec.Target);
            var (kind, amountId, powerId) = shape switch
            {
                ("T:D", "deal_damage", "selected", "selected_enemy") => (HotCardOpKind.Attack, "damage", HotPowerId.None),
                ("N:AllD", "deal_damage", "all", "all_enemies") => (HotCardOpKind.AttackAll, "damage", HotPowerId.None),
                ("N:B", "gain_block", "immediate", "self") => (HotCardOpKind.GainBlock, "block", HotPowerId.None),
                ("N:Draw", "draw_cards", "immediate", "self") => (HotCardOpKind.Draw, "draw", HotPowerId.None),
                ("N:E", "gain_energy", "immediate", "self") => (HotCardOpKind.GainEnergy, "energy", HotPowerId.None),
                ("R:GainStars", "gain_stars", "immediate", "self") => (HotCardOpKind.GainStars, "stars", HotPowerId.None),
                ("N:Heal", "heal", "immediate", "self") => (HotCardOpKind.Heal, "amount", HotPowerId.None),
                ("N:HP-", "lose_hp", "immediate", "self") => (HotCardOpKind.LoseHp, "hp_loss", HotPowerId.None),
                ("NCR:Summon", "template_self_action", "ncr_summon", "self") => (HotCardOpKind.SummonOsty, "amount", HotPowerId.None),
                ("R:Forge", "template_self_action", "r_forge", "self") => (HotCardOpKind.Forge, "amount", HotPowerId.None),
                ("T:Poison", "template_target_action", "t_poison", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.PoisonPower),
                ("N:AllPoison", "template_self_action", "n_allpoison", "self") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.PoisonPower),
                ("N:Thorns", "template_self_action", "n_thorns", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.ThornsPower),
                ("N:Intangible", "template_self_action", "n_intangible", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.IntangiblePower),
                ("NCR:ApplyDoomAll", "template_self_action", "ncr_applydoomall", "self") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.DoomPower),
                ("NCR:ApplyDoom", "template_target_action", "ncr_applydoom", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.DoomPower),
                ("D:GainFocus", "template_self_action", "d_gainfocus", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.FocusPower),
                ("T:Apply", "apply_power", "vulnerable", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.VulnerablePower),
                ("T:Apply", "apply_power", "weak", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.WeakPower),
                ("T:Apply", "apply_power", "strength_gain", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.StrengthPower),
                ("N:AllWeak", "apply_power", "weak", "all_enemies") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.WeakPower),
                ("N:AllVulnerable", "apply_power", "vulnerable", "all_enemies") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.VulnerablePower),
                ("N:Self", "apply_power", "strength", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.StrengthPower),
                ("N:Self", "apply_power", "plating", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.PlatingPower),
                ("N:Dex", "apply_power", "dexterity_gain", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.DexterityPower),
                ("N:Vigor", "apply_power", "vigor", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.VigorPower),
                ("NCR:ApplySelfDoom", "apply_power", "doom", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.DoomPower),
                _ => (HotCardOpKind.Nop, "", HotPowerId.None)
            };
            bool attack = kind is HotCardOpKind.Attack or HotCardOpKind.AttackAll;
            if (kind == HotCardOpKind.Nop ||
                spec.Values.Count(v => v.Id == amountId) != 1 ||
                spec.Values.Count(v => v.Id == "hits") > 1 ||
                spec.Values.Any(v => v.Id != amountId && !(attack && v.Id == "hits") ||
                    v.Source != "fixed" || v.Offset != 0 || v.BaseValue is < 0 or > short.MaxValue))
                return Reject($"AA {op.Template} {spec.Opcode}/{spec.Variant} has no matching fixed-amount instruction", out reason);
            var amountSlot = spec.Values.First(v => v.Id == amountId);
            if (!attack && (!amountSlot.Explicit && !amountSlot.Upgradable))
                return Reject($"AA {op.Template} has no readable primary value", out reason);
            var amount = (short)amountSlot.BaseValue;

            if (attack)
            {
                var hitCount = spec.Values.FirstOrDefault(v => v.Id == "hits")?.BaseValue ?? 1;
                if (card.Type == GeneratedCardType.Power || damage.HasValue || hitCount is < 1 or > byte.MaxValue)
                    return Reject("AA attack requires multiple damage channels or an unsupported hit count", out reason);
                damage = amount;
                hits = (byte)hitCount;
                ops[i] = new(kind, HotCardOpFlags.UseCardDamage | HotCardOpFlags.UseCardHits);
            }
            else if (kind == HotCardOpKind.GainBlock)
            {
                if (block.HasValue) return Reject("AA card has multiple independent block values", out reason);
                block = amount;
                var flags = HotCardOpFlags.UseCardBlock;
                if (card.Type == GeneratedCardType.Power) flags |= HotCardOpFlags.Unpowered;
                ops[i] = new(kind, flags);
            }
            else if (powerId != HotPowerId.None)
            {
                if (magic.HasValue && magic != amount)
                    return Reject("AA powers require different shared magic values", out reason);
                magic = amount;
                // A null resolver is the eligibility probe; only the importer binds executable root-local IDs.
                var id = ensurePowerDef?.Invoke(powerId) ?? 0;
                if (ensurePowerDef is not null && (id == 0 || id > short.MaxValue))
                    return Reject($"Hot power {powerId} is unavailable", out reason);
                ops[i] = new(kind, HotCardOpFlags.UseCardMagic, (short)id);
            }
            else if (!hasPower && !magic.HasValue)
            {
                magic = amount;
                ops[i] = new(kind, HotCardOpFlags.UseCardMagic);
            }
            else ops[i] = new(kind, HotCardOpFlags.LiteralAmount, amount);
        }
        if (extraHits > 0 && (!damage.HasValue || hits + extraHits > byte.MaxValue))
            return Reject("AA extra hits require one representable attack", out reason);
        program = new(ops, damage ?? 0, block ?? 0, magic ?? 0, (byte)(hits + extraHits));
        reason = "";
        return true;
    }

    private static bool Reject(string detail, out string reason)
    {
        reason = detail;
        return false;
    }
}


