namespace RetroSharp.MegaDrive;

using RetroSharp.Core;
using RetroSharp.Sdk;

// D0, D1 and A0 are scratch. Each value has one home throughout its
// lifetime, including all the incoming edges of a conditional expression.
internal sealed class M68kSelector : FunctionSelector
{
    private readonly MegaDriveRomCompiler compiler;
    private readonly Cartridge rom;
    private readonly Dictionary<ScalarValue, int> registers = [];
    private readonly Dictionary<ScalarValue, int> spills = [];

    public M68kSelector(IReadOnlyList<Instruction> code, LocalBindings locals, MegaDriveRomCompiler compiler,
        Sdk.CompilerModel.UserFunctionCallStack calls, Cartridge rom)
        : base(code, locals, compiler, calls, rom.NewLabel)
    {
        this.compiler = compiler;
        this.rom = rom;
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

    protected override CopyLoop.Costs? CopyCosts => null;
    protected override void Emit(CopyLoop copy, string fallback) => throw new System.Diagnostics.UnreachableException();
    protected override void Emit(Instruction.Primitive primitive)
    {
        void Argument(int slot, int reg, bool word)
        {
            var input = primitive.Arguments.Single(arg => arg.Slot == slot);
            if (input.Storage is { } location) Read(input.Value.Word, storage.Address(location), reg);
            else Load(input.Value, reg);
            // Stable arguments can retain byte storage. Word consumers
            // need the original sign, even for a single-use argument.
            if (word) Widen(input.Value);
        }

        if (compiler.TryHardware(primitive, (slot, reg) => Argument(slot, reg, word: reg == 0)))
        {
            if (primitive.Value != null) Save(primitive.Value);
            return;
        }

        var operation = compiler.Resolve(primitive);
        if (operation is ByteOperation.Constant constant)
        {
            rom.Word(0x7000 | (byte)constant.Value); // MOVEQ
            Save(primitive.Value!);
            return;
        }
        var index = primitive.Arguments.Single();
        Argument(index.Slot, 0, operation is ByteOperation.Lookup { Table.IsBanked: true });
        if (operation is ByteOperation.Increment increment)
        {
            rom.Instruction(0x0C00, increment.Limit); // CMP.B
            var incrementTick = rom.Branch(0x6500); // BCS.S
            rom.Word(0x7000 | increment.AtLimit);
            var done = rom.Branch(0x6000);
            rom.Label(incrementTick);
            rom.Word(0x5200); // ADDQ.B #1,D0
            rom.Label(done);
            Save(primitive.Value!);
            return;
        }
        var table = ((ByteOperation.Lookup)operation).Table;
        Lookup(table.Label, table.IsBanked, primitive.Value!);
    }

    private void Load(ScalarValue value, int reg = 0)
    {
        if (value.Constant is int n)
        {
            if (value.Word) rom.Instruction(0x303C | reg << 9, n); // MOVE.W #n,Dreg
            else rom.Word(0x7000 | reg << 9 | (byte)n); // MOVEQ
        }
        else if (spills.TryGetValue(value, out int address)) Read(value.Word, address, reg);
        else rom.Word((value.Word ? 0x3000 : 0x1000) | reg << 9 | registers[value]);
    }

    private void Save(ScalarValue value)
    {
        if (spills.TryGetValue(value, out int address)) Write(value.Word, address);
        else if (registers.TryGetValue(value, out int reg)) rom.Word((value.Word ? 0x3000 : 0x1000) | reg << 9);
    }

    // Packed little-endian data can start at any byte. Use abs.W for a
    // fixed address and d16(A0) for an indexed element. Only registers
    // ever see a word access, even for an aligned pair.
    private void Read(bool word, int? address = null, int reg = 0)
    {
        int move = (address.HasValue ? 0x1038 : 0x1028) | reg << 9;
        int offset = address ?? 0;
        if (word)
        {
            rom.Instruction(move, offset + 1);
            rom.Word(0xE148 | reg); // LSL.W #8,Dreg
        }
        rom.Instruction(move, offset);
    }

    private void Write(bool word, int? address = null)
    {
        int move = address.HasValue ? 0x11C0 : 0x1140;
        int offset = address ?? 0;
        rom.Instruction(move, offset);
        if (word)
        {
            rom.Word(0xE048); // LSR.W #8,D0
            rom.Instruction(move, offset + 1);
        }
    }

    protected override void Emit(Instruction.Read read)
    {
        Read(read.Value.Word, storage.Address(read.Source));
        Save(read.Value);
    }

    protected override void Emit(Instruction.Write write)
    {
        Load(write.Value);
        Write(write.Value.Word, storage.Address(write.Destination));
    }

    protected override void Emit(Instruction.Convert cast)
    {
        Load(cast.Value);
        if (cast.HighByte) rom.Word(0xE048); // LSR.W #8,D0
        else if (cast.To.Word) Widen(cast.Value);
        Save(cast.To);
    }

    private void Widen(ScalarValue value)
    {
        if (value.Word) return;
        if (value.Signed) rom.Word(0x4880); // EXT.W D0
        else rom.Instruction(0x0240, 255);
    }

    private void ZeroExtendLong(bool word, int reg = 0)
    {
        rom.Word(0x0280 | reg); // ANDI.L
        rom.Instruction(0, word ? 65535 : 255);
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
    protected override void Emit(Instruction.Invoke call) => rom.Reference(0x4EB9, Cartridge.BodyLabel(call.Body.Name));

    private int Compare(ScalarValue left, Relation test, ScalarValue right)
    {
        Load(left);
        Load(right, 1);
        if (left.Signed != right.Signed)
        {
            // Only a long can represent the full union of i16 and u16.
            int negative = left.Signed ? 0 : 1;
            rom.Word(0x48C0 | negative); // EXT.L
            ZeroExtendLong(true, negative ^ 1);
            rom.Word(0xB081); // CMP.L D1,D0
            return test == Relation.Equal ? 7 : 13;
        }
        rom.Word(left.Word ? 0xB041 : 0xB001); // CMP D1,D0
        return test == Relation.Equal ? 7 : left.Signed ? 13 : 5; // EQ, LT, CS
    }

    protected override void Branch(Instruction.Branch branch, string target)
    {
        int cc = Compare(branch.Left, branch.Test, branch.Right);
        rom.JumpUnless(0x6000 | (branch.When ? cc ^ 1 : cc) << 8, target);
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
        Read(load.Value.Word);
        Save(load.Value);
    }

    protected override void Emit(Instruction.StoreElement store)
    {
        IndexAddress(store.Destination);
        if (store.Update is { } update)
        {
            Read(store.Value.Word);
            Binary(update, store.Value);
        }
        else Load(store.Value);
        Write(store.Value.Word);
    }

    protected override void Emit(Instruction.TableRead lookup)
    {
        Load(lookup.Index);
        Lookup(lookup.Table, false, lookup.Value);
    }

    private void Lookup(string label, bool wide, ScalarValue result)
    {
        ZeroExtendLong(wide);
        rom.Reference(0x41F9, "$" + label); // LEA table.L,A0
        rom.Instruction(0x1030, 0x0800); // MOVE.B (A0,D0.L),D0
        Save(result);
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
        int opcode = op switch // D1,D0
        {
            "+" => 0xD001, "-" => 0x9001, "&" => 0xC001, "|" => 0x8001, "^" => 0xB300,
            _ => throw new InternalCompilerError($"Unknown binary operator {op}."),
        };
        rom.Word(opcode | (right.Word ? 0x40 : 0));
    }

    protected override void Emit(Instruction.Arithmetic arithmetic)
    {
        Load(arithmetic.Left);
        Load(arithmetic.Right, 1);
        bool signed = arithmetic.To.Signed;
        bool word = arithmetic.To.Word;
        switch (arithmetic.Operator)
        {
            case "<<":
            case ">>":
                // 68000 register counts wrap at 64. Saturate before truncation.
                int width = word ? 16 : 8;
                rom.Instruction(word ? 0x0C41 : 0x0C01, width);
                var shift = rom.Branch(0x6500); // BCS.S
                rom.Word(0x7200 | width);
                rom.Label(shift);
                rom.Word((arithmetic.Operator == "<<" ? 0xE328 : signed ? 0xE220 : 0xE228) | (word ? 0x40 : 0));
                break;
            case "*":
                rom.Word(0xC0C1); // MULU.W D1,D0, low product independent of signedness
                break;
            case "/":
            case "%":
                Divide(word, signed, arithmetic.Operator == "%");
                break;
            default: throw new InternalCompilerError($"Unknown arithmetic {arithmetic.Operator}.");
        }
        Save(arithmetic.To);
    }

    private void Divide(bool word, bool signed, bool remainder)
    {
        if (signed)
        {
            if (!word) rom.Word(0x4880); // EXT.W D0
            rom.Word(0x48C0); // EXT.L D0
            rom.Word(word ? 0x4A41 : 0x4881); // TST.W or EXT.W D1
        }
        else
        {
            ZeroExtendLong(word);
            if (word) rom.Word(0x4A41); // TST.W D1
            else rom.Instruction(0x0241, 255);
        }
        // Z reflects D1. A zero divisor leaves the dividend as remainder
        // and gives all ones as quotient, negated for a negative dividend.
        var zero = rom.Branch(0x6700); // BEQ.S
        rom.Word(signed ? 0x81C1 : 0x80C1); // DIVS/DIVU D1,D0
        if (remainder)
        {
            // -32768 / -1 overflows DIVS. The unchanged low word already
            // holds the wrapped quotient, but the remainder must be zero.
            if (signed && word)
            {
                var swap = rom.Branch(0x6800); // BVC.S
                rom.Word(0x4280); // CLR.L D0
                rom.Label(swap);
            }
            rom.Word(0x4840); // SWAP
            rom.Label(zero);
        }
        else
        {
            var done = rom.Branch(0x6000);
            rom.Label(zero);
            if (signed)
            {
                rom.Word(word ? 0x4A40 : 0x4A00); // TST D0
                var positive = rom.Branch(0x6A00); // BPL.S
                rom.Word(0x7001);
                rom.Branch(0x6000, done);
                rom.Label(positive);
            }
            rom.Word(0x70FF);
            rom.Label(done);
        }
    }
}
