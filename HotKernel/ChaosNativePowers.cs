using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosNativePowers
{
    // Map the power actually applied by AA. A temporary stat loss, for example, has
    // its own native power, stacking, and removal hooks.
    internal static bool TryCompile(GeneratorOperation op, Func<HotPowerId, ushort>? ensurePower,
        out HotCardEffectOp effect, out short amount)
    {
        effect = default;
        amount = 0;
        if (op.RuntimeSpec is not { SchemaVersion: 1, Condition: null, Trigger: null } spec
            || op.CardTargetSlot != null || op.DerivativeId != null || op.DerivativeEnchantmentId != null
            || op.DerivativeEnchantmentAmount.HasValue || op.OrbSourceId != null || op.OrbOutputId != null
            || op.Parameters.Keys.Any(key => key != "triggerIndex")
            || !ChaosHotCompiler.IsCatalogShape(op) && !ChaosPassiveCatalog.IsKnown(op)
            || ChaosOperationExecutor.RequiresCompositePower(op)) return false;

        var power = op.Template switch
        {
            "F:Aim" => HotPowerId.AimPower,
            "F:Stretch" => HotPowerId.StretchPower,
            "F:TemporaryThorns" => HotPowerId.ChoBarbsPower,
            "F:OnlyCardsThisTurn" => HotPowerId.EncorePower,
            "F:Quietus" => HotPowerId.QuietusPower,
            "F:Honing" => HotPowerId.HoningPower,
            "F:Serrated" => HotPowerId.SerratedArrowsPower,
            "F:ShotVulnerable" => HotPowerId.DislikeYouPower,
            "F:ReplayWahCho" when FoolMelodySubset.Mask(op) == 3 => HotPowerId.KiVersePower,
            "N:TempDex" => HotPowerId.AnticipatePower,
            "N:LoseDex" or "D:GainDexterity" => HotPowerId.DexterityPower,
            "N:TempStrength" or "I:GainTemporaryStrength" => HotPowerId.SetupStrikePower,
            "D:GainStrength" or "NCR:LoseStrength" or "NCR:TargetLoseStrength" or "R:EnemiesLoseStrength" => HotPowerId.StrengthPower,
            "R:ReflectBlockedDamageThisTurn" => HotPowerId.ReflectPower,
            "R:KingsSwordDoubleDamageThisTurn" => HotPowerId.ConquerorPower,
            "R:KingsSwordHitsAllEnemies" => HotPowerId.SeekingEdgePower,
            "D:NextPowerCostsZero" => HotPowerId.FreePowerPower,
            "D:LoseFocus" => HotPowerId.FocusPower,
            "N:KeepBlockNextTurn" => HotPowerId.BlurPower,
            "N:NextTurnBlock" => HotPowerId.BlockNextTurnPower,
            "N:NextTurnDraw" => HotPowerId.DrawCardsNextTurnPower,
            "N:NextTurnEnergy" or "D:NextTurnEnergy" or "NCR:NextTurnEnergy" => HotPowerId.EnergyNextTurnPower,
            "N:RetainHandThisTurn" => HotPowerId.RetainHandPower,
            "N:AllTempStrengthLoss" or "T:TempStrengthLoss" => HotPowerId.ManglePower,
            "I:ReplayNextSkills" => HotPowerId.BurstPower,
            "I:NextSkillCostsZero" => HotPowerId.FreeSkillPower,
            "I:DoubleAttackDamageNextTurn" => HotPowerId.ShadowStepPower,
            "I:DoubleBlockThisTurn" => HotPowerId.ShadowmeldPower,
            "I:PreventDrawThisTurn" => HotPowerId.NoDrawPower,
            "A:rulePoisonExtraTriggers" => HotPowerId.AccelerantPower,
            "A:ruleShivBonusDamage" => HotPowerId.AccuracyPower,
            "A:ruleUnblockedAttackPoison" => HotPowerId.EnvenomPower,
            "A:ruleShivsHitAll" => HotPowerId.FanOfKnivesPower,
            "A:rulePlayedSkillsGainSly" => HotPowerId.MasterPlannerPower,
            "A:ruleShivsRetainAndFirstBonus" => HotPowerId.PhantomBladesPower,
            "A:ProxyAtomic_Buffer" => HotPowerId.BufferPower,
            "A:ProxyAtomic_Calcify" => HotPowerId.CalcifyPower,
            "A:ProxyAtomic_Lethality" => HotPowerId.LethalityPower,
            "A:ProxyAtomic_Parry" => HotPowerId.ParryPower,
            "A:ProxyAtomic_Royalties" => HotPowerId.RoyaltiesPower,
            "A:ProxyAtomic_SwordSage" => HotPowerId.SwordSagePower,
            "I:ProxyAtomic_ForegoneConclusion" => HotPowerId.ForegoneConclusionPower,
            "A:ProxyAtomic_ForbiddenGrimoire" => HotPowerId.ForbiddenGrimoirePower,
            "I:ProxyAtomic_SignalBoost" => HotPowerId.SignalBoostPower,
            "A:VoidFormFirstCardsFree" => HotPowerId.VoidFormPower,
            _ => StructuredPower(spec)
        };
        if (power == HotPowerId.None) return false;
        int value;
        if (op.Template is "N:KeepBlockNextTurn" or "N:RetainHandThisTurn" or "I:NextSkillCostsZero"
            or "I:DoubleAttackDamageNextTurn" or "I:DoubleBlockThisTurn" or "I:PreventDrawThisTurn"
            or "A:ruleShivsHitAll" or "A:rulePlayedSkillsGainSly" or "R:ReflectBlockedDamageThisTurn"
            or "R:KingsSwordDoubleDamageThisTurn" or "R:KingsSwordHitsAllEnemies" or "D:NextPowerCostsZero" or "A:ProxyAtomic_ForbiddenGrimoire"
            or "I:ProxyAtomic_SignalBoost") value = 1;
        else
        {
            string slot = op.Template == "N:NextTurnBlock" ? "block" : op.Template == "N:NextTurnDraw" ? "draw"
                : op.Template is "N:NextTurnEnergy" or "NCR:NextTurnEnergy" or "D:NextTurnEnergy"
                    && spec.Values.Any(v => v.Id == "energy") ? "energy" : "amount";
            var primary = spec.Values.FirstOrDefault(v => v.Id == slot);
            if (primary is not { Source: "fixed" } || (long)primary.BaseValue + primary.Offset is < 0 or > short.MaxValue)
                return false;
            value = primary.BaseValue + primary.Offset;
            if (op.Template.StartsWith("A:ProxyAtomic_", StringComparison.Ordinal) || op.Template is "A:VoidFormFirstCardsFree" or "I:ProxyAtomic_ForegoneConclusion")
                value = Math.Max(1, value);
            if (op.Template is "D:LoseFocus" or "N:LoseDex" or "NCR:LoseStrength" or "NCR:TargetLoseStrength" or "R:EnemiesLoseStrength"
                || spec.Opcode == "apply_power" && spec.Variant is "focus_loss" or "strength_loss" or "dexterity_loss") value = -value;
        }
        var id = ensurePower == null ? (ushort)power : ensurePower(power);
        if (id == 0 || id > short.MaxValue) return false;
        var kind = spec.Target switch
        {
            "selected_enemy" => HotCardOpKind.ApplyPowerTarget,
            _ when op.Template == "R:EnemiesLoseStrength" => HotCardOpKind.ApplyPowerAllEnemies,
            "all_enemies" => HotCardOpKind.ApplyPowerAllEnemies,
            _ => HotCardOpKind.ApplyPowerSelf
        };
        amount = (short)value;
        effect = new(kind, HotCardOpFlags.UseCardMagic, (short)id);
        return true;
    }

    // AA dispatches these elementary powers by RuntimeSpec, including generated projections
    // of the same action inside a condition or delayed trigger.
    private static HotPowerId StructuredPower(OperationRuntimeSpec spec)
    {
        if (spec.Opcode != "apply_power") return HotPowerId.None;
        if (spec.Target == "self")
            return ChaosOperationExecutor.StructuredSelfPowerRoute(spec) switch
            {
                "dexterity_gain" or "dexterity_loss" => HotPowerId.DexterityPower,
                "dexterity_gain_this_turn" => HotPowerId.AnticipatePower,
                "doom" => HotPowerId.DoomPower,
                "focus_loss" => HotPowerId.FocusPower,
                "intangible" => HotPowerId.IntangiblePower,
                "plating" => HotPowerId.PlatingPower,
                "strength" or "strength_loss" => HotPowerId.StrengthPower,
                "strength_this_turn" => HotPowerId.SetupStrikePower,
                "strength_loss_this_turn" => HotPowerId.ManglePower,
                "thorns" => HotPowerId.ThornsPower,
                "vigor" => HotPowerId.VigorPower,
                _ => HotPowerId.None
            };
        if (spec.Target is not ("selected_enemy" or "all_enemies")) return HotPowerId.None;
        return spec.Variant switch
        {
            "vulnerable" => HotPowerId.VulnerablePower,
            "weak" => HotPowerId.WeakPower,
            "strength_gain" or "strength_loss" => HotPowerId.StrengthPower,
            "strength_loss_this_turn" => HotPowerId.ManglePower,
            _ => HotPowerId.None
        };
    }
}
