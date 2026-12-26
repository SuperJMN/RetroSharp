namespace RetroSharp.MegaDrive;

using RetroSharp.Core;
using RetroSharp.Sdk;

// D0, D1 and A0 are scratch. Each value has one home throughout its
// lifetime, including all the incoming edges of a conditional expression.
internal sealed class M68kSelector : FunctionSelector
{
    private readonly MegaDriveRomCompiler compiler;
    private readonly Cartridge rom;
    private readonly SourceSpan span;
    private readonly Dictionary<ScalarValue, int> registers = [];
    private readonly Dictionary<ScalarValue, int> spills = [];

    public M68kSelector(IReadOnlyList<Instruction> code, LocalBindings locals, MegaDriveRomCompiler compiler,
        Sdk.CompilerModel.UserFunctionCallStack calls, Cartridge rom, SourceSpan span)
        : base(code, locals, compiler, calls, rom.NewLabel)
    {
        this.compiler = compiler;
        this.rom = rom;
        this.span = span;
        var costs = new ValueCosts(code);
        var slots = new ValueCosts.Slots(costs);
        var last = new Dictionary<ScalarValue, int>();
        var nextCall = new int[code.Count];
        int call = code.Count;
        for (int i = code.Count - 1; i >= 0; --i)
        {
            nextCall[i] = call;
            if (code[i] is Instruction.Invoke) call = i;
            foreach (var value in code[i].Inputs) last.TryAdd(value, i);
        }

        int[] busy = new int[6];
        for (int i = 0; i < code.Count; ++i)
        {
            var value = code[i] is Instruction.Supply edge ? edge.Joined : code[i].Result;
            if (value is null || registers.ContainsKey(value) || !last.TryGetValue(value, out int end)) continue;
            end = costs.LiveThroughLoop(i, end);
            int lane = end < nextCall[i] ? Array.FindIndex(busy, until => until <= i) : -1;
            if (lane >= 0)
            {
                registers.Add(value, lane + 2);
                busy[lane] = end;
            }
            else
            {
                registers.Add(value, -1);
                slots.Add(value, i, end);
            }
        }
        slots.Assign((slot, word) => storage.Spill($"$spill{slot}", word), spills.Add);
    }

    protected override void Before(Instruction instruction)
    {
        if (instruction is Instruction.Primitive) return;
        if (instruction is Instruction.Declare declaration &&
            declaration.Locations.Values.Any(field => LocalStorageTypes.IsWordBackedType(field.Type)))
            throw MegaDriveRomCompiler.Unsupported(declaration.Local.Span, declaration.Local.Type);
        if (instruction.Result?.Word == true || instruction.Inputs.Any(value => value.Word))
            throw MegaDriveRomCompiler.Unsupported(span, "16-bit expression");
    }

    protected override CopyLoop.Costs? CopyCosts => null;
    protected override void Emit(CopyLoop copy, string fallback) => throw new System.Diagnostics.UnreachableException();
    protected override void Emit(Instruction.Primitive primitive) => throw compiler.UnsupportedCall(primitive.Site);

    private void Load(ScalarValue value, int reg = 0)
    {
        if (value.Constant is int n) rom.Word(0x7000 | reg << 9 | (byte)n); // MOVEQ
        else if (spills.TryGetValue(value, out int address)) rom.Instruction(0x1038 | reg << 9, address);
        else rom.Word(0x1000 | reg << 9 | registers[value]); // MOVE.B Dn,Dreg
    }

    private void Save(ScalarValue value)
    {
        if (spills.TryGetValue(value, out int address)) rom.Instruction(0x11C0, address);
        else if (registers.TryGetValue(value, out int reg)) rom.Word(0x1000 | reg << 9);
    }

    protected override void Emit(Instruction.Read read)
    {
        rom.Instruction(0x1038, storage.Address(read.Source));
        Save(read.Value);
    }

    protected override void Emit(Instruction.Write write)
    {
        Load(write.Value);
        rom.Instruction(0x11C0, storage.Address(write.Destination));
    }

    protected override void Emit(Instruction.Convert cast)
    {
        Load(cast.Value);
        Save(cast.To);
    }

    protected override void Emit(Instruction.Supply edge)
    {
        Load(edge.Input);
        Save(edge.Joined);
    }

    protected override void Start(BlockLabel block, string? label)
    {
        if (label != null) rom.Label(label);
    }

    protected override void Jump(string label) => rom.Reference(0x4EF9, label);
    protected override void Emit(Instruction.Invoke call) => rom.Reference(0x4EB9, SdkSubroutineBody.Label(call.Body.Name));

    private int Compare(ScalarValue left, Relation test, ScalarValue right)
    {
        Load(left);
        Load(right, 1);
        rom.Word(0xB001); // CMP.B D1,D0
        return test == Relation.Equal ? 7 : left.Signed ? 13 : 5; // EQ, LT, CS
    }

    protected override void Branch(Instruction.Branch branch, string target)
    {
        int cc = Compare(branch.Left, branch.Test, branch.Right);
        rom.Word(0x6006 | (branch.When ? cc ^ 1 : cc) << 8);
        Jump(target);
    }

    protected override void Emit(Instruction.Predicate predicate)
    {
        int cc = Compare(predicate.Left, predicate.Test, predicate.Right);
        rom.Word(0x50C0 | (predicate.Invert ? cc ^ 1 : cc) << 8); // Scc D0
        rom.Word(0x4400); // NEG.B D0: $FF -> 1
        Save(predicate.To);
    }

    private void IndexAddress(Instruction.Element element)
    {
        Load(element.Index);
        rom.Instruction(0x0240, 255); // ANDI.W #255,D0
        if (element.Offset.Stride != 1) rom.Instruction(0xC0FC, element.Offset.Stride); // MULU
        rom.Instruction(0x41F8, storage.Address(element.First)); // LEA abs.W,A0
        rom.Word(0xD0C0); // ADDA.W D0,A0
    }

    protected override void Emit(Instruction.LoadElement load)
    {
        IndexAddress(load.Source);
        rom.Word(0x1010); // MOVE.B (A0),D0
        Save(load.Value);
    }

    protected override void Emit(Instruction.StoreElement store)
    {
        IndexAddress(store.Destination);
        if (store.Update is { } update)
        {
            rom.Word(0x1010);
            Binary(update, store.Value);
        }
        else Load(store.Value);
        rom.Word(0x1080); // MOVE.B D0,(A0)
    }

    protected override void Emit(Instruction.TableRead lookup)
    {
        Load(lookup.Index);
        rom.Instruction(0x0240, 255);
        rom.Reference(0x41F9, lookup.Table); // LEA table.L,A0
        rom.Instruction(0x1030, 0); // MOVE.B (A0,D0.W),D0
        Save(lookup.Value);
    }

    protected override void Emit(Instruction.Binary binary)
    {
        Load(binary.Left);
        Binary(binary.Operator, binary.Right);
        Save(binary.To);
    }

    private void Binary(string op, ScalarValue right)
    {
        Load(right, 1);
        rom.Word(op switch // byte operation D1,D0
        {
            "+" => 0xD001, "-" => 0x9001, "&" => 0xC001, "|" => 0x8001, "^" => 0xB300,
            _ => throw new InternalCompilerError($"Unknown byte operator {op}."),
        });
    }

    protected override void Emit(Instruction.Arithmetic arithmetic)
    {
        Load(arithmetic.Left);
        Load(arithmetic.Right, 1);
        bool signed = arithmetic.To.Signed;
        switch (arithmetic.Operator)
        {
            case "<<":
            case ">>":
                // 68000 register shift counts wrap at 64. Saturate at eight first.
                rom.Instruction(0x0C01, 8); // CMPI.B #8,D1
                rom.Word(0x6502); // BCS.S
                rom.Word(0x7208);
                rom.Word(arithmetic.Operator == "<<" ? 0xE328 : signed ? 0xE220 : 0xE228);
                break;
            case "*":
                rom.Word(0xC0C1); // MULU.W D1,D0, low byte independent of upper bits
                break;
            case "/":
            case "%":
                Divide(signed, arithmetic.Operator == "%");
                break;
            default: throw new InternalCompilerError($"Unknown arithmetic {arithmetic.Operator}.");
        }
        Save(arithmetic.To);
    }

    private void Divide(bool signed, bool remainder)
    {
        if (signed)
        {
            rom.Word(0x4880); // EXT.W D0
            rom.Word(0x48C0); // EXT.L D0
            rom.Word(0x4881); // EXT.W D1
        }
        else
        {
            rom.Word(0x0280); rom.Instruction(0, 255); // ANDI.L #255,D0
            rom.Instruction(0x0241, 255); // ANDI.W #255,D1
        }
        // Z reflects D1. A zero divisor leaves the dividend as remainder
        // and gives all ones as quotient, negated for a negative dividend.
        rom.Word(0x6704); // BEQ.S
        rom.Word(signed ? 0x81C1 : 0x80C1); // DIVS/DIVU D1,D0
        if (remainder) rom.Word(0x4840); // SWAP
        else
        {
            rom.Word(signed ? 0x600A : 0x6002);
            if (signed)
            {
                rom.Word(0x4A00); // TST.B D0
                rom.Word(0x6A04); // BPL.S
                rom.Word(0x7001);
                rom.Word(0x6002);
            }
            rom.Word(0x70FF);
        }
    }
}
