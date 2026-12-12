using System.Text;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Models;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    // Snapshot IDs are local to one frozen definition. Search siblings share immutable values;
    // each HotPower carries its own ID, never a mutable per-instance object.
    private sealed record Frame(string Counters = "", string Uses = "", short X = 0, int TargetId = -1, int Rule = 0,
        int Activation = -1, int StarX = 0, string Growth = "", int Snapshot = 0, int? SpecialXOverride = null,
        int PaidMelodies = 0, ushort ShotUid = 0, int ShotAttack = 0);

    private static int Value(string values, int root) => (uint)root >= values.Length ? 0 : values[root] == char.MaxValue ? -1 : values[root];
    private static string Set(string values, int root, int value)
    {
        if (Value(values, root) == value) return values;
        if (value is < -1 or >= char.MaxValue) throw new HotCapacityExceededException("AA counter exceeds the captured range");
        char[] copy = new char[Math.Max(values.Length, root + 1)];
        values.CopyTo(0, copy, 0, values.Length);
        copy[root] = (char)(value < 0 ? char.MaxValue : value);
        return new string(copy).TrimEnd('\0');
    }

    private static Forms Form(in HotPower p, HotRules rules) => Sources.GetValue(rules.Cards[p.Aux0],
        _ => throw new HotCapacityExceededException("Missing AA power source"));
    internal static ChaosTurnProgram? ProgramFor(in HotPower p, HotRules rules)
    {
        if (p.Aux0 <= 0 || (uint)p.Aux0 >= rules.Cards.Length || p.PowerDefId >= rules.Powers.Length ||
            !IsRegistered(rules.Powers[p.PowerDefId]) || !Sources.TryGetValue(rules.Cards[p.Aux0], out var f)) return null;
        var frame = Read(in p,f);
        return f.Id(frame.Activation)==p.PowerDefId ? f.Program((p.Aux1 & 1)!=0,frame.Activation,frame.Snapshot) : null;
    }
    private static Frame Read(in HotPower p, Forms f) { lock (f.Frames) return f.Frames[p.Aux1 >> 1]; }
    private static void Save(ref HotPower p, Forms f, Frame frame)
    {
        lock (f.Frames)
        {
            if (!f.Ids.TryGetValue(frame, out var id)) { id = f.Frames.Count; f.Ids.Add(frame,id); f.Frames.Add(frame); }
            p.Aux1 = (p.Aux1 & 1) | checked(id << 1);
        }
    }
    internal static int RuleState(in HotPower p, HotRules rules) => Read(in p, Form(in p,rules)).Rule;
    internal static int FirstReplayCount(in HotPower p, HotRules rules)
    {
        var forms = Form(in p, rules);
        var frame = Read(in p, forms);
        bool plus = (p.Aux1 & 1) != 0;
        // AA's first replay reads the printed form, even when the power captured other dynamic values.
        var printed = (plus ? forms.Plus : forms.Base)!.Definition!;
        var effects = forms.Program(plus, frame.Activation)!.Rules!;
        int x = frame.SpecialXOverride ?? (printed.HasStarCostX ? frame.StarX : frame.X);
        int effectiveX = ChaosCardModel.ChaosXValueMultiplier.Apply(printed, x);
        return effects.Where(r => r.Kind == CombatRuleKind.ReplayFirst)
            .Sum(r => Math.Max(1, checked(r.Amount + (r.ReplayUsesX ? effectiveX : 0))));
    }
    internal static int Remaining(in HotPower p, HotRules rules, int root) => Value(Read(in p,Form(in p,rules)).Counters,root);
    internal static void SetRuleState(ref HotPower p, HotRules rules, int value)
    {
        var f = Form(in p,rules);
        Save(ref p,f,Read(in p,f) with { Rule = value });
    }
    // Each operation owns a non-negative Int32 damage increment. A value string gives the
    // immutable frame a structural key without placing mutable arrays in a search state.
    private static int GrowthAt(string growth,int op)
    {
        int lo = 2*op;
        if (lo<0 || lo>=growth.Length) return 0;
        return growth[lo] | (lo+1<growth.Length ? growth[lo+1]<<16 : 0);
    }
    private static string WithGrowth(string growth,int op,int amount)
    {
        if (amount<=0) return growth;
        int value = ChaosCompositePower.AdvanceRollingDamage(GrowthAt(growth,op),amount);
        var copy = new char[Math.Max(growth.Length,2*op+2)];
        growth.CopyTo(0,copy,0,growth.Length);
        copy[2*op]=(char)value;
        copy[2*op+1]=(char)(value>>16);
        return new string(copy).TrimEnd('\0');
    }
    internal static int RollingDamage(in CombatHotState s, HotRules rules, int identity, int op)
    {
        int index=Instance(in s,rules,identity);
        return index>=0 ? GrowthAt(Read(in s.Powers[index],Form(in s.Powers[index],rules)).Growth,op) : 0;
    }
    internal static void AddRollingDamage(ref CombatHotState s, HotRules rules,int identity,int op,int amount)
    {
        int index=Instance(in s,rules,identity);
        if(index<0) return;
        ref var power=ref s.Powers[index];
        var forms=Form(in power,rules);
        var frame=Read(in power,forms);
        Save(ref power,forms,frame with { Growth=WithGrowth(frame.Growth,op,amount) });
    }

    private static IEnumerable<ChaosTurnProgram> WithChildren(ChaosTurnProgram turn) =>
        turn.Nodes().Concat(turn.Nested?.Values.SelectMany(n=>n.Nodes()) ?? []);

    internal static void CapturePilePayment(HotRules rules, ref HotCard card, int energySpent, int starsSpent)
    {
        if ((card.Flags & (HotCardFlags.CostsX | HotCardFlags.HasStarCostX)) == 0) return;
        int energy = (card.Flags & HotCardFlags.CostsX) == 0 ? 0 :
            HotCombatEngine.ResolveCoreEnergyX(rules, energySpent > 0 ? checked((short)energySpent) : card.CapturedEnergy);
        int stars = (card.Flags & HotCardFlags.HasStarCostX) == 0 ? 0 : HotCombatEngine.ResolveCoreStarX(rules,starsSpent);
        ChaosInstanceGrowth.SetPayment(rules.Cards[card.CardDefId],ref card,energy,stars);
    }

    internal static void Arm(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card, int energySpent = 0, int targetEnemySlot = -1, int? starsSpent = null)
    {
        if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
        ushort id = rules.Cards[card.CardDefId].CanonicalDefId;
        var f = Sources.GetValue(rules.Cards[id], _ => throw new HotCapacityExceededException("Missing AA scheduled definition"));
        var turn = (card.UpgradeLevel == 0 ? f.Base : f.Plus) ?? throw new HotCapacityExceededException("Missing AA scheduled form");
        if (turn.Root < 0 && turn.Rules == null) return;
        int index=card.CardUid==0 ? -1 : HotCombatEngine.FindCardIndexByUidAnyPile(in s,card.CardUid);
        var current=index>=0 ? s.Cards[index] : card;
        bool plus=card.UpgradeLevel>0;
        int snapshot=BindSnapshot(f,plus,CapturePrinted(f,plus,in current,rules),rules.GetPowerDefId);
        turn=f.Program(plus,-1,snapshot)!;
        var initial = new Frame(Rule:ChaosCombatRules.InitialState(turn.Rules),Snapshot:snapshot);
        if (WithChildren(turn).Any(n => n.DrawsCapturedX))
        {
            if ((card.Flags & HotCardFlags.CostsX) == 0 || energySpent > short.MaxValue)
                throw new HotCapacityExceededException($"Invalid scheduled AA X payment for {rules.Cards[id].Entry} (flags={card.Flags}, energySpent={energySpent})");
            int x = HotCombatEngine.ResolveCoreEnergyX(rules, energySpent > 0 ? (short)energySpent : card.CapturedEnergy);
            initial = initial with { X = checked((short)x) };
        }
        if (WithChildren(turn).Any(n=>n.CapturesStarX))
            initial = initial with { StarX=HotCombatEngine.ResolveCoreStarX(rules,starsSpent ?? scratch.LastStarsSpent) };
        if (WithChildren(turn).Any(n => n.NeedsEnemy) && (uint)targetEnemySlot < s.EnemyCount)
            initial = initial with { TargetId = checked((int)s.Enemies[targetEnemySlot].Vital.CombatId) };
        ArmInstance(ref s,ref cold,rules,scratch,in card,id,f,turn,initial,ignoreArming:true);
    }

    internal static void ArmNested(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard card,int activation,int target,int parentIdentity,int energyX,int starX)
    {
        ushort id=rules.Cards[card.CardDefId].CanonicalDefId;
        var forms=Sources.GetValue(rules.Cards[id],_=>throw new HotCapacityExceededException("Missing AA nested source"));
        var turn=forms.Program(card.UpgradeLevel>0,activation) ?? throw new HotCapacityExceededException("Missing AA nested activation");
        var initial=new Frame(X:checked((short)energyX),StarX:starX,Activation:activation,Rule:ChaosCombatRules.InitialState(turn.Rules));
        int parent=parentIdentity>0 ? Instance(in s,rules,parentIdentity) : -1;
        if(parent>=0)
        {
            var previous=Read(in s.Powers[parent],forms);
            initial=initial with { X=previous.X,StarX=previous.StarX,TargetId=previous.TargetId,Growth=previous.Growth,Snapshot=previous.Snapshot,
                SpecialXOverride=previous.SpecialXOverride };
        }
        else initial=initial with { Snapshot=BindSnapshot(forms,card.UpgradeLevel>0,CapturePrinted(forms,card.UpgradeLevel>0,in card,rules),rules.GetPowerDefId) };
        turn=forms.Program(card.UpgradeLevel>0,activation,initial.Snapshot)!;
        if ((uint)target<s.EnemyCount) initial=initial with { TargetId=checked((int)s.Enemies[target].Vital.CombatId) };
        else if(target<=-2) initial=initial with { TargetId=checked((int)HotCombatEngine.GetCreatureRef(ref s,(byte)(-2-target)).CombatId) };
        ArmInstance(ref s,ref cold,rules,scratch,in card,id,forms,turn,initial,ignoreArming:false);
    }

    private static void ArmInstance(ref CombatHotState s, ref HotColdSidecar? cold,HotRules rules,HotExecScratch scratch,in HotCard card,
        ushort id,Forms f,ChaosTurnProgram turn,Frame initial,bool ignoreArming)
    {
        foreach (var node in turn.Nodes())
        {
            int v = node.Event switch {
                "turns_elapsed" or "next_turns_start" or "next_attack" or "next_attacks_this_turn" => node.Threshold,
                _ => 0
            };
            initial = initial with { Counters = Set(initial.Counters,node.Root,v) };
        }
        if (HotFoolTarot.CountMelodies(in s) == 3 && turn.Nodes().Any(n => n.Event == "all_melodies_gained"))
            initial = initial with { PaidMelodies = HotFoolState.GetMelodyCompletionBit(s.Fool.MelodyResets) };
        ushort powerId=f.Id(initial.Activation);
        if (HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, 0, 0, powerId, 1, isCardSource: true) == 0) return;
        for (int i = s.PowerCount - 1; i >= 0; i--)
        {
            ref var power = ref s.Powers[i];
            if (power.PowerDefId != powerId || power.Aux0 != 0) continue;
            power.Aux0 = id;
            power.Aux1 = card.UpgradeLevel > 0 ? 1 : 0;
            power.AuxCardUid = WithChildren(turn).Any(n => n.UsesSourceCard) || turn.Nested != null ? card.CardUid : (ushort)0;
            power.TargetSlot = byte.MaxValue;
            power.AmountOnTurnStart = NextIdentity(in s,rules);
            if (ignoreArming && (turn.Listeners & HotHookMask.AfterCardPlayed) != 0) power.Flags |= HotPowerFlags.BoolAux;
            Save(ref power,f,initial);
            return;
        }
        throw new HotCapacityExceededException("AA power was not created");
    }

    private static int NextIdentity(in CombatHotState s, HotRules rules)
    {
        Span<bool> used = stackalloc bool[98];
        used.Clear();
        for (int i = 0; i < s.PowerCount; i++)
        {
            var p = s.Powers[i];
            if (IsRegistered(rules.Powers[p.PowerDefId]) && (uint)p.AmountOnTurnStart < used.Length) used[p.AmountOnTurnStart] = true;
        }
        for (int i = 1; i < used.Length; i++) if (!used[i]) return i;
        throw new HotCapacityExceededException("AA power instance capacity exceeded");
    }

    private static bool TrySource(ChaosCompositePower p, out ChaosCardModel source)
    {
        source = null!;
        if (!string.IsNullOrEmpty(p.ProfileId) || !string.IsNullOrEmpty(p.SourceTinkeredDefinitionPayload) ||
            p.Amount != 1 || p._activeTriggers.Count != 0 || !Enum.IsDefined(p.Character) ||
            (uint)p.Slot >= ChaosCardRegistry.TypesFor(p.Character).Count) return false;
        source = (ChaosCardModel)ChaosCardRegistry.Canonical(p.Character, p.Slot);
        var generated = source.Generated;
        if (!ChaosHotCompiler.TryCompile(source, p.SourceUpgraded, out var program, out _) || program.Turns == null) return false;
        int root=p.ActivationRootIndex;
        var turn = root<0 ? program.Turns : program.Turns.Nested?.GetValueOrDefault(root);
        if (turn==null || turn.Root<0 && turn.Rules==null || p.IsDebuffState!=IsDebuff(turn)) return false;
        if (p.Permanent!=turn.Permanent || WithChildren(turn).Any(n=>n.DrawsCapturedX) && p.ResolvedEnergyXValue is <0 or >short.MaxValue) return false;
        var growth=p.RollingDamageGrowth;
        if ((growth.Length&1)!=0) return false;
        for(int i=0;i<growth.Length;i+=2)
            if((uint)growth[i]>=generated.Operations.Count || growth[i+1]<0) return false;
        var ops = p.SourceUpgraded ? CardUpgradeGenerator.GetUpgradedOperations(generated) : generated.Operations;
        var captured = p.CapturedOperationValues;
        if ((captured.Length & 1) != 0) return false;
        for (int i = 0; i < captured.Length; i += 2)
        {
            var index = captured[i];
            if ((uint)index >= ops.Count || i>0 && index<=captured[i-2] ||
                !ChaosOperationVariables.TryGetInitialValue(ops[index], out _) ||
                captured[i+1] < 0 && !IsCapturedBaseDamage(ops[index])) return false;
        }
        return true;
    }

    internal static bool CanImport(ChaosCompositePower power) => TrySource(power, out _);

    private static bool ImportLivePower(Context ctx, PowerModel power, int powerIdx, byte ownerSlot,
        Dictionary<CardModel,ushort> cardToUid, ref HotPower __result)
    {
        if (power is not ChaosCompositePower p) return true;
        if (ownerSlot != 0 || p.Applier != p.Owner || p.Target != null || !TrySource(p,out var source))
            throw new HotCapacityExceededException("Unmodeled AA power or source");
        ushort id = ChaosHotImport.GetCanonical(ctx,source);
        var f = Sources.GetValue(ctx.Cards[id],_ => throw new HotCapacityExceededException("Missing AA live scheduled form"));
        var root=f.Program(p.SourceUpgraded,-1)!;
        var capturedOps=p.SourceUpgraded ? CardUpgradeGenerator.GetUpgradedOperations(root.Definition!) : root.Definition!.Operations;
        var values=new StringBuilder();
        var captured=p.CapturedOperationValues;
        for(int i=0;i<captured.Length;i+=2)
            if (ChaosOperationVariables.TryGetInitialValue(capturedOps[captured[i]],out var printed) && captured[i+1]!=printed)
                AppendCapture(values,captured[i],captured[i+1]);
        int snapshot=BindSnapshot(f,p.SourceUpgraded,values.ToString(),ctx.EnsurePowerDefById);
        var turn = f.Program(p.SourceUpgraded,p.ActivationRootIndex,snapshot)!;
        var frame = new Frame(X: WithChildren(turn).Any(n => n.DrawsCapturedX) ? checked((short)p.ResolvedEnergyXValue) : (short)0,
            TargetId: WithChildren(turn).Any(n => n.NeedsEnemy) ? p.SourceTargetCombatId : -1, Rule: ChaosCombatRules.ImportState(turn.Rules,p),
            Activation:p.ActivationRootIndex,StarX:WithChildren(turn).Any(n=>n.CapturesStarX) ? p.ResolvedStarXValue : 0, Snapshot:snapshot);
        // Normally AA saves the chosen resource as SpecialXValue. Preserve a distinct saved value as well.
        if (p.SpecialXValue != (root.Definition!.HasStarCostX ? frame.StarX : frame.X) &&
            WithChildren(turn).Any(n => n.Rules?.Any(r => r.ReplayUsesX) == true))
            frame = frame with { SpecialXOverride = p.SpecialXValue };
        if (turn.Nodes().Any(n => n.Event == "all_melodies_gained"))
            frame = frame with { PaidMelodies = p.PaidFoolMelodyCompletions.Aggregate(0,
                (bits, reset) => bits | HotFoolState.GetMelodyCompletionBit(reset)) };
        var growth=p.RollingDamageGrowth;
        for(int i=0;i<growth.Length;i+=2) frame=frame with { Growth=WithGrowth(frame.Growth,growth[i],growth[i+1]) };
        var legacy=p.LegacyRollingGrowth();
        if(legacy.Growth>0) frame=frame with { Growth=WithGrowth(frame.Growth,legacy.Index,legacy.Growth) };
        foreach (var node in turn.Nodes())
        {
            int counter = node.Event switch {
                "cards_played_this_turn_threshold" => p.CardsPlayedTowardTrigger,
                "cards_drawn_threshold" => p.CardsDrawnTowardTrigger,
                "stars_spent_threshold" => p.StarsSpentTowardTrigger,
                "energy_spent_threshold" => p.EnergySpentTowardRefund,
                "first_status_drawn_each_turn" => p.StatusDrawnThisTurn ? 1 : 0,
                "first_attack_or_skill_each_turn" => p.FirstAttackOrSkillAvailable ? 0 : 1,
                "first_zero_cost_attack_played_each_turn" => p.ZeroCostAttackReturnAvailable ? 0 : 1,
                "first_arrow_dislodged_each_turn" => p.FoolFirstArrowDislodged ? 1 : 0,
                "turns_elapsed" => p.DelayedTurns == 0 ? -1 : p.DelayedTurns,
                "next_attack" or "next_attacks_this_turn" => p.NextAttackTriggerAvailable ? p.NextAttackTriggersRemaining : -1,
                "next_turns_start" => p.RemainingTurnTriggers == 0 ? -1 : p.RemainingTurnTriggers,
                "next_turn_start" when !p.WaitForNextTurn => -1,
                "next_non_minion_enemy_death_this_turn" or "next_shot_kills" when p.ConsumedFoolDeathTriggers.Contains(node.Root) => -1,
                _ => 0
            };
            if (node.ExpiresAfter == HotCombatSide.Player && p.OwnerTurnEffectsExpired ||
                node.ExpiresAfter == HotCombatSide.Enemy && p.DefensiveTurnEffectsExpired) counter = -1;
            int uses = p._triggerLimitTimepoint == ChaosAbilityTriggerLimiter.CurrentTimepoint ? p._triggerActivationsThisTimepoint.GetValueOrDefault(node.Root) : 0;
            frame = frame with { Counters = Set(frame.Counters,node.Root,counter), Uses = Set(frame.Uses,node.Root,uses) };
        }
        ushort uid = WithChildren(turn).Any(n => n.UsesSourceCard) || turn.Nested!=null ? SourceUid(p, cardToUid) : (ushort)0;
        __result = new() { PowerDefId = f.Id(frame.Activation), OwnerSlot = 0, ApplierSlot = 0, TargetSlot = byte.MaxValue,
            Amount = 1, AmountOnTurnStart = powerIdx + 1, AuxCardUid = uid, Aux0 = id, Aux1 = p.SourceUpgraded ? 1 : 0,
            Flags = HotPowerFlags.Instanced | ((turn.Listeners & HotHookMask.AfterCardPlayed) != 0 && p.IgnoreArmingCardPlay ? HotPowerFlags.BoolAux : 0) };
        Save(ref __result,f,frame);
        return false;
    }

    private static ushort SourceUid(ChaosCompositePower power, Dictionary<CardModel, ushort> cards)
    {
        if (power.SourceCombatCard is { } source)
            return !source.HasBeenRemovedFromState && source.Owner == power.Owner.Player ? cards.GetValueOrDefault(source) : (ushort)0;
        var player = power.Owner.Player;
        if (player == null || (uint)power.SourceDeckIndex >= player.Deck.Cards.Count ||
            player.Deck.Cards[power.SourceDeckIndex] is not ChaosCardModel deck ||
            deck.Generated.Character != power.Character || deck.Definition.Slot != power.Slot ||
            deck.RuntimeProfileId != power.ProfileId || deck.EffectiveDefinitionPayload != power.SourceTinkeredDefinitionPayload) return 0;
        ushort uid = 0;
        foreach (var (card, candidate) in cards)
        {
            if (card is not ChaosCardModel || card.DeckVersion != deck || card.Pile?.IsCombatPile != true) continue;
            if (uid != 0) return 0;
            uid = candidate;
        }
        return uid;
    }

    private static void StampSources(StringBuilder text, in CombatHotState state, HotRules rules, byte ownerSlot)
    {
        if (ownerSlot != 0) return;
        for (int i = 0; i < state.PowerCount; i++)
        {
            var power = state.Powers[i];
            if (power.OwnerSlot != ownerSlot || power.Amount == 0 || !IsRegistered(rules.Powers[power.PowerDefId]) ||
                ProgramFor(in power,rules) is not { } turn) continue;
            var frame = Read(in power,Form(in power,rules));
            text.Append("AA(").Append(rules.Cards[power.Aux0].Entry).Append('/').Append(power.Aux1 & 1);
            if (power.AuxCardUid != 0) text.Append("/src").Append(HotCombatEngine.FindCardIndexByUidAnyPile(in state,power.AuxCardUid));
            if (frame.TargetId >= 0) text.Append("/target").Append(frame.TargetId);
            if (frame.PaidMelodies != 0) text.Append("/melodies").Append(frame.PaidMelodies);
            if (frame.ShotUid != 0) text.Append("/shot").Append(frame.ShotUid).Append('/').Append(frame.ShotAttack);
            if (frame.Rule != 0) text.Append("/rule").Append(frame.Rule);
            if (frame.Snapshot!=0) text.Append(CardSnapshotStamp(rules.Cards[power.Aux0],frame.Snapshot));
            if (frame.Activation>=0) text.Append("/arm").Append(frame.Activation);
            for(int j=0;2*j<frame.Growth.Length;j++)
                if (GrowthAt(frame.Growth,j) is >0 and var growth) text.Append("/g").Append(j).Append('=').Append(growth);
            foreach (var node in turn.Nodes())
            {
                int value = Value(frame.Counters,node.Root), uses = Value(frame.Uses,node.Root);
                if (value != 0) text.Append("/c").Append(node.Root).Append('=').Append(value);
                if (uses != 0) text.Append("/u").Append(node.Root).Append('=').Append(uses);
            }
            if ((power.Flags & HotPowerFlags.BoolAux) != 0) text.Append("/arming");
            if (WithChildren(turn).Any(n => n.DrawsCapturedX)) text.Append("/x").Append(frame.X);
            if (WithChildren(turn).Any(n => n.CapturesStarX)) text.Append("/starX").Append(frame.StarX);
            if (frame.SpecialXOverride is int special) text.Append("/specialX").Append(special);
            text.Append("),");
        }
    }
}
