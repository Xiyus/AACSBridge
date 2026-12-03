using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    // AA replaces every selected fixed slot with special_x and records the resource and numeric mask.
    // Reconstruct the original fixed slots, then validate the converted schema and its numeric mask.
    internal static bool TrySpecialX(GeneratedCard card, GeneratorOperation op, bool upgraded,
        out GeneratorOperation fixedOp, out DirectValue value, bool captured = false)
    {
        fixedOp = null!;
        value = default;
        if (!op.Parameters.TryGetValue("specialX", out int resource) ||
            op.RuntimeSpec is not { SchemaVersion: 1, Condition: null, Trigger: null } spec ||
            op.Parameters.Keys.Any(k => k is not ("specialX" or "specialXMask" or "triggerIndex")) ||
            (resource == 1 ? card.Cost != -1 || card.HasStarCostX :
             resource == 2 ? card.Cost < 0 || !card.HasStarCostX || card.StarCost != -1 ||
                card.Character != GeneratedCharacter.Regent && !card.UnifiedChaos : true) ||
            card.Operations.Any(o => o.Parameters.TryGetValue("specialX", out int other) && other != resource)) return false;
        if (op.OrbSourceId is { } orbSource && (!OrbSlotCatalog.UsesSource(op.Template) || !OrbSlotCatalog.IsKnownId(orbSource)) ||
            op.OrbOutputId is { } orbOutput && (!OrbSlotCatalog.UsesOutput(op.Template) || !OrbSlotCatalog.IsKnownId(orbOutput)) ||
            op.DerivativeId is { } derivative && !DerivativeSlotCatalog.IsKnownId(derivative) ||
            op.DerivativeEnchantmentId is { } enchantment && !DerivativeEnchantmentCatalog.IsKnownId(enchantment) ||
            op.DerivativeEnchantmentAmount.HasValue && op.DerivativeEnchantmentId == null) return false;
        var explicitSlots = spec.Values.Where(v => v.Explicit).ToArray();
        if (explicitSlots.Length > 31) return false;
        int mask = 0;
        for (int i = 0; i < explicitSlots.Length; i++) if (explicitSlots[i].Source == "special_x") mask |= 1 << i;
        if (mask == 0 || op.Parameters.GetValueOrDefault("specialXMask") != mask || spec.Values.Any(v =>
            v.Source == "special_x" ? !v.Explicit || v.BaseValue != 0 || v.Offset < 0 || !upgraded && v.Offset != 0 :
            v.Source != "fixed" || !ValidFixedValue(op,v,captured))) return false;
        int original = Enumerable.Range(1, 3).FirstOrDefault(n => !explicitSlots.Any(v => v.Source == "fixed" && v.BaseValue == n));
        if (original == 0) return false;
        var plain = spec with { Values = spec.Values.Select(v => v.Source == "special_x"
            ? v with { BaseValue = original, Source = "fixed", Offset = 0 } : v).ToArray() };
        var parameters = new Dictionary<string, int>(op.Parameters);
        parameters.Remove("specialX");
        parameters.Remove("specialXMask");
        fixedOp = op with { RuntimeSpec = plain, Parameters = parameters };
        if ((!ChaosHotCompiler.IsCatalogShape(fixedOp) && !ChaosPassiveCatalog.IsKnown(fixedOp))
            || !SpecialXCardConverter.IsConvertibleOperation(fixedOp)) return false;
        value = new(explicitSlots.First(v => v.Source == "special_x").Offset, EnergyX: resource == 1, StarX: resource == 2);
        return true;
    }

    internal static ChaosDirectStep? CompileModifier(GeneratedCard card, bool upgraded,
        IReadOnlyList<GeneratorOperation> ops, int index, Func<HotPowerId,ushort>? powers)
    {
        var op = ops[index];
        if (op.Scope != OperationScope.Modifier) return null;
        if (!op.Parameters.ContainsKey("specialX")) return CompileStep(card,ops,index,powers);
        return TrySpecialX(card,op,upgraded,out var fixedOp,out var resource)
            ? CompileSpecialX(card,upgraded,index,ops,fixedOp,resource,powers,triggered:true) : null;
    }

    private static ChaosDirectStep? CompileSpecialX(GeneratedCard card, bool upgraded, int index,
        IReadOnlyList<GeneratorOperation> operations, GeneratorOperation fixedOp, DirectValue value,
        Func<HotPowerId,ushort>? powers, bool triggered)
    {
        var op = operations[index];
        var spec = op.RuntimeSpec!;
        if (ChaosImmediateEffects.Handles(fixedOp.RuntimeSpec))
            return ChaosEffectContract.IsImmediate(fixedOp) ? ChaosImmediateEffects.Compile(card.Type, fixedOp, value, triggered, powers) : null;
        if (op.Template is "R:DamageUpWhenDrawn" or "R:CostDownWhenDrawn" &&
            fixedOp.Parameters.Keys.All(k => k=="triggerIndex") && fixedOp.CardTargetSlot == null && fixedOp.DerivativeId == null &&
            fixedOp.DerivativeEnchantmentId == null && fixedOp.OrbOutputId == null && fixedOp.OrbSourceId == null)
            return new(DirectKind.Skip); // Read by the card's on-draw callback.
        if (spec.Values.Count(v => v.Source == "special_x") == 1)
        {
            if (ChaosChoices.TryCompileScaled(card, upgraded, index, operations, fixedOp, value, triggered, out var choice))
                return choice.Effect == ChaosChoiceEffect.Nightmare && powers?.Invoke(HotPowerId.NightmarePower) == 0
                    ? null : new(DirectKind.Choice, Choice: choice);
            if (ChaosAuxPowers.TryCompile(fixedOp,powers,out var aux)) return aux with { Amount = value };
            if (ChaosNativePowers.TryCompile(fixedOp,powers,out var power,out short signed))
                return new(DirectKind.Power, value, Target: PowerTarget(power.Op), Native: power,
                    Variant: signed < 0 ? "negative_x" : "");
        }
        // A branch can use different offsets for damage and hits. Keep each slot and its own offset.
        if (op.CardTargetSlot != null || op.OrbSourceId != null || op.OrbOutputId != null || op.DerivativeId != null ||
            op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue) return null;
        var scaled = operations.ToArray();
        scaled[index] = fixedOp with { RuntimeSpec = ScaleSpecialSlots(spec,value) };
        return CompileStep(card,scaled,index,powers);
    }

    private static OperationRuntimeSpec ScaleSpecialSlots(OperationRuntimeSpec spec, DirectValue resource) =>
        spec with { Values = spec.Values.Select(v => v.Source == "special_x"
            ? v with { Source = resource.EnergyX ? "energy_x" : "star_x" } : v).ToArray() };
}
