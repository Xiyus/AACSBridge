using System.Text;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    private enum CaptureKind { Other, Damage, Osty, Block, Aim }
    private readonly record struct CaptureSlot(int Index, CaptureKind Kind, bool Powered);

    internal static bool IsCapturedBaseDamage(GeneratorOperation op, string? operand = null) =>
        ChaosOperationVariables.TryGetInitialSlot(op,out var slot) && (operand == null || operand == slot) && op.RuntimeSpec is {} spec &&
        (slot == "damage" && (spec.Opcode == "deal_damage" || CardEffectRules.IsEnemyDamage(op)) ||
         slot == "amount" && spec.Flags.Contains("printed_damage_value") &&
            (CardEffectRules.IsEnemyDamage(op) || op.Template == "N:RetaliateDamage"));

    private static CaptureSlot[] CaptureSlots(GeneratedCard? card, ChaosCardModel? model)
    {
        if (card == null) return [];
        var slots = new List<CaptureSlot>();
        for (int i=0; i<card.Operations.Count; i++)
        {
            var op=card.Operations[i];
            if (!ChaosOperationVariables.TryGetInitialValue(op,out _)) continue;
            var kind=CaptureKind.Other;
            bool powered=false;
            if (op.Template=="F:Aim") kind=CaptureKind.Aim;
            else if (model!=null && model.DynamicVars.TryGetValue(ChaosOperationVariables.Name(op,i),out var variable))
            {
                switch(variable)
                {
                    case ChaosDamageVar damage: kind=CaptureKind.Damage; powered=damage.Props.IsPoweredAttack(); break;
                    case ChaosOstyDamageVar osty: kind=CaptureKind.Osty; powered=osty.Props.IsPoweredAttack(); break;
                    case ChaosBlockVar: kind=CaptureKind.Block; break;
                }
            }
            else if (op.Template is "N:B" or "N_BLOCK" or "I:DrawAndBlockIfSkill") kind=CaptureKind.Block;
            else if (CardEffectRules.IsEnemyDamage(op))
            {
                kind=op.Template is "NCR:OstyDamage" or "NCR:OstyAllDamage" or "T:ProxyDamage_Atomic_Poke" ? CaptureKind.Osty : CaptureKind.Damage;
                powered=card.Type!=GeneratedCardType.Power && op.Template is not ("N:RetaliateDamage" or "NCR:UnpoweredDamage" or "CL:RollingAllDamage");
            }
            slots.Add(new(i,kind,powered));
        }
        return slots.ToArray();
    }

    // A compact immutable set of (original operation index, captured Int32). Values
    // equal to the printed form take no space and reuse the original compiled plan.
    private static void AppendCapture(StringBuilder builder,int index,int value)
    {
        builder.Append((char)index).Append((char)value).Append((char)(value>>16));
    }
    private static int CapturedValue(string key,int pos) => key[pos+1] | key[pos+2]<<16;
    private static string DescribeSnapshot(string key)
    {
        if (key.Length==0) return "";
        var text=new StringBuilder("|aaVars");
        for(int i=0;i<key.Length;i+=3) text.Append('/').Append((int)key[i]).Append('=').Append(CapturedValue(key,i));
        return text.ToString();
    }
    internal static string CardSnapshotStamp(HotCardDef def,int snapshot,bool? plus=null)
    {
        if (snapshot==0) return "";
        if (!Sources.TryGetValue(def,out var forms)) throw new HotCapacityExceededException("Missing AA captured card definition");
        lock(forms.Captured) return DescribeSnapshot(SnapshotKey(forms,snapshot,plus ?? forms.Captured[snapshot-1].Plus));
    }
    private static string SnapshotKey(Forms forms,int snapshot,bool plus)
    {
        if(snapshot==0) return "";
        lock(forms.Captured)
        {
            var bound=forms.Captured[snapshot-1];
            if(bound.Plus==plus) return bound.Key;
            if(!plus) throw new HotCapacityExceededException("Unexpected downgrade of an AA captured card");
            // Game upgrades modify the clone's already captured DynamicVars by the
            // upgrade's original numeric delta. Other slots keep their printed upgrade.
            var definition=forms.Base!.Definition!;
            var upgraded=CardUpgradeGenerator.GetUpgradedOperations(definition);
            var values=new StringBuilder();
            for(int i=0;i<bound.Key.Length;i+=3)
            {
                int index=bound.Key[i];
                if (!ChaosOperationVariables.TryGetInitialValue(definition.Operations[index],out int basic) ||
                    !ChaosOperationVariables.TryGetInitialValue(upgraded[index],out int improved)) continue;
                AppendCapture(values,index,checked((int)((long)CapturedValue(bound.Key,i)+improved-basic)));
            }
            return values.ToString();
        }
    }
    internal static void CopyCapture(HotCardDef original,HotCardDef duplicate)
    {
        if(Sources.TryGetValue(original,out var forms)) Sources.AddOrUpdate(duplicate,forms);
    }

    private static bool LiveSnapshotValues(ChaosCardModel card,out string key)
    {
        key="";
        if (card.IsCanonical) return false;
        var original = card.Generated.Operations;
        bool copy = (card.IsClone || card.IsDupe) && original.Any(ChaosChoices.CopiesSource);
        if (!copy && !original.Any(IsTrigger)) return false;
        var ops=card.IsUpgraded ? CardUpgradeGenerator.GetUpgradedOperations(card.Generated) : card.Generated.Operations;
        var values=new StringBuilder();
        for(int i=0;i<ops.Count;i++)
        {
            if(!ChaosOperationVariables.TryGetInitialValue(ops[i],out var printed)) continue;
            if(!card.DynamicVars.TryGetValue(ChaosOperationVariables.Name(ops[i],i),out var variable)) return false;
            int value=variable.IntValue-(ops[i].Template=="F:Aim" ? card.ExtraAim : 0);
            if(value==printed) continue;
            bool damage = variable is ChaosDamageVar or ChaosOstyDamageVar && IsCapturedBaseDamage(ops[i]);
            if (!damage && (!copy || value < 0 || variable is not ChaosBlockVar && ops[i].Template != "F:Aim" &&
                variable is not (ChaosDamageVar or ChaosOstyDamageVar))) return false;
            AppendCapture(values,i,value);
        }
        key=values.ToString();
        return key.Length!=0;
    }
    internal static bool HasLiveSnapshot(ChaosCardModel card) => LiveSnapshotValues(card,out _);
    internal static string LiveSnapshotStamp(ChaosCardModel card) => LiveSnapshotValues(card,out var key) ? DescribeSnapshot(key) : "";
    private static void ImportCardSnapshot(Context ctx,CardModel card,ref HotCard __result)
    {
        if(card is not ChaosCardModel aa || !LiveSnapshotValues(aa,out var key)) return;
        var def=ctx.Cards[__result.CardDefId];
        if(!Sources.TryGetValue(ctx.Cards[def.CanonicalDefId],out var forms)) throw new HotCapacityExceededException("Missing AA copy snapshot layout");
        ChaosInstanceGrowth.SetSnapshot(def,ref __result,BindSnapshot(forms,aa.IsUpgraded,key,ctx.EnsurePowerDefById));
    }

    private static string CapturePrinted(Forms forms,bool plus,in HotCard card,HotRules rules)
    {
        var def=rules.Cards[card.CardDefId];
        int prior=ChaosInstanceGrowth.GetSnapshot(def,in card);
        if (card.Var0Delta==0 && card.Var1Delta==0 && card.CardPrivate>=0 && card.EnchId==0) return "";
        var original=(plus ? forms.Plus : forms.Base)!.Definition!;
        var ops=plus ? CardUpgradeGenerator.GetUpgradedOperations(original) : original.Operations;
        string previous=SnapshotKey(forms,prior,plus);
        var enchant=card.EnchId==0 ? HotEnchantmentId.None : rules.Enchantments[card.EnchId].EnchantmentId;
        int damage=ChaosInstanceGrowth.Damage(def,in card), block=ChaosInstanceGrowth.Block(def,in card);
        var values=new StringBuilder();
        int pos=0;
        foreach(var slot in forms.Slots)
        {
            if (!ChaosOperationVariables.TryGetInitialValue(ops[slot.Index],out int printed)) continue;
            int value=printed;
            if(pos<previous.Length && previous[pos]==slot.Index) { value=CapturedValue(previous,pos); pos+=3; }
            checked
            {
                if(slot.Kind==CaptureKind.Aim) value+=ChaosInstanceGrowth.Aim(def,in card);
                else if(slot.Kind==CaptureKind.Block)
                    value+=block + (enchant==HotEnchantmentId.Nimble ? card.EnchAmt : enchant==HotEnchantmentId.Goopy ? card.EnchAmt-1 : 0);
                else if(slot.Kind is CaptureKind.Damage or CaptureKind.Osty)
                {
                    value+=damage;
                    if(slot.Kind==CaptureKind.Damage) value+=ChaosInstanceGrowth.Operation(def,in card,slot.Index);
                    if(slot.Powered) value=enchant switch {
                        HotEnchantmentId.Sharp=>value+card.EnchAmt,
                        HotEnchantmentId.Vigorous when card.EnchStatus==0=>value+card.EnchAmt,
                        HotEnchantmentId.Momentum=>value+card.EnchPrivate,
                        HotEnchantmentId.TezcatarasEmber=>value+3,
                        HotEnchantmentId.Instinct=>value*2,
                        HotEnchantmentId.Corrupted=>(int)(value*1.5m), _=>value };
                }
            }
            if(value!=printed) AppendCapture(values,slot.Index,value);
        }
        return values.ToString();
    }

    internal static GeneratedCard? CapturedCardDefinition(HotCardDef def,int snapshot,bool plus)
    {
        if(snapshot==0 || !Sources.TryGetValue(def,out var forms)) return null;
        lock(forms.Captured) return RebindDefinition(forms,plus,SnapshotKey(forms,snapshot,plus));
    }

    private static GeneratedCard RebindDefinition(Forms forms,bool plus,string key)
    {
        lock(forms.Captured)
        {
            if(forms.Definitions.TryGetValue((plus,key),out var known)) return known;
            var source=(plus ? forms.Plus : forms.Base)!.Definition!;
            var ops=source.Operations.ToArray();
            var slots=new Dictionary<int,string>();
            for(int i=0;i<key.Length;i+=3)
            {
                int index=key[i];
                if(!ChaosOperationVariables.TryGetInitialSlot(ops[index],out var slot)) throw new HotCapacityExceededException("Missing captured AA operand");
                int value = CapturedValue(key,i);
                slots.Add(index,slot);
                if (IsCapturedBaseDamage(ops[index]))
                {
                    // AA restores the saved number into the temporary card's DynamicVar. The slot's
                    // printed offset and zero_damage flag describe generation, not this assignment.
                    var spec = OperationRuntimeSpecCompiler.RequireStructured(ops[index]);
                    ops[index] = ops[index] with { RuntimeSpec = spec with { Values = spec.Values.Select(v =>
                        v.Id == slot ? v with { BaseValue = value, Offset = 0 } : v).ToArray() } };
                }
                else
                {
                    if (value < 0) throw new HotCapacityExceededException("Negative captured AA non-damage operand");
                    ops[index] = ChaosOperationVariables.ReplaceInitialValue(ops[index],value);
                }
            }
            var upgrade=source.Upgrade;
            if(plus && upgrade!=null) upgrade=upgrade with { Effects=upgrade.Effects.Where(e => !(e.OperationIndex is int i && slots.TryGetValue(i,out var slot) &&
                e.Kind is (CardUpgradeKind.IncreaseNumber or CardUpgradeKind.ReduceSelfDamage or CardUpgradeKind.ReduceThreshold or CardUpgradeKind.ReduceNegativeNumber) &&
                (e.ValueSlotId ?? OperationRuntimeSpecCompiler.UpgradeValueSlot(source.Operations[i]))==slot)).ToArray() };
            var rebound=source with { Operations=ops, Upgrade=upgrade };
            forms.Definitions.Add((plus,key),rebound);
            return rebound;
        }
    }

    private static int BindSnapshot(Forms forms,bool plus,string key,Func<HotPowerId,ushort> powerId)
    {
        if(key.Length==0) return 0;
        lock(forms.Captured)
        {
            if(forms.CapturedIds.TryGetValue((plus,key),out int known)) return known;
            var rebound=RebindDefinition(forms,plus,key);
            if(!TryCompile(rebound,plus,out var compiled,out var reason,powerId,captured:true)) throw new HotCapacityExceededException($"Unrepresentable captured AA operation: {reason}");
            int id=forms.Captured.Count+1;
            forms.Captured.Add((key,plus,compiled));
            forms.CapturedIds.Add((plus,key),id);
            return id;
        }
    }

    internal static ChaosHotProgram BoundCardProgram(HotRules rules,in HotCard card,ChaosHotProgram original)
    {
        var def=rules.Cards[card.CardDefId];
        int id=ChaosInstanceGrowth.GetSnapshot(def,in card);
        if(id==0) return original;
        var forms=Sources.GetValue(rules.Cards[def.CanonicalDefId],_=>throw new HotCapacityExceededException("Missing AA captured source"));
        bool plus=card.UpgradeLevel>0;
        lock(forms.Captured)
        {
            if(forms.Captured[id-1].Plus!=plus) id=BindSnapshot(forms,plus,SnapshotKey(forms,id,plus),rules.GetPowerDefId);
            return forms.Captured[id-1].Program;
        }
    }
}
