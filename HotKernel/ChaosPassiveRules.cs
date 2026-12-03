using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosPassiveRules
{
    private enum Rule
    {
        None, AttackCost, SkillCost, EtherealCost, StatusCost, DeathCost, OstyCost, DrawCost, DrawDamage, UnsupportedDrawDamage,
        MelodyCost, MelodySubsetCost, EmptyDraw, SkillReturn, HighCostReturn, LastTurnReturn, TopEnd,
        ExhaustStart, ExhaustEnd, ExhaustSelf, ArrowInDiscard, Dislodge,
    }

    private static Rule Kind(string template) => template switch
    {
        "C:whileInCombat" => Rule.AttackCost, "C:whileInCombatSkillCostReduction" => Rule.SkillCost,
        "NCR:CostDownPerVoidPlayed" => Rule.EtherealCost, "D:CostDownWhenStatusGenerated" => Rule.StatusCost,
        "NCR:CostDownWhenCreatureDies" => Rule.DeathCost, "NCR:SetCostZeroIfOstyAttacked" => Rule.OstyCost,
        "R:CostDownWhenDrawn" => Rule.DrawCost, "R:DamageUpWhenDrawn" => Rule.DrawDamage,
        "F:CostPerMelody" => Rule.MelodyCost, "F:CostIfWahKi" => Rule.MelodySubsetCost,
        "C:playableIfDrawPileEmpty" => Rule.EmptyDraw, "R:ReturnAfterSkillsPlayed" => Rule.SkillReturn,
        "NCR:ReturnFromDiscardOnHighCostPlay" => Rule.HighCostReturn, "CL:ReturnThisToHand" => Rule.LastTurnReturn,
        "R:PlayAtTurnEndIfTopOfDraw" => Rule.TopEnd, "R:AtTurnStartIfInExhaust" => Rule.ExhaustStart,
        "C:AtTurnEndIfInExhaust" => Rule.ExhaustEnd, "C:whenThisCardExhausted" => Rule.ExhaustSelf,
        "F:WhileDiscardArrowShot" => Rule.ArrowInDiscard, "F:WhenThisDislodgesArrow" => Rule.Dislodge,
        _ => Rule.None
    };

    internal static bool HasRule(string template) => Kind(template) != Rule.None;

    internal static bool TryDamageDelta(ChaosCardModel card, out short delta)
    {
        delta = 0;
        if (card.ExtraDamage == 0) return true;
        if (!ChaosOperationCatalog.ProjectsDrawDamage(card.Generated.Operations,card.Generated) ||
            card.ExtraDamage < 0 && ChaosCallbackRoutes.DrawDamage.Sign >= 0) return false;
        delta = (short)Math.Clamp(card.ExtraDamage,short.MinValue,short.MaxValue);
        return true;
    }
    private sealed record Entry(Rule Rule, int Amount, int MelodyMask, ChaosDirectStep[]? ExhaustPayoff,
        DirectValue DrawX = default, int DoubleXAt = 0);
    private sealed record Profile(Entry[] Base, Entry[] Plus);
    private static readonly ConditionalWeakTable<HotCardDef, Profile> Captures = new();
    private static readonly ConditionalWeakTable<HotRules, Profile?[]> Frozen = new();
    private static readonly PropertyInfo HookMaskProperty = AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.HookMask));

    internal static void Capture(HotCardDef def, GeneratedCard card)
    {
        if (!card.Operations.Any(o => HasRule(o.Template))) return;
        var basic = Read(card,card.Operations,false);
        var plus = Read(card,CardUpgradeGenerator.GetUpgradedOperations(card),true);
        var mask = HotHookMask.None;
        foreach (var entry in basic.Concat(plus)) mask |= entry.Rule switch
        {
            Rule.AttackCost or Rule.SkillCost or Rule.EtherealCost => HotHookMask.BeforeCardPlayed,
            Rule.DrawCost or Rule.DrawDamage or Rule.UnsupportedDrawDamage => HotHookMask.AfterCardDrawn,
            Rule.LastTurnReturn => HotHookMask.BeforeHandDraw | HotHookMask.AfterCardPlayed,
            Rule.TopEnd or Rule.ExhaustEnd => HotHookMask.AfterAutoPostPlay,
            Rule.HighCostReturn or Rule.SkillReturn => HotHookMask.AfterCardPlayed,
            _ => HotHookMask.None
        };
        HookMaskProperty.SetValue(def, def.HookMask | mask);
        Captures.Add(def, new(basic, plus));
    }

    private static Entry[] Read(GeneratedCard card, IReadOnlyList<GeneratorOperation> ops, bool upgraded)
    {
        var result = new List<Entry>();
        bool attackCost = ops.Any(op => Kind(op.Template) == Rule.AttackCost);
        for (int i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            var kind = Kind(op.Template);
            if (kind == Rule.None || kind == Rule.SkillCost && attackCost ||
                kind is Rule.AttackCost or Rule.SkillCost or Rule.HighCostReturn && result.Any(x => x.Rule == kind)) continue;
            if (kind == Rule.ExhaustSelf && !CardEffectRules.IsSelfExhaustEventTrigger(op)) continue;
            if (kind == Rule.DrawDamage && !ChaosOperationCatalog.ProjectsDrawDamage(ops,card,upgraded)) kind = Rule.UnsupportedDrawDamage;
            int amount = Amount(op);
            if (kind == Rule.HighCostReturn)
                amount = op.Parameters.TryGetValue("triggerIndex", out int parent) && (uint)parent < i ? Amount(ops[parent]) : 2;
            var payoff = kind == Rule.ExhaustSelf ? ExhaustPayoff(card.Type, ops, i) : null;
            DirectValue drawX = default;
            if (kind is Rule.DrawDamage or Rule.DrawCost) ChaosDirect.TrySpecialX(card,op,upgraded,out _,out drawX);
            result.Add(new(kind, amount, kind == Rule.MelodySubsetCost ? FoolMelodySubset.Mask(op) : 0, payoff, drawX,
                drawX.EnergyX || drawX.StarX ? ChaosDirect.DoubleXThreshold(card) : 0));
        }
        return result.ToArray();
    }

    private static int Amount(GeneratorOperation op)
    {
        var spec = op.RuntimeSpec!;
        string? id = ChaosOperationVariables.TryGetInitialSlot(op, out var initial) ? initial : OperationRuntimeSpecCompiler.UpgradeValueSlot(op);
        var value = spec.Values.FirstOrDefault(v => v.Id == id) ?? spec.Values.FirstOrDefault(v => v.Upgradable) ?? spec.Values.FirstOrDefault(v => v.Explicit);
        return value == null ? 0 : value.Source == "fixed" ? checked(value.BaseValue + value.Offset) : -1;
    }

    private static ChaosDirectStep[]? ExhaustPayoff(GeneratedCardType type, IReadOnlyList<GeneratorOperation> ops, int root)
    {
        var effects = new List<ChaosDirectStep>();
        for (int i = root + 1; i < ops.Count; i++)
        {
            var op = ops[i];
            if (!op.Parameters.TryGetValue("triggerIndex", out int parent) || parent != root) continue;
            if (!ChaosOperationCatalog.IsSimpleExhaustPayload(ops, i)) return null;
            var step = ChaosImmediateEffects.Compile(type, op, new(Amount(op)), triggered: true);
            if (step is not ({ Kind: DirectKind.Block } or { Kind: DirectKind.Native, Native.Op: HotCardOpKind.GainEnergy }))
                return null;
            effects.Add(step);
        }
        return effects.ToArray();
    }

    private static Profile?[] Index(HotRules rules)
    {
        var index = new Profile?[rules.Cards.Length];
        bool found = false;
        for (int i = 1; i < index.Length; i++)
        {
            var def = rules.Cards[i];
            if (def != null && (Captures.TryGetValue(def, out var profile) || def.CanonicalDefId < index.Length &&
                rules.Cards[def.CanonicalDefId] is { } canonical && Captures.TryGetValue(canonical, out profile)))
            {
                index[i] = profile;
                found = true;
            }
        }
        return found ? index : [];
    }

    private static Entry[] Entries(HotRules rules, in HotCard card) => Entries(rules, card.CardDefId, card.UpgradeLevel);
    internal static bool HasDrawDamage(HotRules rules, in HotCard card) => Entries(rules, in card).Any(e => e.Rule == Rule.DrawDamage);
    private static Entry[] Entries(HotRules rules, ushort id, byte level)
    {
        var index = Frozen.GetValue(rules, Index);
        return id < index.Length && index[id] is { } profile ? (level > 0 ? profile.Plus : profile.Base) : [];
    }

    internal static void Install(Harmony harmony)
    {
        void Patch(Type type, string name, string? pre = null, string? post = null, string? trans = null)
        {
            HarmonyMethod? Method(string? n) => n == null ? null : new(typeof(ChaosPassiveRules), n);
            harmony.Patch(AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.FullName, name),
                Method(pre), Method(post), Method(trans));
        }
        var engine = typeof(HotCombatEngine);
        InstallCardPhases(harmony);
        Patch(engine, nameof(HotCombatEngine.ApplyCardLevelAfterCardEnteredCombat), post: nameof(Entered));
        Patch(engine, nameof(HotCombatEngine.TriggerCardLevelAfterCardGenerated), post: nameof(Generated));
        Patch(engine, nameof(HotCombatEngine.GetEffectiveEnergyCost), trans: nameof(MelodyCostAtLocalCost));
        Patch(engine, "CheckCardIsPlayable", post: nameof(Playable));
        Patch(engine, "FireAfterCardExhausted", pre: nameof(BeforeExhausted), post: nameof(AfterExhausted));
        Patch(engine, nameof(HotCombatEngine.DispatchHooks), post: nameof(FireLateReturns));
        Patch(engine, "TriggerRightHandHandAfterCardPlayedLate", pre: nameof(KeepStockLate));
        Patch(typeof(HotRootBuilder), "CaptureCardPrivate", post: nameof(CaptureLastTurn));
        Patch(typeof(HotContinuationStamp), "AppendCard", post: nameof(StampLastTurn));
        Patch(typeof(HotRegentNecro), nameof(HotRegentNecro.OnPlayerSkillFinished), pre: nameof(KeepStockLate));
        Patch(typeof(HotRegentNecro), nameof(HotRegentNecro.OnAnyCreatureDeath), post: nameof(CreatureDied));
        Patch(typeof(HotRegentNecro), nameof(HotRegentNecro.NotifyOstyAttacked), post: nameof(OstyAttacked));
        Patch(typeof(HotRegentNecro), nameof(HotRegentNecro.TriggerExhaustedBombardments), pre: nameof(StartExhaust));
    }

    private static void Stop(HotRules rules, ushort id, string rule) =>
        throw new HotCapacityExceededException($"AutoAnthony branch: {rules.Cards[id].Entry} ({rule}).");

    private static void ApplyDrawn(ref HotCard card, ref HotColdSidecar? cold, HotRules rules)
    {
        foreach (var entry in Entries(rules, in card))
        {
            if (entry.Rule == Rule.UnsupportedDrawDamage) Stop(rules, card.CardDefId, "draw changes an unresolved damage channel");
            if (entry.Rule is not (Rule.DrawCost or Rule.DrawDamage)) continue;
            int amount = entry.Amount;
            if (entry.DrawX.EnergyX || entry.DrawX.StarX)
            {
                var payment = ChaosInstanceGrowth.GetPayment(rules.Cards[card.CardDefId],in card);
                int x = entry.DrawX.EnergyX ? payment.Energy : payment.Stars;
                if (entry.DoubleXAt > 0 && x >= entry.DoubleXAt) x = checked(2*x);
                amount = entry.DrawX.Resolve(x,x);
            }
            if (entry.Rule == Rule.DrawCost) HotCombatEngine.CostAddThisCombat(ref card, ref cold, ChaosCallbackRoutes.DrawCost.Apply(amount));
            else ChaosInstanceGrowth.AddScalar(rules.Cards[card.CardDefId],ref card,false,ChaosCallbackRoutes.DrawDamage.Apply(amount));
        }
    }

    private static void ApplyBeforePlay(ref HotCard card, ref HotColdSidecar? cold, HotRules rules, CardType type, bool ethereal)
    {
        int permanent = 0, temporary = 0;
        foreach (var entry in Entries(rules, in card))
        {
            if (entry.Rule == Rule.EtherealCost && ethereal) permanent += Math.Max(1, entry.Amount);
            if (entry.Rule == Rule.AttackCost && type == CardType.Attack || entry.Rule == Rule.SkillCost && type == CardType.Skill)
                temporary = Math.Max(1, entry.Amount);
        }
        if (permanent != 0) HotCombatEngine.CostAddThisCombat(ref card, ref cold, -CheckedCost(permanent));
        if (temporary != 0) HotCombatEngine.CostAddThisTurn(ref card, ref cold, -temporary);
    }

    private static int CheckedCost(long amount) => amount is >= 0 and <= short.MaxValue ? (int)amount :
        throw new HotCapacityExceededException("AutoAnthony captured cost reduction exceeds HotCard range.");

    private static void Entered(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, ushort cardUid)
    {
        if (cardUid == 0 || Frozen.GetValue(rules, Index).Length == 0) return;
        int idx = HotCombatEngine.FindCardIndexByUidAnyPile(in s, cardUid);
        if (idx < 0) return;
        ref var card = ref s.Cards[idx];
        if (Entries(rules, in card).Any(e => e.Rule == Rule.LastTurnReturn)) ChaosInstanceGrowth.SetLastPlayTurn(rules,ref card,0);
        if ((card.Flags & HotCardFlags.IsClone) != 0) return;
        int permanent = 0, temporary = 0;
        bool osty = false;
        foreach (var entry in Entries(rules, in card))
        {
            int amt = Math.Max(1, entry.Amount);
            switch (entry.Rule)
            {
                case Rule.EtherealCost: permanent = CheckedCost(permanent + (long)amt * s.HistoryEtherealPlays); break;
                case Rule.OstyCost: osty = s.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] > 0; break;
                case Rule.AttackCost: temporary = CheckedCost((long)amt * s.Counters[(int)HotCounterSlot.AttacksPlayedThisTurn]); break;
                case Rule.SkillCost: temporary = CheckedCost((long)amt * s.Counters[(int)HotCounterSlot.SkillsPlayedThisTurn]); break;
            }
        }
        if (permanent > 0) HotCombatEngine.CostAddThisCombat(ref card, ref cold, -permanent);
        if (osty) HotCombatEngine.CostSetThisTurn(ref card, ref cold, 0);
        if (temporary > 0) HotCombatEngine.CostAddThisTurn(ref card, ref cold, -temporary);
    }

    private static void Generated(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, ushort generatedCardDefId, bool createdByPlayer)
    {
        if (createdByPlayer && generatedCardDefId > 0 && rules.Cards[generatedCardDefId].Type == CardType.Status)
            ApplyCostEvent(ref s, ref cold, rules, Rule.StatusCost);
    }

    private static void CreatureDied(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules) => ApplyCostEvent(ref s, ref cold, rules, Rule.DeathCost);
    private static void OstyAttacked(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules) => ApplyCostEvent(ref s, ref cold, rules, Rule.OstyCost);
    private static void ApplyCostEvent(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, Rule rule)
    {
        if (Frozen.GetValue(rules, Index).Length == 0) return;
        for (int i = 0; i < s.TotalCardCount; i++)
        {
            ref var card = ref s.Cards[i];
            int amount = 0;
            foreach (var entry in Entries(rules, in card))
                if (entry.Rule == rule) amount = CheckedCost((long)amount + Math.Max(1, entry.Amount));
            if (amount == 0) continue;
            if (rule == Rule.OstyCost) HotCombatEngine.CostSetThisTurn(ref card, ref cold, 0);
            else if (rule == Rule.DeathCost) HotCombatEngine.CostAddThisCombat(ref card, ref cold, -amount);
            else HotCombatEngine.CostAddUntilPlayed(ref card, ref cold, -amount);
        }
    }

    private static IEnumerable<CodeInstruction> MelodyCostAtLocalCost(IEnumerable<CodeInstruction> instructions)
    {
        int matches = 0;
        var local = AccessTools.DeclaredMethod(typeof(HotCostModifiers), nameof(HotCostModifiers.GetLocalEnergyCost));
        var adjust = AccessTools.DeclaredMethod(typeof(ChaosPassiveRules), nameof(MelodyCost));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(local)) continue;
            yield return new(OpCodes.Ldarg_0);
            yield return new(OpCodes.Ldarg_1);
            yield return new(OpCodes.Ldarg_3);
            yield return new(OpCodes.Call, adjust);
            matches++;
        }
        if (matches != 1) throw new InvalidOperationException("CombatSolver local energy cost lookup changed.");
    }

    private static int MelodyCost(int cost, in CombatHotState s, in HotCard card, HotRules rules)
    {
        int discount = 0;
        foreach (var entry in Entries(rules, in card))
        {
            if (entry.Rule == Rule.MelodyCost) discount += entry.Amount * HotFoolTarot.CountMelodies(in s);
            if (entry.Rule == Rule.MelodySubsetCost)
                for (int i = 0; i < 3; i++)
                    if ((entry.MelodyMask & (1 << i)) != 0 && s.Fool.MelodyStarted[i] > 0) { discount += entry.Amount; break; }
        }
        return discount == 0 ? cost : Math.Max(0, cost - discount);
    }

    private static void Playable(in CombatHotState s, HotCardDef def, HotRules rules, ref bool __result)
    {
        if (__result && s.DrawCount > 0 && Entries(rules, def.DefId, 0).Any(e => e.Rule == Rule.EmptyDraw)) __result = false;
    }

    private static void BeforeExhausted(in CombatHotState s, int exhaustedIdx, out HotCard __state)
    {
        __state = s.Cards[exhaustedIdx];
    }

    private static void AfterExhausted(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, HotCard __state)
    {
        if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
        var entries = Entries(rules,in __state);
        if (entries.Length == 0) return;
        if (ChaosTurnRules.FirePile(ref s,ref cold,rules,scratch,in __state,"self_exhausted",-1,__state.CardUid)) return;
        foreach (var entry in entries)
        {
            if (entry.Rule == Rule.ExhaustSelf && entry.ExhaustPayoff == null) Stop(rules,__state.CardDefId,"unmodeled self-exhaust payoff");
            if (entry.ExhaustPayoff is not { } payoff) continue;
            foreach (var effect in payoff)
            {
                int amount = effect.ReadCurrentEnergy ? s.Energy : effect.Amount.Value;
                if (effect.Kind == DirectKind.Block)
                    HotCombatEngine.GainBlockInternal(ref s, ref cold, rules, scratch, 0, amount, effect.UnpoweredBlock == false, -1, 0,
                        isUnpowered: effect.UnpoweredBlock == true);
                else HotCombatEngine.GainEnergy(ref s, rules, amount);
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
            }
        }
    }

    private static ushort[] HeldCards(in CombatHotState s, HotRules rules, Rule rule, int start, int end)
    {
        if (Frozen.GetValue(rules,Index).Length == 0) return [];
        var list = new List<ushort>();
        for (int i = start; i < end; i++)
            if (Entries(rules,in s.Cards[i]).Any(e => e.Rule == rule)) list.Add(s.Cards[i].CardUid);
        return list.ToArray();
    }
    private static bool StartExhaust(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch)
    {
        if (!Phases(rules).ExhaustStart) return true;
        if (s.ExhaustCount == 0 || scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return false;
        Span<ushort> order = stackalloc ushort[256];
        int count = 0;
        for (int i = 0; i < s.TotalCardCount; i++)
            if (rules.Cards[s.Cards[i].CardDefId].CardId == HotCustomCardId.Bombardment ||
                Entries(rules, in s.Cards[i]).Any(e => e.Rule == Rule.ExhaustStart)) order[count++] = s.Cards[i].CardUid;
        foreach (ushort uid in order[..count])
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
            int i = HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Exhaust, uid);
            if (i < 0) continue;
            var source = s.Cards[i];
            if (rules.Cards[source.CardDefId].CardId == HotCustomCardId.Bombardment)
                HotCombatEngine.AutoPlayCard(ref s, ref cold, rules, scratch, i);
            else if (!ChaosTurnRules.FirePile(ref s, ref cold, rules, scratch, in source, "turn_start_if_self_in_exhaust", -1, uid))
                Stop(rules, source.CardDefId, "unmodeled exhaust-pile turn start");
        }
        return false;
    }
    private static void ExecutePile(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        Rule rule, HotPileKind pile, string kind, int target = -1, ushort eventUid = 0)
    {
        int first = pile == HotPileKind.Discard ? s.DiscardStart : s.ExhaustStart;
        int last = pile == HotPileKind.Discard ? s.ExhaustStart : s.PlayStart;
        foreach (var uid in HeldCards(in s,rules,rule,first,last))
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) break;
            int i = HotCombatEngine.FindCardIndexByUid(in s,pile,uid);
            if (i < 0) continue;
            var card = s.Cards[i];
            if (!ChaosTurnRules.FirePile(ref s,ref cold,rules,scratch,in card,kind,target,pile == HotPileKind.Exhaust ? uid : eventUid))
                Stop(rules,card.CardDefId,"unmodeled " + kind);
        }
    }
    internal static void ArrowSignal(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch, string kind, ref HotHookArgs args)
    {
        if (kind == "arrow_shot") ExecutePile(ref s,ref cold,rules,scratch,Rule.ArrowInDiscard,HotPileKind.Discard,"arrow_shot_if_self_in_discard",-1,args.CardUid);
        else if (args.CardUid != 0 && (uint)args.CardIdx < s.TotalCardCount && Entries(rules,in s.Cards[args.CardIdx]).Any(e => e.Rule == Rule.Dislodge))
        {
            var source = s.Cards[args.CardIdx];
            if (!ChaosTurnRules.FirePile(ref s,ref cold,rules,scratch,in source,"this_card_dislodges_arrow",args.TargetSlot - 3,args.CardUid))
                Stop(rules,source.CardDefId,"unmodeled dislodge payoff");
        }
    }
    private static void CaptureLastTurn(CardModel card, ref int __result)
    {
        if (card is ChaosCardModel aa && aa.Generated.Operations.Any(o => o.Template == "CL:ReturnThisToHand"))
            __result = HotRootBuilder.CaptureReturnNextTurnLastPlayTurn(card);
    }
    private static void StampLastTurn(StringBuilder text, in HotCard card, HotRules rules)
    {
        if (Entries(rules,in card).Any(e => e.Rule == Rule.LastTurnReturn) && ChaosInstanceGrowth.LastPlayTurn(rules,in card) is not 0 and var turn)
            text.Append("/AAreturn=").Append(turn);
    }

}
