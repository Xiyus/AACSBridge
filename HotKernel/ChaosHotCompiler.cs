using global::AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal sealed record ChaosHotProgram(HotCardEffectOp[] Ops, short Damage, short Block, short Magic, byte Hits,
    ChaosDirectPlan? Direct = null, ChaosTurnProgram? Turns = null, ChaosDirectPlan? NativeSource = null);

internal static class ChaosHotCompiler
{

    // AA 0.3.174's card-owned hooks inspect these templates even if the card is never chosen.
    // Other built-in ability triggers are armed by ChaosOperationExecutor.Play. The root
    // importer checks an already active ChaosCompositePower against its source and saved state.
    private static readonly HashSet<string> OffPlayTemplates = new(StringComparer.Ordinal)
    {
        "R:AtTurnStartIfInExhaust", "R:PlayAtTurnEndIfTopOfDraw", "R:CostDownWhenDrawn", "R:DamageUpWhenDrawn",
        "CL:ReturnThisToHand", "NCR:CostDownPerVoidPlayed", "NCR:SetCostZeroIfOstyAttacked",
        "NCR:CostDownWhenCreatureDies", "NCR:ReturnFromDiscardOnHighCostPlay", "R:ReturnAfterSkillsPlayed",
        "D:CostDownWhenStatusGenerated", "C:whileInCombat", "C:whileInCombatSkillCostReduction",
        "F:WhileDiscardArrowShot", "F:WhenThisDislodgesArrow", "F:CostPerMelody", "F:CostIfWahKi",
        "C:playableIfDrawPileEmpty"
    };

    private static (string, OperationScope, bool, string) CatalogKey(string template, OperationScope scope, bool requiresTarget, OperationRuntimeSpec spec)
        => (template, scope, requiresTarget, ChaosEffectOperands.Describe(spec));

    private static readonly Lazy<HashSet<(string, OperationScope, bool, string)>> OnPlayShapes = new(() =>
    {
        return ChaosEffectContract.ReviewedAtoms.SelectMany(group => group)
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
        return KnownOperations(card, card.Operations, false) && KnownOperations(card, CardUpgradeGenerator.GetUpgradedOperations(card), true);
    }

    private static bool KnownOperations(GeneratedCard card, IReadOnlyList<GeneratorOperation> ops, bool upgraded)
    {
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            if (ChaosDirect.TrySpecialX(card, op, upgraded, out var fixedOp, out _)) op = fixedOp;
            if (op.RuntimeSpec is not { SchemaVersion: 1 } spec ||
                !IsCatalogShape(op) && !ChaosPassiveCatalog.IsKnown(op) && !ChaosChoices.IsSelectorMarker(op) &&
                    !(upgraded && ChaosChoices.IsGeneratedUpgradeShape(card, i, op)) ||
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
        !ChaosCallbackRoutes.KnownCardType(card.GetType()) || !ChaosInstanceGrowth.TryGet(card, out _, out _) || !ChaosInstanceGrowth.CanCaptureOperations(card) ||
        card._capturedExternalDamageBonuses is { Count: > 0 } || card._requestedPostPlayPile.HasValue ||
        card._postPlayExhaustMovePile.HasValue || card.TransformIntoAfterPlay is not null ||
        ComponentKeywordRuntimeApi.HasActiveAdapters(card);

    // The live executor reads a per-operation DynamicVar before its projected literal.
    // An external modification must never disappear into a shared canonical definition.
    private static bool HasDefinitionValues(ChaosCardModel card)
    {
        if (card.IsCanonical || ChaosTurnRules.HasLiveSnapshot(card)) return true;
        var generated = card.Generated;
        var current = card.IsUpgraded ? CardUpgradeGenerator.GetUpgradedOperations(generated) : generated.Operations;
        for (var i = 0; i < current.Count; i++)
        {
            if (!ChaosOperationVariables.TryGetInitialSlot(generated.Operations[i], out var slot)) continue;
            var expected = OperationRuntimeSpecCompiler.RequireStructured(current[i]).Values.First(v => v.Id == slot);
            var name = ChaosOperationVariables.Name(generated.Operations[i], i);
            if (!card.DynamicVars.TryGetValue(name, out var value) ||
                value.IntValue != checked(expected.BaseValue + expected.Offset + (current[i].Template == "F:Aim" ? card.ExtraAim : 0))) return false;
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
        out string reason, Func<HotPowerId, ushort>? ensurePowerDef = null, bool captured = false)
    {
        program = null!;
        try
        {
            if (card.Operations.Any(ChaosTurnRules.IsTrigger))
                return ChaosTurnRules.TryCompile(card, upgraded, out program, out reason, ensurePowerDef,captured);
            if (!ChaosDirect.TryCompile(card, upgraded, out program, out reason, ensurePowerDef,captured:captured)) return false;
            program = ChaosNativeBytecode.Lower(card, program);
            return true;
        }
        catch (Exception e)
        {
            return Reject($"Invalid AA operation: {e.GetBaseException().Message}", out reason);
        }
    }

    internal static bool IsCatalogShape(GeneratorOperation operation) =>
        operation.RuntimeSpec is { SchemaVersion: 1 } spec &&
        (ChaosImmediateEffects.Handles(spec) ? ChaosEffectContract.IsImmediate(operation) :
         !ChaosEffectContract.HasExternalHandler(operation) &&
            OnPlayShapes.Value.Contains(CatalogKey(operation.Template, operation.Scope, operation.RequiresSingleTarget, spec)));


    internal static (HotCardOpKind Kind, string AmountId, HotPowerId Power) NativeEffect(OperationRuntimeSpec spec)
        => (spec.Opcode, spec.Variant, spec.Target) switch
            {
                ("deal_damage", "selected", "selected_enemy") => (HotCardOpKind.Attack, "damage", HotPowerId.None),
                ("deal_damage", "all", "all_enemies") => (HotCardOpKind.AttackAll, "damage", HotPowerId.None),
                ("gain_block", "immediate", "self") => (HotCardOpKind.GainBlock, "block", HotPowerId.None),
                ("draw_cards", "immediate", "self") => (HotCardOpKind.Draw, "draw", HotPowerId.None),
                ("gain_energy", "immediate", "self") => (HotCardOpKind.GainEnergy, "energy", HotPowerId.None),
                ("gain_stars", "immediate", "self") => (HotCardOpKind.GainStars, "stars", HotPowerId.None),
                ("heal", "immediate", "self") => (HotCardOpKind.Heal, "amount", HotPowerId.None),
                ("lose_hp", "immediate", "self") => (HotCardOpKind.LoseHp, "hp_loss", HotPowerId.None),
                ("template_self_action", "ncr_summon", "self") => (HotCardOpKind.SummonOsty, "amount", HotPowerId.None),
                ("template_self_action", "r_forge", "self") => (HotCardOpKind.Forge, "amount", HotPowerId.None),
                ("template_target_action", "t_poison", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.PoisonPower),
                ("template_self_action", "n_allpoison", "self") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.PoisonPower),
                ("template_self_action", "n_thorns", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.ThornsPower),
                ("template_self_action", "n_intangible", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.IntangiblePower),
                ("template_self_action", "ncr_applydoomall", "self") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.DoomPower),
                ("template_target_action", "ncr_applydoom", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.DoomPower),
                ("template_self_action", "d_gainfocus", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.FocusPower),
                ("apply_power", "vulnerable", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.VulnerablePower),
                ("apply_power", "weak", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.WeakPower),
                ("apply_power", "strength_gain", "selected_enemy") => (HotCardOpKind.ApplyPowerTarget, "amount", HotPowerId.StrengthPower),
                ("apply_power", "weak", "all_enemies") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.WeakPower),
                ("apply_power", "vulnerable", "all_enemies") => (HotCardOpKind.ApplyPowerAllEnemies, "amount", HotPowerId.VulnerablePower),
                ("apply_power", "strength", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.StrengthPower),
                ("apply_power", "plating", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.PlatingPower),
                ("apply_power", "dexterity_gain", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.DexterityPower),
                ("apply_power", "vigor", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.VigorPower),
                ("apply_power", "doom", "self") => (HotCardOpKind.ApplyPowerSelf, "amount", HotPowerId.DoomPower),
                _ => (HotCardOpKind.Nop, "", HotPowerId.None)
            };

    private static bool Reject(string detail, out string reason)
    {
        reason = detail;
        return false;
    }
}


