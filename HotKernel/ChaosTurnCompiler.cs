namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosTurnRules
{
    internal static bool IsTrigger(GeneratorOperation op) => ChaosCombatRules.IsRule(op)
        || op.RuntimeSpec?.Trigger is { } trigger && (ChaosOperationExecutor.RequiresCompositePower(op) || IsPileEvent(trigger.Kind));

    private static bool IsPileEvent(string kind) => kind is "turn_start_if_self_in_exhaust" or "turn_end_if_self_in_exhaust"
        or "arrow_shot_if_self_in_discard" or "self_exhausted" or "this_card_dislodges_arrow";

    internal static bool HasPileX(GeneratedCard card)
    {
        if (card.Cost != -1 && !card.HasStarCostX || !card.Operations.Any(op => IsPileEvent(op.RuntimeSpec?.Trigger?.Kind ?? "") ||
            op.Template is "R:DamageUpWhenDrawn" or "R:CostDownWhenDrawn")) return false;
        static bool ReadsPileX(IReadOnlyList<GeneratorOperation> ops)
        {
            for (int i = 0; i < ops.Count; i++)
            {
                if (ops[i].RuntimeSpec?.Values.Any(v => v.Source is "energy_x" or "star_x" or "special_x") != true) continue;
                if (ops[i].Template is "R:DamageUpWhenDrawn" or "R:CostDownWhenDrawn") return true;
                for (int index = i; ops[index].Parameters.TryGetValue("triggerIndex", out int parent) && (uint)parent < index; index = parent)
                    if (IsPileEvent(ops[parent].RuntimeSpec?.Trigger?.Kind ?? "")) return true;
            }
            return false;
        }
        return ReadsPileX(card.Operations) || card.Upgrade != null && ReadsPileX(CardUpgradeGenerator.GetUpgradedOperations(card));
    }

    internal static bool TryCompile(GeneratedCard card, bool upgraded, out ChaosHotProgram program,
        out string reason, Func<HotPowerId, ushort>? resolve, bool captured = false)
    {
        program = null!;
        reason = "AA scheduled effect has an unsupported trigger, payoff or activation phase";
        if (!ChaosUpgrade.CanCapture(card) || !Enum.IsDefined(card.Type) || !Enum.IsDefined(card.Target)
            || card.CustomKeywords is { Count: > 0 } || card.Tags.Any(t => !Enum.IsDefined(t))) return false;
        var ops = upgraded ? CardUpgradeGenerator.GetUpgradedOperations(card) : card.Operations;
        if (ops.Count is 0 or > byte.MaxValue || ops.Count != card.Operations.Count) return false;
        var groups = new Dictionary<int,List<int>>();
        var owner = new int[ops.Count];
        var immediate = new List<int>();
        var nested = new Dictionary<int,ChaosTurnProgram>();
        var rootRules = new List<ChaosCombatRule>();
        var nodes = new List<ChaosTurnProgram>();
        var piles = new List<ChaosTurnProgram>();
        var activationParents = new Dictionary<int,int>();
        for (int i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            if (!ChaosOperationCatalog.IsKnownFormOperation(card, upgraded, i, op) &&
                !ChaosDirect.TrySpecialX(card, op, upgraded, out _, out _, captured)) return false;
            int parent = op.Parameters.GetValueOrDefault("triggerIndex", -1);
            if (op.Parameters.ContainsKey("triggerIndex") && (parent < 0 || parent >= i)) return false;
            bool composite = ChaosOperationExecutor.RequiresCompositePower(op);
            bool root = composite || op.RuntimeSpec?.Trigger is { } trigger && IsPileEvent(trigger.Kind);
            int previousOwner = parent < 0 ? -1 : owner[parent];
            owner[i] = root ? i : previousOwner;
            if (root)
            {
                groups.Add(i, []);
                activationParents[i] = previousOwner;
                if (previousOwner >= 0)
                {
                    if (!composite) return false;
                    groups[previousOwner].Add(i);
                }
            }
            else if (owner[i] >= 0) groups[owner[i]].Add(i);
            else immediate.Add(i);
        }
        foreach (int modifier in immediate.Where(i => ops[i].RuntimeSpec?.Variant == "m_repeatareaonkill").ToArray())
        {
            // AA checks this printed modifier across the complete definition in its area damage handler.
            foreach (var (key,group) in groups)
                if (IsPileEvent(ops[key].RuntimeSpec?.Trigger?.Kind ?? "") && card.Type != GeneratedCardType.Power &&
                    group.Any(i => ops[i].RuntimeSpec?.Opcode == "deal_damage" && ops[i].RuntimeSpec?.Target == "all_enemies"))
                { group.Add(modifier); group.Sort(); }
            if (!immediate.Any(i => ops[i].RuntimeSpec?.Opcode == "deal_damage" && ops[i].RuntimeSpec?.Target == "all_enemies"))
                immediate.Remove(modifier);
        }
        // ApplyDoom looks up the first threshold modifier on the entire definition.
        int doomModifier=Enumerable.Range(0,ops.Count).FirstOrDefault(i=>ops[i].Template=="NCR:DoomPerDoomThreshold",-1);
        if (doomModifier>=0)
        {
            int prefix=doomModifier>0 && ops[doomModifier-1].Template=="NCR:ForEachDoomThreshold" ? doomModifier-1 : -1;
            foreach(var branch in groups.Values.Append(immediate))
            {
                if(branch.Any(i=>ops[i].Template=="NCR:ApplyDoom"))
                {
                    if(!branch.Contains(doomModifier)) branch.Add(doomModifier);
                    if(prefix>=0 && !branch.Contains(prefix)) branch.Add(prefix);
                    branch.Sort();
                }
                else
                {
                    branch.Remove(doomModifier);
                    if(prefix>=0) branch.Remove(prefix);
                }
            }
        }
        var branches=groups.Values.Append(immediate).ToArray();
        ShareArrowModifiers(ops,branches);
        ShareModifiers(card,upgraded,ops,branches,resolve);
        bool scheduledX = false;
        foreach (var (i, body) in groups)
        {
            var op = ops[i];
            bool separate = activationParents[i] >= 0;
            var rules = separate ? new List<ChaosCombatRule>() : rootRules;
            if (ChaosCombatRules.TryCompile(op, out var rule))
            {
                if (body.Count != 0) return false;
                // AA's HasRule/RuleAmount lookup takes the first matching rule per power.
                if (!rules.Any(r => r.Kind == rule.Kind)) rules.Add(rule);
                if (separate) nested.Add(i,new(HotHookMask.None,false,Rules:rules.ToArray(),
                    Permanent:op.Scope==OperationScope.AbilityRule || op.RuntimeSpec?.Trigger?.Lifetime=="combat"));
                continue;
            }
            if (op.RuntimeSpec?.Trigger is not { } trigger || op.Parameters.Keys.Any(k => k != "triggerIndex") ||
                op.CardTargetSlot != null && !CardEffectRules.IsSelfExhaustEventTrigger(op) &&
                    !(IsPileEvent(trigger.Kind) && op.CardTargetSlot=="thisCard") || op.OrbOutputId != null || op.DerivativeEnchantmentId != null ||
                op.DerivativeEnchantmentAmount.HasValue || op.DerivativeId != null && trigger.Kind != "derivative_played" ||
                op.OrbSourceId != null && trigger.Kind != "lightning_orb_evoked") return false;
            bool pile = IsPileEvent(trigger.Kind);
            if (!pile && !ChaosOperationExecutor.RequiresCompositePower(op)) return false;
            var hook = HookFor(trigger.Kind);
            if (!pile && hook == null) return false;
            var threshold = op.RuntimeSpec.Values.FirstOrDefault(v => v.Id == (trigger.ThresholdSlot ?? trigger.DurationSlot));
            if (op.RuntimeSpec.Values.Any(v => v.Source != "fixed" || (long)v.BaseValue + v.Offset is < 0 or > short.MaxValue)) return false;
            HotCustomCardId derivative = default;
            if (trigger.Kind == "derivative_played")
            {
                derivative = ChaosChoices.DerivativeCardId(DerivativeSlotCatalog.Resolve(op.DerivativeId, op.Template)?.Id);
                if (derivative == HotCustomCardId.None) return false;
            }
            HotOrbId orb = default;
            if (trigger.Kind == "lightning_orb_evoked"
                && (!Enum.TryParse(OrbSlotCatalog.ResolveSource(op.OrbSourceId, op.Template)?.Id, true, out orb) ||
                    orb == HotOrbId.None)) return false;
            // Count the payment before hook-only effects are removed from the callback body.
            bool capturedX = card.Cost == -1 && body.Any(child => ops[child].RuntimeSpec!.Values.Any(v => v.Source is "energy_x" or "special_x"));
            bool capturedStars = body.Any(child => ops[child].RuntimeSpec!.Values.Any(v => v.Source == "star_x" || v.Source == "special_x" && card.HasStarCostX));
            scheduledX |= capturedX || capturedStars;
            foreach (int child in body.ToArray())
            {
                if (!ChaosCombatRules.TryCompileLinked(card,upgraded,op,ops[child],i,out var linked)) continue;
                if (linked.HasValue) rules.Add(linked.Value);
                body.Remove(child);
            }
            ChaosChoices.IncludeTriggeredSelectors(ops,body,immediate);
            if (!TryTriggered(card, upgraded, ops, i, body, resolve, out var payout, out reason,captured)) return false;
            if (trigger.Kind is "turn_start" or "next_turn_start" or "next_turns_start")
            {
                if (body.Any(child => ops[child].Template == "CL:PlayTopDrawCard") && trigger.Kind == "turn_start") hook = HotHookMask.None;
                else if (body.Any(child => ChaosCompositePower.TurnStartOperationNeedsChoiceContext(ops[child]))) hook = HotHookMask.AfterPlayerTurnStartEarly;
            }
            HotCombatSide? expires = trigger.Lifetime is not ("this_turn" or "this_turn_once") ? null :
                trigger.Kind is "attack_received" or "vulnerable_enemy_damage_reduction" ? HotCombatSide.Enemy : HotCombatSide.Player;
            bool copiesSource = body.Any(child => ChaosChoices.CopiesSource(ops[child]));
            var node = new ChaosTurnProgram(hook ?? 0, trigger.Kind is "next_turn_start" or "turns_elapsed" or "next_non_minion_enemy_death_this_turn" or "next_shot_kills",
                trigger.Kind, i, expires, capturedX || copiesSource && card.Cost==-1, Math.Max(trigger.Kind == "energy_cost_at_least_card_played" ? 0 : 1,
                    (threshold?.BaseValue ?? 1) + (threshold?.Offset ?? 0)),
                payout, body.Any(child => ops[child].Parameters.GetValueOrDefault("triggerIndex",-1) == i &&
                    CardEffectRules.RequiresSingleEnemyTarget(ops[child]) && !CardEffectRules.UsesExplicitRandomEnemyTarget(ops[child])),
                derivative, orb, UsesSourceCard: body.Any(child => ops[child].Template is "R:ReturnThisToHand" or "CL:ReturnThisToHand"
                    or "R:PutThisOnDraw" or "F:TransformSadnessToCopy" or "I:PlayThisCard" or "R:PlayThisCard"
                    or "I:IncreaseDamageThisCombat" or "I:AddExhaustedAttackDamage" or "D:IncreaseThisCardCost" or "D:SetThisCardCostZero"
                    or "I:ReduceThisCardCostCombat" or "F:IncreaseAimRun" or "D:IncreaseThisCardBlockRun" or "NCR:IncreaseThisCardDamageRun"),
                CapturesStarX: copiesSource && card.HasStarCostX || capturedStars,
                OriginalIndices: payout == null ? null : body.ToArray());
            if (CardEffectRules.IsNextAttackGrantTrigger(op)) node = node with { Threshold = CardEffectRules.NextAttackGrantCount(op) };
            if (separate) nested.Add(i,node with { Rules=rules.Count>0 ? rules.ToArray() : null, Permanent=trigger.Lifetime=="combat" });
            else (pile ? piles : nodes).Add(node);
        }
        if (nodes.Count + piles.Count + rootRules.Count == 0) return false;
        if (immediate.Count == 0) program = EmptyProgram();
        else
        {
            var projected = Project(card, immediate, -1);
            if (!ChaosHotCompiler.TryCompile(projected, upgraded, out program, out reason, resolve,captured) &&
                !(scheduledX && ChaosDirect.TryCompile(projected,upgraded,out program,out reason,resolve,allowUnspentX:true,captured:captured))) return false;
            if (program.Direct?.Steps.Any(step => step.Kind == DirectKind.RollingGrowth) == true)
                program = program with { Direct = program.Direct with { OriginalIndices = immediate.ToArray() } };
        }
        var main = nodes.FirstOrDefault() ?? new(HotHookMask.None, false);
        // A composite has one next-attack allowance. Its first grant controls both the
        // lifetime and the after-play payoff. Every linked pre-play modifier shares it.
        if (nodes.FirstOrDefault(n => n.Event is "next_attack" or "next_attacks_this_turn") is { } grant)
        {
            var later = nodes.Where(n => n.Root != grant.Root && n.Event is ("next_attack" or "next_attacks_this_turn"))
                .Select(n => n.Root).ToHashSet();
            for (int j = 0; j < rootRules.Count; j++)
                if (later.Contains(rootRules[j].Root)) rootRules[j] = rootRules[j] with { Root=grant.Root };
            nodes.RemoveAll(n => later.Contains(n.Root));
        }
        // Capture once for the whole power. Individual payoffs keep their own targeting rules.
        bool Captures(Func<ChaosTurnProgram,bool> test) => nodes.Any(test) || nested.Values.Any(test);
        program = program with { Turns = main with {
            DrawsCapturedX = Captures(n => n.DrawsCapturedX), CapturesStarX = Captures(n => n.CapturesStarX),
            CapturesTarget = Captures(n => n.NeedsEnemy), UsesSourceCard = nested.Count > 0 || nodes.Any(n => n.UsesSourceCard),
            BySource = nodes.Count > 1 ? nodes.ToArray() : null,
            ByPhase = nodes.Count > 1 ? nodes.OrderBy(n => PhaseOrder(n.Event)).ToArray() : null,
            Rules = rootRules.Count == 0 ? null : rootRules.ToArray(), Piles = piles.Count == 0 ? null : piles.ToArray(),
            Nested = nested.Count == 0 ? null : nested, Definition=card, Permanent=card.Type==GeneratedCardType.Power ||
                ops.Any(op => op.Template is "CL:AfterTurns" or "CL:DieOnUnblockedAttack") } };
        reason = "";
        return true;
    }

    private static bool TryTriggered(GeneratedCard card, bool upgraded, IReadOnlyList<GeneratorOperation> ops, int root,
        List<int> body, Func<HotPowerId,ushort>? resolve, out ChaosHotProgram? program, out string reason, bool captured)
    {
        program = null;
        reason = "";
        if (body.Count == 0) return true;
        var projected = Project(card, body, root);
        var nestedRoots = new Dictionary<int,int>();
        for (int j=0;j<body.Count;j++) if (ChaosOperationExecutor.RequiresCompositePower(ops[body[j]])) nestedRoots[j]=body[j];
        if (!ChaosDirect.TryCompile(projected, upgraded, out var payable, out reason, resolve, triggered:true,nestedRoots:nestedRoots,captured:captured)) return false;
        if (payable.Direct != null) payable = payable with { Direct = payable.Direct with { DoubleXThreshold=ChaosDirect.DoubleXThreshold(card) } };
        program = payable;
        return true;
    }

    private static GeneratedCard Project(GeneratedCard card, List<int> indices, int owner)
    {
        GeneratorOperation Copy(int index)
        {
            var op = card.Operations[index];
            if (!op.Parameters.TryGetValue("triggerIndex", out var parent)) return op;
            var parameters = new Dictionary<string,int>(op.Parameters);
            int mapped=indices.IndexOf(parent);
            if (parent == owner || mapped<0) parameters.Remove("triggerIndex");
            else parameters["triggerIndex"] = mapped;
            return op with { Parameters = parameters };
        }
        var upgrade = card.Upgrade;
        if (upgrade != null) upgrade = upgrade with { Effects = upgrade.Effects
            .Where(e => e.OperationIndex == null || indices.Contains(e.OperationIndex.Value))
            .Select(e => e.OperationIndex is int i ? e with { OperationIndex = indices.IndexOf(i) } : e).ToArray() };
        var operations=indices.Select(Copy).ToArray();
        // The card definition retains its Osty tag for history. Only the projection
        // containing the scheduled Osty attack supplies that action to the direct compiler.
        var tags=card.Tags.Where(tag=> tag switch
        {
            CardTag.OstyAttack => !GeneratedCardTagPolicy.IsOstyAttackCard(card.Operations) || GeneratedCardTagPolicy.IsOstyAttackCard(operations),
            CardTag.Shoot => !card.Operations.Any(FoolComponentRules.IsShootModifier) || operations.Any(FoolComponentRules.IsShootModifier),
            _ => true
        }).ToArray();
        return card with { Operations = operations, Upgrade = upgrade, Tags=tags };
    }

    private static void ShareModifiers(GeneratedCard card,bool upgraded,IReadOnlyList<GeneratorOperation> ops,List<int>[] branches,Func<HotPowerId,ushort>? resolve)
    {
        for(int i=0;i<ops.Count;i++)
        {
            var op=ops[i];
            if(op.Scope!=OperationScope.Modifier || CardEffectRules.IsDependencyPrefix(op)) continue;
            var modifier=ChaosDirect.CompileModifier(card,upgraded,ops,i,resolve);
            if(modifier is not { Kind:DirectKind.Modifier } || modifier.Variant is "doom_per_threshold" or "m_repeatareaonkill" or "shoot_arrow" or "aimmultiplier") continue;
            int prefix=i>0 && ops[i-1].Parameters.GetValueOrDefault("triggerIndex",-1)==op.Parameters.GetValueOrDefault("triggerIndex",-1) &&
                CardEffectRules.IsDependencyPrefix(ops[i-1]) && CardEffectRules.IsLegalDependencyPayoff(ops[i-1],op) ? i-1 : -1;
            bool Consumes(int index) => (modifier.Variant=="strength_scaled" ? ops[index].RuntimeSpec?.Opcode=="gain_block"
                : CardEffectRules.IsEnemyDamage(ops[index])) && (modifier.Anchor<0 || modifier.Anchor==index) &&
                ChaosOperationExecutor.DamageModifierSharesResolution(ops,i,index);
            if(!branches.Any(b=>b.Any(Consumes))) continue;
            foreach(var branch in branches)
            {
                if(!branch.Any(Consumes))
                {
                    // A next-Attack grant consumes its own modifier in the power hooks.
                    int owner=op.Parameters.GetValueOrDefault("triggerIndex",-1);
                    if(owner>=0 && CardEffectRules.IsNextAttackGrantTrigger(ops[owner])) continue;
                    branch.Remove(i);
                    if(prefix>=0) branch.Remove(prefix);
                    if (owner >= 0 && ChaosDirect.IsModifierRepeat(ops[owner]) &&
                        !branch.Any(j => ops[j].Parameters.GetValueOrDefault("triggerIndex", -1) == owner))
                        branch.Remove(owner);
                    continue;
                }
                if(!branch.Contains(i)) branch.Add(i);
                if(prefix>=0 && !branch.Contains(prefix)) branch.Add(prefix);
                // Keep the modifier's gate or live repeat count with the damage it modifies.
                for(int parent=op.Parameters.GetValueOrDefault("triggerIndex",-1);
                    parent>=0 && (ops[parent].RuntimeSpec?.Condition!=null || ChaosDirect.IsModifierRepeat(ops[parent]));
                    parent=ops[parent].Parameters.GetValueOrDefault("triggerIndex",-1))
                    if(!branch.Contains(parent)) branch.Add(parent);
                branch.Sort();
            }
        }
    }

    private static void ShareArrowModifiers(IReadOnlyList<GeneratorOperation> ops, List<int>[] branches)
    {
        if (!ops.Any(FoolComponentRules.IsShootModifier)) return;
        int[] arrows=Enumerable.Range(0,ops.Count).Where(i=>FoolComponentRules.IsShootModifier(ops[i]) || ops[i].Template=="F:AimMultiplier").ToArray();
        foreach (var branch in branches)
        {
            bool readsArrow = branch.Any(i => ops[i].RuntimeSpec?.Condition?.Kind=="this_card_shot_arrow" ||
                ops[i].RuntimeSpec is { Opcode:"deal_damage", Target:"selected_enemy" or "event_enemy" or "lowest_hp_enemy" } &&
                !ChaosOperationExecutor.RequiresOriginalOperationRoute(ops[i].Template));
            branch.RemoveAll(arrows.Contains);
            if (!readsArrow) continue;
            branch.AddRange(arrows);
            branch.Sort();
        }
    }

    private static ChaosHotProgram EmptyProgram() => new([new(HotCardOpKind.Nop)], 0, 0, 0, 1);
}
