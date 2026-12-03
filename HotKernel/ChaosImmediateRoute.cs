using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AutoAnthony;
using ChaosCardGenerator;
using CombatSolver.HotKernel;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace AutoAnthonyCombatSolverBridge.HotKernel;

// The operands are taken from the reached AA call, including generic power types and damage properties.
internal sealed record ChaosImmediateRoute(HotCardOpKind Kind, int? Literal, bool CurrentEnergy,
    bool FromHandDraw = false, int BlockModes = 0, DirectTarget Target = DirectTarget.Self,
    ValueProp? DamageProps = null, HotPowerId Power = HotPowerId.None, bool Negative = false, bool CurrentVulnerable = false)
{
    internal ChaosDirectStep? Bind(GeneratedCardType type, DirectValue supplied, bool triggered,
        Func<HotPowerId,ushort>? ensurePower = null)
    {
        var value = CurrentEnergy ? default : Literal.HasValue ? new DirectValue(Literal.Value) : supplied;
        if (Power != HotPowerId.None)
        {
            ushort id = ensurePower?.Invoke(Power) ?? (ushort)Power;
            if (id == 0 || id > short.MaxValue) return null;
            bool dynamic = Negative && (CurrentEnergy || value.EnergyX || value.StarX);
            if (Negative && !dynamic) value = new(-value.Value);
            return new(DirectKind.Power, value, Target: Target, Variant: CurrentVulnerable ? "vulnerable_double" : dynamic ? "negative_x" : "",
                Native: new(Kind, HotCardOpFlags.UseCardMagic, (short)id), NativeScalar: !CurrentEnergy && !Negative && !CurrentVulnerable,
                GateOnly: Literal.HasValue || CurrentEnergy, ReadCurrentEnergy: CurrentEnergy);
        }
        bool? unpowered = Kind == HotCardOpKind.GainBlock ? (BlockModes & (1 << BlockIndex(type, triggered))) != 0 : null;
        var flags = unpowered.HasValue ? HotCardOpFlags.UseCardBlock : default;
        if (unpowered == true) flags |= HotCardOpFlags.Unpowered;
        // Stock Draw bytecode always passes false. The direct instruction calls the same engine with the decoded flag.
        var kind = Target == DirectTarget.Selected ? DirectKind.LoseTargetHp : unpowered.HasValue ? DirectKind.Block : DirectKind.Native;
        bool nativeDamage = DamageProps is not { } props || Target == DirectTarget.Self &&
            !props.IsPoweredAttack() && props.HasFlag(ValueProp.Unblockable);
        return new(kind, value, Target: Target, Native: new(Kind, flags), DamageProps: DamageProps,
            NativeScalar: nativeDamage && !FromHandDraw && !CurrentEnergy && unpowered != true,
            GateOnly: Literal.HasValue || CurrentEnergy, ReadCurrentEnergy: CurrentEnergy, FromHandDraw: FromHandDraw, UnpoweredBlock: unpowered);
    }

    private static int BlockIndex(GeneratedCardType type, bool triggered) => (type switch
    {
        GeneratedCardType.Attack => 0, GeneratedCardType.Skill => 1, GeneratedCardType.Power => 2,
        _ => throw new InvalidDataException("Unknown block source type")
    }) + (triggered ? 3 : 0);

    internal static ChaosImmediateRoute? ReadInstalled(string opcode, string variant, string target, string? selfRoute)
    {
        try
        {
            if (Harmony.GetPatchInfo(AccessTools.Method(typeof(ChaosOperationExecutor), "StructuredSelfPowerRoute"))?.Owners.Count > 0)
                return null;
            var self = Decoder.For("TryExecuteStructuredSelfPower");
            var common = Decoder.For("TryExecuteStructuredCommon");
            common.SelectCase(opcode, variant, selfRoute != null);
            var route = self.ReadSelfPower(selfRoute);
            route ??= common.Read(opcode, variant, target);
            return route.Literal.HasValue || route.CurrentEnergy || ChaosEffectContract.MethodMatches("Card.OperationAmount") ? route : null;
        }
        catch (Exception) { return null; } // An unrecognized path excludes only the selected command.
    }

    private sealed class Decoder
    {
        private readonly List<CodeInstruction> code;
        private readonly Dictionary<Label, int> labels = [];
        private readonly Type machine;
        private int pc;
        private int stateSlot;
        private FieldInfo stateField = null!;
        private CodeInstruction Next => code[pc++];
        private static void Need(bool valid) { if (!valid) throw new InvalidDataException("Unrecognized AA command path"); }
        internal static Decoder For(string name)
        {
            var wrapper = AccessTools.Method(typeof(ChaosOperationExecutor), name);
            var body = AccessTools.AsyncMoveNext(wrapper);
            Need(Harmony.GetPatchInfo(wrapper)?.Owners.Count is null or 0);
            var patches = Harmony.GetPatchInfo(body);
            Need(patches == null || patches.Prefixes.Count + patches.Postfixes.Count + patches.Finalizers.Count == 0);
            return new(PatchProcessor.GetCurrentInstructions(body), body.DeclaringType!);
        }
        private Decoder(List<CodeInstruction> code, Type machine)
        {
            this.machine = machine;
            this.code = [];
            foreach (var ins in code)
            {
                foreach (var label in ins.labels) labels.Add(label, this.code.Count);
                if (ins.opcode != OpCodes.Nop) this.code.Add(ins);
            }
        }
        private void Op(OpCode expected) => Need(Next.opcode == expected);
        private void Call(Type type, string name)
        {
            var ins = Next;
            Need((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) &&
                ins.operand is MethodInfo m && m.DeclaringType == type && m.Name == name);
        }
        private FieldInfo Field(OpCode op, Type owner, Type? type = null, string? name = null)
        {
            var ins = Next;
            var field = ins.operand as FieldInfo;
            Need(ins.opcode == op && field != null && field.DeclaringType == owner &&
                (type == null || field.FieldType == type) && (name == null || field.Name == name));
            return field!;
        }
        private FieldInfo Argument(string name, Type? type = null)
        {
            Op(OpCodes.Ldarg_0);
            return Field(OpCodes.Ldfld, machine, type, name);
        }
        private void Card()
        {
            Op(OpCodes.Ldarg_0);
            var field = Field(OpCodes.Ldfld, machine);
            if (field.FieldType == typeof(ChaosCardModel)) { Need(field.Name == "card"); return; }
            Need(field.FieldType.DeclaringType == typeof(ChaosOperationExecutor) && field.FieldType.IsDefined(typeof(CompilerGeneratedAttribute)));
            Field(OpCodes.Ldfld, field.FieldType, typeof(ChaosCardModel), "card");
        }
        private void Owner() { Card(); Call(typeof(CardModel), "get_Owner"); }
        private void CreatureOwner() { Owner(); Call(typeof(Player), "get_Creature"); }
        private void Triggered() { var state = Argument("state"); Call(state.FieldType, "get_IsTriggered"); }
        private int Constant()
        {
            var ins = Next;
            Need(ins.LoadsConstant() && ins.opcode != OpCodes.Ldc_I8 && ins.opcode != OpCodes.Ldc_R4 && ins.opcode != OpCodes.Ldc_R8);
            if (ins.operand != null) return Convert.ToInt32(ins.operand);
            return ins.opcode.Value - OpCodes.Ldc_I4_0.Value;
        }
        private int StoreLocal() { var ins = Next; Need(ins.IsStloc()); return ins.LocalIndex(); }
        private void Local(int slot, bool address = false)
        {
            var ins = Next;
            Need((address ? ins.opcode == OpCodes.Ldloca || ins.opcode == OpCodes.Ldloca_S : ins.IsLdloc()) && ins.LocalIndex() == slot);
        }
        private int Branch(OpCode longOp, OpCode shortOp)
        {
            var ins = Next; Need(ins.opcode == longOp || ins.opcode == shortOp);
            return labels[(Label)ins.operand];
        }

        private (int? Literal, bool CurrentEnergy) Amount()
        {
            if (code[pc].LoadsConstant())
            {
                int n = Constant(); Need(n >= 0); return (n, false);
            }
            if (code[pc + 1].operand is FieldInfo { Name: "amount" })
            {
                Argument("amount", typeof(int)); return (null, false);
            }
            Owner();
            Call(typeof(Player), "get_PlayerCombatState");
            Call(AccessTools.PropertyGetter(typeof(Player), "PlayerCombatState").ReturnType, "get_Energy");
            return (null, true);
        }
        private void DecimalAmount() => Need(Next.Calls(AccessTools.Method(typeof(decimal), "op_Implicit", [typeof(int)])));

        private void Start()
        {
            Op(OpCodes.Ldarg_0); stateField = Field(OpCodes.Ldfld, machine, typeof(int)); stateSlot = StoreLocal();
            Local(stateSlot); Op(OpCodes.Switch);
        }
        internal void SelectCase(string opcode, string variant, bool selfHandled)
        {
            Start();
            Op(OpCodes.Ldarg_0);
            var ctor = Next;
            var closure = ((ConstructorInfo)ctor.operand).DeclaringType!;
            Need(ctor.opcode == OpCodes.Newobj && closure.DeclaringType == typeof(ChaosOperationExecutor) && closure.IsDefined(typeof(CompilerGeneratedAttribute)));
            var capture = Field(OpCodes.Stfld, machine, closure);
            void Closure() { Op(OpCodes.Ldarg_0); Need(Field(OpCodes.Ldfld, machine) == capture); }
            void Spec() { Closure(); Field(OpCodes.Ldfld, closure, typeof(OperationRuntimeSpec), "spec"); }
            foreach (var (name, type) in new[] { ("spec",typeof(OperationRuntimeSpec)), ("card",typeof(ChaosCardModel)) })
            {
                Closure(); Argument(name,type); Field(OpCodes.Stfld, closure, type, name);
            }
            Card(); Argument("choiceContext"); Argument("cardPlay"); Argument("state"); Spec(); Argument("amount", typeof(int));
            var selfPower = AccessTools.Method(typeof(ChaosOperationExecutor), "TryExecuteStructuredSelfPower");
            Await(selfPower);
            int dispatch = Branch(OpCodes.Brfalse, OpCodes.Brfalse_S);
            if (selfHandled) { Success(); return; }
            pc = dispatch;
            Spec(); Call(typeof(OperationRuntimeSpec), "get_Opcode");
            var locals = new Dictionary<int,object> { [StoreLocal()] = opcode };
            Spec(); Call(typeof(OperationRuntimeSpec), "get_Variant"); locals[StoreLocal()] = variant;
            Dispatch(locals, variant);
        }
        private void Dispatch(Dictionary<int,object> locals, string variant)
        {
            // Evaluate only the compiler's string switch, with concrete inputs and forward-only control flow.
            // This also accounts for a changed entry target or additional work inside a matching guard.
            var stack = new Stack<object>();
            while (true)
            {
                int start = pc;
                var ins = Next;
                var op = ins.opcode;
                if (ins.IsLdloc()) stack.Push(locals[ins.LocalIndex()]);
                else if (ins.IsStloc()) locals[ins.LocalIndex()] = stack.Pop();
                else if (op == OpCodes.Ldstr) stack.Push((string)ins.operand);
                else if (ins.LoadsConstant()) { pc--; stack.Push(Constant()); }
                else if (op == OpCodes.Sub) { int b = (int)stack.Pop(); stack.Push((int)stack.Pop() - b); }
                else if (ins.Calls(AccessTools.PropertyGetter(typeof(string), "Length"))) stack.Push(((string)stack.Pop()).Length);
                else if (ins.Calls(AccessTools.PropertyGetter(typeof(string), "Chars")))
                { int index = (int)stack.Pop(); stack.Push((int)((string)stack.Pop())[index]); }
                else if (ins.Calls(AccessTools.Method(typeof(string), "op_Equality")))
                    stack.Push(Equals(stack.Pop(), stack.Pop()) ? 1 : 0);
                else if (op == OpCodes.Switch)
                {
                    int index = (int)stack.Pop(); var targets = (Label[])ins.operand;
                    if ((uint)index < targets.Length) pc = labels[targets[index]];
                }
                else
                {
                    bool take;
                    if (op == OpCodes.Br || op == OpCodes.Br_S) take = true;
                    else if (op == OpCodes.Brfalse || op == OpCodes.Brfalse_S) take = Equals(stack.Pop(), 0);
                    else if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S) take = !Equals(stack.Pop(), 0);
                    else if (op == OpCodes.Beq || op == OpCodes.Beq_S) take = Equals(stack.Pop(), stack.Pop());
                    else if (op == OpCodes.Bgt || op == OpCodes.Bgt_S)
                    { int b = (int)stack.Pop(); take = (int)stack.Pop() > b; }
                    else if (op == OpCodes.Bgt_Un || op == OpCodes.Bgt_Un_S)
                    { uint b = (uint)(int)stack.Pop(); take = (uint)(int)stack.Pop() > b; }
                    else throw new InvalidDataException("Unsupported effect selector");
                    if (take) pc = labels[(Label)ins.operand];
                }
                Need(pc > start);
                if ((op == OpCodes.Brtrue || op == OpCodes.Brtrue_S) && pc != start + 1 &&
                    code[start-1].Calls(AccessTools.Method(typeof(string), "op_Equality")) && code[start-2].Is(OpCodes.Ldstr, variant))
                    break;
            }
            Need(stack.Count == 0);
        }

        internal ChaosImmediateRoute? ReadSelfPower(string? route)
        {
            Start();
            Argument("spec", typeof(OperationRuntimeSpec));
            Call(typeof(ChaosOperationExecutor), "StructuredSelfPowerRoute");
            int slot = StoreLocal(); Local(slot);
            int dispatch = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            if (route == null) { Success(false); return null; }
            pc = dispatch;
            Dispatch(new() { [slot] = route }, route);
            return ReadPower(DirectTarget.Self);
        }

        // The target and variant checks in the selected case can still change the reached command.
        private bool IsSpecRead() => code[pc].opcode == OpCodes.Ldarg_0 && code[pc+1].operand is FieldInfo capture &&
            (capture.FieldType == typeof(OperationRuntimeSpec) || code[pc+2].operand is FieldInfo { Name: "spec" });
        private void SpecGuard(string property, string actual)
        {
            Op(OpCodes.Ldarg_0);
            var field = Field(OpCodes.Ldfld, machine);
            if (field.FieldType != typeof(OperationRuntimeSpec))
            {
                Need(field.FieldType.DeclaringType == typeof(ChaosOperationExecutor) && field.FieldType.IsDefined(typeof(CompilerGeneratedAttribute)));
                Field(OpCodes.Ldfld, field.FieldType, typeof(OperationRuntimeSpec), "spec");
            }
            else Need(field.Name == "spec");
            Call(typeof(OperationRuntimeSpec), "get_" + property);
            var expected = Next; Need(expected.opcode == OpCodes.Ldstr);
            Call(typeof(string), "op_Equality");
            int other = Branch(OpCodes.Brfalse, OpCodes.Brfalse_S);
            Need(other >= pc);
            if (!Equals(expected.operand, actual)) pc = other;
        }

        private int SelectedTarget()
        {
            var state = Argument("state");
            Call(state.FieldType, "get_Target"); Op(OpCodes.Dup);
            int merge = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Op(OpCodes.Pop); Argument("cardPlay", typeof(CardPlay)); Call(typeof(CardPlay), "get_Target");
            Need(merge == pc); return StoreLocal();
        }
        private int AllEnemies()
        {
            Card(); Call(typeof(CardModel), "get_CombatState"); Op(OpCodes.Dup);
            int fromCard = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Op(OpCodes.Pop); CreatureOwner(); Call(typeof(Creature), "get_CombatState"); Need(fromCard == pc);
            Op(OpCodes.Dup); int hasState = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Op(OpCodes.Pop); Op(OpCodes.Ldnull); int merge = Branch(OpCodes.Br, OpCodes.Br_S);
            Need(pc == hasState);
            Call(AccessTools.PropertyGetter(typeof(CardModel), "CombatState").ReturnType, "get_HittableEnemies");
            Need(pc == merge); Op(OpCodes.Dup); int hasList = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Op(OpCodes.Pop); Need(Next.Calls(typeof(Array).GetMethod("Empty")!.MakeGenericMethod(typeof(Creature))));
            Need(pc == hasList); return StoreLocal();
        }

        private ChaosImmediateRoute ReadDamage(string target)
        {
            SpecGuard("Target", target);
            bool self = target == "self";
            int slot = -1, skip = -1;
            if (!self)
            {
                slot = SelectedTarget(); Local(slot); skip = Branch(OpCodes.Brfalse, OpCodes.Brfalse_S);
            }
            Argument("choiceContext", typeof(PlayerChoiceContext));
            if (self) CreatureOwner(); else Local(slot);
            var (literal, energy) = Amount(); DecimalAmount();
            var props = (ValueProp)Constant();
            Need((props & ~(ValueProp.Move | ValueProp.Unpowered | ValueProp.Unblockable)) == 0);
            if (!self) CreatureOwner();
            Card(); Argument("cardPlay", typeof(CardPlay));
            Type[] signature = self ? [typeof(PlayerChoiceContext), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(CardModel), typeof(CardPlay)] :
                [typeof(PlayerChoiceContext), typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay)];
            Await(AccessTools.Method(typeof(CreatureCmd), "Damage", signature)); Op(OpCodes.Pop);
            if (self) pc = Branch(OpCodes.Br, OpCodes.Br_S);
            else Need(pc == skip);
            Success();
            return new(HotCardOpKind.LoseHp, literal, energy, Target: self ? DirectTarget.Self : DirectTarget.Selected, DamageProps: props);
        }

        // The single-creature overload is awaited inside a foreach for all-enemy stat changes.
        // Its result must lead back to the same enumerator's MoveNext and then leave through Dispose.
        private ChaosImmediateRoute ReadEnemyLoop(int enemies)
        {
            Op(OpCodes.Ldarg_0); Local(enemies); Call(typeof(IEnumerable<Creature>), "GetEnumerator");
            var iterator = Field(OpCodes.Stfld, machine, typeof(IEnumerator<Creature>));
            void Iterator() { Op(OpCodes.Ldarg_0); Need(Field(OpCodes.Ldfld, machine) == iterator); }
            int resumeEntry = pc;
            Local(stateSlot); int awaitState = Constant();
            int resumeBody = Branch(OpCodes.Beq, OpCodes.Beq_S);
            int advance = Branch(OpCodes.Br, OpCodes.Br_S);
            int current = pc; Iterator(); Call(typeof(IEnumerator<Creature>), "get_Current"); int item = StoreLocal();
            var route = PowerCommand(DirectTarget.All, item, (awaitState, resumeEntry, resumeBody));
            Need(pc == advance); Iterator(); Call(typeof(System.Collections.IEnumerator), "MoveNext");
            Need(Branch(OpCodes.Brtrue, OpCodes.Brtrue_S) == current);
            int cleanup = Branch(OpCodes.Leave, OpCodes.Leave_S);
            Local(stateSlot); Need(Constant() == 0); int done = Branch(OpCodes.Bge, OpCodes.Bge_S);
            Iterator(); Need(Branch(OpCodes.Brfalse, OpCodes.Brfalse_S) == done);
            Iterator(); Call(typeof(IDisposable), "Dispose"); Need(done == pc); Op(OpCodes.Endfinally);
            Need(cleanup == pc); Op(OpCodes.Ldarg_0); Op(OpCodes.Ldnull); Need(Field(OpCodes.Stfld, machine) == iterator);
            EndPower(); return route;
        }

        private ChaosImmediateRoute ReadPower(DirectTarget target, int slot = -1)
        {
            if (target == DirectTarget.All && code[pc].opcode == OpCodes.Ldarg_0 && code[pc+1].IsLdloc())
                return ReadEnemyLoop(slot);
            var route = PowerCommand(target, slot, null);
            EndPower(); return route;
        }

        private ChaosImmediateRoute PowerCommand(DirectTarget target, int slot, (int State, int Entry, int Body)? loop, int vulnerableAmount = -1)
        {
            Argument("choiceContext", typeof(PlayerChoiceContext));
            if (target == DirectTarget.Self) CreatureOwner(); else Local(slot);
            int? literal; bool energy = false, negative = false;
            if (vulnerableAmount >= 0) { Local(vulnerableAmount); DecimalAmount(); literal = 1; }
            else if (code[pc].Is(OpCodes.Ldsfld, typeof(decimal).GetField(nameof(decimal.One)))) { pc++; literal = 1; }
            else
            {
                (literal, energy) = Amount();
                if (code[pc].opcode == OpCodes.Neg) { pc++; negative = true; }
                DecimalAmount();
            }
            CreatureOwner(); Card(); Need(Constant() == 0);
            var command = code[pc].operand as MethodInfo;
            Need(command is { IsGenericMethod: true, Name: "Apply" } && command.DeclaringType == typeof(PowerCmd));
            var model = command!.GetGenericArguments().Single();
            Need(model.Assembly == typeof(PowerModel).Assembly && model.Namespace == "MegaCrit.Sts2.Core.Models.Powers" &&
                model.IsSubclassOf(typeof(PowerModel)));
            Need(Enum.TryParse<HotPowerId>(model.Name, out var power) && power != HotPowerId.None);
            Type[] parameters = [typeof(PlayerChoiceContext), target == DirectTarget.All && loop == null ? typeof(IEnumerable<Creature>) : typeof(Creature),
                typeof(decimal), typeof(Creature), typeof(CardModel), typeof(bool)];
            Need(command.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters));
            Await(command, loop); Op(OpCodes.Pop);
            return new(target switch { DirectTarget.Self => HotCardOpKind.ApplyPowerSelf, DirectTarget.All => HotCardOpKind.ApplyPowerAllEnemies,
                _ => HotCardOpKind.ApplyPowerTarget }, literal, energy, Target: target, Power: power, Negative: negative,
                CurrentVulnerable: vulnerableAmount >= 0);
        }

        private void EndPower()
        {
            if (code[pc].opcode == OpCodes.Br || code[pc].opcode == OpCodes.Br_S)
            {
                int next = Branch(OpCodes.Br, OpCodes.Br_S); Need(next >= pc); pc = next;
            }
            Success();
        }

        internal ChaosImmediateRoute Read(string opcode, string variant, string target)
        {
            int? literal;
            bool energy;
            if (variant == "next_turn") return ReadPower(DirectTarget.Self);
            if (opcode == "apply_power")
            {
                if (target == "self")
                {
                    SpecGuard("Target", target);
                    return ReadPower(DirectTarget.Self);
                }
                bool fromCurrent = variant == "vulnerable_double";
                if (!fromCurrent) SpecGuard("Target", target);
                bool all = target == "all_enemies";
                int targetSlot = all ? AllEnemies() : SelectedTarget();
                if (!all)
                {
                    Local(targetSlot); int present = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
                    Success(); pc = present;
                }
                if (fromCurrent)
                {
                    Local(targetSlot);
                    var get = code[pc].operand as MethodInfo;
                    Need(get is { IsGenericMethod: true, Name: "GetPower", DeclaringType: { } t } && t == typeof(Creature) &&
                        get.GetParameters().Length == 0 && get.GetGenericArguments().Single() == typeof(MegaCrit.Sts2.Core.Models.Powers.VulnerablePower));
                    Need(Next.Calls(get!)); Op(OpCodes.Dup); int has = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
                    Op(OpCodes.Pop); Need(Constant() == 0); int stackValue = Branch(OpCodes.Br, OpCodes.Br_S);
                    Need(pc == has); Call(typeof(PowerModel), "get_Amount"); Need(pc == stackValue);
                    int amount = StoreLocal(); Local(amount); Need(Constant() == 0);
                    int end = Branch(OpCodes.Ble, OpCodes.Ble_S);
                    var route = PowerCommand(DirectTarget.Selected, targetSlot, null, amount);
                    Need(pc == end); Success(); return route;
                }
                while (IsSpecRead()) SpecGuard("Variant", variant);
                return ReadPower(all ? DirectTarget.All : DirectTarget.Selected, targetSlot);
            }
            if (opcode == "lose_hp") return ReadDamage(target);
            if (opcode == "heal")
            {
                CreatureOwner(); (literal, energy) = Amount(); DecimalAmount();
                Need(Constant() is 0 or 1); // playAnim only controls the game's presentation.
                Await(AccessTools.Method(typeof(CreatureCmd), "Heal", [typeof(Creature), typeof(decimal), typeof(bool)]));
                Success(); return new(HotCardOpKind.Heal, literal, energy);
            }
            if (opcode == "draw_cards")
            {
                Op(OpCodes.Ldarg_0);
                var state = Argument("state");
                var spill = Field(OpCodes.Stfld, machine, state.FieldType);
                Need(spill != state);
                Argument("choiceContext");
                (literal, energy) = Amount(); DecimalAmount(); Owner();
                int mode = Constant(); Need(mode is 0 or 1);
                Await(AccessTools.Method(typeof(CardPileCmd), "Draw", [AccessTools.Field(machine,"choiceContext").FieldType, typeof(decimal), typeof(Player), typeof(bool)]));
                int drawn = StoreLocal();
                Op(OpCodes.Ldarg_0); Need(Field(OpCodes.Ldfld, machine) == spill);
                Local(drawn); Call(state.FieldType, "set_LastDrawnCards");
                Op(OpCodes.Ldarg_0); Op(OpCodes.Ldnull); Need(Field(OpCodes.Stfld, machine) == spill);
                Success();
                return new(HotCardOpKind.Draw, literal, energy, FromHandDraw: mode == 1);
            }
            if (opcode is "gain_energy" or "gain_stars")
            {
                (literal, energy) = Amount(); DecimalAmount(); Owner();
                var call = code[pc].operand as MethodInfo;
                Need(call?.Name is "GainEnergy" or "GainStars");
                Await(AccessTools.Method(typeof(PlayerCmd), call!.Name, [typeof(decimal), typeof(Player)]));
                Success();
                return new(call.Name == "GainEnergy" ? HotCardOpKind.GainEnergy : HotCardOpKind.GainStars, literal, energy);
            }
            Card(); (literal, energy) = Amount(); Argument("operationIndex", typeof(int));
            var stateType = Argument("state").FieldType;
            Call(stateType, "get_Target"); Call(typeof(ChaosOperationExecutor), "ApplyBlockModifiers");
            var modifier = AccessTools.Method(typeof(ChaosOperationExecutor), "ApplyBlockModifiers");
            Need(Harmony.GetPatchInfo(modifier)?.Owners.Count is null or 0 && ChaosEffectContract.MethodMatches("Executor.ApplyBlockModifiers"));
            int block = StoreLocal();
            Card(); Call(typeof(CardModel), "get_Type"); Triggered();
            var props = (MethodInfo)code[pc].operand;
            Call(typeof(ChaosOperationExecutor), "BlockPropsForCardEffect");
            int modeSlot = StoreLocal();
            Triggered();
            int noPlay = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Argument("cardPlay", typeof(CardPlay));
            int merge = Branch(OpCodes.Br, OpCodes.Br_S);
            Need(noPlay == pc); Op(OpCodes.Ldnull); Need(merge == pc);
            int play = StoreLocal();
            Owner(); Call(typeof(Player), "get_Creature"); Local(block); Local(modeSlot); Local(play);
            Need(Constant() == 0);
            Await(AccessTools.Method(typeof(CreatureCmd), "GainBlock", [AccessTools.PropertyGetter(typeof(Player), "Creature").ReturnType,
                typeof(decimal), typeof(ValueProp), typeof(CardPlay), typeof(bool)]));
            Op(OpCodes.Pop); Success();
            return new(HotCardOpKind.GainBlock, literal, energy, BlockModes: ReadBlockModes(props));
        }

        // Verify both paths of a single await, including its resume entry. Unknown work before or after the command is rejected.
        private void Await(MethodInfo command, (int State, int Entry, int Body)? loop = null)
        {
            Need(command != null && Next.Calls(command));
            var task = command!.ReturnType;
            Call(task, "GetAwaiter");
            var awaiter = task.GetMethod("GetAwaiter", Type.EmptyTypes)!.ReturnType;
            int slot = StoreLocal(); Local(slot, true); Call(awaiter, "get_IsCompleted");
            int join = Branch(OpCodes.Brtrue, OpCodes.Brtrue_S);
            Op(OpCodes.Ldarg_0); int resume = Constant(); Op(OpCodes.Dup); Need(StoreLocal() == stateSlot);
            var state = Field(OpCodes.Stfld, machine, typeof(int));
            Need(state == stateField);
            Op(OpCodes.Ldarg_0); Local(slot); var saved = Field(OpCodes.Stfld, machine, awaiter);
            Op(OpCodes.Ldarg_0); var builder = Field(OpCodes.Ldflda, machine, typeof(AsyncTaskMethodBuilder<bool>));
            Local(slot, true); Op(OpCodes.Ldarg_0); Call(builder.FieldType, "AwaitUnsafeOnCompleted");
            int exit = Branch(OpCodes.Leave, OpCodes.Leave_S); Need(code[exit].opcode == OpCodes.Ret);
            var table = (Label[])code.First(i => i.opcode == OpCodes.Switch).operand;
            if (loop is { } dispatch)
                Need(resume == dispatch.State && labels[table[resume]] == dispatch.Entry && pc == dispatch.Body);
            else Need(labels[table[resume]] == pc);
            Op(OpCodes.Ldarg_0); Need(Field(OpCodes.Ldfld, machine) == saved && StoreLocal() == slot);
            Op(OpCodes.Ldarg_0); Need(Field(OpCodes.Ldflda, machine) == saved && Next.Is(OpCodes.Initobj, awaiter));
            Op(OpCodes.Ldarg_0); Need(Constant() == -1); Op(OpCodes.Dup);
            Need(StoreLocal() == stateSlot && Field(OpCodes.Stfld, machine) == state && pc == join);
            Local(slot, true); Call(awaiter, "GetResult");
        }
        private void Success(bool resultValue = true)
        {
            Need(Constant() == (resultValue ? 1 : 0));
            int result = StoreLocal();
            pc = Branch(OpCodes.Leave, OpCodes.Leave_S);
            Op(OpCodes.Ldarg_0); Need(Constant() == -2 && Field(OpCodes.Stfld, machine, typeof(int)) == stateField);
            while (code[pc].opcode == OpCodes.Ldarg_0 && code[pc+1].opcode == OpCodes.Ldnull)
            {
                pc += 2; Field(OpCodes.Stfld, machine);
            }
            Op(OpCodes.Ldarg_0); Field(OpCodes.Ldflda, machine, typeof(AsyncTaskMethodBuilder<bool>));
            Local(result); Call(typeof(AsyncTaskMethodBuilder<bool>), "SetResult"); Op(OpCodes.Ret);
        }

        private static int ReadBlockModes(MethodInfo helper)
        {
            // Only evaluate a side-effect-free decision over the two enum/bool inputs. Calls, writes and loops are opaque.
            var instructions = PatchProcessor.GetOriginalInstructions(helper);
            Need(Harmony.GetPatchInfo(helper)?.Owners.Count is null or 0);
            for (int i = 0; i < instructions.Count; i++)
            {
                var ins = instructions[i]; var op = ins.opcode;
                if (ins.operand is Label target && op.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch)
                    Need(instructions.FindIndex(x => x.labels.Contains(target)) > i);
                else Need(ins.LoadsConstant() || op == OpCodes.Ldarg_0 || op == OpCodes.Ldarg_1 || op == OpCodes.Ceq ||
                    op == OpCodes.Or || op == OpCodes.And || op == OpCodes.Xor || op == OpCodes.Ret || op == OpCodes.Nop);
            }
            var get = helper.CreateDelegate<Func<CardType,bool,ValueProp>>();
            int modes = 0;
            foreach (var (type, generated) in new[] { (CardType.Attack, GeneratedCardType.Attack), (CardType.Skill, GeneratedCardType.Skill),
                         (CardType.Power, GeneratedCardType.Power) })
                foreach (bool triggered in new[] { false, true })
                {
                    var props = get(type, triggered);
                    Need(props is ValueProp.Move or ValueProp.Unpowered);
                    if (props == ValueProp.Unpowered) modes |= 1 << BlockIndex(generated, triggered);
                }
            return modes;
        }
    }
}
