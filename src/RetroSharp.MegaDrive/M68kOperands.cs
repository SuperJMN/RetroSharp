namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk;

/// <summary>Evaluated operands of one call. D0 and D1 are scratch. Results return in D0.</summary>
public sealed class M68kOperands
{
    private readonly M68kSelector? selector;
    private readonly IReadOnlyList<Instruction.Operand> arguments = [];
    private M68kSelector Selector => selector ?? throw new Core.InternalCompilerError("A text sink has no scalar operands.");
    public Cartridge Rom { get; }

    internal M68kOperands(Cartridge rom) => Rom = rom;
    public int Address(string name) => Selector.Address(name);

    internal M68kOperands(M68kSelector selector, Instruction.Primitive primitive, Cartridge rom) =>
        (this.selector, arguments, Rom) = (selector, primitive.Arguments, rom);

    private Instruction.Operand Input(int slot) => arguments.Single(arg => arg.Slot == slot);
    public int? Constant(int slot) => Input(slot).Value.ConstantNumber;
    public void Byte(int slot, int register) => Selector.Argument(Input(slot), register, false);
    public void Word(int slot, int register) => Selector.Argument(Input(slot), register, true);

    public void Lookup(int slot, CompilerGeneratedRomTable table)
    {
        Selector.Argument(Input(slot), 0, table.IsBanked);
        Selector.Lookup(table);
    }
}
