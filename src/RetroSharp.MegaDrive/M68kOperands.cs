namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk;

/// <summary>Evaluated operands of one call. D0 and D1 are scratch. Results return in D0.</summary>
public sealed class M68kOperands
{
    private readonly M68kSelector selector;
    private readonly Instruction.Primitive primitive;
    public Cartridge Rom { get; }

    internal M68kOperands(M68kSelector selector, Instruction.Primitive primitive, Cartridge rom) =>
        (this.selector, this.primitive, Rom) = (selector, primitive, rom);

    private Instruction.Operand Input(int slot) => primitive.Arguments.Single(arg => arg.Slot == slot);
    public int? Constant(int slot) => Input(slot).Value.ConstantNumber;
    public void Byte(int slot, int register) => selector.Argument(Input(slot), register, false);
    public void Word(int slot, int register) => selector.Argument(Input(slot), register, true);

    public void Lookup(int slot, CompilerGeneratedRomTable table)
    {
        selector.Argument(Input(slot), 0, table.IsBanked);
        selector.Lookup(table);
    }
}
