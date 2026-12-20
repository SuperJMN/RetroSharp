using RetroSharp.Core;
using RetroSharp.NES.Lowering;

namespace RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// Links immutable MMC3 BGM and SFX sequence bytes into numbered 8 KiB R7 banks: it owns atom boundaries, the
/// banks' contents and the far addresses consumed by the fixed-resident audio player. It does not know which PRG
/// bank each number takes; <c>physicalBank</c> answers that, and the layout does not depend on its answer.
/// </summary>
internal static class NesMusicSequenceLinker
{
    internal const int BankSize = NesR7Window.Size;
    internal const int BankedOrderEntrySize = 4;

    internal static NesMusicSequencePlacement Link(
        IReadOnlyList<NesCompiledMusicAsset> assets,
        IReadOnlyList<NesCompiledSoundEffectAsset> soundEffectAssets,
        Func<int, byte> physicalBank)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(soundEffectAssets);
        ArgumentNullException.ThrowIfNull(physicalBank);

        var cursor = new PlacementCursor(physicalBank);
        var linkedAssets = new List<NesLinkedMusicAsset>(assets.Count);
        var linkedSoundEffects = new List<NesLinkedSoundEffectAsset>(soundEffectAssets.Count);

        foreach (var asset in assets)
        {
            var bodyAddresses = new Dictionary<int, NesMusicFarAddress>();
            foreach (var bodyOffset in asset.OrderEntries
                         .Select(entry => entry.BodyOffset)
                         .Distinct()
                         .Order())
            {
                var bodyLength = BodyLength(asset, bodyOffset);
                bodyAddresses[bodyOffset] = cursor.Place(
                    asset.Name,
                    bodyOffset,
                    asset.Data.AsSpan(bodyOffset, bodyLength));
            }

            cursor.Align(BankedOrderEntrySize);
            var orderAddresses = new List<NesMusicFarAddress>(asset.OrderEntries.Count + 1);
            foreach (var entry in asset.OrderEntries)
            {
                var body = bodyAddresses[entry.BodyOffset];
                var bytes = new byte[]
                {
                    body.PhysicalBank,
                    (byte)body.CpuAddress,
                    (byte)(body.CpuAddress >> 8),
                    entry.Wait,
                };
                orderAddresses.Add(cursor.Place(asset.Name, relativeOffset: -1, bytes));
            }

            orderAddresses.Add(cursor.Place(asset.Name, relativeOffset: -1, new byte[BankedOrderEntrySize]));

            var orderStart = orderAddresses[0];
            var loopOrderIndex = checked((asset.LoopOrderOffset - asset.OrderStartOffset) / 3);
            var loopOrder = orderAddresses[loopOrderIndex];
            var orderBanks = orderAddresses
                .Select(address => address.PhysicalBank)
                .Distinct()
                .ToArray();
            linkedAssets.Add(new NesLinkedMusicAsset(
                asset.Name,
                orderStart,
                loopOrder,
                Array.IndexOf(orderBanks, loopOrder.PhysicalBank),
                orderBanks));
        }

        foreach (var sfx in soundEffectAssets)
        {
            var start = cursor.Place(sfx.Name, relativeOffset: 0, sfx.Data, isSoundEffect: true);
            linkedSoundEffects.Add(new NesLinkedSoundEffectAsset(sfx.Name, start));
        }

        return new NesMusicSequencePlacement(linkedAssets, linkedSoundEffects, cursor.Segments());
    }

    private static int BodyLength(NesCompiledMusicAsset asset, int bodyOffset)
    {
        if (bodyOffset < 5 || bodyOffset >= asset.OrderStartOffset)
        {
            throw new InternalCompilerError(
                $"NES music asset '{asset.Name}' contains body offset {bodyOffset} outside its compact sequence pool.");
        }

        var length = checked(1 + asset.Data[bodyOffset] * 2);
        if (bodyOffset + length > asset.OrderStartOffset)
        {
            throw new InternalCompilerError(
                $"NES music asset '{asset.Name}' contains a body at offset {bodyOffset} that crosses its order stream.");
        }

        if (length > BankSize)
        {
            throw new InternalCompilerError(
                $"NES music asset '{asset.Name}' contains an indivisible {length}-byte APU body, larger than one {BankSize}-byte R7 bank.");
        }

        return length;
    }

    private sealed class PlacementCursor(Func<int, byte> physicalBank)
    {
        private readonly List<MutableSegment> segments = [];
        private int bank;
        private int bankOffset;

        internal void Align(int alignment)
        {
            var aligned = (bankOffset + alignment - 1) / alignment * alignment;
            if (aligned > BankSize - alignment)
            {
                bank++;
                bankOffset = 0;
                return;
            }

            bankOffset = aligned;
        }

        internal NesMusicFarAddress Place(
            string assetName,
            int relativeOffset,
            ReadOnlySpan<byte> bytes,
            bool isSoundEffect = false)
        {
            if (bytes.Length > BankSize)
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.TargetCapacityExceeded,
                    $"NES {(isSoundEffect ? "SFX" : "music")} asset '{assetName}' contains an indivisible {bytes.Length}-byte sequence atom, larger than one {BankSize}-byte R7 bank.");
            }

            if (bankOffset + bytes.Length > BankSize)
            {
                bank++;
                bankOffset = 0;
            }

            var address = new NesMusicFarAddress(
                physicalBank(bank),
                checked((ushort)(NesR7Window.CpuAddress + bankOffset)));
            Append(assetName, relativeOffset, bytes, isSoundEffect);
            bankOffset += bytes.Length;
            return address;
        }

        internal IReadOnlyList<NesLinkedMusicSegment> Segments() =>
            segments
                .Select(segment => new NesLinkedMusicSegment(
                    segment.AssetName,
                    segment.Bank,
                    segment.BankOffset,
                    segment.Bytes.ToArray(),
                    segment.IsSoundEffect))
                .ToArray();

        private void Append(
            string assetName,
            int relativeOffset,
            ReadOnlySpan<byte> bytes,
            bool isSoundEffect)
        {
            var previous = segments.LastOrDefault();
            if (previous is not null &&
                previous.IsSoundEffect == isSoundEffect &&
                previous.AssetName == assetName &&
                previous.Bank == bank &&
                previous.BankOffset + previous.Bytes.Count == bankOffset &&
                (previous.RelativeOffset < 0 && relativeOffset < 0 ||
                 previous.RelativeOffset + previous.Bytes.Count == relativeOffset))
            {
                previous.Bytes.AddRange(bytes.ToArray());
                return;
            }

            segments.Add(new MutableSegment(
                assetName,
                relativeOffset,
                bank,
                bankOffset,
                bytes.ToArray().ToList(),
                isSoundEffect));
        }
    }

    private sealed record MutableSegment(
        string AssetName,
        int RelativeOffset,
        int Bank,
        int BankOffset,
        List<byte> Bytes,
        bool IsSoundEffect);
}

internal readonly record struct NesMusicFarAddress(byte PhysicalBank, ushort CpuAddress);

internal sealed record NesLinkedMusicAsset(
    string Name,
    NesMusicFarAddress OrderStart,
    NesMusicFarAddress LoopOrder,
    int LoopOrderSegmentIndex,
    IReadOnlyList<byte> OrderBanks);

internal sealed record NesLinkedSoundEffectAsset(
    string Name,
    NesMusicFarAddress Start);

/// <summary>Bytes of one asset contiguous in one numbered R7 bank, at <paramref name="BankOffset"/>.</summary>
internal sealed record NesLinkedMusicSegment(
    string AssetName,
    int Bank,
    int BankOffset,
    byte[] Bytes,
    bool IsSoundEffect);

internal sealed record NesMusicSequencePlacement(
    IReadOnlyList<NesLinkedMusicAsset> Assets,
    IReadOnlyList<NesLinkedSoundEffectAsset> SoundEffects,
    IReadOnlyList<NesLinkedMusicSegment> Segments)
{
    internal NesLinkedMusicAsset Asset(string name) =>
        Assets.Single(asset => string.Equals(asset.Name, name, StringComparison.Ordinal));

    internal NesLinkedSoundEffectAsset SoundEffect(string name) =>
        SoundEffects.Single(asset => string.Equals(asset.Name, name, StringComparison.Ordinal));
}
