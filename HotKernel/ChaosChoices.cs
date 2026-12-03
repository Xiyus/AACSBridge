using global::AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal enum ChaosChoiceEffect
{
    None, Discard, DiscardAndRedraw, Exhaust, ExhaustReferenced, Upgrade, ToHand, ToHandIfSpace, ToHandTop,
    ToDrawTop, ToDiscard, Retain, Ethereal, SlyThisTurn, DrawToFull, ExhaustStatuses, ExhaustShoot, Generate, Transform,
    CloneSelf, CloneSelfFree, CloneSelected, FreeHand, ReduceAttackCost, LookChooseDiscard,
    PlayTop, PlayTopSequential, PlayTopExhaust, PlayRandomAttack, PlaySelected, PlayCheapest, PlayExhausted,
    EventPlay, EventUpgrade, EventToHand, EventToDraw, EventClone, ShuffleAll, DrawUntilNonAttack, DrawDiscardNonZero,
    DrawRetain, PlayMelodies, Transfigure, HiddenGem, BeatDown, Catastrophe, RecoverToken, TransformRandom, TransformToCopy,
    ReturnSource, DrawSource, ReturnSourceNow, PlaySourceCard, Nightmare, AfterPlaySadness, RandomDrawOffer, RecoverZeroCost, Channel, EvokeFirst, EvokeLast,
    EvokeAll, PassiveFirst, PassiveMatching, PassiveLightningAtTarget, AddSlots, RemoveSlots, DrawPerOrbType
}

internal enum ChaosPick { Exact, Optional, All, First, Random, Shuffled }
internal enum ChaosFilter { Any, Attack, Skill, PlayableSkill, SkillWithoutSly, NonAttack, Status, Upgradable, Shoot, Sadness, WithoutRetain, WithoutEthereal, Colorless }

internal readonly record struct ChaosChoiceStep(ChaosChoiceEffect Effect, int Count = 1,
    HotPileKind Source = HotPileKind.Hand, ChaosPick Pick = ChaosPick.Exact,
    ChaosFilter Filter = ChaosFilter.Any, HotOrbId Orb = HotOrbId.None, ChaosFixedCard Token = default,
    int Copies = 1, ChaosRandomBatch Random = default, DirectValue? DynamicCount = null, bool RecordExhaust = false, bool ReadAttackDamage = false,
    GeneratorOperation? Operation = null, int Printed = 0, int SlotCount = 0, int Index = -1, int Parent = -1);

internal static partial class ChaosChoices
{
    internal static bool IsSelectorMarker(GeneratorOperation op)
    {
        if (op.Template is not ("N_SELECT_HAND_CARD" or "N_SELECT_HAND_ATTACK")
            || op.RuntimeSpec is not { SchemaVersion: 1, Values.Count: 0, Trigger: null, Condition: null } spec
            || op.Scope != OperationScope.NonTargeted || op.RequiresSingleTarget || op.CardTargetSlot is not null
            || op.OrbOutputId is not null || op.OrbSourceId is not null || HasDerivative(op)
            || op.Parameters.Keys.Any(k => k is not ("slotIndex" or "triggerIndex")) ||
            !op.Parameters.TryGetValue("slotIndex", out int slot) || slot is <= 0 or > byte.MaxValue)
            return false;
        if (!ChaosEffectContract.MethodMatches("Generator.GeneratedHandSelection")) return false;
        var expected = OperationRuntimeSpecCompiler.GeneratedHandSelection(op.Template == "N_SELECT_HAND_ATTACK");
        return ChaosEffectOperands.Same(spec, expected) && spec.Values.SequenceEqual(expected.Values);
    }

    private static bool HasDerivative(GeneratorOperation op) =>
        op.DerivativeId is not null || op.DerivativeEnchantmentId is not null || op.DerivativeEnchantmentAmount.HasValue;

    internal static bool IsGeneratedUpgradeShape(GeneratedCard card, int index, GeneratorOperation upgraded)
    {
        var original = card.Operations[index];
        if (original.RuntimeSpec == null || upgraded.RuntimeSpec == null || !ChaosHotCompiler.IsCatalogShape(original) ||
            original.Template != upgraded.Template || original.Scope != upgraded.Scope || original.RequiresSingleTarget != upgraded.RequiresSingleTarget ||
            !CanChooseExhaust(original) || card.Upgrade?.Effects.Any(e => e.OperationIndex == index && e.Kind == CardUpgradeKind.ChooseExhaust) != true)
            return false;
        if (!ChaosEffectContract.MethodMatches("Generator.AsSelectedExhaust")) return false;
        var expected = OperationRuntimeSpecCompiler.AsSelectedExhaust(original.RuntimeSpec);
        return ChaosEffectOperands.Same(upgraded.RuntimeSpec, expected);
    }

    private static bool CanChooseExhaust(GeneratorOperation op) =>
        op.Template == "N:Exhaust" && op.RuntimeSpec?.Variant == "random" ||
        op.Template == "I:ExhaustRandomAttack" && op.RuntimeSpec?.Variant == "i_exhaustrandomattack";

    internal static bool TryCompile(GeneratedCard card, bool upgraded, int index,
        IReadOnlyList<GeneratorOperation> operations, out ChaosChoiceStep step, bool triggered = false)
    {
        if (!TryCompileCore(card, upgraded, index, operations, out step, triggered)) return false;
        step = WithOperation(step, operations, index);
        return true;
    }

    private static bool TryCompileCore(GeneratedCard card, bool upgraded, int index,
        IReadOnlyList<GeneratorOperation> operations, out ChaosChoiceStep step, bool triggered)
    {
        step = default;
        var op = operations[index];
        if (IsSelectorMarker(op))
        {
            var slot = $"card{op.Parameters["slotIndex"]}";
            return operations.Count(o => IsSelectorMarker(o) && o.Parameters["slotIndex"] == op.Parameters["slotIndex"]) == 1 &&
                !operations.Take(index).Any(o => o.CardTargetSlot == slot) && operations.Skip(index + 1).Any(o => o.CardTargetSlot == slot);
        }
        if (op.RuntimeSpec is not { SchemaVersion: 1, Trigger: null, Condition: null } spec
            || op.Parameters.Any(p => p.Key != "triggerIndex" || p.Value < 0 || p.Value >= index)
            || (spec.Target == "selected_enemy" || CardEffectRules.RequiresSingleEnemyTarget(op)) &&
                !triggered && !CardEffectRules.UsesExplicitRandomEnemyTarget(op) && card.Target != TargetMode.SingleEnemy
            || op.OrbSourceId is { } src && (!OrbSlotCatalog.UsesSource(op.Template) || !OrbSlotCatalog.IsKnownId(src))
            || op.OrbOutputId is { } dst && (!OrbSlotCatalog.UsesOutput(op.Template) || !OrbSlotCatalog.IsKnownId(dst)))
            return false;
        if (op.Template is "I:PlayTopXCards" or "NCR:CreateSoulInDrawX" && op.CardTargetSlot == null &&
            spec.Values is [{ Id: "amount", Source: "energy_x", BaseValue: 0 } variable] && card.Cost == -1 &&
            variable.Offset is >= -short.MaxValue and <= short.MaxValue)
        {
            if (op.Template == "NCR:CreateSoulInDrawX")
            {
                if (!TryCompileDerivative(card, upgraded, index, op, 0, ChaosFilter.Any, out step)) return false;
            }
            else if (HasDerivative(op)) return false;
            else step = new(ChaosChoiceEffect.PlayTopSequential);
            step = step with { DynamicCount = new DirectValue(variable.Offset, EnergyX: true) };
            return true;
        }
        if (spec.Values.Any(v => v.Source != "fixed" || v.BaseValue is < 0 or > short.MaxValue ||
            (long)v.BaseValue + v.Offset is < 0 or > short.MaxValue)) return false;
        int amount = PrintedAmount(op);
        if (ChaosPileEffects.Handles(op))
        {
            step = ChaosPileEffects.Bind(spec, amount);
            return true;
        }
        if (IsFixedProducer(op.Template) || IsFixedTransform(op.Template) || op.Template is "I:PlayExhaustedShivsAtTarget" or "R:PutKingsSwordInHand")
        {
            var transformFilter = ChaosFilter.Any;
            if (op.CardTargetSlot != null && (op.Template is not ("I:ProxyAtomic_Begone" or "I:ProxyAtomic_Guards") ||
                !TrySelectorFilter(operations, index, op, out transformFilter))) return false;
            return TryCompileDerivative(card, upgraded, index, op, amount, transformFilter, out step);
        }
        if (HasDerivative(op)) return false;
        if (ChaosRandomGeneration.TryCompile(card, upgraded, index, op, amount, out step)) return true;
        if (op.CardTargetSlot == "thisCard" && op.Template is "CL:ReturnThisToHand" or "R:ReturnThisToHand" or "R:PutThisOnDraw")
        {
            step = new(op.Template switch { "CL:ReturnThisToHand" => ChaosChoiceEffect.ReturnSourceNow,
                "R:PutThisOnDraw" => ChaosChoiceEffect.DrawSource, _ => ChaosChoiceEffect.ReturnSource });
            return true;
        }
        if ((op.CardTargetSlot is null or "thisCard") && (op.Template is "D:CreateZeroCostCopyInDiscard" or "NCR:CreateCopyInDiscard" ||
            op.Template == "N:Create" && spec.Opcode == "create_copy" && spec.Variant == "this_card" && spec.DestinationZone == "discard"))
        {
            step = new(op.Template == "D:CreateZeroCostCopyInDiscard" ? ChaosChoiceEffect.CloneSelfFree : ChaosChoiceEffect.CloneSelf,
                op.Template == "N:Create" ? ChaosOperationExecutor.ExecutableOperationCount(op, amount) : 1);
            return true;
        }
        var filter = ChaosFilter.Any;
        if (op.CardTargetSlot is not null)
        {
            if (!TrySelectorFilter(operations, index, op, out filter)) return false;
            if (op.Template is not ("CL:PutSelectedHandCardOnDrawTop" or "R:PutSelectedHandCardsOnDraw"
                or "R:PutSelectedHandCardOnDraw" or "D:ExhaustSelectedHandCard" or "NCR:AddRetainToSelectedHandCard"
                or "NCR:AddVoidToSelectedHandCard" or "R:CopySelectedColorlessCard" or "R:PlaySelectedSkillMultipleTimes" or "I:UpgradeThatCard"
                or "I:CopySelectedCardNextTurn" or "CL:TransformSelectedHandCards" or "I:PlayAtRandomEnemy" or "D:ReturnEventCardToHand" or "CL:PutEventCardOnDrawTop") &&
                !(op.Template == "N:Exhaust" && spec.Variant is "selected" or "referenced") &&
                !(op.Template == "N:Move" && spec.Variant == "random") &&
                !(op.Template == "N:Create" && spec.Opcode == "create_copy" && spec.Variant is "referenced_card" or "referenced_attack" && spec.DestinationZone is "hand" or "discard"))
                return false;
        }
        bool bound = op.CardTargetSlot is not null;
        int atLeastOne = Math.Max(1, amount);
        bool selectAll = upgraded && card.Upgrade?.Effects.Any(e =>
            e.Kind == CardUpgradeKind.SelectAllCards && e.OperationIndex == index) == true;
        if (selectAll && op.Template != "I:Upgrade") return false;
        int passiveRepeats = 1;
        if (upgraded && card.Upgrade is { } plan && op.Template is "D:TriggerDarkPassives" or "D:TriggerLightningPassivesAtTarget")
        {
            long repeats = 1 + plan.Effects.Where(e => e.Kind == CardUpgradeKind.RepeatOperation && e.OperationIndex == index)
                .Sum(e => (long)e.Delta.GetValueOrDefault());
            if (repeats > short.MaxValue) return false;
            passiveRepeats = (int)Math.Max(1, repeats);
        }

        step = (op.Template, spec.Variant) switch
        {
            ("N:Discard", "selected") => new(ChaosChoiceEffect.Discard, amount),
            ("N:DiscardAll", "all") => new(ChaosChoiceEffect.Discard, Pick: ChaosPick.All),
            ("I:DiscardHandDrawSame", _) => new(ChaosChoiceEffect.DiscardAndRedraw, Pick: ChaosPick.All),
            ("I:FreeHandThisTurn", _) => new(ChaosChoiceEffect.FreeHand),
            ("D:ShuffleAllUnexhaustedIntoDraw", _) => new(ChaosChoiceEffect.ShuffleAll),
            ("D:DrawAndDiscardNonZero", _) => new(ChaosChoiceEffect.DrawDiscardNonZero, amount),
            ("D:ReturnZeroCostDiscardToHand", _) => new(ChaosChoiceEffect.RecoverZeroCost),
            ("CL:ChooseFromRandomDrawCards", _) => new(ChaosChoiceEffect.RandomDrawOffer,
                Math.Min(4, ChaosOperationExecutor.ExecutableGeneratedCardCount(amount)), HotPileKind.Draw),
            ("I:DrawWithRetain", _) => new(ChaosChoiceEffect.DrawRetain, amount),
            ("I:DrawUntilNonAttack", _) => new(ChaosChoiceEffect.DrawUntilNonAttack),
            ("I:CopySelectedCardNextTurn", _) => new(ChaosChoiceEffect.Nightmare, Copies: amount, Filter: filter),
            ("I:PlayAtRandomEnemy", _) => new(ChaosChoiceEffect.EventPlay),
            ("D:ReturnEventCardToHand", _) => new(ChaosChoiceEffect.EventToHand),
            ("CL:PutEventCardOnDrawTop", _) => new(ChaosChoiceEffect.EventToDraw),
            ("I:ProxyAtomic_Dredge", _) => new(ChaosChoiceEffect.ToHandIfSpace, atLeastOne, HotPileKind.Discard),
            ("I:ProxyAtomic_Transfigure", _) => new(ChaosChoiceEffect.Transfigure, Copies: atLeastOne),
            ("CL:ProxyAtomic_HiddenGem", _) => new(ChaosChoiceEffect.HiddenGem, atLeastOne),
            ("CL:ProxyAtomic_BeatDown", _) => new(ChaosChoiceEffect.BeatDown, atLeastOne),
            ("CL:ProxyAtomic_Catastrophe", _) => new(ChaosChoiceEffect.Catastrophe, atLeastOne),
            ("F:PlayMelodyCards", _) => new(ChaosChoiceEffect.PlayMelodies, FoolMelodySubset.Mask(op)),
            ("F:TransformSadnessToCopy", _) => new(ChaosChoiceEffect.TransformToCopy, amount, Pick: ChaosPick.Random, Filter: ChaosFilter.Sadness),
            ("F:TransformThisToSadness", _) => new(ChaosChoiceEffect.AfterPlaySadness),
            ("R:ReturnThisToHand", _) => new(ChaosChoiceEffect.ReturnSource),
            ("R:PutThisOnDraw", _) => new(ChaosChoiceEffect.DrawSource),
            ("CL:ReturnThisToHand", _) => new(ChaosChoiceEffect.ReturnSourceNow),
            ("CL:TransformSelectedHandCards", _) => new(ChaosChoiceEffect.TransformRandom,
                bound ? ChaosOperationExecutor.SelectionCountForEffect(op, amount) : amount, Filter: filter),
            ("I:GrantSlyToHandSkillThisTurn", _) => new(ChaosChoiceEffect.SlyThisTurn, Filter: ChaosFilter.SkillWithoutSly),
            ("CL:PlayTopDrawCard", _) => new(ChaosChoiceEffect.PlayTop),
            ("I:PlayTopCardAndExhaust", _) => new(ChaosChoiceEffect.PlayTopExhaust),
            ("I:PlayTopXCards", _) when spec.Values is [{ Id: "amount" }] => new(ChaosChoiceEffect.PlayTopSequential, amount),
            ("I:AutoPlayRandomAttackFromHand", _) => new(ChaosChoiceEffect.PlayRandomAttack, ChaosOperationExecutor.RandomHandAutoplayLimit(amount)),
            ("D:AutoPlayRandomAttackFromDraw", _) => new(ChaosChoiceEffect.PlayRandomAttack, ChaosOperationExecutor.RandomDrawAutoplayLimit(amount), HotPileKind.Draw),
            ("F:PlayCheapest", _) => new(ChaosChoiceEffect.PlayCheapest, amount),
            ("R:PlaySelectedSkillMultipleTimes", _) => new(ChaosChoiceEffect.PlaySelected,
                bound || ChaosOperationExecutor.ExecutableOperationCount(op, amount) > 0 ? 1 : 0,
                Filter: filter == ChaosFilter.Attack ? filter : ChaosFilter.PlayableSkill, Copies: ChaosOperationExecutor.ExecutableOperationCount(op, amount)),
            ("N:ReduceHandAttackCostUntilPlayed", "reduce_until_played") => new(ChaosChoiceEffect.ReduceAttackCost, amount),
            ("R:CopySelectedColorlessCard", _) => new(ChaosChoiceEffect.CloneSelected,
                Filter: filter == ChaosFilter.Attack ? filter : ChaosFilter.Colorless),
            ("N:Create", "referenced_card" or "referenced_attack") => new(ChaosChoiceEffect.CloneSelected,
                Filter: filter, Copies: ChaosOperationExecutor.ExecutableOperationCount(op, amount)),
            ("N:Exhaust", "selected") => new(ChaosChoiceEffect.Exhaust, bound ? 1 : atLeastOne, Filter: filter, Copies: atLeastOne),
            ("N:Exhaust", "referenced") => new(ChaosChoiceEffect.ExhaustReferenced, Filter: filter, Copies: atLeastOne),
            ("N:Exhaust", "random") => new(ChaosChoiceEffect.Exhaust, atLeastOne, Pick: ChaosPick.Random,
                Filter: spec.CardFilter == "attack" ? ChaosFilter.Attack : ChaosFilter.Any),
            ("N:Exhaust", "all") => new(ChaosChoiceEffect.Exhaust, Pick: ChaosPick.All,
                Filter: spec.CardFilter == "non_attack" ? ChaosFilter.NonAttack : ChaosFilter.Any),
            ("I:ExhaustRandomAttack", "i_exhaustrandomattack") =>
                new(ChaosChoiceEffect.Exhaust, Pick: ChaosPick.Random, Filter: ChaosFilter.Attack),
            ("I:ExhaustRandomAttack", "i_exhaustselectedattack") => new(ChaosChoiceEffect.Exhaust, Filter: ChaosFilter.Attack),
            ("CL:ExhaustUpToHandCards", _) => new(ChaosChoiceEffect.Exhaust, amount, Pick: ChaosPick.Optional),
            ("D:ExhaustSelectedHandCard", _) when bound => new(ChaosChoiceEffect.Exhaust, Filter: filter),
            ("NCR:ExhaustSelectedDrawCard", _) => new(ChaosChoiceEffect.Exhaust, atLeastOne, HotPileKind.Draw),
            ("F:ExhaustSadness", _) => new(ChaosChoiceEffect.Exhaust, Pick: ChaosPick.All, Filter: ChaosFilter.Sadness),
            ("F:ExhaustShoot", _) => new(ChaosChoiceEffect.ExhaustShoot),
            ("F:TransformHandToTheShot", _) => new(ChaosChoiceEffect.Transform, amount, Token: new(HotCustomCardId.TheShot,
                HotPileKind.Hand, upgraded && card.Upgrade?.Effects.Any(e => e.OperationIndex == index && e.Kind == CardUpgradeKind.UpgradeReferencedCards) == true, 0, false, false)),
            ("F:LookChooseDiscard", _) => new(ChaosChoiceEffect.LookChooseDiscard, amount, HotPileKind.Draw),
            ("D:ExhaustAllStatuses", _) => new(ChaosChoiceEffect.ExhaustStatuses),
            ("I:Upgrade", _) => new(ChaosChoiceEffect.Upgrade, Pick: selectAll ? ChaosPick.All : ChaosPick.Exact, Filter: ChaosFilter.Upgradable),
            ("I:UpgradeThatCard", _) => new(ChaosChoiceEffect.Upgrade, Filter: filter),
            ("F:UpgradeRandomHand", _) => new(ChaosChoiceEffect.Upgrade, amount, Pick: ChaosPick.Shuffled, Filter: ChaosFilter.Upgradable),
            ("NCR:UpgradeRandomDiscardCards", _) => new(ChaosChoiceEffect.Upgrade, amount, HotPileKind.Discard, ChaosPick.Shuffled, ChaosFilter.Upgradable),
            ("N:Move", "random") => new(ChaosChoiceEffect.ToHandIfSpace, 1, HotPileKind.Discard, ChaosPick.Random, ChaosFilter.Attack),
            ("N:Move", "selected") or ("R:MoveDiscardCardToDrawTop", _) =>
                new(ChaosChoiceEffect.ToDrawTop, 1, HotPileKind.Discard),
            ("N:MoveDiscardCardToHand", _) => new(ChaosChoiceEffect.ToHandIfSpace, atLeastOne, HotPileKind.Discard),
            ("D:MoveDiscardCardToHand", _) or ("NCR:MoveDiscardCardToHand", _) => new(ChaosChoiceEffect.ToHandIfSpace, 1, HotPileKind.Discard),
            ("CL:ChooseDrawCardToHand", _) => new(ChaosChoiceEffect.ToHand, 1, HotPileKind.Draw),
            ("CL:MoveSelectedAttackDrawToHand", _) => new(ChaosChoiceEffect.ToHand, 1, HotPileKind.Draw, Filter: ChaosFilter.Attack),
            ("CL:MoveSelectedSkillDrawToHand", _) => new(ChaosChoiceEffect.ToHand, 1, HotPileKind.Draw, Filter: ChaosFilter.Skill),
            ("R:PutSelectedHandCardsOnDraw", _) or ("R:PutSelectedHandCardOnDraw", _) =>
                new(ChaosChoiceEffect.ToDrawTop, ChaosOperationExecutor.SelectionCountForEffect(op, amount), Filter: filter),
            ("CL:PutSelectedHandCardOnDrawTop", _) when bound => new(ChaosChoiceEffect.ToDrawTop, Filter: filter),
            ("R:DiscardTopOfDraw", _) => new(ChaosChoiceEffect.ToDiscard, atLeastOne, HotPileKind.Draw, ChaosPick.First),
            ("F:DiscardToDrawTop", _) => new(ChaosChoiceEffect.ToDrawTop, amount, HotPileKind.Discard),
            ("F:DrawShootToHand", _) => new(ChaosChoiceEffect.ToHandTop, amount, HotPileKind.Draw, Filter: ChaosFilter.Shoot),
            ("F:DiscardShootToHand", _) => new(ChaosChoiceEffect.ToHandTop, amount, HotPileKind.Discard, Filter: ChaosFilter.Shoot),
            ("NCR:AddRetainToSelectedHandCard", _) when bound =>
                new(ChaosChoiceEffect.Retain, Filter: filter == ChaosFilter.Attack ? filter : ChaosFilter.WithoutRetain),
            ("NCR:AddVoidToSelectedHandCard", _) when bound =>
                new(ChaosChoiceEffect.Ethereal, Filter: filter == ChaosFilter.Attack ? filter : ChaosFilter.WithoutEthereal),
            ("CL:DrawToFullHand", _) => new(ChaosChoiceEffect.DrawToFull),
            ("D:ChannelLightning" or "D:ChannelFrost" or "D:ChannelDark" or "D:ChannelPlasma" or "D:ChannelGlass" or "D:ChannelRandom", _) =>
                new(ChaosChoiceEffect.Channel, amount, Orb: OrbKind(OrbSlotCatalog.ResolveOutput(op.OrbOutputId, op.Template)!.Id)),
            ("D:EvokeRightmostOrb", _) => new(ChaosChoiceEffect.EvokeFirst, amount),
            ("D:EvokeLeftmostOrb", _) => new(ChaosChoiceEffect.EvokeLast, ChaosOperationExecutor.OrbEvokeRepeatCount(op, amount)),
            ("D:EvokeAllTwice", _) => new(ChaosChoiceEffect.EvokeAll, amount),
            ("D:TriggerRightmostOrbPassive", _) => new(ChaosChoiceEffect.PassiveFirst, amount),
            ("D:TriggerDarkPassives", _) => new(ChaosChoiceEffect.PassiveMatching, passiveRepeats, Orb: OrbKind(OrbSlotCatalog.ResolveSource(op.OrbSourceId, op.Template)!.Id)),
            ("D:TriggerLightningPassivesAtTarget", _) => new(ChaosChoiceEffect.PassiveLightningAtTarget, passiveRepeats, Orb: HotOrbId.Lightning),
            ("D:GainOrbSlots", _) => new(ChaosChoiceEffect.AddSlots, amount),
            ("D:LoseOrbSlots", _) => new(ChaosChoiceEffect.RemoveSlots, amount),
            ("D:DrawPerUniqueOrb", _) => new(ChaosChoiceEffect.DrawPerOrbType),
            _ => default
        };
        if (op.Template is "N:Exhaust" or "D:ExhaustSelectedHandCard" or "I:ExhaustRandomAttack" or "F:ExhaustSadness")
            step = step with { RecordExhaust = true, ReadAttackDamage = op.Template == "I:ExhaustRandomAttack" };
        return step.Effect != ChaosChoiceEffect.None;
    }

    internal static bool TryCompileTriggered(GeneratedCard card, bool upgraded, int index, IReadOnlyList<GeneratorOperation> operations, out ChaosChoiceStep step)
    {
        var op = operations[index];
        step = default;
        if (op.RuntimeSpec is not { SchemaVersion: 1, Condition: null, Trigger: null } spec ||
            !ChaosHotCompiler.IsCatalogShape(op) || op.Parameters.Keys.Any(k => k != "triggerIndex") ||
            op.OrbSourceId != null || op.OrbOutputId != null || HasDerivative(op) ||
            op.CardTargetSlot is not (null or "eventCard") && !(op.CardTargetSlot == "thisCard" && op.Template is "R:PlayThisCard" or "I:PlayThisCard"))
            return TryCompile(card, upgraded, index, operations, out step, triggered:true);
        if (spec.Values.Any(v => v.Source != "fixed" || v.BaseValue is < 0 or > short.MaxValue ||
            (long)v.BaseValue + v.Offset is < 0 or > short.MaxValue)) return false;
        step = op.Template switch
        {
            "I:PlayThisCard" or "R:PlayThisCard" => new(ChaosChoiceEffect.PlaySourceCard),
            _ => default
        };
        if (step.Effect == ChaosChoiceEffect.None) return TryCompile(card, upgraded, index, operations, out step, triggered:true);
        step = WithOperation(step, operations, index);
        return true;
    }

    private static bool TrySelectorFilter(IReadOnlyList<GeneratorOperation> operations, int index, GeneratorOperation op, out ChaosFilter filter)
    {
        filter = ChaosFilter.Any;
        if (op.CardTargetSlot is not { } binding || op.Parameters.Keys.Any(k => k != "triggerIndex")) return false;
        var selector = ChaosOperationExecutor.CardSelectorForSlot(operations, binding);
        if (selector == null) return binding is "eventCard" or "movedCard" ||
            op.Parameters.TryGetValue("triggerIndex", out int parent) && (uint)parent < index &&
            operations[parent].Template is "C:forEach" or "C:forEachExhaustedCard" or "C:forEachExhaustedNonAttack" or "D:ForEachExhaustedStatus";
        if (!IsSelectorMarker(selector) || !operations.Take(index).Contains(selector)) return false;
        if (selector.Template == "N_SELECT_HAND_ATTACK") filter = ChaosFilter.Attack;
        return true;
    }

    // None represents AA's random output. For a source it never matches any concrete orb.
    private static HotOrbId OrbKind(string slot) => slot switch
    {
        "lightning" => HotOrbId.Lightning, "frost" => HotOrbId.Frost, "dark" => HotOrbId.Dark,
        "plasma" => HotOrbId.Plasma, "glass" => HotOrbId.Glass, "random" => HotOrbId.None,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };
}
