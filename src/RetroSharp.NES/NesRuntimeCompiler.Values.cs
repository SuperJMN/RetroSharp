namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class NesRuntimeCompiler
{
    private int dynamicDepth;

    private int unitNumber;

    private IReadOnlyList<int>? ResourceOperands(FunctionSyntax function) =>
        SdkResourceDeclarationResolver.TryResolve(function, out var resource, program.ResourceDeclarations)
            ? resource.Declaration.RuntimeOperands : null;

    private void CompileValues(BlockSyntax block)
    {
        var lowering = new FunctionLowering(program.Functions, program.SharedBodyPlan, OperandLeafType, declarations, program.Enums,
            storageAccess, storageRecorder.Spell,
            name => program.GeneratedRomTables.GetValueOrDefault(name)?.Label, ResourceOperands,
            program.TargetIntrinsics);
        var code = lowering.Lower(block);

        var blocks = FunctionBlock.Partition(code);
        var storage = new FunctionStorage(code, blocks, this, declarations, scopes, localStorage);
        var indexed = new Dictionary<ScalarValue, ushort>();
        var locations = new Dictionary<ScalarValue, ScalarLocation>();
        var homes = AllocateValues(code, locations, indexed);
        var labels = code.OfType<Instruction.Start>().ToDictionary(start => start.Label, start => builder.CreateLabel(start.Label.Name));
        var offsets = PlanOffsets(code, blocks, locations);
        var position = 0;
        var loops = new Stack<int>();
        EmitRegion();

        void EmitRegion()
        {
            while (position < code.Count)
            {
                var index = position++;
                storage.Enter(index);
                var instruction = code[index];
                switch (instruction)
                {
                    case Instruction.TextSink sink:
                        if (!TryEmitTextSinkCall(sink.Site, EmitRegion))
                        {
                            EmitRegion();
                        }
                        break;
                    case Instruction.Alias alias:
                        scopes.MapScopedVariableName(alias.Name, scopes.ScopedVariableName(alias.Source));
                        break;
                    case Instruction.Declare declare:
                        storage.Declare(index, declare);
                        break;
                    case Instruction.OpenScope scope:
                        EmitBlockScope(scope.Loop);
                        break;
                    case Instruction.Enter enter:
                        EmitExpansion(enter);
                        break;
                    case Instruction.Leave:
                    case Instruction.EndText:
                        return;
                    case Instruction.EnterBranch:
                        ++dynamicDepth;
                        try
                        {
                            EmitRegion();
                        }
                        finally
                        {
                            --dynamicDepth;
                        }
                        break;
                    case Instruction.ValidateNarrowing check:
                        ValidateNarrowing(check.Expression, check.DestinationType);
                        break;
                    case Instruction.Primitive primitive:
                        EmitPrimitive(primitive);
                        break;
                    case Instruction.TableRead lookup:
                        Load(lookup.Index);
                        builder.TransferAToX();
                        builder.LdaAbsoluteX(lookup.Table);
                        Save(lookup.Value, false);
                        break;
                    case Instruction.Supply edge:
                        // Only the branch to the join can follow this edge. Move its
                        // value directly to the home chosen for the continuation.
                        Load(edge.Input, false);
                        Save(edge.Joined, false);
                        if (edge.Joined.Word)
                        {
                            Load(edge.Input, true);
                            Save(edge.Joined, true);
                        }
                        break;
                    case Instruction.Join:
                        break;
                    case Instruction.Start start:
                        if (start.Label.OpensLoop)
                        {
                            loops.Push(builder.StartLoop());
                        }
                        if (start.Label.ClosesLoop)
                        {
                            builder.EndLoop(loops.Pop());
                        }
                        builder.Label(labels[start.Label]);
                        break;
                    case Instruction.Jump jump:
                        builder.JumpAbsolute(labels[jump.Target]);
                        break;
                    case Instruction.Branch branch:
                        Branch(branch, labels[branch.Target]);
                        break;
                    case Instruction.LoadElement load:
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
                        break;
                    case Instruction.StoreElement store:
                        RequireMutableAssignmentTarget(store.Target);
                        Element(store.Destination, address =>
                        {
                            Load(store.Value);
                            builder.StoreAIndexedX(address);
                            if (store.Value.Word)
                            {
                                Load(store.Value, true);
                                builder.StoreAIndexedX(HighAddress(address));
                            }
                        });
                        break;
                    case Instruction.Read read:
                        if (!homes.ContainsKey(read.Value))
                        {
                            break;
                        }
                        builder.LoadA(EmitAddress(storage.Address(read.Source)));
                        Save(read.Value, false);
                        if (read.Value.Word)
                        {
                            builder.LoadA(EmitAddress(storage.Address(read.Source) + 1));
                            Save(read.Value, true);
                        }
                        break;
                    case Instruction.Write write:
                        if (write.Target is { } target)
                        {
                            RequireMutableAssignmentTarget(target);
                        }
                        if (index > 0 && code[index - 1].Result == write.Value &&
                            code[index - 1] is not Instruction.Read && locations.ContainsKey(write.Value))
                        {
                            break;
                        }
                        Load(write.Value);
                        builder.StoreA(EmitAddress(storage.Address(write.Destination)));
                        if (write.Value.Word)
                        {
                            Load(write.Value, true);
                            builder.StoreA(EmitAddress(storage.Address(write.Destination) + 1));
                        }
                        break;
                    case Instruction.Invoke call:
                        var label = SdkSubroutineBody.Label(call.Body.Name);
                        using (callRecorder.EnterCall(call.Body.Name, loops.Count,
                            ClassifyCallArguments(call.Body.Function, call.Site), NesUserFunctionEmission.SharedCall, label))
                        {
                            localStorage.CallDetachedBody(call.Body.Name);
                            builder.CallSubroutine(label);
                        }
                        break;
                    case Instruction.Convert cast:
                        if (locations.TryGetValue(cast.Value, out var stored) &&
                            locations.GetValueOrDefault(cast.To) == stored && cast.To.Word && !cast.Value.Word)
                        {
                            break;
                        }
                        if (cast.Value.Constant is null && cast.Value.Word == cast.To.Word &&
                            RawSlot(cast.Value) == RawSlot(cast.To) && !locations.ContainsKey(cast.Value))
                        {
                            break;
                        }
                        Load(cast.Value);
                        Save(cast.To, false);
                        if (cast.To.Word)
                        {
                            if (cast.Value.Word)
                            {
                                Load(cast.Value, true);
                            }
                            else if (cast.Value.Signed)
                            {
                                EmitSignExtensionFromA();
                            }
                            else
                            {
                                builder.LoadAImmediate(0);
                            }
                            Save(cast.To, true);
                        }
                        break;
                    case Instruction.Arithmetic arithmetic:
                        Calculate(arithmetic, Load, Save, Slot);
                        break;
                    case Instruction.Binary binary:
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
                            break;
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
                        break;
                    default:
                        throw new InternalCompilerError($"Missing NES instruction selection for {instruction}.");
                }
                storage.Finish(index);
            }
        }

        void EmitBlockScope(ForSyntax? loop)
        {
            scopes.PushBlockScope();
            try
            {
                if (loop is not null)
                {
                    EnterForBody(loop);
                }
                EmitRegion();
            }
            finally
            {
                if (loop is not null)
                {
                    LeaveForBody();
                }
                scopes.PopScope();
            }
        }

        void EmitExpansion(Instruction.Enter enter)
        {
            using var recording = callRecorder.EnterCall(enter.Function.Name, loops.Count,
                ClassifyCallArguments(enter.Function, enter.Site));
            userFunctionCallStack.Add(enter.Function.Name);
            try
            {
                if (!enter.Statement)
                {
                    EmitRegion();
                    return;
                }

                scopes.PushInlineScope();
                try
                {
                    EnterExpandedCall(enter.Site, enter.Function);
                    try
                    {
                        EmitRegion();
                    }
                    finally
                    {
                        LeaveExpandedCall();
                    }
                }
                finally
                {
                    scopes.PopScope();
                }
            }
            finally
            {
                userFunctionCallStack.Remove(enter.Function.Name);
            }
        }

        void Element(Instruction.Element element, Action<ushort> access)
        {
            var stride = element.Aggregate is { } name
                ? storageAccess.StructArrayLayoutFor(name).Stride
                : LocalStorageTypes.StorageSize(element.First.Type);
            var first = EmitAddress(storage.Address(element.First));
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
            if (offsets.TryGetValue(position - 1, out var saved))
            {
                if (saved.First)
                {
                    Load(element.Index);
                    EmitMultiplyA(stride);
                    builder.StoreA(saved.Address);
                }
                builder.LoadXUnlessHeld(saved.Address);
                access(first);
                return;
            }
            Load(element.Index);
            if (stride == 2 && element.Aggregate is null)
            {
                EmitWideWordAccess(first, access);
                return;
            }
            EmitMultiplyA(stride);
            builder.TransferAToX();
            access(first);
        }

        void EmitPrimitive(Instruction.Primitive primitive)
        {
            var call = EvaluatedCall.Materialize(primitive, RawSlot);
            var value = primitive.Value;
            var emitted = value is null ? TryEmitResourceDeclarationCall(call) || TryEmitTargetIntrinsic(call)
                : value.Word ? TryEmitExtensionWordValueCall(call) || TryEmitTargetValueIntrinsic(call, true)
                : TryEmitTargetValueIntrinsic(call);
            if (!emitted)
            {
                throw UnsupportedCall(call);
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

        int RawSlot(ScalarValue v) => indexed.ContainsKey(v) ? IndexedOperand
            : locations.TryGetValue(v, out var source) ? storage.Address(source) : homes[v];
        ushort Slot(ScalarValue v, bool high) => EmitAddress(RawSlot(v) + (high ? 1 : 0));
        bool ZeroHigh(ScalarValue v) => v.Word && locations.TryGetValue(v, out var original) &&
            !LocalStorageTypes.IsWordBackedType(original.Type);

        void Load(ScalarValue v, bool high = false)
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

        void Save(ScalarValue v, bool high)
        {
            if (RawSlot(v) != Accumulator)
            {
                builder.StoreA(Slot(v, high));
            }
        }

        // The linker relaxes out-of-range branches. Compare words from the
        // high byte down and leave the deciding flags for the common branch.
        void Branch(Instruction.Branch branch, string target)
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
                RawSlot(left) == Accumulator && code[position - 2] is Instruction.Binary { Operator: "+" or "-" } or Instruction.LoadElement or Instruction.TableRead)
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

            if (left.Word)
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

        void Compute(Instruction.Binary binary, bool high)
        {
            if (binary.Right.Constant is { } bits && binary.Operator is "&" or "|" or "^" &&
                Part(bits, high) == (binary.Operator == "&" ? 255 : 0))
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
            if ((high && ZeroHigh(binary.Right) ? 0 : binary.Right.Constant) is { } number)
            {
                var part = Part(number, high);
                switch (binary.Operator)
                {
                    case "+": builder.AddImmediate(part); break;
                    case "-": builder.SubtractImmediate(part); break;
                    default: EmitBitwiseImmediate(binary.Operator, part); break;
                }
            }
            else
            {
                var operand = Slot(binary.Right, high);
                switch (binary.Operator)
                {
                    case "+": builder.Add(operand); break;
                    case "-": builder.Subtract(operand); break;
                    default: EmitBitwise(binary.Operator, operand); break;
                }
            }
            Save(binary.To, high);
        }
    }

    // Only nonnegative homes designate physical RAM. Indexed operands
    // are consumed directly from memory with the current X register.
    private const int Accumulator = -1;
    private const int IndexedOperand = -2;
    private static int Part(int number, bool high) => (number >> (high ? 8 : 0)) & 255;

    private Dictionary<ScalarValue, int> AllocateValues(IReadOnlyList<Instruction> code,
        Dictionary<ScalarValue, ScalarLocation> locations, Dictionary<ScalarValue, ushort> indexed)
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

        // An adjacent store can be the result's home. A single delayed read
        // can use the variable itself, but never across a write or effect.
        // Keep short-lived bytes in A. The rest share fixed slots by last use.
        var homes = new Dictionary<ScalarValue, int>();
        var spills = new List<(bool Word, int Address, int Until)>();
        for (var i = 0; i < code.Count; ++i)
        {
            var result = code[i] switch
            {
                Instruction.Supply edge => edge.Joined,
                _ => code[i].Result
            };
            if (result is null || homes.ContainsKey(result))
            {
                continue;
            }
            var until = lastUse.GetValueOrDefault(result, i);
            if (until == i + 1 && code[until] is Instruction.Write destination &&
                code[i] is Instruction.Binary or Instruction.Convert or Instruction.LoadElement or Instruction.Primitive)
            {
                locations.Add(result, destination.Destination);
                continue;
            }
            if (code[i] is Instruction.LoadElement { Source.Aggregate: not null } &&
                until > i && firstUse[result] == until &&
                (until == i + 1 || until == i + 2 && code[i + 1] is Instruction.Read) &&
                code[until] switch
                {
                    Instruction.Binary b => b.Left == result && b.Right != result,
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
                until == i + 1 && code[until] is Instruction.Binary &&
                i > 0 && code[i - 1] is Instruction.Read previous && previous.Value == input &&
                locations.TryGetValue(input, out var source))
            {
                locations.Add(result, source);
                continue;
            }
            if (code[i] is Instruction.Read read && until > i && firstUse[result] == until &&
                code[until] is not Instruction.EndText &&
                !code.Skip(i + 1).Take(until - i - 1).Any(op => (op.Effects & ~InstructionEffects.Read) != 0))
            {
                locations.Add(result, read.Source);
                continue;
            }
            if (!result.Word && until > i && firstUse[result] == until &&
                (until == i + 1 || until == i + 2 && code[i + 1] is Instruction.Read next &&
                 code[until] is Instruction.Binary pair && pair.Right == next.Value && lastUse[next.Value] == until) &&
                code[until] switch
            {
                Instruction.Write or Instruction.Convert or Instruction.TableRead or Instruction.Supply or Instruction.LoadElement => true,
                Instruction.Binary binary => binary.Left == result && binary.Right != result,
                Instruction.Branch branch => branch.Left == result && branch.Right.Constant.HasValue,
                _ => false,
            })
            {
                homes.Add(result, Accumulator);
                continue;
            }
            var slot = spills.FindIndex(s => s.Word == result.Word && s.Until <= i);
            if (slot < 0)
            {
                slot = spills.Count;
                var name = scopes.DeclareScopedVariableName($"$spill{unitNumber}_{slot}");
                var address = DeclareVariable(name, result.Word ? "u16" : "u8", StorageOrigin.CompilerTemporary,
                    scopes.IsInsideScope ? StoragePlacement.Temporary : StoragePlacement.Scalar, pinned: false);
                storageRecorder.Record(result.Word ? 2 : 1, address, "expression value",
                    "needed at or across a call, or out of registers", default);
                spills.Add((result.Word, address, until));
            }
            var spill = spills[slot];
            spills[slot] = (spill.Word, spill.Address, until);
            homes.Add(result, spill.Address);
        }
        return homes;
    }

    private readonly record struct OffsetKey(ScalarLocation Index, int Declaration, string Array);

    // Track a scaled scalar index along all incoming edges. Back edges, calls and
    // writes to the index end the proof. Only scalar locals have a unique identity.
    private Dictionary<int, (ushort Address, bool First)> PlanOffsets(IReadOnlyList<Instruction> code,
        IReadOnlyList<FunctionBlock> blocks, Dictionary<ScalarValue, ScalarLocation> sources)
    {
        var scalars = new HashSet<ScalarLocation>();
        var declarationsByField = new Dictionary<ScalarLocation, int>();
        for (var index = 0; index < code.Count; index++)
        {
            if (code[index] is not Instruction.Declare declaration)
            {
                continue;
            }

            if (declaration.Locations.TryGetValue(declaration.Local.Name, out var scalar))
            {
                scalars.Add(scalar);
            }
            else
            {
                foreach (var field in declaration.Locations.Values)
                {
                    declarationsByField.Add(field, index);
                }
            }
        }
        var exits = new Dictionary<FunctionBlock, Dictionary<OffsetKey, List<int>>>();
        var groups = new List<List<int>>();
        foreach (var block in blocks)
        {
            var known = new Dictionary<OffsetKey, List<int>>();
            if (block.Predecessors.Count > 0 && exits.TryGetValue(block.Predecessors[0], out var first))
            {
                foreach (var (key, uses) in first)
                {
                    if (block.Predecessors.All(p => exits.TryGetValue(p, out var end) && end.GetValueOrDefault(key) == uses))
                    {
                        known.Add(key, uses);
                    }
                }
            }
            for (int i = block.Start; i < block.End; ++i)
            {
                var instruction = code[i];
                if (instruction is Instruction.Call)
                {
                    known.Clear();
                }
                if (instruction is Instruction.Write write)
                {
                    foreach (var key in known.Keys.Where(k => k.Index == write.Destination).ToArray())
                    {
                        known.Remove(key);
                    }
                }
                var element = instruction switch
                {
                    Instruction.LoadElement read => read.Source,
                    Instruction.StoreElement store => store.Destination,
                    _ => null
                };
                if (element?.Aggregate is not { } array || !sources.TryGetValue(element.Index, out var source)
                    || !scalars.Contains(source))
                {
                    continue;
                }
                // A declaration can hold several arrays, and a nested declaration
                // can shadow an outer array with a different stride.
                var pair = new OffsetKey(source, declarationsByField.GetValueOrDefault(element.First, -1), array);
                if (!known.TryGetValue(pair, out var group))
                {
                    known.Add(pair, group = []);
                    groups.Add(group);
                }
                group.Add(i);
            }
            exits.Add(block, known);
        }
        var result = new Dictionary<int, (ushort, bool)>();
        var slots = new List<(ushort Address, int Last)>();
        foreach (var group in groups.Where(group => group.Count > 1))
        {
            var slot = slots.FindIndex(s => s.Last < group[0]);
            if (slot < 0)
            {
                slot = slots.Count;
                var name = scopes.DeclareScopedVariableName($"$offset{unitNumber}_{slot}");
                var address = DeclareVariable(name, "u8", StorageOrigin.CompilerTemporary,
                    scopes.IsInsideScope ? StoragePlacement.Temporary : StoragePlacement.Scalar, pinned: false);
                storageRecorder.Record(1, address, "element offset", "repeated indexed access", default);
                slots.Add((EmitAddress(address), group[^1]));
            }
            slots[slot] = (slots[slot].Address, group[^1]);
            foreach (var use in group)
            {
                result.Add(use, (slots[slot].Address, use == group[0]));
            }
        }
        return result;
    }
}
