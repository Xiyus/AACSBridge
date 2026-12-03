using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;

internal static class EffectMigrationChecks
{
    internal static void Run(string scenario, Action<bool,string> check)
    {
        if (scenario == "external")
        {
            var gain = ChoiceChecks.Atom("D:GainOrbSlots");
            var energy = ChoiceChecks.Atom("N:E");
            check(ChaosHotCompiler.TryCompile(ChoiceChecks.Card(gain),false,out _,out _), "orb slots compile before extension registration");
            foreach (var op in new[] { gain, energy })
                AutoAnthony.ComponentRuntimeApi.Register(op.RuntimeSpec!.Opcode,op.RuntimeSpec.Variant,new ExternalHandler());
            check(!ChaosHotCompiler.TryCompile(ChoiceChecks.Card(energy,gain),false,out _,out _) &&
                !ChaosHotCompiler.IsManualOnly(ChoiceChecks.Card(gain)), "live extension registration excludes the full card using the overridden character action");
            check(ChaosHotCompiler.TryCompile(ChoiceChecks.Card(energy),false,out _,out _),
                "energy remains on the verified native path before extension dispatch");
            return;
        }
        var harmony = new Harmony("AACS.Tests.EffectMigration");
        if (scenario == "shared")
        {
            harmony.Patch(AccessTools.PropertyGetter(typeof(ImmutableComponentCatalog), "Atoms"),
                postfix: new HarmonyMethod(typeof(EffectMigrationChecks), nameof(AddEquivalentEffects)));
            CheckEquivalentEffects(check);
            return;
        }
        if (scenario == "wording")
            harmony.Patch(AccessTools.PropertyGetter(typeof(ImmutableComponentCatalog),"Atoms"),
                postfix: new HarmonyMethod(typeof(EffectMigrationChecks), nameof(ChangeWording)));
        else if (scenario == "pile")
            harmony.Patch(AccessTools.PropertyGetter(typeof(ImmutableComponentCatalog), "Atoms"),
                postfix: new HarmonyMethod(typeof(EffectMigrationChecks), nameof(AddPileEffect)));
        else if (scenario != "catalog") throw new ArgumentException(scenario);
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms).ToArray();
        if (scenario == "pile")
        {
            var atom = atoms.First(a => a.Template == "N:NewExhaustFromDiscard");
            var op = Operation(atom);
            var card = new GeneratedCard(1, GeneratedCardType.Skill, TargetMode.Other, GeneratedRarity.Common, "", [], [op]);
            foreach (bool plus in new[] { false, true })
            {
                check(ChaosHotCompiler.TryCompile(card, plus, out var program, out _) && program.Direct?.Steps.Single().Choice is
                    { Effect: ChaosChoiceEffect.Exhaust, Source: HotPileKind.Discard, Count: 2 },
                    "a new native pile operation binds the actual source pile and count on each form");
            }
            var foreign = op with { Template = "N:NeverInstalled" };
            var bad = op with { RuntimeSpec = op.RuntimeSpec! with { Flags = [..op.RuntimeSpec!.Flags, "future_discard_callback"] } };
            foreach (var unknown in new[] { foreign, bad })
                check(!ChaosHotCompiler.TryCompile(card with { Operations = [op, unknown] }, false, out _, out _),
                    "an unknown callback or unregistered operation rejects the entire program");
            return;
        }
        var rejected = atoms.Where(a =>
        {
            var op = Operation(a);
            return ChaosImmediateEffects.Handles(op.RuntimeSpec)
                ? !ChaosEffectContract.IsImmediate(op) : !ChaosEffectContract.ReviewedAtoms[a.Template].Any(known =>
                    known.Scope == a.Scope && known.RequiresSingleTarget == a.RequiresSingleTarget && known.CardReference == a.CardReference &&
                    ChaosEffectOperands.Same(OperationRuntimeSpecCompiler.GetOrCompile(known), op.RuntimeSpec!));
        }).Select(a => a.Template + "/" + OperationRuntimeSpecCompiler.GetOrCompile(a).Variant).Distinct().ToArray();
        check(rejected.Length == 0, $"{scenario}: each installed effect has a bound execution route; missing {rejected.Length}: {string.Join(", ", rejected.Take(10))}");
        if (scenario == "wording")
        {
            int forms = 0;
            foreach (var character in Enum.GetValues<GeneratedCharacter>())
            {
                var generator = new RandomCardGenerator(character,614);
                for (int i = 0; i < 70; i++)
                {
                    var card = generator.Generate();
                    card = card with { Operations = card.Operations.Select(op => op.RuntimeSpec is {} spec ?
                        op with { RuntimeSpec = ToggleWording(spec) } : op).ToArray() };
                    foreach (var plus in new[] { false,true })
                    {
                        if (!ChaosHotCompiler.TryCompile(card,plus,out _,out var reason))
                            throw new InvalidOperationException($"Wording changed {character} slot {i}, upgraded={plus}: {reason}");
                        forms++;
                    }
                }
            }
            check(forms == 980,"wording-only changes compile full generated cards in both forms across seven pools");
        }
        Console.WriteLine($"Checked {atoms.Length} entries across {Enum.GetValues<GeneratedCharacter>().Length} pools.");
    }

    private static void AddEquivalentEffects(ref IReadOnlyList<ComponentAtom> __result)
    {
        var aliases = __result.Where(a => a.Template is "C:ifExhaustPileAtLeast" or "A:turnStart" or "N:AddRandomColorlessToHand" or "CL:AfterTurns")
            .Select(a => a with { Template = "Alias:" + a.Template, RuntimeSpec = OperationRuntimeSpecCompiler.GetOrCompile(a) });
        __result = [.. __result, .. aliases];
    }

    private static void CheckEquivalentEffects(Action<bool,string> check)
    {
        var renamedCounter = ChoiceChecks.Atom("Alias:CL:AfterTurns");
        var linked = ChoiceChecks.Atom("N:E") with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
        check(!ChaosHotCompiler.TryCompile(ChoiceChecks.Card(renamedCounter,linked),false,out _,out _),
            "a renamed native countdown cannot reuse a counter initialized by exact template");
        foreach (var template in new[] { "C:ifExhaustPileAtLeast", "A:turnStart", "N:AddRandomColorlessToHand" })
        {
            var source = ChoiceChecks.Atom(template);
            var alias = ChoiceChecks.Atom("Alias:" + template);
            var payoff = ChoiceChecks.Atom("N:E") with { Parameters = new Dictionary<string,int> { ["triggerIndex"] = 0 } };
            GeneratedCard Host(GeneratorOperation op) => template == "N:AddRandomColorlessToHand"
                ? ChoiceChecks.Card(op, ChoiceChecks.Atom("N:B")) : ChoiceChecks.Card(op, payoff);
            foreach (bool plus in new[] { false, true })
            {
                check(ChaosHotCompiler.TryCompile(Host(source),plus,out var reference,out _), $"original {template} compiles");
                check(ChaosHotCompiler.TryCompile(Host(alias),plus,out var renamed,out var reason),
                    $"installed equivalent {template} uses the same adapter (upgraded={plus}): {reason}");
                if (reference.Turns is { } turn)
                    check(renamed.Turns is { } other && other.Event == turn.Event && other.Hook == turn.Hook &&
                        other.Once == turn.Once && other.Threshold == turn.Threshold, "same trigger event, phase, and lifetime");
                else if (template == "C:ifExhaustPileAtLeast")
                    check(renamed.Direct!.Steps[0] == reference.Direct!.Steps[0] &&
                        renamed.Direct.Steps[1] == reference.Direct.Steps[1], "same guard, threshold, and linked payoff");
                else
                {
                    var actual = renamed.Direct!.Steps[0].Choice;
                    var original = reference.Direct!.Steps[0].Choice;
                    check(actual.Effect == original.Effect && actual.Random == original.Random && actual.Count == original.Count,
                        "same generator, pool and count");
                }
                var unknown = alias with { RuntimeSpec = alias.RuntimeSpec! with { Flags = [..alias.RuntimeSpec!.Flags, "unknown_side_effect"] } };
                check(!ChaosHotCompiler.TryCompile(Host(unknown),plus,out _,out _), "unknown operands still reject the whole card");
            }
        }
    }

    private sealed class ExternalHandler : AutoAnthony.IComponentRuntimeHandler
    {
        public Task<bool> ExecuteAsync(AutoAnthony.ComponentRuntimeContext context) => throw new InvalidOperationException("Test handlers must never execute.");
    }

    private static GeneratorOperation Operation(ComponentAtom a) => new(a.Template, a.Scope, a.ChineseText,
        new Dictionary<string,int>(), RequiresSingleTarget: a.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(a));

    private static void ChangeWording(ref IReadOnlyList<ComponentAtom> __result) =>
        __result = __result.Select(a => a with { RuntimeSpec = ToggleWording(OperationRuntimeSpecCompiler.GetOrCompile(a)) }).ToArray();

    private static OperationRuntimeSpec ToggleWording(OperationRuntimeSpec spec) =>
        spec with { Flags = spec.Flags.Contains("scalable_reward_wording")
            ? spec.Flags.Where(f => f != "scalable_reward_wording").ToArray() : [..spec.Flags,"scalable_reward_wording"] };


    private static void AddPileEffect(ref IReadOnlyList<ComponentAtom> __result)
    {
        if (__result.FirstOrDefault(a => a.Template == "NCR:ExhaustSelectedDrawCard") is not {} draw) return;
        var spec = OperationRuntimeSpecCompiler.GetOrCompile(draw);
        __result = [.. __result, draw with { Template = "N:NewExhaustFromDiscard", RuntimeSpec = spec with
        { SourceZone = "discard", Values = spec.Values.Select(v => v with { BaseValue = 2 }).ToArray() } }];
    }
}
