using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;

internal static class FoolEventChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var harmony = new Harmony("AACS.Tests.FoolEvents");
        try
        {
            HotPatchScope.Run(harmony, () => ChaosTurnRules.Install(harmony));
            var rules = ChoiceChecks.Rules();
            foreach (var property in typeof(HotRules).GetProperties().Where(p => p.PropertyType.IsArray && p.GetValue(rules) == null))
                property.SetValue(rules, Array.CreateInstance(property.PropertyType.GetElementType()!, 0));
            var ctx = new HotRootBuilder.BuilderContext();
            var scratch = new HotExecScratch();
            HotColdSidecar? cold = null;

            CombatHotState Arm(string template, ushort id)
            {
                var energy = ChoiceChecks.Amount(ChoiceChecks.Atom("N:E"), 2) with
                    { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
                var card = ChoiceChecks.Card(ChoiceChecks.Atom(template), energy);
                if (!ChaosHotCompiler.TryCompile(card, false, out var program, out var reason) || program.Turns is null)
                    throw new InvalidOperationException($"{template} did not bind its energy payout: {reason}");
                ChaosTurnRules.Capture(ctx, rules.Cards[id], program.Turns, program.Turns);
                AccessTools.Property(typeof(HotRules), nameof(HotRules.Powers)).SetValue(rules,ctx.Powers.ToArray());
                var state = ChoiceChecks.State();
                state.Cards[0].CardDefId = id;
                ChaosTurnRules.Arm(ref state,ref cold,rules,scratch,in state.Cards[0]);
                var play = new HotHookArgs { CardDefId = id, CardUid = 99, AllMelodiesCompletion = -1 };
                HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,HotHookMask.AfterCardPlayed,ref play);
                return state;
            }

            var state = Arm("F:NextShotKills",1);
            var shot = new HotHookArgs { CardUid = 99, CardDefId = 1, CardIdx = 0, TargetSlot = 3 };
            void Hook(HotHookMask hook, ref HotHookArgs args) =>
                HotCombatEngine.DispatchHooks(ref state,ref cold,rules,scratch,hook,ref args);
            Hook(HotHookMask.AfterDeath, ref shot);
            check(state.Energy == 0 && state.PowerCount == 1, "unrelated deaths leave the next shot armed");
            ChaosTurnRules.Signal(ref state, ref cold, rules, scratch, "arrow_shot", ref shot);
            scratch.ActiveAttackCommandSeq = 7;
            Hook(HotHookMask.BeforeAttack, ref shot);
            var sibling = state;
            shot.CardUid = 100;
            Hook(HotHookMask.AfterDeath, ref shot);
            check(state.Energy == 0, "an unrelated kill during the shot cannot collect its reward");
            shot.CardUid = 99;
            Hook(HotHookMask.AfterDeath, ref shot);
            Hook(HotHookMask.AfterDeath, ref shot);
            check(state.Energy == 2 && state.PowerCount == 0, "a lethal shot pays only once");
            state = sibling;
            Hook(HotHookMask.AfterAttack, ref shot);
            Hook(HotHookMask.AfterDeath, ref shot);
            check(state.Energy == 0 && state.PowerCount == 0, "a nonlethal shot consumes eligibility in its own branch");

            state = Arm("F:OnArrowDislodged",2);
            ChaosTurnRules.Signal(ref state, ref cold, rules, scratch, "arrow_dislodged", ref shot);
            ChaosTurnRules.Signal(ref state, ref cold, rules, scratch, "arrow_dislodged", ref shot);
            check(state.Energy == 4, "each dislodged arrow pays even in the same turn");

            state = Arm("F:OnAllMelodies",3);
            shot.AllMelodiesCompletion = 0;
            Hook(HotHookMask.AfterCardPlayed, ref shot);
            Hook(HotHookMask.AfterCardPlayed, ref shot);
            check(state.Energy == 2, "a completed melody set pays once per reset");
            shot.AllMelodiesCompletion = 17;
            Hook(HotHookMask.AfterCardPlayed, ref shot);
            shot.AllMelodiesCompletion = 0;
            Hook(HotHookMask.AfterCardPlayed, ref shot);
            check(state.Energy == 4, "a new melody set pays again and an older nested completion stays paid");
        }
        finally { HotPatchScope.Run(harmony, () => harmony.UnpatchAll(harmony.Id)); }
    }
}
