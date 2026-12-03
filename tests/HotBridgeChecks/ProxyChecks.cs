using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

internal static class ProxyChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms).ToArray();
        GeneratorOperation Op(string template)
        {
            var a = atoms.First(a => a.Template == template);
            return new(a.Template, a.Scope, a.ChineseText, new Dictionary<string, int>(), RequiresSingleTarget: a.RequiresSingleTarget,
                RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(a), LocalizedText: a.LocalizedText);
        }
        GeneratedCard Card(GeneratorOperation op) => new(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "", [], [op]);
        foreach (string template in new[] { "CL:ProxyAtomic_Alchemize", "CL:ProxyAtomic_Anointed",
                     "I:ProxyAtomic_DoubleEnergy", "I:ProxyAtomic_Eidolon" })
            check(ChaosHotCompiler.TryCompile(Card(Op(template)), false, out var p, out _) && p.Direct?.Steps.Single().Kind == DirectKind.Proxy,
                $"{template} compiles its audited native card body");

        foreach (var (template, expected, kind, sign) in new[] {
            ("N:AllTempStrengthLoss", HotPowerId.ManglePower, HotCardOpKind.ApplyPowerAllEnemies, 1),
            ("R:EnemiesLoseStrength", HotPowerId.StrengthPower, HotCardOpKind.ApplyPowerAllEnemies, -1),
            ("R:KingsSwordHitsAllEnemies", HotPowerId.SeekingEdgePower, HotCardOpKind.ApplyPowerSelf, 1),
            ("NCR:TargetLoseStrength", HotPowerId.StrengthPower, HotCardOpKind.ApplyPowerTarget, -1),
            ("F:Aim", HotPowerId.AimPower, HotCardOpKind.ApplyPowerSelf, 1),
            ("I:ProxyAtomic_SignalBoost", HotPowerId.SignalBoostPower, HotCardOpKind.ApplyPowerSelf, 1) })
        {
            var op = Op(template);
            check(ChaosNativePowers.TryCompile(op, id => id == expected ? (ushort)77 : (ushort)0, out var effect, out short amount)
                && effect.Arg0 == 77 && effect.Op == kind && Math.Sign(amount) == sign,
                $"{template} applies the native power with the intended target and sign");
            var changed = op with { RuntimeSpec = op.RuntimeSpec! with { Flags = [..op.RuntimeSpec!.Flags, "extra_unknown_effect"] } };
            check(!ChaosNativePowers.TryCompile(changed, null, out _, out _), $"{template} rejects an unreviewed power flag");
        }

        var voltaic = Op("I:ProxyAtomic_Voltaic") with { OrbSourceId = "frost", OrbOutputId = "lightning" };
        check(ChaosHotCompiler.TryCompile(Card(voltaic), false, out var rolledVoltaic, out _) &&
            rolledVoltaic.Direct?.Steps[0].Choice.Orb == HotOrbId.Lightning,
            "Voltaic accepts the captured Frost history independently of its rolled Lightning output");
        var temp = Op("I:ProxyAtomic_Tempest") with { OrbOutputId = "frost" };
        check(ChaosHotCompiler.TryCompile(Card(temp) with { Cost = -1 }, false, out var tempest, out _) &&
            tempest.Direct?.Steps[0].Choice.Orb == HotOrbId.Frost && tempest.Direct.Steps[0].Amount.Resolve(3, 0) == 3,
            "Tempest uses the rolled orb slot and the amount of energy actually spent");
        var generator = new RandomCardGenerator(GeneratedCharacter.Ironclad, 23);
        var dynamicStrength = Enumerable.Range(0, 53).Select(_ => generator.Generate()).ToArray()[52].Operations[0];
        check(dynamicStrength.Template == "T:Apply" && ChaosNativePowers.TryCompile(dynamicStrength,
            id => id == HotPowerId.StrengthPower ? (ushort)9 : (ushort)0, out var enemyStrength, out var grants) &&
            enemyStrength.Op == HotCardOpKind.ApplyPowerTarget && grants == 2,
            "a generated two-Strength enemy buff uses the same typed route after its one-Strength flag changes");
        var unreviewed = dynamicStrength with { RuntimeSpec = dynamicStrength.RuntimeSpec! with
            { Flags = [.. dynamicStrength.RuntimeSpec!.Flags, "additional_trigger"] } };
        check(!ChaosPassiveCatalog.IsKnown(unreviewed) && !ChaosNativePowers.TryCompile(unreviewed, null, out _, out _),
            "normalizing value-derived flags still rejects a foreign trigger on the same enemy buff");
        var rules = Activator.CreateInstance<HotRules>();
        foreach (var prop in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
            prop.SetValue(rules, Array.CreateInstance(prop.PropertyType.GetElementType()!, 0));
        var source = new CombatHotState { Energy = 3, NextCardUid = 2, MaxHandSize = 10, PlayCount = 1,
            CombatFlags = HotCombatFlags.IsInProgress, Player = new() { Flags = HotCreatureFlags.Alive, CurrentHp = 50, MaxHp = 50 } };
        var branch = source;
        HotColdSidecar? cold = null;
        var scratch = new HotExecScratch();
        ChaosProxyEffects.Execute(new(DirectKind.Proxy, Variant: "I:ProxyAtomic_DoubleEnergy"), ref branch, ref cold, rules, scratch, 0, 0, 0);
        check(branch.Energy == 6 && source.Energy == 3, "Double Energy reads current branch energy after payment");
    }
}
