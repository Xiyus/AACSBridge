using AutoAnthony;
using System.Reflection;
using CombatSolver;
using CombatSolver.Engine.Common;
using CombatSolver.Engine.InCombat.Simulation;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.CombatSolver;

/// <summary>Detached saved state. Never mutate a receiver shared by sibling branches.</summary>
internal sealed class ChaosCompositePredictionState : IPredictionStateForkable, IPredictionForkBoundary
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly PropertyInfo? SourceProperty = typeof(ChaosCompositePower).GetProperty("SourceCombatCard", InstanceMembers);
    private static readonly PropertyInfo? GrowthProperty = typeof(ChaosCompositePower).GetProperty("RollingDamageGrowth", InstanceMembers);
    private static readonly PropertyInfo? CardGrowthProperty = typeof(ChaosCardModel).GetProperty("OperationDamageGrowth", InstanceMembers);
    private static readonly MethodInfo? EnsureGrowthMethod = typeof(ChaosCompositePower).GetMethod("EnsureLegacyRollingGrowth", InstanceMembers);
    private static readonly MethodInfo? IncreaseGrowthMethod = typeof(ChaosCompositePower).GetMethod("IncreaseRollingDamage", InstanceMembers);
    public HashSet<int> ActiveTriggers { get; private set; } = [];
    public Dictionary<int, int> Activations { get; private set; } = [];
    public ChaosCompositePower Snapshot { get; private set; }
    /// <summary>创建时捕获的 Player 引用——克隆 Creature 的 Player 属性在模拟分支中可能丢失。</summary>
    public Player? OwnerPlayer { get; }
    public int[] FingerprintValues { get; private set; }
    public long CapturedValuesHash { get; }
    public long DefinitionHash { get; }
    public long ProfileHash { get; }
    public long GrowthHash { get; private set; }
    public long SchemaExtensionHash { get; private set; }
    public CardModel? SourceCombatCard { get; }
    public CardModel? SourceDeckVersion { get; }
    public bool UsesOperationGrowth => FingerprintValues[0] is 6 or 8;

    public ChaosCompositePredictionState(ChaosCompositePower source)
    {
        Snapshot = PredictionUtils.CloneModelForSimulation(source);
        Snapshot.CapturedOperationValues = source.CapturedOperationValues.ToArray();
        OwnerPlayer = source.Owner?.Player;
        SourceCombatCard = GetSourceCard(source);
        SourceDeckVersion = SourceCombatCard?.DeckVersion;
        FingerprintValues = Snapshot.CaptureMultiplayerState();
        if (FingerprintValues.Length < 34 || FingerprintValues[0] is not (5 or 6 or 8))
            throw PredictionUnsupportedException.ForContent("ChaosCompositePower 隐藏状态格式未适配。", typeof(ChaosCompositePower));
        CapturedValuesHash = Hash(string.Join(',', Snapshot.CapturedOperationValues));
        DefinitionHash = Hash(Snapshot.SourceTinkeredDefinitionPayload);
        ProfileHash = Hash(Snapshot.ProfileId);
        Refresh();
    }

    public void Refresh()
    {
        FingerprintValues = Snapshot.CaptureMultiplayerState();
        GrowthHash = UsesOperationGrowth ? Hash(string.Join(',', (int[])GrowthProperty!.GetValue(Snapshot)!)) : 0;
        if (FingerprintValues[0] == 8)
        {
            // The schema 8 root index, per-turn flags and consumed-death indices follow variable-length arrays.
            long hash = 17;
            foreach (var value in FingerprintValues) hash = unchecked(hash * 397 ^ value);
            SchemaExtensionHash = hash;
        }
    }

    internal static CardModel? GetSourceCard(ChaosCompositePower power) => SourceProperty?.GetValue(power) as CardModel;

    internal static void BindSource(ChaosCompositePower power, CardModel card) => SourceProperty?.SetValue(power, card);

    internal static void ApplyGrowth(ChaosCompositePower power, ChaosCardModel card)
    {
        if (GrowthProperty is not null) CardGrowthProperty!.SetValue(card, GrowthProperty.GetValue(power));
    }

    internal PredictedCard? ResolveSource(CombatPredictionSimulator simulator)
    {
        if (SourceCombatCard is null || OwnerPlayer is null) return null;
        var source = simulator.State.GetPlayerCombatState(OwnerPlayer).FindCard(SourceCombatCard);
        return source?.Preview.Owner == OwnerPlayer && !source.Preview.HasBeenRemovedFromState ? source : null;
    }

    internal void PrepareGrowth()
    {
        if (!UsesOperationGrowth) return;
        EnsureGrowthMethod!.Invoke(Snapshot, null);
        Refresh();
    }

    internal void IncreaseGrowth(int index, int amount)
    {
        IncreaseGrowthMethod!.Invoke(Snapshot, [index, amount]);
        Refresh();
    }

    public object Fork(PredictionForkContext context)
    {
        AssertForkable();
        var copy = (ChaosCompositePredictionState)MemberwiseClone();
        copy.Snapshot = PredictionUtils.CloneModelForSimulation(Snapshot);
        copy.Snapshot.CapturedOperationValues = Snapshot.CapturedOperationValues.ToArray();
        copy.FingerprintValues = FingerprintValues.ToArray();
        copy.ActiveTriggers = [];
        copy.Activations = new(Activations);
        return copy;
    }

    public void AssertForkable()
    {
        if (ActiveTriggers.Count > 0) throw new InvalidOperationException("不能在复合 Power 触发收益结算中 Fork。");
    }

    internal static long Hash(string text)
    {
        unchecked
        {
            ulong value = 14695981039346656037;
            foreach (var character in text) value = (value ^ character) * 1099511628211;
            return (long)value;
        }
    }
}
