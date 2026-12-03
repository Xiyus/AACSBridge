using System.Runtime.CompilerServices;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal enum ChaosRandomPool
{
    None, Colorless, Character, Attack, FreeAttack, Power, FreePower, ZeroCost, Ethereal,
    ChooseCharacter, ChooseColorless, ChooseOtherAttack, ShootFree, Tarot
}
internal readonly record struct ChaosRandomBatch(ChaosRandomPool Pool, bool Upgrade);

internal static class ChaosRandomGeneration
{
    private static readonly object Restricted = new();
    private static readonly ConditionalWeakTable<HotCardDef, object> Restrictions = new();
    // The materializer consumes CombatSolver's thread-local pending options immediately
    // after replaying a prompt. Its own per-offer upgrade flag follows the same lifetime.
    [ThreadStatic] private static WeakReference<HotCardDef>? upgradedOffer;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotCombatEngine), nameof(HotCombatEngine.SetPendingGeneratedChoiceOptions)),
            postfix: new HarmonyMethod(typeof(ChaosRandomGeneration), nameof(ClearOffer)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(HotPlanMaterializer), "ShouldUpgradeGeneratedChoiceOptions"),
            postfix: new HarmonyMethod(typeof(ChaosRandomGeneration), nameof(UpgradeOffer)));
    }

    private static void ClearOffer() => upgradedOffer = null;
    private static void UpgradeOffer(HotRules rules, ushort sourceCardDefId, ref bool __result)
    {
        if (sourceCardDefId < rules.Cards.Length && upgradedOffer != null && upgradedOffer.TryGetTarget(out var source) &&
            ReferenceEquals(rules.Cards[sourceCardDefId], source)) __result = true;
    }

    // CardFactory first applies the ordinary combat-generation pool. AA also
    // excludes healing, run generation and other restricted effects on AA cards.
    internal static void Capture(HotCardDef def, GeneratedCard card)
    {
        ChaosChoices.CaptureBaseResult(def, card);
        if (card.Operations.All(op => op.RuntimeSpec is { SchemaVersion: 1 }) &&
            !ChaosOperationExecutor.CanBeRandomlyGeneratedInCombat(card.Operations))
            Restrictions.Add(def, Restricted);
    }

    internal static bool IsStructured(GeneratorOperation op) => op.RuntimeSpec is
        { Opcode: "create_card", Variant: "random_colorless", Target: "generated_card", SourceZone: "colorless_pool", DestinationZone: "hand" } &&
        ChaosPileEffects.UsesStructuredEntry(op);

    private static ChaosRandomPool Source(GeneratorOperation op) => IsStructured(op) ? ChaosRandomPool.Colorless : op.Template switch
    {
        "N:CreateCurrentCharacterCardInHand" or "N:Create" when op.RuntimeSpec?.Variant == "current_character_random" => ChaosRandomPool.Character,
        "CL:AddRandomAttackToHand" => ChaosRandomPool.Attack,
        "I:Create" when op.RuntimeSpec?.Variant == "random_attack_zero_cost_this_turn" => ChaosRandomPool.FreeAttack,
        "D:AddRandomPowerToHand" => ChaosRandomPool.Power,
        "I:ProxyAtomic_WhiteNoise" => ChaosRandomPool.FreePower,
        "CL:AddRandomZeroCostCardsToHand" => ChaosRandomPool.ZeroCost,
        "NCR:AddRandomEtherealCardToHand" => ChaosRandomPool.Ethereal,
        "CL:ProxyAtomic_Discovery" => ChaosRandomPool.ChooseCharacter,
        "I:ProxyAtomic_Quasar" => ChaosRandomPool.ChooseColorless,
        "CL:ProxyAtomic_Splash" => ChaosRandomPool.ChooseOtherAttack,
        "F:RandomShootFree" => ChaosRandomPool.ShootFree,
        "F:RandomTarot" => ChaosRandomPool.Tarot,
        _ => ChaosRandomPool.None
    };

    internal static bool IsProducer(GeneratorOperation op) => Source(op) != ChaosRandomPool.None;
    private static bool IsOffer(ChaosRandomPool pool) => pool is ChaosRandomPool.ChooseCharacter or
        ChaosRandomPool.ChooseColorless or ChaosRandomPool.ChooseOtherAttack;

    internal static int Count(GeneratorOperation op, ChaosRandomPool pool, int amount) => pool switch
    {
        ChaosRandomPool.FreePower => 1,
        ChaosRandomPool.ShootFree or ChaosRandomPool.Tarot => amount,
        _ when IsOffer(pool) => ChaosOperationExecutor.GeneratedCardChoiceCandidateCount(amount),
        _ => ChaosOperationExecutor.ExecutableOperationCount(op, amount)
    };

    internal static bool TryCompile(GeneratedCard card, bool upgraded, int index, GeneratorOperation op, int amount,
        out ChaosChoiceStep step)
    {
        step = default;
        var pool = Source(op);
        var expectedScope = IsOffer(pool) || pool is ChaosRandomPool.FreeAttack or ChaosRandomPool.FreePower
            ? OperationScope.Independent : OperationScope.NonTargeted;
        if (pool == ChaosRandomPool.None || op.Scope != expectedScope || op.RequiresSingleTarget ||
            op.CardTargetSlot != null || op.OrbSourceId != null || op.OrbOutputId != null || op.DerivativeId != null ||
            op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue ||
            op.RuntimeSpec!.Values.Any(v => v.Id == "cost_marker" && v.BaseValue != 0 || v.Id == "picks" && v.BaseValue != 1)) return false;
        bool upgrade = upgraded && card.Upgrade?.Effects.Any(e =>
            e.Kind == CardUpgradeKind.UpgradeGeneratedCards && e.OperationIndex == index) == true;
        step = new(ChaosChoiceEffect.Generate, Count(op, pool, amount), Random: new(pool, upgrade));
        return true;
    }

    internal static void Generate(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, int playOffsetInPlay)
    {
        var source = s.Cards[s.PlayStart + playOffsetInPlay];
        Generate(step, ref s, ref cold, rules, scratch, in source);
    }

    internal static void Generate(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard sourceCard)
    {
        var kind = step.Random.Pool;
        if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
        if (step.Count <= 0)
        {
            if (IsOffer(kind)) HotCombatEngine.SetPendingGeneratedChoiceOptions([]);
            return;
        }
        ushort[] source = kind switch
        {
            ChaosRandomPool.ShootFree => ChaosChoices.ShootPool(rules),
            ChaosRandomPool.Tarot => rules.TarotCardPool,
            ChaosRandomPool.Colorless or ChaosRandomPool.ChooseColorless => rules.CombatColorlessPool,
            ChaosRandomPool.FreeAttack or ChaosRandomPool.Attack => rules.CombatCharacterAttackPool,
            ChaosRandomPool.FreePower or ChaosRandomPool.Power => rules.CombatCharacterPowerPool,
            ChaosRandomPool.ChooseOtherAttack => rules.OtherCharacterCardPool,
            _ => rules.UnlockedCharacterCardPool
        };
        // Opaque definitions may lack a base cost. Other filters use the real pool order,
        // type and rarity even for those definitions, so only the resulting batch needs a guard.
        if (kind == ChaosRandomPool.ZeroCost) ChaosHotImport.GuardPool(source);
        Span<ushort> choices = source.Length <= 256 ? stackalloc ushort[source.Length] : new ushort[source.Length];
        int n = 0;
        var played = rules.Cards[sourceCard.CardDefId];
        foreach (ushort id in source)
        {
            if (id == 0 || id >= rules.Cards.Length)
                throw new HotCapacityExceededException("AA generation pool has an invalid card definition.");
            var def = rules.Cards[id];
            if (Restrictions.TryGetValue(def, out _) ||
                kind == ChaosRandomPool.Colorless && def.CanonicalDefId == played.CanonicalDefId ||
                kind == ChaosRandomPool.ChooseOtherAttack && def.Type != CardType.Attack ||
                kind == ChaosRandomPool.ZeroCost && def.BaseCost != 0 ||
                kind == ChaosRandomPool.Ethereal && def.Rarity is CardRarity.Basic or CardRarity.Ancient) continue;
            choices[n++] = id;
        }
        if (kind is ChaosRandomPool.ShootFree or ChaosRandomPool.Tarot && n == 0) return;
        if (kind == ChaosRandomPool.Tarot)
        {
            for (int i = 0; i < step.Count && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s); i++)
            {
                var def = rules.Cards[choices[HotRng.NextInt(ref s.Rng[(int)HotRngStream.CombatCardSelection], n)]];
                ChaosHotImport.CheckGeneratedDefinition(rules, def);
                var tarot = HotCombatEngine.CreateFreshCard(ref s, def, step.Random.Upgrade);
                HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in tarot, HotPileKind.Hand);
            }
            return;
        }
        bool replacement = kind is ChaosRandomPool.Attack or ChaosRandomPool.ZeroCost or ChaosRandomPool.ShootFree;
        if (replacement && n == 0)
            throw new HotCapacityExceededException("AA cannot create a random card from an empty replacement pool.");
        ref var rng = ref s.Rng[(int)HotRngStream.CombatCardGeneration];
        // Game TakeRandom shuffles the whole ordered list, even when it is empty or a singleton.
        if (!replacement) HotRng.UnstableShuffle(choices[..n], ref rng);
        int count = replacement ? step.Count : Math.Min(step.Count, n);
        if (count > 256 || (IsOffer(kind) ? Math.Min(1, count) : count) + s.TotalCardCount > 256)
            throw new HotCapacityExceededException("AA random generation exceeds the hot card limit.");
        Span<HotCard> generated = stackalloc HotCard[count];
        for (int i = 0; i < generated.Length; i++)
        {
            int selected = replacement ? HotRng.NextInt(ref rng, n) : i;
            var def = rules.Cards[choices[selected]];
            ChaosHotImport.CheckGeneratedDefinition(rules, def);
            ref var fresh = ref generated[i];
            fresh = HotCombatEngine.CreateFreshCard(ref s, def, step.Random.Upgrade);
            if (kind is ChaosRandomPool.FreeAttack or ChaosRandomPool.FreePower or ChaosRandomPool.ShootFree)
                HotPotions.SetCardFreeThisTurn(ref fresh, ref cold);
            if (kind == ChaosRandomPool.Ethereal)
                HotCombatEngine.ApplyCardKeywordOutsideUpgrade(ref fresh, HotCardKeywordMask.Ethereal);
        }
        if (IsOffer(kind))
        {
            var offered = choices[..count];
            HotCombatEngine.SetPendingGeneratedChoiceOptions(offered);
            if (count == 0) return;
            if (!HotCombatEngine.RequestChoice(ref s, scratch, HotChoiceKind.GeneratedCard, played.DefId, 0, 1, out var selection))
            {
                if (step.Random.Upgrade) upgradedOffer = new(played);
                return;
            }
            if (selection.Kind == HotChoiceKind.None) return;
            int picked = offered.IndexOf(selection.CardDefId);
            if (selection.Kind != HotChoiceKind.GeneratedCard || picked < 0)
                throw new HotCapacityExceededException("AA generated-choice replay selected a card outside the offered batch.");
            ref var chosen = ref generated[picked];
            if (kind != ChaosRandomPool.ChooseColorless) HotPotions.SetCardFreeThisTurn(ref chosen, ref cold);
            HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in chosen, HotPileKind.Hand);
            return;
        }
        // CardFactory has created (and AA has upgraded) the entire batch before the first entry hook.
        foreach (ref readonly var fresh in generated)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
            HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in fresh, HotPileKind.Hand);
        }
    }
}
