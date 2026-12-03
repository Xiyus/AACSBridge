using System.Text.Json;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using HarmonyLib;

internal static class CoverageAudit
{
    static CoverageAudit()
    {
        var owner = new Harmony("AACS.CoverageAudit");
        HotPatchScope.Run(owner, () => ChaosEvokeText.Install(owner));
    }

    internal static void Run(string? output, int seed, bool requireAll = false)
        => Verify(Collect(seed, output), requireAll, $"Seed {seed}");

    internal static void RunSweep(string directory, string seedList, bool requireAll)
    {
        var seeds = new SortedSet<int>();
        foreach (var item in seedList.Split(',', StringSplitOptions.TrimEntries))
        {
            if (item == "extended")
            {
                // Carry forward every earlier fixture, then cover a distant contiguous range and both signs.
                seeds.UnionWith(Enumerable.Range(0, 121));
                seeds.UnionWith([291, 614, 615, 1729, 2026, 32768, 65535]);
                seeds.UnionWith(Enumerable.Range(0, 128).Select(i =>
                    (int)(((long)i * 16807 + 913741) * 77351 % int.MaxValue - 1073741823)));
                seeds.UnionWith(Enumerable.Range(200000, 768));
                seeds.UnionWith(Enumerable.Range(800000, 1024));
                continue;
            }
            var range = item.Split("..", StringSplitOptions.TrimEntries);
            if (range.Length > 2 || !int.TryParse(range[0], out int first) || !int.TryParse(range[^1], out int last) || last < first)
                throw new ArgumentException($"Invalid seed or inclusive range: {item}.");
            for (long seed = first; seed <= last; seed++) seeds.Add((int)seed);
        }
        Directory.CreateDirectory(directory);
        var groups = new Dictionary<string,int>();
        var missing = new Dictionary<string,int>();
        var routes = new Dictionary<string,int>();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        int incomplete = 0, count = 0;
        foreach (var seed in seeds)
        {
            var rows = Collect(seed, Path.Combine(directory, $"{seed}.json"));
            count += rows.Count;
            foreach (var row in rows)
            {
                groups[row.state] = groups.GetValueOrDefault(row.state) + 1;
                observed.UnionWith(row.ops);
                foreach (var route in new[] { row.basicRoute, row.plusRoute })
                    if (route != null) routes[route] = routes.GetValueOrDefault(route) + 1;
                if (row.basic && row.plus) continue;
                incomplete++;
                string sequence = string.Join(" > ", row.ops);
                missing[sequence] = missing.GetValueOrDefault(sequence) + 1;
            }
        }
        var catalog = Enum.GetValues<GeneratedCharacter>().SelectMany(character => CharacterComponentCatalogs.Get(character).Atoms)
            .Select(atom => atom.Template + "/" + OperationRuntimeSpecCompiler.GetOrCompile(atom).Variant).ToHashSet(StringComparer.Ordinal);
        var summary = new { seeds, cards = count, incomplete, byState = groups, formsByExecution = routes, catalogVariants = catalog.Count,
            observedVariants = observed.Order(StringComparer.Ordinal), unseenCatalogVariants = catalog.Except(observed).Order(StringComparer.Ordinal),
            missingSequences = missing.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal) };
        File.WriteAllText(Path.Combine(directory, "summary.json"), JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"TOTAL seeds={seeds.Count} cards={count} incomplete={incomplete} missingSequences={missing.Count}");
        if (requireAll && incomplete != 0) throw new InvalidOperationException($"{incomplete} cards lack an executable form.");
    }

    private static List<Row> Collect(int seed, string? output)
    {
        var rows = new List<Row>();
        foreach (var character in Enum.GetValues<GeneratedCharacter>())
        {
            var generator = new RandomCardGenerator(character, seed);
            for (int i = 0; i < 70; i++)
            {
                var card = generator.Generate();
                var state = "root";
                bool basic = false, plus = false;
                string? basicRoute = null, plusRoute = null;
                string reason = "unrepresentable keywords or costs";
                if (ChaosUpgrade.CanCapture(card))
                {
                    basic = ChaosHotCompiler.TryCompile(card, false, out var baseProgram, out string baseReason);
                    plus = ChaosHotCompiler.TryCompile(card, true, out var plusProgram, out string plusReason);
                    if (basic) basicRoute = Route(baseProgram);
                    if (plus) plusRoute = Route(plusProgram);
                    reason = !basic ? baseReason : !plus ? plusReason : "";
                    if ((!basic || !plus) && string.IsNullOrEmpty(reason)) reason = "unresolved triggered operation";
                    if (basic && plus) state = "supported";
                    else if (ChaosHotCompiler.IsManualOnly(card)) state = basic || plus ? "partial" : "excluded";
                }
                rows.Add(new(character.ToString(), i, state, basic, plus, reason, card.EnglishDescription,
                    card.Operations.Select(o => o.Template + "/" + o.RuntimeSpec?.Variant).ToArray(), basicRoute, plusRoute));
            }
        }
        foreach (var group in rows.GroupBy(r => r.character).Append(rows.GroupBy(_ => "TOTAL").Single()))
            Console.WriteLine($"{group.Key} supported={group.Count(r => r.state == "supported")} baseOnly={group.Count(r => r.state == "partial" && r.basic)} upgradeOnly={group.Count(r => r.state == "partial" && r.plus)} excluded={group.Count(r => r.state == "excluded")} root={group.Count(r => r.state == "root")}");
        if (output != null) File.WriteAllText(output, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        return rows;
    }

    private static void Verify(List<Row> rows, bool requireAll, string context)
    {
        if (requireAll && rows.Any(r => !r.basic || !r.plus))
            throw new InvalidOperationException($"{context}: {rows.Count(r => !r.basic || !r.plus)} card definitions lack an executable form.");
    }

    private static string Route(ChaosHotProgram program) => program.Turns != null ? "triggered" : program.Direct != null
        ? "direct" : program.NativeSource != null ? "native-bytecode" : throw new InvalidOperationException("Missing typed program.");

    private sealed record Row(string character, int i, string state, bool basic, bool plus, string reason, string EnglishDescription,
        string[] ops, string? basicRoute, string? plusRoute);
}
