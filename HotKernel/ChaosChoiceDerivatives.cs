using global::AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Models;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal readonly record struct ChaosFixedCard(HotCustomCardId Card, HotPileKind Destination,
    bool Upgraded, short Ink, bool FillHand, bool ReserveReturn, string? Enchantment = null, bool Ancient = false);

internal static partial class ChaosChoices
{
    private static bool IsFixedProducer(string template) => template is
        "N:CreateShiv" or "N:CreateInkShiv" or "NCR:CreateSoulInHand" or "NCR:AddSweepingGazeToHand" or
        "R:AddDebrisToHand" or "R:FillHandWithDebris" or "F:CreateJoy" or "F:CreateSadness" or
        "D:CreateDazedInDiscard" or "D:CreateVoidInDiscard" or "D:CreateTwoWoundsInDiscard" or
        "D:CreateSlimeInDiscard" or "D:CreateBurnInDiscard" or "NCR:CreateSoulInDraw" or "NCR:CreateSoulInDrawX" or "NCR:CreateSoulInDiscard";

    private static bool IsFixedTransform(string template) => template is "I:Transform" or "D:TransformStatusesToFuel" or
        "F:TransformSadnessToJoy" or "I:ProxyAtomic_Begone" or "I:ProxyAtomic_Charge" or "I:ProxyAtomic_Guards" or "I:ProxyAtomic_Seance";

    internal static bool SupportsUpgradeEffect(GeneratedCard card, CardUpgradeEffect effect)
    {
        if (effect.OperationIndex is not { } i || (uint)i >= card.Operations.Count) return false;
        var op = card.Operations[i];
        return effect.Kind switch
        {
            CardUpgradeKind.SelectAllCards => op.Template == "I:Upgrade",
            CardUpgradeKind.ChooseExhaust => CanChooseExhaust(op),
            CardUpgradeKind.RepeatOperation => op.Template is "D:TriggerDarkPassives" or "D:TriggerLightningPassivesAtTarget",
            CardUpgradeKind.UpgradeReferencedCards => op.Template is "I:PlayExhaustedShivsAtTarget" or "F:TransformHandToTheShot",
            CardUpgradeKind.UpgradeGeneratedCards => ChaosRandomGeneration.IsProducer(op),
            CardUpgradeKind.UpgradeDerivative => (IsFixedProducer(op.Template) || IsFixedTransform(op.Template) || op.Template == "R:PutKingsSwordInHand") && DerivativeSlotCatalog.SupportsUpgrade(op.Template, op.DerivativeId),
            _ => false
        };
    }

    internal static HotCustomCardId DerivativeCardId(string? id) => id switch
        {
            "rock" => HotCustomCardId.GiantRock, "shiv" => HotCustomCardId.Shiv, "fuel" => HotCustomCardId.Fuel,
            "joy" => HotCustomCardId.Joy, "sadness" => HotCustomCardId.Sadness, "dazed" => HotCustomCardId.Dazed,
            "wound" => HotCustomCardId.Wound, "slimed" => HotCustomCardId.Slimed, "burn" => HotCustomCardId.Burn,
            "void" => HotCustomCardId.Void, "soul" => HotCustomCardId.Soul, "gaze" => HotCustomCardId.SweepingGaze,
            "debris" => HotCustomCardId.Debris, "sword" => HotCustomCardId.SovereignBlade,
            "minion_strike" => HotCustomCardId.MinionStrike, "minion_dive" => HotCustomCardId.MinionDiveBomb,
            "minion_sacrifice" => HotCustomCardId.MinionSacrifice, "curse_ascenders_bane" => HotCustomCardId.AscendersBane,
            "curse_bad_luck" => HotCustomCardId.BadLuck, "curse_clumsy" => HotCustomCardId.Clumsy,
            "curse_bell" => HotCustomCardId.CurseOfTheBell, "curse_debt" => HotCustomCardId.Debt,
            "curse_decay" => HotCustomCardId.Decay, "curse_doubt" => HotCustomCardId.Doubt,
            "curse_enthralled" => HotCustomCardId.Enthralled, "curse_folly" => HotCustomCardId.Folly,
            "curse_greed" => HotCustomCardId.Greed, "curse_guilty" => HotCustomCardId.Guilty,
            "curse_injury" => HotCustomCardId.Injury, "curse_normality" => HotCustomCardId.Normality,
            "curse_poor_sleep" => HotCustomCardId.PoorSleep, "curse_regret" => HotCustomCardId.Regret,
            "curse_shame" => HotCustomCardId.Shame, "curse_spore_mind" => HotCustomCardId.SporeMind,
            "curse_writhe" => HotCustomCardId.Writhe, _ => HotCustomCardId.None
        };

    private static bool TryCompileDerivative(GeneratedCard card, bool upgraded, int index, GeneratorOperation op,
        int amount, ChaosFilter filter, out ChaosChoiceStep step)
    {
        step = default;
        if (op.OrbSourceId != null || op.OrbOutputId != null ||
            op.DerivativeId is { } derivative && !DerivativeSlotCatalog.IsKnownId(derivative) ||
            op.DerivativeEnchantmentId is { } enchant && !DerivativeEnchantmentCatalog.IsKnownId(enchant))
            return false;
        var def = DerivativeSlotCatalog.Resolve(op.DerivativeId, op.Template);
        if (def is null) return false;
        var id = DerivativeCardId(def.Id);
        if (id == HotCustomCardId.None) return false;
        bool upgradeToken = upgraded && card.Upgrade?.Effects.Any(e => e.OperationIndex == index &&
            (e.Kind == CardUpgradeKind.UpgradeReferencedCards || e.Kind == CardUpgradeKind.UpgradeDerivative &&
                DerivativeSlotCatalog.SupportsUpgrade(op.Template, op.DerivativeId))) == true;
        if (op.Template == "I:PlayExhaustedShivsAtTarget")
        {
            if (op.DerivativeEnchantmentId != null || op.DerivativeEnchantmentAmount.HasValue) return false;
            step = new(ChaosChoiceEffect.PlayExhausted, Token: new(id, HotPileKind.Exhaust, upgradeToken, 0, false, false));
            return true;
        }
        var enchantment = DerivativeSlotCatalog.ResolveEnchantment(op.DerivativeId, op.DerivativeEnchantmentId, op.Template);
        short ink = 0;
        if (enchantment is not null)
        {
            int stacks = DerivativeEnchantmentCatalog.ResolveAmount(op, enchantment);
            if (!DerivativeEnchantmentCatalog.CanUse(def, enchantment) ||
                !DerivativeEnchantmentCatalog.IsAllowedAmount(enchantment, stacks)) return false;
            ink = checked((short)stacks);
        }
        else if (op.DerivativeEnchantmentAmount.HasValue) return false;
        var fixedCard = new ChaosFixedCard(id, HotPileKind.Hand, upgradeToken, ink, false, false, enchantment?.Id,
            def.Id == "fuel" && ChaosRunDefinitions.AncientFuelActive);
        if (enchantment != null && root != null) root.Derivatives[fixedCard] = op;

        if (op.Template == "R:PutKingsSwordInHand")
        {
            step = new(ChaosChoiceEffect.RecoverToken, Token: fixedCard);
            return true;
        }

        if (IsFixedTransform(op.Template))
        {
            var replacement = fixedCard;
            step = op.Template switch
            {
                "I:Transform" => new(ChaosChoiceEffect.Transform, Pick: ChaosPick.All, Filter: ChaosFilter.Attack, Token: replacement),
                "D:TransformStatusesToFuel" => new(ChaosChoiceEffect.Transform, Pick: ChaosPick.All, Filter: ChaosFilter.Status, Token: replacement),
                "F:TransformSadnessToJoy" => new(ChaosChoiceEffect.Transform, amount, Pick: ChaosPick.Random, Filter: ChaosFilter.Sadness, Token: replacement),
                "I:ProxyAtomic_Begone" => new(ChaosChoiceEffect.Transform, ChaosOperationExecutor.TransformProxySelectionCount(amount), Filter: filter, Token: replacement),
                "I:ProxyAtomic_Guards" => new(ChaosChoiceEffect.Transform, int.MaxValue, Pick: ChaosPick.Optional, Filter: filter, Token: replacement),
                _ => new(ChaosChoiceEffect.Transform, Math.Max(1, amount), HotPileKind.Draw, Token: replacement)
            };
            return true;
        }

        var destination = op.Template switch
        {
            "NCR:CreateSoulInDraw" or "NCR:CreateSoulInDrawX" => HotPileKind.Draw,
            "NCR:CreateSoulInDiscard" or "D:CreateDazedInDiscard" or "D:CreateVoidInDiscard" or
                "D:CreateTwoWoundsInDiscard" or "D:CreateSlimeInDiscard" or "D:CreateBurnInDiscard" => HotPileKind.Discard,
            _ => HotPileKind.Hand
        };
        int count = destination == HotPileKind.Discard && op.Template.StartsWith("D:", StringComparison.Ordinal)
            ? ChaosOperationExecutor.ExecutableDerivativeDiscardCount(op, amount)
            : op.Template is "N:CreateShiv" or "N:CreateInkShiv" or "NCR:CreateSoulInHand" or "NCR:AddSweepingGazeToHand" or "R:AddDebrisToHand"
                ? ChaosOperationExecutor.ExecutableOperationCount(op, amount) : amount;
        step = new(ChaosChoiceEffect.Generate, count, Token: fixedCard with { Destination = destination,
            FillHand = op.Template == "R:FillHandWithDebris", ReserveReturn = card.Operations.Any(o => o.Template == "R:ReturnThisToHand") });
        return true;
    }

    private static void Generate(ChaosChoiceStep step, ref CombatHotState s, ref HotColdSidecar? cold,
        HotRules rules, HotExecScratch scratch, in HotCard source)
    {
        var token = step.Token;
        int handTarget = s.MaxHandSize > 0 ? s.MaxHandSize : 10;
        if (token.FillHand && token.ReserveReturn &&
            (source.LocalKeywordsMask & HotCardKeywordMask.Exhaust) == 0) handTarget--;
        if (token.FillHand ? s.HandCount >= handTarget : step.Count <= 0) return;
        int count = token.FillHand ? 1 : step.Count;
        if (count > HotLimits.MaxCards) throw new HotCapacityExceededException("AA derivative batch exceeds the hot card limit.");
        Span<HotCard> batch = stackalloc HotCard[count];
        do
        {
            // AA prepares every instance in a batch before any generated-card hook can run.
            int handBefore = s.HandCount;
            if (s.TotalCardCount + batch.Length > HotLimits.MaxCards)
                throw new HotCapacityExceededException("AA derivative batch exceeds the hot card limit.");
            for (int i = 0; i < batch.Length; i++)
            {
                batch[i] = CreateDerivative(ref s, rules, token);
            }
            foreach (ref readonly var card in batch)
            {
                if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
                HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in card, token.Destination,
                    token.Destination == HotPileKind.Draw ? -2 : -1);
            }
            if (s.HandCount <= handBefore) return;
        } while (token.FillHand && s.HandCount < handTarget && !scratch.NeedsChoice && !HotCombatEngine.IsOverOrEnding(in s));
    }

    private static ushort TokenDef(HotRules rules, HotCustomCardId card)
    {
        ushort def = rules.GetCardDefId(card);
        if (def == 0 || def >= rules.Cards.Length || rules.Cards[def].CardId != card || !rules.CoverageManifest.IsCardSupported(def))
            throw new HotCapacityExceededException($"AA fixed derivative {card} is missing from the current root.");
        return def;
    }

    private static HotCard CreateDerivative(ref CombatHotState s, HotRules rules, ChaosFixedCard token)
    {
        if (token.Enchantment != null && derivatives.TryGetValue(rules, out var frozen) &&
            frozen.TryGetValue(token with { Destination = HotPileKind.Hand, FillHand = false, ReserveReturn = false }, out var sampled))
        {
            sampled.CardUid = s.NextCardUid++;
            return sampled;
        }
        ushort id = token.Ancient ? AncientFuelId(rules) : TokenDef(rules, token.Card);
        var card = HotCombatEngine.CreateFreshCard(ref s, rules.Cards[id], token.Upgraded);
        if (token.Ink != 0 && token.Enchantment is null or "inky")
        {
            card.EnchId = rules.GetEnchantmentDefId(HotEnchantmentId.Inky);
            if (card.EnchId == 0) throw new HotCapacityExceededException("AA's derivative enchantment is missing from this root.");
            card.EnchAmt = token.Ink;
        }
        else if (token.Enchantment != null) throw new HotCapacityExceededException("AA's enchanted derivative was not sampled in this root.");
        return card;
    }

    private static ushort AncientFuelId(HotRules rules) => rules.CardDefIdByEntry.TryGetValue(ModelDb.GetId(typeof(AncientFuel)).Entry, out var id)
        ? id : throw new HotCapacityExceededException("AA's Ancient Fuel is missing from this root.");

    internal static bool MatchesDerivative(HotCardDef def, HotCustomCardId card) => card switch
    {
        HotCustomCardId.Shiv => def.IsShivTag,
        HotCustomCardId.Fuel => def.CardId == card || def.Entry == ModelDb.GetId(typeof(AncientFuel)).Entry,
        _ => def.CardId == card
    };

    internal static HotCardDef MakeAncientFuelDefinition(HotRootBuilder.BuilderContext ctx, AncientFuel sample, ushort id)
    {
        var canonical = ModelDb.Card<AncientFuel>();
        HotCardEffectOp[] ops = [new(HotCardOpKind.GainEnergy, HotCardOpFlags.FixedOne), new(HotCardOpKind.Draw, HotCardOpFlags.UseCardMagic)];
        var basic = new ChaosHotProgram(ops, 0, 0, 1, 1);
        var upgraded = basic with { Magic = 2 };
        var def = ChaosHotImport.MakeDefinition(id, id, sample.Id.Entry, HotCardDomain.Token, canonical.Type, canonical.Rarity,
            canonical.TargetType, HotRootBuilder.BuilderContext.BuildCanonicalCardTemplate(canonical), basic, upgraded, ctx.EffectOps.Count, null);
        ctx.EffectOps.AddRange(ops);
        return def;
    }

    private static HotCard CloneSource(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, in HotCard source,
        bool materialized, bool scopeClone = false)
    {
        if (materialized)
        {
            // A composite creates and upgrades a fresh AA card, then restores its captured values.
            // CreateClone on that temporary instance cannot inherit the original's combat enchantments or costs.
            var copy = HotCombatEngine.CreateFreshCard(ref s, rules.Cards[source.CardDefId], source.UpgradeLevel > 0);
            copy.Var0Delta = source.Var0Delta;
            copy.Var1Delta = source.Var1Delta;
            copy.CardPrivate = source.CardPrivate;
            if (!scopeClone) copy.Flags |= HotCardFlags.IsClone;
            return copy;
        }
        int live = source.CardUid == 0 ? -1 : HotCombatEngine.FindCardIndexByUidAnyPile(in s, source.CardUid);
        var template = live < 0 ? source : s.Cards[scopeClone ? live : CloneOriginal(in s, rules, live)];
        var clone = HotFoolTarot.CloneCardForTransform(ref s, ref cold, rules, in template);
        if (scopeClone)
        {
            // CombatState.CloneCard preserves the source's clone/dupe identity and forced exhaust.
            const HotCardFlags retained = HotCardFlags.IsClone | HotCardFlags.IsDupe | HotCardFlags.ExhaustOnNextPlay;
            clone.Flags = (clone.Flags & ~retained) | (template.Flags & retained);
            if ((clone.Flags & HotCardFlags.IsDupe) != 0)
                ChaosInstanceGrowth.SetDupeOrigin(rules.Cards[clone.CardDefId],ref clone,DupeSourceUid(rules,in template));
        }
        return clone;
    }

    private static void AddClones(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch,
        in HotCard source, int count, HotPileKind destination, bool freeThisCombat, bool materialized = false)
    {
        if (count == 0) return;
        if (s.TotalCardCount + count > HotLimits.MaxCards) throw new HotCapacityExceededException("AA clone batch exceeds the hot card limit.");
        Span<HotCard> clones = stackalloc HotCard[count];
        for (int i = 0; i < clones.Length; i++)
        {
            clones[i] = CloneSource(ref s, ref cold, rules, in source, materialized);
            if (freeThisCombat) HotCombatEngine.CostSetThisCombat(ref clones[i], ref cold, 0);
        }
        foreach (ref readonly var clone in clones)
        {
            if (scratch.NeedsChoice || HotCombatEngine.IsOverOrEnding(in s)) return;
            HotCombatEngine.AddGeneratedCardInstance(ref s, ref cold, rules, scratch, in clone, destination, -1);
        }
    }
}
