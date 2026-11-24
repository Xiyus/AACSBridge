using System.Reflection;
using System.Runtime.CompilerServices;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using ChaosCardGenerator;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

internal static class PostPlayCloneChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var requested = typeof(ChaosCardModel).GetField("_requestedPostPlayPile", fields);
        if (requested is null) return;
        var bridge = typeof(BridgeBootstrap).Assembly;
        var clone = Assembly.Load("CombatSolver").GetType("CombatSolver.Engine.Common.PredictionUtils")!
            .GetMethod("CloneCardStateForSimulation")!;
        var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        Catalog165Card Card()
        {
            var card = Catalog165Card.Create([], GeneratedCardType.Skill, 1, player);
            foreach (var field in typeof(CardModel).GetFields(fields).Where(field => field.FieldType.IsGenericType
                && field.GetValue(card) is null && field.FieldType.GetConstructor(Type.EmptyTypes) is not null))
                field.SetValue(card, Activator.CreateInstance(field.FieldType));
            typeof(CardModel).GetField("_canonicalInstance", fields)!.SetValue(card, card);
            return card;
        }
        var source = Card();
        var replacement = Card();
        requested.SetValue(source, PileType.Draw);
        typeof(ChaosCardModel).GetMethod("SetPostPlayTransformation", fields)!.Invoke(source, [replacement]);
        var ready = BridgeBootstrap.IsReady;
        var harmony = new Harmony("aa_bridge_postplay_clone");
        try
        {
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, true);
            var patch = bridge.GetType("AutoAnthonyCombatSolverBridge.Patches.ChaosPostPlayClonePatch");
            if (patch is not null) check(harmony.CreateClassProcessor(patch).Patch() is { Count: > 0 },
                "post-play clone preservation patches the actual native simulation clone");
            var copy = (ChaosCardModel)clone.Invoke(null, [source])!;
            check(Equals(requested.GetValue(copy), PileType.Draw),
                "a simulation clone retains its already executed post-play destination");
            check(copy.TransformIntoAfterPlay is not null && !ReferenceEquals(copy.TransformIntoAfterPlay, replacement),
                "a simulation clone preserves and isolates its pending transformation card");
            requested.SetValue(copy, PileType.Hand);
            check(Equals(requested.GetValue(source), PileType.Draw), "forked post-play destinations are independent");
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, false);
            var native = (ChaosCardModel)clone.Invoke(null, [source])!;
            check(requested.GetValue(native) is null && native.TransformIntoAfterPlay is null,
                "disabled bridge retains the native clone cleanup behavior");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            typeof(BridgeBootstrap).GetProperty("IsReady")!.SetValue(null, ready);
        }
    }
}
