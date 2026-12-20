using RetroSharp.Z80Family;

namespace RetroSharp.GameBoy;

// The Z80-family builder with the SM83 dialect. A program whose code spans switchable banks places
// it with the MBC1 banking model; one that fits the fixed bank places it flat.
internal sealed class GbBuilder : Z80FamilyBuilder
{
    public GbBuilder()
        : base(Sm83Dialect.Instance, new GameBoyMbc1Banking())
    {
    }

    internal GbBuilder(Z80FamilyBankingModel banking)
        : base(Sm83Dialect.Instance, banking)
    {
    }

    /// <summary>The MBC1 banking model, or null when the program places its code without banks.</summary>
    public GameBoyMbc1Banking? Mbc1 => Banking as GameBoyMbc1Banking;

    internal void MeasureFixedBankRoutines(string name, Action emit)
    {
        var start = Length;
        emit();
        if (Length > start)
        {
            Mbc1?.FixedBankRoutines.Add((name, start, Length));
        }
    }

    internal void MeasureFixedBankRoutinesIfUnmeasured(string defaultName, Action emit)
    {
        var start = Length;
        var beforeCount = Mbc1?.FixedBankRoutines.Count ?? 0;
        emit();
        if (Length > start && (Mbc1?.FixedBankRoutines.Count ?? 0) == beforeCount)
        {
            Mbc1?.FixedBankRoutines.Add((defaultName, start, Length));
        }
    }

    protected override string LabelScope => "Game Boy ROM";
}
