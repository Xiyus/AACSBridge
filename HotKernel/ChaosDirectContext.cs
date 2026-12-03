using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal partial struct ChaosResolutionCards
{
    internal int Exhausted, ExhaustedNonAttacks, ExhaustedStatuses, Discarded, LastExhaustedAttackDamage;
    internal bool LastDrawIncludedSkill;
    internal Dictionary<string, ushort[]>? Selections;
    internal Dictionary<string, ushort>? Slots;
    internal ushort LastMoved, Iteration;
    internal bool BindIteration, MaterializedSource;
    private List<(ushort Uid, CardType Type, bool Sadness)>? exhaustedCards;
    private List<ushort>? discardedCards;
    private HashSet<ushort>? transformed;
    private Dictionary<int, (int Parent, int Sadness)>? exhaustedByOperation;

    internal void RecordExhaust(CardType type)
    {
        Exhausted++;
        if (type != CardType.Attack) ExhaustedNonAttacks++;
        if (type == CardType.Status) ExhaustedStatuses++;
    }
}
