using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AutoAnthonyCombatSolverBridge.Bootstrap;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

// Specialize the installed executor's IL with the identity of the operation being compiled.
// Unknown game state forks both ways. Each reachable command, continuation, handler and
// AA helper contributes to the digest compared with the independently reviewed reference.
internal static class ChaosDispatchRoutes
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static readonly Type Executor = typeof(ChaosOperationExecutor);
    private static readonly Regex Ordinal = new(@"(>d__|DisplayClass)\d+", RegexOptions.CultureInvariant);
    private static string Normalize(string value) => Ordinal.Replace(value, "$1#");
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool Dispatcher(MethodBase m) => m.DeclaringType == Executor &&
        (m.Name.StartsWith("Execute", StringComparison.Ordinal) || m.Name.StartsWith("TryExecute", StringComparison.Ordinal));
    private static readonly ConcurrentDictionary<MemberInfo,string> Names = new();
    private static string Name(MemberInfo member) => Names.GetOrAdd(member, static m => Normalize(m is Type t ?
        t.Assembly.GetName().Name + ":" + t : m.DeclaringType?.Assembly.GetName().Name + ":" + m.DeclaringType + "::" + m));

    internal static bool TryFingerprint(string member, GeneratorOperation op, out string digest)
    {
        digest = "";
        try
        {
            if (!member.StartsWith("Executor.", StringComparison.Ordinal) || op.RuntimeSpec == null) return false;
            bool structuredEntry = member == "Executor.StructuredEntry";
            var method = Executor.GetMethod(structuredEntry ? "Execute" : member[9..], Declared);
            if (method == null || !Dispatcher(method)) return false;
            var read = new Reader(op, structuredEntry);
            digest = read.Route(method, method.GetParameters().Select(p => p.Name switch
            {
                "operation" when p.ParameterType == typeof(GeneratorOperation) => (object?)Symbol.Operation,
                "spec" when p.ParameterType == typeof(OperationRuntimeSpec) => Symbol.Spec,
                "card" when p.ParameterType == typeof(ChaosCardModel) => Symbol.Card,
                "index" or "operationIndex" when p.ParameterType == typeof(int) => Symbol.Index,
                _ => null
            }).ToArray());
            return true;
        }
        catch (Exception) { return false; }
    }

    // null is an unknown abstract value. A known IL null and the reviewed operation
    // have separate identities, so a read from a different operation cannot be folded.
    private enum Symbol { Null, Machine, Operation, Spec, Card, Index, Generated, Operations, Producers, CommonTask, CommonAwaiter, AwaiterAddress }
    private sealed record Closure(Type Type);
    private readonly record struct FieldKey(object Owner, FieldInfo Field);
    private sealed class Frame(Frame? source = null, bool resume = false)
    {
        internal readonly List<object?> Stack = source == null || resume ? [] : new(source.Stack);
        internal readonly Dictionary<int,object> Locals = source == null || resume ? [] : new(source.Locals);
        internal readonly Dictionary<FieldKey,object> Fields = source == null ? [] : new(source.Fields);
        internal bool Merge(Frame source)
        {
            if (Stack.Count != source.Stack.Count) throw new InvalidDataException("Invalid IL stack merge");
            bool changed = false;
            for (int i = 0; i < Stack.Count; i++)
                if (Stack[i] != null && !Equals(Stack[i], source.Stack[i])) { Stack[i] = null; changed = true; }
            return Forget(Locals,source.Locals) | Forget(Fields,source.Fields) | changed;
        }
        private static bool Forget<T>(Dictionary<T,object> map, Dictionary<T,object> source) where T : notnull
        {
            int before = map.Count;
            foreach (var (key,value) in map)
                if (!source.TryGetValue(key,out var other) || !Equals(value,other)) map.Remove(key);
            return map.Count != before;
        }
        internal object? Pop() { int i = Stack.Count-1; var v = Stack[i]; Stack.RemoveAt(i); return v; }
        internal void Push(object? value) => Stack.Add(value);
        internal static void Store<T>(Dictionary<T,object> map,T key,object? v) where T : notnull
        { if (v == null) map.Remove(key); else map[key] = v; }
    }

    private sealed record Handler(int Start, int End, int Target, ExceptionBlock Block);
    private sealed class Body
    {
        internal readonly List<CodeInstruction> Code;
        internal readonly string?[] Operands;
        internal readonly IList<LocalVariableInfo> Locals;
        internal readonly Dictionary<Label,int> Labels = [];
        internal readonly HashSet<int> Starts = [0];
        internal readonly List<Handler> Handlers = [];
        internal Body(MethodBase method)
        {
            var patches = Harmony.GetPatchInfo(method);
            if (patches?.Prefixes.Count > 0 || patches?.Postfixes.Count > 0 || patches?.Finalizers.Count > 0)
                throw new InvalidDataException("Opaque patched dispatch");
            Locals = method.GetMethodBody()!.LocalVariables;
            Code = patches?.Transpilers.Count > 0 ? PatchProcessor.GetCurrentInstructions(method) : PatchProcessor.GetOriginalInstructions(method);
            Operands = new string?[Code.Count];
            var regions = new Stack<(int Start,int End)>();
            for (int i=0; i<Code.Count; i++)
            {
                var ins = Code[i];
                foreach (var label in ins.labels) { Labels.Add(label,i); Starts.Add(i); }
                foreach (var block in ins.blocks)
                {
                    if (block.blockType == ExceptionBlockType.BeginExceptionBlock) regions.Push((i,-1));
                    else if (block.blockType == ExceptionBlockType.EndExceptionBlock) regions.Pop();
                    else
                    {
                        if (block.blockType == ExceptionBlockType.BeginExceptFilterBlock) throw new InvalidDataException("Opaque exception filter");
                        var region = regions.Pop();
                        if (region.End < 0) region.End = i;
                        regions.Push(region);
                        Handlers.Add(new(region.Start,region.End,i,block));
                    }
                    Starts.Add(i);
                }
                if (ins.opcode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Throw or FlowControl.Return)
                    Starts.Add(i+1);
            }
            if (regions.Count != 0) throw new InvalidDataException("Invalid exception region");
        }
    }

    private static readonly ConcurrentDictionary<MethodBase,Body> Bodies = new();
    private sealed record Helper(string Digest, MethodBase[] Calls);
    private static readonly ConcurrentDictionary<MethodBase,Helper> Helpers = new();
    private sealed record ClosureDigest(string Hash, HashSet<MethodBase> Dependencies);
    private static readonly ConcurrentDictionary<MethodBase,ClosureDigest> Closures = new();

    // A callee which receives other cards or an unknown operation cannot inherit the root's
    // selector assumptions. Include its entire transitive AA implementation, once per process.
    private static ClosureDigest OpaqueClosure(MethodBase root) => Closures.GetOrAdd(root, static key => Trace([key], false));

    // Share the parsed IL, never the live patch decision. Only named contract roots
    // defer dispatcher bodies to the operation-specific control flow proof below.
    internal static string MethodDigest(MethodInfo[] roots) => Trace(roots, true).Hash;

    private static ClosureDigest Trace(MethodBase[] roots, bool contract)
    {
        var seen = new HashSet<MethodBase>();
        var pending = new Stack<MethodBase>(roots);
        var parts = new List<string>();
        while (pending.TryPop(out var method))
        {
            if (!seen.Add(method)) continue;
            if (contract && Harmony.GetPatchInfo(method)?.Owners.Count > 0 && !ChaosEvokeText.IsOwnLookupPatch(method))
                throw new InvalidDataException($"Patched opaque dependency {method.DeclaringType}.{method.Name}");
            var helper = Helpers.GetOrAdd(method, static m =>
            {
                var calls = new HashSet<MethodBase>();
                var hash = BehaviorContract.Fingerprint(m, Normalize, called =>
                {
                    // Generic instantiations can recursively construct other generic types.
                    if (called is MethodInfo { IsGenericMethod: true } generic) called = generic.GetGenericMethodDefinition();
                    if (called.DeclaringType?.IsConstructedGenericType == true)
                        called = called.Module.ResolveMethod(called.MetadataToken)!;
                    calls.Add(called);
                }, field =>
                {
                    if (field.IsStatic && field.DeclaringType?.TypeInitializer is { } initializer)
                        calls.Add(initializer.DeclaringType!.IsConstructedGenericType ?
                            initializer.Module.ResolveMethod(initializer.MetadataToken)! : initializer);
                });
                if (m.GetCustomAttribute<StateMachineAttribute>() is { } sm)
                {
                    foreach (var next in sm.StateMachineType.GetMethods(Declared))
                        if (next.Name is "MoveNext" or "Dispose" || next.Name.EndsWith(".Dispose",StringComparison.Ordinal)) calls.Add(next);
                }
                return new(Name(m) + "=" + hash,calls.ToArray());
            });
            parts.Add(helper.Digest);
            foreach (var target in helper.Calls)
            {
                if (contract && target.DeclaringType == Executor && target.Name is "Play" or "ExecuteWithResolvedTarget" or "Execute" or "TryExecuteStructuredCommon" or
                    "TryExecuteStructuredDamage" or "ExecuteOriginalOperation" or "ExecuteFoolOperation" or "ExecuteIndependent" or
                    "ExecuteColorlessOperation" or "ExecuteDefectOperation" or "ExecuteNecrobinderOperation" or "ExecuteRegentOperation") continue;
                pending.Push(target);
            }
        }
        parts.Sort(StringComparer.Ordinal);
        return new(Hash(string.Join('\n',parts)),seen);
    }

    private sealed class Reader(GeneratorOperation operation, bool entryOnly)
    {
        private readonly bool EntryOnly = entryOnly;
        private readonly HashSet<MethodBase> patched = Harmony.GetAllPatchedMethods()
            .Where(m => m.Module == Executor.Module && Harmony.GetPatchInfo(m)?.Owners.Count > 0 && !ChaosEvokeText.IsOwnLookupPatch(m)).ToHashSet();
        private string Opaque(MethodBase method)
        {
            var closure = OpaqueClosure(method);
            foreach (var dependency in patched)
                if (closure.Dependencies.Contains(dependency))
                    throw new InvalidDataException($"Opaque patched helper {dependency.DeclaringType?.Name}.{dependency.Name}");
            return closure.Hash;
        }
        private readonly HashSet<MethodBase> active = [];
        private readonly Dictionary<(MethodBase,string),string> known = [];
        internal string Route(MethodInfo wrapper, object?[] arguments)
        {
            if (wrapper.GetCustomAttribute<AsyncStateMachineAttribute>() is not { } sm) return Opaque(wrapper);
            string key = string.Join('|', arguments.Select(v => v is null ? "?" : v.GetType().Name + ":" + v));
            if (known.TryGetValue((wrapper,key),out var saved)) return saved;
            if (!active.Add(wrapper)) return Opaque(wrapper);
            if (Harmony.GetPatchInfo(wrapper)?.Owners.Count > 0) throw new InvalidDataException("Opaque async entry");
            var move = sm.StateMachineType.GetMethod("MoveNext", Declared)!;
            var initial = new Frame();
            var state = sm.StateMachineType.GetField("<>1__state", Declared) ?? throw new InvalidDataException("Missing async state");
            initial.Fields[new(Symbol.Machine,state)] = -1;
            var parameters = wrapper.GetParameters();
            for (int i=0; i<parameters.Length; i++)
                if (arguments[i] != null && sm.StateMachineType.GetField(parameters[i].Name!,Declared) is { } field)
                    initial.Fields[new(Symbol.Machine,field)] = arguments[i]!;
            var extra = new HashSet<string>(StringComparer.Ordinal);
            string entry = BehaviorContract.Fingerprint(wrapper, Normalize, called => extra.Add(Opaque(called)));
            var path = new Path(this,move,state,initial, extra);
            string value = Hash(entry + "\n" + path.Digest());
            active.Remove(wrapper);
            return known[(wrapper,key)] = value;
        }

        private sealed class Path(Reader reader, MethodInfo method, FieldInfo state, Frame initial, HashSet<string> helpers)
        {
            private readonly Body body = reader.patched.Contains(method) ? new(method) : Bodies.GetOrAdd(method,m => new(m));
            private readonly Dictionary<(int Pc,int Resume),Frame> input = [];
            private readonly Queue<(int Pc,int Resume)> queue = [];
            private readonly HashSet<int> reached = [];
            private readonly HashSet<int> stateConstants = [];
            private readonly Dictionary<int, HashSet<(int Resume,int Target)>> observations = [];
            private readonly HashSet<int> unknownSwitch = [];
            private bool consumedCommon;
            private readonly Dictionary<int,SortedSet<string>> calls = [];
            private void CallAt(int pc, string value)
            {
                if (!calls.TryGetValue(pc,out var dependencies)) calls[pc] = dependencies = new(StringComparer.Ordinal);
                dependencies.Add(value);
            }
            private readonly HashSet<(int Source,int Handler)> exceptions = [];
            private void Enqueue(int pc,int resume,Frame f)
            {
                if (pc < 0 || pc >= body.Code.Count) throw new InvalidDataException("Invalid IL target");
                var key = (pc,resume);
                if (!input.TryGetValue(key,out var previous)) input[key] = new(f);
                else if (!previous.Merge(f)) return;
                queue.Enqueue(key);
            }
            private void Edge(int from,int to,int resume,Frame f)
            {
                if (!observations.TryGetValue(from,out var seen)) observations[from] = seen = [];
                seen.Add((resume,to));
                Enqueue(to,resume,f);
            }
            internal string Digest()
            {
                Enqueue(0,-1,initial);
                while (queue.TryDequeue(out var key))
                {
                    var frame = new Frame(input[key]);
                    int resume = key.Resume;
                    for (int i=key.Pc; ; i++)
                    {
                        reached.Add(i);
                        foreach (var h in body.Handlers)
                            if (i >= h.Start && i < h.End && exceptions.Add((key.Pc,h.Target)))
                            {
                                // Locals/fields can be modified by any throwing instruction in this region.
                                var handler = new Frame();
                                if (h.Block.blockType == ExceptionBlockType.BeginCatchBlock) handler.Push(null);
                                Enqueue(h.Target,int.MinValue,handler);
                            }
                        var ins = body.Code[i]; var op = ins.opcode;
                        if (op == OpCodes.Switch)
                        {
                            var selector = frame.Pop();
                            var labels = (Label[])ins.operand;
                            if (selector is int n) Edge(i,(uint)n < labels.Length ? body.Labels[labels[n]] : i+1,resume,frame);
                            else
                            {
                                unknownSwitch.Add(i);
                                foreach (var label in labels) Edge(i,body.Labels[label],resume,frame);
                                Edge(i,i+1,resume,frame);
                            }
                            break;
                        }
                        if (op.FlowControl == FlowControl.Cond_Branch)
                        {
                            bool? take = Condition(op,frame);
                            if (take != false) Edge(i,body.Labels[(Label)ins.operand],resume,frame);
                            if (take != true) Edge(i,i+1,resume,frame);
                            break;
                        }
                        if (op.FlowControl == FlowControl.Branch)
                        {
                            if (op == OpCodes.Leave || op == OpCodes.Leave_S) frame.Stack.Clear();
                            Edge(i,body.Labels[(Label)ins.operand],resume,frame); break;
                        }
                        if (op.FlowControl is FlowControl.Throw or FlowControl.Return) break;
                        Step(i,ins,frame, ref resume);
                        if (body.Starts.Contains(i+1)) { Enqueue(i+1,resume,frame); break; }
                    }
                }
                if (reader.EntryOnly && !consumedCommon) throw new InvalidDataException("No validated structured handoff");
                return Render();
            }
            private void Step(int pc, CodeInstruction ins, Frame f, ref int resume)
            {
                var op = ins.opcode;
                if (ins.operand is FieldInfo { IsStatic: true } fieldRead && fieldRead.Module == method.Module &&
                    fieldRead.DeclaringType?.TypeInitializer is { } initialize)
                    CallAt(pc, reader.Opaque(initialize));
                if (reader.EntryOnly && op == OpCodes.Ldsfld && ins.operand is FieldInfo producers &&
                    producers.DeclaringType == Executor && producers.Name == "SimpleHandDerivativeProducerTemplates" &&
                    producers.FieldType == typeof(HashSet<string>))
                { f.Push(Symbol.Producers); return; }
                if (op == OpCodes.Nop) return;
                if (op == OpCodes.Ldarg_0) { f.Push(Symbol.Machine); return; }
                if (op == OpCodes.Ldstr) { f.Push(ins.operand); return; }
                if (op == OpCodes.Ldnull) { f.Push(Symbol.Null); return; }
                if (Integer(ins) is int n) { f.Push(n); return; }
                if (op == OpCodes.Dup) { f.Push(f.Stack[^1]); return; }
                if (ins.IsStloc()) { Frame.Store(f.Locals,ins.LocalIndex(),f.Pop()); return; }
                if (op == OpCodes.Ldloca || op == OpCodes.Ldloca_S)
                {
                    int slot = ins.LocalIndex();
                    if (Equals(f.Locals.GetValueOrDefault(slot),Symbol.CommonAwaiter)) f.Push(Symbol.AwaiterAddress);
                    else { f.Locals.Remove(slot); f.Push(null); }
                    return;
                }
                if (ins.IsLdloc()) { f.Push(f.Locals.GetValueOrDefault(ins.LocalIndex())); return; }
                if (op == OpCodes.Ldfld || op == OpCodes.Ldflda)
                {
                    var owner = f.Pop(); object? value = null;
                    if (owner != null)
                    {
                        var key = new FieldKey(owner,(FieldInfo)ins.operand);
                        if (op == OpCodes.Ldflda) f.Fields.Remove(key);
                        else value = f.Fields.GetValueOrDefault(key);
                    }
                    f.Push(value); return;
                }
                if (op == OpCodes.Stfld)
                {
                    var value = f.Pop(); var owner = f.Pop();
                    var field = (FieldInfo)ins.operand;
                    if (owner is Symbol.Machine or Closure) Frame.Store(f.Fields,new(owner,field),value);
                    if (Equals(owner,Symbol.Machine) && field == state && value is int s)
                    {
                        resume = s;
                        if (s >= 0 && pc>=3 && body.Code[pc-1].IsStloc() && body.Code[pc-2].opcode == OpCodes.Dup &&
                            Integer(body.Code[pc-3]) == s) stateConstants.Add(pc-3);
                    }
                    return;
                }
                if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
                {
                    var target = (MethodBase)ins.operand;
                    var args = new object?[target.GetParameters().Length];
                    for (int j=args.Length-1; j>=0; j--) args[j] = f.Pop();
                    var instance = op == OpCodes.Newobj || target.IsStatic ? null : f.Pop();
                    if (reader.EntryOnly && Dispatcher(target))
                    {
                        // The caller has independently decoded this command and both paths of its successful await.
                        if (target.Name != "TryExecuteStructuredCommon" || target is not MethodInfo { ReturnType: var returnType } ||
                            returnType != typeof(Task<bool>) || args is not [Symbol.Card, Symbol.Index, _, _, _, Symbol.Spec, _])
                            throw new InvalidDataException("Another native route can intercept the structured command");
                        f.Push(Symbol.CommonTask);
                        return;
                    }
                    if (reader.EntryOnly && Equals(instance,Symbol.AwaiterAddress) && target.DeclaringType == typeof(TaskAwaiter<bool>) &&
                        target.Name == "GetResult") consumedCommon = true;
                    if (target.Module == method.Module)
                    {
                        if (Dispatcher(target) && target is MethodInfo nested && args.Any(v => v is Symbol.Spec or Symbol.Operation or Symbol.Index))
                            CallAt(pc, reader.Route(nested,args));
                        else CallAt(pc, reader.Opaque(target));
                    }
                    if (target.DeclaringType?.Namespace == "System.Runtime.CompilerServices" &&
                        target.Name is "AwaitUnsafeOnCompleted" or "AwaitOnCompleted")
                    {
                        if (f.Fields.GetValueOrDefault(new(Symbol.Machine,state)) is not int id || id < 0)
                            throw new InvalidDataException("Unknown async continuation");
                        Edge(pc,0,id,new(f,resume:true));
                    }
                    if (op == OpCodes.Newobj)
                        f.Push(target.DeclaringType?.IsDefined(typeof(CompilerGeneratedAttribute)) == true ? new Closure(target.DeclaringType) : null);
                    else if (target is MethodInfo m && m.ReturnType != typeof(void)) f.Push(reader.Call(m,instance,args));
                    return;
                }
                if (ins.operand is MethodBase pointer && pointer.Module == method.Module) CallAt(pc, reader.Opaque(pointer));
                if (op == OpCodes.Ceq || op == OpCodes.Sub || op == OpCodes.Add || op == OpCodes.And || op == OpCodes.Or ||
                    op == OpCodes.Xor || op == OpCodes.Cgt_Un || op == OpCodes.Cgt || op == OpCodes.Clt || op == OpCodes.Clt_Un)
                {
                    var right = f.Pop(); var left = f.Pop();
                    if (left is int a && right is int b)
                        f.Push(op.Name switch { "ceq"=>a==b?1:0, "sub"=>a-b, "add"=>a+b, "and"=>a&b,"or"=>a|b,"xor"=>a^b,
                            "cgt.un"=>(uint)a>(uint)b?1:0,"clt.un"=>(uint)a<(uint)b?1:0,"cgt"=>a>b?1:0,_=>a<b?1:0 });
                    else if (op == OpCodes.Ceq && (Equals(left,Symbol.Null) || Equals(right,Symbol.Null)) && left != null && right != null)
                        f.Push(Equals(left,right)?1:0);
                    else f.Push(null);
                    return;
                }
                int pops = StackCount(op.StackBehaviourPop.ToString());
                for (int j=0; j<pops;j++) f.Pop();
                int pushes = StackCount(op.StackBehaviourPush.ToString());
                for (int j=0; j<pushes;j++) f.Push(null);
            }

            private static int StackCount(string behavior) => behavior switch
            {
                "Pop0" or "Push0" => 0, "Varpop" or "Varpush" => throw new InvalidDataException("Opaque IL stack effect"),
                _ => 1 + behavior.Count(c=>c=='_')
            };

            private string Render()
            {
                var order = reached.Order().ToArray();
                var ids = new Dictionary<int,int>(order.Length);
                for (int i = 0; i < order.Length; i++) ids.Add(order[i], i);
                var locals = new Dictionary<int,int>();
                var fields = new Dictionary<FieldInfo,int>();
                var states = new Dictionary<int,int>();
                foreach (int pc in stateConstants.Order()) Slot(states,Integer(body.Code[pc])!.Value);
                int ResumeId(int id) => id < 0 ? id : states.GetValueOrDefault(id,id);
                var result = new StringBuilder();
                foreach (int i in order)
                {
                    var ins = body.Code[i]; var op = ins.opcode;
                    string item;
                    if (ins.IsStloc() || ins.IsLdloc() || op == OpCodes.Ldloca || op == OpCodes.Ldloca_S)
                    {
                        int n = ins.LocalIndex();
                        var local = body.Locals[n];
                        item = (ins.IsStloc()?"store ":op == OpCodes.Ldloca || op == OpCodes.Ldloca_S ? "address " : "load ") +
                            Slot(locals,n) + " " + Name(local.LocalType) + " " + local.IsPinned;
                    }
                    else if (Integer(ins) is int literal)
                        item = stateConstants.Contains(i) ? "resume " + Slot(states,literal) : "int " + literal.ToString(CultureInfo.InvariantCulture);
                    else if (ins.operand is Label or Label[])
                    {
                        var destinations = observations[i].Select(edge => edge.Target).ToHashSet();
                        // Retain order for any unresolved branch or switch: redirecting two real cases must change the digest.
                        var successors = ins.operand is Label l ? new[] {body.Labels[l],i+1} :
                            ((Label[])ins.operand).Select(x=>body.Labels[x]).Append(i+1).ToArray();
                        item = op.Name!.Replace(".s","",StringComparison.Ordinal) + " " +
                            (op == OpCodes.Switch && !unknownSwitch.Contains(i) ? "" :
                                string.Join(",",successors.Where(destinations.Contains).Select(x=>ids[x])));
                    }
                    else if (ins.operand is FieldInfo field && field.Name.StartsWith("<",StringComparison.Ordinal))
                        item = op.Name + " spill " + Slot(fields,field) + " " + Name(field.FieldType);
                    else item = body.Operands[i] ??= op.Name + " " + (ins.operand is MemberInfo mi ? Name(mi) :
                        ins.operand is IFormattable fmt ? fmt.ToString(null,CultureInfo.InvariantCulture) : ins.operand?.ToString());
                    result.Append(item.Length).Append(':').Append(item);
                    if (observations.TryGetValue(i,out var seen))
                        foreach (var pair in seen.Select(x=>(Resume:ResumeId(x.Resume),Target:ids[x.Target])).Order())
                            result.Append(" edge ").Append(pair.Resume).Append('>').Append(pair.Target);
                    if (calls.TryGetValue(i,out var dependencies)) result.Append(" callee ").AppendJoin(',',dependencies);
                    foreach (var h in body.Handlers)
                        if (i >= h.Start && i < h.End) result.Append(" handler ").Append(h.Block.blockType).Append(' ').Append(h.Block.catchType).Append(' ').Append(ids[h.Target]);
                    result.Append('\n');
                }
                foreach (var h in helpers.Order(StringComparer.Ordinal)) result.Append(h).Append('\n');
                return result.ToString();
            }
            private static int Slot<T>(Dictionary<T,int> slots,T key) where T:notnull =>
                slots.TryGetValue(key,out int n) ? n : slots[key] = slots.Count;
            private static int? Integer(CodeInstruction ins)
            {
                if (ins.opcode == OpCodes.Ldc_I4 || ins.opcode == OpCodes.Ldc_I4_S) return Convert.ToInt32(ins.operand,CultureInfo.InvariantCulture);
                int n = ins.opcode.Value - OpCodes.Ldc_I4_0.Value;
                return n is >= -1 and <= 8 ? n : null;
            }
            private static bool? Condition(OpCode op, Frame f)
            {
                string name = op.Name!.Replace(".s","",StringComparison.Ordinal);
                var right = f.Pop();
                if (name is "brtrue" or "brfalse")
                {
                    bool? truth = right switch { null=>null, Symbol.Null=>false, int n=>n!=0, Symbol.Index=>null, _=>true };
                    return name=="brtrue" ? truth : !truth;
                }
                var left = f.Pop();
                if (left is not int a || right is not int b) return null;
                return name switch { "beq"=>a==b, "bne.un"=>a!=b, "bgt"=>a>b, "blt"=>a<b, "bge"=>a>=b, "ble"=>a<=b,
                    "bgt.un"=>(uint)a>(uint)b, "blt.un"=>(uint)a<(uint)b, "bge.un"=>(uint)a>=(uint)b, "ble.un"=>(uint)a<=(uint)b, _=>null };
            }
        }
        private object? Call(MethodInfo m, object? obj, object?[] args)
        {
            var spec = operation.RuntimeSpec!;
            if (EntryOnly)
            {
                if (Equals(obj,Symbol.CommonTask) && m.DeclaringType == typeof(Task<bool>) && m.Name == "GetAwaiter")
                    return Symbol.CommonAwaiter;
                if (Equals(obj,Symbol.AwaiterAddress) && m.DeclaringType == typeof(TaskAwaiter<bool>) && m.Name == "GetResult")
                    return 1;
                if (Equals(obj,Symbol.Producers) && m.DeclaringType == typeof(HashSet<string>) && m.Name == "Contains" && args is [string t])
                    return TableContains("SimpleHandDerivativeProducerTemplates",t) ? 1 : 0;
                if (m.DeclaringType == Executor && m.Name == "RequiresOriginalOperationRoute" && args is [string template])
                    return template.Contains(":Proxy",StringComparison.Ordinal) || TableContains("GeneratedValueProxyTemplates",template) ? 1 : 0;
            }
            if (m.DeclaringType == typeof(GeneratorOperation) && Equals(obj,Symbol.Operation))
                return m.Name switch { "get_Template"=>operation.Template, "get_RuntimeSpec"=>Symbol.Spec, _=>null };
            if (m.DeclaringType == typeof(OperationRuntimeSpec) && Equals(obj,Symbol.Spec))
                return m.Name switch { "get_Opcode"=>spec.Opcode, "get_Variant"=>spec.Variant, "get_Target"=>spec.Target,
                    "get_CardFilter"=>spec.CardFilter,"get_SourceZone"=>spec.SourceZone,"get_DestinationZone"=>spec.DestinationZone,_=>null };
            if (m.DeclaringType == typeof(ChaosCardModel) && Equals(obj,Symbol.Card) && m.Name=="get_Generated") return Symbol.Generated;
            if (m.DeclaringType == typeof(GeneratedCard) && Equals(obj,Symbol.Generated) && m.Name=="get_Operations") return Symbol.Operations;
            if (Equals(obj,Symbol.Operations) && m.Name=="get_Item" && args is [Symbol.Index]) return Symbol.Operation;
            if (m.DeclaringType == Executor && m.Name=="EffectiveRuntimeSpec" && args is [Symbol.Card,Symbol.Index]) return Symbol.Spec;
            if (m.DeclaringType == typeof(OperationRuntimeSpecCompiler) && m.Name=="RequireStructured" && args is [Symbol.Operation]) return Symbol.Spec;
            // The body of this reviewed selector is also included in the dependency digest.
            if (m.DeclaringType == Executor && m.Name=="StructuredSelfPowerRoute" && args is [Symbol.Spec])
                return spec.Opcode=="apply_power" && spec.Target=="self" && spec.Variant is
                    "dexterity_gain" or "dexterity_loss" or "blur" or "doom" or "focus_loss" or "intangible" or "dexterity_gain_this_turn" or
                    "focus_loss_this_turn" or "thorns" or "plating" or "strength" or "strength_this_turn" or "vigor" or "strength_loss" or
                    "strength_loss_this_turn" or "strength_per_target_vulnerable" ? spec.Variant : Symbol.Null;
            if (m.DeclaringType != typeof(string)) return null;
            if (m.Name is "op_Equality" or "op_Inequality" && args.Length==2 &&
                args.All(a=>a is string or Symbol.Null))
                return (Equals(args[0],args[1]) == (m.Name=="op_Equality")) ? 1 : 0;
            if (obj is not string s) return null;
            return (m.Name,args) switch
            {
                ("get_Length",[]) => s.Length,
                ("get_Chars",[int n]) when (uint)n < s.Length => (int)s[n],
                ("StartsWith",[string prefix,(int)StringComparison.Ordinal]) => s.StartsWith(prefix,StringComparison.Ordinal)?1:0,
                ("Contains",[string part,(int)StringComparison.Ordinal]) => s.Contains(part,StringComparison.Ordinal)?1:0,
                ("Substring",[int start,int length]) when start>=0 && length>=0 && start<=s.Length-length => s.Substring(start,length),
                _ => null
            };
        }

        private static bool TableContains(string name, string template)
        {
            if (Executor.GetField(name,Declared)?.GetValue(null) is not HashSet<string> values ||
                !Equals(values.Comparer,StringComparer.Ordinal)) throw new InvalidDataException("Unknown native template table");
            return values.Contains(template);
        }
    }
}
