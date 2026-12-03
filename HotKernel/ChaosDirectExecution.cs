using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.ValueProps;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    internal static void Execute(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        int playOffsetInPlay, int targetEnemySlot, int energySpent, ChaosHotProgram program)
    {
        var source = s.Cards[s.PlayStart + playOffsetInPlay];
        try { Run(ref s, ref cold, rules, scratch, source, s.PlayStart + playOffsetInPlay, targetEnemySlot, energySpent, program, false, true, 0, 0); }
        catch (OverflowException) { throw new HotCapacityExceededException("AA effect exceeded the solver's numeric range"); }
    }

    internal static void ExecuteTriggered(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard savedSource, int target, int eventAmount, ushort eventCardUid, ChaosHotProgram program, bool powered,
        int powerIdentity = 0, int[]? originalIndices = null, int? capturedStarX = null)
    {
        int index = savedSource.CardUid == 0 ? -1 : HotCombatEngine.FindCardIndexByUidAnyPile(in s, savedSource.CardUid);
        var source = savedSource;
        if (index >= 0 && powerIdentity == 0)
        {
            source.Var0Delta = s.Cards[index].Var0Delta;
            source.Var1Delta = s.Cards[index].Var1Delta;
            source.CardPrivate = s.Cards[index].CardPrivate;
            source.Flags |= s.Cards[index].Flags & HotCardFlags.FetchPlayedThisTurn;
        }
        try { Run(ref s, ref cold, rules, scratch, source, index, target, 0, program, true, powered && index >= 0, eventAmount, eventCardUid,
            powerIdentity, originalIndices, capturedStarX); }
        catch (OverflowException) { throw new HotCapacityExceededException("AA triggered effect exceeded the solver's numeric range"); }
    }

    private static void Run(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        HotCard card, int cardIndex, int targetEnemySlot, int energySpent, ChaosHotProgram program,
        bool triggered, bool powered, int eventAmount, ushort eventCardUid, int powerIdentity = 0, int[]? originalIndices = null,
        int? capturedStarX = null)
    {
        var def = rules.Cards[card.CardDefId];
        if (program.Direct is not { } plan)
        {
            if (triggered) throw new InvalidOperationException("Triggered AA programs must preserve per-operation source flags");
            HotCombatEngine.ExecuteBytecodeInternal(ref s, ref cold, rules, scratch, program.Ops,
                in card, def, cardIndex - s.PlayStart, targetEnemySlot, energySpent, 0);
            return;
        }
        originalIndices ??= plan.OriginalIndices;
        int energyX = (card.Flags & HotCardFlags.CostsX) != 0
            ? HotCombatEngine.ResolveCoreEnergyX(rules, energySpent > 0 ? checked((short)energySpent) : card.CapturedEnergy) : 0;
        int starX = (card.Flags & HotCardFlags.HasStarCostX) != 0
            ? HotCombatEngine.ResolveCoreStarX(rules, scratch.LastStarsSpent) : 0;
        if (triggered)
        {
            energyX = Math.Max(0, (int)card.CapturedEnergy);
            starX = Math.Max(0, capturedStarX ?? 0);
        }
        int rawEnergyX = energyX, rawStarX = starX;
        if (!triggered && (uint)cardIndex < s.TotalCardCount && (card.Flags & (HotCardFlags.CostsX | HotCardFlags.HasStarCostX)) != 0)
        {
            ChaosInstanceGrowth.SetPayment(def,ref s.Cards[cardIndex],rawEnergyX,rawStarX);
            card.CardPrivate = s.Cards[cardIndex].CardPrivate;
        }
        if (plan.DoubleXThreshold > 0)
        {
            if (energyX >= plan.DoubleXThreshold) energyX = checked(energyX * 2);
            if (starX >= plan.DoubleXThreshold) starX = checked(starX * 2);
        }
        bool wasImpaled = !triggered && targetEnemySlot >= 0 && HotFoolTarot.IsEnemyImpaledAny(in s, rules, targetEnemySlot);
        int priorHits = (uint)targetEnemySlot < s.EnemyCount ? s.Enemies[targetEnemySlot].PoweredHitsFromPlayer : 0;
        Span<bool> conditions = stackalloc bool[plan.Steps.Length];
        conditions.Clear();
        bool endTurn = false, attackKilled = false, shotArrow = false;
        int repeatIndex = -1, repeatEnd = -1, remaining = 0, lastDamage = 0;
        int stretchStart = triggered ? 0 : HotCombatEngine.GetPowerAmountById(in s, rules, 0, HotPowerId.StretchPower);
        Span<HotPower> debuffs = stackalloc HotPower[plan.CopiesDebuffs ? s.PowerCount : 0];
        if (plan.CopiesDebuffs) debuffs = debuffs[..CaptureDebuffs(in s, rules, targetEnemySlot, debuffs)];
        var resolved = new ChaosResolutionCards { MaterializedSource = powerIdentity > 0 };
        Span<byte> hpLossTargets = stackalloc byte[16];
        ushort[]? iteration = null;
        for (int i = 0; i <= plan.Steps.Length && !scratch.NeedsChoice && (s.Player.Flags & HotCreatureFlags.Alive) != 0; i++)
        {
            if (repeatIndex >= 0 && i > repeatEnd)
            {
                // AA executes every linked child at the repeat marker. On return its outer
                // scan resumes after the marker and executes any intervening independent effects once.
                i = repeatIndex + 1;
                if (--remaining > 0)
                {
                    if (iteration != null) resolved.Iteration = iteration[iteration.Length - remaining];
                }
                else { repeatIndex = -1; resolved.Iteration = 0; resolved.BindIteration = false; }
            }
            if (i == plan.Steps.Length) break;
            var op = plan.Steps[i];
            if (repeatIndex >= 0 && op.Parent != repeatIndex ||
                op.Parent >= 0 && (!conditions[op.Parent] || plan.Steps[op.Parent].Kind == DirectKind.Repeat && op.Parent != repeatIndex)) continue;
            if (op.Kind == DirectKind.Repeat)
            {
                repeatIndex = i;
                repeatEnd = op.Anchor;
                remaining = op.Variant switch
                {
                    "C:forEach" or "C:forEachExhaustedCard" => resolved.Exhausted,
                    "C:forEachExhaustedNonAttack" => resolved.ExhaustedNonAttacks,
                    "D:ForEachExhaustedStatus" => resolved.ExhaustedStatuses,
                    "C:forEachDiscarded" => resolved.Discarded,
                    "F:ForEachMelody" => HotCombatEngine.CountMelodiesPlayedThisTurn(in s),
                    "F:ForEachEnergyX" => op.Amount.Resolve(energyX, starX),
                    "F:ForEachSadnessExhausted" => resolved.SadnessFromLastExhaust(i, op.Parent, in s, rules),
                    _ => Math.Max(0, s.Counters[(int)HotCounterSlot.EnergySpentThisTurn] - Math.Max(0, energySpent))
                        / Math.Max(1, op.Amount.Value)
                };
                conditions[i] = remaining > 0;
                iteration = resolved.IterationCards(op.Variant);
                resolved.Iteration = iteration is { Length: > 0 } ? iteration[0] : (ushort)0;
                resolved.BindIteration = iteration != null && op.Variant != "C:forEachDiscarded";
                continue;
            }
            if (repeatIndex >= 0 && op.Parent == repeatIndex && plan.Steps[repeatIndex].Variant != "D:ForEachEnergySpentThisTurn"
                && HotCombatEngine.IsOverOrEnding(in s)) continue;
            if (op.Kind == DirectKind.Condition)
            {
                conditions[i] = Condition(in s, rules, op, targetEnemySlot, wasImpaled, attackKilled,
                    resolved.LastDrawIncludedSkill, (card.Flags & HotCardFlags.FetchPlayedThisTurn) == 0, shotArrow);
                continue;
            }
            if (op.Kind is DirectKind.Skip or DirectKind.Modifier or DirectKind.Prefix) continue;
            if (op.Kind == DirectKind.Choice && op.Choice.Operation?.CardTargetSlot != null)
            {
                var prompt = ChaosChoices.ResolveAmount(op.Choice, energyX, starX, 1);
                ChaosChoices.BindSelection(prompt, ref s, cold, rules, scratch, card.CardDefId, eventCardUid, ref resolved, out _, out _);
                if (scratch.NeedsChoice) break;
            }
            // The random wrapper is outside AA's switch, even for a random attack that rolls once per hit itself.
            int target = op.RollTarget ? HotCombatEngine.PickRandomLivingEnemySlot(ref s) : targetEnemySlot;
            if (target < 0 && op.RollTarget) target = targetEnemySlot;
            if (card.CardUid != 0)
            {
                cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                if (powerIdentity == 0 && (uint)cardIndex < s.TotalCardCount)
                {
                    card.Var0Delta = s.Cards[cardIndex].Var0Delta;
                    card.Var1Delta = s.Cards[cardIndex].Var1Delta;
                    card.CardPrivate = s.Cards[cardIndex].CardPrivate;
                }
            }
            int amount = op.ReadCurrentEnergy ? s.Energy : op.Amount.Resolve(energyX, starX);
            int hits = op.Hits.Resolve(energyX, starX);
            if (op.Variant == "T:D_EnergyX" && op.Anchor > 0 && hits >= op.Anchor) hits = checked(2 * hits);
            if (op.Variant == "aim" && !op.Amount.EnergyX && !op.Amount.StarX)
                amount = checked(amount + ChaosInstanceGrowth.Aim(def, in card));
            // A composite executes on a newly materialized card while source-mutating effects
            // can still refer to a different, real instance in a combat pile.
            var countedCard = card;
            if (powerIdentity > 0) countedCard.CardUid = 0;
            int multiplier = op.Dependency < 0 ? 1 : DependencyCount(in s, rules, in countedCard, plan.Steps[op.Dependency], target, priorHits, energyX, starX);
            if (multiplier <= 0) continue;
            if (op.Kind == DirectKind.Damage) hits = checked(hits * multiplier);
            else if (!op.GateOnly) amount = checked(amount * multiplier);
            if (op.Variant == "last_damage") amount = lastDamage;
            if (op.Variant == "event_damage") amount = eventAmount;
            if (op.Variant == "refundstretch") amount = stretchStart;
            if (op.Variant == "exhausted_attack_damage") amount = resolved.LastExhaustedAttackDamage;
            switch (op.Kind)
            {
                case DirectKind.ArmTrigger:
                    ChaosTurnRules.ArmNested(ref s,ref cold,rules,scratch,in card,op.Anchor,target,powerIdentity,rawEnergyX,rawStarX);
                    break;
                case DirectKind.Proxy:
                    if (op.Variant is "I:ProxyAtomic_Tempest" or "I:ProxyAtomic_Voltaic")
                    {
                        int channels = op.Variant == "I:ProxyAtomic_Voltaic"
                            ? ChaosChoices.PreviousChannels(in s, (HotOrbId)op.Amount.Resolve(0, 0)) : amount;
                        var channel = op.Choice with { Count = channels };
                        if (triggered) ChaosChoices.ExecuteTriggered(channel, ref s, ref cold, rules, scratch, in card, target, eventCardUid, ref resolved);
                        else ChaosChoices.ExecuteFromSource(channel, ref s, ref cold, rules, scratch, in card, target, ref resolved);
                        break;
                    }
                    ChaosProxyEffects.Execute(op, ref s, ref cold, rules, scratch, energyX, starX, cardIndex - s.PlayStart);
                    break;
                case DirectKind.Choice:
                    var selection = ChaosChoices.ResolveAmount(op.Choice,energyX,starX,multiplier);
                    if (triggered) ChaosChoices.ExecuteTriggered(selection, ref s, ref cold, rules, scratch, in card, target, eventCardUid, ref resolved);
                    else ChaosChoices.ExecuteFromSource(selection, ref s, ref cold, rules, scratch, in card, target, ref resolved);
                    break;
                case DirectKind.Aux:
                    ChaosAuxPowers.Execute(op, ref s, ref cold, rules, scratch, in card, target, amount);
                    break;
                case DirectKind.Native:
                    switch (op.Native.Op)
                    {
                        case HotCardOpKind.GainEnergy: HotCombatEngine.GainEnergy(ref s, rules, amount); break;
                        case HotCardOpKind.GainStars: HotCombatEngine.GainStars(ref s, ref cold, rules, scratch, amount); break;
                        case HotCardOpKind.Draw:
                            if (plan.ReadDraws)
                            {
                                DrawWithTypes(ref s, ref cold, rules, scratch, amount, op.FromHandDraw, out var includedSkill);
                                resolved.LastDrawIncludedSkill = includedSkill != 0;
                            }
                            else HotCombatEngine.DrawCards(ref s, ref cold, rules, scratch, amount, op.FromHandDraw);
                            break;
                        case HotCardOpKind.Heal: HotCombatEngine.HealCreature(ref s, ref cold, rules, scratch, 0, amount); break;
                        case HotCardOpKind.LoseHp:
                            if (amount > 0) HotCombatEngine.DealDamageInternal(ref s, ref cold, rules, scratch, 0, 0, amount,
                                op.DamageProps?.IsPoweredAttack() ?? false, op.DamageProps?.HasFlag(ValueProp.Unblockable) ?? true, cardIndex, card.CardDefId);
                            break;
                        case HotCardOpKind.Forge:
                            if (op.Variant == "R:ForgePerPriorHit")
                            {
                                if ((uint)target >= s.EnemyCount) break;
                                amount = checked(amount * Math.Max(0, s.Enemies[target].PoweredHitsFromPlayer - 1));
                            }
                            HotCombatEngine.Forge(ref s, ref cold, rules, scratch, amount);
                            break;
                        case HotCardOpKind.SummonOsty: HotCombatEngine.SummonOsty(ref s, ref cold, rules, scratch, amount); break;
                        default: throw new InvalidOperationException("Unknown AA native scalar instruction");
                    }
                    break;
                case DirectKind.Damage:
                    if (op.Variant == "CL:DamageEqualCardsPlayedCombat") amount = s.HistoryFinishedPlays;
                    if (op.Variant == "NCR:DoomScaledDamage") amount = TargetPower(in s, rules, target, HotPowerId.DoomPower);
                    int damageIndex = originalIndices == null ? i : originalIndices[i];
                    amount = checked(amount + ChaosInstanceGrowth.Damage(def,in card) + (powerIdentity > 0
                        ? ChaosTurnRules.RollingDamage(in s, rules,powerIdentity,damageIndex)
                        : ChaosInstanceGrowth.Operation(def,in card,damageIndex)));
                    ModifyDamage(in s, rules, in countedCard, plan, i, target, wasImpaled, attackKilled, energyX, starX, priorHits, ref amount, ref hits,
                        resolved.LastDrawIncludedSkill, (card.Flags & HotCardFlags.FetchPlayedThisTurn) == 0, shotArrow);
                    if (HotCombatEngine.IsOverOrEnding(in s)) break;
                    if (op.Target is DirectTarget.Arrow or DirectTarget.LowestArrow)
                    {
                        if (op.Target == DirectTarget.LowestArrow) target = LowestLiving(in s);
                        if (TargetSlot(in s, target) != null)
                            shotArrow = Shoot(ref s, ref cold, rules, scratch, in card, cardIndex, target, amount, hits,
                                plan, energyX, starX, ref attackKilled, ref lastDamage);
                    }
                    else if (hits > 0)
                    {
                        // The original proxy and rolling handlers issue their commands without
                        // assigning the results to LastDamageDealt or LastAttackKilled.
                        bool recordsResult = op.Variant is not ("N:ProxyDamage_Atomic_StarX_Stardust" or
                            "T:ProxyDamage_Atomic_EnergyX_Eradicate" or "T:ProxyDamage_Atomic_Poke" or "CL:RollingAllDamage");
                        int dealt = lastDamage;
                        bool killed = attackKilled;
                        Damage(ref s, ref cold, rules, scratch, in card, cardIndex, op.Target, target, amount, hits, plan,
                            op.Variant == "CL:RollingAllDamage" || triggered && !powered && recordsResult && op.Variant != "NCR:DoomScaledDamage",
                            ref killed, ref dealt);
                        if (recordsResult) { attackKilled = killed; lastDamage = dealt; }
                    }
                    break;
                case DirectKind.DamageOtherEnemies:
                    if (lastDamage > 0 || op.Variant == "unpowered_splash")
                        DamageOtherEnemies(ref s, ref cold, rules, scratch, in card, cardIndex, target, lastDamage, op.Variant == "unpowered_splash");
                    break;
                case DirectKind.Block:
                    if (op.Variant == "N:BlockEqualAllPoison")
                        amount = (int)HotCombatEngine.EvaluateCalcVarMultiplier(in s, rules, in card, def,
                            HotCalcVarKind.Mirage, target);
                    else if (op.Variant == "NCR:BlockTripleOstyMaxHp")
                    {
                        if ((s.CombatFlags & HotCombatFlags.HasOsty) == 0 || amount <= 0) break;
                        amount = checked(amount * s.Osty.MaxHp);
                    }
                    else if (op.Variant != "last_damage")
                    {
                        amount = checked(amount + ChaosInstanceGrowth.Block(def,in card));
                        foreach (var modifier in plan.Steps)
                            if (modifier.Kind == DirectKind.Modifier && modifier.Variant == "strength_scaled")
                            {
                                int repeats = modifier.Dependency < 0 ? 1 : DependencyCount(in s, rules, in countedCard,
                                    plan.Steps[modifier.Dependency], target,
                                    priorHits, energyX, starX);
                                amount = checked(amount + Math.Max(0, HotCombatEngine.GetPowerAmountById(in s, rules, 0,
                                    HotPowerId.StrengthPower)) / Math.Max(1, modifier.Hits.Resolve(energyX,starX)) *
                                    modifier.Amount.Resolve(energyX,starX) * repeats);
                            }
                    }
                    bool unpowered = op.UnpoweredBlock ?? (plan.Power || triggered);
                    HotCombatEngine.GainBlockInternal(ref s, ref cold, rules, scratch, 0, amount, !unpowered,
                        triggered ? -1 : cardIndex, triggered ? (ushort)0 : card.CardDefId, isUnpowered: unpowered);
                    break;
                case DirectKind.Power:
                    if (op.Variant == "apply_doom")
                    {
                        int bonus = Array.FindIndex(plan.Steps, s => s.Variant == "doom_per_threshold");
                        if (bonus > 0 && plan.Steps[bonus - 1].Variant == "NCR:ForEachDoomThreshold")
                            amount += checked(TargetPower(in s, rules, target, HotPowerId.DoomPower) /
                                Math.Max(1, plan.Steps[bonus - 1].Amount.Resolve(energyX,starX)) * plan.Steps[bonus].Amount.Resolve(energyX,starX));
                    }
                    ApplyPower(ref s, ref cold, rules, scratch, op, target, amount, hits);
                    break;
                case DirectKind.CopyDebuffs:
                    SpreadDebuffs(ref s, ref cold, rules, scratch, target, debuffs);
                    break;
                case DirectKind.GainGold:
                    if (amount <= 0 || rules.HasRelic(HotRelicId.Ectoplasm)) break;
                    if (rules.HasRelic(HotRelicId.BowlerHat)) amount = checked((int)(amount * 1.25m));
                    s.Gold = checked(s.Gold + amount);
                    s.Growth[0]++;
                    s.LongTermResourceValue += amount;
                    if (rules.HasRelic(HotRelicId.DragonFruit)) HotCombatEngine.GainMaxHp(ref s, ref cold, rules, scratch, 0, 1);
                    break;
                case DirectKind.KillOsty:
                    if (HotRegentNecro.IsOstyAlive(in s))
                        HotCombatEngine.KillCreature(ref s, ref cold, rules, scratch, 1, false, card.CardDefId, card.CardUid);
                    break;
                case DirectKind.Dislodge:
                    if (HotCombatEngine.IsValidEnemyTarget(in s, target))
                        HotFoolTarot.DislodgeAllArrowsFromEnemy(ref s, ref cold, rules, scratch, target, card.CardDefId, card.UpgradeLevel);
                    break;
                case DirectKind.KillDoomed:
                case DirectKind.TriggerPoison:
                    ResolveEnemies(ref s, ref cold, rules, scratch, op.Kind, in card);
                    break;
                case DirectKind.LoseTargetHp:
                    if (op.Target == DirectTarget.All)
                    {
                        if (amount <= 0) break;
                        int living = HotCombatEngine.SnapshotLivingEnemies(in s, hpLossTargets);
                        foreach (var enemy in hpLossTargets[..living])
                        {
                            if (scratch.NeedsChoice) break;
                            cardIndex = HotCombatEngine.RefreshCardIdxByUid(in s, cardIndex, card.CardUid);
                            HotCombatEngine.DealDamageInternal(ref s, ref cold, rules, scratch, 0, (byte)(3 + enemy),
                                amount, op.DamageProps?.IsPoweredAttack() ?? false, op.DamageProps?.HasFlag(ValueProp.Unblockable) ?? true, cardIndex, card.CardDefId);
                        }
                    }
                    else if (TargetSlot(in s, target) is byte hpSlot)
                        HotCombatEngine.DealDamageInternal(ref s, ref cold, rules, scratch, 0, hpSlot, amount, op.DamageProps?.IsPoweredAttack() ?? false, op.DamageProps?.HasFlag(ValueProp.Unblockable) ?? true, cardIndex, card.CardDefId);
                    break;
                case DirectKind.RemoveBlockAndArtifact:
                    if (TargetSlot(in s,target) is byte slot)
                    {
                        ref var creature = ref HotCombatEngine.GetCreatureRef(ref s,slot);
                        bool hadBlock = creature.Block > 0;
                        creature.Block = 0;
                        if (hadBlock && (s.ActiveHookMask & (ulong)HotHookMask.AfterBlockBroken) != 0)
                        {
                            var args = new HotHookArgs { ActorSlot = 0, TargetSlot = slot };
                            HotCombatEngine.DispatchHooks(ref s, ref cold, rules, scratch, HotHookMask.AfterBlockBroken, ref args);
                            if (scratch.NeedsChoice) break;
                        }
                        ushort artifact = rules.ArtifactPowerDefId != 0 ? rules.ArtifactPowerDefId : rules.GetPowerDefId(HotPowerId.ArtifactPower);
                        if (artifact != 0 && HotCombatEngine.GetPowerAmount(in s, slot, artifact) > 0)
                            HotCombatEngine.SetPowerAmount(ref s, rules, slot, artifact, 0);
                    }
                    break;
                case DirectKind.HealOsty:
                    if ((s.CombatFlags & HotCombatFlags.HasOsty) != 0)
                        HotCombatEngine.HealCreature(ref s, ref cold, rules, scratch, 1, amount);
                    break;
                case DirectKind.SummonX:
                    for (int summon = 0; summon < hits && !scratch.NeedsChoice; summon++)
                        HotCombatEngine.SummonOsty(ref s, ref cold, rules, scratch, amount);
                    break;
                case DirectKind.GainMaxHp: HotCombatEngine.GainMaxHp(ref s, ref cold, rules, scratch, 0, amount); break;
                case DirectKind.ChangeOwnCost:
                    if ((uint)cardIndex >= s.TotalCardCount) break;
                    if (op.Variant == "D:SetThisCardCostZero")
                        HotCombatEngine.CostSetThisCombat(ref s.Cards[cardIndex], ref cold, 0);
                    else
                        HotCombatEngine.CostAddThisCombat(ref s.Cards[cardIndex], ref cold, checked((short)
                            (op.Variant == "D:IncreaseThisCardCost" ? Math.Max(1, amount) : -amount)));
                    break;
                case DirectKind.GrowClaws:
                    for (int claw = 0; claw < s.TotalCardCount; claw++)
                    {
                        ref var candidate = ref s.Cards[claw];
                        if (ChaosInstanceGrowth.IsClaw(rules.Cards[candidate.CardDefId]) ||
                            powerIdentity == 0 && card.CardUid != 0 && candidate.CardUid == card.CardUid)
                            ChaosInstanceGrowth.AddScalar(rules.Cards[candidate.CardDefId],ref candidate,false,amount);
                    }
                    break;
                case DirectKind.RollingGrowth:
                    int anchor = originalIndices == null ? op.Anchor : originalIndices[op.Anchor];
                    if (powerIdentity > 0) ChaosTurnRules.AddRollingDamage(ref s,rules,powerIdentity,anchor,amount);
                    else if ((uint)cardIndex < s.TotalCardCount) ChaosInstanceGrowth.Add(def,ref s.Cards[cardIndex],anchor,amount);
                    break;
                case DirectKind.GrowDamage:
                case DirectKind.GrowBlock:
                    bool temporary = powerIdentity > 0 && (op.Kind == DirectKind.GrowBlock || op.Variant == "NCR:IncreaseThisCardDamageRun");
                    if (temporary)
                    {
                        ChaosInstanceGrowth.AddScalar(def,ref card,op.Kind == DirectKind.GrowBlock,amount);
                    }
                    if ((uint)cardIndex >= s.TotalCardCount) break;
                    ref var growing = ref s.Cards[cardIndex];
                    if (op.Variant == "F:IncreaseAimRun") ChaosInstanceGrowth.Add(def,ref growing,-1,amount);
                    else if (!temporary) ChaosInstanceGrowth.AddScalar(def,ref growing,op.Kind == DirectKind.GrowBlock,amount);
                    if ((growing.Flags & HotCardFlags.HasDeckVersion) != 0 && amount > 0 &&
                        (op.Kind == DirectKind.GrowBlock || op.Variant is "NCR:IncreaseThisCardDamageRun" or "F:IncreaseAimRun"))
                    {
                        s.Growth[5]++;
                        s.LongTermResourceValue += amount;
                    }
                    break;
                case DirectKind.ArrowSlots:
                    if (amount > 32 - s.ArrowCount) throw new HotCapacityExceededException("AA arrow slots exceed the hot capacity");
                    HotFoolTarot.GainArrow(ref s, amount);
                    break;
                case DirectKind.EndTurn: endTurn = true; break;
            }
        }
        if (endTurn && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s)) HotCombatEngine.RequestPlayerTurnEnd();
    }

    private static void ApplyPower(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        ChaosDirectStep op, int target, int amount, int hits)
    {
        ushort id = (ushort)op.Native.Arg0;
        if (op.Variant == "negative_x") amount = -amount;
        if (op.Variant == "double_hang")
        {
            int hang = TargetPower(in s,rules,target,HotPowerId.HangPower);
            amount = Math.Min(Math.Max(2,hang),999999999 - hang);
            if (amount <= 0) return;
        }
        if (op.Variant is "last_damage" or "event_damage" && amount <= 0) return;
        if (op.Variant == "current_block") amount = s.Player.Block;
        if (op.Variant is "target_vulnerable" or "vulnerable_double")
        {
            if (TargetSlot(in s,target) == null) return;
            amount = checked(amount * TargetPower(in s, rules, target, HotPowerId.VulnerablePower));
            if (op.Variant == "vulnerable_double" && amount <= 0) return;
        }
        if (op.Target == DirectTarget.Random)
        {
            for (int i = 0; i < hits && !scratch.NeedsChoice; i++)
            {
                int enemy = HotCombatEngine.PickRandomLivingEnemySlot(ref s);
                if (enemy >= 0) HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, (byte)(3 + enemy), 0, id, amount, true);
            }
        }
        else if (op.Target == DirectTarget.All)
        {
            Span<byte> enemies = stackalloc byte[16];
            int count = HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
            for (int i = 0; i < count && !scratch.NeedsChoice; i++)
                if (HotCombatEngine.IsValidEnemyTarget(in s, enemies[i]))
                    HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, (byte)(3 + enemies[i]), 0, id, amount, true);
        }
        else if (op.Target == DirectTarget.Self)
        {
            int applied = HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, 0, 0, id, amount, true);
            if (applied > 0 && rules.Powers[id].PowerId == HotPowerId.RoyaltiesPower)
            {
                s.Growth[3]++;
                s.LongTermResourceValue += applied;
            }
        }
        else if (TargetSlot(in s,target) is byte slot)
            HotCombatEngine.ApplyPower(ref s, ref cold, rules, scratch, slot, 0, id, amount, true);
    }

    private static int TargetPower(in CombatHotState s, HotRules rules, int target, HotPowerId id) =>
        TargetSlot(in s,target) is byte slot ? HotCombatEngine.GetPowerAmountById(in s, rules, slot, id) : 0;

    private static byte? TargetSlot(in CombatHotState s, int target)
        => target is >= -4 and <= -2 ? (byte)(-target-2) : HotCombatEngine.IsValidEnemyTarget(in s,target) ? (byte)(target + 3) : null;

    private static bool Condition(in CombatHotState s, HotRules rules, ChaosDirectStep op, int target, bool wasImpaled, bool attackKilled,
        bool drewSkill = false, bool firstPlay = true, bool shotArrow = false)
        => op.Variant switch
        {
            "fatal" => attackKilled,
            "this_card_shot_arrow" => shotArrow,
            "last_drawn_card_is_skill" => drewSkill,
            "first_play_of_this_card_this_turn" => firstPlay,
            "target_has_vulnerable" => TargetPower(in s, rules, target, HotPowerId.VulnerablePower) > 0,
            "target_has_poison" => TargetPower(in s, rules, target, HotPowerId.PoisonPower) > 0,
            "draw_pile_empty" => s.DrawCount == 0,
            "exhaust_pile_minimum" => s.ExhaustCount >= op.Amount.Value,
            "hand_empty" => s.HandCount == 0,
            "no_attacks_in_hand" => CountCards(in s, rules, s.HandCount, CardType.Attack) == 0,
            "cards_played_this_turn_below" => s.Counters[ChaosDirectHistory.CardsPlayed] < op.Amount.Value,
            "card_exhausted_this_turn" => s.Counters[(int)HotCounterSlot.CardsExhaustedThisTurn] > 0,
            "owner_lost_hp_this_turn" => s.Counters[(int)HotCounterSlot.HasLostHpThisTurn] > 0,
            "doom_applied_this_turn" => s.Counters[(int)HotCounterSlot.WasDoomAppliedThisTurn] > 0,
            "osty_attacked_this_turn" => s.Counters[(int)HotCounterSlot.OstyAttacksThisTurn] > 0,
            "osty_alive" => HotRegentNecro.IsOstyAlive(in s),
            "enemy_intends_attack" => target >= 0 && HotCombatEngine.IsEnemyIntendingToAttack(in s, rules, target),
            "arrow_available" => HotFoolTarot.CountAvailableArrows(in s) > 0,
            "target_own_arrow" => target >= 0 && HotFoolTarot.IsEnemyImpaledByPlayer(in s, rules, target),
            "target_impaled" => wasImpaled || target >= 0 && HotFoolTarot.IsEnemyImpaledAny(in s, rules, target),
            "melody_subset" => (op.Amount.Value & 1) != 0 && s.Fool.MelodyStarted[0] > 0 ||
                (op.Amount.Value & 2) != 0 && s.Fool.MelodyStarted[1] > 0 || (op.Amount.Value & 4) != 0 && s.Fool.MelodyStarted[2] > 0,
            _ => throw new InvalidOperationException("Unknown AA immediate condition")
        };

    private static int CountCards(in CombatHotState s, HotRules rules, int count, CardType type)
    {
        int matches = 0;
        for (int i = 0; i < count; i++)
            if (rules.Cards[s.Cards[i].CardDefId].Type == type) matches++;
        return matches;
    }

    private static int DependencyCount(in CombatHotState s, HotRules rules, in HotCard card, ChaosDirectStep prefix,
        int target, int priorHits, int energyX, int starX)
    {
        switch (prefix.Variant)
        {
            case "CL:ForEachGoldThreshold": return Math.Max(0, s.Gold) / Math.Max(1, prefix.Amount.Resolve(energyX,starX));
            case "CL:ForEachCardPlayedCombat": return s.HistoryFinishedPlays;
            case "CL:ForEachDrawPileCard": return s.DrawCount;
            case "D:ForEachOrb": return s.OrbCount;
            case "D:ForEachUniqueOrb": return HotCombatEngine.CountDistinctOrbTypes(in s);
            case "D:IfHasFrost":
                for (int i = 0; i < s.OrbCount; i++)
                    if (rules.Orbs[s.Orbs[i].OrbTypeId].OrbId == (HotOrbId)prefix.Amount.Value) return 1;
                return 0;
            case "R:IfCardsPlayedAtLeastThisTurn":
                return s.Counters[ChaosDirectHistory.CardsPlayed] >= prefix.Amount.Resolve(energyX,starX) ? 1 : 0;
            case "NCR:ForEachOstyAttackThisTurn": return s.Counters[ChaosDirectHistory.OstyPlays];
            case "NCR:ForEachExhaustedSoul":
                int souls = 0;
                for (int i = s.ExhaustStart; i < s.PlayStart; i++)
                    if (ChaosChoices.MatchesDerivative(rules.Cards[s.Cards[i].CardDefId],(HotCustomCardId)prefix.Amount.Value)) souls++;
                return souls;
            case "D:ForEachEnemy":
                Span<byte> enemies = stackalloc byte[16];
                return HotCombatEngine.SnapshotLivingEnemies(in s, enemies);
            case "NCR:ForEachDoomThreshold":
                return TargetPower(in s, rules, target, HotPowerId.DoomPower) / Math.Max(1, prefix.Amount.Resolve(energyX,starX));
            case "NCR:ForEachCardDrawnThisTurn": return s.Counters[(int)HotCounterSlot.NonHandDrawsThisTurn];
            case "NCR:ForEachEtherealPlayedCombat": return s.HistoryEtherealPlays;
            case "NCR:ForEachOstyAttackCard": return HotRegentNecro.CountOtherOstyAttackCards(in s, rules, card.CardUid);
            case "R:ForEachPriorAttackHitOnTarget": return priorHits;
            case "R:IfEnergyXAtLeast": return 1; // The paired marker changes the selected damage instruction's hit count.
            case "R:ForEachGeneratedCardCombat": return s.HistoryCardsGenerated;
            case "R:ForEachSkillPlayedThisTurn": return s.Counters[ChaosDirectHistory.SkillsPlayed];
            case "R:ForEachStarGainedThisTurn": return s.Counters[(int)HotCounterSlot.StarsGainedThisTurn];
            case "R:ForEachStarCostCard":
                int count = 0;
                for (int i = 0; i < s.TotalCardCount; i++)
                    if (rules.Cards[s.Cards[i].CardDefId].BaseStarCost >= 0 ||
                        (s.Cards[i].Flags & HotCardFlags.HasStarCostX) != 0) count++;
                return count;
            default: throw new InvalidOperationException("Unknown AA count prefix");
        }
    }

    private static void ModifyDamage(in CombatHotState s, HotRules rules, in HotCard card, ChaosDirectPlan plan, int damageIndex, int target,
        bool wasImpaled, bool attackKilled, int energyX, int starX, int priorHits, ref int amount, ref int hits, bool drewSkill = false, bool firstPlay = true, bool shotArrow = false)
    {
        int extraHits = 0;
        int? dynamicHits = null;
        foreach (var m in plan.Steps)
        {
            if (m.Kind != DirectKind.Modifier ||
                m.Parent >= 0 && plan.Steps[m.Parent].Kind == DirectKind.Condition &&
                    !Condition(in s, rules, plan.Steps[m.Parent], target, wasImpaled, attackKilled, drewSkill, firstPlay, shotArrow)) continue;
            int value = m.Amount.Resolve(energyX, starX);
            int multiplier = m.Dependency < 0 ? 1 : DependencyCount(in s, rules, in card, plan.Steps[m.Dependency], target, priorHits, energyX, starX);
            int scaled = checked(value * multiplier);
            checked
            {
                switch (m.Variant)
                {
                    case "current_block": if (m.Anchor == damageIndex) amount = s.Player.Block; break;
                    case "strike_count_scaled":
                        for (int i = 0; i < s.TotalCardCount; i++) if (rules.Cards[s.Cards[i].CardDefId].IsStrikeTag) amount += scaled;
                        break;
                    case "vulnerable_scaled": amount += scaled * TargetPower(in s, rules, target, HotPowerId.VulnerablePower); break;
                    case "exhaust_pile_scaled" or "m_damageperexhaustcard": amount += scaled * s.ExhaustCount; break;
                    case "m_damageminuspercardinhand":
                        int others = s.HandCount - (card.CardUid != 0 && HotCombatEngine.FindCardIndexByUid(in s, HotPileKind.Hand, card.CardUid) >= 0 ? 1 : 0);
                        amount = Math.Max(0, amount - value * others);
                        break;
                    case "m_damagepercarddrawncombat": amount += scaled * s.HistoryCardsDrawn; break;
                    case "m_damageperdiscardthisturn": amount += scaled * s.Counters[(int)HotCounterSlot.CardsDiscardedThisTurn]; break;
                    case "ncr_damagepercarddrawnthisturn": amount += value * (m.Dependency < 0 ? s.Counters[(int)HotCounterSlot.NonHandDrawsThisTurn] : multiplier); break;
                    case "r_bonuspergeneratedcardthiscombat": amount += value * (m.Dependency < 0 ? s.HistoryCardsGenerated : multiplier); break;
                    case "r_bonusperstarcostcardinhand" or "ncr_damageperostyattackcard": amount += scaled; break;
                    case "ncr_damageperexhaustedsoul": amount += scaled; break;
                    case "ncr_repeatperostyattackthisturn": extraHits += m.Dependency < 0 ? s.Counters[ChaosDirectHistory.OstyPlays] : multiplier; break;
                    case "cl_bonusperuniquedebuff":
                        if (TargetSlot(in s,target) is byte debuffTarget)
                            for (int i = 0; i < s.PowerCount; i++)
                            {
                                var power = s.Powers[i];
                                var definition = rules.Powers[power.PowerDefId];
                                if (power.OwnerSlot == debuffTarget && definition.Type == MegaCrit.Sts2.Core.Entities.Powers.PowerType.Debuff &&
                                    !HotCombatEngine.TryGetTemporaryStatInfo(definition.PowerId, out _, out _)) amount += scaled;
                            }
                        break;
                    case "ncr_ostymaxhpbonusdamage": if ((s.CombatFlags & HotCombatFlags.HasOsty) != 0) amount += s.Osty.MaxHp; break;
                    case "ncr_ostycurrenthpbonusdamage": if ((s.CombatFlags & HotCombatFlags.HasOsty) != 0) amount += s.Osty.CurrentHp; break;
                    case "damagepersadnesscreated": amount += scaled * s.Counters[(int)HotCounterSlot.SadnessGeneratedBefore]; break;
                    case "damageperchokicard" or "damagepermelodycard":
                        for (int i = 0; i < s.TotalCardCount; i++) if ((rules.Cards[s.Cards[i].CardDefId].MelodyTagMask & m.Hits.Value) != 0) amount += scaled;
                        break;
                    case "doubleagainstimpaled": if (target >= 0 && HotFoolTarot.IsEnemyImpaledAny(in s, rules, target)) amount *= 2; break;
                    case "flat_extra": extraHits += Math.Max(1, value) * multiplier; break;
                    case "hp_loss_scaled": extraHits += scaled * s.HistoryUnblockedHitsReceived; break;
                    case "extrahitspermelody": extraHits += scaled * HotCombatEngine.CountMelodiesPlayedThisTurn(in s); break;
                    case "m_repeatperattackthisturn": dynamicHits = (dynamicHits ?? 0) + multiplier * s.Counters[ChaosDirectHistory.AttacksPlayed]; break;
                    case "r_repeatperskillplayedthisturn": dynamicHits = (dynamicHits ?? 0) + (m.Dependency < 0 ? s.Counters[ChaosDirectHistory.SkillsPlayed] : multiplier); break;
                    case "r_repeatperstargainedthisturn": dynamicHits = (dynamicHits ?? 0) + (m.Dependency < 0 ? s.Counters[(int)HotCounterSlot.StarsGainedThisTurn] : multiplier); break;
                    case "m_repeatperskillinhand": dynamicHits = (dynamicHits ?? 0) + multiplier * CountCards(in s, rules, s.HandCount, CardType.Skill); break;
                    case "d_repeatperorb": dynamicHits = (dynamicHits ?? 0) + (m.Dependency < 0 ? s.OrbCount : multiplier); break;
                    case "ncr_repeatpervoidplayedcombat": dynamicHits = (dynamicHits ?? 0) + (m.Dependency < 0 ? s.HistoryEtherealPlays : multiplier); break;
                }
            }
        }
        hits = checked((dynamicHits ?? hits) + extraHits);
    }
}
