using System.Collections;
using System.Reflection;
using AutoAnthonyCombatSolverBridge.Translation;
using ChaosCardGenerator;
using MegaCrit.Sts2.Core.Models;

internal static class FoolPileChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!Enum.TryParse<GeneratedCharacter>("Fool", out var fool)) return;
        var assembly = typeof(OperationExecutionContext).Assembly;
        const BindingFlags methods = BindingFlags.NonPublic | BindingFlags.Static;
        var selection = assembly.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.ChaosCardChoiceMirror")!
            .GetMethod("IsSupportedSelection", methods)!;
        var catalog = CharacterComponentCatalogs.Get(fool).Atoms;
        foreach (var name in new[] { "F:DrawShootToHand", "F:DiscardShootToHand", "F:DiscardToDrawTop", "F:LookChooseDiscard" })
        {
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(catalog.Single(a => a.Template == name));
            check((bool)selection.Invoke(null, [spec])!, "solver provides a choice for " + name + " " + spec.StableSignature());
        }
        foreach (var name in new[] { "F:RandomShootFree", "F:RandomTarot" })
        {
            var atom = catalog.Single(a => a.Template == name);
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(atom);
            check(OperationHandlerRegistry.Instance.TryGet(OperationKey.FromSpec(spec))?.ValidateSupport(new(0, atom.Scope, spec)) is null
                && OperationHandlerRegistry.Instance.TryGet(OperationKey.FromSpec(spec)) is not null, "native generation route for " + name);
        }
        var builder = assembly.GetType("AutoAnthonyCombatSolverBridge.CombatSolver.FoolPileChoices")!.GetMethod("Choose", methods)!;
        var predicted = Assembly.Load("CombatSolver").GetType("CombatSolver.Engine.Common.PredictedCard")!;
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(predicted))!;
        object Wrap(CardModel c) => Activator.CreateInstance(predicted, [c, c])!;
        list.Add(Wrap(TestChaosCard.Create([])));
        var shoot = (FoolMelodyFixtureCard)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FoolMelodyFixtureCard));
        shoot.Melody = MegaCrit.Sts2.Core.Entities.Cards.CardTag.Shoot;
        list.Add(Wrap(shoot));
        list.Add(Wrap(TestChaosCard.Create([])));
        var specType = Assembly.Load("CombatSolver").GetType("CombatSolver.CardChoiceSpec")!;
        foreach (var (variant, wanted, source, effect) in new[] {
            ("drawshoottohand", 1, "Draw", "MoveToHand"), ("discardshoottohand", 1, "Discard", "MoveToHand"),
            ("discardtodrawtop", 2, "Discard", "MoveToDrawTop"), ("lookchoosediscard", 1, "Draw", "MoveToHand") })
        {
            var spec = builder.Invoke(null, [variant, 2, list])!;
            var options = ((IEnumerable)specType.GetProperty("Options")!.GetValue(spec)!).Cast<object>().ToArray();
            check(Equals(specType.GetProperty("MinCount")!.GetValue(spec), wanted)
                && Equals(specType.GetProperty("MaxCount")!.GetValue(spec), wanted)
                && specType.GetProperty("SourcePile")!.GetValue(spec)!.ToString() == source
                && specType.GetProperty("Effect")!.GetValue(spec)!.ToString() == effect, "choice count, pile and effect " + variant);
            if (variant.Contains("shoot")) check(options.SequenceEqual(new[] { list[1] }), "shoot candidates keep pile identity " + variant);
            if (variant == "lookchoosediscard") check(options.SequenceEqual(new[] { list[0], list[1] }), "look uses the top N in draw order");
            check(builder.Invoke(null, [variant, 0, list]) is null, "zero requests no UI choice " + variant);
        }
    }
}
