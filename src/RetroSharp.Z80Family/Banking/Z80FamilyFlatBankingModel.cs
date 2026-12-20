namespace RetroSharp.Z80Family;

/// <summary>Code placed contiguously from one address, with no banks.</summary>
internal sealed class Z80FamilyFlatBankingModel(int baseAddress) : Z80FamilyBankingModel
{
    public override int AddressOfOffset(int offset) => baseAddress + offset;
}
