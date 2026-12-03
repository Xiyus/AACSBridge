using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static partial class ChaosDirect
{
    // The caller has admitted the installed handler and validated the value sources.
    // Structured common powers are bound by ChaosImmediateRoute before reaching these handlers.
    private static ChaosDirectStep? CompileNativePower(GeneratorOperation op, Func<HotPowerId, ushort>? ensurePower)
    {
        var spec = op.RuntimeSpec!;
        if (spec.Trigger != null || ChaosOperationExecutor.RequiresCompositePower(op)) return null;
        var amount = Value(spec, "amount");
        const HotCardOpKind self = HotCardOpKind.ApplyPowerSelf, enemy = HotCardOpKind.ApplyPowerTarget,
            all = HotCardOpKind.ApplyPowerAllEnemies;
        ChaosDirectStep? Apply(HotPowerId power, HotCardOpKind kind = self, string variant = "") =>
            BindPower(kind, power, amount, ensurePower, variant);
        ChaosDirectStep? One(HotPowerId power, HotCardOpKind kind = self) =>
            BindPower(kind, power, new(1), ensurePower, gateOnly: true);
        ChaosDirectStep? AtLeastOne(HotPowerId power) => BindPower(self, power,
            amount.EnergyX || amount.StarX ? amount : new(Math.Max(1, amount.Value)), ensurePower,
            amount.EnergyX || amount.StarX ? "at_least_one" : "");
        ChaosDirectStep? Loss(HotCardOpKind kind, bool gateOnly = false) =>
            BindPower(kind, HotPowerId.StrengthPower, amount.EnergyX || amount.StarX ? amount : new(-amount.Value),
                ensurePower, amount.EnergyX || amount.StarX ? "negative_x" : "", gateOnly);
        return op.Template switch
        {
            "F:Aim" => Apply(HotPowerId.AimPower, variant: "aim"),
            "F:Stretch" => Apply(HotPowerId.StretchPower),
            "F:TemporaryThorns" => Apply(HotPowerId.ChoBarbsPower),
            "F:OnlyCardsThisTurn" => Apply(HotPowerId.EncorePower),
            "F:Quietus" => Apply(HotPowerId.QuietusPower),
            "F:Honing" => Apply(HotPowerId.HoningPower),
            "F:Serrated" => Apply(HotPowerId.SerratedArrowsPower),
            "F:ShotVulnerable" => Apply(HotPowerId.DislikeYouPower, enemy),
            "F:ReplayWahCho" or "F:MelodyReplay" when FoolMelodySubset.Mask(op) == 3 => Apply(HotPowerId.KiVersePower),
            "N:TempDex" => Apply(HotPowerId.AnticipatePower),
            "NCR:TargetLoseStrength" => Loss(enemy),
            "R:EnemiesLoseStrength" => Loss(all),
            "R:ReflectBlockedDamageThisTurn" => One(HotPowerId.ReflectPower),
            "R:KingsSwordDoubleDamageThisTurn" => One(HotPowerId.ConquerorPower, enemy),
            "R:KingsSwordHitsAllEnemies" => One(HotPowerId.SeekingEdgePower),
            "D:NextPowerCostsZero" => One(HotPowerId.FreePowerPower),
            "N:KeepBlockNextTurn" => One(HotPowerId.BlurPower),
            "N:NextTurnDraw" => BindPower(self, HotPowerId.DrawCardsNextTurnPower, Value(spec, "draw"), ensurePower),
            "I:ReplayNextSkills" => Apply(HotPowerId.BurstPower),
            "I:NextSkillCostsZero" => One(HotPowerId.FreeSkillPower),
            "I:DoubleAttackDamageNextTurn" => One(HotPowerId.ShadowStepPower),
            "I:DoubleBlockThisTurn" => One(HotPowerId.ShadowmeldPower),
            "I:PreventDrawThisTurn" => One(HotPowerId.NoDrawPower),
            "A:rulePoisonExtraTriggers" => Apply(HotPowerId.AccelerantPower),
            "A:ruleShivBonusDamage" => Apply(HotPowerId.AccuracyPower),
            "A:ruleUnblockedAttackPoison" => Apply(HotPowerId.EnvenomPower),
            "A:ruleShivsHitAll" => One(HotPowerId.FanOfKnivesPower),
            "A:rulePlayedSkillsGainSly" => One(HotPowerId.MasterPlannerPower),
            "A:ruleShivsRetainAndFirstBonus" => Apply(HotPowerId.PhantomBladesPower),
            "A:ProxyAtomic_Buffer" => AtLeastOne(HotPowerId.BufferPower),
            "A:ProxyAtomic_Calcify" => AtLeastOne(HotPowerId.CalcifyPower),
            "A:ProxyAtomic_Lethality" => AtLeastOne(HotPowerId.LethalityPower),
            "A:ProxyAtomic_Parry" => AtLeastOne(HotPowerId.ParryPower),
            "A:ProxyAtomic_Royalties" => AtLeastOne(HotPowerId.RoyaltiesPower),
            "A:ProxyAtomic_SwordSage" => AtLeastOne(HotPowerId.SwordSagePower),
            "I:ProxyAtomic_ForegoneConclusion" => AtLeastOne(HotPowerId.ForegoneConclusionPower),
            "A:ProxyAtomic_ForbiddenGrimoire" => One(HotPowerId.ForbiddenGrimoirePower),
            "I:ProxyAtomic_SignalBoost" => One(HotPowerId.SignalBoostPower),
            "A:VoidFormFirstCardsFree" => AtLeastOne(HotPowerId.VoidFormPower),
            "T:XWeak" when amount.EnergyX => BindPower(enemy, HotPowerId.WeakPower, amount, ensurePower, gateOnly: true),
            "T:XStrengthLoss" when amount.EnergyX => Loss(enemy, gateOnly: true),
            "NCR:NextVoidCostsZero" => One(HotPowerId.VeilpiercerPower),
            "CL:NoBlockFromCards" => BindPower(self, HotPowerId.NoBlockPower, Value(spec, "duration"), ensurePower),
            "CL:GainNextTurnBlockEqualCurrent" => BindPower(self, HotPowerId.BlockNextTurnPower, default, ensurePower, "current_block"),
            _ => null
        };
    }

    private static ChaosDirectStep? BindPower(HotCardOpKind instruction, HotPowerId power, DirectValue value,
        Func<HotPowerId, ushort>? ensurePower, string variant = "", bool gateOnly = false)
    {
        ushort id = ensurePower?.Invoke(power) ?? (ushort)power;
        return id == 0 || id > short.MaxValue ? null : new(DirectKind.Power, value, Target: PowerTarget(instruction),
            Variant: variant, Native: new(instruction, HotCardOpFlags.UseCardMagic, (short)id), GateOnly: gateOnly);
    }
}
