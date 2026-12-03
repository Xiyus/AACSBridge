using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AutoAnthony;
using AutoAnthonyCombatSolverBridge.Bootstrap;
using ChaosCardGenerator;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

internal static class ChaosEffectContract
{
    private sealed record Catalog(ILookup<string, ComponentAtom> Other,
        HashSet<(string Template, string Opcode, string Variant, string Target, OperationScope Scope, bool Single)> Immediate);
    private static readonly Lazy<Catalog> Installed = new(LoadAtoms);
    internal static ILookup<string, ComponentAtom> ReviewedAtoms => Installed.Value.Other;
    private static readonly Lazy<Dictionary<string,string>> ReferenceMethods = new(() => ReadLines("EffectMethods.tsv")
        .Select(line => line.Split('\t')).ToDictionary(row => row[0], row => row[1], StringComparer.Ordinal));
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(string Hash, string? Error)> Digests = new();
    private static readonly string[] CommonRoots = ["Card.OnPlay", "Executor.Play", "Executor.ExecuteWithResolvedTarget"];
    private static readonly Lazy<string?> CommonFailure = new(() =>
    {
        foreach (var root in CommonRoots)
            if (!MethodMatches(root)) return $"{root}: {Inspect(root).Error ?? "reviewed behavior changed"}";
        return null;
    });

    internal static bool IsImmediate(GeneratorOperation op) => ChaosImmediateEffects.Accepts(op) &&
        Installed.Value.Immediate.Contains((op.Template, op.RuntimeSpec!.Opcode, op.RuntimeSpec.Variant, op.RuntimeSpec.Target, op.Scope, op.RequiresSingleTarget));

    internal static string Rejection(GeneratorOperation op)
    {
        try
        {
            if (CommonFailure.Value is {} failure) return failure;
            if (!ChaosCallbackRoutes.Accepts(op)) return "unrecognized game callback";
            if (op.RuntimeSpec is not {} spec) return "missing effect operands";
            if (!ChaosImmediateEffects.Accepts(op)) return "unexpected operands, binding or target";
            if (!ChaosImmediateEffects.HasNativeRoute(spec)) return "unrecognized game command";
            return "operation or dispatch entry is absent from the verified character pools";
        }
        catch (Exception error) { return error.Message; }
    }

    internal static bool MethodMatches(string member) => ReferenceMethods.Value.TryGetValue(member, out var expected) &&
        Inspect(member).Hash == expected;

    private static (string Hash,string? Error) Inspect(string member) => Digests.GetOrAdd(member, static key =>
    {
        try { return (MethodDigest(key),null); }
        catch (Exception error) { return ("",error.Message); }
    });

    private static GeneratorOperation ToOperation(ComponentAtom atom) => new(atom.Template, atom.Scope, atom.ChineseText,
        new Dictionary<string, int>(), RequiresSingleTarget: atom.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));

    private static string[] ReadLines(string resource)
    {
        using var stream = typeof(ChaosEffectContract).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException($"Missing reviewed AA effect contract {resource}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static Catalog LoadAtoms()
    {
        var programs = ReadLines("EffectPrograms.tsv").ToHashSet(StringComparer.Ordinal);
        var reviewed = new List<ComponentAtom>();
        var immediate = new HashSet<(string,string,string,string,OperationScope,bool)>();
        var decisions = new Dictionary<string,bool>(StringComparer.Ordinal);
        if (CommonFailure.Value != null)
            return new(reviewed.ToLookup(a => a.Template,StringComparer.Ordinal),immediate);
        foreach (var character in Enum.GetValues<GeneratedCharacter>())
        {
            IReadOnlyList<ComponentAtom> atoms;
            try { atoms = CharacterComponentCatalogs.Get(character).Atoms; }
            catch (Exception) { continue; }
            foreach (var atom in atoms)
            {
                try
                {
                    var op = ToOperation(atom);
                    var spec = op.RuntimeSpec!;
                    if (!ChaosCallbackRoutes.Accepts(op)) continue;
                    if (ChaosImmediateEffects.Handles(spec))
                    {
                        if (atom.CardReference == CardReferenceRequirement.None && ChaosImmediateEffects.Accepts(op) &&
                            ChaosImmediateEffects.HasNativeRoute(spec) && programs.Contains(StructuredEntry(op)))
                            immediate.Add((atom.Template,spec.Opcode,spec.Variant,spec.Target,op.Scope,op.RequiresSingleTarget));
                        continue;
                    }
                    string key = atom.Template + "\t" + Layout(atom, op);
                    if (!decisions.TryGetValue(key, out bool matches))
                        decisions[key] = matches = programs.Contains(Program(atom,op));
                    if (matches) reviewed.Add(atom);
                }
                catch (Exception) { /* An unreadable operation cannot certify another effect or pool. */ }
            }
        }
        return new(reviewed.ToLookup(a => a.Template, StringComparer.Ordinal), immediate);
    }

    // These families choose their behavior from the reviewed runtime operands. Compare the
    // actual dispatch path for each installed atom before sharing a contract across names.
    // Card-owned callbacks and original handlers can still depend on the exact template.
    private static string ContractKey(GeneratorOperation op)
    {
        if (ChaosPileEffects.Handles(op)) return "@pile";
        if (ChaosRandomGeneration.IsStructured(op)) return "@effect";
        if (ChaosPassiveRules.HasRule(op.Template) || ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template) ||
            op.Template.StartsWith("F:", StringComparison.Ordinal)) return op.Template;
        // ConfigureCore and the composite event handlers look up these counters, filters and
        // debuffs by source template. The same printed trigger under a new name won't fire.
        if (op.Template is "CL:AfterTurns" or "CL:DieOnUnblockedAttack" or "CL:FirstAttackOrSkillEachTurn" or
            "CL:EveryCardsDrawn" or "CL:EveryCardsPlayedThisTurn" or "A:whenSoulPlayed" or
            "A:whenLightningEvoked" or "A:whenOneStarSpent" or "A:whenEnergySpent") return op.Template;
        return (op.Scope, op.RuntimeSpec!) switch
        {
            (OperationScope.ConditionalTrigger, { Opcode: "condition", Condition: not null, Trigger: null }) => "@effect",
            (OperationScope.AbilityTrigger, { Opcode: "trigger", Trigger: not null }) => "@effect",
            (OperationScope.AbilityRule, { Opcode: "combat_rule" }) when ChaosOperationExecutor.RequiresCompositePower(op) => "@effect",
            _ => op.Template
        };
    }

    private static string Layout(ComponentAtom atom, GeneratorOperation op) => string.Join('\t',
        ContractKey(op), op.Scope, atom.CardReference, op.RequiresSingleTarget,
        ChaosEffectOperands.Describe(op.RuntimeSpec!), ChaosOperationExecutor.RequiresCompositePower(op),
        ChaosOperationExecutor.RequiresOriginalOperationRoute(op.Template), ChaosOperationExecutor.StructuredSelfPowerRoute(op.RuntimeSpec!) ?? "-",
        CardEffectRules.UsesExplicitRandomEnemyTarget(op), CardEffectRules.RequiresSingleEnemyTarget(op),
        ChaosOperationExecutor.SimpleHandDerivativeProducerTemplates.Contains(op.Template));

    // Maintenance uses a known AA build. Runtime only compares against those reviewed programs.
    internal static IEnumerable<string> ReferencePrograms(ComponentAtom atom)
    {
        var op = ToOperation(atom);
        if (ChaosImmediateEffects.Handles(op.RuntimeSpec))
        {
            yield return StructuredEntry(op);
            yield break;
        }
        yield return Program(atom,op);
        if (ChaosPileEffects.Handles(op) && op.RuntimeSpec is { Opcode: "exhaust_card", SourceZone: "draw" } spec)
            yield return Program(atom, op with { RuntimeSpec = spec with { SourceZone = "discard" } });
    }

    private static string StructuredEntry(GeneratorOperation op) =>
        ChaosDispatchRoutes.TryFingerprint("Executor.StructuredEntry", op, out var digest)
            ? "@entry\t" + digest : throw new InvalidDataException($"Unrecognized structured entry for {op.Template}");

    private static string Program(ComponentAtom atom, GeneratorOperation op)
    {
        var evidence = new List<string>();
        foreach (var name in MethodsFor(op).Distinct().Order(StringComparer.Ordinal))
        {
            bool dispatch = name is ("Executor.Execute" or "Executor.StructuredEntry" or "Executor.TryExecuteStructuredCommon");
            string digest = dispatch ? (ChaosDispatchRoutes.TryFingerprint(name,op,out var selected) ? "route:" + selected : "") : Inspect(name).Hash;
            if (digest.Length == 0) throw new MissingMethodException(name);
            evidence.Add(name + "=" + digest);
        }
        string stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',evidence))));
        return Layout(atom,op) + "\t" + stamp;
    }

    private static IEnumerable<string> MethodsFor(GeneratorOperation op)
    {
        var spec = op.RuntimeSpec!;
        yield return ChaosPileEffects.Handles(op) ? "Executor.StructuredEntry" : "Executor.Execute";
        if (spec.Values.Count != 0) yield return "Card.OperationAmount";
        if (ChaosPileEffects.Handles(op)) yield return "Executor.TryExecuteStructuredCommon";
        if (spec.Opcode == "deal_damage" || op.Scope == OperationScope.Modifier)
        {
            yield return "Executor.DamageAndHits";
            yield return "Executor.ModifierDependencyMultiplier";
        }
        if (op.Scope is OperationScope.AbilityTrigger or OperationScope.ConditionalTrigger || spec.Condition != null)
            yield return "Executor.ConditionMatches";
        foreach (var member in ChaosCallbackRoutes.MethodsFor(op)) yield return member;
    }

    // Compiler-generated type/member ordinals and metadata tokens may move in an unrelated rebuild.
    private static readonly Regex GeneratedOrdinal = new(@"(>d__|>b__|>g__[^|]+\||DisplayClass)\d+",
        RegexOptions.CultureInvariant);

    internal static string MethodDigest(string name)
    {
        var (type, member) = name.Split('.') switch
        {
            ["Card", var method] => (typeof(ChaosCardModel), method),
            ["Executor", var method] => (typeof(ChaosOperationExecutor), method),
            ["Power", var method] => (typeof(ChaosCompositePower), method),
            ["Generator", var method] => (typeof(OperationRuntimeSpecCompiler), method),
            ["SelfExhaust", var method] => (typeof(ChaosCardModel).Assembly.GetType("AutoAnthony.Patches.SelfExhaustTriggerPatch", true)!, method),
            ["Replay", var method] => (typeof(ChaosMelodyReplayPower), method),
            ["FocusDown", var method] => (typeof(ChaosTemporaryFocusDownPower), method),
            ["FocusUp", var method] => (typeof(ChaosTemporaryFocusPower), method),
            ["MelodyCards", var method] => (typeof(ChaosCardModel).Assembly.GetType("AutoAnthony.ChaosFoolMelodies", true)!, method),
            ["Melody", var method] => (typeof(FoolMelodySubset), method),
            _ => throw new ArgumentException(name)
        };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var roots = type.GetMethods(flags).Where(m => m.Name == member).OrderBy(m => m.ToString(),StringComparer.Ordinal).ToArray();
        if (roots.Length == 0) throw new MissingMethodException(type.FullName, member);
        var visited = new HashSet<MethodBase>();
        var parts = new List<string>();
        void Visit(MethodBase method)
        {
            if (!visited.Add(method)) return;
            if (HarmonyLib.Harmony.GetPatchInfo(method)?.Owners.Count > 0 && !ChaosEvokeText.IsOwnLookupPatch(method))
                throw new InvalidDataException($"Patched opaque dependency {method.DeclaringType}.{method.Name} ({string.Join(",",HarmonyLib.Harmony.GetPatchInfo(method).Owners)})");
            parts.Add(BehaviorContract.Fingerprint(method, s => GeneratedOrdinal.Replace(s, "$1#"), target =>
            {
                if (target.DeclaringType == typeof(ChaosOperationExecutor) && target.Name is "Play" or "ExecuteWithResolvedTarget" or "Execute" or "TryExecuteStructuredCommon" or
                    "TryExecuteStructuredDamage" or "ExecuteOriginalOperation" or "ExecuteFoolOperation" or "ExecuteIndependent" or
                    "ExecuteColorlessOperation" or "ExecuteDefectOperation" or "ExecuteNecrobinderOperation" or "ExecuteRegentOperation")
                    return; // The selected operation has a separate control-flow proof for this dispatcher.
                Visit(target);
            }));
            if (method.GetCustomAttribute<AsyncStateMachineAttribute>() is { } state)
                Visit(state.StateMachineType.GetMethod("MoveNext", flags)!);
        }
        foreach (var root in roots) Visit(root);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
    }
}
