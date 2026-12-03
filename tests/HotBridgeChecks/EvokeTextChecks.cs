using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using HarmonyLib;

internal static class EvokeTextChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var owner = new Harmony("AACS.EvokeTextChecks");
        try
        {
            HotPatchScope.Run(owner, () => { ChaosEvokeText.Install(owner); ChaosEvokeText.Install(owner); });
            check(owner.GetPatchedMethods().SelectMany(method => Harmony.GetPatchInfo(method).Postfixes)
                    .Count(p => p.owner == owner.Id) == 1, "repeated Evoke text setup installs the lookup fallback once");
            CheckRendering(check);
        }
        finally { HotPatchScope.Run(owner, () => owner.UnpatchAll(owner.Id)); }
    }

    private static void CheckRendering(Action<bool, string> check)
    {
        var generator = new RandomCardGenerator(GeneratedCharacter.Defect, 1887665008);
        for (var i = 0; i < 47; i++) generator.Generate();
        var card = generator.Generate();
        check(card.Upgrade!.UpgradedEnglishDescription.Contains("Orbs X+3 times.", StringComparison.Ordinal),
            "Defect seed 1887665008 slot 47 generates its actual upgraded X+3 Evoke count");
        check(card.EnglishDescription.Contains("Orbs X times.", StringComparison.Ordinal),
            "the original Evoke card prints its variable count on the Fatal payoff");

        var evoke = card.Operations.Single(operation => operation.Template == "D:EvokeAllTwice");
        string Render(string count) => EnglishCardDescriptionRenderer.OperationText(new GeneratorOperation(
            evoke.Template, evoke.Scope, $"激发所有充能球{count}次。", new Dictionary<string, int>()));
        foreach (var (count, expected) in new (string, string)[]
        {
            ("0", "Evoke all Orbs 0 times."), ("1", "Evoke all Orbs 1 time."),
            ("2", "Evoke all Orbs twice."), ("7", "Evoke all Orbs 7 times."),
            ("X", "Evoke all Orbs X times."), ("X+1", "Evoke all Orbs X+1 times."),
            ("X+2", "Evoke all Orbs X+2 times."), ("X+4", "Evoke all Orbs X+4 times."),
            ("X+12", "Evoke all Orbs X+12 times.")
        })
            check(Render(count) == expected, $"Evoke text keeps the {count} count and number agreement");

        var structured = evoke with
        {
            LocalizedText = new("激发所有充能球[[amount]]次。", "Evoke each Orb [[amount]] times.")
        };
        check(EnglishCardDescriptionRenderer.OperationText(structured) == "Evoke each Orb X times.",
            "a structured English projection retains its own wording");

        const string two = "激发所有充能球2次。";
        ExternalOperationTextRegistry.Register(evoke.Template, two, "Evoke every Orb two times.");
        try { check(Render("2") == "Evoke every Orb two times.", "an external exact translation wins even after setup"); }
        finally { ExternalOperationTextRegistry.Register(evoke.Template, two, "Evoke all Orbs twice."); }

        bool Missing(GeneratorOperation operation)
        {
            try { EnglishCardDescriptionRenderer.OperationText(operation); return false; }
            catch (InvalidOperationException error) when (error.Message == "缺少英文卡面映射：" + operation.ChineseText)
            { return true; }
        }
        check(Missing(evoke with { Template = "unknown:evoke", LocalizedText = null }) &&
              Missing(evoke with { ChineseText = "激发所有充能球X+3次。再生成一个充能球。", LocalizedText = null }) &&
              Missing(evoke with { ChineseText = "激发所有充能球X-1次。", LocalizedText = null }),
            "unrelated templates and unsupported Evoke phrases keep the original missing-mapping failure");
    }
}
