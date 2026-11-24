using System.Reflection;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using CardTag = MegaCrit.Sts2.Core.Entities.Cards.CardTag;
using MegaCrit.Sts2.Core.Models;

internal static class FoolCompositeChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        const BindingFlags methods = BindingFlags.NonPublic | BindingFlags.Static;
        var bridge = typeof(OperationExecutionContext).Assembly;
        var validate = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosTriggerPolicy")!
            .GetMethod("ValidateTrigger", methods)!;
        var atomTemplates = new[] { "F:OnSadnessGenerated", "F:OnArrowImpaled", "F:OnFirstArrowDislodged",
            "F:OnMelodyGained", "F:OnAllMelodies", "F:OnWahGained", "F:OnChoGained", "F:UntilNonMinionDies" };
        foreach (var template in atomTemplates)
        {
            var atom = CharacterComponentCatalogs.Get(fool).Atoms.Single(a => a.Template == template);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            var op = new GeneratorOperation(template, atom.Scope, "", new Dictionary<string, int>(), RuntimeSpec: spec);
            check(validate.Invoke(null, [op, spec]) is null, $"composite trigger {template} ({spec.Trigger}) admitted");
        }
        var power = new ChaosCompositePower();
        typeof(AbstractModel).GetProperty("IsMutable")!.SetValue(power, true);
        var mirror = bridge.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.FoolCompositeEvents")!;
        var first = mirror.GetMethod("TakeFirstDislodge", methods)!;
        check((bool)first.Invoke(null, [power])! && !(bool)first.Invoke(null, [power])!,
            "first arrow dislodgement consumes its flag before the payoff can recurse");
        var death = mirror.GetMethod("ConsumeDeathTrigger", methods)!;
        check((bool)death.Invoke(null, [power, 2])! && !(bool)death.Invoke(null, [power, 2])!
            && (bool)death.Invoke(null, [power, 4])!, "one-shot death effects consume each operation independently");
        var melody = mirror.GetMethod("GainedMelodies", methods)!;
        var received = new List<string>();
        Func<CardTag, bool> firstPlay = tag => tag is CardTag.Wah or CardTag.Ki;
        melody.Invoke(null, [power, firstPlay, (Func<int>)(() => 3), (Action<string>)received.Add]);
        check(received.SequenceEqual(new[] { "melody_gained", "wah_melody_gained", "melody_gained",
            "ki_melody_gained", "all_melodies_gained" }), "multi-tag melody fires generic then tagged events before all-melodies");
        received.Clear();
        melody.Invoke(null, [power, (Func<CardTag, bool>)(_ => false), (Func<int>)(() => 3), (Action<string>)received.Add]);
        check(received.Count == 0, "a repeated melody card does not retrigger the set");
    }
}
