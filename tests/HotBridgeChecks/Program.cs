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
// RitsuLib amends Harmony's handling of required return modifiers when the game starts.
// Installing the same shim catches patch failures which do not occur with bare Harmony.
PatchScopeChecks.InstallRitsuFixture();
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    count++;
    Console.WriteLine($"PASS {label}");
}
foreach (var name in new[] { "CompilerChecks", "ImportChecks", "BackendChecks", "PatchScopeChecks" })
{
    var group = Assembly.GetExecutingAssembly().GetTypes().Single(type => type.Name == name);
    var run = group.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
    var before = count;
    run.Invoke(null, [(Action<bool, string>)Check]);
    if (before == count) throw new InvalidOperationException($"No checks ran in {group.Name}");
}
Console.WriteLine($"PASS {count} HotKernel bridge checks");
