using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Powers;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;

internal static class AuxPowerChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var h = new Harmony("AACS.Tests.AuxPowers");
        try
        {
            HotPatchScope.Run(h, () => ChaosAuxPowers.Install(h));
            var rules = ChoiceChecks.Rules();
            foreach (var property in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
                property.SetValue(rules, Array.CreateInstance(property.PropertyType.GetElementType()!, 0));
            var ctx = new Context();
            ushort Native(HotPowerId id)
            {
                ushort index = checked((ushort)ctx.Powers.Count);
                ctx.Powers.Add(new() { DefId = index, PowerId = id, Entry = id.ToString(),
                    Type = id == HotPowerId.VulnerablePower ? PowerType.Debuff : PowerType.Buff, StackType = PowerStackType.Counter,
                    HookMask = 0, OrderedVarNames = [], DefaultVarValues = [], CanHealPlayer = false,
                    HasRelevantSkipDurationTick = false, HasRelevantTurnStartAmount = false, SetupWeight = 0 });
                return index;
            }
            ushort focus = Native(HotPowerId.FocusPower);
            ushort positive = ChaosAuxPowers.Register(ctx, ChaosAuxPowers.Kind.PositiveFocus);
            ushort negative = ChaosAuxPowers.Register(ctx, ChaosAuxPowers.Kind.NegativeFocus);
            ushort melody = ChaosAuxPowers.Register(ctx, ChaosAuxPowers.Kind.Melody);
            ushort artifact = Native(HotPowerId.ArtifactPower);
            ushort reward = Native(HotPowerId.TheHuntPower);
            var ids = new ushort[Enum.GetValues<HotPowerId>().Length];
            foreach (var d in ctx.Powers.Where(d => d.PowerId != HotPowerId.None)) ids[(int)d.PowerId] = d.DefId;
            void Set(string property, object value) => typeof(HotRules).GetProperty(property)!.SetValue(rules, value);
            Set(nameof(HotRules.PowerDefIdByPowerId), ids);
            Set(nameof(HotRules.Powers), ctx.Powers.ToArray());
            var s = ChoiceChecks.State((10,2,HotPileKind.Hand),(11,3,HotPileKind.Draw));
            var card = s.Cards[s.PlayStart];
            var scratch = new HotExecScratch();
            HotColdSidecar? cold = null;
            void Execute(string tpl, int amount, ushort id, byte mask = 0)
            {
                var op = new ChaosDirectStep(DirectKind.Aux, Variant: tpl, Native: new(HotCardOpKind.Nop, mask, (short)id));
                ChaosAuxPowers.Execute(op, ref s, ref cold, rules, scratch, in card, -1, amount);
            }
            int Amount(ushort id) => HotCombatEngine.GetPowerAmount(in s, 0, id);
            void End()
            {
                var args = new HotHookArgs { Side = HotCombatSide.Player };
                HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterTurnEnd, ref args);
            }
            Execute("D:GainTemporaryFocus", 4, positive);
            Execute("D:LoseTemporaryFocus", 2, negative);
            check(Amount(focus) == 2 && Amount(positive) == 4 && Amount(negative) == 2, "AA positive and negative temporary Focus coexist with exact identities");
            End();
            check(Amount(positive) == 0 && Amount(negative) == 0 && Amount(focus) == 0, "both Focus counters retire at the owner's turn end");
            HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, 0, 0, artifact, 1);
            Execute("D:LoseTemporaryFocus", 3, negative);
            check(Amount(focus) == 0 && Amount(negative) == 0 && Amount(artifact) == 0, "Artifact intercepts temporary Focus loss before applying either stat");
            Execute("NCR:IncreaseAllCardCostsThisTurn", 2, 0);
            check(HotCostModifiers.GetEnergyModifierCount(in s.Cards[0], cold) == 1 && HotCostModifiers.GetEnergyModifierCount(in s.Cards[s.DrawStart], cold) == 0,
                "increased costs apply only to the current hand");
            HotCostModifiers.ExpireTurnEnd(ref s, ref cold);
            check(HotCostModifiers.GetEnergyModifierCount(in s.Cards[0], cold) == 0, "temporary hand cost increase expires");
            Execute("I:AddCardReward", 1, reward);
            check(Amount(reward) == 1 && s.Growth[1] == 1 && s.LongTermResourceValue == 25, "extra card reward records its native power and search reward");
            Execute("F:ReplayWahCho", 2, melody, 2);
            Execute("F:ReplayWahCho", 1, melody, 2);
            Execute("F:ReplayWahCho", 1, melody, 4);
            typeof(HotCardDef).GetProperty(nameof(HotCardDef.MelodyTagMask))!.SetValue(rules.Cards[2], (byte)2);
            var play = new HotHookArgs { CardDefId = 2, PlayCount = 1 };
            HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.ModifyCardPlayCount, ref play);
            var remaining = Enumerable.Range(0,s.PowerCount).Select(i => s.Powers[i]).Where(p => p.PowerDefId == melody).ToArray();
            check(play.PlayCount == 2 && remaining.Length == 2 && remaining.Single(p => p.Aux0 == 2).Amount == 2
                && remaining.Single(p => p.Aux0 == 4).Amount == 1, "matching melody stacks by mask and consumes one matching charge");
            End();
            check(Amount(melody) == 0, "unused custom melody replay expires at turn end");
            Execute("F:ReplayMelodyCards", 2, melody, 2);
            Execute("F:ReplayWahCho", 1, melody, 2);
            End();
            play.PlayCount = 1;
            HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.ModifyCardPlayCount, ref play);
            check(play.PlayCount == 2 && Amount(melody) == 1,
                "persistent replay survives turn end independently of same-mask temporary replay");
            s.Fool.MelodyStarted[0] = s.Fool.MelodyStarted[1] = 1;
            Execute("F:LoseAllMelodies", 0, 0);
            check(HotFoolTarot.CountMelodies(in s) == 0 && s.Fool.MelodyResets == 1,
                "losing melodies resets the held tags and opens a new completion");
        }
        finally { HotPatchScope.Run(h, () => h.UnpatchAll(h.Id)); }
    }
}
