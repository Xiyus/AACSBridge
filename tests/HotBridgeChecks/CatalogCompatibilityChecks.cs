using AutoAnthony;
using AutoAnthonyCombatSolverBridge.HotKernel;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;

internal static class CatalogCompatibilityChecks
{
    // Run each variant in a fresh process, before either catalog has been cached.
    internal static void VerifyUpdate(string scenario, Action<bool, string> check)
    {
        if (scenario is not ("rebuilt" or "catalog" or "draw-hook" or "immediate" or "draw-command" or "block-props" or "draw-callback" or "draw-selector" or "block-modifier" or "energy-literal" or "energy-state"))
            throw new ArgumentException($"Unknown upstream update fixture {scenario}");
        if (scenario is "catalog" or "immediate")
        {
            var patch = new Harmony("AACS.Tests.UpdatedCatalog");
            patch.Patch(AccessTools.PropertyGetter(typeof(ImmutableComponentCatalog), "Atoms"),
                postfix: new HarmonyMethod(typeof(CatalogCompatibilityChecks),
                    scenario == "catalog" ? nameof(CatalogData) : nameof(ImmediateData)));
        }
        if (scenario == "energy-state")
            new Harmony("AACS.Tests.EnergyState").Patch(AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredCommon")),
                transpiler: new HarmonyMethod(typeof(CatalogCompatibilityChecks), nameof(ReadEnergyFromOwner)));
        if (scenario == "draw-selector")
            new Harmony("AACS.Tests.DrawSelector").Patch(AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredCommon")),
                transpiler: new HarmonyMethod(typeof(CatalogCompatibilityChecks), nameof(InsertSelectorCallback)));
        if (scenario == "block-modifier")
            new Harmony("AACS.Tests.BlockModifier").Patch(AccessTools.Method(typeof(ChaosOperationExecutor), "ApplyBlockModifiers"),
                postfix: new HarmonyMethod(typeof(CatalogCompatibilityChecks), nameof(ChangedModifier)));
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms).ToArray();
        GeneratorOperation Operation(string template)
        {
            var atom = atoms.First(a => a.Template == template);
            return new(atom.Template, atom.Scope, atom.ChineseText, new Dictionary<string, int>(),
                RequiresSingleTarget: atom.RequiresSingleTarget, RuntimeSpec: OperationRuntimeSpecCompiler.GetOrCompile(atom));
        }
        GeneratedCard Card(GeneratorOperation op) => new(1, GeneratedCardType.Skill, TargetMode.SingleEnemy,
            GeneratedRarity.Common, "", [], [op]);
        var block = Operation("N:B");
        if (scenario == "block-props")
        {
            DirectCoverageChecks.CheckImmediate(Card(block), scenario, check);
            check(ChaosHotCompiler.TryCompile(Card(Operation("N:Draw")), false, out _, out _) &&
                ChaosHotCompiler.TryCompile(Card(Operation("N:E")), false, out _, out _), "draw and energy remain usable after a Block rule change");
            return;
        }
        if (scenario == "immediate")
        {
            var energy = Operation("N:E");
            var draw = Operation("N:Draw");
            check(ChaosHotCompiler.TryCompile(Card(block), false, out var b, out _) && b.Block == 17 &&
                b.Ops.Single().Op == HotCardOpKind.GainBlock, "a wording change and new Block amount still compile");
            check(ChaosHotCompiler.TryCompile(Card(energy), false, out var e, out _) && e.Magic == 4 &&
                e.Ops.Single().Op == HotCardOpKind.GainEnergy, "energy stays available independently of draw");
            var alias = Operation("N:AlternativeEnergy");
            check(ChaosHotCompiler.TryCompile(Card(alias), false, out var aliasProgram, out _) &&
                aliasProgram.Ops.SequenceEqual(e.Ops) && aliasProgram.Magic == e.Magic &&
                ChaosHotCompiler.IsManualOnly(Card(alias)), "a newly installed structured template uses the existing energy instruction");
            var exhaust = Operation("C:whenThisCardExhausted") with { CardTargetSlot = "thisCard" };
            var linked = alias with { Parameters = new Dictionary<string, int> { ["triggerIndex"] = 0 } };
            check(ChaosOperationCatalog.IsSimpleExhaustPayload([exhaust, linked], 1) &&
                ChaosHotCompiler.TryCompile(Card(exhaust) with { Operations = [exhaust, linked] }, false, out _, out _),
                "the same energy template remains a supported payload under a reviewed exhaust trigger");
            check(!ChaosHotCompiler.TryCompile(Card(draw), false, out _, out _) && !ChaosHotCompiler.IsManualOnly(Card(draw)),
                "a new draw side effect is conservatively excluded");
            foreach (var invalid in new[] {
                block with { Template = "R:DamageUpWhenDrawn" }, block with { Template = "foreign:unregistered" },
                block with { RuntimeSpec = block.RuntimeSpec! with { Flags = ["unknown_callback"] } },
                block with { RuntimeSpec = block.RuntimeSpec! with { Trigger = new("turn_end", "combat") } },
                block with { RuntimeSpec = block.RuntimeSpec! with { DestinationZone = "hand" } },
                block with { RuntimeSpec = block.RuntimeSpec! with { Values = [new("block", 5), new("draw", 1)] } },
                block with { DerivativeId = "soul" }, block with { Parameters = new Dictionary<string, int> { ["future"] = 1 } }
            })
                check(!ChaosHotCompiler.TryCompile(Card(invalid), false, out _, out _) && !ChaosHotCompiler.IsManualOnly(Card(invalid)),
                    "an unexplained field or execution route cannot borrow the Block handler");
            return;
        }
        if (scenario == "draw-command")
        {
            check(ChaosHotCompiler.TryCompile(Card(block), false, out var b, out _) && b.Ops.Single().Op == HotCardOpKind.GainBlock &&
                ChaosHotCompiler.TryCompile(Card(Operation("N:E")), false, out var e, out _) && e.Ops.Single().Op == HotCardOpKind.GainEnergy,
                "a code-only change to AA draw leaves the Block and energy branches usable");
            var draw = Card(Operation("N:Draw"));
            DirectCoverageChecks.CheckImmediate(draw, scenario, check);
            return;
        }
        if (scenario is "energy-literal" or "energy-state")
        {
            DirectCoverageChecks.CheckImmediate(Card(Operation("N:E")), scenario, check);
            return;
        }
        if (scenario == "block-modifier")
        {
            check(!ChaosHotCompiler.TryCompile(Card(block), false, out _, out _) &&
                ChaosHotCompiler.TryCompile(Card(Operation("N:E")), false, out _, out _), "unknown block helper behavior is confined to Block");
            return;
        }
        if (scenario is "draw-callback" or "draw-selector")
        {
            var mixed = Card(block) with { Operations = [block, Operation("N:Draw"), Operation("N:E")] };
            check(!ChaosHotCompiler.TryCompile(mixed, false, out _, out _) && !ChaosHotCompiler.IsManualOnly(mixed),
                "unmodeled code after the awaited draw rejects the entire composed card");
            check(ChaosHotCompiler.TryCompile(Card(block), false, out _, out _) &&
                ChaosHotCompiler.TryCompile(Card(Operation("N:E")), false, out _, out _), "an unknown draw callback leaves other command paths usable");
            return;
        }
        check(ChaosHotCompiler.TryCompile(Card(block), false, out var compiled, out _) &&
            compiled.Ops.Single().Op == HotCardOpKind.GainBlock && compiled.Block == block.RuntimeSpec!.Values.Single().BaseValue,
            "Block still executes using the installed catalog amount");
        var damage = Operation("T:D");
        var passive = Operation("R:DamageUpWhenDrawn");
        if (scenario == "draw-hook") CallbackRouteChecks.CheckDraw(-1,check);
        bool damageSupported = scenario != "catalog";
        bool passiveSupported = scenario is "rebuilt" or "draw-hook";
        check(ChaosOperationCatalog.HasExactOnPlayShape(damage) == damageSupported &&
            ChaosHotCompiler.TryCompile(Card(damage), false, out _, out _) == damageSupported &&
            ChaosHotCompiler.IsManualOnly(Card(damage)) == damageSupported, "direct effect follows the reviewed target and flags");
        check(ChaosOperationCatalog.IsKnown(passive) == passiveSupported &&
            ChaosHotCompiler.TryCompile(Card(passive), false, out _, out _) == passiveSupported &&
            ChaosHotCompiler.IsManualOnly(Card(passive)) == passiveSupported, "draw listener follows its reviewed shape and hook");
    }

    private static void CatalogData(ref IReadOnlyList<ComponentAtom> __result) =>
        __result = __result.Select(a =>
        {
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(a);
            ChangedCatalog(a,ref spec);
            return a with { RuntimeSpec = spec };
        }).ToArray();

    private static void ImmediateData(ref IReadOnlyList<ComponentAtom> __result)
    {
        AddedEnergyTemplate(ref __result);
        __result = __result.Select(a =>
        {
            var spec = OperationRuntimeSpecCompiler.GetOrCompile(a);
            ChangedImmediateCatalog(a,ref spec);
            return a with { RuntimeSpec = spec };
        }).ToArray();
    }

    private static void ChangedCatalog(ComponentAtom atom, ref OperationRuntimeSpec __result)
    {
        if (atom.Template is "T:D" or "R:DamageUpWhenDrawn")
            __result = __result with { Flags = [.. __result.Flags, "future_side_effect"] };
        if (atom.Template == "N:B")
            __result = __result with { Values = __result.Values.Select(v => v with { BaseValue = 17 }).ToArray() };
    }

    private static IEnumerable<CodeInstruction> ReadEnergyFromOwner(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int call = code.FindIndex(i => i.operand is System.Reflection.MethodInfo { Name: "GainEnergy" });
        int convert = code.FindLastIndex(call, i => i.operand is System.Reflection.MethodInfo { Name: "op_Implicit" });
        var owner = code.GetRange(convert + 1, call - convert - 1).Select(i => new CodeInstruction(i.opcode, i.operand)).ToList();
        owner[0].labels.AddRange(code[convert - 2].labels);
        var state = AccessTools.PropertyGetter(typeof(MegaCrit.Sts2.Core.Entities.Players.Player), "PlayerCombatState");
        owner.Add(new(System.Reflection.Emit.OpCodes.Callvirt, state));
        owner.Add(new(System.Reflection.Emit.OpCodes.Callvirt, AccessTools.PropertyGetter(state.ReturnType, "Energy")));
        code.RemoveRange(convert - 2, 2);
        code.InsertRange(convert - 2, owner);
        return code;
    }

    private static void ChangedModifier(ref decimal __result) => __result += 3;

    private static void SelectorCallback() => throw new InvalidOperationException("A compilation probe must never run this callback");

    private static IEnumerable<CodeInstruction> InsertSelectorCallback(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int start = code.FindIndex(i => i.Is(System.Reflection.Emit.OpCodes.Ldstr, "draw_cards")) - 1;
        var callback = CodeInstruction.Call(typeof(CatalogCompatibilityChecks), nameof(SelectorCallback));
        callback.MoveLabelsFrom(code[start]);
        code.Insert(start, callback);
        return code;
    }

    private static void ChangedImmediateCatalog(ComponentAtom atom, ref OperationRuntimeSpec __result)
    {
        if (atom.Template == "N:Draw")
            __result = __result with { Flags = [.. __result.Flags, "future_draw_side_effect"] };
        if (atom.Template is "N:B" or "N:E" or "N:AlternativeEnergy")
            __result = __result with {
                Flags = __result.Flags.Where(f => f != "scalable_reward_wording").ToArray(),
                Values = __result.Values.Select(v => v with { BaseValue = atom.Template == "N:B" ? 17 : 4 }).ToArray()
            };
    }

    private static void AddedEnergyTemplate(ref IReadOnlyList<ComponentAtom> __result)
    {
        if (__result.FirstOrDefault(a => a.Template == "N:E") is { } energy)
            __result = [.. __result, energy with { Template = "N:AlternativeEnergy", RuntimeSpec = OperationRuntimeSpecCompiler.GetOrCompile(energy) }];
    }

    internal static void WriteContract(string directory)
    {
        Directory.CreateDirectory(directory);
        var atoms = Enum.GetValues<GeneratedCharacter>().SelectMany(c => CharacterComponentCatalogs.Get(c).Atoms)
            .ToArray();
        File.WriteAllLines(Path.Combine(directory,"EffectCallbacks.tsv"),ChaosCallbackRoutes.ReferenceHookInventory());
        var unique = atoms.DistinctBy(a => (a.Template, a.Scope, a.RequiresSingleTarget, a.CardReference,
            Layout: ChaosEffectOperands.Describe(OperationRuntimeSpecCompiler.GetOrCompile(a))));
        File.WriteAllLines(Path.Combine(directory, "EffectPrograms.tsv"),
            unique.SelectMany(ChaosEffectContract.ReferencePrograms).Distinct().Order(StringComparer.Ordinal));
        string[] methods = ["Card.OnPlay", "Executor.Play", "Executor.ExecuteWithResolvedTarget", "Card.OperationAmount", "Executor.ApplyBlockModifiers",
            "Generator.WithDerivativeReference", "Generator.AddExplicitFixedValue", "Generator.WithFixedValue",
            "Generator.AsSelectedExhaust", "Generator.GeneratedHandSelection", "Melody.WithMask"];
        File.WriteAllLines(Path.Combine(directory, "EffectMethods.tsv"), methods.Concat(ChaosCallbackRoutes.AuxiliaryRoots).Distinct().Order(StringComparer.Ordinal)
            .Select(name => name + "\t" + ChaosEffectContract.MethodDigest(name)));
    }

    internal static void WriteFixtures(string directory)
    {
        var module = typeof(ChaosCardModel).Module;
        var image = File.ReadAllBytes(module.FullyQualifiedName);
        int UniqueOffset(byte[] bytes)
        {
            int offset = image.AsSpan().IndexOf(bytes);
            if (offset < 0 || image.AsSpan(offset + 1).IndexOf(bytes) >= 0)
                throw new InvalidDataException("Expected a unique fixture patch location");
            return offset;
        }
        void Save(string variant)
        {
            var path = Directory.CreateDirectory(Path.Combine(directory, variant));
            // Never overwrite a dependency or a previously generated fixture.
            using var output = new FileStream(Path.Combine(path.FullName, "AutoAnthony.dll"), FileMode.CreateNew);
            output.Write(image);
        }
        Guid.NewGuid().ToByteArray().CopyTo(image, UniqueOffset(module.ModuleVersionId.ToByteArray()));
        Save("rebuilt");
        var common = AccessTools.AsyncMoveNext(AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredCommon"));
        var body = common.GetMethodBody()!.GetILAsByteArray()!;
        var drawCall = PatchProcessor.GetOriginalInstructions(common).Single(i =>
            i.operand is System.Reflection.MethodInfo { Name: "Draw" } m && m.DeclaringType == typeof(MegaCrit.Sts2.Core.Commands.CardPileCmd));
        // Change only Draw(..., fromHandDraw: false) to true, retaining all catalog metadata.
        // The game's Draw is a MemberRef in the AA module, not its MethodDef token in sts2.
        int mode = Enumerable.Range(0, body.Length - 5).Single(i => body[i] == 0x16 &&
            body[i + 1] == (byte)drawCall.opcode.Value && body[i + 5] == 0x0a &&
            Equals(module.ResolveMethod(BitConverter.ToInt32(body, i + 2)), drawCall.operand));
        int modeOffset = UniqueOffset(body) + mode;
        image[modeOffset] = 0x17;
        Save("draw-command");
        image[modeOffset] = 0x16;
        int bodyOffset = UniqueOffset(body);
        var spill = common.DeclaringType!.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => f.FieldType.Name == "ChaosExecutionState" && f.Name.StartsWith("<>7__"));
        byte[] cleanup = [0x02, 0x14, 0x7d, .. BitConverter.GetBytes(spill.MetadataToken)];
        int tail = body.AsSpan(mode).IndexOf(cleanup) + mode;
        if (tail < mode) throw new InvalidDataException("Missing draw continuation cleanup");
        var callback = module.Assembly.GetTypes().SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            .First(m => m.ReturnType == typeof(void) && !m.ContainsGenericParameters && !m.IsAbstract && m.GetParameters().Length == 0);
        byte[] withCallback = [0x28, .. BitConverter.GetBytes(callback.MetadataToken), 0, 0];
        withCallback.CopyTo(image, bodyOffset + tail);
        Save("draw-callback");
        cleanup.CopyTo(image, bodyOffset + tail);
        var gain = PatchProcessor.GetOriginalInstructions(common).Single(i => i.operand is System.Reflection.MethodInfo { Name: "GainEnergy" });
        int gainCall = Enumerable.Range(0, body.Length - 5).Single(i => body[i] == 0x28 && body[i+4] == 0x0a &&
            Equals(module.ResolveMethod(BitConverter.ToInt32(body,i+1)), gain.operand));
        var amountField = common.DeclaringType.GetField("amount")!;
        byte[] loadAmount = [0x02, 0x7b, .. BitConverter.GetBytes(amountField.MetadataToken)];
        int energyAmount = body.AsSpan(0, gainCall).LastIndexOf(loadAmount);
        if (energyAmount < 0) throw new InvalidDataException("Missing energy argument");
        new byte[] { 0x1f, 7, 0, 0, 0, 0 }.CopyTo(image, bodyOffset + energyAmount);
        Save("energy-literal");
        loadAmount.CopyTo(image, bodyOffset + energyAmount);
        var props = AccessTools.Method(typeof(ChaosOperationExecutor), "BlockPropsForCardEffect").GetMethodBody()!.GetILAsByteArray()!;
        int move = Array.IndexOf(props, (byte)0x1e);
        if (move < 0) throw new InvalidDataException("Missing powered Block return");
        int blockMode = UniqueOffset(props) + move;
        image[blockMode] = 0x1a; // return Unpowered for played skills too.
        Save("block-props");
        image[blockMode] = 0x1e;
        var method = typeof(ChaosCardModel).GetMethod("AfterCardDrawn")!;
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        // Change just the draw-growth arithmetic from addition to subtraction, with valid IL.
        var instructions = PatchProcessor.GetOriginalInstructions(method);
        var index = instructions.FindIndex(i => i.Calls(AccessTools.PropertySetter(typeof(ChaosCardModel), "ExtraDamage")));
        if (index < 1 || instructions[index - 1].opcode != System.Reflection.Emit.OpCodes.Add)
            throw new InvalidDataException("Draw-growth instruction no longer matches the fixture");
        var setter = BitConverter.GetBytes(((System.Reflection.MethodInfo)instructions[index].operand).MetadataToken);
        byte[] sequence = [0x58, (byte)instructions[index].opcode.Value, .. setter];
        int add = il.AsSpan().IndexOf(sequence);
        if (add < 0 || il.AsSpan(add + 1).IndexOf(sequence) >= 0) throw new InvalidDataException("Ambiguous draw-growth arithmetic");
        image[UniqueOffset(il) + add] = 0x59;
        Save("draw-hook");
    }
}
