namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;

/// <summary>One physical MMC3 R6 bank and CPU address within <c>$8000-$9FFF</c>.</summary>
public readonly record struct NesFarAddress(int PhysicalBank, ushort Address);

/// <summary>One 8 KiB MMC3 R6 segment of a paged read-only data blob.</summary>
public sealed record NesR6PagedSegment(
    int RelativeOffset,
    int PhysicalBank,
    int PhysicalOffset,
    ushort CpuAddress,
    int Length);

/// <summary>
/// Places a multi-bank read-only blob (up to 64 KiB across up to 8 dedicated 8 KiB MMC3 R6 banks
/// starting at <c>$8000</c>) so bits 13-15 of a 16-bit offset select the owning segment bank.
/// </summary>
public sealed class NesR6PagedPlacement
{
    private const int R6WindowStart = 0x8000;
    private const int R6WindowSize = 8 * 1_024;
    private const int MaximumAddressableSegments = 8;

    /// <summary>Largest paged blob the 3-bit banked reader can address (8 R6 segments = 64 KiB).</summary>
    public const int MaximumAddressableBytes = MaximumAddressableSegments * R6WindowSize;

    private NesR6PagedPlacement(byte[] serializedBytes, IReadOnlyList<NesR6PagedSegment> segments)
    {
        SerializedBytes = serializedBytes;
        Segments = segments;
    }

    public byte[] SerializedBytes { get; }

    public IReadOnlyList<NesR6PagedSegment> Segments { get; }

    internal static NesR6PagedPlacement Create(
        byte[] serializedBytes,
        IReadOnlyList<NesPrgSectionLayout> orderedR6Sections)
    {
        ArgumentNullException.ThrowIfNull(serializedBytes);
        ArgumentNullException.ThrowIfNull(orderedR6Sections);
        if (serializedBytes.Length == 0)
        {
            throw new InternalCompilerError("NES payload placement requires at least one serialized byte.");
        }

        if (serializedBytes.Length > MaximumAddressableBytes)
        {
            throw AddressabilityFailure(serializedBytes.Length);
        }

        if (orderedR6Sections.Count == 0)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mmc3PagedCapacity,
                $"NES payload requires {serializedBytes.Length} bytes, but this board has no R6 bank left for it.");
        }

        var segments = new List<NesR6PagedSegment>();
        var physicalBanks = new HashSet<int>();
        var relativeOffset = 0;
        var poolBytes = 0;
        foreach (var section in orderedR6Sections)
        {
            if (section.Kind is not NesPrgSectionKind.PayloadR6)
            {
                throw new InternalCompilerError(
                    $"NES payload section in physical bank {section.PhysicalBank} is owned by {section.Kind}, not R6 data.");
            }

            if (!physicalBanks.Add(section.PhysicalBank))
            {
                throw new InternalCompilerError(
                    $"NES payload R6 layout assigns physical bank {section.PhysicalBank} more than once.");
            }

            if (section.Size is <= 0 or > R6WindowSize ||
                section.PhysicalOffset != section.PhysicalBank * R6WindowSize)
            {
                throw new InternalCompilerError(
                    $"NES payload R6 section in physical bank {section.PhysicalBank} must be a positive in-bank range of at most {R6WindowSize} bytes.");
            }

            poolBytes += section.Size;
            if (relativeOffset >= serializedBytes.Length)
            {
                break;
            }

            if (segments.Count == MaximumAddressableSegments)
            {
                throw AddressabilityFailure(serializedBytes.Length);
            }

            var length = Math.Min(section.Size, serializedBytes.Length - relativeOffset);
            segments.Add(new NesR6PagedSegment(
                relativeOffset,
                section.PhysicalBank,
                section.PhysicalOffset,
                R6WindowStart,
                length));
            relativeOffset += length;
        }

        if (relativeOffset != serializedBytes.Length)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mmc3PagedCapacity,
                $"NES payload requires {serializedBytes.Length} bytes, but this board's R6 pool of " +
                $"{physicalBanks.Count} section(s) provides {poolBytes} bytes.");
        }

        return new NesR6PagedPlacement(serializedBytes.ToArray(), segments);
    }

    private static InvalidOperationException AddressabilityFailure(int packLength) =>
        NesLinkConstraints.Failure(
            NesLinkConstraint.Mmc3PagedAddressability,
            $"NES payload requires {packLength} bytes, but the banked reader derives the owning segment from " +
            $"bits 13-15 of a 16-bit pack offset, so a physical pack spans at most {MaximumAddressableSegments} " +
            $"R6 segments ({MaximumAddressableBytes} bytes). A larger PRG board cannot lift this limit.");

    public NesFarAddress TranslateOffset(int relativeOffset)
    {
        if (relativeOffset < 0 || relativeOffset >= SerializedBytes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(relativeOffset));
        }

        var segment = Segments.First(item =>
            relativeOffset >= item.RelativeOffset &&
            relativeOffset < item.RelativeOffset + item.Length);
        return new NesFarAddress(
            segment.PhysicalBank,
            checked((ushort)(segment.CpuAddress + relativeOffset - segment.RelativeOffset)));
    }
}
