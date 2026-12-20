namespace RetroSharp.GameBoy;

// This is compiler-only placement policy. It deliberately owns no runtime state.
internal enum GameBoyReadOnlyDataAliasKind
{
    Distinct,
    Exact,
    StrictSubrange,
}

internal enum GameBoyReadOnlyDataAliasFallback
{
    None,
    ZeroLength,
    InvalidSlice,
    UnresolvedPlacement,
    UnsupportedAlignment,
    RangeCrossesBank,
    IncompatibleSemantics,
    HashCollision,
    NoExactContentOrStrictSubrange,
}

internal sealed record GameBoyReadOnlyDataAliasSemantics(
    string TargetSemantics,
    string TransferSignature,
    int TransferLength,
    int ActivationCostUpperBound,
    int BankRestorationCount,
    int PerFrameCost);

internal sealed record GameBoyReadOnlyDataAliasRange(
    string Label,
    byte Bank,
    ushort Address,
    int Alignment,
    byte[] Content,
    GameBoyReadOnlyDataSlice Slice,
    string HashIndex,
    GameBoyReadOnlyDataAliasSemantics Semantics,
    bool HasResolvedPlacement = true);

internal sealed record GameBoyReadOnlyDataAliasDecision(
    GameBoyReadOnlyDataAliasKind Kind,
    GameBoyReadOnlyDataAliasFallback Fallback,
    int SourceOffset)
{
    public bool IsAlias => Kind != GameBoyReadOnlyDataAliasKind.Distinct;
}

internal static class GameBoyReadOnlyDataAliasResolver
{
    private const int BankedWindowStart = 0x4000;
    private const int BankedWindowEnd = 0x8000;

    public static GameBoyReadOnlyDataAliasDecision Resolve(
        GameBoyReadOnlyDataAliasRange source,
        GameBoyReadOnlyDataAliasRange candidate)
    {
        if (!IsValidSlice(source) || !IsValidSlice(candidate))
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.InvalidSlice);
        }

        if (source.Slice.Length == 0 || candidate.Slice.Length == 0)
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.ZeroLength);
        }

        if (!source.HasResolvedPlacement || !candidate.HasResolvedPlacement)
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.UnresolvedPlacement);
        }

        if (!HasSupportedAlignment(source, source.Address)
            || !HasSupportedAlignment(candidate, candidate.Address))
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.UnsupportedAlignment);
        }

        if (CrossesBank(source) || CrossesBank(candidate))
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.RangeCrossesBank);
        }

        if (source.Semantics != candidate.Semantics)
        {
            return Distinct(GameBoyReadOnlyDataAliasFallback.IncompatibleSemantics);
        }

        var sourceBytes = source.Content.AsSpan(source.Slice.Offset, source.Slice.Length);
        var candidateBytes = candidate.Content.AsSpan(candidate.Slice.Offset, candidate.Slice.Length);
        if (sourceBytes.SequenceEqual(candidateBytes))
        {
            return new GameBoyReadOnlyDataAliasDecision(
                GameBoyReadOnlyDataAliasKind.Exact,
                GameBoyReadOnlyDataAliasFallback.None,
                0);
        }

        if (candidateBytes.Length < sourceBytes.Length)
        {
            var sourceOffset = sourceBytes.IndexOf(candidateBytes);
            if (sourceOffset >= 0)
            {
                var address = source.Address + sourceOffset;
                if (HasSupportedAlignment(candidate, checked((ushort)address)))
                {
                    return new GameBoyReadOnlyDataAliasDecision(
                        GameBoyReadOnlyDataAliasKind.StrictSubrange,
                        GameBoyReadOnlyDataAliasFallback.None,
                        sourceOffset);
                }

                return Distinct(GameBoyReadOnlyDataAliasFallback.UnsupportedAlignment);
            }
        }

        return Distinct(source.HashIndex == candidate.HashIndex
            ? GameBoyReadOnlyDataAliasFallback.HashCollision
            : GameBoyReadOnlyDataAliasFallback.NoExactContentOrStrictSubrange);
    }

    private static bool IsValidSlice(GameBoyReadOnlyDataAliasRange range) =>
        range.Slice.Offset >= 0
        && range.Slice.Length >= 0
        && range.Slice.Offset <= range.Content.Length
        && range.Slice.Length <= range.Content.Length - range.Slice.Offset;

    private static bool HasSupportedAlignment(GameBoyReadOnlyDataAliasRange range, ushort address) =>
        range.Alignment > 0 && address % range.Alignment == 0;

    private static bool CrossesBank(GameBoyReadOnlyDataAliasRange range) =>
        range.Bank is 0 or >= 32
        || range.Address < BankedWindowStart
        || range.Address + range.Slice.Length > BankedWindowEnd;

    private static GameBoyReadOnlyDataAliasDecision Distinct(GameBoyReadOnlyDataAliasFallback fallback) =>
        new(GameBoyReadOnlyDataAliasKind.Distinct, fallback, 0);
}
