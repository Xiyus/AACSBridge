using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using static ChoiceChecks;

internal static class ProxyChecks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (string template in new[] { "CL:ProxyAtomic_Alchemize", "CL:ProxyAtomic_Anointed", "I:ProxyAtomic_Eidolon" })
            check(ChaosHotCompiler.TryCompile(Card(Atom(template)), false, out var p, out _) && p.Direct?.Steps.Single().Kind == DirectKind.Proxy,
                $"{template} compiles its audited native card body");

        foreach (var (template, expected, kind, sign) in new[] {
            ("N:AllTempStrengthLoss", HotPowerId.ManglePower, HotCardOpKind.ApplyPowerAllEnemies, 1),
            ("R:EnemiesLoseStrength", HotPowerId.StrengthPower, HotCardOpKind.ApplyPowerAllEnemies, -1),
            ("R:KingsSwordHitsAllEnemies", HotPowerId.SeekingEdgePower, HotCardOpKind.ApplyPowerSelf, 1),
            ("NCR:TargetLoseStrength", HotPowerId.StrengthPower, HotCardOpKind.ApplyPowerTarget, -1),
            ("F:Aim", HotPowerId.AimPower, HotCardOpKind.ApplyPowerSelf, 1),
            ("I:ProxyAtomic_SignalBoost", HotPowerId.SignalBoostPower, HotCardOpKind.ApplyPowerSelf, 1) })
        {
            var op = Atom(template);
            ushort Resolve(HotPowerId id) => id == expected ? (ushort)77 : (ushort)0;
            check(ChaosHotCompiler.TryCompile(Card(op), false, out _, out _, Resolve)
                && ChaosDirect.TryCompile(Card(op), false, out var program, out _, Resolve)
                && program.Direct?.Steps.Single() is { Kind: DirectKind.Power } step
                && step.Native.Arg0 == 77 && step.Native.Op == kind && Math.Sign(step.Amount.Value) == sign,
                $"{template} applies the native power with the intended target and sign");
            var changed = op with { RuntimeSpec = op.RuntimeSpec! with { Flags = [..op.RuntimeSpec!.Flags, "extra_unknown_effect"] } };
            check(!ChaosHotCompiler.TryCompile(Card(changed), false, out _, out _), $"{template} rejects an unreviewed power flag");
        }

        var voltaic = Atom("I:ProxyAtomic_Voltaic") with { OrbSourceId = "frost", OrbOutputId = "lightning" };
        check(ChaosHotCompiler.TryCompile(Card(voltaic), false, out var rolledVoltaic, out _) &&
            rolledVoltaic.Direct?.Steps[0].Choice.Orb == HotOrbId.Lightning,
            "Voltaic accepts the captured Frost history independently of its rolled Lightning output");
        var temp = Atom("I:ProxyAtomic_Tempest") with { OrbOutputId = "frost" };
        check(ChaosHotCompiler.TryCompile(Card(temp) with { Cost = -1 }, false, out var tempest, out _) &&
            tempest.Direct?.Steps[0].Choice is { Effect: ChaosChoiceEffect.Channel, Orb: HotOrbId.Frost } channel &&
            channel.DynamicCount?.Resolve(3, 0) == 3,
            "Tempest uses the rolled orb slot and the amount of energy actually spent");
        check(ChaosHotCompiler.TryCompile(Card(Atom("I:ProxyAtomic_MultiCast")) with { Cost = -1 }, false, out var cast, out _) &&
            cast.Direct?.Steps[0].Choice is { Effect: ChaosChoiceEffect.EvokeFirst } evoke && evoke.DynamicCount?.Resolve(3, 0) == 3,
            "MultiCast uses the first-orb repeat command with the captured X payment");
        var dynamicStrength = RegressionCards.At(GeneratedCharacter.Ironclad, 23, 52).Operations[0];
        ushort Strength(HotPowerId id) => id == HotPowerId.StrengthPower ? (ushort)9 : (ushort)0;
        check(dynamicStrength.Template == "T:Apply" && ChaosHotCompiler.TryCompile(Card(dynamicStrength), false, out _, out _, Strength) &&
            ChaosDirect.TryCompile(Card(dynamicStrength), false, out var buff, out _, Strength) &&
            buff.Direct?.Steps.Single() is { Target: DirectTarget.Selected, Amount.Value: 2, Native.Arg0: 9 },
            "a generated two-Strength enemy buff uses the same typed route after its one-Strength flag changes");
        var unreviewed = dynamicStrength with { RuntimeSpec = dynamicStrength.RuntimeSpec! with
            { Flags = [.. dynamicStrength.RuntimeSpec!.Flags, "additional_trigger"] } };
        check(!ChaosHotCompiler.TryCompile(Card(unreviewed), false, out _, out _),
            "normalizing value-derived flags still rejects a foreign trigger on the same enemy buff");
        var rules = Rules();
        foreach (var prop in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
            prop.SetValue(rules, Array.CreateInstance(prop.PropertyType.GetElementType()!, 0));
        var source = State();
        source.Energy = 3;
        var branch = source;
        HotColdSidecar? cold = null;
        var scratch = new HotExecScratch();
        if (!ChaosHotCompiler.TryCompile(Card(Atom("I:ProxyAtomic_DoubleEnergy")), false, out var doubleEnergy, out var error))
            throw new Exception(error);
        ChaosDirect.Execute(ref branch, ref cold, rules, scratch, 0, -1, 0, doubleEnergy);
        check(branch.Energy == 6 && source.Energy == 3, "Double Energy reads current branch energy after payment");
    }
}
