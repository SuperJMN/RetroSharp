namespace RetroSharp.Sdk;

using RetroSharp.Parser;

// Each definition is a fresh identity. A location can be read any number of times, but a
// read is one ordered instruction. Even an unused result does not make the read removable.
internal sealed class ScalarValue(string type, int? constant = null)
{
    public string Type { get; } = type;
    public int? Constant { get; } = constant;
    public bool Word => LocalStorageTypes.IsWordBackedType(Type);
    public bool Signed => Type is "i8" or "i16";

    // The optimizer interns bit patterns. A source argument or a comparison
    // needs their numeric value in the operand's own type.
    public int? ConstantNumber => Interpret(Constant);
    public int? Interpret(int? bits) => !Signed ? bits : Word ? (short?)bits : (sbyte?)bits;
}

internal sealed class ScalarLocation(int? address, string type, StructArrayLayout? arrayLayout = null)
{
    // A scalar outside an array or overlapping layout has one storage
    // identity. Unknown addresses can also be named by another location.
    internal bool Independent { get; init; }
    internal string? DeclarationRoot { get; init; }
    public int? Address { get; } = address;
    public StructArrayLayout? ArrayLayout { get; } = arrayLayout;
    public string Type { get; } = type;
}

[Flags]
internal enum InstructionEffects { None = 0, Read = 1, Write = 2, Call = 4, Bank = 8, Hardware = 16, Wait = 32, Control = 64 }

internal sealed class BlockLabel(string name, bool opensLoop = false, bool closesLoop = false)
{
    public string Name { get; } = name;
    public bool OpensLoop { get; } = opensLoop;
    public bool ClosesLoop { get; } = closesLoop;
}

internal enum OperandKind { Value, Constant, Storage }

internal enum Relation { Equal, Less }

internal abstract record Instruction(InstructionEffects Effects, ScalarValue? Result, params ScalarValue[] Inputs)
{
    internal sealed record Start(BlockLabel Label) : Instruction(InstructionEffects.Control, null);
    internal sealed record EnterBranch() : Instruction(InstructionEffects.Control, null);
    internal sealed record TextSink(TextSinkCallSyntax Site) : Instruction(InstructionEffects.Control, null);
    internal sealed record EndText(ScalarValue[] Retained) : Instruction(InstructionEffects.Control, null, Retained);
    internal sealed record ValidateNarrowing(ExpressionSyntax Expression, string DestinationType)
        : Instruction(InstructionEffects.Control, null);
    internal sealed record OpenScope(ForSyntax? Loop = null) : Instruction(InstructionEffects.Control, null);
    internal sealed record Alias(string Name, string Source) : Instruction(InstructionEffects.Control, null);
    internal sealed record Declare(DeclarationSyntax Local, IReadOnlyDictionary<string, ScalarLocation> Locations)
        : Instruction(InstructionEffects.Control | InstructionEffects.Write, null);
    internal sealed record Jump(BlockLabel Target) : Instruction(InstructionEffects.Control, null);
    internal sealed record Branch(ScalarValue Left, Relation Test, ScalarValue Right, bool When, BlockLabel Target)
        : Instruction(InstructionEffects.Control, null, Left, Right);

    // Each incoming edge supplies one value. The join is the single definition
    // seen by the continuation, regardless of which edge reached it.
    internal sealed record Supply(ScalarValue Input, ScalarValue Joined)
        : Instruction(InstructionEffects.Control, null, Input);
    internal sealed record Join(ScalarValue Value) : Instruction(InstructionEffects.Control, Value);

    internal sealed record Enter(FunctionCall Site, FunctionSyntax Function, bool Statement)
        : Instruction(InstructionEffects.Control, null);
    internal sealed record Leave()
        : Instruction(InstructionEffects.Control, null);

    internal sealed record Read(ScalarLocation Source, ScalarValue Value, ScalarValue? Available = null)
        : Instruction(InstructionEffects.Read, Value);

    internal sealed record Write(ScalarLocation Destination, ScalarValue Value, LValue? Target = null)
        : Instruction(InstructionEffects.Write, null, Value);

    // Pure address values. The scaled offset can be common to different
    // fields. Keep the local index operand as a rematerialization choice,
    // without extending the original scalar's lifetime to every use.
    internal sealed record ScaledOffset(ScalarValue Index, int Stride, bool Wide, int MaximumIndex = 255);
    internal sealed record ElementAddress(ScalarLocation First, ScaledOffset Offset);
    internal sealed record Element(ElementAddress Address, ScalarValue Index)
    {
        public ScalarLocation First => Address.First;
        public ScaledOffset Offset => Address.Offset;

        public Element(ScalarLocation first, StructArrayLayout? layout, ScalarValue index)
            : this(new ElementAddress(first, new ScaledOffset(index, layout?.Stride ??
                LocalStorageTypes.StorageSize(first.Type), layout is null && LocalStorageTypes.StorageSize(first.Type) == 2)), index) { }

        public Element WithIndex(ScalarValue index) =>
            new(Address with { Offset = Offset with { Index = index } }, index);
    }

    internal sealed record LoadElement(Element Source, ScalarValue Value)
        : Instruction(InstructionEffects.Read, Value, Source.Index);

    internal sealed record StoreElement(Element Destination, ScalarValue Value, LValue Target, string? Update = null)
        : Instruction(Update is null ? InstructionEffects.Write : InstructionEffects.Read | InstructionEffects.Write, null, Destination.Index, Value);

    internal sealed record Convert(ScalarValue Value, ScalarValue To, bool HighByte = false)
        : Instruction(InstructionEffects.None, To, Value);

    internal sealed record Predicate(ScalarValue Left, Relation Test, ScalarValue Right, bool Invert, ScalarValue To)
        : Instruction(InstructionEffects.None, To, Left, Right);

    internal sealed record Binary(string Operator, ScalarValue Left, ScalarValue Right, ScalarValue To)
        : Instruction(InstructionEffects.None, To, Left, Right);

    internal sealed record Arithmetic(string Operator, ScalarValue Left, ScalarValue Right, ScalarValue To)
        : Instruction(InstructionEffects.None, To, Left, Right);

    // The mask belongs to the target. An unknown call can also touch
    // independent scalar memory, even when it takes no explicit operands.
    internal readonly record struct CallSummary(InstructionEffects Effects, int Clobbers)
    {
        public static CallSummary Unknown => new(InstructionEffects.Write | InstructionEffects.Read |
            InstructionEffects.Hardware | InstructionEffects.Wait | InstructionEffects.Bank, -1);

        public static CallSummary Reader(int clobbers) => new(InstructionEffects.Read, clobbers);
    }

    internal virtual int Clobbers => 0;
    internal bool InvalidatesMemory => this is Call or TableRead &&
        (Effects & (InstructionEffects.Write | InstructionEffects.Bank | InstructionEffects.Wait | InstructionEffects.Hardware)) != 0;

    internal abstract record Call(IReadOnlyList<ScalarLocation> References, ScalarValue? Output,
        CallSummary Summary, params ScalarValue[] ArgumentsRead)
        : Instruction(InstructionEffects.Call | Summary.Effects, Output, ArgumentsRead)
    {
        internal override int Clobbers => Summary.Clobbers;
    }

    internal sealed record Invoke(FunctionCall Site, SharedBody Body, IReadOnlyList<ScalarLocation> References, CallSummary Contract)
        : Call(References, null, Contract);
    internal sealed record Operand(int Slot, ScalarValue Value, ScalarLocation? Storage = null);
    internal sealed record Primitive(FunctionCall Site, ScalarValue? Value, IReadOnlyList<Operand> Arguments,
        IReadOnlyList<ScalarLocation> References, CallSummary? Contract = null)
        : Call(References, Value, Contract ?? CallSummary.Unknown,
            Arguments.Where(argument => argument.Storage is null).Select(argument => argument.Value).ToArray());
    internal sealed record TableRead(string Table, ScalarValue Index, ScalarValue Value, CallSummary Contract)
        : Instruction(Contract.Effects, Value, Index)
    {
        internal override int Clobbers => Contract.Clobbers;
    }
}
