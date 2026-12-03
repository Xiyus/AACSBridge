using AutoAnthony;
using ChaosCardGenerator;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosChoices
{
    internal static bool TryCompileScaled(GeneratedCard card, bool upgraded, int index,
        IReadOnlyList<GeneratorOperation> operations, GeneratorOperation fixedOp, DirectValue value, bool triggered, out ChaosChoiceStep step)
    {
        var ordinary = operations.ToArray();
        ordinary[index] = fixedOp;
        bool ok = triggered ? TryCompileTriggered(card, upgraded, index, ordinary, out step) :
            TryCompile(card, upgraded, index, ordinary, out step);
        if (!ok || step.Effect == ChaosChoiceEffect.None) return false;
        step = step with { Operation = operations[index], DynamicCount = value };
        return true;
    }

    internal static ChaosChoiceStep ResolveAmount(ChaosChoiceStep step, int energyX, int starX, int multiplier)
    {
        if (step.Operation is not { } op) return step with { Count = checked((step.DynamicCount?.Resolve(energyX, starX) ?? step.Count) * multiplier) };
        if (multiplier == 1 && step.DynamicCount == null) return step;
        int printed = step.DynamicCount?.Resolve(energyX, starX) ?? step.Printed;
        // These handlers reread a named runtime value or Card.OperationAmount, after the shared
        // executor has checked that the dependency fired. Its multiplier never enters that value.
        bool readsPrinted = ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template) ||
            op.Template is "I:PlayTopXCards" or "NCR:CreateSoulInDrawX" ||
            op.RuntimeSpec is { Opcode: "exhaust_card", SourceZone: "draw" or "discard", Variant: "selected" } or
                { Opcode: "move_card", SourceZone: "discard", DestinationZone: "hand", Variant: "selected" };
        int amount = checked(printed * (readsPrinted ? 1 : multiplier));
        step = step with { Printed = printed };
        if (step.SlotCount >= 0)
            step = step with { SlotCount = ChaosOperationExecutor.SkipsCardSelectionAtZero(op, printed) ? 0 :
                ChaosOperationExecutor.SelectionCountForEffect(op, printed) };
        int atLeastOne = Math.Max(1, amount);
        int Executable() => ChaosOperationExecutor.ExecutableOperationCount(op, amount);
        return step.Effect switch
        {
            ChaosChoiceEffect.Nightmare => step with { Copies = amount },
            ChaosChoiceEffect.PlaySelected => step with { Copies = Executable(), Count = step.SlotCount >= 0 || Executable() > 0 ? 1 : 0 },
            ChaosChoiceEffect.CloneSelected when op.Template == "N:Create" => step with { Copies = Executable() },
            ChaosChoiceEffect.CloneSelf when op.Template == "N:Create" => step with { Count = Executable() },
            ChaosChoiceEffect.Generate when step.Token.FillHand || step.Random.Pool == ChaosRandomPool.FreePower => step,
            ChaosChoiceEffect.Generate when step.Random.Pool is ChaosRandomPool.ChooseCharacter or ChaosRandomPool.ChooseColorless or ChaosRandomPool.ChooseOtherAttack =>
                step with { Count = ChaosOperationExecutor.GeneratedCardChoiceCandidateCount(amount) },
            ChaosChoiceEffect.Generate when op.Template is "D:CreateDazedInDiscard" or "D:CreateVoidInDiscard" or
                "D:CreateTwoWoundsInDiscard" or "D:CreateSlimeInDiscard" or "D:CreateBurnInDiscard" =>
                step with { Count = ChaosOperationExecutor.ExecutableDerivativeDiscardCount(op, amount) },
            ChaosChoiceEffect.Generate when step.Random.Pool is not (ChaosRandomPool.None or ChaosRandomPool.ShootFree or ChaosRandomPool.Tarot) ||
                op.Template is "N:CreateShiv" or "N:CreateInkShiv" or "NCR:CreateSoulInHand" or "NCR:AddSweepingGazeToHand" or "R:AddDebrisToHand" =>
                step with { Count = Executable() },
            ChaosChoiceEffect.Exhaust when op.Template == "N:Exhaust" && op.RuntimeSpec!.Variant == "selected" =>
                step with { Copies = atLeastOne, Count = step.SlotCount >= 0 ? step.SlotCount : atLeastOne },
            ChaosChoiceEffect.Exhaust when op.Template == "NCR:ExhaustSelectedDrawCard" || op.Template == "N:Exhaust" && op.RuntimeSpec!.Variant == "random" =>
                step with { Count = atLeastOne },
            ChaosChoiceEffect.Exhaust when op.Template == "CL:ExhaustUpToHandCards" => step with { Count = amount },
            ChaosChoiceEffect.ExhaustReferenced => step with { Copies = atLeastOne },
            ChaosChoiceEffect.Transform when op.Template is "I:ProxyAtomic_Charge" or "I:ProxyAtomic_Seance" or "I:ProxyAtomic_Begone" =>
                step with { Count = atLeastOne },
            ChaosChoiceEffect.Transform when op.Template is "F:TransformHandToTheShot" or "F:TransformSadnessToJoy" => step with { Count = amount },
            ChaosChoiceEffect.TransformRandom => step with { Count = step.SlotCount >= 0 ? step.SlotCount : amount },
            ChaosChoiceEffect.ToHandIfSpace when op.Template is "I:ProxyAtomic_Dredge" or "N:MoveDiscardCardToHand" ||
                op.RuntimeSpec is { Opcode: "move_card", SourceZone:"discard", DestinationZone:"hand", Variant:"selected" } =>
                step with { Count = atLeastOne },
            ChaosChoiceEffect.ToDrawTop when op.Template is "R:PutSelectedHandCardsOnDraw" or "R:PutSelectedHandCardOnDraw" =>
                step with { Count = ChaosOperationExecutor.SelectionCountForEffect(op, amount) },
            ChaosChoiceEffect.ToDrawTop when op.Template == "F:DiscardToDrawTop" => step with { Count = amount },
            ChaosChoiceEffect.ToDiscard => step with { Count = atLeastOne },
            ChaosChoiceEffect.RandomDrawOffer => step with { Count = Math.Min(4, amount) },
            ChaosChoiceEffect.Transfigure => step with { Copies = atLeastOne },
            ChaosChoiceEffect.HiddenGem or ChaosChoiceEffect.BeatDown or ChaosChoiceEffect.Catastrophe => step with { Count = atLeastOne },
            ChaosChoiceEffect.EvokeFirst or ChaosChoiceEffect.EvokeLast => step with { Count = ChaosOperationExecutor.OrbEvokeRepeatCount(op, amount) },
            ChaosChoiceEffect.Upgrade when step.Pick == ChaosPick.Shuffled => step with { Count = amount },
            ChaosChoiceEffect.Discard when step.Pick != ChaosPick.All => step with { Count = amount },
            ChaosChoiceEffect.Generate or ChaosChoiceEffect.PlayTopSequential or ChaosChoiceEffect.PlayRandomAttack or ChaosChoiceEffect.PlayCheapest or
                ChaosChoiceEffect.DrawDiscardNonZero or ChaosChoiceEffect.DrawRetain or ChaosChoiceEffect.ReduceAttackCost or ChaosChoiceEffect.LookChooseDiscard or
                ChaosChoiceEffect.ToHandTop or ChaosChoiceEffect.TransformToCopy or ChaosChoiceEffect.Channel or ChaosChoiceEffect.EvokeAll or
                ChaosChoiceEffect.PassiveFirst or ChaosChoiceEffect.AddSlots or ChaosChoiceEffect.RemoveSlots => step with { Count = amount },
            // All remaining handlers have a fixed number of selected or affected instances, including
            // all-pile operations and passives whose repeats come exclusively from the upgrade plan.
            _ => step
        };
    }
}
