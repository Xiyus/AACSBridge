using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosInstanceGrowth
{
    private sealed record Frame(int LastTurn = 0, int Aim = 0, string Amounts = "", int Energy = 0, int Stars = 0,
        ushort DupeOrigin = 0, int DamageExcess = 0, int BlockExcess = 0, int Snapshot = 0);
    private sealed class Layout(bool claws, bool hang, bool firstPlay, bool pileX, int[] aimVariables)
    {
        internal readonly bool Claws = claws, Hang = hang, FirstPlay = firstPlay;
        internal readonly bool PileX = pileX;
        internal readonly int[] AimVariables = aimVariables;
        internal readonly List<Frame> Frames = [];
        internal readonly Dictionary<Frame,int> Ids = [];
    }
    private static readonly ConditionalWeakTable<HotCardDef,Layout> Layouts = new();
    internal static void Capture(HotCardDef def, GeneratedCard card)
    {
        bool Has(string template) => card.Operations.Any(o => o.Template == template);
        bool claws = Has("D:IncreaseAllClaws"), hang = CardEffectRules.IsHangDamageFamily(card.Operations),
            first = Has("NCR:IfFirstPlayThisTurn"), pileX = UsesPastX(card);
        if (claws || hang || first || pileX || Has("CL:IncreaseRollingDamage") || Has("F:IncreaseAimRun") ||
            card.Operations.Any(o => o.Template is "I:IncreaseDamageThisCombat" or "I:AddExhaustedAttackDamage" or
                "NCR:IncreaseThisCardDamageRun" or "D:IncreaseThisCardBlockRun" or "R:DamageUpWhenDrawn"))
        {
            var aimVariables = card.Operations.Select((op,i) => op.Template == "F:Aim" && ChaosOperationVariables.TryGetInitialSlot(op,out _)
                ? Array.IndexOf(def.OrderedVarNames ?? [],ChaosOperationVariables.Name(op,i)) : -1).Where(i => i >= 0).ToArray();
            Layouts.AddOrUpdate(def,new(claws,hang,first,pileX,aimVariables));
        }
    }

    internal static void Copy(HotCardDef def, HotCardDef copy)
    {
        if (Layouts.TryGetValue(def,out var layout)) Layouts.AddOrUpdate(copy,layout);
    }
    internal static bool IsClaw(HotCardDef def) => Layouts.TryGetValue(def,out var l) && l.Claws;
    internal static bool IsHang(HotCardDef def) => Layouts.TryGetValue(def,out var l) && l.Hang;
    internal static bool FirstPlay(HotCardDef def) => Layouts.TryGetValue(def,out var l) && l.FirstPlay;
    private static bool UsesPastX(GeneratedCard card) => ChaosTurnRules.HasPileX(card) ||
        card.Type == GeneratedCardType.Attack && (card.Cost == -1 || card.HasStarCostX);

    // Positive CardPrivate retains the solver's last-play turn. Negative IDs refer to immutable
    // per-definition values, so clones and copied search branches never mutate a sibling.
    private static Frame Read(HotCardDef def, int key)
    {
        if (key >= 0) return new(LastTurn:key);
        if (!Layouts.TryGetValue(def,out var layout)) throw new HotCapacityExceededException("Missing AA operation growth layout");
        lock (layout.Frames) return layout.Frames[~key];
    }
    private static int Intern(HotCardDef def, Frame frame)
    {
        if (frame.Aim == 0 && frame.Amounts.Length == 0 && frame.Energy == 0 && frame.Stars == 0 &&
            frame.DupeOrigin == 0 && frame.DamageExcess == 0 && frame.BlockExcess == 0 && frame.Snapshot == 0) return frame.LastTurn;
        var layout = Layouts.GetValue(def,_ => new(false,false,false,false,[]));
        lock (layout.Frames)
        {
            if (layout.Ids.TryGetValue(frame,out int id)) return id;
            id = ~layout.Frames.Count;
            layout.Frames.Add(frame);
            layout.Ids.Add(frame,id);
            return id;
        }
    }
    internal static int LastPlayTurn(HotRules rules, in HotCard card) =>
        card.CardPrivate >= 0 ? card.CardPrivate : Read(rules.Cards[card.CardDefId], card.CardPrivate).LastTurn;
    internal static void SetLastPlayTurn(HotRules rules, ref HotCard card, int turn)
    {
        var def = rules.Cards[card.CardDefId];
        card.CardPrivate = card.CardPrivate >= 0 ? turn : Intern(def,Read(def,card.CardPrivate) with { LastTurn = turn });
    }
    internal static int Aim(HotCardDef def, in HotCard card) => card.CardPrivate >= 0 ? 0 : Read(def,card.CardPrivate).Aim;
    internal static int GetSnapshot(HotCardDef def, in HotCard card) =>
        card.CardPrivate >= 0 ? 0 : Read(def,card.CardPrivate).Snapshot;
    internal static void SetSnapshot(HotCardDef def, ref HotCard card, int id)
    {
        if (id != 0 || card.CardPrivate < 0)
            card.CardPrivate = Intern(def,Read(def,card.CardPrivate) with { Snapshot=id });
    }
    internal static int Damage(HotCardDef def, in HotCard card) => card.Var0Delta +
        (card.Var0Delta is short.MinValue or short.MaxValue && card.CardPrivate < 0 ? Read(def,card.CardPrivate).DamageExcess : 0);
    internal static int Block(HotCardDef def, in HotCard card) => card.Var1Delta +
        (card.Var1Delta == short.MaxValue && card.CardPrivate < 0 ? Read(def,card.CardPrivate).BlockExcess : 0);
    internal static void AddScalar(HotCardDef def, ref HotCard card, bool block, int amount)
    {
        if (amount == 0) return;
        int total = checked((block ? Block(def,in card) : Damage(def,in card)) + amount);
        short native = (short)Math.Clamp(total,short.MinValue,short.MaxValue);
        if (block) card.Var1Delta = native;
        else card.Var0Delta = native;
        if (total == native && card.CardPrivate >= 0) return;
        var frame = Read(def,card.CardPrivate);
        int excess = total - native;
        if (excess == (block ? frame.BlockExcess : frame.DamageExcess)) return;
        card.CardPrivate = Intern(def,block ? frame with { BlockExcess = excess } : frame with { DamageExcess = excess });
    }
    internal static ushort DupeOrigin(HotCardDef def, in HotCard card) =>
        card.CardPrivate >= 0 || !Layouts.TryGetValue(def,out _) ? (ushort)0 : Read(def,card.CardPrivate).DupeOrigin;
    internal static void SetDupeOrigin(HotCardDef def, ref HotCard card, ushort original) =>
        card.CardPrivate = Intern(def,Read(def,card.CardPrivate) with { DupeOrigin = original });
    internal static (int Energy,int Stars) GetPayment(HotCardDef def, in HotCard card)
    {
        if (card.CardPrivate >= 0) return (0,0);
        var frame = Read(def,card.CardPrivate);
        return (frame.Energy,frame.Stars);
    }
    internal static void SetPayment(HotCardDef def, ref HotCard card, int energy, int stars)
    {
        if (!Layouts.TryGetValue(def,out var layout) || !layout.PileX) return;
        if (energy < 0 || stars < 0) throw new HotCapacityExceededException("Negative captured AA X payment");
        card.CardPrivate = Intern(def,Read(def,card.CardPrivate) with { Energy=energy,Stars=stars });
    }
    internal static int Operation(HotCardDef def, in HotCard card, int operation) =>
        card.CardPrivate >= 0 ? 0 : Amount(Read(def,card.CardPrivate).Amounts,operation);
    private static int Amount(string values, int operation) => operation < 0 || operation * 2 >= values.Length ? 0 :
        values[2 * operation] | values[2 * operation + 1] << 16;
    internal static void Add(HotCardDef def, ref HotCard card, int operation, int amount)
    {
        if (amount <= 0) return;
        var frame = Read(def,card.CardPrivate);
        if (operation == -1) frame = frame with { Aim = checked(frame.Aim + amount) };
        else
        {
            int result = (int)Math.Min(int.MaxValue,(long)Amount(frame.Amounts,operation) + amount);
            var values = new char[Math.Max(frame.Amounts.Length,2 * (operation + 1))];
            frame.Amounts.CopyTo(0,values,0,frame.Amounts.Length);
            values[2 * operation] = (char)result;
            values[2 * operation + 1] = (char)(result >> 16);
            frame = frame with { Amounts = new(values) };
        }
        card.CardPrivate = Intern(def,frame);
    }
    internal static void Install(Harmony harmony)
    {
        // The hot formatter uses this helper for both deployment keys and pile continuations.
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendCardInstanceState"),
            postfix: new(typeof(ChaosInstanceGrowth), nameof(StampHot)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotImportSupport), nameof(HotImportSupport.FormatLiveChoiceCardKey)),
            postfix: new(typeof(ChaosInstanceGrowth), nameof(StampLive)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRootBuilder), "BuildCard"),
            postfix: new(typeof(ChaosInstanceGrowth), nameof(Import)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), "HandleModifyDamageMultiplicative"),
            postfix: new(typeof(ChaosInstanceGrowth), nameof(Hang)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotRules), nameof(HotRules.GetCardVarValue)),
            postfix: new(typeof(ChaosInstanceGrowth), nameof(AimValue)));
    }

    private static void StampHot(StringBuilder text, in HotCard card, HotCardDef def)
    {
        if ((card.Var0Delta != 0 || card.Var1Delta != 0) && ChaosHotImport.IsImported(def))
            text.Append(GrowthKey(Damage(def,in card), Block(def,in card)));
        if (!Layouts.TryGetValue(def,out var layout)) return;
        if (layout.FirstPlay && (card.Flags & HotCardFlags.FetchPlayedThisTurn) != 0) text.Append("|aaPlayed");
        if (card.CardPrivate >= 0) return;
        var frame = Read(def,card.CardPrivate);
        if (frame.Aim != 0) text.Append("|aaAim=").Append(frame.Aim);
        if (frame.Energy != 0 || frame.Stars != 0) text.Append(PaymentKey(frame.Energy,frame.Stars));
        for (int i=0; 2*i < frame.Amounts.Length; i++)
            if (Amount(frame.Amounts,i) is > 0 and var bonus) AppendOperation(text,i,bonus);
        if (frame.Snapshot != 0) text.Append(ChaosTurnRules.CardSnapshotStamp(def,frame.Snapshot,card.UpgradeLevel > 0));
    }

    internal static void StampLive(CardModel card, ref string __result)
    {
        if (card is not ChaosCardModel aa) return;
        if (aa.ExtraDamage != 0 || aa.ExtraBlock != 0) __result += GrowthKey(aa.ExtraDamage, aa.ExtraBlock);
        if (aa.Generated.Operations.Any(o => o.Template == "NCR:IfFirstPlayThisTurn") && PlayedThisTurn(aa)) __result += "|aaPlayed";
        if (aa.ExtraAim != 0) __result += "|aaAim=" + aa.ExtraAim.ToString(CultureInfo.InvariantCulture);
        if ((aa.ResolvedEnergyXValue != 0 || aa.ResolvedStarXValue != 0) && UsesPastX(aa.Generated))
            __result += PaymentKey(aa.ResolvedEnergyXValue,aa.ResolvedStarXValue);
        if (aa.OperationDamageGrowth.Length != 0)
        {
            var text = new StringBuilder(__result);
            for (int i=0; i < aa.Generated.Operations.Count; i++)
                if (aa.OperationDamageBonus(i) is > 0 and var bonus) AppendOperation(text,i,bonus);
            __result = text.ToString();
        }
        __result += ChaosTurnRules.LiveSnapshotStamp(aa);
    }
    private static bool PlayedThisTurn(CardModel card) => card.Owner?.PlayerCombatState is { } pcs && pcs.TurnNumber > 0 &&
        HotRootBuilder.CaptureReturnNextTurnLastPlayTurn(card) == pcs.TurnNumber;
    private static void AppendOperation(StringBuilder text, int operation, int bonus) =>
        text.Append("|aaOp").Append(operation).Append('=').Append(bonus);
    private static void Import(HotRootBuilder.BuilderContext ctx, CardModel card, ref HotCard __result)
    {
        if (card is not ChaosCardModel aa) return;
        var def = ctx.Cards[__result.CardDefId];
        if (FirstPlay(def) && PlayedThisTurn(card)) __result.Flags |= HotCardFlags.FetchPlayedThisTurn;
        if (!CanCaptureOperations(aa)) throw new HotCapacityExceededException("Invalid AA damage growth operation or Aim");
        AddScalar(def,ref __result,false,aa.ExtraDamage - __result.Var0Delta);
        AddScalar(def,ref __result,true,aa.ExtraBlock - __result.Var1Delta);
        var growth = aa.OperationDamageGrowth;
        for (int i = 0; i < growth.Length; i += 2) Add(def, ref __result,growth[i],growth[i+1]);
        Add(def,ref __result,-1,aa.ExtraAim);
        SetPayment(def,ref __result,aa.ResolvedEnergyXValue,aa.ResolvedStarXValue);
    }

    private static void Hang(HotRules rules, HotPowerId powerId, byte ownerSlot, int amount, ref HotHookArgs args)
    {
        if (powerId == HotPowerId.HangPower && amount > 0 && args.TargetSlot == ownerSlot &&
            args.CardDefId > 0 && args.CardDefId < rules.Cards.Length && IsHang(rules.Cards[args.CardDefId]))
            args.DecimalMultiplier *= amount;
    }
    private static void AimValue(in HotCard card, HotCardDef def, int varIndex, ref decimal __result)
    {
        if (card.CardPrivate >= 0 || !Layouts.TryGetValue(def,out var layout)) return;
        if (ChaosDirect.TryCapturedVariable(def,in card,varIndex,out var printed)) __result = printed;
        if (Array.IndexOf(layout.AimVariables,varIndex) >= 0)
            __result += Read(def,card.CardPrivate).Aim;
    }

    internal static bool CanCaptureOperations(ChaosCardModel aa)
    {
        var ops = aa.Generated.Operations;
        if (aa.ExtraAim < 0 || aa.ExtraAim != 0 && !ops.Any(o => o.Template == "F:IncreaseAimRun")) return false;
        var growth = aa.OperationDamageGrowth;
        if ((growth.Length & 1) != 0) return false;
        for (int i = 0; i < growth.Length; i += 2)
        {
            int index = growth[i];
            if ((uint)index >= ops.Count || growth[i+1] <= 0 || ChaosOperationExecutor.RollingGrowthDamageIndex(ops,index+1) != index) return false;
            for (int j=0; j<i; j+=2) if (growth[j] == index) return false;
        }
        return true;
    }

    private static string GrowthKey(int damage, int block) =>
        string.Create(CultureInfo.InvariantCulture, $"|aaGrowth={damage},{block}");

    private static string PaymentKey(int energy, int stars) =>
        string.Create(CultureInfo.InvariantCulture, $"|aaX={energy},{stars}");

    internal static bool TryGet(ChaosCardModel card, out short damage, out short block)
    {
        damage = block = 0;
        if (card.ExtraBlock < 0) return false;
        if (card.ExtraDamage != 0 && !ChaosPassiveRules.TryDamageDelta(card, out _) &&
            (card.ExtraDamage < 0 || !card.Generated.Operations.Any(o => o.Template is
                "I:IncreaseDamageThisCombat" or "I:AddExhaustedAttackDamage" or "NCR:IncreaseThisCardDamageRun" or "D:IncreaseAllClaws"))) return false;
        if (card.ExtraBlock != 0 && !card.Generated.Operations.Any(o => o.Template == "D:IncreaseThisCardBlockRun")) return false;
        damage = (short)Math.Clamp(card.ExtraDamage,short.MinValue,short.MaxValue);
        block = (short)Math.Min(short.MaxValue,card.ExtraBlock);
        return true;
    }
}
