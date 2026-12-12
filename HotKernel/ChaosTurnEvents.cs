using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    private sealed class Execution
    {
        internal readonly HashSet<(int Instance,int Root)> Active = [];
        internal readonly Dictionary<(int Instance,int Root),int> PileUses = [];
        internal (int Cards, int Attacks) Ordinals;
        internal uint[]? GlassTargets;
    }
    private static readonly ConditionalWeakTable<HotExecScratch,Execution> Executions = new();

    private static HotHookMask? HookFor(string kind) => kind switch
    {
        "turn_start" or "next_turn_start" or "next_turns_start" => HotHookMask.AfterSideTurnStart,
        "turns_elapsed" => HotHookMask.BeforeTurnEnd,
        "turn_end" => HotHookMask.AfterAutoPostPlay,
        "card_exhausted" => HotHookMask.AfterCardExhausted,
        "status_generated" or "card_generated" or "sadness_generated" => HotHookMask.AfterCardGenerated,
        "card_drawn_during_turn" or "strike_card_drawn" or "ethereal_card_drawn" or "card_drawn" or
            "cards_drawn_threshold" or "first_status_drawn_each_turn" => HotHookMask.AfterCardDrawn,
        "card_played" or "ethereal_card_played" or "skill_played" or "attack_played" or "power_played" or "derivative_played" or
            "nth_attack_played_this_turn" or "first_attack_played_each_turn" or "first_card_played_each_turn" or
            "first_attack_or_skill_each_turn" or "first_zero_cost_attack_played_each_turn" or "cards_played_this_turn_threshold" or
            "next_attack" or "next_attacks_this_turn" or
            "melody_gained" or "all_melodies_gained" or "wah_melody_gained" or "cho_melody_gained" or "ki_melody_gained"
            => HotHookMask.AfterCardPlayed,
        "energy_cost_at_least_card_played" => HotHookMask.BeforeCardPlayed,
        "block_gained" => HotHookMask.AfterBlockGained,
        "attack_received" => HotHookMask.AfterDamageReceived,
        "vulnerable_applied" or "doom_applied" or "enemy_debuff_applied" => HotHookMask.AfterPowerAmountChanged,
        "owner_hp_lost_during_turn" or "osty_hp_lost" => HotHookMask.AfterHpLost,
        "attack_damaged_enemy" or "attack_dealt_damage" => HotHookMask.AfterDamageGiven,
        "energy_spent_threshold" => HotHookMask.AfterEnergySpent,
        "stars_spent_threshold" => HotHookMask.AfterStarsSpent,
        "orb_channeled" => HotHookMask.AfterOrbChanneled,
        "lightning_orb_evoked" => HotHookMask.AfterOrbEvoked,
        "draw_pile_shuffled" => HotHookMask.AfterShuffle,
        "next_non_minion_enemy_death_this_turn" or "next_shot_kills" => HotHookMask.AfterDeath,
        "arrow_dislodged" or "arrow_impaled" or "first_arrow_dislodged_each_turn" or "stars_spent_or_gained" => HotHookMask.None,
        _ => null
    };

    private static void ResetLimit(ref CombatHotState s, HotRules rules, HotExecScratch scratch)
    {
        if (Executions.TryGetValue(scratch,out var execution)) execution.PileUses.Clear();
        for (int i = 0; i < s.PowerCount; i++)
        {
            ref var p = ref s.Powers[i];
            if (p.Aux0 <= 0 || !IsRegistered(rules.Powers[p.PowerDefId])) continue;
            var f = Form(in p,rules);
            var frame = Read(in p,f);
            if (frame.Uses.Length > 0) Save(ref p,f,frame with { Uses = "" });
        }
    }
    private static void PhaseBoundary(ref CombatHotState s, HotRules rules, HotExecScratch scratch, HotHookMask hook,
        out (int Cards, int Attacks)? __state)
    {
        __state = null;
        if (hook is HotHookMask.BeforeSideTurnStart or HotHookMask.BeforeTurnEnd) ResetLimit(ref s,rules,scratch);
        if (hook != HotHookMask.AfterCardPlayed || s.PowerCount == 0) return;
        var execution = Executions.GetOrCreateValue(scratch);
        __state = execution.Ordinals;
        execution.Ordinals = (s.Counters[ChaosDirectHistory.CardsPlayed], s.Counters[ChaosDirectHistory.AttacksPlayed]);
    }
    private static void RestoreOrdinals(HotExecScratch scratch, (int Cards, int Attacks)? __state)
    {
        if (__state is { } previous) Executions.GetOrCreateValue(scratch).Ordinals = previous;
    }
    private static void AutoPrePlay(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch)
    {
        var args = new HotHookArgs { ActorSlot = 0, Side = HotCombatSide.Player };
        Signal(ref s,ref cold,rules,scratch,"auto_preplay_turn_start",ref args);
    }
    internal static void Signal(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, string kind, ref HotHookArgs args)
    {
        if (kind is "arrow_shot" or "arrow_dislodged")
        {
            ChaosPassiveRules.ArrowSignal(ref s,ref cold,rules,scratch,kind,ref args);
            if (scratch.NeedsChoice) return;
        }
        Span<int> instances = stackalloc int[96];
        int count = 0;
        for (int i = 0; i < s.PowerCount; i++)
        {
            var p = s.Powers[i];
            if (p.OwnerSlot == 0 && p.Aux0 > 0 && IsRegistered(rules.Powers[p.PowerDefId])) instances[count++] = p.AmountOnTurnStart;
        }
        for (int i = 0; i < count && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
        {
            int idx = Instance(in s,rules,instances[i]);
            if (idx >= 0) Dispatch(ref s,ref cold,rules,scratch,HotHookMask.None,idx,kind,ref args);
        }
    }
    private static int Instance(in CombatHotState s, HotRules rules, int key, int hint = -1)
    {
        if ((uint)hint < s.PowerCount && s.Powers[hint].AmountOnTurnStart == key &&
            IsRegistered(rules.Powers[s.Powers[hint].PowerDefId])) return hint;
        for (int i = 0; i < s.PowerCount; i++)
            if (s.Powers[i].AmountOnTurnStart == key && IsRegistered(rules.Powers[s.Powers[i].PowerDefId])) return i;
        return -1;
    }
    private static bool Fire(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, int powerIdx, HotPowerDef def, ref HotHookArgs args)
    {
        if (!IsRegistered(def)) return true;
        // ApplyPower dispatches AfterPowerAmountChanged before returning the fresh instance to Arm.
        if (s.Powers[powerIdx].Aux0 == 0) return false;
        Dispatch(ref s,ref cold,rules,scratch,hook,powerIdx,null,ref args);
        return false;
    }
    private static void Dispatch(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, int idx, string? signal, ref HotHookArgs args)
    {
        var original = s.Powers[idx];
        var turn = ProgramFor(in original,rules) ?? throw new HotCapacityExceededException("AA power lost its source");
        var forms = Form(in original,rules);
        if (hook == HotHookMask.AfterCardPlayed && args.ActorSlot == 0 && (original.Flags & HotPowerFlags.BoolAux) != 0)
        {
            s.Powers[idx].Flags &= ~HotPowerFlags.BoolAux;
            return;
        }
        if (signal == null && turn.Rules != null) ChaosCombatRules.Fire(ref s,ref cold,rules,scratch,hook,idx,turn.Rules,ref args);
        var nodes = Nodes(turn, byPhase: true);
        int identity = original.AmountOnTurnStart;
        if (scratch.NeedsChoice || (turn.Rules != null && (idx = Instance(in s,rules,identity,idx)) < 0)) return;
        if (hook == HotHookMask.AfterCardPlayed && args.ActorSlot == 0 && args.CardUid != 0 && args.PlayIndex == 0 &&
            (args.GainedMelodyMask != 0 || args.AllMelodiesCompletion >= 0))
        {
            for (int m = 0; m < 3 && !scratch.NeedsChoice; m++)
            {
                if ((args.GainedMelodyMask & (1 << m)) == 0 || (rules.Cards[args.CardDefId].MelodyTagMask & (1 << m)) == 0) continue;
                string specific = m == 0 ? "wah_melody_gained" : m == 1 ? "cho_melody_gained" : "ki_melody_gained";
                foreach (string melody in (ReadOnlySpan<string>)["melody_gained", specific])
                    foreach (var node in nodes)
                        if (node.Event == melody) FireNode(ref s,ref cold,rules,scratch,forms,identity,node,ref args,-1,0,args.CardUid);
            }
            if (args.AllMelodiesCompletion >= 0 && FirstRoot(nodes,"all_melodies_gained") >= 0 && (idx = Instance(in s,rules,identity,idx)) >= 0)
            {
                int bit = HotFoolState.GetMelodyCompletionBit(args.AllMelodiesCompletion);
                var paid = Read(in s.Powers[idx], forms);
                if ((paid.PaidMelodies & bit) == 0)
                {
                    Save(ref s.Powers[idx], forms, paid with { PaidMelodies = paid.PaidMelodies | bit });
                    foreach (var node in nodes)
                        if (node.Event == "all_melodies_gained" && !scratch.NeedsChoice)
                            FireNode(ref s,ref cold,rules,scratch,forms,identity,node,ref args,-1,0,args.CardUid);
                }
            }
        }
        if (hook == HotHookMask.BeforeSideTurnStart && args.Side == HotCombatSide.Player &&
            (idx = Instance(in s,rules,identity,idx)) >= 0 && Read(in s.Powers[idx],forms) is { PaidMelodies: not 0 } old)
            Save(ref s.Powers[idx], forms, old with { PaidMelodies = 0 });
        if (FirstRoot(nodes,"next_shot_kills") >= 0 && (idx = Instance(in s,rules,identity,idx)) >= 0)
            NextShot(ref s,ref cold,rules,scratch,forms,turn,idx,identity,signal,hook,ref args);
        foreach (var node in nodes)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s) || (idx = Instance(in s,rules,identity,idx)) < 0) return;
            int previous = Value(Read(in s.Powers[idx],forms).Counters,node.Root);
            if (previous < 0 || node.Event == "next_shot_kills") continue;
            if (node.Event == "turn_start" && !turn.Permanent) continue;
            if (hook == HotHookMask.BeforeSideTurnStart && args.Side == HotCombatSide.Player && IsTurnCounter(node.Event))
            {
                SetCount(ref s.Powers[idx],forms,node.Root,0);
                continue;
            }
            if (hook == HotHookMask.AfterTurnEnd && args.Side == node.ExpiresAfter)
            {
                SetCount(ref s.Powers[idx],forms,node.Root,-1);
                continue;
            }
            if (signal != null ? signal != node.Event && !(signal == "auto_preplay_turn_start" && node.Event == "turn_start" && node.Hook == 0) :
                node.Hook != hook && !(node.Event == "stars_spent_or_gained" && hook == HotHookMask.AfterCardPlayed)) continue;
            if (hook==HotHookMask.AfterOrbEvoked && node.Orb==HotOrbId.Glass && HotCombatEngine.GetOrbId(rules,args.OrbTypeId)==HotOrbId.Glass)
            {
                if (args.OrbValue>0 && Executions.GetOrCreateValue(scratch).GlassTargets is { } targets)
                    foreach(uint id in targets)
                    {
                        int enemy=FindLivingCombatId(ref s,id);
                        if(enemy>=0) FireNode(ref s,ref cold,rules,scratch,forms,identity,node,ref args,enemy,0,0);
                    }
                continue;
            }
            bool limited = node.Event is "stars_spent_threshold" or "energy_spent_threshold" or "cards_played_this_turn_threshold" or "cards_drawn_threshold";
            if (limited && FirstRoot(nodes,node.Event) != node.Root) continue;
            int target = -1, amount = 0, next = previous;
            ushort uid = 0;
            var ordinals = hook == HotHookMask.AfterCardPlayed ? Executions.GetOrCreateValue(scratch).Ordinals : default;
            int times = Match(in s,cold,rules,node,hook,signal,original.Aux0,ordinals,ref args,ref next,ref target,ref amount,ref uid);
            if (next != previous) SetCount(ref s.Powers[idx],forms,node.Root,next);
            for (int i = 0; i < times && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
                FireNode(ref s,ref cold,rules,scratch,forms,identity,node,ref args,target,amount,uid);
            if (times>0 && node.Event is ("next_attack" or "next_attacks_this_turn") && (idx=Instance(in s,rules,identity,idx))>=0)
            {
                int remaining=Value(Read(in s.Powers[idx],forms).Counters,node.Root);
                SetCount(ref s.Powers[idx],forms,node.Root,remaining<=1 ? -1 : remaining-1);
            }
        }
        if (!scratch.NeedsChoice && (idx = Instance(in s,rules,identity,idx)) >= 0)
        {
            var frame = Read(in s.Powers[idx],forms);
            if (ChaosCombatRules.Alive(turn.Rules,frame.Rule)) return;
            foreach (var node in nodes)
                if (Value(frame.Counters,node.Root) >= 0) return;
            HotCombatEngine.RemovePowerAt(ref s,idx);
            s.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in s,rules);
        }
    }
    private static int FirstRoot(ReadOnlySpan<ChaosTurnProgram> nodes, string kind)
    {
        foreach (var node in nodes) if (node.Event == kind) return node.Root;
        return -1;
    }
    private static bool IsTurnCounter(string kind) => kind is "first_status_drawn_each_turn" or "cards_played_this_turn_threshold"
        or "first_attack_or_skill_each_turn" or "first_zero_cost_attack_played_each_turn" or "first_arrow_dislodged_each_turn" or "all_melodies_gained";
    private static int PhaseOrder(string kind) => kind switch
    {
        "next_turns_start" or "cards_drawn_threshold" or "cards_played_this_turn_threshold" or "card_generated" or "attack_damaged_enemy" or "vulnerable_applied" => 1,
        "next_turn_start" or "card_played" or "strike_card_drawn" or "status_generated" or "doom_applied" => 2,
        "card_drawn_during_turn" or "first_card_played_each_turn" => 3,
        "card_drawn" or "power_played" => 4,
        "ethereal_card_drawn" or "derivative_played" => 5,
        "first_status_drawn_each_turn" or "ethereal_card_played" => 6,
        "stars_spent_or_gained" => 7, "attack_played" => 8, "first_attack_played_each_turn" => 9,
        "nth_attack_played_this_turn" => 10, "skill_played" => 11, "first_attack_or_skill_each_turn" => 12, _ => 13
    };
    // An arrow and its attack are separate callbacks. Only the matching source may
    // collect the reward, and splash damage can arrive after the attack has ended.
    private static void NextShot(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules,
        HotExecScratch scratch, Forms forms, ChaosTurnProgram turn, int idx, int identity,
        string? signal, HotHookMask hook, ref HotHookArgs args)
    {
        ref var power = ref s.Powers[idx];
        var frame = Read(in power,forms);
        if (frame.ShotUid == 0)
        {
            if (signal == "arrow_shot" && args.CardUid != 0 &&
                turn.AnyNode(n => n.Event == "next_shot_kills" && Value(frame.Counters,n.Root) >= 0))
                Save(ref power,forms,frame with { ShotUid = args.CardUid });
            return;
        }
        if (hook == HotHookMask.BeforeAttack && args.ActorSlot == 0 && args.CardUid == frame.ShotUid && frame.ShotAttack == 0)
        {
            Save(ref power,forms,frame with { ShotAttack = scratch.ActiveAttackCommandSeq });
            return;
        }
        bool killed = hook == HotHookMask.AfterDeath && args.CardUid == frame.ShotUid && frame.ShotAttack != 0 &&
            args.TargetSlot >= 3 && HotFoolTarot.DoesEnemyDeathCountForShowOff(in s,rules,args.TargetSlot - 3);
        if (!killed && !(hook == HotHookMask.AfterCardPlayed && args.CardUid == frame.ShotUid))
        {
            if (hook != HotHookMask.AfterAttack || frame.ShotAttack == 0 || scratch.ActiveAttackCommandSeq != frame.ShotAttack) return;
            int card = HotCombatEngine.FindCardIndexByUidAnyPile(in s,frame.ShotUid);
            if (card >= 0 && ChaosHotImport.GetProgram(rules.Cards[s.Cards[card].CardDefId],s.Cards[card].UpgradeLevel)?
                .Direct?.Steps.Any(op => op.Variant == "unpowered_splash") == true) return;
        }
        var consumed = frame with { ShotUid = 0, ShotAttack = 0 };
        foreach (var node in Nodes(turn))
            if (node.Event == "next_shot_kills")
                consumed = consumed with { Counters = Set(consumed.Counters,node.Root,-1) };
        Save(ref power,forms,consumed);
        if (!killed) return;
        foreach (var node in Nodes(turn))
            if (node.Event == "next_shot_kills" && Value(frame.Counters,node.Root) >= 0 && !scratch.NeedsChoice)
                FireNode(ref s,ref cold,rules,scratch,forms,identity,node,ref args,args.TargetSlot-3,0,args.CardUid);
    }

    private static void SetCount(ref HotPower p, Forms f, int root, int value)
    {
        var frame = Read(in p,f);
        Save(ref p,f,frame with { Counters = Set(frame.Counters,root,value) });
    }
    private static int Match(in CombatHotState s, HotColdSidecar? cold, HotRules rules, ChaosTurnProgram n,
        HotHookMask hook, string? signal, int sourceDef, (int Cards, int Attacks) ordinals,
        ref HotHookArgs args, ref int counter, ref int target, ref int amount, ref ushort uid)
    {
        if (signal != null)
        {
            if (signal == "first_arrow_dislodged_each_turn" && counter++ != 0) { counter = 1; return 0; }
            target = args.TargetSlot is >= 3 and < 19 ? args.TargetSlot - 3 : -1;
            uid = args.CardUid;
            return 1;
        }
        if (hook is HotHookMask.AfterSideTurnStart or HotHookMask.AfterPlayerTurnStartEarly or HotHookMask.BeforeTurnEnd or HotHookMask.AfterAutoPostPlay)
        {
            if (args.Side != HotCombatSide.Player) return 0;
            if (n.Event == "turns_elapsed" && --counter > 0) return 0;
            if (n.Event == "next_turns_start" && --counter <= 0) counter = -1;
            else if (n.Once) counter = -1;
            return 1;
        }
        if (hook == HotHookMask.AfterHpLost)
        {
            if (n.Event == "osty_hp_lost") { amount = args.Amount; return args.TargetSlot == 1 && amount > 0 ? 1 : 0; }
            return args.TargetSlot == 0 && args.Amount > 0 && s.CurrentSide == HotCombatSide.Player ? 1 : 0;
        }
        if (hook == HotHookMask.AfterBlockGained) return args.TargetSlot == 0 ? 1 : 0;
        if (hook == HotHookMask.AfterDamageReceived)
        {
            target = EventTarget(args.ActorSlot);
            return args.TargetSlot == 0 && args.ActorSlot != byte.MaxValue && args.IsPoweredAttack ? 1 : 0;
        }
        if (hook == HotHookMask.AfterDamageGiven)
        {
            target = EventTarget(args.TargetSlot);
            if (args.ActorSlot > 2 || (uint)target >= s.EnemyCount || !args.IsPoweredAttack) return 0;
            if (n.Event == "attack_damaged_enemy") return 1;
            amount = args.BlockedDamage + args.UnblockedDamage;
            return amount > 0 ? 1 : 0;
        }
        if (hook == HotHookMask.AfterDeath)
        {
            target = EventTarget(args.TargetSlot);
            if ((uint)target >= s.EnemyCount || !HotCombatEngine.ShouldEnemyDeathTriggerFatal(in s,rules,target)) return 0;
            uid = args.CardUid;
            counter = -1;
            return 1;
        }
        if (args.ActorSlot != 0) return 0;
        uid = args.CardUid;
        if (hook == HotHookMask.AfterPowerAmountChanged)
        {
            target = EventTarget(args.TargetSlot);
            var d = rules.Powers[args.PowerDefId];
            return n.Event switch {
                "vulnerable_applied" => args.Amount > 0 && d.PowerId == HotPowerId.VulnerablePower ? 1 : 0,
                "doom_applied" => args.Amount != 0 && d.PowerId == HotPowerId.DoomPower ? 1 : 0,
                _ => target >= 0 && IsDebuffChange(d, args.Amount) ? 1 : 0
            };
        }
        if (hook == HotHookMask.AfterOrbEvoked)
        {
            target = EventTarget(args.TargetSlot);
            return HotCombatEngine.GetOrbId(rules,args.OrbTypeId) == n.Orb &&
                (args.TargetSlot == 0 || HotCombatEngine.IsValidEnemyTarget(in s,target)) ? 1 : 0;
        }
        if (hook is HotHookMask.AfterStarsSpent or HotHookMask.AfterEnergySpent)
        {
            int spent = hook == HotHookMask.AfterStarsSpent ? args.StarsSpent : args.EnergySpent;
            if (spent <= 0) return 0;
            int total = checked(counter + spent);
            counter = total % n.Threshold;
            return total / n.Threshold;
        }
        if (n.Event is "orb_channeled" or "draw_pile_shuffled" or "card_exhausted" or "card_generated" or "card_drawn" or "card_played") return 1;
        var card = rules.Cards[args.CardDefId];
        bool attack = card.Type == CardType.Attack;
        switch (n.Event)
        {
            case "energy_cost_at_least_card_played":
                return (uint)args.CardIdx < s.TotalCardCount && ResolvedCost(in s,in s.Cards[args.CardIdx],cold,rules) >= n.Threshold ? 1 : 0;
            case "cards_played_this_turn_threshold":
                if (card.CanonicalDefId == sourceDef) return 0;
                goto case "cards_drawn_threshold";
            case "cards_drawn_threshold": counter++; if (counter < n.Threshold) return 0; counter -= n.Threshold; return 1;
            case "first_zero_cost_attack_played_each_turn":
                if (counter != 0 || !attack || (uint)args.CardIdx >= s.TotalCardCount ||
                    ResolvedCost(in s,in s.Cards[args.CardIdx],cold,rules) != 0) return 0;
                counter = 1; return 1;
            case "first_attack_or_skill_each_turn":
                if (counter != 0 || card.Type is not (CardType.Skill or CardType.Attack)) return 0; counter = 1; return 1;
            case "first_status_drawn_each_turn":
                if (counter != 0 || card.Type != CardType.Status) return 0; counter = 1; return 1;
            case "first_card_played_each_turn": return ordinals.Cards == 1 ? 1 : 0;
            case "next_attack": case "next_attacks_this_turn": return attack && counter>0 ? 1 : 0;
            case "first_attack_played_each_turn": return attack && ordinals.Attacks == 1 ? 1 : 0;
            case "nth_attack_played_this_turn": return attack && ordinals.Attacks == n.Threshold ? 1 : 0;
            case "power_played": return card.Type == CardType.Power ? 1 : 0;
            case "skill_played": return card.Type == CardType.Skill ? 1 : 0;
            case "attack_played": return attack ? 1 : 0;
            case "stars_spent_or_gained": return args.StarsSpent > 0 ? 1 : 0;
            case "strike_card_drawn": return card.IsStrikeTag ? 1 : 0;
            case "card_drawn_during_turn": return !args.FromHandDraw && s.CurrentSide == HotCombatSide.Player ? 1 : 0;
            case "ethereal_card_drawn": case "ethereal_card_played":
                return (uint)args.CardIdx < s.TotalCardCount && HotCombatEngine.IsCardEthereal(in s,in s.Cards[args.CardIdx],rules) ? 1 : 0;
            case "status_generated": return card.Type == CardType.Status ? 1 : 0;
            case "sadness_generated": return card.CardId == HotCustomCardId.Sadness ? 1 : 0;
            case "derivative_played": return n.Derivative == HotCustomCardId.Shiv ? card.IsShivTag ? 1 : 0 :
                n.Derivative == card.CardId || n.Derivative == HotCustomCardId.Fuel &&
                    card.Entry == MegaCrit.Sts2.Core.Models.ModelDb.GetId(typeof(AncientFuel)).Entry ? 1 : 0;
            default: return 0;
        }
    }
    private static int EventTarget(byte slot) => slot >= 3 && slot < 19 ? slot - 3 : slot == byte.MaxValue ? -1 : -2 - slot;
    private static bool IsDebuffChange(HotPowerDef power, int delta) => !HotRegentNecro.IsTemporaryPowerId(power.PowerId) &&
        (delta > 0 && power.Type == PowerType.Debuff || delta < 0 && power.PowerId is
            HotPowerId.StrengthPower or HotPowerId.DexterityPower or HotPowerId.FocusPower or HotPowerId.ShrinkPower);
    private static int ResolvedCost(in CombatHotState state, in HotCard card, HotColdSidecar? cold, HotRules rules) =>
        (card.Flags & HotCardFlags.CostsX) != 0 ? card.CapturedEnergy : Math.Max(0, HotCombatEngine.GetEffectiveEnergyCost(in state,in card,cold,rules));
    private static void FireNode(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, Forms f,
        int identity, ChaosTurnProgram node, ref HotHookArgs args, int target, int amount, ushort eventUid)
    {
        int idx = Instance(in s,rules,identity);
        if (idx < 0 || scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
        var exec = Executions.GetOrCreateValue(scratch);
        var frame = Read(in s.Powers[idx],f);
        int uses = Value(frame.Uses,node.Root);
        if (uses >= ChaosAbilityTriggerLimiter.MaximumActivationsPerEffect || exec.Active.Count >= 64 || !exec.Active.Add((identity,node.Root))) return;
        var p = s.Powers[idx];
        try
        {
            Save(ref s.Powers[idx],f,frame with { Uses = Set(frame.Uses,node.Root,uses + 1) });
            var source = new HotCard { CardDefId = (ushort)p.Aux0, CardUid = p.AuxCardUid, UpgradeLevel = (byte)(p.Aux1 & 1), CapturedEnergy = frame.X };
            var def = rules.Cards[source.CardDefId];
            if (frame.Snapshot>0) ChaosInstanceGrowth.SetSnapshot(def,ref source,frame.Snapshot);
            for (int op = 0; 2*op < frame.Growth.Length; op++)
                ChaosInstanceGrowth.Add(def,ref source,op,GrowthAt(frame.Growth,op));
            ChaosInstanceGrowth.SetPayment(def,ref source,frame.X,frame.StarX);
            Resolve(ref s,ref cold,rules,scratch,node,in source,target,frame.TargetId,amount,eventUid,false,identity,frame.StarX);
        }
        finally { exec.Active.Remove((identity,node.Root)); }
    }
    private static void Resolve(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        ChaosTurnProgram node, in HotCard source,int target,int savedTarget,int amount,ushort eventUid,bool powered,int identity=0,int? starX=null)
    {
        if (target == -1 && node.NeedsEnemy)
        {
            if (savedTarget >= 0) target=FindLivingCombatId(ref s,(uint)savedTarget);
            if (target == -1) target = HotCombatEngine.PickRandomLivingEnemySlot(ref s);
            if (target == -1) return;
        }
        if (node.Payoff != null) ChaosDirect.ExecuteTriggered(ref s,ref cold,rules,scratch,in source,target,amount,eventUid,node.Payoff,powered,
            identity,node.OriginalIndices,starX);

    }

    private static int FindLivingCombatId(ref CombatHotState s,uint id)
    {
        for (int i=0;i<s.EnemyCount;i++)
            if(s.Enemies[i].Vital.CombatId==id && (s.Enemies[i].Vital.Flags&HotCreatureFlags.Alive)!=0) return i;
        for (byte i=0;i<3;i++)
            if(HotCombatEngine.IsCreatureSlotValid(in s,i) && HotCombatEngine.GetCreatureRef(ref s,i).CombatId==id &&
                (HotCombatEngine.GetCreatureRef(ref s,i).Flags&HotCreatureFlags.Alive)!=0) return -2-i;
        return -1;
    }

    internal static bool FirePile(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard source,string kind,int target,ushort eventUid)
    {
        var canonical = rules.Cards[rules.Cards[source.CardDefId].CanonicalDefId];
        if (!Sources.TryGetValue(canonical,out var f)) return false;
        var def=rules.Cards[source.CardDefId];
        int bound=ChaosInstanceGrowth.GetSnapshot(def,in source);
        bool plus=source.UpgradeLevel>0;
        if(bound!=0) bound=BindSnapshot(f,plus,SnapshotKey(f,bound,plus),rules.GetPowerDefId);
        if (f.Program(plus,-1,bound)?.Piles is not { } nodes) return false;
        var captured = source;
        var payment = ChaosInstanceGrowth.GetPayment(def,in source);
        captured.CapturedEnergy = checked((short)payment.Energy);
        bool found = false;
        foreach (var n in nodes)
        {
            if (n.Event != kind) continue;
            found = true;
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) continue;
            bool powered = canonical.Type != CardType.Power;
            if (kind is not ("arrow_shot_if_self_in_discard" or "this_card_dislodges_arrow"))
            {
                Resolve(ref s,ref cold,rules,scratch,n,in captured,target,-1,0,eventUid,powered,starX:payment.Stars);
                continue;
            }
            var key = (-(int)source.CardUid,n.Root);
            var run = Executions.GetOrCreateValue(scratch);
            int consumed = run.PileUses.GetValueOrDefault(key);
            if (consumed >= ChaosAbilityTriggerLimiter.MaximumActivationsPerEffect || !run.Active.Add(key)) continue;
            try
            {
                run.PileUses[key] = consumed + 1;
                Resolve(ref s,ref cold,rules,scratch,n,in captured,target,-1,0,eventUid,powered,starX:payment.Stars);
            }
            finally { run.Active.Remove(key); }
        }
        return found;
    }
}
