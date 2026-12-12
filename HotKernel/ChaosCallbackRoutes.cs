using System.Reflection.Emit;
using System.Reflection;
using System.Collections.Concurrent;
using AutoAnthony;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

// Operands and targets of the card-owned draw callback are absent from the catalog.
// Read this method once, without creating a game object or invoking any AA callback.
internal static class ChaosCallbackRoutes
{
    internal readonly record struct DrawChange(int Minimum, int Sign)
    {
        internal int Apply(int amount) => checked(Sign * Math.Max(Minimum, amount));
    }

    private sealed record DrawProgram(DrawChange Cost, DrawChange Damage);
    private enum DrawPath { Full, Cost, Damage, Other }
    private static readonly Lazy<DrawProgram?> Draw = new(() => ReadDraw(DrawPath.Full));
    private static readonly Lazy<DrawProgram?> CostPath = new(() => Draw.Value ?? ReadDraw(DrawPath.Cost));
    private static readonly Lazy<DrawProgram?> DamagePath = new(() => Draw.Value ?? ReadDraw(DrawPath.Damage));
    private static readonly Lazy<bool> OtherDraws = new(() => Draw.Value != null || ReadDraw(DrawPath.Other) != null);
    private static readonly Lazy<int?> MelodyRepeats = new(ReadMelodyRepeats);
    internal static int AddedMelodyPlays => MelodyRepeats.Value ?? throw new InvalidOperationException("Unrecognized melody replay callback");
    internal static DrawChange DrawDamage => DamagePath.Value?.Damage ?? throw new InvalidOperationException("Unrecognized draw damage callback");
    internal static DrawChange DrawCost => CostPath.Value?.Cost ?? throw new InvalidOperationException("Unrecognized draw cost callback");

    internal static bool Accepts(GeneratorOperation op)
    {
        if (!KnownCardType(typeof(ChaosCardModel)) || !OtherDraws.Value) return false;
        if (op.Template == "R:DamageUpWhenDrawn") return DamagePath.Value != null;
        if (op.Template == "R:CostDownWhenDrawn") return CostPath.Value != null;
        if (op.Template is "F:ReplayMelodyCards" or "F:MelodyReplay" or "F:ReplayWahCho")
            return MelodyRepeats.Value.HasValue;
        if (!ChaosOperationExecutor.RequiresCompositePower(op)) return true;
        if (!KnownCardType(typeof(ChaosCompositePower))) return false;
        return op.RuntimeSpec?.Trigger is { Kind: var kind } ? PowerEvents(kind).Length != 0 :
            RuleCallbacks(op.RuntimeSpec?.Variant).Length != 0;
    }

    // A new override can run even on cards with no new printed operations. Use the game's hook
    // dispatcher to identify callbacks, including new hook names, and inspect only the carrier in use.
    private static readonly HashSet<string> GameHooks = typeof(Hook).GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Static).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
    private static readonly Lazy<HashSet<string>> KnownHooks = new(() =>
    {
        using var stream = typeof(ChaosCallbackRoutes).Assembly.GetManifestResourceStream("EffectCallbacks.tsv")
            ?? throw new InvalidDataException("Missing native callback inventory");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
    });
    private static readonly ConcurrentDictionary<Type,bool> KnownTypes = new();

    internal static bool KnownCardType(Type type) => KnownTypes.GetOrAdd(type, static owner =>
    {
        for (var t = owner; t != null && t != typeof(CardModel) && t != typeof(PowerModel); t = t.BaseType)
        {
            // Game classes provide the stock focus lifecycle. Only AA and derived mod classes
            // can add an implementation that the bridge would otherwise overlook.
            if (t.Assembly == typeof(CardModel).Assembly) break;
            if (!DeclaredHooks(t).All(KnownHooks.Value.Contains)) return false;
        }
        return true;
    });

    internal static IEnumerable<string> ReferenceHookInventory()
    {
        Type[] types;
        try { types = typeof(ChaosCardModel).Assembly.GetTypes(); }
        catch (ReflectionTypeLoadException) { throw new InvalidDataException("AA callback inventory requires all of its installed dependencies"); }
        return types.Where(t => typeof(ChaosCardModel).IsAssignableFrom(t) || t == typeof(ChaosCompositePower) ||
            t == typeof(ChaosMelodyReplayPower) || t == typeof(ChaosTemporaryFocusPower) || t == typeof(ChaosTemporaryFocusDownPower))
            .SelectMany(DeclaredHooks).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<string> DeclaredHooks(Type type)
    {
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (!method.IsVirtual || method.GetBaseDefinition() == method) continue;
            string name = method.Name;
            bool eventHook = !method.IsSpecialName && (GameHooks.Contains(name) || name.StartsWith("After",StringComparison.Ordinal) ||
                name.StartsWith("Before",StringComparison.Ordinal) || name.StartsWith("Modify",StringComparison.Ordinal) ||
                name.StartsWith("TryModify",StringComparison.Ordinal) || name.StartsWith("Should",StringComparison.Ordinal));
            if (!eventHook && name is not ("OnPlay" or "OnUpgrade" or "AfterCloned" or "DeepCloneFields" or
                "AfterDowngraded" or "AfterDeserialized" or "AfterApplied" or "AfterRemoved" or "GetResultLocationForCardPlay" or
                "get_IsPlayable" or "get_CanonicalEnergyCost" or "get_CanonicalStarCost" or "get_HasEnergyCostX" or "get_HasStarCostX" or
                "get_CanonicalKeywords" or "get_CanonicalVars" or "get_Tags" or "get_Type" or "get_TargetType" or "get_Rarity" or
                "get_GainsBlock" or "get_Pool" or "get_MaxUpgradeLevel" or "get_CanBeGeneratedInCombat" or "get_IsAllowedInBlitz" or
                "get_OriginModel" or "get_IsPositive" or "get_InstanceType" or "get_StackType")) continue;
            yield return type.FullName + "\t" + method;
        }
    }

    private static List<CodeInstruction> Instructions(MethodInfo method, out Dictionary<Label,int> labels)
    {
        var patches = Harmony.GetPatchInfo(method);
        if (patches != null && (patches.Prefixes.Count != 0 || patches.Postfixes.Count != 0 || patches.Finalizers.Count != 0))
            throw new InvalidDataException("AA callback has an external wrapper");
        var code = new List<CodeInstruction>();
        labels = new Dictionary<Label,int>();
        foreach (var ins in PatchProcessor.GetCurrentInstructions(method))
        {
            foreach (var label in ins.labels) labels.Add(label,code.Count);
            if (ins.opcode != OpCodes.Nop) code.Add(ins);
        }
        return code;
    }

    private static int Integer(CodeInstruction ins)
    {
        if (ins.opcode == OpCodes.Ldc_I4 || ins.opcode == OpCodes.Ldc_I4_S) return Convert.ToInt32(ins.operand);
        if (ins.opcode.Value >= OpCodes.Ldc_I4_M1.Value && ins.opcode.Value <= OpCodes.Ldc_I4_8.Value)
            return ins.opcode.Value - OpCodes.Ldc_I4_0.Value;
        throw new InvalidDataException("Expected an Int32 literal");
    }

    private static int? ReadMelodyRepeats()
    {
        try
        {
            var code = Instructions(AccessTools.DeclaredMethod(typeof(ChaosMelodyReplayPower),"ModifyCardPlayCount"),out var labels);
            bool Branch(int i, OpCode longOp, OpCode shortOp, int dest) => (code[i].opcode == longOp || code[i].opcode == shortOp)
                && labels[(Label)code[i].operand] == dest;
            if (code.Count != 17 || code[0].opcode != OpCodes.Ldarg_1 || !code[1].Calls(AccessTools.PropertyGetter(typeof(CardModel),"Owner")) ||
                !code[2].Calls(AccessTools.PropertyGetter(typeof(Player),"Creature")) || code[3].opcode != OpCodes.Ldarg_0 ||
                !code[4].Calls(AccessTools.PropertyGetter(typeof(PowerModel),"Owner")) || !Branch(5,OpCodes.Bne_Un,OpCodes.Bne_Un_S,11) ||
                code[6].opcode != OpCodes.Ldarg_1 || code[7].opcode != OpCodes.Ldarg_0 ||
                !code[8].Calls(AccessTools.PropertyGetter(typeof(ChaosMelodyReplayPower),"Mask")) ||
                !code[9].Calls(AccessTools.DeclaredMethod(typeof(ChaosFoolMelodies),"Matches",[typeof(CardModel),typeof(int)])) ||
                !Branch(10,OpCodes.Brtrue,OpCodes.Brtrue_S,13) || code[11].opcode != OpCodes.Ldarg_3 || code[12].opcode != OpCodes.Ret ||
                code[13].opcode != OpCodes.Ldarg_3 || code[15].opcode != OpCodes.Add || code[16].opcode != OpCodes.Ret) return null;
            var repeats = Integer(code[14]);
            return repeats is > 0 and <= short.MaxValue ? repeats : null;
        }
        catch (Exception) { return null; }
    }

    private static DrawProgram? ReadDraw(DrawPath path)
    {
        try
        {
            var method = AccessTools.DeclaredMethod(typeof(ChaosCardModel), "AfterCardDrawn");
            var code = Instructions(method,out var labels);
            int pc = 0;
            static void Need(bool ok) { if (!ok) throw new InvalidDataException("Unknown AA draw callback"); }
            void Op(OpCode op) => Need(code[pc++].opcode == op);
            void Call(Type owner, string name, params Type[] args) =>
                Need(code[pc++].Calls(AccessTools.DeclaredMethod(owner, name, args)));
            void Completed() { Call(typeof(Task), "get_CompletedTask"); Op(OpCodes.Ret); }
            int Constant() => Integer(code[pc++]);
            int Branch(OpCode longForm, OpCode shortForm)
            {
                var ins = code[pc++];
                Need(ins.opcode == longForm || ins.opcode == shortForm);
                return labels[(Label)ins.operand];
            }
            int Store() { var ins=code[pc++]; Need(ins.IsStloc()); return ins.LocalIndex(); }
            void Local(int slot) { var ins=code[pc++]; Need(ins.IsLdloc() && ins.LocalIndex() == slot); }
            void Operations()
            {
                Op(OpCodes.Ldarg_0); Call(typeof(ChaosCardModel),"get_Generated"); Call(typeof(GeneratedCard),"get_Operations");
            }
            Op(OpCodes.Ldarg_2); Op(OpCodes.Ldarg_0);
            int start = Branch(OpCodes.Beq, OpCodes.Beq_S);
            Completed(); Need(pc == start && Constant() == 0);
            int i = Store(), test = Branch(OpCodes.Br, OpCodes.Br_S), body = pc;
            Operations(); Local(i); Call(typeof(IReadOnlyList<GeneratorOperation>),"get_Item",typeof(int));
            int element = Store();
            int Select(string template)
            {
                Local(element); Call(typeof(GeneratorOperation),"get_Template"); Need(code[pc++].Is(OpCodes.Ldstr,template));
                Call(typeof(string),"op_Equality",typeof(string),typeof(string));
                return Branch(OpCodes.Brfalse, OpCodes.Brfalse_S);
            }
            int Amount()
            {
                int minimum = Constant();
                Need(minimum is >= 0 and <= short.MaxValue);
                Op(OpCodes.Ldarg_0); Local(i); Call(typeof(ChaosCardModel),"OperationAmount",typeof(int));
                Call(typeof(Math),"Max",typeof(int),typeof(int)); return minimum;
            }
            var cost = default(DrawChange);
            var damage = default(DrawChange);
            int damageBranch = Select("R:CostDownWhenDrawn"), afterCost = -1;
            Need(damageBranch > pc);
            if (path is DrawPath.Full or DrawPath.Cost)
            {
                Op(OpCodes.Ldarg_0); Call(typeof(CardModel),"get_EnergyCost");
                int minimum = Amount(), sign = 1;
                if (code[pc].opcode == OpCodes.Neg) { pc++; sign = -1; }
                Need(Constant() == 0); Call(typeof(CardEnergyCost),"AddThisCombat",typeof(int),typeof(bool));
                afterCost = Branch(OpCodes.Br,OpCodes.Br_S); Need(pc == damageBranch);
                cost = new(minimum,sign);
            }
            pc = damageBranch;
            int advance = Select("R:DamageUpWhenDrawn");
            Need(advance > pc && (afterCost < 0 || afterCost == advance));
            if (path is DrawPath.Full or DrawPath.Damage)
            {
                Op(OpCodes.Ldarg_0); Op(OpCodes.Ldarg_0); Call(typeof(ChaosCardModel),"get_ExtraDamage");
                int minimum = Amount();
                var arithmetic = code[pc++].opcode;
                Need(arithmetic == OpCodes.Add || arithmetic == OpCodes.Sub);
                Call(typeof(ChaosCardModel),"set_ExtraDamage",typeof(int)); Need(pc == advance);
                damage = new(minimum,arithmetic == OpCodes.Add ? 1 : -1);
            }
            pc = advance; Local(i); Need(Constant() == 1); Op(OpCodes.Add); Need(Store() == i && pc == test);
            Local(i); Operations(); Call(typeof(IReadOnlyCollection<GeneratorOperation>),"get_Count");
            Need(Branch(OpCodes.Blt,OpCodes.Blt_S) == body); Completed(); Need(pc == code.Count);
            return new(cost,damage);
        }
        catch (Exception) { return null; }
    }

    internal static IEnumerable<string> MethodsFor(GeneratorOperation op)
    {
        var auxiliary = op.Template switch {
            "D:GainTemporaryFocus" or "D:GainTemporaryFocusPerUniqueOrb" => ChaosAuxPowers.Kind.PositiveFocus,
            "D:LoseTemporaryFocus" => ChaosAuxPowers.Kind.NegativeFocus,
            // The same printed recipe may bind to a different melody subset on a generated card.
            "F:ReplayMelodyCards" or "F:ReplayWahCho" or "F:MelodyReplay" => ChaosAuxPowers.Kind.Melody,
            _ => (ChaosAuxPowers.Kind?)null };
        if (auxiliary.HasValue)
            foreach (var method in AuxiliaryMethods(auxiliary.Value)) yield return method;
        foreach (var hook in CardCallbacks(op.Template)) yield return "Card." + hook;
        if (op.Template == "C:whenThisCardExhausted") yield return "SelfExhaust.Postfix";
        foreach (var hook in LinkedCallbacks(op)) yield return "Power." + hook;
        if (!ChaosOperationExecutor.RequiresCompositePower(op)) yield break;
        yield return "Executor.ArmCompositePower";
        yield return "Power.ConfigureCore";
        yield return "Power.AfterApplied";
        yield return "Power.IndexedTriggers";
        yield return "Power.AfterSideTurnEnd";
        if (op.RuntimeSpec?.Trigger is { Kind: var kind })
        {
            foreach (var hook in PowerEvents(kind)) yield return "Power." + hook;
            if (kind != "vulnerable_enemy_damage_reduction") yield return "Power.FireTriggerAt";
        }
        else foreach (var hook in RuleCallbacks(op.RuntimeSpec?.Variant)) yield return "Power." + hook;
    }

    private static string[] AuxiliaryMethods(ChaosAuxPowers.Kind kind) => kind switch
    {
        ChaosAuxPowers.Kind.Melody => ["Replay.AfterModifyingCardPlayCount","Replay.AfterSideTurnEnd","Replay.get_Mask","Replay.set_Mask",
            "Replay.get_ThisTurn","Replay.set_ThisTurn","Replay.get_Type","Replay.get_StackType","Replay.get_InstanceType","MelodyCards.Matches"],
        ChaosAuxPowers.Kind.PositiveFocus => ["FocusUp.get_OriginModel"],
        _ => ["FocusDown.get_IsPositive","FocusDown.get_OriginModel"]
    };

    internal static IEnumerable<string> AuxiliaryRoots => Enum.GetValues<ChaosAuxPowers.Kind>().SelectMany(AuxiliaryMethods);
    internal static bool AcceptsAuxiliary(ChaosAuxPowers.Kind kind) =>
        KnownCardType(kind switch { ChaosAuxPowers.Kind.Melody => typeof(ChaosMelodyReplayPower),
            ChaosAuxPowers.Kind.PositiveFocus => typeof(ChaosTemporaryFocusPower), _ => typeof(ChaosTemporaryFocusDownPower) }) &&
        (kind != ChaosAuxPowers.Kind.Melody || MelodyRepeats.Value.HasValue) && AuxiliaryMethods(kind).All(ChaosEffectContract.MethodMatches);

    private static string[] CardCallbacks(string template) => template switch
    {
        "R:DamageUpWhenDrawn" => ["get_ExtraDamage","set_ExtraDamage"],
        "NCR:CostDownPerVoidPlayed" => ["AfterCardEnteredCombat","BeforeCardPlayed","TotalOperationAmount"],
        "C:whileInCombat" or "C:whileInCombatSkillCostReduction" => ["AfterCardEnteredCombat","BeforeCardPlayed","CostReductionType","CostReductionPerPlay"],
        "NCR:SetCostZeroIfOstyAttacked" => ["AfterCardEnteredCombat","AfterAttack","HasOstyAttackedThisTurn"],
        "NCR:CostDownWhenCreatureDies" => ["AfterDeath","TotalOperationAmount"],
        "D:CostDownWhenStatusGenerated" => ["AfterCardGeneratedForCombat","TotalOperationAmount"],
        "F:CostPerMelody" or "F:CostIfWahKi" => ["TryModifyEnergyCostInCombat"],
        "C:playableIfDrawPileEmpty" => ["get_IsPlayable"],
        "CL:ReturnThisToHand" => ["BeforeHandDraw"],
        "NCR:ReturnFromDiscardOnHighCostPlay" or "R:ReturnAfterSkillsPlayed" => ["AfterCardPlayedLate"],
        "R:PlayAtTurnEndIfTopOfDraw" or "C:AtTurnEndIfInExhaust" => ["AfterAutoPostPlayPhaseEntered"],
        "R:AtTurnStartIfInExhaust" => ["AfterAutoPrePlayPhaseEnteredEarly"],
        "C:whenThisCardExhausted" => ["FireSelfExhaustTriggers"],
        "F:WhileDiscardArrowShot" => ["AfterArrowShot"],
        "F:WhenThisDislodgesArrow" => ["AfterArrowDislodged"],
        _ => []
    };

    private static string[] RuleCallbacks(string? variant) => variant switch
    {
        "vulnerable_enemy_damage_bonus" or "weak_enemy_attack_damage_bonus" => ["ModifyDamageMultiplicative"],
        "retain_block_between_turns" => ["ShouldClearBlock"],
        "first_card_block_doubled_each_turn" => ["ModifyBlockMultiplicative"],
        "skills_cost_zero" => ["TryModifyEnergyCostInCombatLate"],
        "first_derivative_bonus_damage" => ["ModifyDamageAdditive"],
        "derivative_retain" => ["TryModifyKeywordsInCombat","AfterRemoved"],
        "retain_hand_at_turn_end" => ["ShouldFlush"],
        "die_on_unblocked_attack" => ["AfterDamageReceived"],
        _ => []
    };

    private static string[] LinkedCallbacks(GeneratorOperation op) => (op.Template,op.RuntimeSpec?.Variant) switch
    {
        ("D:ReplayEventCard", _) => ["ModifyCardPlayCount","AfterModifyingCardPlayCount","BeforeSideTurnStart","GetTurnStartSchedule"],
        ("I:ReplayAttack", _) => ["ModifyCardPlayCount","AfterModifyingCardPlayCount"],
        ("N:Exhaust","referenced") => ["ModifyCardPlayResultLocation"],
        ("I:SetCostZero",_) => ["TryModifyEnergyCostInCombatLate","BeforeCardPlayed"],
        ("M:TriggeredAttackDamagePercent", _) => ["ModifyDamageMultiplicative"],
        ("M:DamagePerExhaustCard",_) or ("M:base","exhaust_pile_scaled" or "vulnerable_scaled" or "strike_count_scaled") => ["ModifyDamageAdditive"],
        _ => []
    };

    private static string[] PowerEvents(string kind) => kind switch
    {
        "turn_start" or "next_turn_start" or "next_turns_start" =>
            ["AfterSideTurnStart","AfterPlayerTurnStart","AfterAutoPrePlayPhaseEntered","GetTurnStartSchedule"],
        "turns_elapsed" => ["BeforeSideTurnEnd"],
        "turn_end" => ["AfterAutoPostPlayPhaseEntered"],
        "card_exhausted" => ["AfterCardExhausted"],
        "card_generated" or "status_generated" or "sadness_generated" => ["AfterCardGeneratedForCombat"],
        "first_status_drawn_each_turn" => ["AfterCardDrawn","BeforeSideTurnStart"],
        "card_drawn_during_turn" or "strike_card_drawn" or "ethereal_card_drawn" or "card_drawn" or "cards_drawn_threshold" => ["AfterCardDrawn"],
        "first_attack_or_skill_each_turn" or "first_zero_cost_attack_played_each_turn" or "cards_played_this_turn_threshold" or
            "all_melodies_gained" => ["AfterCardPlayed","BeforeSideTurnStart"],
        "card_played" or "ethereal_card_played" or "skill_played" or "attack_played" or "power_played" or "derivative_played" or
            "nth_attack_played_this_turn" or "first_attack_played_each_turn" or "first_card_played_each_turn" or
            "next_attack" or "next_attacks_this_turn" or "melody_gained" or "wah_melody_gained" or "cho_melody_gained" or
            "ki_melody_gained" => ["AfterCardPlayed"],
        "energy_cost_at_least_card_played" => ["BeforeCardPlayed"],
        "block_gained" => ["AfterBlockGained"],
        "attack_received" => ["AfterDamageReceived"],
        "vulnerable_applied" or "doom_applied" or "enemy_debuff_applied" => ["AfterPowerAmountChanged"],
        "vulnerable_enemy_damage_reduction" => ["ModifyDamageMultiplicative"],
        "owner_hp_lost_during_turn" or "osty_hp_lost" => ["AfterCurrentHpChanged"],
        "attack_damaged_enemy" or "attack_dealt_damage" => ["AfterDamageGiven"],
        "energy_spent_threshold" => ["AfterEnergySpent"],
        "stars_spent_threshold" => ["AfterStarsSpent"],
        "stars_spent_or_gained" => ["AfterCardPlayed","AfterStarsGained"],
        "orb_channeled" => ["AfterOrbChanneled"],
        "lightning_orb_evoked" => ["AfterOrbEvoked"],
        "draw_pile_shuffled" => ["AfterShuffle"],
        "next_non_minion_enemy_death_this_turn" => ["AfterDeath"],
        "arrow_dislodged" => ["AfterArrowDislodged"],
        "next_shot_kills" => ["AfterArrowShot","BeforeAttack","AfterAttack","AfterDeath","AfterCardPlayed"],
        "arrow_impaled" => ["AfterArrowImpaled"],
        "first_arrow_dislodged_each_turn" => ["AfterArrowDislodged","BeforeSideTurnStart"],
        _ => []
    };
}
