using ChaosCardGenerator;
using CombatSolver.HotKernel;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosNativeBytecode
{
    // This is an encoding pass on a validated program. Targets, amounts and native
    // power IDs have already been bound by the same compiler used for complex cards.
    internal static ChaosHotProgram Lower(GeneratedCard card, ChaosHotProgram program)
    {
        if (program.Direct is not { } plan || card.Cost == -1 || card.HasStarCostX ||
            plan.TrackDamage || plan.TrackKills || plan.ReadDraws || plan.DoubleXThreshold != 0) return program;
        var steps = plan.Steps;
        var encoded = new HotCardEffectOp[steps.Length];
        bool hasPower = steps.Any(s => s.Kind == DirectKind.Power);
        short? damage = null, block = null, magic = null;
        int hits = 1, extraHits = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (step.Parent >= 0 || step.Dependency >= 0 || step.RollTarget || step.GateOnly ||
                step.Amount.EnergyX || step.Amount.StarX || step.Hits.EnergyX || step.Hits.StarX ||
                step.Amount.Value is < 0 or > short.MaxValue) return program;
            short amount = (short)step.Amount.Value;
            if (step.Kind == DirectKind.Modifier && step.Variant == "flat_extra")
            {
                extraHits += Math.Max(1, (int)amount);
                continue;
            }
            if (!step.NativeScalar) return program;
            var kind = step.Native.Op;
            switch (step.Kind)
            {
                case DirectKind.Damage when !plan.Power && damage == null && step.Hits.Value is >= 1 and <= byte.MaxValue &&
                    step.Target is DirectTarget.Selected or DirectTarget.All:
                    damage = amount;
                    hits = step.Hits.Value;
                    encoded[i] = new(kind, HotCardOpFlags.UseCardDamage | HotCardOpFlags.UseCardHits);
                    break;
                case DirectKind.Block when !plan.Power && block == null:
                    block = amount;
                    encoded[i] = new(kind, HotCardOpFlags.UseCardBlock);
                    break;
                case DirectKind.Power when (step.Variant is "" or "apply_doom") && (magic == null || magic == amount):
                    magic = amount;
                    encoded[i] = new(kind, HotCardOpFlags.UseCardMagic, step.Native.Arg0);
                    break;
                case DirectKind.Native when step.Variant.Length == 0:
                    if (!hasPower && magic == null)
                    {
                        magic = amount;
                        encoded[i] = new(kind, HotCardOpFlags.UseCardMagic);
                    }
                    else encoded[i] = new(kind, HotCardOpFlags.LiteralAmount, amount);
                    break;
                default:
                    return program;
            }
        }
        if (extraHits != 0 && (damage == null || hits + extraHits > byte.MaxValue)) return program;
        return program with { Ops = encoded, Damage = damage ?? 0, Block = block ?? 0, Magic = magic ?? 0,
            Hits = (byte)(hits + extraHits), Direct = null, NativeSource = plan };
    }
}
