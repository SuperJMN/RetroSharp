namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class NesRuntimeCompiler
{
    // A and X are both overwritten by a table or queue-room read.
    private const int IndexX = 2, AccumulatorAndX = 1 | IndexX, AllRegisters = AccumulatorAndX | 4;

    private int unitNumber;

    IReadOnlyList<int>? ICallEffects.ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.TryResolve(function, out var resource, program.ResourceDeclarations)
            ? resource.Declaration.RuntimeOperands : null;

    Instruction.CallSummary ICallEffects.SharedEffects(SharedBody body) => builder.MayBankCalls
        ? Instruction.CallSummary.Unknown : Instruction.CallSummary.Reader(AllRegisters);

    Instruction.CallSummary ICallEffects.TableEffects(string label) => Instruction.CallSummary.Reader(AccumulatorAndX);

    Instruction.CallSummary ICallEffects.PrimitiveEffects(TargetIntrinsicOperation? operation) =>
        operation == TargetIntrinsicOperation.ReadCellWriteRoom ? Instruction.CallSummary.Reader(AccumulatorAndX) : Instruction.CallSummary.Unknown;

    private void CompileValues(BlockSyntax block, LocalBindings? frame = null, IReadOnlyDictionary<string, ushort>? bytes = null)
    {
        frame ??= locals;
        var code = new FunctionLowering(program, frame.Access, this).Lower(block, bytes);
        new Selector(this, frame, code).EmitRegion();
    }

    private sealed class Selector : FunctionSelector
    {
        private readonly NesRuntimeCompiler cpu;
        private PrgBuilder builder => cpu.builder;
        private readonly Dictionary<ScalarValue, ushort> indexed = [];
        private readonly Dictionary<ScalarValue, ScalarLocation> locations = [];
        private readonly Dictionary<ScalarValue, string> tables = [];
        private readonly Dictionary<ScalarValue, int> homes;
        private readonly HashSet<int> held;
        private readonly Dictionary<Instruction.ScaledOffset, (ushort Address, int InitializeAt)> offsets;
        private readonly HashSet<ScalarValue> redundant;
        private readonly Stack<int> loops = [];

        public Selector(NesRuntimeCompiler cpu, LocalBindings frame, IReadOnlyList<Instruction> code)
            : base(code, frame, cpu, cpu.userFunctionCallStack, cpu.builder.CreateLabel)
        {
            this.cpu = cpu;
            var costs = new ValueCosts(code);
            homes = cpu.AllocateValues(code, costs, locations, indexed, tables, storage);
            held = HeldIndices(code);
            offsets = AddressValues.Allocate(code, costs, 3, 2,
                slot => cpu.EmitAddress(storage.OffsetSlot($"$offset{cpu.unitNumber}_{slot}")), held, out redundant);
        }

        protected override IDisposable Record(Instruction.Enter enter) =>
            cpu.callRecorder.EnterCall(enter.Function.Name, loops.Count, cpu.ClassifyCallArguments(enter.Function, enter.Site));

        // Include the guard and final store. X replaces two index loads and the RAM update.
        protected override CopyLoop.Costs? CopyCosts => new(22, 16,
            address => (address < 256 ? 256 : cpu.UserStorageRange.Contains(address)
                ? cpu.UserStorageRange.EndExclusive : NesRuntimeMemoryLayout.Ram.EndExclusive) - address);

        protected override void Emit(CopyLoop copy, string fallback)
        {
            var loop = builder.CreateLabel("copy");
            builder.LoadXUnlessHeld(cpu.EmitAddress(copy.Cursor));
            if (copy.GuardedExit is not null)
            {
                if (copy.Backward) builder.CompareXImmediate(copy.Maximum + 1);
                else
                {
                    builder.LoadA(cpu.EmitAddress(copy.Limit));
                    builder.CompareImmediate(copy.Maximum + 1);
                }
                builder.BranchTo(0xB0, fallback);
            }
            var start = builder.StartLoop();
            builder.Label(loop);
            if (copy.Backward) builder.DecrementX();
            builder.LoadAIndexedX(cpu.EmitAddress(copy.Source));
            builder.StoreAIndexedX(cpu.EmitAddress(copy.Destination));
            if (!copy.Backward) builder.IncrementX();
            if (copy.Immediate) builder.CompareXImmediate(copy.Limit);
            else builder.CompareXAbsolute(cpu.EmitAddress(copy.Limit));
            builder.BranchTo(0xD0, loop);
            builder.EndLoop(start);
            builder.StoreX(cpu.EmitAddress(copy.Cursor));
        }

        protected override void Start(BlockLabel block, string? label)
        {
            if (block.OpensLoop) loops.Push(builder.StartLoop());
            if (block.ClosesLoop) builder.EndLoop(loops.Pop());
            builder.Label(label ?? builder.CreateLabel(block.Name));
        }

        protected override void Jump(string label) => builder.JumpAbsolute(label);

        protected override void Emit(Instruction.TableRead lookup)
        {
            if (lookup.Index.Constant is null && RawSlot(lookup.Index) != Accumulator)
            {
                builder.LoadXUnlessHeld(Slot(lookup.Index, false));
            }
            else
            {
                Load(lookup.Index);
                builder.TransferAToX();
            }
            if (!tables.ContainsKey(lookup.Value))
            {
                builder.LdaAbsoluteX(lookup.Table);
                Save(lookup.Value, false);
            }
        }

        protected override void Emit(Instruction.Supply edge)
        {
            // Only the branch to the join can follow this edge. Move its
            // value directly to the home chosen for the continuation.
            if (locations.TryGetValue(edge.Input, out var input) && locations.GetValueOrDefault(edge.Joined) == input) return;
            Load(edge.Input, false);
            Save(edge.Joined, false);
            if (edge.Joined.Word)
            {
                Load(edge.Input, true);
                Save(edge.Joined, true);
            }
        }

        protected override void Emit(Instruction.LoadElement load)
        {
            Element(load.Source, address =>
            {
                if (indexed.ContainsKey(load.Value))
                {
                    indexed[load.Value] = address;
                    return;
                }
                builder.LoadAIndexedX(address);
                Save(load.Value, false);
                if (load.Value.Word)
                {
                    builder.LoadAIndexedX(HighAddress(address));
                    Save(load.Value, true);
                }
            });
        }

        protected override void Emit(Instruction.StoreElement store)
        {
            Element(store.Destination, address =>
            {
                if (store.Update == "+") builder.ClearCarry();
                if (store.Update == "-") builder.SetCarry();
                StoreLane(address, false);
                if (store.Value.Word) StoreLane(HighAddress(address), true);

                void StoreLane(ushort destination, bool high)
                {
                    if (store.Update is { } op)
                    {
                        builder.LoadAIndexedX(destination);
                        Apply(op, store.Value, high);
                    }
                    else
                    {
                        Load(store.Value, high);
                    }
                    builder.StoreAIndexedX(destination);
                }
            });
        }

        protected override void Emit(Instruction.Read read)
        {
            if (redundant.Contains(read.Value) || !homes.ContainsKey(read.Value))
            {
                return;
            }
            builder.LoadA(cpu.EmitAddress(storage.Address(read.Source)));
            Save(read.Value, false);
            if (read.Value.Word)
            {
                builder.LoadA(cpu.EmitAddress(storage.Address(read.Source) + 1));
                Save(read.Value, true);
            }
        }

        protected override void Emit(Instruction.Write write)
        {
            int producer = Index - 1;
            while (producer >= 0 && code[producer] is Instruction.Leave or Instruction.ValidateNarrowing) --producer;
            if (producer >= 0 && code[producer] is not Instruction.Read && code[producer].Result == write.Value &&
                locations.GetValueOrDefault(write.Value) == write.Destination)
            {
                return;
            }
            // A direct store preserves A. Repeated constants, especially
            // clears of consecutive fields, need one load per run.
            int prior = Index - 1;
            while (prior >= 0 && code[prior] is Instruction.ValidateNarrowing) --prior;
            if (write.Value.Constant is not int value || prior < 0 ||
                code[prior] is not Instruction.Write { Value: { Constant: int previous } before } ||
                Part(previous, before.Word) != Part(value, false))
            {
                Load(write.Value);
            }
            builder.StoreA(cpu.EmitAddress(storage.Address(write.Destination)));
            if (write.Value.Word)
            {
                if (write.Value.Constant is not int number || Part(number, false) != Part(number, true))
                {
                    Load(write.Value, true);
                }
                builder.StoreA(cpu.EmitAddress(storage.Address(write.Destination) + 1));
            }
        }

        protected override void Emit(Instruction.Invoke call)
        {
            var label = SdkSubroutineBody.Label(call.Body.Name);
            using (cpu.callRecorder.EnterCall(call.Body.Name, loops.Count,
                cpu.ClassifyCallArguments(call.Body.Function, call.Site), NesUserFunctionEmission.SharedCall, label))
            {
                builder.CallSubroutine(label);
            }
        }

        protected override void Emit(Instruction.Convert cast)
        {
            if (locations.TryGetValue(cast.Value, out var stored) &&
                locations.GetValueOrDefault(cast.To) == stored && cast.To.Word && !cast.Value.Word)
            {
                return;
            }
            if (cast.Value.Constant is null && cast.Value.Word == cast.To.Word &&
                RawSlot(cast.Value) == RawSlot(cast.To) && !locations.ContainsKey(cast.Value))
            {
                return;
            }
            Load(cast.Value, cast.HighByte);
            Save(cast.To, false);
            if (cast.To.Word)
            {
                if (cast.Value.Word)
                {
                    Load(cast.Value, true);
                }
                else if (cast.Value.Signed)
                {
                    cpu.EmitSignExtensionFromA();
                }
                else
                {
                    builder.LoadAImmediate(0);
                }
                Save(cast.To, true);
            }
        }

        protected override void Emit(Instruction.Arithmetic arithmetic)
        {
            cpu.Calculate(arithmetic, Load, Save, Slot);
        }

        protected override void Emit(Instruction.Predicate predicate)
        {
            if (!predicate.Invert && predicate.Left.Constant is null && RawSlot(predicate.Left) != Accumulator &&
                predicate.Right.Constant is int bound &&
                (predicate.Test == Relation.Less ? bound > 0 : bound == 0))
            {
                // k - 1 >= x leaves the desired truth value in carry.
                builder.LoadAImmediate(predicate.Test == Relation.Equal ? 0 : bound - 1);
                builder.Compare(Slot(predicate.Left, false));
                builder.LoadAImmediate(0);
                builder.RotateLeftA();
                Save(predicate.To, false);
                return;
            }
            Load(predicate.Left);
            if (predicate.Test == Relation.Equal)
            {
                if (predicate.Right.Constant is int rhs)
                {
                    if (rhs != 0)
                    {
                        builder.XorImmediate(rhs);
                    }
                }
                else
                {
                    builder.Xor(Slot(predicate.Right, false));
                }
                builder.CompareImmediate(1);
            }
            else if (predicate.Right.Constant is int limit)
            {
                builder.CompareImmediate(limit);
            }
            else
            {
                builder.Compare(Slot(predicate.Right, false));
            }
            builder.LoadAImmediate(0);
            builder.RotateLeftA();
            if (!predicate.Invert)
            {
                builder.XorImmediate(1);
            }
            Save(predicate.To, false);
        }

        protected override void Emit(Instruction.Binary binary)
        {
            if (!binary.To.Word && binary.Right.Constant == 1 && binary.Operator is "+" or "-" &&
                binary.Left.Constant is null && RawSlot(binary.Left) != Accumulator && RawSlot(binary.Left) == RawSlot(binary.To))
            {
                if (binary.Operator == "+")
                {
                    builder.Increment(Slot(binary.Left, false));
                }
                else
                {
                    builder.Decrement(Slot(binary.Left, false));
                }
                return;
            }
            if (binary.Operator == "+")
            {
                builder.ClearCarry();
            }
            if (binary.Operator == "-")
            {
                builder.SetCarry();
            }
            Compute(binary, false);
            if (binary.To.Word)
            {
                Compute(binary, true);
            }
        }

        private void Element(Instruction.Element element, Action<ushort> access)
        {
            var stride = element.Offset.Stride;
            var first = cpu.EmitAddress(storage.Address(element.First));
            if (held.Contains(Index))
            {
                access(first);
                return;
            }
            if (stride == 1 && element.Index.Constant is null && RawSlot(element.Index) != Accumulator)
            {
                var address = Slot(element.Index, false);
                if (address <= 255)
                {
                    builder.LoadXZeroPage((byte)address);
                }
                else
                {
                    builder.LoadXAbsolute(address);
                }
                access(first);
                return;
            }
            if (offsets.TryGetValue(element.Offset, out var saved))
            {
                if (saved.InitializeAt == Index)
                {
                    Load(element.Index);
                    cpu.EmitMultiplyA(stride);
                    builder.StoreA(saved.Address);
                }
                builder.LoadXUnlessHeld(saved.Address);
                access(first);
                return;
            }
            Load(element.Index);
            if (element.Offset.Wide)
            {
                cpu.EmitWideWordAccess(first, access);
                return;
            }
            cpu.EmitMultiplyA(stride);
            builder.TransferAToX();
            access(first);
        }

        protected override void Emit(Instruction.Primitive primitive)
        {
            var call = EvaluatedCall.Materialize(primitive, RawSlot, storage.Address);
            var value = primitive.Value;
            var emitted = value is null ? cpu.TryEmitResourceDeclarationCall(call) || cpu.TryEmitTargetIntrinsic(call)
                : value.Word ? cpu.TryEmitExtensionWordValueCall(call) || cpu.TryEmitTargetValueIntrinsic(call, true)
                : cpu.TryEmitTargetValueIntrinsic(call);
            if (!emitted)
            {
                throw cpu.UnsupportedCall(call);
            }
            if (value is not null)
            {
                Save(value, false);
                if (value.Word)
                {
                    builder.StoreX(Slot(value, true));
                }
            }
        }

        private int RawSlot(ScalarValue v) => indexed.ContainsKey(v) ? IndexedOperand
            : locations.TryGetValue(v, out var source) ? storage.Address(source) : homes[v];
        private ushort Slot(ScalarValue v, bool high) => cpu.EmitAddress(RawSlot(v) + (high ? 1 : 0));
        private bool ZeroHigh(ScalarValue v) => v.Word && locations.TryGetValue(v, out var original) &&
            !LocalStorageTypes.IsWordBackedType(original.Type);

        private void Load(ScalarValue v, bool high = false)
        {
            if (high && ZeroHigh(v))
            {
                builder.LoadAImmediate(0);
            }
            else if (v.Constant is { } n)
            {
                builder.LoadAImmediate(Part(n, high));
            }
            else if (indexed.TryGetValue(v, out var address))
            {
                builder.LoadAIndexedX(high ? HighAddress(address) : address);
            }
            else if (RawSlot(v) != Accumulator)
            {
                builder.LoadA(Slot(v, high));
            }
        }

        private void Save(ScalarValue v, bool high)
        {
            if (RawSlot(v) != Accumulator)
            {
                builder.StoreA(Slot(v, high));
            }
        }

        // The linker relaxes out-of-range branches. Leave the deciding flags for the common branch.
        protected override void Branch(Instruction.Branch branch, string target)
        {
            const byte z = 0xF0, nz = 0xD0, carry = 0x90, noCarry = 0xB0;
            var (left, test, right, when, _) = branch;
            var end = builder.CreateLabel("comparison_end");
            if (test == Relation.Equal && when && right.Constant == 0 && left.Word && left.Constant is null && !indexed.ContainsKey(left))
            {
                Load(left);
                builder.Or(Slot(left, true));
                builder.BranchTo(z, target);
                return;
            }
            if (test == Relation.Equal && right.Constant == 0 && !left.Word && left.Constant is null &&
                RawSlot(left) == Accumulator && (code[Index - 1] is Instruction.LoadElement or Instruction.TableRead ||
                 code[Index - 1] is Instruction.Binary operation && !Identity(operation, false)))
            {
                builder.BranchTo(when ? z : nz, target);
                return;
            }
            if (left.Constant is null && left.Signed && right.Constant == 0 && test == Relation.Less && RawSlot(left) != Accumulator)
            {
                Load(left, left.Word);
                builder.BranchTo(when ? (byte)0x30 : (byte)0x10, target);
                return;
            }
            if (left.Signed != right.Signed)
            {
                Load(left.Signed ? left : right, true);
                var answer = test == Relation.Less && left.Signed;
                builder.BranchTo(0x30, answer == when ? target : end);
            }

            void Compare(bool high)
            {
                var bias = high == left.Word && test == Relation.Less && left.Signed && right.Signed;
                if (bias && right.Constant is null)
                {
                    Load(right, high);
                    builder.XorImmediate(128);
                    builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ByteScratch);
                }
                Load(left, high);
                if (bias)
                {
                    builder.XorImmediate(128);
                }
                if (tables.TryGetValue(right, out var table))
                {
                    builder.CompareAbsoluteX(table);
                    return;
                }
                if (right.Constant is { } n)
                {
                    if (test != Relation.Equal || Part(n, high) != 0 || left.Constant is null && RawSlot(left) == Accumulator)
                    {
                        builder.CompareImmediate(Part(n, high) ^ (bias ? 128 : 0));
                    }
                }
                else
                {
                    builder.Compare(bias ? NesRuntimeMemoryLayout.Runtime.ByteScratch : Slot(right, high));
                }
            }

            if (left.Word && !left.Signed && !right.Signed && test == Relation.Less &&
                right.Constant is { } bound && (bound & 255) != 0)
            {
                // CMP supplies the low-byte borrow. LDA preserves it for SBC,
                // leaving the whole comparison in carry without a second branch.
                Compare(false);
                Load(left, true);
                builder.SubtractImmediate(Part(bound, true));
            }
            else if (left.Word)
            {
                Compare(true);
                if (test == Relation.Less && right.Constant is { } limit && (limit & 255) == 0)
                {
                    builder.BranchTo(when ? carry : noCarry, target);
                    builder.Label(end);
                    return;
                }
                var decide = builder.CreateLabel("compare_flags");
                builder.BranchTo(nz, decide);
                Compare(false);
                builder.Label(decide);
            }
            else
            {
                Compare(false);
            }
            builder.BranchTo(test == Relation.Equal ? (when ? z : nz) : (when ? carry : noCarry), target);
            builder.Label(end);
        }

        // An omitted lane leaves the previous flags, even when A holds the result.
        private static bool Identity(Instruction.Binary binary, bool high) =>
            binary.Right.Constant is { } bits && binary.Operator is "&" or "|" or "^" &&
            Part(bits, high) == (binary.Operator == "&" ? 255 : 0);

        private void Compute(Instruction.Binary binary, bool high)
        {
            if (Identity(binary, high))
            {
                if (binary.Left.Constant is null && RawSlot(binary.Left) == RawSlot(binary.To) && !locations.ContainsKey(binary.Left))
                {
                    return;
                }
                Load(binary.Left, high);
                Save(binary.To, high);
                return;
            }
            Load(binary.Left, high);
            Apply(binary.Operator, binary.Right, high);
            Save(binary.To, high);
        }

        private void Apply(string op, ScalarValue right, bool high)
        {
            if ((high && ZeroHigh(right) ? 0 : right.Constant) is { } number)
            {
                var part = Part(number, high);
                switch (op)
                {
                    case "+": builder.AddImmediate(part); break;
                    case "-": builder.SubtractImmediate(part); break;
                    default: cpu.EmitBitwiseImmediate(op, part); break;
                }
            }
            else if (op == "+" && indexed.TryGetValue(right, out var address))
            {
                builder.AddIndexedX(address);
            }
            else
            {
                var operand = Slot(right, high);
                switch (op)
                {
                    case "+": builder.Add(operand); break;
                    case "-": builder.Subtract(operand); break;
                    default: cpu.EmitBitwise(op, operand); break;
                }
            }
        }
    }

    // Only nonnegative homes designate physical RAM. Indexed operands
    // are consumed directly from memory with the current X register.
    private const int Accumulator = -1;
    private const int IndexedOperand = -2;
    private static int Part(int number, bool high) => (number >> (high ? 8 : 0)) & 255;

    // A direct absolute indexed access leaves X unchanged. A wide array
    // also needs the carry to choose its page, so never reuse X alone.
    private static HashSet<int> HeldIndices(IReadOnlyList<Instruction> code)
    {
        var held = new HashSet<int>();
        Instruction.ScaledOffset? x = null;
        for (int i = 0; i < code.Count; i++)
        {
            var op = code[i];
            if ((op.Clobbers & IndexX) != 0 || op is Instruction.Arithmetic ||
                (op.Effects & InstructionEffects.Control) != 0)
            {
                x = null;
            }
            var offset = op switch
            {
                Instruction.LoadElement load => load.Source.Offset,
                Instruction.StoreElement store => store.Destination.Offset,
                _ => null
            };
            if (offset is null)
            {
                continue;
            }
            if (x == offset)
            {
                held.Add(i);
            }
            x = offset.Wide ? null : offset;
        }
        return held;
    }

    private Dictionary<ScalarValue, int> AllocateValues(IReadOnlyList<Instruction> code, ValueCosts costs,
        Dictionary<ScalarValue, ScalarLocation> locations, Dictionary<ScalarValue, ushort> indexed,
        Dictionary<ScalarValue, string> tables, FunctionStorage storage)
    {
        ++unitNumber;
        var lastUse = new Dictionary<ScalarValue, int>();
        var firstUse = new Dictionary<ScalarValue, int>();
        for (var i = 0; i < code.Count; ++i)
        {
            foreach (var input in code[i].Inputs)
            {
                lastUse[input] = i;
                firstUse.TryAdd(input, i);
            }
        }

        bool PlainParts(int first, int end)
        {
            for (int j = first; j < end; ++j)
            {
                if (code[j] is not (Instruction.Enter or Instruction.Leave or Instruction.OpenScope or
                    Instruction.Read or Instruction.ValidateNarrowing or Instruction.Primitive { References.Count: 0, Value: null }))
                {
                    return false;
                }
            }
            return true;
        }

        // A low store can overwrite a high byte still needed by the
        // next lane, e.g. two views of a union offset by one byte.
        // Equal locations have aligned lanes. Scratch values and
        // independent locations cannot partially overlap a destination.
        static bool CanCopy(ScalarLocation source, ScalarLocation destination) =>
            source.Independent || destination.Independent || source == destination ||
            source.Address is int start && destination.Address is int low && start + 1 != low;

        bool CanStream(Instruction producer, ScalarLocation destination)
        {
            if (destination.Independent || producer.Result is not { Word: true }) return true;
            if (producer is Instruction.LoadElement) return false;
            foreach (var input in producer.Inputs)
            {
                if (input.Word && (indexed.ContainsKey(input) ||
                    locations.TryGetValue(input, out var source) && !CanCopy(source, destination)))
                {
                    return false;
                }
            }
            return true;
        }

        var outputs = new Dictionary<ScalarValue, ScalarLocation>();
        for (int i = 0; i < code.Count; ++i)
        {
            if (code[i] is not Instruction.Join join || !lastUse.TryGetValue(join.Value, out int end) ||
                firstUse[join.Value] != end || code[end] is not Instruction.Write { Destination.Independent: true } store) continue;
            int next = i + 1;
            while (next < end && code[next] is Instruction.Leave or Instruction.ValidateNarrowing) ++next;
            if (next == end) outputs[join.Value] = store.Destination;
        }

        // An adjacent store can be the result's home. A single delayed read
        // can use the variable itself, but never across a write or effect.
        // Keep short-lived bytes in A. The rest share fixed slots by last use.
        var homes = new Dictionary<ScalarValue, int>();
        var spills = new ValueCosts.Slots(costs);
        // The NMI leaves these three main-thread scratch bytes alone.
        // Plain ALU operations only borrow IndexScratch and ExpressionScratch.
        // Stop at any other operation, including control transfers and SDK calls.
        int lastByte = -1, lastPair = -1, lastHalf = -1;
        var assigned = new HashSet<ScalarValue>();
        for (var i = 0; i < code.Count; ++i)
        {
            var result = code[i] switch
            {
                Instruction.Supply edge => edge.Joined,
                _ => code[i].Result
            };
            if (result is null || !assigned.Add(result))
            {
                continue;
            }
            var until = lastUse.GetValueOrDefault(result, i);
            if (outputs.TryGetValue(result, out var output))
            {
                locations.Add(result, output);
                continue;
            }
            if (until == i + 1 && code[until] is Instruction.Supply supply &&
                outputs.TryGetValue(supply.Joined, out var destinationSlot) && code[i] is Instruction.Binary or Instruction.Convert)
            {
                locations.Add(result, destinationSlot);
                continue;
            }
            // The join emits nothing and an edge only jumps to the join.
            // Carry the selected byte through both arms in A.
            if (code[i] is Instruction.Supply && !result.Word && until > i && firstUse[result] == until &&
                code[until - 1] is Instruction.Join join && join.Value == result &&
                code[until] is Instruction.Write or Instruction.Convert or Instruction.Supply)
            {
                homes.Add(result, Accumulator);
                continue;
            }
            // CMP table,X consumes a ROM byte directly. Both operands must
            // use the ordinary unsigned comparison, with no pending bias.
            if (code[i] is Instruction.TableRead table && until == i + 1 &&
                code[until] is Instruction.Branch check && check.Right == result && check.Left != result &&
                !check.Left.Word && !check.Left.Signed && !result.Word && !result.Signed)
            {
                tables.Add(result, table.Table);
                continue;
            }
            int after = i + 1;
            while (after < until && code[after] is Instruction.Leave or Instruction.ValidateNarrowing) ++after;
            if (until == after && code[until] is Instruction.Write destination && CanStream(code[i], destination.Destination) &&
                (code[i] is Instruction.Binary or Instruction.Convert or Instruction.Predicate or Instruction.LoadElement or Instruction.Primitive ||
                 code[i] is Instruction.Arithmetic && destination.Destination.Independent))
            {
                locations.Add(result, destination.Destination);
                continue;
            }
            if (code[i] is Instruction.LoadElement { Source.Offset.Wide: false } &&
                until > i && firstUse[result] == until &&
                (until == i + 1 || until == i + 2 && code[i + 1] is Instruction.Read) &&
                code[until] switch
                {
                    Instruction.Binary b => b.Left != b.Right && (b.Left == result || b is { Operator: "+", To.Word: false }),
                    Instruction.Branch b => b.Left == result && b.Right != result,
                    _ => false,
                })
            {
                indexed.Add(result, 0);
                continue;
            }
            // The high lane of a zero-extended byte is an immediate zero. Keep
            // the low lane at its original address through this one operation.
            if (code[i] is Instruction.Convert { Value: { Signed: false, Word: false } input, To.Word: true } &&
                until == i + 1 && (code[until] is Instruction.Binary or Instruction.StoreElement { Update: not null } ||
                    code[until] is Instruction.Arithmetic arithmetic && arithmetic.Right == result) &&
                i > 0 && code[i - 1] is Instruction.Read previous && previous.Value == input &&
                locations.TryGetValue(input, out var source))
            {
                locations.Add(result, source);
                continue;
            }
            // The opening argument of a text group is retained through
            // the last part. A fixed outer local remains allocated. Reuse
            // it only for groups made entirely of by-value primitive calls.
            if (code[i] is Instruction.Read { Source.Address: { } address } retained &&
                until > i && code[until] is Instruction.EndText &&
                address >= UserLocalsRange.Start && address + (result.Word ? 2 : 1) <= UserLocalsRange.Start + UserLocalsRange.Length &&
                PlainParts(i + 1, until))
            {
                locations.Add(result, retained.Source);
                continue;
            }

            if (code[i] is Instruction.Read read && until > i && firstUse[result] == until &&
                code[until] is not Instruction.EndText &&
                (!result.Word || read.Source.Independent || code[until] switch
                {
                    Instruction.Write write => CanCopy(read.Source, write.Destination),
                    Instruction.StoreElement store => read.Source.Address is int start &&
                        store.Destination.First.Address is int first && start + 1 < first,
                    _ => true,
                }) &&
                costs.Stable(i, until))
            {
                locations.Add(result, read.Source);
                continue;
            }
            // Entering or leaving an inlined expression emits no code.
            // A can carry a byte straight through those lexical markers.
            var consumer = i + 1;
            while (consumer < until && code[consumer] is Instruction.Enter or Instruction.Leave or Instruction.ValidateNarrowing)
            {
                ++consumer;
            }
            if (!result.Word && until > i && firstUse[result] == until &&
                (until == consumer || until == consumer + 1 && code[consumer] is Instruction.Read next &&
                 code[until] is Instruction.Binary pair && pair.Right == next.Value && lastUse[next.Value] == until) &&
                code[until] switch
            {
                Instruction.Write or Instruction.Convert or Instruction.TableRead or Instruction.Supply or Instruction.LoadElement => true,
                Instruction.Arithmetic { Operator: "<<" or ">>", Right.Constant: not null } shift => shift.Left == result,
                Instruction.Binary binary => binary.Left == result && binary.Right != result,
                Instruction.Predicate test => test.Left == result && test.Right != result,
                Instruction.Branch branch => branch.Left == result &&
                    (branch.Right.Constant.HasValue || !branch.Left.Signed && !branch.Right.Signed && branch.Right != result),
                _ => false,
            })
            {
                homes.Add(result, Accumulator);
                continue;
            }
            bool local = until > i;
            for (int j = i; local && j <= until; ++j)
            {
                local = code[j] is Instruction.Read or Instruction.Write or Instruction.Convert or Instruction.Binary
                    or Instruction.Arithmetic or Instruction.Predicate or Instruction.ValidateNarrowing;
            }
            if (local && result.Word && lastPair <= i && lastHalf < i)
            {
                homes.Add(result, NesRuntimeMemoryLayout.Runtime.TransferLow);
                lastPair = until;
            }
            else if (local && !result.Word && lastByte <= i)
            {
                homes.Add(result, NesRuntimeMemoryLayout.Runtime.ByteScratch);
                lastByte = until;
            }
            else if (local && !result.Word && lastPair < i && lastHalf <= i)
            {
                homes.Add(result, NesRuntimeMemoryLayout.Runtime.TransferLow);
                lastHalf = until;
            }
            else
            {
                spills.Add(result, i, until);
            }
        }
        spills.Assign((slot, word) => storage.Spill($"$spill{unitNumber}_{slot}", word), homes.Add);
        return homes;
    }
}
