using ChaosCardGenerator;
using CombatSolver.HotKernel;
using AutoAnthonyCombatSolverBridge.HotKernel;

internal static class CompilerChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms).ToArray();
        GeneratorOperation Atom(string template, string? variant = null)
        {
            var atom = atoms.First(a => a.Template == template &&
                (variant is null || OperationRuntimeSpecCompiler.GetOrCompile(a).Variant == variant));
            return new(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(), RequiresSingleTarget: atom.RequiresSingleTarget,
                RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom), LocalizedText: atom.LocalizedText);
        }
        static GeneratedCard Card(params GeneratorOperation[] ops) =>
            new(1, GeneratedCardType.Skill, TargetMode.SingleEnemy, GeneratedRarity.Common, "", [], ops);
        bool Rejects(GeneratedCard card) => !ChaosHotCompiler.TryCompile(card, false, out var result, out var reason) &&
            result is null && reason.Length > 0;
        var damage = Atom("T:D");
        var block = Atom("N:B");
        var draw = Atom("N:Draw");
        var energy = Atom("N:E");
        var stars = Atom("R:GainStars");
        var weak = Atom("T:Apply", "weak");
        var common = Card(damage, block, draw);
        check(ChaosHotCompiler.TryCompile(common, false, out var mix, out _) &&
              mix.Ops.Select(op => op.Op).SequenceEqual([HotCardOpKind.Attack, HotCardOpKind.GainBlock, HotCardOpKind.Draw]) &&
              mix.Damage == damage.RuntimeSpec!.Values[0].BaseValue && mix.Block == block.RuntimeSpec!.Values[0].BaseValue &&
              mix.Magic == draw.RuntimeSpec!.Values[0].BaseValue, "AA damage, block and draw compile in original order");
        var upgrade = new CardUpgradePlan(1, [new(CardUpgradeKind.IncreaseNumber, 0, 3, "damage")], "", [], "");
        check(ChaosHotCompiler.TryCompile(common with { Upgrade = upgrade }, true, out var plus, out _) &&
              plus.Damage == mix.Damage + 3 && plus.Ops[0].Flags == mix.Ops[0].Flags,
              "numeric upgrade follows native AA projection in the same damage instruction");
        foreach (var name in new[] { "N:AllD", "N:HP-", "N:Heal", "N:E", "R:GainStars", "N:Vigor", "N:AllWeak", "N:AllVulnerable" })
            check(ChaosHotCompiler.TryCompile(Card(Atom(name)), false, out _, out _, _ => 13), $"native catalog {name} compiles");
        check(ChaosHotCompiler.TryCompile(Card(weak), false, out var power, out _, p =>
                p == HotPowerId.WeakPower ? (ushort)47 : (ushort)0) &&
              power.Ops.Single().Arg0 == 47 && power.Magic == weak.RuntimeSpec!.Values.Single().BaseValue,
              "power uses the current root's definition ID and an independent amount");
        check(!ChaosHotCompiler.TryCompile(Card(weak), false, out _, out _, _ => 0), "missing root power definition refuses play");
        var random = Atom("N:RandomD");
        check(Rejects(Card(random)) && ChaosHotCompiler.IsManualOnly(Card(random)),
              "AA consumes an extra combat-target RNG draw, so random damage is safe only as a blocked candidate");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("N:LowestHpD"), block)),
              "unplayed lowest-HP damage plus block is safe to isolate");
        var condition = Atom("C:ifTargetVulnerable");
        var conditionalDamage = damage with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
        check(ChaosHotCompiler.IsManualOnly(Card(condition, conditionalDamage, Atom("M:base"))),
              "blocked on-play conditional payoff and local damage modifier have no passive hook");
        var flatHits = Atom("M:repeat", "flat_extra");
        check(ChaosHotCompiler.TryCompile(Card(damage, flatHits), false, out var multi, out _) &&
              multi.Hits == 2 && multi.Ops.Count(o => o.Op == HotCardOpKind.Attack) == 1 &&
              Rejects(Card(flatHits)) && Rejects(Card(damage, Atom("M:repeat", "hp_loss_scaled"))),
              "flat extra hits share a single attack command and cannot stand in for history-scaled hits");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("N:Discard"), Atom("I:Upgrade"))) &&
              ChaosHotCompiler.IsManualOnly(Card(Atom("T:DX")) with { Cost = -1 }),
              "blocked native selection and fixed-shape X operation preserve their host in hand");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("A:turnStart"), conditionalDamage) with { Type = GeneratedCardType.Power }),
              "turn-start power is armed only by playing its host");
        foreach (var template in new[] { "F:WhileDiscardArrowShot", "C:whenThisCardExhausted",
            "R:AtTurnStartIfInExhaust", "R:PlayAtTurnEndIfTopOfDraw", "A:rule", "F:CostIfWahKi" })
            check(!ChaosHotCompiler.IsManualOnly(Card(Atom(template), block)),
                $"unplayed {template} refuses the entire root");
        check(!ChaosHotCompiler.IsManualOnly(Card(condition, conditionalDamage with {
            Parameters = new Dictionary<string,int> { ["triggerIndex"] = 1 } })),
            "invalid forward/self trigger links cannot enter a root");
        foreach (var name in new[] { "R:Forge", "NCR:Summon", "D:GainFocus", "N:Thorns", "N:Intangible", "N:AllPoison",
            "NCR:ApplyDoomAll", "T:Poison" })
            check(ChaosHotCompiler.TryCompile(Card(Atom(name)), false, out _, out _, _ => 11),
                $"native catalog {name} has a direct hot instruction");
        check(ChaosHotCompiler.TryCompile(Card(block) with { Type = GeneratedCardType.Power }, false, out var powerBlock, out _) &&
              ((HotCardOpFlags)powerBlock.Ops[0].Flags).HasFlag(HotCardOpFlags.Unpowered) &&
              Rejects(Card(damage) with { Type = GeneratedCardType.Power }),
              "AA power uses unpowered block and refuses to simulate raw damage as an attack");
        var passive = Atom("R:DamageUpWhenDrawn");
        check(Rejects(Card(random, passive)) && !ChaosHotCompiler.IsManualOnly(Card(random, passive)),
              "mixed cards with off-play growth refuse the entire root");
        var unknownFlag = damage with { RuntimeSpec = damage.RuntimeSpec! with { Flags = ["unknown_behavior"] } };
        check(Rejects(Card(unknownFlag)) && !ChaosHotCompiler.IsManualOnly(Card(unknownFlag)),
              "unknown operation flag has no silent fallback");
        foreach (var invalid in new[]
        {
            damage with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } },
            damage with { Template = "R:DamageUpWhenDrawn" },
            damage with { RuntimeSpec = null },
            damage with { Scope = OperationScope.Modifier },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { SchemaVersion = 2 } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Target = "random_enemy" } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Condition = new("test", "self") } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", 5, "energy_x")] } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", 20), new("extra", 3)] } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", 20), new("damage", 2)] } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", 20), new("hits", 0)] } },
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", 50000)] } },
            damage with { DerivativeId = "unbound" }
        })
            check(Rejects(Card(block, invalid)), $"invalid {invalid.Template} shape yields no partial program");
        check(Rejects(Card(damage) with { Target = TargetMode.Other }), "single-target attack requires a selectable enemy");
        check(Rejects(Card(energy) with { Cost = -1 }) && Rejects(Card(energy) with { HasStarCostX = true }),
              "unmodeled X costs fail closed");
        check(!ChaosHotCompiler.TryCompile(Card(damage) with { Upgrade = upgrade with { Effects = [new(CardUpgradeKind.RepeatOperation, 0, 1)] } },
            true, out _, out _), "operation-repeat upgrade cannot enter the ordinary one-play program");

        // Execute the generated instructions inside the installed C# engine on a branch. Only
        // the card fields read by these resource instructions are needed for this focused fixture.
        check(ChaosHotCompiler.TryCompile(Card(energy, stars), false, out var resources, out _),
              "combined resource program is representable");
        var def = Activator.CreateInstance<HotCardDef>();
        typeof(HotCardDef).GetProperty(nameof(HotCardDef.BaseMagic))!.SetValue(def, resources.Magic);
        var state = new CombatHotState { Player = new() { Flags = HotCreatureFlags.Alive } };
        var branch = state;
        HotColdSidecar? sidecar = null;
        HotCombatEngine.ExecuteBytecode(ref branch, ref sidecar, Activator.CreateInstance<HotRules>(),
            new HotExecScratch(), resources.Ops, default, def, -1);
        check(branch.Energy == energy.RuntimeSpec!.Values.Single().BaseValue &&
              branch.Stars == stars.RuntimeSpec!.Values.Single().BaseValue && state.Energy == 0 && state.Stars == 0,
              "real CombatSolver executes compiled energy and stars on the branch only");
    }
}
