namespace RetroSharp.MasterSystem;

using RetroSharp.Z80Family;

/// <summary>
/// Z80 code for a Master System ROM, placed from $0000: flat in 32 KiB, or banked through the Sega
/// mapper when the program does not fit.
/// </summary>
internal sealed class SmsBuilder : Z80FamilyBuilder
{
    public SmsBuilder()
        : base(Z80Dialect.Instance, new Z80FamilyFlatBankingModel(MasterSystemSegaMapperBanking.BaseAddress))
    {
    }

    public SmsBuilder(MasterSystemSegaMapperBanking banking)
        : base(Z80Dialect.Instance, banking)
    {
    }

    /// <summary>The Sega mapper model, or null when the program fits without banks.</summary>
    public MasterSystemSegaMapperBanking? SegaMapper => Banking as MasterSystemSegaMapperBanking;

    protected override string LabelScope => "Master System ROM";
}
