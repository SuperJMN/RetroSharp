namespace RetroSharp.Z80Family;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class Z80FamilyLanguageCompiler
{
    private bool TryCompileValues(BlockSyntax block)
    {
        var lowering = new FunctionLowering(program.Functions, program.SharedBodyPlan, Operands,
            storageAccess, scopes, storageRecorder.Spell,
            name => program.GeneratedRomTables.GetValueOrDefault(name)?.Label, targetLowering.IsDeclaration,
            targetLowering.ValidateNarrowing);
        if (lowering.Lower(block) is not { } code)
        {
            return false;
        }

        builder.ElementAddresses.Forget();
        var homes = AllocateValues(code, block.Span);
        var labels = code.OfType<Instruction.Start>().ToDictionary(start => start.Label, start => builder.CreateLabel(start.Label.Name));
        var position = 0;
        EmitRegion();
        builder.ElementAddresses.Forget();
        return true;

        void EmitRegion()
        {
            while (position < code.Count)
            {
                var instruction = code[position++];
                switch (instruction)
                {
                    case Instruction.Enter enter:
                        EmitExpansion(enter);
                        break;
                    case Instruction.Leave:
                        return;
                    case Instruction.Primitive primitive:
                        EmitPrimitive(primitive);
                        break;
                    case Instruction.TableRead lookup:
                        Load(lookup.Index, false);
                        ReadTableByte(lookup.Table);
                        Save(lookup.Value, false);
                        break;
                    case Instruction.Start start:
                        builder.Label(labels[start.Label]);
                        break;
                    case Instruction.Jump jump:
                        builder.JumpAbsolute(labels[jump.Target]);
                        break;
                    case Instruction.Branch branch:
                        Branch(branch, labels[branch.Target]);
                        break;
                    case Instruction.Read read:
                        builder.ReadA(EmitAddress(read.Source.Address));
                        Save(read.Value, false);
                        if (read.Value.Word)
                        {
                            builder.ReadA(EmitAddress(read.Source.Address + 1));
                            Save(read.Value, true);
                        }
                        break;
                    case Instruction.Write write:
                        Load(write.Value, false);
                        builder.StoreA(EmitAddress(write.Destination.Address));
                        if (write.Value.Word)
                        {
                            Load(write.Value, true);
                            builder.StoreA(EmitAddress(write.Destination.Address + 1));
                        }
                        break;
                    case Instruction.Invoke call:
                        CallSharedBody(call.Body);
                        break;
                    case Instruction.Convert cast:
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
                    case Instruction.Binary binary:
                        Compute(binary, false);
                        if (binary.To.Word)
                        {
                            Compute(binary, true);
                        }
                        break;
                    default:
                        throw new InternalCompilerError($"Missing Z80-family instruction selection for {instruction}.");
                }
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

        void EmitPrimitive(Instruction.Primitive primitive)
        {
            var call = primitive.Site;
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
            else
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
            else
            {
                builder.Emit((byte)(0x47 + 8 * home.Register(high))); // LD r,A
            }
        }

        void Branch(Instruction.Branch branch, string target)
        {
            const byte z = 0xCA, nz = 0xC2, carry = 0xDA, noCarry = 0xD2;
            var (left, test, right, when, _) = branch;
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

        // B is scratch. All moves between the two lanes preserve carry.
        void Compute(Instruction.Binary binary, bool high)
        {
            Load(binary.Right, high);
            builder.LoadBFromA();
            Load(binary.Left, high);
            switch (binary.Operator)
            {
                case "+" when high: builder.AdcAFromB(); break;
                case "+": builder.AddAFromB(); break;
                case "-" when high: builder.Emit(0x98); break; // SBC A,B
                case "-": builder.SubtractB(); break;
                case "&": builder.AndAFromB(); break;
                case "|": builder.OrAFromB(); break;
                case "^": builder.XorAFromB(); break;
                default: throw new InternalCompilerError($"Unknown scalar operator {binary.Operator}.");
            }
            Save(binary.To, high);
        }
    }

    // Register codes of C, DE and HL are identical on both dialects. No register
    // survives a shared call. Its callee must also avoid every live spill in its caller.
    private readonly record struct Home(int Low, int? Address = null)
    {
        public int Register(bool high) => high ? Low - 1 : Low;
    }

    private Dictionary<ScalarValue, Home> AllocateValues(IReadOnlyList<Instruction> code, SourceSpan span)
    {
        var lastUse = new Dictionary<ScalarValue, int>();
        var nextCall = new int[code.Count];
        var call = code.Count;
        for (var i = code.Count - 1; i >= 0; --i)
        {
            nextCall[i] = call;
            if ((code[i].Effects & InstructionEffects.Call) != 0)
            {
                call = i;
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
            if (code[i].Result is not { } result)
            {
                continue;
            }

            var until = lastUse.GetValueOrDefault(result, i);
            // A result may take the dying input's registers. Both lanes are consumed
            // low first, and a word only ever occupies an aligned pair.
            if (until < nextCall[i])
            {
                foreach (var low in result.Word ? WordRegisters : ByteRegisters)
                {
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

            if (homes.ContainsKey(result))
            {
                continue;
            }

            var slot = spills.FindIndex(s => s.Word == result.Word && s.Until <= i);
            if (slot < 0)
            {
                slot = spills.Count;
                var name = scopes.DeclareScopedVariableName($"$spill{slot}");
                var address = DeclareVariable(name, result.Word ? "u16" : "u8", StorageOrigin.CompilerTemporary,
                    StoragePlacement.Temporary, pinned: false);
                storageRecorder.Record(result.Word ? 2 : 1, address, "expression value",
                    "live across a call or out of registers", span);
                spills.Add((result.Word, address, until));
            }
            var spill = spills[slot];
            spills[slot] = (spill.Word, spill.Address, until);
            homes.Add(result, new Home(0, spill.Address));
        }
        return homes;
    }

    private static readonly int[] WordRegisters = [3, 5];
    private static readonly int[] ByteRegisters = [1, 3, 2, 5, 4];
}
