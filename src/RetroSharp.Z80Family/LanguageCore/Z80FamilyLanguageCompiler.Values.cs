namespace RetroSharp.Z80Family;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class Z80FamilyLanguageCompiler
{
    private int dynamicDepth;

    private OperandKind[] ClassifyOperands(FunctionSyntax function)
    {
        var kinds = new OperandKind[function.Parameters.Count];
        var descriptor = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        foreach (var operand in descriptor.CompileTimeOperands)
        {
            kinds[operand.Slot] = operand.Role == TargetIntrinsicOperandRole.Storage
                ? OperandKind.Storage : OperandKind.Constant;
        }
        return kinds;
    }

    internal bool IsSetupPosition => dynamicDepth == 0;

    internal void EmitMain(BlockSyntax block) => CompileValues(block);

    private void CompileValues(BlockSyntax block)
    {
        var lowering = new FunctionLowering(program.Functions, program.SharedBodyPlan, OperandLeafType, declarations, program.Enums,
            storageAccess, storageRecorder.Spell,
            name => program.GeneratedRomTables.GetValueOrDefault(name)?.Label, targetLowering.ResourceOperands,
            ClassifyOperands);
        var code = lowering.Lower(block);

        builder.ElementAddresses.Forget();
        var addresses = new Dictionary<ScalarLocation, int>();
        if (!scopes.IsInsideScope)
        {
            // The program's initial scalar variables precede compiler scratch.
            // Stop at the first other allocation. In particular a scoped array
            // can fill the local region and move later scalars to extended RAM.
            var depth = 0;
            foreach (var instruction in code)
            {
                if (instruction is Instruction.OpenScope or Instruction.Enter or Instruction.EnterBranch or Instruction.TextSink)
                {
                    ++depth;
                }
                else if (instruction is Instruction.Leave or Instruction.EndText)
                {
                    --depth;
                }
                else if (instruction is Instruction.Declare declaration)
                {
                    if (depth != 0 || declaration.Local.IsTransient ||
                        !declaration.Locations.TryGetValue(declaration.Local.Name, out var scalar))
                    {
                        break;
                    }
                    addresses.Add(scalar, declarations.ReserveScalar(declaration.Local));
                }
            }
        }
        var homes = AllocateValues(code, out var preserveDe);
        int Address(ScalarLocation location) => location.Address ?? addresses[location];
        var labels = code.OfType<Instruction.Start>().ToDictionary(start => start.Label, start => builder.CreateLabel(start.Label.Name));
        var lifetimes = new LocationLifetimes(code, FunctionBlock.Partition(code));
        var owners = new Dictionary<int, int>();
        var position = 0;
        EmitRegion();
        builder.ElementAddresses.Forget();

        void EmitRegion()
        {
            while (position < code.Count)
            {
                var index = position++;
                if (lifetimes.LiveAtEntry(index) is { } live)
                {
                    foreach (var (binding, owner) in owners)
                    {
                        localStorage.SetOwnerLive(owner, live.Contains(binding));
                    }
                }
                var instruction = code[index];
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
                        Declare(index, declare);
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
                        ReadTableByte(lookup.Table);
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
                        builder.Label(labels[start.Label]);
                        break;
                    case Instruction.Jump jump:
                        builder.JumpAbsolute(labels[jump.Target]);
                        break;
                    case Instruction.Branch branch:
                        Branch(branch, labels[branch.Target], index > 0 ? code[index - 1] : null);
                        break;
                    case Instruction.LoadElement load:
                        ElementAddress(load.Source, preserveDe.Contains(index));
                        if (load.Value.Word)
                        {
                            builder.LoadAFromHlIncrement();
                            builder.LoadBFromA();
                            builder.LoadAFromHl();
                            Save(load.Value, true);
                            builder.LoadAFromB();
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
                        Load(store.Value, false);
                        if (store.Value.Word)
                        {
                            builder.StoreAToHlIncrement();
                            Load(store.Value, true);
                        }
                        builder.StoreHlA();
                        break;
                    case Instruction.Read read:
                        if (read.Value.Word && homes[read.Value] is { Address: null } pair)
                        {
                            var source = EmitAddress(Address(read.Source));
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
                        builder.ReadA(EmitAddress(Address(read.Source)));
                        Save(read.Value, false);
                        if (read.Value.Word)
                        {
                            builder.ReadA(EmitAddress(Address(read.Source) + 1));
                            Save(read.Value, true);
                        }
                        break;
                    case Instruction.Write write:
                        if (write.Target is { } target)
                        {
                            RequireMutableAssignmentTarget(target);
                        }
                        if (write.Value is { Word: true, Constant: null } &&
                            homes[write.Value] is { Address: null } stored)
                        {
                            var destination = EmitAddress(Address(write.Destination));
                            StorePair(stored, destination);
                            break;
                        }
                        Load(write.Value, false);
                        builder.StoreA(EmitAddress(Address(write.Destination)));
                        if (write.Value.Word)
                        {
                            Load(write.Value, true);
                            builder.StoreA(EmitAddress(Address(write.Destination) + 1));
                        }
                        break;
                    case Instruction.Invoke call:
                        CallSharedBody(call.Body);
                        break;
                    case Instruction.Convert cast:
                        if (homes.TryGetValue(cast.Value, out var from) && (!cast.To.Word || cast.Value.Word))
                        {
                            var to = homes[cast.To];
                            if (from.Low == to.Low && from.Address == to.Address)
                            {
                                break;
                            }
                            if (!from.Address.HasValue && !to.Address.HasValue)
                            {
                                builder.Emit((byte)(0x40 + 8 * to.Low + from.Low)); // LD r,r'
                                if (cast.To.Word)
                                {
                                    builder.Emit((byte)(0x40 + 8 * to.Register(true) + from.Register(true)));
                                }
                                break;
                            }
                        }
                        Load(cast.Value, false);
                        Save(cast.To, false);
                        if (cast.To.Word)
                        {
                            if (cast.Value.Word)
                            {
                                Load(cast.Value, true);
                            }
                            else if (cast.Value.Signed)
                            {
                                builder.AddAFromA();
                                builder.SbcAFromA();
                            }
                            else
                            {
                                builder.LoadAImmediate(0);
                            }
                            Save(cast.To, true);
                        }
                        break;
                    case Instruction.Arithmetic arithmetic:
                        Calculate(arithmetic, Load, MoveWord);
                        if (!arithmetic.To.Word)
                        {
                            Save(arithmetic.To, false);
                        }
                        else if (homes[arithmetic.To].Address is { } spill)
                        {
                            builder.StoreDeAbsolute(EmitAddress(spill));
                        }
                        else if (homes[arithmetic.To].Low == 5)
                        {
                            builder.Emit(0x6B, 0x62); // LD L,E / LD H,D
                        }
                        break;
                    case Instruction.Binary binary:
                        if (TryComputePair(binary, !preserveDe.Contains(index)))
                        {
                            break;
                        }
                        Compute(binary, false);
                        if (binary.To.Word)
                        {
                            Compute(binary, true);
                        }
                        break;
                    default:
                        throw new InternalCompilerError($"Missing Z80-family instruction selection for {instruction}.");
                }
                foreach (var local in lifetimes.EndingAt(index))
                {
                    if (!owners.TryGetValue(local, out var owner))
                    {
                        continue;
                    }
                    if (lifetimes.CanRelease(local, index))
                    {
                        owners.Remove(local);
                        localStorage.ReleaseOwner(owner);
                    }
                    else
                    {
                        localStorage.SetOwnerLive(owner, false);
                    }
                }
            }
        }

        void Declare(int index, Instruction.Declare declaration)
        {
            var local = declaration.Local;
            var scoped = scopes.IsInsideScope;
            if (scoped)
            {
                var owner = scopes.NewOwner();
                owners.Add(index, owner);
                localStorage.BeginOwner(owner);
            }
            try
            {
                if (declaration.Locations.TryGetValue(local.Name, out var scalar))
                {
                    if (local.IsTransient)
                    {
                        // The layout pass and emission must agree on each slot's
                        // identity, even when it has no user-visible name.
                        var name = scopes.DeclareScopedVariableName($"$capture{index}");
                        scopes.MapScopedVariableName(local.Name, name);
                        var slot = DeclareVariable(name, local.Type, StorageOrigin.CompilerTemporary,
                            scoped ? StoragePlacement.Temporary : StoragePlacement.Scalar, pinned: false);
                        storageRecorder.Record(LocalStorageTypes.StorageSize(local.Type), slot,
                            "captured value", "needed across statements", local.Span);
                        addresses.Add(scalar, slot);
                    }
                    else if (!addresses.ContainsKey(scalar))
                    {
                        addresses.Add(scalar, declarations.ReserveScalar(local));
                    }
                    return;
                }
                // A fixed aggregate has no initializer expression. The layout owner binds
                // its fields and clears each physical byte once, even for overlapping fields.
                declarations.ReserveAggregate(local);
                foreach (var (name, location) in declaration.Locations)
                {
                    addresses.Add(location, RawVariableAddress(name));
                }
            }
            finally
            {
                if (scoped)
                {
                    localStorage.EndOwner();
                }
            }
        }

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

        void ElementAddress(Instruction.Element element, bool saveDe)
        {
            var stride = element.Aggregate is { } name
                ? storageAccess.StructArrayLayoutFor(name).Stride
                : LocalStorageTypes.StorageSize(element.First.Type);
            Load(element.Index, false);
            if (saveDe)
            {
                PushTemporaryDe();
            }
            EmitElementAddressFromAToHl(EmitAddress(Address(element.First)), stride);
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
            var call = primitive.Site;
            if (primitive.Arguments.Count > 0)
            {
                var arguments = call.Parameters.ToArray();
                foreach (var (slot, argument) in primitive.Arguments)
                {
                    var source = arguments[slot];
                    if (argument.Constant is { } bits)
                    {
                        var number = argument.Signed ? argument.Word ? (short)bits : (sbyte)bits : bits;
                        arguments[slot] = new ConstantSyntax(number.ToString(System.Globalization.CultureInfo.InvariantCulture)).From(source);
                    }
                    else
                    {
                        var home = homes[argument];
                        var address = home.Address ?? home.ArgumentSlot ??
                            throw new InternalCompilerError("A primitive needs fixed storage for its argument.");
                        if (home.ArgumentSlot.HasValue)
                        {
                            StorePair(home, EmitAddress(address));
                        }
                        arguments[slot] = new EvaluatedArgument(source, new ArgumentStorage(address, argument.Type), argument.Type).From(source);
                    }
                }
                call = new EvaluatedCall(call, arguments).From(call);
            }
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
                builder.LoadAFromL();
                Save(value, false);
                builder.LoadAFromH();
                Save(value, true);
            }
            else
            {
                Save(value, false);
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
                builder.LoadAImmediate((number >> (high ? 8 : 0)) & 255);
                return;
            }

            var home = homes[value];
            if (home.Address is { } address)
            {
                builder.LoadA(EmitAddress(address + (high ? 1 : 0)));
            }
            else if (home != Home.Accumulator)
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
                builder.Emit((byte)(0x47 + 8 * home.Register(high))); // LD r,A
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
                if (right.Constant is { } constant)
                {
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
                homes.GetValueOrDefault(binary.Left).Low != 5 || homes[binary.To].Low != 5)
            {
                return false;
            }
            if (homes.GetValueOrDefault(binary.Right).Low == 3)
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
            if (binary.Right.Constant is not { } number)
            {
                return false;
            }
            if (number is not (1 or 2))
            {
                if (!freeDe)
                {
                    return false;
                }
                builder.LoadDe(unchecked((ushort)(binary.Operator == "+" ? number : -number)));
                builder.AddHlDe();
                return true;
            }
            for (var step = 0; step < number; ++step)
            {
                if (binary.Operator == "+")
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

        // A byte used immediately can stay in A. The second operand is either encoded
        // in the instruction, already in a register or fetched from a spill through B.
        void Compute(Instruction.Binary binary, bool high)
        {
            var opcode = binary.Operator switch
            {
                "+" => high ? 0x88 : 0x80,
                "-" => high ? 0x98 : 0x90,
                "&" => 0xA0,
                "|" => 0xB0,
                "^" => 0xA8,
                _ => throw new InternalCompilerError($"Unknown scalar operator {binary.Operator}."),
            };
            if (binary.Right.Constant is { } number)
            {
                Load(binary.Left, high);
                var part = (byte)(number >> (high ? 8 : 0));
                if (!binary.To.Word && part == 1 && binary.Operator is "+" or "-")
                {
                    if (binary.Operator == "+")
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
                    builder.Emit((byte)(opcode + 0x46), part);
                }
            }
            else
            {
                var right = homes[binary.Right];
                var register = right.Register(high);
                if (right.Address is not null)
                {
                    Load(binary.Right, high);
                    builder.LoadBFromA();
                    register = 0;
                }
                Load(binary.Left, high);
                builder.Emit((byte)(opcode + register));
            }
            Save(binary.To, high);
        }
    }

    // Register codes of C, DE and HL are identical on both dialects. No register
    // survives a shared call. Its callee must also avoid every live spill in its caller.
    private readonly record struct Home(int Low, int? Address = null, int? ArgumentSlot = null)
    {
        public static Home Accumulator => new(7);
        public int Register(bool high) => high ? Low - 1 : Low;
    }

    private Dictionary<ScalarValue, Home> AllocateValues(IReadOnlyList<Instruction> code,
        out HashSet<int> preserveDe)
    {
        preserveDe = [];
        var lastUse = new Dictionary<ScalarValue, int>();
        var nextClobber = new int[code.Count];
        var clobber = code.Count;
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
            // A fixed byte shift touches only A and flags. Spilling its siblings
            // would require scratch RAM even for inline byte-only expressions.
            if ((code[i].Effects & InstructionEffects.Call) != 0 ||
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
        var registers = new int[6];
        var spills = new List<(bool Word, int Address, int Until)>();
        for (var i = 0; i < code.Count; ++i)
        {
            // Element addressing clobbers HL, A, B and DE. Keep C live and
            // protect DE only while forming the address, including a store's value.
            if (code[i] is Instruction.LoadElement or Instruction.StoreElement or Instruction.Binary &&
                (registers[2] > i || registers[3] > i ||
                 code[i] is Instruction.StoreElement write && homes.GetValueOrDefault(write.Value).Low is 2 or 3))
            {
                preserveDe.Add(i);
            }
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
                Instruction.Write or Instruction.Convert or Instruction.TableRead or Instruction.Supply or Instruction.LoadElement => true,
                Instruction.Binary binary => binary.Left == result && binary.Right.Constant.HasValue,
                Instruction.Branch branch => branch.Left == result && branch.Right.Constant.HasValue,
                _ => false,
            })
            {
                homes.Add(result, Home.Accumulator);
                continue;
            }

            // A result may take the dying input's registers. Both lanes are consumed
            // low first, and a word only ever occupies an aligned pair.
            // A word consumed at the call can be stored in its argument slot
            // with a single pair transfer. Do not keep it across an earlier call.
            var pairArgument = result.Word && until == nextClobber[i] && code[until] is Instruction.Primitive;
            var lastOperand = until == nextClobber[i] && code[until] is Instruction.Arithmetic;
            if (until < nextClobber[i] || pairArgument || lastOperand)
            {
                foreach (var low in result.Word ? WordRegisters : ByteRegisters)
                {
                    if (until > nextAddress[i] && low >= 4 ||
                        until == nextAddress[i] && low >= 4 &&
                        code[until] is Instruction.StoreElement store && store.Value == result)
                    {
                        continue;
                    }
                    if (registers[low] <= i && (!result.Word || registers[low - 1] <= i))
                    {
                        registers[low] = until;
                        if (result.Word)
                        {
                            registers[low - 1] = until;
                        }
                        homes.Add(result, new Home(low));
                        break;
                    }
                }
            }

            if (!pairArgument && homes.ContainsKey(result))
            {
                continue;
            }

            var slot = spills.FindIndex(s => s.Word == result.Word && s.Until <= i);
            if (slot < 0)
            {
                slot = spills.Count;
                var name = scopes.DeclareScopedVariableName($"$spill{slot}");
                var address = DeclareVariable(name, result.Word ? "u16" : "u8", StorageOrigin.CompilerTemporary,
                    scopes.IsInsideScope ? StoragePlacement.Temporary : StoragePlacement.Scalar, pinned: false);
                // This slot is shared by unrelated expressions in the function.
                // No single source location describes all of its uses.
                storageRecorder.Record(result.Word ? 2 : 1, address, "expression value",
                    "needed at or across a call, or out of registers", default);
                spills.Add((result.Word, address, until));
            }
            var spill = spills[slot];
            spills[slot] = (spill.Word, spill.Address, until);
            homes[result] = homes.TryGetValue(result, out var pair)
                ? pair with { ArgumentSlot = spill.Address }
                : new Home(0, spill.Address);
        }
        return homes;
    }

    private static readonly int[] WordRegisters = [5, 3];
    private static readonly int[] ByteRegisters = [1, 3, 2, 5, 4];
}
