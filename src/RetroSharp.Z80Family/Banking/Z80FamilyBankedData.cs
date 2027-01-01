namespace RetroSharp.Z80Family;

/// <summary>A group of data placed together. Its pointers and its bank selection refer to this same group.</summary>
public sealed class Z80FamilyBankedData
{
    private readonly Z80FamilyBuilder builder;
    private readonly Z80FamilyWindowedBankingModel mapper;

    internal Z80FamilyBankedData(Z80FamilyBuilder builder, Z80FamilyWindowedBankingModel mapper, string name, string remedy)
    {
        this.builder = builder;
        this.mapper = mapper;
        Name = name;
        Remedy = remedy;
    }

    internal string Name { get; }
    internal string Remedy { get; }
    internal List<Action> Blocks { get; } = [];
    internal List<int> Selections { get; } = [];

    public void Emit(Action emit) => Blocks.Add(emit);

    public void LoadDe(string label) => builder.LoadDe(label, this);

    public void EmitAddress(string label)
    {
        builder.Emit(0, 0);
        builder.AbsoluteFixups.Add(new Z80FamilyAbsoluteFixup(builder.Bytes.Count - 2, label, ChecksTargetBank: false, Data: this));
    }

    public void Select()
    {
        Selections.Add(builder.EmitCount);
        builder.Emit(0x3E, 0); // LD A,bank
        mapper.SelectDataBank();
    }

    public void Restore() => mapper.RestoreFlowBank();
}
