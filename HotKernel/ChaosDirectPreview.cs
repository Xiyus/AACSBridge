using System.Runtime.CompilerServices;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    private sealed record AttackPreview(DirectValue Amount, int DamageIndex, ChaosDirectPlan Plan);
    private sealed record PreviewForms(AttackPreview? Base, AttackPreview? Upgraded);
    private sealed record CapturedView(AttackPreview? Attack, Dictionary<string,int> Values);
    private static readonly ConditionalWeakTable<HotCardDef, PreviewForms> Previews = new();
    private static readonly ConditionalWeakTable<GeneratedCard,CapturedView> CapturedBase = new(), CapturedPlus = new();

    // Copies materialized by a composite can have different printed operation amounts from their slot.
    private static CapturedView? View(HotCardDef def, in HotCard card)
    {
        int id = ChaosInstanceGrowth.GetSnapshot(def,in card);
        bool plus = card.UpgradeLevel > 0;
        if (id == 0 || ChaosTurnRules.CapturedCardDefinition(def,id,plus) is not { } generated) return null;
        return plus ? CapturedPlus.GetValue(generated,static c => BuildCaptured(c,true)) :
            CapturedBase.GetValue(generated,static c => BuildCaptured(c,false));
    }
    private static CapturedView BuildCaptured(GeneratedCard card, bool plus)
    {
        var values = new Dictionary<string,int>(StringComparer.Ordinal);
        var ops = plus ? CardUpgradeGenerator.GetUpgradedOperations(card) : card.Operations;
        for (int i=0; i<ops.Count; i++)
            if (ChaosOperationVariables.TryGetInitialValue(ops[i],out int amount))
                values[ChaosOperationVariables.Name(card.Operations[i],i)] = amount;
        return new(card.Type == GeneratedCardType.Attack ? BuildPreview(card,plus,captured:true) : null,values);
    }
    internal static bool TryCapturedVariable(HotCardDef def, in HotCard card, int index, out int value)
    {
        value = 0;
        return def.OrderedVarNames is { } names && (uint)index < names.Length && View(def,in card) is { } view &&
            view.Values.TryGetValue(names[index],out value);
    }

    internal static void CapturePreview(HotCardDef def, GeneratedCard card)
    {
        ChaosInstanceGrowth.Capture(def,card);
        if (card.Type == GeneratedCardType.Attack)
            Previews.Add(def, new(BuildPreview(card, false), BuildPreview(card, true)));
    }

    internal static void CopyPreview(HotCardDef source, HotCardDef copy)
    {
        ChaosInstanceGrowth.Copy(source,copy);
        if (Previews.TryGetValue(source, out var forms)) Previews.Add(copy, forms);
    }

    private static AttackPreview? BuildPreview(GeneratedCard card, bool upgraded, bool captured = false)
    {
        var ops = (upgraded ? CardUpgradeGenerator.GetUpgradedOperations(card) : card.Operations).ToArray();
        for (int i=0; i<ops.Length; i++)
            if (ops[i].Parameters.ContainsKey("specialX"))
            {
                if (!TrySpecialX(card,ops[i],upgraded,out var fixedOp,out var resource,captured)) return null;
                ops[i] = fixedOp with { RuntimeSpec=ScaleSpecialSlots(ops[i].RuntimeSpec!,resource) };
            }
        int index = ops.ToList().FindIndex(CardEffectRules.IsEnemyDamage);
        var skip = new ChaosDirectStep(DirectKind.Skip);
        var steps = Enumerable.Repeat(skip, ops.Length).ToArray();
        var plan = new ChaosDirectPlan(steps, false, false, false, false, false, DoubleXThreshold(card));
        if (index < 0) return new(default, -1, plan);
        var op = ops[index];
        if (op.RuntimeSpec is not { } spec) return null;
        string? primaryId = ChaosOperationVariables.TryGetInitialSlot(card.Operations[index], out var slot)
            ? slot : OperationRuntimeSpecCompiler.UpgradeValueSlot(op);
        var primary = primaryId == null ? spec.Values.FirstOrDefault(v => v.Upgradable) : spec.Values.FirstOrDefault(v => v.Id == primaryId);
        primary ??= spec.Values.FirstOrDefault(v => v.Explicit);
        if (primary != null && primary.Source is not ("fixed" or "energy_x" or "star_x")) return null;
        var amount = primary == null ? default : Value(spec,primary.Id);
        for (int i = 0; i < ops.Length; i++)
        {
            var modifier = ops[i];
            if (modifier.Scope != OperationScope.Modifier || ChaosOperationCatalog.IsRuntimeMarker(ops, i) ||
                CardEffectRules.IsDependencyPrefix(modifier) ||
                !ChaosOperationExecutor.DamageModifierSharesResolution(ops, i, index)) continue;
            if (modifier.RuntimeSpec?.Values.Any(v => v.Source is not ("fixed" or "energy_x" or "star_x")) != false) return null;
            if (modifier.Template is "R:DamageUpWhenDrawn" or "R:CostDownWhenDrawn") continue;
            var step = CompileStep(card, ops, i, null);
            if (step == null) return null;
            if (step.Kind != DirectKind.Modifier) continue;
            int parent = modifier.Parameters.GetValueOrDefault("triggerIndex", -1);
            if (parent >= 0 && ops[parent].Scope == OperationScope.ConditionalTrigger &&
                (ops[parent].RuntimeSpec?.Condition != null || IsModifierRepeat(ops[parent])))
            {
                var gate = CompileStep(card, ops, parent, null);
                if (gate?.Kind is not (DirectKind.Condition or DirectKind.Repeat)) return null;
                steps[parent] = gate;
                step = step with { Parent = parent };
            }
            if (i > 0 && CardEffectRules.IsMultiplicativeDependencyPrefix(ops[i - 1]) &&
                CardEffectRules.IsLegalDependencyPayoff(ops[i - 1], modifier) &&
                (CardEffectRules.IsRepeatableDependencyModifier(modifier) || CardEffectRules.IsDependencyCountRepeatModifier(modifier)))
            {
                var prefix = CompileStep(card, ops, i - 1, null);
                if (prefix?.Kind != DirectKind.Prefix) return null;
                steps[i - 1] = prefix;
                step = step with { Dependency = i - 1 };
            }
            steps[i] = step;
        }
        return new(amount, index, plan);
    }

    internal static bool TryPreviewFirstDamage(in CombatHotState s, HotRules rules, in HotCard card, HotCardDef def, out int damage)
    {
        damage = 0;
        if (!ChaosHotImport.CanPreview(def, card.UpgradeLevel) || !Previews.TryGetValue(def, out var forms)) return false;
        var preview = View(def,in card) is { } bound ? bound.Attack : card.UpgradeLevel == 0 ? forms.Base : forms.Upgraded;
        if (preview == null) return false;
        if (preview.DamageIndex < 0) return true;
        var (energy,stars) = ChaosInstanceGrowth.GetPayment(def,in card);
        if (preview.Plan.DoubleXThreshold > 0)
        {
            if (energy >= preview.Plan.DoubleXThreshold) energy = checked(2 * energy);
            if (stars >= preview.Plan.DoubleXThreshold) stars = checked(2 * stars);
        }
        damage = checked(preview.Amount.Resolve(energy,stars) + ChaosInstanceGrowth.Damage(def,in card) + ChaosInstanceGrowth.Operation(def,in card,preview.DamageIndex));
        int hits = 1;
        ModifyDamage(in s, rules, in card, default, preview.Plan, preview.DamageIndex, -1, false, false, energy, stars, 0, ref damage, ref hits,
            firstPlay:(card.Flags & HotCardFlags.FetchPlayedThisTurn) == 0);
        return true;
    }
}
