using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal enum CombatRuleKind
{
    VulnerableBonus, WeakBonus, FirstShiv, RetainShivs, RetainHand, FatalHit, VulnerableDefense,
    RetainBlock, FirstBlock, FreeSkills, ExhaustSkills, FreeAttack, ReplayFirst, ReplayAttacks,
    AttackPercent, ExhaustBonus, VulnerableStacksBonus, StrikeBonus
}
internal readonly record struct ChaosCombatRule(CombatRuleKind Kind, int Amount, int Root = -1, string Event = "", int Threshold = 1,
    bool ReplayUsesX = false);

internal static class ChaosCombatRules
{
    internal static bool IsRule(GeneratorOperation op) => TryCompile(op, out _);

    internal static bool TryCompile(GeneratorOperation op, out ChaosCombatRule rule)
    {
        rule = default;
        if (op.Parameters.Keys.Any(k => k != "triggerIndex") || !ChaosOperationCatalog.IsKnown(op) || !ChaosOperationExecutor.RequiresCompositePower(op))
            return false;
        // AA indexes ability rules by their runtime variant. RequiresCompositePower above
        // distinguishes genuine composite rules from other effects with similar operands.
        var spec = op.RuntimeSpec!;
        CombatRuleKind? kind = spec.Trigger?.Kind == "vulnerable_enemy_damage_reduction"
            ? CombatRuleKind.VulnerableDefense : spec.Opcode == "combat_rule" ? spec.Variant switch
            {
                "vulnerable_enemy_damage_bonus" => CombatRuleKind.VulnerableBonus,
                "retain_block_between_turns" => CombatRuleKind.RetainBlock,
                "first_card_block_doubled_each_turn" => CombatRuleKind.FirstBlock,
                "skills_cost_zero" => CombatRuleKind.FreeSkills,
                "weak_enemy_attack_damage_bonus" => CombatRuleKind.WeakBonus,
                "first_derivative_bonus_damage" => CombatRuleKind.FirstShiv,
                "derivative_retain" => CombatRuleKind.RetainShivs,
                "retain_hand_at_turn_end" => CombatRuleKind.RetainHand,
                "die_on_unblocked_attack" when op.Template == "CL:DieOnUnblockedAttack" => CombatRuleKind.FatalHit,
                _ => (CombatRuleKind?)null
            } : null;
        if (!kind.HasValue || spec.Values.Any(v => v.Source != "fixed")) return false;
        rule = new(kind.Value, FixedAmount(op, 0));
        return true;
    }

    private static int FixedAmount(GeneratorOperation op, int fallback)
    {
        var values = op.RuntimeSpec!.Values;
        var slot = OperationRuntimeSpecCompiler.UpgradeValueSlot(op);
        var value = slot == null ? values.FirstOrDefault(v => v.Upgradable) : values.FirstOrDefault(v => v.Id == slot);
        return value == null ? fallback : checked(value.BaseValue + value.Offset);
    }

    internal static bool TryCompileLinked(GeneratedCard card, bool upgraded, GeneratorOperation op, GeneratorOperation child,
        int root, out ChaosCombatRule? rule)
    {
        rule = null;
        string kind = op.RuntimeSpec!.Trigger?.Kind ?? "";
        bool specialReplay = child.Parameters.ContainsKey("specialX");
        int replayOffset = 0;
        if (specialReplay)
        {
            if (kind != "first_card_played_each_turn" || child.Template != "D:ReplayEventCard" ||
                child.CardTargetSlot != null || child.DerivativeId != null || child.DerivativeEnchantmentId != null ||
                child.DerivativeEnchantmentAmount != null || child.OrbSourceId != null || child.OrbOutputId != null ||
                child.RuntimeSpec?.Values.FirstOrDefault(v => v.Id == "amount")?.Source != "special_x" ||
                !ChaosDirect.TrySpecialX(card, child, upgraded, out var original, out var value)) return false;
            child = original;
            replayOffset = value.Value;
        }
        if (child.Parameters.GetValueOrDefault("triggerIndex", -1) != root || child.Parameters.Count != 1 || !ChaosOperationCatalog.IsKnown(child)
            || child.RuntimeSpec!.Values.Any(v => v.Source != "fixed") || op.RuntimeSpec!.Values.Any(v => v.Source != "fixed")) return false;
        if (child.Template == "N:Exhaust" && child.RuntimeSpec.Variant == "referenced")
            rule = new(CombatRuleKind.ExhaustSkills,0,root);
        else if (child.Template == "D:ReplayEventCard" && kind == "first_card_played_each_turn")
            rule = new(CombatRuleKind.ReplayFirst, specialReplay ? replayOffset : FixedAmount(child,1), root, ReplayUsesX:specialReplay);
        else if (child.Template == "M:TriggeredAttackDamagePercent")
        {
            // The triggered executor skips modifiers. Only an event that supplies an attack
            // also installs a pre-damage multiplier; a Doom/Block/etc. event supplies none.
            if (CardEffectRules.SuppliesEventAttackForDamageModifier(op))
                rule = new(CombatRuleKind.AttackPercent, Math.Max(0,FixedAmount(child,50)),root,kind,Math.Max(1,FixedAmount(op,3)));
        }
        else if (CardEffectRules.IsNextAttackGrantTrigger(op))
        {
            var granted = (child.Template,child.RuntimeSpec.Variant) switch
            {
                ("I:ReplayAttack", _) => CombatRuleKind.ReplayAttacks,
                ("I:SetCostZero", _) => CombatRuleKind.FreeAttack,
                ("M:DamagePerExhaustCard", _) or ("M:base", "exhaust_pile_scaled") => CombatRuleKind.ExhaustBonus,
                ("M:base", "vulnerable_scaled") => CombatRuleKind.VulnerableStacksBonus,
                ("M:base", "strike_count_scaled") => CombatRuleKind.StrikeBonus,
                _ => (CombatRuleKind?)null
            };
            if (!granted.HasValue) return false;
            rule = new(granted.Value,Math.Max(1,FixedAmount(child,1)),root);
        }
        else return false;
        return true;
    }

    private const int DefenseActive = 1, ReplayReady = 2;
    internal static int InitialState(ChaosCombatRule[]? rules) =>
        rules?.Any(r => r.Kind == CombatRuleKind.VulnerableDefense) == true ? DefenseActive : 0;
    internal static int ImportState(ChaosCombatRule[]? rules, ChaosCompositePower power) =>
        (rules?.Any(r => r.Kind == CombatRuleKind.ReplayFirst) == true && power.FirstCardReplayAvailable ? ReplayReady : 0)
        | (rules?.Any(r => r.Kind == CombatRuleKind.VulnerableDefense) == true && !power.DefensiveTurnEffectsExpired ? DefenseActive : 0);

    internal static bool Alive(ChaosCombatRule[]? rules, int state) => rules?.Any(r => r.Kind switch
    {
        CombatRuleKind.VulnerableDefense => (state & DefenseActive) != 0,
        _ => r.Root < 0
    }) == true;

    internal static HotHookMask Listeners(ChaosCombatRule[]? rules)
    {
        HotHookMask mask = 0;
        if (rules != null)
            foreach (var rule in rules) mask |= rule.Kind switch
            {
                CombatRuleKind.VulnerableBonus or CombatRuleKind.WeakBonus or CombatRuleKind.AttackPercent => HotHookMask.ModifyDamageMultiplicative,
                CombatRuleKind.VulnerableDefense => HotHookMask.ModifyDamageMultiplicative | HotHookMask.AfterTurnEnd,
                CombatRuleKind.FirstShiv or CombatRuleKind.ExhaustBonus or CombatRuleKind.VulnerableStacksBonus or CombatRuleKind.StrikeBonus => HotHookMask.ModifyDamageAdditive,
                CombatRuleKind.FatalHit => HotHookMask.AfterDamageReceived,
                CombatRuleKind.ReplayAttacks => HotHookMask.ModifyCardPlayCount,
                CombatRuleKind.ReplayFirst => HotHookMask.ModifyCardPlayCount | HotHookMask.BeforeSideTurnStart,
                CombatRuleKind.FreeSkills or CombatRuleKind.FreeAttack => HotHookMask.ModifyEnergyCost,
                CombatRuleKind.ExhaustSkills => HotHookMask.ModifyCardPlayResultLocation,
                CombatRuleKind.RetainBlock => HotHookMask.ShouldClearBlock,
                CombatRuleKind.FirstBlock => HotHookMask.ModifyBlockMultiplicative,
                _ => 0
            };
        return mask;
    }

    internal static void Fire(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotHookMask hook, int powerIdx, ChaosCombatRule[]? effects, ref HotHookArgs args)
    {
        if (effects == null) return;
        var p = s.Powers[powerIdx];
        var card = args.CardDefId > 0 && args.CardDefId < rules.Cards.Length ? rules.Cards[args.CardDefId] : null;
        int state = ChaosTurnRules.RuleState(in p, rules), next = state;
        bool firstReplay = (state & ReplayReady) != 0 && effects.Any(r => r.Kind == CombatRuleKind.ReplayFirst);
        if (firstReplay && hook == HotHookMask.ModifyCardPlayCount && args.ActorSlot == 0)
        {
            args.PlayCount += ChaosTurnRules.FirstReplayCount(in p, rules);
            next &= ~ReplayReady;
        }
        foreach (var effect in effects)
        {
            switch (effect.Kind, hook)
            {
                case (CombatRuleKind.VulnerableBonus, HotHookMask.ModifyDamageMultiplicative) when args.ActorSlot == 0
                    && HotCombatEngine.GetPowerAmountById(in s, rules, args.TargetSlot, HotPowerId.VulnerablePower) > 0:
                case (CombatRuleKind.WeakBonus, HotHookMask.ModifyDamageMultiplicative) when args.ActorSlot <= 2 && args.IsPoweredAttack && card != null
                    && HotCombatEngine.GetPowerAmountById(in s, rules, args.TargetSlot, HotPowerId.WeakPower) > 0:
                case (CombatRuleKind.AttackPercent, HotHookMask.ModifyDamageMultiplicative) when args.IsPoweredAttack && card?.Type == CardType.Attack
                    && AttackMatches(in s,cold,rules,scratch,in args,in p,effect):
                    args.DecimalMultiplier *= 1m + effect.Amount / 100m;
                    break;
                case (CombatRuleKind.VulnerableDefense, HotHookMask.ModifyDamageMultiplicative) when (state & DefenseActive) != 0 && args.TargetSlot == 0
                    && args.IsPoweredAttack && HotCombatEngine.GetPowerAmountById(in s, rules, args.ActorSlot, HotPowerId.VulnerablePower) > 0:
                    args.DecimalMultiplier *= Math.Max(0m, 1m - effect.Amount / 100m);
                    break;
                case (CombatRuleKind.FirstShiv, HotHookMask.ModifyDamageAdditive) when args.IsPoweredAttack && args.ActorSlot == 0
                    && card?.IsShivTag == true && s.Counters[(int)HotCounterSlot.ShivPlaysFinishedThisTurn] == 0:
                    args.DecimalValue += effect.Amount;
                    break;
                case (CombatRuleKind.ReplayAttacks, HotHookMask.ModifyCardPlayCount) when !firstReplay && card?.Type == CardType.Attack && ChaosTurnRules.Remaining(in p,rules,effect.Root) > 0:
                    args.PlayCount += effect.Amount;
                    break;
                case (CombatRuleKind.ReplayFirst, HotHookMask.BeforeSideTurnStart) when args.Side == HotCombatSide.Player:
                    next |= ReplayReady;
                    break;
                case (CombatRuleKind.RetainBlock, HotHookMask.ShouldClearBlock) when args.TargetSlot == 0:
                    args.BoolFlag = false;
                    break;
                case (CombatRuleKind.FirstBlock, HotHookMask.ModifyBlockMultiplicative) when args.TargetSlot == 0 && card != null &&
                    s.Counters[(int)HotCounterSlot.CardBlockGainsThisTurn] <= scratch.CardBlockGainsInCurrentPlay:
                    args.DecimalMultiplier *= 2m;
                    break;
                case (CombatRuleKind.ExhaustSkills, HotHookMask.ModifyCardPlayResultLocation) when args.ActorSlot == 0 && card?.Type == CardType.Skill:
                    args.ResultPile=(byte)HotPileKind.Exhaust;
                    break;
                case (CombatRuleKind.ExhaustBonus or CombatRuleKind.VulnerableStacksBonus or CombatRuleKind.StrikeBonus, HotHookMask.ModifyDamageAdditive)
                    when args.IsPoweredAttack && card?.Type == CardType.Attack && (p.Flags & HotPowerFlags.BoolAux) == 0 && ChaosTurnRules.Remaining(in p,rules,effect.Root) > 0:
                    int count=effect.Kind switch
                    {
                        CombatRuleKind.ExhaustBonus => s.ExhaustCount,
                        CombatRuleKind.VulnerableStacksBonus => HotCombatEngine.GetPowerAmountById(in s,rules,args.TargetSlot,HotPowerId.VulnerablePower),
                        _ => StrikeCount(in s,rules)
                    };
                    args.DecimalValue += (decimal)effect.Amount * count;
                    break;
                case (CombatRuleKind.VulnerableDefense, HotHookMask.AfterTurnEnd) when args.Side == HotCombatSide.Enemy: next &= ~DefenseActive; break;
                case (CombatRuleKind.FatalHit, HotHookMask.AfterDamageReceived) when args.TargetSlot == 0 && args.IsPoweredAttack && args.UnblockedDamage > 0:
                    HotCombatEngine.RemovePowerAt(ref s, powerIdx);
                    s.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in s, rules);
                    HotCombatEngine.KillCreature(ref s, ref cold, rules, scratch, 0);
                    return;
            }
        }
        if (next != state) ChaosTurnRules.SetRuleState(ref s.Powers[powerIdx], rules, next);
    }

    private static bool AttackMatches(in CombatHotState s, HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotHookArgs args, in HotPower p, ChaosCombatRule effect)
    {
        if (effect.Event == "attack_played") return true;
        if (effect.Event == "nth_attack_played_this_turn") return s.Counters[ChaosDirectHistory.AttacksPlayed]+1 == effect.Threshold;
        if (effect.Event is "next_attack" or "next_attacks_this_turn")
            return (p.Flags & HotPowerFlags.BoolAux) == 0 && ChaosTurnRules.Remaining(in p,rules,effect.Root)>0;
        bool zero = effect.Event == "first_zero_cost_attack_played_each_turn";
        if (zero && ((uint)args.CardIdx >= s.TotalCardCount || HotCombatEngine.GetEffectiveEnergyCost(in s,in s.Cards[args.CardIdx],cold,rules) != 0)) return false;
        bool playing=args.CardIdx>=s.PlayStart && args.CardIdx<s.TotalCardCount;
        return (!playing || scratch.CurrentPlayIndex == 0) &&
            s.Counters[(int)(zero ? HotCounterSlot.ZeroCostAttackStartsThisTurn : HotCounterSlot.AttackPlayStartsThisTurn)] <= (playing ? 1 : 0);
    }

    private static int StrikeCount(in CombatHotState s, HotRules rules)
    {
        int count=0;
        for(int i=0;i<s.TotalCardCount;i++) if(rules.Cards[s.Cards[i].CardDefId].IsStrikeTag) count++;
        return count;
    }

    private static bool Has(in CombatHotState s, HotRules rules, CombatRuleKind kind)
    {
        for (int i = 0; i < s.PowerCount; i++)
            if (s.Powers[i].OwnerSlot == 0 && ChaosTurnRules.ProgramFor(in s.Powers[i], rules)?.Rules?.Any(r => r.Kind == kind) == true)
                return true;
        return false;
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "ComputeModifiedDamage"),
            postfix: new HarmonyMethod(typeof(ChaosCombatRules), nameof(UnpoweredDamage)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.HasEffectiveRetainKeyword)),
            postfix: new HarmonyMethod(typeof(ChaosCombatRules), nameof(ShivRetain)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.GetEffectiveEnergyCost)),
            postfix: new HarmonyMethod(typeof(ChaosCombatRules), nameof(FreeCost)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "RunPlayerTurnEnd"),
            transpiler: new HarmonyMethod(typeof(ChaosCombatRules), nameof(WrapFlushCheck)));
    }

    private static void FreeCost(in CombatHotState s, in HotCard card, HotRules rules, ref int __result)
    {
        if (__result <= 0 || (card.Flags & HotCardFlags.CostsX) != 0 || (s.ActiveHookMask & (ulong)HotHookMask.ModifyEnergyCost)==0) return;
        var type = rules.Cards[card.CardDefId].Type;
        for (int i=0;i<s.PowerCount;i++)
        {
            ref readonly var power = ref s.Powers[i];
            if (power.OwnerSlot != 0 || ChaosTurnRules.ProgramFor(in power,rules)?.Rules is not { } effects) continue;
            foreach(var effect in effects)
                if (type == CardType.Skill && effect.Kind == CombatRuleKind.FreeSkills ||
                    type == CardType.Attack && effect.Kind == CombatRuleKind.FreeAttack && ChaosTurnRules.Remaining(in power,rules,effect.Root)>0)
                { __result=0; return; }
        }
    }

    private static void UnpoweredDamage(in CombatHotState s, HotRules rules, byte dealerSlot, byte targetSlot,
        bool isPoweredAttack, bool capOnlyModifiers, ref decimal __result)
    {
        if (isPoweredAttack || capOnlyModifiers || dealerSlot != 0 || __result <= 0
            || HotCombatEngine.GetPowerAmountById(in s, rules, targetSlot, HotPowerId.VulnerablePower) <= 0) return;
        for (int i = 0; i < s.PowerCount; i++)
        {
            var effects = ChaosTurnRules.ProgramFor(in s.Powers[i], rules)?.Rules;
            if (s.Powers[i].OwnerSlot == 0 && effects != null)
                foreach (var rule in effects)
                    if (rule.Kind == CombatRuleKind.VulnerableBonus) { __result *= 1m + rule.Amount / 100m; break; }
        }
    }

    private static void ShivRetain(in CombatHotState s, in HotCard card, HotRules rules, ref bool __result)
    {
        if (!__result && rules.Cards[card.CardDefId].IsShivTag) __result = Has(in s, rules, CombatRuleKind.RetainShivs);
    }

    private static IEnumerable<CodeInstruction> WrapFlushCheck(IEnumerable<CodeInstruction> instructions)
    {
        var stock = AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.GetPowerAmountById));
        var replacement = AccessTools.DeclaredMethod(typeof(ChaosCombatRules), nameof(FlushPowerAmount));
        CodeInstruction? prev = null;
        int matched = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(stock) && prev?.LoadsConstant((long)HotPowerId.RetainHandPower) == true)
            {
                instruction.operand = replacement;
                matched++;
            }
            yield return instruction;
            prev = instruction;
        }
        if (matched != 1) throw new InvalidOperationException("The hand discard check in CombatSolver changed.");
    }

    private static int FlushPowerAmount(in CombatHotState s, HotRules rules, byte owner, HotPowerId id)
        => Has(in s, rules, CombatRuleKind.RetainHand) ? 1 : HotCombatEngine.GetPowerAmountById(in s, rules, owner, id);
}
