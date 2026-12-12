using ChaosCardGenerator;
using CombatSolver.HotKernel;
using AutoAnthonyCombatSolverBridge.HotKernel;

internal static class CompilerChecks
{
    internal static void Run(Action<bool, string> check)
    {
        EvokeTextChecks.Run(check);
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
        long beforeCatalog = GC.GetAllocatedBytesForCurrentThread();
        // These three 0.3.174 catalog shapes are fixtures now. Keep the printed values
        // independent of the currently installed generator and exercise both card forms.
        foreach (var (template, opcode, slot, kind, flags) in new[] {
            ("N:B", "gain_block", "block", HotCardOpKind.GainBlock, "block_reference has_numeric_literal immediate_block_gain printed_block_value scalable_reward_wording"),
            ("N:Draw", "draw_cards", "draw", HotCardOpKind.Draw, "count_unit_reference draw_reference effect_family_draw has_numeric_literal leading_draw_reference legacy_direct_draw_center scalable_reward_wording"),
            ("N:E", "gain_energy", "energy", HotCardOpKind.GainEnergy, "has_numeric_literal scalable_reward_wording")
        })
        {
            var spec = new OperationRuntimeSpec(1, opcode, "immediate", "self", "none", "none", "any", flags.Split(' '), [new(slot, 3)]);
            var op = Atom(template) with { RuntimeSpec = spec };
            var original = Card(op) with { Upgrade = new(1, [new(CardUpgradeKind.IncreaseNumber, 0, 2, slot)], "", [], "") };
            foreach (bool plusForm in new[] { false, true })
                check(ChaosHotCompiler.TryCompile(original, plusForm, out var p, out _) &&
                    p.Ops.Single().Op == kind && (kind == HotCardOpKind.GainBlock ? p.Block : p.Magic) == (plusForm ? 5 : 3),
                    $"historical {template} form (upgraded={plusForm}) compiles with its own printed value");
        }
        // A cold scan used to allocate over 6 GB by repeatedly decoding common AA helpers.
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeCatalog;
        check(allocated < 3_000_000_000L, $"initial catalog and six form compilations allocate under 3 GB ({allocated:N0} bytes)");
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
        check(ChaosDirect.TryCompile(common, false, out var typedCommon, out _, null) &&
            typedCommon.Direct!.Steps.All(s => s.NativeScalar) && mix.Direct == null &&
            mix.Ops.SequenceEqual(ChaosNativeBytecode.Lower(common, typedCommon).Ops),
            "previously supported damage, Block and draw all receive typed instructions before native bytecode lowering");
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
        check(ChaosHotCompiler.TryCompile(Card(random), false, out var randomProgram, out _) && randomProgram.Direct != null,
              "AA random attack compiles with its independent preliminary target roll");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("N:LowestHpD"), block)),
              "unplayed lowest-HP damage plus block is safe to isolate");
        var condition = Atom("C:ifTargetVulnerable");
        var conditionalDamage = damage with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
        check(ChaosHotCompiler.IsManualOnly(Card(condition, conditionalDamage, Atom("M:base"))),
              "blocked on-play conditional payoff and local damage modifier have no passive hook");
        var flatHits = Atom("M:repeat", "flat_extra");
        check(ChaosHotCompiler.TryCompile(Card(damage, flatHits), false, out var multi, out _) &&
              multi.Hits == 2 && multi.Ops.Count(o => o.Op == HotCardOpKind.Attack) == 1 &&
              Rejects(Card(flatHits)) && ChaosHotCompiler.TryCompile(Card(damage, Atom("M:repeat", "hp_loss_scaled")), false, out _, out _),
              "flat and history-dependent hit counts each keep the attack in a single command");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("N:Discard"), Atom("I:Upgrade"))) &&
              ChaosHotCompiler.IsManualOnly(Card(Atom("T:DX")) with { Cost = -1 }),
              "blocked native selection and fixed-shape X operation preserve their host in hand");
        check(ChaosHotCompiler.IsManualOnly(Card(Atom("A:turnStart"), conditionalDamage) with { Type = GeneratedCardType.Power }),
              "turn-start power is armed only by playing its host");
        foreach (var template in new[] { "F:WhileDiscardArrowShot", "C:whenThisCardExhausted",
            "R:AtTurnStartIfInExhaust", "R:PlayAtTurnEndIfTopOfDraw", "A:rule", "F:CostIfWahKi" })
            check(ChaosHotCompiler.IsManualOnly(Card(Atom(template), block)),
                $"catalogued {template} uses its classified passive or activation boundary");
        check(!ChaosHotCompiler.IsManualOnly(Card(condition, conditionalDamage with {
            Parameters = new Dictionary<string,int> { ["triggerIndex"] = 1 } })),
            "invalid forward/self trigger links cannot enter a root");
        foreach (var name in new[] { "R:Forge", "NCR:Summon", "D:GainFocus", "N:Thorns", "N:Intangible", "N:AllPoison",
            "NCR:ApplyDoomAll", "T:Poison" })
            check(ChaosHotCompiler.TryCompile(Card(Atom(name)), false, out _, out _, _ => 11),
                $"native catalog {name} has a direct hot instruction");
        check(ChaosHotCompiler.TryCompile(Card(block) with { Type = GeneratedCardType.Power }, false, out var powerBlock, out _) &&
              ((HotCardOpFlags)powerBlock.Ops[0].Flags).HasFlag(HotCardOpFlags.Unpowered) &&
              ChaosHotCompiler.TryCompile(Card(damage) with { Type = GeneratedCardType.Power }, false, out var rawPower, out _)
              && rawPower.Direct != null, "power cards compile their unpowered block and direct damage");
        var passive = Atom("R:DamageUpWhenDrawn");
        check(ChaosHotCompiler.TryCompile(Card(random, passive), false, out _, out _) && ChaosHotCompiler.IsManualOnly(Card(random, passive)),
              "a random attack and its draw-growth listener share the same card instance");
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
            damage with { RuntimeSpec = damage.RuntimeSpec! with { Values = [new("damage", int.MaxValue, Offset: 1)] } },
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

        var patchOwner = new HarmonyLib.Harmony("AACS.CompilerChecks.Damage");
        HotPatchScope.Run(patchOwner, () => ChaosDirect.Install(patchOwner));
        var rules = Activator.CreateInstance<HotRules>();
        foreach (var prop in typeof(HotRules).GetProperties())
            if (prop.PropertyType.IsArray && prop.GetValue(rules) == null)
                prop.SetValue(rules, Array.CreateInstance(prop.PropertyType.GetElementType()!, 0));
        typeof(HotRules).GetProperty(nameof(HotRules.Cards))!.SetValue(rules, new[] { def, def });
        typeof(HotRules).GetProperty(nameof(HotRules.Monsters))!.SetValue(rules, new[] { Activator.CreateInstance<HotMonsterDef>() });
        CombatHotState Enemies(params int[] hp)
        {
            var s = new CombatHotState { Player = new() { Flags = HotCreatureFlags.Alive, CurrentHp = 70, MaxHp = 70 },
                CombatFlags = HotCombatFlags.IsInProgress, EnemyCount = (byte)hp.Length, RosterCount = (byte)hp.Length,
                PlayCount = 1, MaxHandSize = 10 };
            s.Cards[0] = new() { CardUid = 33, CardDefId = 1 };
            for (int i = 0; i < hp.Length; i++)
            {
                s.ActiveEnemyRoster[i] = (byte)i;
                s.Enemies[i].Vital = new() { Flags = HotCreatureFlags.Alive | HotCreatureFlags.ActiveInRoster,
                    CurrentHp = hp[i], MaxHp = hp[i] };
            }
            s.Rng[(int)HotRngStream.CombatTargets] = HotRng.CreateFromSeed(714);
            return s;
        }
        static GeneratorOperation Number(GeneratorOperation op, string slot, int value) => op with
        {
            RuntimeSpec = op.RuntimeSpec! with { Values = op.RuntimeSpec!.Values.Select(v =>
                v.Id == slot ? v with { BaseValue = value } : v).ToArray() }
        };
        ChaosHotProgram Compile(GeneratedCard fixture, bool improved = false) =>
            ChaosHotCompiler.TryCompile(fixture, improved, out var p, out var why) ? p : throw new InvalidOperationException(why);
        HotExecScratch Play(ref CombatHotState s, ChaosHotProgram p, int target = 0, int spent = 0)
        {
            var scratch = new HotExecScratch();
            HotColdSidecar? cold = null;
            ChaosDirect.Execute(ref s, ref cold, rules, scratch, 0, target, spent, p);
            return scratch;
        }
        var twoHits = atoms.First(a => a.Template == "N:AllD" &&
            OperationRuntimeSpecCompiler.GetOrCompile(a).Values.Any(v => v.Id == "hits" && v.BaseValue == 2));
        var area = Number(new(twoHits.Template, twoHits.Scope, twoHits.ChineseText, new Dictionary<string, int>(),
            RequiresSingleTarget: twoHits.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(twoHits)), "damage", 5);
        var echo = Card(area, Atom("M:RepeatAreaOnKill")) with { Type = GeneratedCardType.Attack,
            Upgrade = new(1, [new(CardUpgradeKind.IncreaseNumber, 0, 2, "damage")], "", [], "") };
        var root = Enemies(5, 6, 100);
        var sweep = root;
        var echoScratch = Play(ref sweep, Compile(echo), -1);
        check(sweep.Enemies[2].Vital.CurrentHp == 80 && echoScratch.NextAttackCommandSeq == 4 &&
            root.Enemies[2].Vital.CurrentHp == 100 && root.Enemies[0].Vital.CurrentHp == 5,
            "Silent hunter repeats a separate area attack for each enemy killed, including kills on extra hits");
        var sweepPlus = root;
        sweepPlus.Cards[0].UpgradeLevel = 1;
        check(Play(ref sweepPlus, Compile(echo, true), -1).NextAttackCommandSeq == 4 &&
            sweepPlus.Enemies[2].Vital.CurrentHp == 72, "upgraded hunter takes both kills in one attack and gains two repeats");

        var randomState = Enemies(100, 100);
        var expectedRandom = randomState;
        var randomFixed = Number(Number(random, "hits", 2), "damage", 3);
        HotCombatEngine.PickRandomLivingEnemySlot(ref expectedRandom);
        int first = HotCombatEngine.PickRandomLivingEnemySlot(ref expectedRandom);
        int second = HotCombatEngine.PickRandomLivingEnemySlot(ref expectedRandom);
        var r = Play(ref randomState, Compile(Card(randomFixed)), -1);
        check(randomState.Rng[(int)HotRngStream.CombatTargets].Counter == expectedRandom.Rng[(int)HotRngStream.CombatTargets].Counter &&
            randomState.Enemies[0].Vital.CurrentHp == 100 - (first == 0 ? 3 : 0) - (second == 0 ? 3 : 0) && r.NextAttackCommandSeq == 1,
            "random AA attack consumes the preliminary target and both per-hit rolls in the same stream");
        var raw = Enemies(100, 40);
        raw.Enemies[1].Vital.Block = 2;
        check(Play(ref raw, Compile(Card(Number(Atom("N:LowestHpD"), "damage", 7)) with { Type = GeneratedCardType.Power }),
            -1).NextAttackCommandSeq == 0 && raw.Enemies[1].Vital.CurrentHp == 35 && raw.Enemies[0].Vital.CurrentHp == 100,
            "lowest-HP power damage respects block and consumes no attack command");
        var scaled = Enemies(100);
        scaled.HistoryUnblockedHitsReceived = 2;
        var historyMod = Number(Atom("M:repeat", "hp_loss_scaled"), "hits_per_hp_loss_event", 2);
        check(Play(ref scaled, Compile(Card(Number(damage, "damage", 3), historyMod))).NextAttackCommandSeq == 1 &&
            scaled.Enemies[0].Vital.CurrentHp == 85, "HP-loss history adds four hits to one powered attack");
        var energyState = Enemies(100);
        energyState.Cards[0].Flags = HotCardFlags.CostsX;
        energyState.Cards[0].CapturedEnergy = 2;
        var energyDamage = Compile(Card(Number(Atom("T:DX"), "damage", 4)) with { Cost = -1 });
        var autoplay = energyState;
        Play(ref energyState, energyDamage, spent: 3);
        Play(ref autoplay, energyDamage);
        check(energyState.Enemies[0].Vital.CurrentHp == 88 && autoplay.Enemies[0].Vital.CurrentHp == 92,
            "X attack uses spent energy when played manually and captured energy when autoplayed");
        var xZero = Enemies(100);
        xZero.Cards[0].Flags = HotCardFlags.CostsX;
        check(Play(ref xZero, energyDamage).NextAttackCommandSeq == 0 && xZero.Enemies[0].Vital.CurrentHp == 100,
            "zero energy X causes zero hits and leaves attack hooks untouched");
        var cond = Atom("C:ifOwnerLostHpThisTurn");
        var linked = new Dictionary<string, int> { ["triggerIndex"] = 0 };
        var conditional = Compile(Card(cond, Atom("N:HP-"), Number(energy, "energy", 2) with { Parameters = linked }));
        var unfavorable = Enemies(100);
        var favorable = unfavorable;
        favorable.Counters[(int)HotCounterSlot.HasLostHpThisTurn] = 1;
        Play(ref unfavorable, conditional);
        Play(ref favorable, conditional);
        check(unfavorable.Energy == 0 && favorable.Energy == 2 && unfavorable.Player.CurrentHp < 70,
            "immediate conditions retain their first result across intervening damage on each branch");
        var doubleBlock = Enemies(100);
        Play(ref doubleBlock, Compile(Card(Number(block, "block", 4), Number(block, "block", 7))));
        check(doubleBlock.Player.Block == 11, "two independent block values are applied in source order");

        var counted = Enemies(100);
        counted.DrawCount = 3;
        counted.Cards[counted.PlayStart] = counted.Cards[0];
        var drawCounted = Compile(Card(Atom("CL:ForEachDrawPileCard"), Number(damage, "damage", 4)));
        check(Play(ref counted, drawCounted).NextAttackCommandSeq == 1 && counted.Enemies[0].Vital.CurrentHp == 88,
            "an adjacent draw-pile count scales hits inside one attack command");
        var orbCounted = Enemies(100);
        orbCounted.OrbCount = 3;
        var orbs = Compile(Card(Number(damage, "damage", 3), Atom("D:ForEachOrb"), Atom("D:RepeatPerOrb")));
        check(Play(ref orbCounted, orbs).NextAttackCommandSeq == 1 && orbCounted.Enemies[0].Vital.CurrentHp == 91,
            "an orb prefix replaces the modifier's count so three orbs cause exactly three hits");
        var fatal = Compile(Card(area, Atom("C:ifFatal"), Number(Atom("I:GainMaxHp"), "amount", 4) with
            { Parameters = new Dictionary<string, int> { ["triggerIndex"] = 1 } }));
        var lethal = Enemies(5, 100);
        var nonlethal = Enemies(20, 100);
        Play(ref lethal, fatal, -1);
        Play(ref nonlethal, fatal, -1);
        check(lethal.Player.MaxHp == 74 && lethal.Player.CurrentHp == 74 && nonlethal.Player.MaxHp == 70,
            "fatal payoff uses a real direct kill from the attack's results and only rewards the lethal branch");
        var spendRepeat = Compile(Card(Number(Atom("D:ForEachEnergySpentThisTurn"), "threshold", 2),
            Number(damage, "damage", 3) with { Parameters = linked }));
        var spent = Enemies(100);
        spent.Counters[(int)HotCounterSlot.EnergySpentThisTurn] = 8;
        check(Play(ref spent, spendRepeat, spent: 3).NextAttackCommandSeq == 2 && spent.Enemies[0].Vital.CurrentHp == 94,
            "energy-spent condition excludes the current payment and issues a separate attack for each completed threshold");
        var melodyRepeat = Compile(Card(Atom("F:ForEachMelody"), Number(damage, "damage", 4) with { Parameters = linked }));
        var melody = Enemies(100);
        melody.Fool.MelodyStarted[0] = 7;
        melody.Fool.MelodyStarted[2] = 1;
        check(Play(ref melody, melodyRepeat).NextAttackCommandSeq == 2 && melody.Enemies[0].Vital.CurrentHp == 92,
            "Fool repeat counts distinct active melodies and resolves each child independently");
        // A repeat can scale a damage modifier belonging to another phase, not just its own children.
        var cadence = RegressionCards.At(GeneratedCharacter.Fool, 17003215, 4);
        foreach (bool upgraded in new[] { false, true })
        {
            var turn = Compile(cadence, upgraded).Turns ?? throw new Exception("Missing end-turn damage");
            foreach (int melodies in new[] { 0, 1, 2, 3 })
            {
                var s = Enemies(100);
                for (int i = 0; i < melodies; i++) s.Fool.MelodyStarted[i] = 2;
                var source = s.Cards[0];
                HotColdSidecar? cold = null;
                ChaosDirect.ExecuteTriggered(ref s, ref cold, rules, new HotExecScratch(), in source, -1, 0, 0, turn.Payoff!, true);
                int total = (upgraded ? 8 : 7) * (1 + 2 * melodies);
                check(s.Enemies[0].Vital.CurrentHp == 100 - total,
                    $"Fool 17003215/4 upgraded={upgraded} deals {total} at turn end for {melodies} melody types");
            }
        }
        var scaledHits = Number(Atom("M:repeat"), "extra_hits", 2) with
            { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 1 } };
        var repeatX = Card(Number(damage, "damage", 4), Atom("F:ForEachEnergyX"), scaledHits) with { Cost = -1 };
        var repeatState = Enemies(100);
        repeatState.Cards[0].Flags |= HotCardFlags.CostsX;
        Play(ref repeatState, Compile(repeatX), spent: 3);
        check(repeatState.Enemies[0].Vital.CurrentHp == 72, "an immediate modifier repeats twice per paid X, even after damage");
        var shot = Compile(Card(Number(damage, "damage", 6), Atom("F:ShootArrow")) with
            { Type = GeneratedCardType.Attack, Tags = [CardTag.Shoot] });
        var quiver = Enemies(100);
        HotFoolTarot.GainArrow(ref quiver);
        var empty = Enemies(100);
        Play(ref quiver, shot);
        Play(ref empty, shot);
        check(quiver.Enemies[0].Vital.CurrentHp == 94 && HotFoolTarot.CountAvailableArrows(in quiver) == 0 &&
            empty.Enemies[0].Vital.CurrentHp == 100, "Fool shot consumes an available arrow and deals no damage from an empty quiver");

        var followups = Compile(Card(Number(damage, "damage", 9), Atom("CL:GainBlockEqualDamage"), Atom("CL:DamageOtherEnemiesEqual")));
        var blockedKill = Enemies(4, 100, 60);
        blockedKill.Enemies[0].Vital.Block = 2;
        blockedKill.Enemies[2].Vital.Block = 3;
        var followupScratch = Play(ref blockedKill, followups);
        check(blockedKill.Player.Block == 9 && blockedKill.Enemies[1].Vital.CurrentHp == 91 &&
            blockedKill.Enemies[2].Vital.CurrentHp == 54 && followupScratch.NextAttackCommandSeq == 1,
            "last-damage followups use blocked, unblocked and overkill results without creating a second attack");
        var rawSkill = Enemies(70);
        var naked = Compile(Card(Number(Atom("NCR:UnpoweredDamage"), "amount", 7), Number(Atom("T:LoseHp"), "amount", 2)));
        rawSkill.Enemies[0].Vital.Block = 4;
        check(Play(ref rawSkill, naked).NextAttackCommandSeq == 0 && rawSkill.Enemies[0].Vital.CurrentHp == 65,
            "Necrobinder unpowered damage consumes Block while the following HP loss bypasses it");

        var growingAttack = Compile(Card(Number(damage, "damage", 4), Number(Atom("I:IncreaseDamageThisCombat"), "amount", 6)));
        var growthRoot = Enemies(100);
        growthRoot.PlayCount = 2;
        growthRoot.Cards[1] = new() { CardUid = 44, CardDefId = 1 };
        var growthBranch = growthRoot;
        Play(ref growthBranch, growingAttack);
        Play(ref growthBranch, growingAttack);
        check(growthBranch.Enemies[0].Vital.CurrentHp == 86 && growthBranch.Cards[0].Var0Delta == 12 &&
            growthBranch.Cards[1].Var0Delta == 0 && growthRoot.Cards[0].Var0Delta == 0,
            "replaying self-growing damage reads the original UID and leaves its duplicate and sibling branch untouched");
        var growingBlock = Compile(Card(Number(block, "block", 4), Number(Atom("D:IncreaseThisCardBlockRun"), "amount", 3)));
        var deckCopy = Enemies(100);
        var combatCopy = deckCopy;
        deckCopy.Cards[0].Flags |= HotCardFlags.HasDeckVersion;
        Play(ref deckCopy, growingBlock);
        Play(ref deckCopy, growingBlock);
        Play(ref combatCopy, growingBlock);
        check(deckCopy.Player.Block == 11 && deckCopy.Cards[0].Var1Delta == 6 && deckCopy.Growth[5] == 2 &&
            deckCopy.LongTermResourceValue == 6 && combatCopy.Cards[0].Var1Delta == 3 && combatCopy.LongTermResourceValue == 0,
            "run-long block grows each combat UID and credits permanent growth only for a deck-linked instance");
        var costState = Enemies(100);
        costState.Cards[0].BaseEnergyCost = 3;
        var startingCost = costState;
        Play(ref costState, Compile(Card(Number(Atom("I:ReduceThisCardCostCombat"), "amount", 2), damage)));
        check(HotCostModifiers.GetLocalEnergyCost(in costState.Cards[0], null) == 1 &&
            HotCostModifiers.GetLocalEnergyCost(in startingCost.Cards[0], null) == 3,
            "on-play cost reduction changes only its source instance in the played branch");
        Play(ref costState, Compile(Card(Atom("D:SetThisCardCostZero"))));
        Play(ref costState, Compile(Card(Number(Atom("D:IncreaseThisCardCost"), "amount", 2))));
        HotColdSidecar? costCold = null;
        HotCostModifiers.ExpireAfterPlay(ref costState.Cards[0], ref costCold);
        HotCostModifiers.ExpireTurnEnd(ref costState, ref costCold);
        check(HotCostModifiers.GetLocalEnergyCost(in costState.Cards[0], costCold) == 2,
            "absolute zero and additive AA combat adjustments remain active after play and turn end");
        var raised = Enemies(100);
        raised.Cards[0].Flags |= HotCardFlags.CostsX;
        var summonX = Compile(Card(Number(Atom("NCR:SummonX"), "amount", 4)) with { Cost = -1 });
        Play(ref raised, summonX, spent: 3);
        check(raised.Osty.MaxHp == 12 && raised.Osty.CurrentHp == 12, "Necrobinder X summon resolves separately for each unit of paid energy");

        static GeneratedCard GeneratedAt(int seed, int index, GeneratedCharacter character = GeneratedCharacter.Defect) =>
            RegressionCards.At(character, seed, index);
        var xGrowth = GeneratedAt(615, 63);
        var grown = Enemies(100);
        grown.Cards[0].Flags = HotCardFlags.CostsX;
        var grownPlus = grown;
        Play(ref grown, Compile(xGrowth), spent: 3);
        Play(ref grownPlus, Compile(xGrowth, true), spent: 3);
        check(grown.Player.Block == 9 && grown.Cards[0].Var1Delta == 3 && grownPlus.Cards[0].Var1Delta == 4,
            "seed 615 Defect 63 permanently grows its instance by captured X and X+1 on upgrade");
        var xFrost = GeneratedAt(291, 63);
        var frozen = Enemies(100);
        frozen.OrbCapacity = 5;
        typeof(HotRules).GetProperty(nameof(HotRules.Orbs))!.SetValue(rules, Enum.GetValues<HotOrbId>().Select(id =>
            new HotOrbDef { DefId = (byte)id, OrbId = id, Entry = id.ToString(), BasePassiveVal = 0, BaseEvokeVal = 0 }).ToArray());
        frozen.Cards[0].Flags = HotCardFlags.CostsX;
        var frozenPlus = frozen;
        Play(ref frozen, Compile(xFrost), spent: 2);
        Play(ref frozenPlus, Compile(xFrost, true), spent: 2);
        check(frozen.OrbCount == 2 && frozenPlus.OrbCount == 3 && rules.Orbs[frozen.Orbs[0].OrbTypeId].OrbId == HotOrbId.Frost &&
            frozen.Enemies[0].Vital.CurrentHp == 91 && frozenPlus.Enemies[0].Vital.CurrentHp == 89,
            "seed 291 Defect 63 channels its assigned Frost for each X then applies its independently upgraded damage");
        var scheduledX = GeneratedAt(291, 27);
        check(ChaosHotCompiler.IsManualOnly(scheduledX),
            "a catalogued scheduled draw with a captured X is safe to hold before the power arms");
        var incorrect = xFrost.Operations[0] with { Parameters = new Dictionary<string, int> { ["specialX"] = 1, ["specialXMask"] = 2 } };
        var wrongMask = xFrost with { Operations = [incorrect, .. xFrost.Operations.Skip(1)] };
        check(Rejects(wrongMask) && !ChaosHotCompiler.IsManualOnly(wrongMask), "a forged special-X mask is rejected at admission and execution");
        var variableHits = SpecialXCardConverter.ConvertOperation(area, 2, 1);
        var hitsState = Enemies(100);
        hitsState.Cards[0].Flags = HotCardFlags.CostsX;
        Play(ref hitsState, Compile(Card(variableHits) with { Type = GeneratedCardType.Attack, Cost = -1 }), spent: 3);
        check(hitsState.Enemies[0].Vital.CurrentHp == 85,
            "a native X conversion of the hit-count slot leaves five damage per hit and attacks three times");
        var strengthX = GeneratedAt(1729, 56, GeneratedCharacter.Ironclad);
        var vulnerableX = GeneratedAt(2026, 41, GeneratedCharacter.Necrobinder);
        check(ChaosHotCompiler.TryCompile(strengthX, false, out var sx, out _, _ => 1) &&
            sx.Direct?.Steps[0] is { Kind: DirectKind.Power, Target: DirectTarget.Self, Amount.EnergyX: true } &&
            ChaosHotCompiler.TryCompile(vulnerableX, true, out var vx, out _, _ => 1) &&
            vx.Direct?.Steps[0] is { Kind: DirectKind.Power, Target: DirectTarget.Selected, Amount.EnergyX: true },
            "real special-X Strength and Vulnerable cards bind their own resource, native power and target");
        var transformed = GeneratedAt(1, 4, GeneratedCharacter.Regent);
        check(Compile(transformed).Direct?.Steps[0].Choice is { Effect: ChaosChoiceEffect.Transform, Count: 2, Token.Card: HotCustomCardId.MinionSacrifice }
            && Compile(transformed, true).Direct?.Steps[0].Choice.Count == 3,
            "Begone's substituted Minion Sacrifice uses the generated hand-selection count, including its upgrade");
        var triggerX = GeneratedAt(1, 7, GeneratedCharacter.Necrobinder);
        check(ChaosHotCompiler.TryCompile(triggerX, false, out _, out _, _ => 1) &&
            ChaosHotCompiler.TryCompile(triggerX, true, out _, out _, _ => 1),
            "the Doom-triggered program compiles the generated X effect in both forms");

        var arrowHit = Number(damage, "damage", 5);
        var ifShot = Atom("F:IfShotSucceeded");
        var gainOnShot = Number(energy, "energy", 2) with { Parameters = new Dictionary<string, int> { ["triggerIndex"] = 3 } };
        var arrow = Card(arrowHit, Atom("F:ShootArrow"), Atom("F:AimMultiplier"), ifShot, gainOnShot)
            with { Type = GeneratedCardType.Attack };
        var shotProgram = Compile(arrow);
        var arrowState = Enemies(100);
        HotFoolTarot.GainArrow(ref arrowState, 1);
        Play(ref arrowState, shotProgram);
        check(arrowState.Energy == 2 && arrowState.Enemies[0].Vital.CurrentHp == 95, "the returned arrow success flag enables its dependent reward");
        var noArrow = Enemies(100);
        Play(ref noArrow, shotProgram);
        check(noArrow.Energy == 0 && noArrow.Enemies[0].Vital.CurrentHp == 100, "an attempted shot with no arrow skips its reward and damage");
        var aim = Activator.CreateInstance<HotPowerDef>();
        typeof(HotPowerDef).GetProperty(nameof(HotPowerDef.PowerId))!.SetValue(aim, HotPowerId.AimPower);
        typeof(HotPowerDef).GetProperty(nameof(HotPowerDef.Domain))!.SetValue(aim, HotPowerDomain.Fool);
        typeof(HotPowerDef).GetProperty(nameof(HotPowerDef.HookMask))!.SetValue(aim,
            HotHookMask.ModifyDamageAdditive | HotHookMask.BeforeAttack | HotHookMask.AfterAttack);
        typeof(HotRules).GetProperty(nameof(HotRules.Powers))!.SetValue(rules, new[] { Activator.CreateInstance<HotPowerDef>(), aim });
        var aimed = Enemies(100);
        aimed.ActiveHookMask = (ulong)aim.HookMask;
        aimed.PowerCount = 1;
        aimed.Powers[0] = new() { OwnerSlot = 0, PowerDefId = 1, Amount = 2 };
        HotFoolTarot.GainArrow(ref aimed, 1);
        var scheduledAim = aimed;
        Play(ref aimed, shotProgram);
        check(aimed.Enemies[0].Vital.CurrentHp == 89 && HotCombatEngine.GetPowerAmount(in aimed,0,1) == 0,
            $"the arrow adds three times its two Aim stacks to five damage, then consumes Aim (HP {aimed.Enemies[0].Vital.CurrentHp}, Aim {HotCombatEngine.GetPowerAmount(in aimed,0,1)})");
        var mixedShot = Card(arrowHit, Atom("F:ShootArrow"), Atom("F:AimMultiplier"), Atom("A:turnStart"), arrowHit with
            { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 3 } }) with { Type = GeneratedCardType.Attack };
        var arrowPayoff = Compile(mixedShot).Turns?.Payoff ?? throw new InvalidOperationException("Missing scheduled arrow program");
        var aimedSource = scheduledAim.Cards[0];
        HotColdSidecar? aimedCold = null;
        ChaosDirect.ExecuteTriggered(ref scheduledAim, ref aimedCold, rules, new HotExecScratch(), in aimedSource, 0, 0, 0, arrowPayoff, true);
        check(scheduledAim.Enemies[0].Vital.CurrentHp == 89 && HotFoolTarot.CountAvailableArrows(in scheduledAim) == 0,
            "damage in a different trigger uses the source's arrow and its Aim multiplier");
        var energyTimes = Card(Atom("F:ForEachEnergyX"), Number(block,"block",3) with
            { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } }) with { Cost = -1 };
        var repeated = Enemies(100);
        repeated.Cards[0].Flags |= HotCardFlags.CostsX;
        Play(ref repeated, Compile(energyTimes), spent: 3);
        check(repeated.Player.Block == 9, "the catalogue's energy-X repeat executes its child for each resource spent");
        var stardust = Card(Atom("N:ProxyDamage_Atomic_StarX_Stardust")) with
            { Type = GeneratedCardType.Attack, HasStarCostX = true, Target = TargetMode.Other };
        var starsAttack = Enemies(100);
        starsAttack.Cards[0].Flags |= HotCardFlags.HasStarCostX;
        var starScratch = new HotExecScratch { LastStarsSpent = 3 };
        HotColdSidecar? starCold = null;
        ChaosDirect.Execute(ref starsAttack, ref starCold, rules, starScratch, 0, -1, 0, Compile(stardust));
        check(starsAttack.Enemies[0].Vital.CurrentHp == 85, "Stardust directs one five-damage hit per star paid at a random live enemy");

        var royalty = Activator.CreateInstance<HotPowerDef>();
        typeof(HotPowerDef).GetProperty(nameof(HotPowerDef.PowerId))!.SetValue(royalty, HotPowerId.RoyaltiesPower);
        var artifact = Activator.CreateInstance<HotPowerDef>();
        typeof(HotPowerDef).GetProperty(nameof(HotPowerDef.PowerId))!.SetValue(artifact, HotPowerId.ArtifactPower);
        typeof(HotRules).GetProperty(nameof(HotRules.Powers))!.SetValue(rules, new[] { royalty, royalty, artifact });
        typeof(HotRules).GetProperty(nameof(HotRules.ArtifactPowerDefId))!.SetValue(rules, (ushort)2);
        var royaltyCard = Card(Number(Atom("A:ProxyAtomic_Royalties"), "amount", 3));
        var rewarded = Enemies(100);
        if (!ChaosHotCompiler.TryCompile(royaltyCard, false, out var royalties, out var why, _ => 1))
            throw new InvalidOperationException(why);
        Play(ref rewarded, royalties);
        check(HotCombatEngine.GetPowerAmount(in rewarded, 0, 1) == 3 && rewarded.Growth[3] == 1 && rewarded.LongTermResourceValue == 3,
            "Royalties credits the solver's long-term resource score for the actual power amount applied");
        var stripped = Enemies(100);
        stripped.Enemies[0].Vital.Block = 12;
        stripped.PowerCount = 1;
        stripped.Powers[0] = new() { OwnerSlot = 3, PowerDefId = 2, Amount = 2 };
        Play(ref stripped, Compile(Card(Number(damage, "damage", 4), Atom("T:RemoveBlockAndArtifact"))));
        check(stripped.Enemies[0].Vital.Block == 0 && stripped.Enemies[0].Vital.CurrentHp == 100 &&
            HotCombatEngine.GetPowerAmount(in stripped, 3, 2) == 0, "Expose removes the target's remaining Block and every Artifact stack after the strike");
        DirectCoverageChecks.Run(check);
        HotPatchScope.Run(patchOwner, () => patchOwner.UnpatchAll(patchOwner.Id));
    }
}
