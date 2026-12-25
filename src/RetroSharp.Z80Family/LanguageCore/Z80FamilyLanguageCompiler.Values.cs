namespace RetroSharp.Z80Family;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class Z80FamilyLanguageCompiler
{
    private int dynamicDepth;

    internal bool IsSetupPosition => dynamicDepth == 0;

    internal void EmitMain(BlockSyntax block) => CompileValues(block);

    // Bits use the selector's lane numbers. A, B and flags are scratch.
    private const int De = 12, Hl = 48;
    private readonly Dictionary<SharedBody, (IReadOnlyList<Instruction> Code, Instruction.CallSummary Summary)> bodies = [];

    internal void EmitRuntime(RuntimeRoutine routine) =>
        scopes.EmitRuntime(routine.Scratch, () => CompileValues(LowerValues(routine.Body, routine.Bytes)));

    private IReadOnlyList<Instruction> LowerValues(BlockSyntax block, IReadOnlyDictionary<string, ushort>? bytes = null)
    {
        var lowering = new FunctionLowering(program.Functions, program.SharedBodyPlan, OperandLeafType, declarations, program.Enums,
            storageAccess, storageRecorder.Spell,
            name => program.GeneratedRomTables.GetValueOrDefault(name)?.Label, targetLowering.ResourceOperands,
            program.TargetIntrinsics, SharedEffects,
            table => targetLowering.RequiresTableReader(table) ? Instruction.CallSummary.Unknown : Instruction.CallSummary.Reader(De | Hl),
            operation => operation == TargetIntrinsicOperation.ReadCellWriteRoom
                ? Instruction.CallSummary.Reader(0) : Instruction.CallSummary.Unknown);
        return lowering.Lower(block, bytes);
    }

    private Instruction.CallSummary SharedEffects(SharedBody body)
    {
        if (builder.Banking.MaySwitchOnCall)
        {
            return Instruction.CallSummary.Unknown;
        }
        if (bodies.TryGetValue(body, out var cached))
        {
            return cached.Summary;
        }

        // Slots of a closed body are already bound. Plan its actual lanes
        // bottom up, leaving RAM allocation in caller-before-callee order.
        var code = LowerValues(body.Expand(storageRecorder.Spell));
        var plan = PlanRegisters(code, new ValueCosts(code), out _, out _);
        int mask = 0;
        foreach (var op in code)
        {
            if (op.InvalidatesMemory || op is Instruction.TextSink or Instruction.EndText)
            {
                bodies.Add(body, (code, Instruction.CallSummary.Unknown));
                return Instruction.CallSummary.Unknown;
            }
            mask |= op.Clobbers;
            if (op is Instruction.LoadElement or Instruction.StoreElement or Instruction.Binary)
            {
                mask |= De | Hl;
            }
            if (op is Instruction.Write { Value: { Word: true, Constant: not null } })
            {
                mask |= De;
            }
            if (op is Instruction.Arithmetic)
            {
                mask = -1;
            }
            if (op.Result is { } result && plan.TryGetValue(result, out var home) && home.Low < 6)
            {
                mask |= result.Word && !home.ZeroHigh ? 3 << (home.Low - 1) : 1 << home.Low;
            }
        }
        var summary = Instruction.CallSummary.Reader(mask);
        bodies.Add(body, (code, summary));
        return summary;
    }

    private void CompileValues(BlockSyntax block) => CompileValues(LowerValues(block));

    private void CompileValues(IReadOnlyList<Instruction> code)
    {
        var blocks = FunctionBlock.Partition(code);
        var storage = new FunctionStorage(code, blocks, this, declarations, scopes, localStorage);
        var costs = new ValueCosts(code);
        var homes = AllocateValues(code, costs, out var preserveDe);
        // A lexical return without an incoming jump is not a join.
        // Leave the proven register and RAM values intact there.
        var labels = code.Select(op => op switch
        {
            Instruction.Jump jump => jump.Target,
            Instruction.Branch branch => branch.Target,
            _ => null
        }).OfType<BlockLabel>().Distinct().ToDictionary(label => label, label => builder.CreateLabel(label.Name));
        var resident = new ScalarValue?[6];
        var held = HeldAddresses(code, blocks, homes);
        var reused = held.Keys.ToHashSet();
        var offsets = AddressValues.Allocate(code, costs, 3, 1, slot => EmitAddress(storage.OffsetSlot($"$offset{slot}")),
            reused, out var redundant);
        bool pairStores = builder.Dialect.StoreDeAbsolute(0).Cycles < 2 * builder.Dialect.StoreAAbsolute(0).Cycles;
        var position = 0;
        EmitRegion();

        void EmitRegion()
        {
            while (position < code.Count)
            {
                var index = position++;
                storage.Enter(index);
                var instruction = code[index];
                if (instruction.Result is { } assigned && homes.GetValueOrDefault(assigned) == Home.Destination)
                {
                    var write = (Instruction.Write)code[index + 1];
                    homes[assigned] = new Home(0, storage.Address(write.Destination));
                }
                // Only trust the value of an expired register if nothing in
                // the intervening code could have overwritten either lane.
                if (instruction is Instruction.Arithmetic
                    or Instruction.TextSink or Instruction.EndText or Instruction.Declare or Instruction.Supply)
                {
                    Array.Clear(resident);
                }
                if (instruction.Clobbers != 0)
                {
                    for (int lane = 0; lane < resident.Length; ++lane)
                    {
                        if ((instruction.Clobbers & (1 << lane)) != 0)
                        {
                            resident[lane] = null;
                        }
                    }
                }
                if (instruction is Instruction.LoadElement or Instruction.StoreElement or Instruction.Binary)
                {
                    Array.Clear(resident, 2, 4);
                }
                switch (instruction)
                {
                    case Instruction.TextSink sink:
                        if (!targetLowering.TryEmitTextSinkCall(sink.Site, EmitRegion))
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
                        targetLowering.ValidateNarrowing(check.Expression, check.DestinationType);
                        break;
                    case Instruction.Primitive primitive:
                        EmitPrimitive(primitive);
                        break;
                    case Instruction.TableRead lookup:
                        Load(lookup.Index, false);
                        ReadTableByte(lookup);
                        Save(lookup.Value, false);
                        break;
                    case Instruction.Supply edge:
                        // Only the branch to the join can follow this edge. Move its
                        // value directly to the home chosen for the continuation.
                        Transfer(edge.Input, edge.Joined);
                        break;
                    case Instruction.Join:
                        break;
                    case Instruction.Start start:
                        if (labels.TryGetValue(start.Label, out var label))
                        {
                            Array.Clear(resident);
                            builder.Label(label);
                        }
                        break;
                    case Instruction.Jump jump:
                        builder.JumpAbsolute(labels[jump.Target]);
                        break;
                    case Instruction.Branch branch:
                        Branch(branch, labels[branch.Target], index > 0 ? code[index - 1] : null);
                        break;
                    case Instruction.LoadElement load:
                        ElementAddress(load.Source, preserveDe.Contains(index));
                        if (load.Value.Word && homes[load.Value] is { Low: 3, Address: null })
                        {
                            builder.LoadEFromHl();
                            NextLane(load.Source);
                            builder.LoadDFromHl();
                            break;
                        }
                        if (load.Value.Word && homes[load.Value] is { Low: 5, Address: null })
                        {
                            builder.LoadHlFromMemoryAtHl(homes[load.Value].LowInA);
                            break;
                        }
                        if (load.Value.Word)
                        {
                            builder.LoadAFromHlIncrement();
                            builder.LoadBFromA();
                            builder.LoadAFromHl();
                            Save(load.Value, true);
                            builder.LoadAFromB();
                        }
                        else if (builder.Dialect.LoadAFromHlIncrement().Bytes.Length == 1 && Advance(load.Source))
                        {
                            builder.LoadAFromHlIncrement();
                        }
                        else
                        {
                            builder.LoadAFromHl();
                        }
                        Save(load.Value, false);
                        break;
                    case Instruction.StoreElement store:
                        RequireMutableAssignmentTarget(store.Target);
                        ElementAddress(store.Destination, preserveDe.Contains(index));
                        if (store.Update is { } op)
                        {
                            Compute(op, null, store.Value, null, store.Destination);
                            break;
                        }
                        if (store.Value is { Word: true, Constant: null } &&
                            homes[store.Value] is { Low: 3, Address: null })
                        {
                            builder.StoreHlE();
                            NextLane(store.Destination);
                            builder.StoreHlD();
                            break;
                        }
                        Load(store.Value, false);
                        if (store.Value.Word)
                        {
                            StoreLow(store.Destination);
                            Load(store.Value, true);
                        }
                        builder.StoreHlA();
                        break;
                    case Instruction.Read read when redundant.Contains(read.Value):
                        break;
                    case Instruction.Read read when homes[read.Value] == Home.Reload:
                        homes[read.Value] = new Home(0, storage.Address(read.Source));
                        break;
                    case Instruction.Read { Available: { } sourceValue } read when Available(sourceValue):
                        Transfer(sourceValue, read.Value);
                        break;
                    case Instruction.Read { Value.Word: true, Source.Address: null } read when StoredPair(index, read.Source) is { } storedPair:
                        Transfer(storedPair, read.Value);
                        break;
                    case Instruction.Read read:
                        if (read.Value.Word && homes[read.Value] is { Address: null } pair)
                        {
                            var source = EmitAddress(storage.Address(read.Source));
                            if (pair.Low == 5)
                            {
                                builder.LoadHlAbsolute(source);
                            }
                            else
                            {
                                builder.LoadDeAbsolute(source);
                            }
                            break;
                        }
                        builder.LoadA(EmitAddress(storage.Address(read.Source)), ordered: read.Source.Address.HasValue);
                        Save(read.Value, false);
                        if (read.Value.Word)
                        {
                            builder.LoadA(EmitAddress(storage.Address(read.Source) + 1), ordered: read.Source.Address.HasValue);
                            Save(read.Value, true);
                        }
                        break;
                    case Instruction.Write write:
                        if (write.Target is { } target)
                        {
                            RequireMutableAssignmentTarget(target);
                        }
                        if (pairStores && write.Value is { Word: true, Constant: int bits } && bits != 0 && !preserveDe.Contains(index))
                        {
                            Array.Clear(resident, 2, 2);
                            builder.LoadDe((ushort)bits);
                            builder.StoreDeAbsolute(EmitAddress(storage.Address(write.Destination)));
                            break;
                        }
                        if (write.Value.Constant is null && homes[write.Value].Address == storage.Address(write.Destination))
                        {
                            break;
                        }
                        if (write.Value is { Word: true, Constant: null } &&
                            homes[write.Value] is { Address: null } stored)
                        {
                            var destination = EmitAddress(storage.Address(write.Destination));
                            StorePair(stored, destination);
                            break;
                        }
                        Load(write.Value, false);
                        builder.StoreA(EmitAddress(storage.Address(write.Destination)));
                        if (write.Value.Word)
                        {
                            Load(write.Value, true);
                            builder.StoreA(EmitAddress(storage.Address(write.Destination) + 1));
                        }
                        break;
                    case Instruction.Invoke call:
                        CallSharedBody(call.Body);
                        break;
                    case Instruction.Convert { HighByte: true } extract:
                        Load(extract.Value, true);
                        Save(extract.To, false);
                        break;
                    case Instruction.Convert cast:
                        if (!cast.To.Word || cast.Value.Word || homes[cast.To].ZeroHigh)
                        {
                            Transfer(cast.Value, cast.To);
                            break;
                        }
                        Load(cast.Value, false);
                        Save(cast.To, false);
                        if (cast.Value.Signed)
                        {
                            builder.AddAFromA();
                            builder.SbcAFromA();
                        }
                        else
                        {
                            builder.XorA();
                        }
                        Save(cast.To, true);
                        break;
                    case Instruction.Arithmetic arithmetic:
                        Move(Calculate(arithmetic, Load, MoveWord), homes[arithmetic.To], arithmetic.To.Word);
                        break;
                    case Instruction.Predicate predicate:
                        // CP sets carry for less-than. Comparing the XOR with
                        // one gives the same convention for equality.
                        var equal = predicate.Test == Relation.Equal;
                        if (predicate.Right.Constant is int rhs)
                        {
                            Load(predicate.Left, false);
                            if (equal)
                            {
                                if (rhs != 0)
                                {
                                    builder.XorImmediate(rhs);
                                }
                            }
                            else
                            {
                                builder.CompareImmediate(rhs);
                            }
                        }
                        else
                        {
                            Load(predicate.Right, false);
                            builder.LoadBFromA();
                            Load(predicate.Left, false);
                            if (equal)
                            {
                                builder.XorAFromB();
                            }
                            else
                            {
                                builder.CompareB();
                            }
                        }
                        if (equal)
                        {
                            builder.CompareImmediate(1);
                        }
                        builder.SbcAFromA();
                        if (predicate.Invert)
                        {
                            builder.IncrementA();
                        }
                        else
                        {
                            builder.AndImmediate(1);
                        }
                        Save(predicate.To, false);
                        break;
                    case Instruction.Binary binary:
                        if (TryComputePair(binary, !preserveDe.Contains(index)))
                        {
                            break;
                        }
                        Compute(binary.Operator, binary.Left, binary.Right, binary.To);
                        break;
                    default:
                        throw new InternalCompilerError($"Missing Z80-family instruction selection for {instruction}.");
                }
                if (instruction.Result is { } result && homes[result] is { Low: < 6, Address: null } home &&
                    !redundant.Contains(result))
                {
                    resident[home.Low] = result;
                    if (result.Word && !home.ZeroHigh)
                    {
                        resident[home.Register(true)] = result;
                    }
                }
                storage.Finish(index);
            }
        }

        ScalarValue? StoredPair(int index, ScalarLocation source)
        {
            while (index > 0 && code[index - 1] is Instruction.EnterBranch or Instruction.ValidateNarrowing)
            {
                --index;
            }
            return index > 0 && code[index - 1] is Instruction.Write { Value.Word: true } write &&
                write.Destination == source && Available(write.Value) ? write.Value : null;
        }

        bool Available(ScalarValue source) =>
            homes.TryGetValue(source, out var home) && home is { Low: < 6, Address: null } &&
            resident[home.Low] == source && (!source.Word || resident[home.Register(true)] == source);

        void EmitBlockScope(ForSyntax? loop)
        {
            scopes.PushBlockScope();
            try
            {
                if (loop is not null)
                {
                    targetLowering.EnterForBody(loop);
                }
                EmitRegion();
            }
            finally
            {
                if (loop is not null)
                {
                    targetLowering.LeaveForBody();
                }
                scopes.PopScope();
            }
        }

        void EmitExpansion(Instruction.Enter enter)
        {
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
                    targetLowering.EnterExpandedCall(enter.Site, enter.Function);
                    try
                    {
                        EmitRegion();
                    }
                    finally
                    {
                        targetLowering.LeaveExpandedCall();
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

        bool SamePage(Instruction.Element element) =>
            (storage.Address(element.First) & 255) + element.Offset.MaximumIndex * element.Offset.Stride < 255;

        void NextLane(Instruction.Element element)
        {
            if (SamePage(element)) builder.Emit(0x2C); // INC L preserves carry.
            else builder.IncrementHl();
        }

        void StoreLow(Instruction.Element element)
        {
            if (builder.Dialect.StoreAToHlIncrement().Bytes.Length == 1)
            {
                builder.StoreAToHlIncrement();
            }
            else
            {
                builder.StoreHlA();
                NextLane(element);
            }
        }

        // Fold a forward move into this load only on a straight path.
        bool Advance(Instruction.Element source)
        {
            int next = position;
            while (next < code.Count && code[next] is Instruction.Read) ++next;
            if (!held.TryGetValue(next, out var previous) || previous.Address != source.Address ||
                code[next] is not Instruction.LoadElement load ||
                storage.Address(load.Source.First) <= storage.Address(source.First))
            {
                return false;
            }
            held[next] = previous with { Lane = 1 };
            return true;
        }

        void ElementAddress(Instruction.Element element, bool saveDe)
        {
            var stride = element.Offset.Stride;
            var field = EmitAddress(storage.Address(element.First));
            if (held.TryGetValue(position - 1, out var previous))
            {
                var origin = EmitAddress(storage.Address(previous.Address.First)) + previous.Lane;
                var delta = field - origin;
                var lastOffset = element.Offset.MaximumIndex * element.Offset.Stride;
                // Both endpoints must stay in the same page for every
                // reachable offset, including the previous word's high byte.
                bool samePage = Math.Min(origin, field) >> 8 == (Math.Max(origin, field) + lastOffset) >> 8;
                if (Math.Abs(delta) <= 3)
                {
                    for (int step = 0; step < Math.Abs(delta); ++step)
                    {
                        if (samePage)
                        {
                            builder.Emit((byte)(delta > 0 ? 0x2C : 0x2D)); // INC / DEC L
                        }
                        else if (delta > 0)
                        {
                            builder.IncrementHl();
                        }
                        else
                        {
                            builder.DecrementHl();
                        }
                    }
                }
                else if (samePage)
                {
                    builder.LoadAFromL();
                    builder.AddAImmediate(unchecked((byte)delta));
                    builder.LoadLFromA();
                }
                else
                {
                    if (saveDe)
                    {
                        PushTemporaryDe();
                    }
                    builder.LoadDe(unchecked((ushort)delta));
                    builder.AddHlDe();
                    if (saveDe)
                    {
                        PopTemporaryDe();
                    }
                }
                return;
            }
            if (offsets.TryGetValue(element.Offset, out var saved))
            {
                if (saved.InitializeAt == position - 1)
                {
                    Load(element.Index, false);
                    EmitMultiplyA(stride);
                    builder.StoreA(saved.Address);
                }
                else
                {
                    builder.LoadA(saved.Address);
                }
                stride = 1;
            }
            else
            {
                Load(element.Index, false);
            }
            saveDe &= stride == 2;
            if (saveDe)
            {
                PushTemporaryDe();
            }
            EmitElementAddressFromAToHl(field, stride, element.Offset.MaximumIndex * element.Offset.Stride);
            if (saveDe)
            {
                PopTemporaryDe();
            }
        }

        void StorePair(Home pair, ushort destination)
        {
            if (pair.Low == 5)
            {
                builder.StoreHlAbsolute(destination);
            }
            else
            {
                builder.StoreDeAbsolute(destination);
            }
        }

        void EmitPrimitive(Instruction.Primitive primitive)
        {
            var call = EvaluatedCall.Materialize(primitive, argument =>
            {
                var home = homes[argument];
                var address = home.Address ?? home.ArgumentSlot ??
                    throw new InternalCompilerError("A primitive needs fixed storage for its argument.");
                if (home.ArgumentSlot.HasValue)
                {
                    StorePair(home, EmitAddress(address));
                }
                return address;
            }, storage.Address);
            var value = primitive.Value;
            var emitted = value is null ? targetLowering.TryEmitCall(call)
                : value.Word ? targetLowering.TryEmitWordValueCall(call) : targetLowering.TryEmitValueCall(call);
            if (!emitted)
            {
                throw UnsupportedCall(call);
            }
            if (value is null)
            {
                return;
            }
            if (value.Word)
            {
                Move(new Home(5), homes[value], true);
            }
            else
            {
                Save(value, false);
            }
        }

        // A supply, a representation change and a proven resident read
        // all transfer the same lanes. No intermediate accumulator copy.
        void Transfer(ScalarValue input, ScalarValue output)
        {
            var to = homes[output];
            bool word = output.Word && !to.ZeroHigh;
            if (homes.TryGetValue(input, out var from) && from.Address is null)
            {
                Move(from, to, word);
                return;
            }
            Load(input, false);
            Save(output, false);
            if (word)
            {
                Load(input, true);
                Save(output, true);
            }
        }

        void Move(Home from, Home to, bool word)
        {
            if (to.Address is { } address)
            {
                if (word)
                {
                    StorePair(from, EmitAddress(address));
                }
                else
                {
                    if (from != Home.Accumulator)
                    {
                        builder.Emit((byte)(0x78 + from.Low));
                    }
                    builder.StoreA(EmitAddress(address));
                }
            }
            else if (from.Low != to.Low)
            {
                builder.Emit((byte)(0x40 + 8 * to.Low + from.Low)); // LD r,r'
                if (word)
                {
                    builder.Emit((byte)(0x40 + 8 * to.Register(true) + from.Register(true)));
                }
            }
        }

        void MoveWord(ScalarValue value, bool toBc)
        {
            if (value.Constant is { } bits)
            {
                if (toBc)
                {
                    builder.LoadBc((ushort)bits);
                }
                else
                {
                    builder.LoadDe((ushort)bits);
                }
                return;
            }
            var home = homes[value];
            if (home.Address is { } address)
            {
                if (toBc)
                {
                    builder.LoadBcAbsolute(EmitAddress(address));
                }
                else
                {
                    builder.LoadDeAbsolute(EmitAddress(address));
                }
            }
            else if (toBc)
            {
                builder.Emit((byte)(0x48 + home.Low), (byte)(0x40 + home.Low - 1));
            }
            else if (home.Low == 5)
            {
                builder.LoadDeFromHl();
            }
        }

        void Load(ScalarValue value, bool high)
        {
            if (value.Constant is { } number)
            {
                if (high)
                {
                    builder.LoadAImmediate((number >> 8) & 255);
                }
                else
                {
                    builder.LoadAConstant(number & 255);
                }
                return;
            }

            var home = homes[value];
            if (high && home.ZeroHigh)
            {
                builder.LoadAImmediate(0);
            }
            else if (home.Address is { } address)
            {
                builder.LoadA(EmitAddress(address + (high ? 1 : 0)));
            }
            else if (home != Home.Accumulator && (high || !home.LowInA))
            {
                builder.Emit((byte)(0x78 + home.Register(high))); // LD A,r
            }
        }

        void Save(ScalarValue value, bool high)
        {
            var home = homes[value];
            if (home.Address is { } address)
            {
                builder.StoreA(EmitAddress(address + (high ? 1 : 0)));
            }
            else if (home != Home.Accumulator)
            {
                var register = home.Register(high);
                var move = (byte)(0x47 + 8 * register); // LD r,A
                builder.Emit(move);
            }
        }

        void Branch(Instruction.Branch branch, string target, Instruction? previous)
        {
            const byte z = 0xCA, nz = 0xC2, carry = 0xDA, noCarry = 0xD2;
            var (left, test, right, when, _) = branch;
            // All byte ALU operations set Z on the result on both machines.
            if (previous is Instruction.Binary { To.Word: false } operation && operation.To == left &&
                right.Constant == 0 && test == Relation.Equal && homes[left] == Home.Accumulator)
            {
                builder.JumpAbsolute(when ? z : nz, target);
                return;
            }
            if (test == Relation.Less && left.Signed && right.Constant == 0)
            {
                Load(left, left.Word);
                builder.AddAFromA(); // sign bit into carry
                builder.JumpAbsolute(when ? carry : noCarry, target);
                return;
            }
            var end = builder.CreateLabel("comparison_end");
            if (left.Signed != right.Signed)
            {
                // Negative signed words are below every unsigned word, including zero.
                Load(left.Signed ? left : right, true);
                builder.AddAFromA();
                var answer = test == Relation.Less && left.Signed;
                builder.JumpAbsolute(carry, answer == when ? target : end);
            }

            void Compare(bool high)
            {
                var bias = high == left.Word && test == Relation.Less && left.Signed && right.Signed;
                if (right.Constant.HasValue || high && homes[right].ZeroHigh)
                {
                    int constant = right.Constant.GetValueOrDefault();
                    Load(left, high);
                    if (bias)
                    {
                        builder.XorImmediate(128);
                    }
                    var operand = ((constant >> (high ? 8 : 0)) & 255) ^ (bias ? 128 : 0);
                    if (operand == 0)
                    {
                        builder.OrAFromA(); // Z and carry match CP 0 on both machines
                    }
                    else
                    {
                        builder.CompareImmediate(operand);
                    }
                    return;
                }
                if (!bias && homes[right] is { Address: null } register)
                {
                    Load(left, high);
                    builder.Emit((byte)(0xB8 + register.Register(high))); // CP r
                    return;
                }
                Load(right, high);
                if (bias)
                {
                    builder.XorImmediate(128);
                }
                builder.LoadBFromA();
                Load(left, high);
                if (bias)
                {
                    builder.XorImmediate(128);
                }
                builder.CompareB();
            }

            // CP supplies the low borrow to SBC. Biasing the two sign bits
            // orders the full signed domain, including differences that overflow.
            if (left.Word && test == Relation.Less && left.Signed == right.Signed &&
                (right.Constant is { } bits ? (bits & 255) != 0 : homes[right].Address is null))
            {
                bool immediate = right.Constant.HasValue || homes[right].ZeroHigh;
                bool signed = left.Signed;
                if (signed && !immediate)
                {
                    Load(right, true);
                    builder.XorImmediate(128);
                    builder.LoadBFromA();
                }
                Compare(false);
                Load(left, true);
                if (signed)
                {
                    // Invert bit 7 and restore the borrow from the low comparison.
                    builder.Emit(0x17, 0x3F, 0x1F); // RLA / CCF / RRA
                }
                if (immediate)
                {
                    builder.Emit(0xDE, (byte)((right.Constant.GetValueOrDefault() >> 8) ^ (signed ? 128 : 0)));
                }
                else
                {
                    builder.Emit((byte)(0x98 + (signed ? 0 : homes[right].Register(true))));
                }
                builder.JumpAbsolute(when ? carry : noCarry, target);
                return;
            }

            if (left.Word)
            {
                Compare(true);
                if (test == Relation.Less && right.Constant is { } limit && (limit & 255) == 0)
                {
                    builder.JumpAbsolute(when ? carry : noCarry, target);
                    builder.Label(end);
                    return;
                }
                if (test == Relation.Less)
                {
                    builder.JumpAbsolute(carry, when ? target : end);
                }
                builder.JumpAbsolute(nz, when ? end : target);
            }
            Compare(false);
            builder.JumpAbsolute(test == Relation.Equal ? (when ? z : nz) : (when ? carry : noCarry), target);
            builder.Label(end);
        }

        bool TryComputePair(Instruction.Binary binary, bool freeDe)
        {
            if (!binary.To.Word || binary.Operator is not ("+" or "-") ||
                homes.GetValueOrDefault(binary.Left) is not { Low: 3 or 5, ZeroHigh: false } pair)
            {
                return false;
            }
            if (homes[binary.To].Low != pair.Low)
            {
                // DE can remain live. A commuted sum or a constant
                // displacement only needs the result pair as scratch.
                if (pair.Low != 3 || homes[binary.To].Low != 5) return false;
                if (binary.Right.Constant is { } offset)
                {
                    builder.LoadHl(unchecked((ushort)(binary.Operator == "+" ? offset : -offset)));
                }
                else if (binary.Operator != "+" || homes.GetValueOrDefault(binary.Right) is not { Low: 5, ZeroHigh: false })
                {
                    return false;
                }
                builder.AddHlDe();
                return true;
            }
            if (binary.Right.Constant is 1 or 2)
            {
                // Both pairs can step a dying value without touching the
                // other pair, which may still hold an element address.
                for (int step = 0; step < binary.Right.Constant.Value; ++step)
                {
                    if (pair.Low == 3)
                    {
                        if (binary.Operator == "+") builder.IncrementDe();
                        else builder.DecrementDe();
                    }
                    else if (binary.Operator == "+")
                    {
                        builder.IncrementHl();
                    }
                    else
                    {
                        builder.DecrementHl();
                    }
                }
                return true;
            }
            if (pair.Low != 5)
            {
                return false;
            }
            if (homes.GetValueOrDefault(binary.Right) is { Low: 3, ZeroHigh: false })
            {
                if (binary.Operator == "+")
                {
                    builder.AddHlDe();
                }
                else
                {
                    builder.SubtractDeFromHl();
                }
                return true;
            }
            if (!freeDe || binary.Right.Constant is not { } number)
            {
                return false;
            }
            builder.LoadDe(unchecked((ushort)(binary.Operator == "+" ? number : -number)));
            builder.AddHlDe();
            return true;
        }

        // A byte used immediately can stay in A. The second operand is either encoded
        // in the instruction, already in a register or fetched from a spill through B.
        void Compute(string op, ScalarValue? left, ScalarValue right, ScalarValue? result, Instruction.Element? destination = null)
        {
            // With a memory destination HL points at the low byte. Moving
            // to the next lane must preserve carry or borrow.
            bool word = result?.Word ?? right.Word;
            if (left is null && !word && right.Constant == 1 && op is "+" or "-")
            {
                if (op == "+")
                {
                    builder.IncrementAtHl();
                }
                else
                {
                    builder.DecrementAtHl();
                }
                return;
            }
            Lane(false);
            if (word)
            {
                Lane(true);
            }

            void Lane(bool high)
            {
                var opcode = op switch
                {
                    "+" => high ? 0x88 : 0x80,
                    "-" => high ? 0x98 : 0x90,
                    "&" => 0xA0,
                    "|" => 0xB0,
                    "^" => 0xA8,
                    _ => throw new InternalCompilerError($"Unknown scalar operator {op}."),
                };
                if (right.Constant.HasValue || high && homes[right].ZeroHigh)
                {
                    var part = (byte)(right.Constant.GetValueOrDefault() >> (high ? 8 : 0));
                    if (left is not null && word && (op == "&" && part == 0 || op == "|" && part == 255))
                    {
                        builder.LoadAConstant(part);
                    }
                    else if (word && (op == "&" && part == 255 || op is "|" or "^" && part == 0))
                    {
                        LoadLeft();
                    }
                    else if (!word && part == 1 && op is "+" or "-")
                    {
                        LoadLeft();
                        if (op == "+")
                        {
                            builder.IncrementA();
                        }
                        else
                        {
                            builder.DecrementA();
                        }
                    }
                    else
                    {
                        LoadLeft();
                        builder.Emit((byte)(opcode + 0x46), part);
                    }
                }
                else if (homes[right] == Home.Accumulator && left is not null && homes[left] is { Address: null } other)
                {
                    builder.Emit((byte)(opcode + other.Low));
                }
                else
                {
                    var register = homes[right].Register(high);
                    if (homes[right].Address is not null || homes[right] == Home.Accumulator)
                    {
                        Load(right, high);
                        builder.LoadBFromA();
                        register = 0;
                    }
                    LoadLeft();
                    builder.Emit((byte)(opcode + register));
                }
                if (result is not null)
                {
                    Save(result, high);
                }
                else if (word && !high)
                {
                    StoreLow(destination!);
                }
                else
                {
                    builder.StoreHlA();
                }

                void LoadLeft()
                {
                    if (left is null)
                    {
                        builder.LoadAFromHl();
                    }
                    else
                    {
                        Load(left, high);
                    }
                }
            }
        }
    }

    private readonly record struct Pointer(Instruction.ElementAddress Address, int Lane);

    // Decide address reuse on IR before allocating any offset slots.
    // The logical field is resolved only after its declaration is bound.
    private static Dictionary<int, Pointer> HeldAddresses(IReadOnlyList<Instruction> code,
        IReadOnlyList<FunctionBlock> blocks, Dictionary<ScalarValue, Home>? homes)
    {
        var held = new Dictionary<int, Pointer>();
        var exits = new Dictionary<FunctionBlock, Pointer?>();
        // A block ending in an address definition has a known exit even
        // before its predecessors have been visited. Seed these first so
        // both tests of a rotated loop can agree at the body entrance.
        foreach (var block in blocks)
        {
            exits[block] = Walk(block, null, false);
        }
        foreach (var block in blocks)
        {
            var pointer = block.Predecessors.Count == 0 ? null : exits[block.Predecessors[0]];
            if (pointer.HasValue && block.Predecessors.Any(p => exits[p] != pointer))
            {
                pointer = null;
            }
            exits[block] = Walk(block, pointer, true);
        }
        return held;

        Pointer? Walk(FunctionBlock block, Pointer? pointer, bool record)
        {
            for (int i = block.Start; i < block.End; i++)
            {
                var op = code[i];
                if ((op.Clobbers & Hl) != 0 ||
                    op is Instruction.Arithmetic or Instruction.TextSink or Instruction.EndText or Instruction.Supply)
                {
                    pointer = null;
                }
                var address = op switch
                {
                    Instruction.LoadElement load => new Pointer(load.Source.Address, load.Value.Word ? 1 : 0),
                    Instruction.StoreElement store => new Pointer(store.Destination.Address, store.Value.Word ? 1 : 0),
                    _ => (Pointer?)null
                };
                if (address is { } next)
                {
                    if (record && pointer is { } previous && previous.Address.Offset == next.Address.Offset)
                    {
                        held.Add(i, previous);
                    }
                    pointer = next;
                }
                if (homes is not null && op.Result is { } value && homes.GetValueOrDefault(value) is { Low: 4 or 5, Address: null })
                {
                    pointer = null;
                }
            }
            return pointer;
        }
    }

    // Register codes of C, DE and HL are identical on both dialects.
    private readonly record struct Home(int Low, int? Address = null, int? ArgumentSlot = null, bool ZeroHigh = false, bool LowInA = false)
    {
        public static Home Reload => new(8);
        public static Home Destination => new(9);
        public static Home Accumulator => new(7);
        public int Register(bool high) => high ? Low - 1 : Low;
    }

    private Dictionary<ScalarValue, Home> PlanRegisters(IReadOnlyList<Instruction> code, ValueCosts costs,
        out HashSet<int> preserveDe, out ValueCosts.Slots spills)
    {
        preserveDe = [];
        var lastUse = new Dictionary<ScalarValue, int>();
        var nextClobber = new int[code.Count];
        var clobber = code.Count;
        // Price the index reload, scaling and base addition lost by putting
        // data in a live pointer. Recheck actual availability after allocation.
        var pointers = HeldAddresses(code, FunctionBlock.Partition(code), null);
        var loss = new int[code.Count];
        var nextAddress = new int[code.Count];
        var addressAt = code.Count;
        for (var i = code.Count - 1; i >= 0; --i)
        {
            nextClobber[i] = clobber;
            nextAddress[i] = addressAt;
            if (code[i] is Instruction.LoadElement or Instruction.StoreElement)
            {
                addressAt = i;
            }
            if (pointers.TryGetValue(nextAddress[i], out var pointer))
            {
                var stride = pointer.Address.Offset.Stride;
                loss[i] = costs.Weight(nextAddress[i]) * (8 + int.Log2(stride) + int.PopCount(stride) - 1);
            }
            // A fixed byte shift touches only A and flags. Spilling its siblings
            // would require scratch RAM even for inline byte-only expressions.
            if (code[i].Clobbers == -1 ||
                code[i] is Instruction.Arithmetic and not { Operator: "<<" or ">>", To.Word: false, Right.Constant: not null })
            {
                clobber = i;
            }
            foreach (var input in code[i].Inputs)
            {
                lastUse.TryAdd(input, i);
            }
        }

        var homes = new Dictionary<ScalarValue, Home>();
        // A lane is occupied between its definition and its last use. Both
        // operands die before the result, so their lanes are free at that point.
        var occupied = new byte[code.Count];
        var liveDe = new bool[code.Count];
        var arguments = new HashSet<ScalarValue>();
        var nativeStores = builder.Dialect.StoreHlAbsolute(0).Cycles < 2 * builder.Dialect.StoreAAbsolute(0).Cycles;
        var candidates = new List<(int Start, int End, ScalarValue Value, int Benefit)>();
        for (int i = 0; i < code.Count; ++i)
        {
            if (code[i].Result is not { } result)
            {
                continue;
            }

            var until = lastUse.GetValueOrDefault(result, i);
            // An empty expression expansion only records source context. It
            // cannot change the accumulator between a definition and its use.
            var next = i + 1;
            while (next + 1 < until && code[next] is Instruction.Enter { Statement: false } &&
                code[next + 1] is Instruction.Leave)
            {
                next += 2;
            }
            if (!result.Word && until == next && code[until] switch
            {
                Instruction.StoreElement store => store.Destination.Index == result && store.Value != result,
                Instruction.Write or Instruction.Convert or Instruction.TableRead or Instruction.Supply or Instruction.LoadElement => true,
                Instruction.Binary binary => binary.Left == result && binary.Right.Constant.HasValue ||
                    binary.Right == result && binary.Left != result && binary.Operator is "+" or "&" or "|" or "^",
                Instruction.Branch branch => branch.Left == result && branch.Right.Constant.HasValue,
                _ => false,
            })
            {
                homes.Add(result, Home.Accumulator);
                continue;
            }

            // Emit lanes straight into their final home when a pair store
            // would itself unpack both bytes through the accumulator.
            if (!nativeStores && result.Word && until == i + 1 && code[until] is Instruction.Write { Destination.Independent: true } &&
                code[i] is Instruction.Convert or Instruction.Binary or Instruction.Read or Instruction.LoadElement)
            {
                homes.Add(result, Home.Destination);
                continue;
            }
            var pairArgument = nativeStores && result.Word && until <= nextClobber[i] && code[until] is Instruction.Primitive;
            var lastOperand = until == nextClobber[i] && code[until] is Instruction.Arithmetic;
            if (pairArgument)
            {
                arguments.Add(result);
            }
            // An independent read already has a fixed home. Moving it to
            // the consumer costs one read per use and no store. Do not
            // lengthen its storage lifetime through a declaration or call.
            int traffic = costs.Traffic(result, i);
            int spill = 3 * traffic;
            // A fixed array field may alias another field, but still has
            // stable storage up to a single branch with no intervening effects.
            if (code[i] is Instruction.Read { Source.Address: null } && until > i && next == until - 1 &&
                code[until - 1] is Instruction.Binary && code[until] is Instruction.Branch &&
                costs.Stable(i, until) && !code[until - 1].Inputs.Contains(result))
            {
                homes.Add(result, Home.Reload);
                continue;
            }
            if (code[i] is Instruction.Read { Source.Independent: true } && until > i &&
                costs.Stable(i, until) && code[until] is Instruction.Binary or Instruction.Branch or Instruction.Arithmetic or Instruction.Predicate or Instruction.Convert { HighByte: true })
            {
                homes.Add(result, Home.Reload);
                if (code[until] is Instruction.Predicate or Instruction.Convert { HighByte: true } ||
                    until == i + 1 && code[until] is Instruction.Branch or Instruction.Binary &&
                    !(nativeStores && result.Word && code[until] is Instruction.Binary { Right.Constant: not null }))
                {
                    continue;
                }
                spill -= 3 * costs.Weight(i) * (result.Word ? 2 : 1);
            }
            if (until < nextClobber[i] && code[until] is not Instruction.Primitive || pairArgument || lastOperand)
            {
                int benefit = spill - traffic;
                candidates.Add((i, until, result, benefit));
            }
        }

        // Price conflicting intervals before assigning either one. Prefer
        // greater savings per occupied instruction, including both lanes.
        foreach (var (i, until, result, benefit) in candidates.OrderByDescending(c =>
            (double)c.Benefit / Math.Max(1, c.End - c.Start)))
        {
            // The high byte need not occupy a lane if its only consumer
            // can use the implicit zero directly in the high operation.
            bool zero = until == i + 1 && code[until] is Instruction.Binary or Instruction.Branch or Instruction.StoreElement { Update: not null } &&
                code[i] is Instruction.Convert { Value: { Word: false, Signed: false }, To.Word: true };
            var choices = !result.Word || zero ? ByteRegisters
                : loss[i] > 0 || code[i] is Instruction.LoadElement && code[until] is not (Instruction.Binary { Right.Constant: not null } or Instruction.Write)
                    ? ElementRegisters : WordRegisters;
            int end = Math.Max(i + 1, until);
            foreach (var low in choices)
            {
                if (low >= 4 && loss[i] > 0 && loss[i] >= benefit ||
                    until > nextAddress[i] && low >= 4 ||
                    until == nextAddress[i] && low >= 4 && code[until] is Instruction.StoreElement store && store.Value == result)
                {
                    continue;
                }
                int mask = result.Word && !zero ? 3 << (low - 1) : 1 << low;
                int j = i;
                while (j < end && (occupied[j] & mask) == 0 && (j == i || (code[j].Clobbers & mask) == 0))
                {
                    ++j;
                }
                if (j != end)
                {
                    continue;
                }
                for (j = i; j < end; ++j)
                {
                    occupied[j] |= (byte)mask;
                    liveDe[j] |= j > i && low is 2 or 3;
                }
                homes[result] = new Home(low, ZeroHigh: zero);
                break;
            }
        }

        spills = new ValueCosts.Slots(costs);
        for (int i = 0; i < code.Count; ++i)
        {
            if (code[i] is Instruction.LoadElement or Instruction.StoreElement or Instruction.Binary or Instruction.Write &&
                (liveDe[i] ||
                 code[i] is Instruction.StoreElement write && homes.GetValueOrDefault(write.Value).Low is 2 or 3))
            {
                preserveDe.Add(i);
            }
            // Reading a word through HL already leaves the low byte in A.
            // A lane-wise constant operation consumes it before touching H.
            if (code[i] is Instruction.LoadElement { Value.Word: true } read &&
                homes.GetValueOrDefault(read.Value) is { Low: 5 } pair &&
                lastUse.GetValueOrDefault(read.Value) == i + 1 &&
                code[i + 1] is Instruction.Binary { Right.Constant: not null } binary && binary.Left == read.Value &&
                homes.GetValueOrDefault(binary.To).Low != 5)
            {
                homes[read.Value] = pair with { LowInA = true };
            }
            if (code[i].Result is not { } result || homes.ContainsKey(result) && !arguments.Contains(result))
            {
                continue;
            }
            var until = lastUse.GetValueOrDefault(result, i);
            spills.Add(result, i, until);
        }
        return homes;
    }

    private Dictionary<ScalarValue, Home> AllocateValues(IReadOnlyList<Instruction> code, ValueCosts costs,
        out HashSet<int> preserveDe)
    {
        var homes = PlanRegisters(code, costs, out preserveDe, out var spills);
        spills.Assign((slot, word) =>
        {
            var name = scopes.DeclareScopedVariableName($"$spill{slot}");
            var address = DeclareVariable(name, word ? "u16" : "u8", StorageOrigin.CompilerTemporary,
                scopes.IsInsideScope ? StoragePlacement.Temporary : StoragePlacement.Scalar, pinned: false);
            // This slot is shared by unrelated expressions in the function.
            // No single source location describes all of its uses.
            storageRecorder.Record(word ? 2 : 1, address, "expression value",
                "needed at or across a call, or out of registers", default);
            return address;
        }, (result, address) => homes[result] = homes.TryGetValue(result, out var pair)
            ? pair with { ArgumentSlot = address }
            : new Home(0, address));
        return homes;
    }

    private static readonly int[] ElementRegisters = [3, 5];
    private static readonly int[] WordRegisters = [5, 3];
    private static readonly int[] ByteRegisters = [1, 3, 2, 5, 4];
}
