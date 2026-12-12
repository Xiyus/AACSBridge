using System.Reflection;
using System.Runtime.Loader;

var directories = args.Where(Directory.Exists).Select(Path.GetFullPath).ToArray();
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    foreach (var directory in directories)
    {
        var path = Path.Combine(directory, name.Name + ".dll");
        if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
    }
    return null;
};
var count = 0;
if (Array.IndexOf(args, "--all-effects-test") is int all && all >= 0)
{
    if (args[all + 1] == "melody-count") CallbackRouteChecks.CheckMelodyUpdate(Check);
    else if (args[all + 1] == "opaque-schedule") CallbackRouteChecks.CheckOpaqueSchedule(Check);
    else if (args[all + 1] == "opaque-draw-arm") CallbackRouteChecks.CheckOpaqueDraw(Check);
    else EffectMigrationChecks.Run(args[all + 1], Check);
    return;
}
if (Array.IndexOf(args, "--make-aa-update-fixtures") is int fixture && fixture >= 0)
{
    CatalogCompatibilityChecks.WriteFixtures(args[fixture + 1]);
    return;
}
if (Array.IndexOf(args, "--write-effect-contract") is int contract && contract >= 0)
{
    CatalogCompatibilityChecks.WriteContract(args[contract + 1]);
    return;
}
if (Array.IndexOf(args, "--test-aa-update") is int update && update >= 0)
{
    CatalogCompatibilityChecks.VerifyUpdate(args[update + 1], Check);
    return;
}
if (Array.IndexOf(args, "--coverage-dir") is int directoryIndex && directoryIndex >= 0)
{
    var seedsIndex = Array.IndexOf(args, "--seeds");
    if (seedsIndex < 0 || seedsIndex + 1 >= args.Length || directoryIndex + 1 >= args.Length)
        throw new ArgumentException("Expected --coverage-dir DIRECTORY --seeds 0..127,614");
    CoverageAudit.RunSweep(args[directoryIndex + 1], args[seedsIndex + 1], args.Contains("--require-all"));
    return;
}
if (Array.IndexOf(args, "--coverage") is int audit && audit >= 0)
{
    var seedArg = Array.IndexOf(args, "--seed");
    CoverageAudit.Run(args.ElementAtOrDefault(audit + 1), seedArg >= 0 ? int.Parse(args[seedArg + 1]) : 614, args.Contains("--require-all"));
    return;
}
// RitsuLib amends Harmony's handling of required return modifiers when the game starts.
// Installing the same shim catches patch failures which do not occur with bare Harmony.
PatchScopeChecks.InstallRitsuFixture();
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    count++;
    Console.WriteLine($"PASS {label}");
}
var groups = new[] { "CompilerChecks", "ImportChecks", "FormAndTurnChecks", "ProxyChecks", "ChoiceChecks", "ChoiceExtendedChecks", "AuxPowerChecks", "FoolEventChecks", "PassiveChecks", "BackendChecks", "PrimitiveRouteChecks", "CallbackRouteChecks", "DispatchRouteChecks", "PatchScopeChecks" };
if (Array.IndexOf(args, "--group") is int groupIndex && groupIndex >= 0)
{
    var selected = args.ElementAtOrDefault(groupIndex + 1);
    if (selected == null || !Assembly.GetExecutingAssembly().GetTypes().Any(t => t.Name == selected &&
        t.Name.EndsWith("Checks", StringComparison.Ordinal) && t.GetMethod("Run",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(Action<bool, string>)]) != null))
        throw new ArgumentException($"Unknown test group {selected}.");
    groups = [selected];
}
foreach (var name in groups)
{
    var group = Assembly.GetExecutingAssembly().GetTypes().Single(type => type.Name == name);
    var run = group.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
    var before = count;
    run.Invoke(null, [(Action<bool, string>)Check]);
    if (before == count) throw new InvalidOperationException($"No checks ran in {group.Name}");
}
Console.WriteLine($"PASS {count} HotKernel bridge checks");
