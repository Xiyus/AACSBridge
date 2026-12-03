using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using Context = CombatSolver.HotKernel.HotRootBuilder.BuilderContext;
using Tag = ChaosCardGenerator.CardTag;

internal static class FormAndTurnChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var owner = new Harmony("AACS.Tests.FormsAndTurns");
        try
        {
            HotPatchScope.Run(owner, () => { ChaosUpgrade.Install(owner); ChaosTurnRules.Install(owner); ChaosDirect.Install(owner); ChaosCombatRules.Install(owner); });
            var ctx = new Context();
            var def = ChaosHotImport.MakeDefinition(1, 1, "ENERGY_NEXT", HotCardDomain.Ironclad,
                CardType.Skill, CardRarity.Common, TargetType.None, null, null, null, 0, null);
            AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.MaxUpgradeLevel)).SetValue(def, 1);
            var rules = Activator.CreateInstance<HotRules>();
            foreach (var p in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
                p.SetValue(rules, Array.CreateInstance(p.PropertyType.GetElementType()!, 0));
            ctx.Cards.Add(def);
            AccessTools.Property(typeof(HotRules), nameof(HotRules.Cards)).SetValue(rules, ctx.Cards.ToArray());
            var card = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "",
                [Tag.Exhaust], [], StarCost: 3, Upgrade: new(1, [], "", [Tag.Retain], "", [Tag.Exhaust], 1));
            ChaosUpgrade.Capture(def, card);
            AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.BaseKeywords)).SetValue(def, (byte)HotCardKeywordMask.Exhaust);
            AccessTools.Property(typeof(HotCardDef), nameof(HotCardDef.BaseStarCost)).SetValue(def, (sbyte)3);
            var state = new CombatHotState { HandCount = 1, NextCardUid = 20, CombatFlags = HotCombatFlags.IsInProgress,
                Player = new() { Flags = HotCreatureFlags.Alive, CurrentHp = 60, MaxHp = 60 }, EnemyCount = 1, RosterCount = 1 };
            state.Enemies[0].Vital = new() { Flags = HotCreatureFlags.ActiveInRoster | HotCreatureFlags.Alive, CurrentHp = 10, MaxHp = 10 };
            state.Cards[0] = new() { CardDefId = 1, CardUid = 1, BaseStarCost = 3, LocalKeywordsMask = HotCardKeywordMask.Exhaust | HotCardKeywordMask.Innate };
            HotColdSidecar? cold = null;
            HotCostModifiers.AddTempStarCost(ref state.Cards[0], ref cold, 2, true, false);
            HotCostModifiers.AddTempStarCost(ref state.Cards[0], ref cold, 0, false, true);
            var original = state;
            var originalCold = cold;
            check(HotCombatEngine.UpgradeCard(ref state, rules, 0, ref cold)
                && state.Cards[0].BaseStarCost == 1 && state.Cards[0].LocalKeywordsMask == (HotCardKeywordMask.Retain | HotCardKeywordMask.Innate)
                && HotCostModifiers.GetTempStarCostCount(in state.Cards[0], cold) == 1
                && HotCostModifiers.GetTempStarCostAt(in state.Cards[0], cold, 0).Cost == 0
                && original.Cards[0].BaseStarCost == 3 && HotCostModifiers.GetTempStarCostCount(in original.Cards[0], originalCold) == 2,
                "an in-combat upgrade projects star discounts, temporary costs and keywords on one branch");
            var fresh = HotCombatEngine.CreateFreshCard(ref state, def, true);
            check(fresh.BaseStarCost == 1 && fresh.LocalKeywordsMask == HotCardKeywordMask.Retain && fresh.UpgradeLevel == 1,
                "an already upgraded AA card generated into combat gets the upgraded cost and keywords");

            var generator = new RandomCardGenerator(GeneratedCharacter.Silent, 614);
            var corpus = Enumerable.Range(0, 70).Select(_ => generator.Generate()).ToArray();
            var shivs = corpus[52];
            check(ChaosHotCompiler.TryCompile(shivs, false, out var plainShivs, out _) && plainShivs.Turns != null &&
                plainShivs.Direct?.Steps is [{ Choice: { Effect: ChaosChoiceEffect.Generate, Count: 4, Token.Upgraded: false } }] &&
                ChaosHotCompiler.TryCompile(shivs, true, out var upgradedShivs, out _) && upgradedShivs.Turns != null &&
                upgradedShivs.Direct?.Steps is [{ Choice: { Effect: ChaosChoiceEffect.Generate, Count: 4, Token.Upgraded: true } }],
                "upgrading the immediate Shivs on a poison listener keeps their upgrade attached to the correct operation");
            var energy = corpus.First(c => c.Operations.Count == 2 && c.Operations[0].Template == "C:NextTurnStart" && c.Operations[1].Template == "N:E");
            if (!ChaosHotCompiler.TryCompile(energy, false, out var basic, out string why) || basic.Turns is not { Once: true } once)
                throw new Exception("Delayed energy " + why);
            var repeat = once with { Once = false, Hook = HotHookMask.AfterAutoPostPlay };
            ChaosTurnRules.Capture(ctx, def, once, repeat);
            AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, ctx.Powers.ToArray());
            var branch = state;
            branch.Cards[0].UpgradeLevel = 0;
            var scratch = new HotExecScratch();
            ChaosTurnRules.Arm(ref branch, ref cold, rules, scratch, branch.Cards[0]);
            ChaosTurnRules.Arm(ref branch, ref cold, rules, scratch, branch.Cards[0]);
            var args = new HotHookArgs { Side = HotCombatSide.Enemy };
            HotCombatEngine.DispatchHooks(ref branch, ref cold, rules, scratch, HotHookMask.AfterSideTurnStart, ref args);
            check(branch.PowerCount == 2 && branch.Energy == state.Energy && state.PowerCount == 0,
                "two delayed bonuses arm separately and ignore the enemy side");
            args.Side = HotCombatSide.Player;
            HotCombatEngine.DispatchHooks(ref branch, ref cold, rules, scratch, HotHookMask.AfterSideTurnStart, ref args);
            check(branch.PowerCount == 0 && branch.Energy == state.Energy + 2 * once.Payoff!.Direct!.Steps[0].Amount.Value,
                "the next player turn collects both one-shots exactly once even as the power array shrinks");
            branch.Cards[0].UpgradeLevel = 1;
            ChaosTurnRules.Arm(ref branch, ref cold, rules, scratch, branch.Cards[0]);
            int before = branch.Energy;
            HotCombatEngine.DispatchHooks(ref branch, ref cold, rules, scratch, HotHookMask.AfterAutoPostPlay, ref args);
            HotCombatEngine.DispatchHooks(ref branch, ref cold, rules, scratch, HotHookMask.AfterAutoPostPlay, ref args);
            check(branch.PowerCount == 1 && branch.Energy == before + 2 * once.Payoff!.Direct!.Steps[0].Amount.Value,
                "a permanent scheduled power keeps its upgraded form and fires on consecutive turns");

            var eventAtom = CharacterComponentCatalogs.Get(GeneratedCharacter.Defect).Atoms.First(a => a.Template == "A:whenPowerPlayed");
            var trigger = new GeneratorOperation(eventAtom.Template, eventAtom.Scope, eventAtom.ChineseText, new Dictionary<string, int>(),
                RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(eventAtom), LocalizedText: eventAtom.LocalizedText);
            var whenever = energy with { Type = GeneratedCardType.Power, Operations = [trigger, energy.Operations[1]], Upgrade = null };
            if (!ChaosHotCompiler.TryCompile(whenever, false, out var reactive, out var whyEvent) || reactive.Turns == null)
                throw new InvalidOperationException(whyEvent);
            var eventDef = ChaosHotImport.MakeDefinition(2, 2, "POWER_LISTENER", HotCardDomain.Defect, CardType.Power,
                CardRarity.Common, TargetType.None, null, reactive, reactive, 0, null);
            ctx.Cards.Add(eventDef);
            ChaosTurnRules.Capture(ctx, eventDef, reactive.Turns, reactive.Turns);
            AccessTools.Property(typeof(HotRules), nameof(HotRules.Cards)).SetValue(rules, ctx.Cards.ToArray());
            AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, ctx.Powers.ToArray());
            var listener = original;
            listener.Cards[0].CardDefId = 2;
            ChaosTurnRules.Arm(ref listener, ref cold, rules, scratch, listener.Cards[0]);
            args = new() { ActorSlot = 0, CardDefId = 2, CardIdx = 0 };
            HotCombatEngine.DispatchHooks(ref listener, ref cold, rules, scratch, HotHookMask.AfterCardPlayed, ref args);
            check(listener.Energy == original.Energy, "an AA power ignores the card play that armed its listener");
            HotCombatEngine.DispatchHooks(ref listener, ref cold, rules, scratch, HotHookMask.AfterCardPlayed, ref args);
            check(listener.Energy == original.Energy + reactive.Turns.Payoff!.Direct!.Steps[0].Amount.Value && listener.PowerCount == 1,
                "the next matching power fires and retains the persistent AA listener");
            CheckScheduledDraw(check, ctx, rules, original);
            TurnEventChecks.Run(check, ctx, rules, original);
        }
        finally { HotPatchScope.Run(owner, () => owner.UnpatchAll(owner.Id)); }
    }

    private static void CheckScheduledDraw(Action<bool, string> check, Context ctx, HotRules rules, CombatHotState initial)
    {
        var generator = new RandomCardGenerator(GeneratedCharacter.Defect, 291);
        var source = Enumerable.Range(0, 28).Select(_ => generator.Generate()).ToArray()[27];
        bool b = ChaosHotCompiler.TryCompile(source, false, out var basic, out string baseError);
        bool u = ChaosHotCompiler.TryCompile(source, true, out var plus, out string plusError);
        if (!b || basic.Turns is not { DrawsCapturedX: true } || !u || plus.Turns is not { DrawsCapturedX: true })
            throw new InvalidOperationException($"Turn-start X draw {source.EnglishDescription} base={b} {baseError}, upgrade={u} {plusError}. "
                + string.Join(", ", source.Upgrade!.Effects.Select(e => e.Kind)));
        var id = checked((ushort)ctx.Cards.Count);
        var def = ChaosHotImport.MakeDefinition(id, id, "X_DRAW_NEXT", HotCardDomain.Defect, CardType.Power,
            CardRarity.Common, TargetType.None, null, basic, plus, 0, null);
        ctx.Cards.Add(def);
        ChaosTurnRules.Capture(ctx, def, basic.Turns, plus.Turns);
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Cards)).SetValue(rules, ctx.Cards.ToArray());
        AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules, ctx.Powers.ToArray());
        string Fire(byte upgrade, short captured, int spent)
        {
            var s = initial;
            s.Cards[0] = new() { CardDefId = id, CardUid = 1, UpgradeLevel = upgrade, CapturedEnergy = captured, Flags = HotCardFlags.CostsX };
            s.DrawCount = 8;
            for (int i = 1; i < 9; i++) s.Cards[i] = new() { CardDefId = 1, CardUid = (ushort)(i + 1) };
            var scratch = new HotExecScratch();
            HotColdSidecar? cold = null;
            ChaosTurnRules.Arm(ref s, ref cold, rules, scratch, in s.Cards[0], spent);
            s.Energy = 9;
            s.Cards[0].CapturedEnergy = 0;
            var stamp = new System.Text.StringBuilder();
            AccessTools.DeclaredMethod(typeof(HotContinuationStamp), "AppendPowersForOwner")
                .Invoke(null, [stamp, s, cold, rules, (byte)0, 1u]);
            var args = new HotHookArgs { Side = HotCombatSide.Player };
            HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterSideTurnStart, ref args);
            int offset = upgrade == 0 ? basic.Turns.Payoff!.Direct!.Steps[0].Amount.Value : plus.Turns.Payoff!.Direct!.Steps[0].Amount.Value;
            int expected = (spent > 0 ? spent : captured) + offset;
            check(s.HandCount == 1 + expected && s.DrawCount == 8 - expected && s.PowerCount == 1,
                $"scheduled X draw uses the arming card's payment ({spent}), captured energy ({captured}) and upgrade ({upgrade})");
            return stamp.ToString();
        }
        var a = Fire(0, 6, 2);
        var other = Fire(0, 4, 0);
        Fire(1, 0, 3);
        check(a.Contains("/x2)") && other.Contains("/x4)") && a != other,
            "continuation stamps distinguish otherwise identical powers armed at different X values");
    }
}
