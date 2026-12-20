using RetroSharp.Core;

namespace RetroSharp.NES;

internal enum NesCartridgeProfile
{
    Mapper0,
    Mmc3Tvrom,
}

internal enum NesProgramLinkMode
{
    Fixed,
    BankedR6,
}

/// <summary>Where the ROM data read through R7 that may bank goes: pinned with the R7 bank under gameplay, or in switchable R7 banks.</summary>
internal enum NesR7DataMode
{
    Pinned,
    Banked,
}

internal enum NesPrgSectionKind
{
    PayloadR6,
    PinnedR7,
    BootR7,
    FixedRuntime,
}

internal sealed record NesPrgSectionLayout(
    int PhysicalBank,
    int PhysicalOffset,
    int Size,
    NesPrgSectionKind Kind);

/// <summary>
/// One cartridge's PRG/CHR geometry: the iNES header, the physical PRG sections and the fixed
/// runtime window that the boot code, vectors and reset trailer occupy.
/// </summary>
internal sealed record NesCartridgeLayout
{
    public required NesCartridgeProfile Profile { get; init; }

    public required string Name { get; init; }

    public required int PrgRomSize { get; init; }

    public required IReadOnlyList<NesPrgSectionLayout> PrgSections { get; init; }

    public required int ChrRomSize { get; init; }

    public required byte HeaderFlags6 { get; init; }

    /// <summary>iNES/NES 2.0 header byte 7 (<c>0x00</c> for iNES 1.0, <c>0x08</c> for NES 2.0).</summary>
    public byte HeaderFlags7 { get; private init; }

    /// <summary>
    /// NES 2.0 header byte 10 (PRG-RAM/NVRAM shift counts): <c>0x00</c> for iNES 1.0, <c>0x07</c> for 8 KiB
    /// volatile PRG-RAM without battery, <c>0x70</c> for 8 KiB battery-backed PRG-NVRAM.
    /// </summary>
    public byte HeaderPrgRamSize { get; private init; }

    public required bool UseFourScreenNametables { get; init; }

    public required ushort FixedRuntimeCpuBaseAddress { get; init; }

    public required int FixedRuntimePhysicalOffset { get; init; }

    public required int FixedRuntimeSize { get; init; }

    public required ushort FixedTrailerStartAddress { get; init; }

    public required bool EmitMmc3Foundation { get; init; }

    internal const int Mmc3PrgBankSize = 8 * 1_024;

    /// <summary>MMC3 R6/R7 bank-select values are 6-bit, capping PRG at 64 banks (512 KiB).</summary>
    internal const int Mmc3MaximumBankNumber = 63;

    internal const int Mmc3SmallestPrgBankCount = 8;

    internal const int PinnedR7Bank = 1;
    internal const int BootR7Bank = 2;
    private const int FixedRuntimeBankCount = 2;

    /// <summary>
    /// MMC3 boards tried in ascending order by the final link: 64, 128, 256 and 512 KiB. A larger
    /// board is only reached after every smaller one has proven it cannot hold the image.
    /// </summary>
    internal static IReadOnlyList<int> Mmc3PrgBankCounts { get; } = [8, 16, 32, 64];

    /// <summary>
    /// Whether the cartridge has 8 KiB of battery-backed PRG-RAM at <c>$6000-$7FFF</c> (<see cref="NesBatteryRam"/>),
    /// which the header's battery bit says.
    /// </summary>
    public bool HasBatteryRam { get; private init; }

    /// <summary>
    /// Whether the cartridge uses 8 KiB PRG-RAM at <c>$6000-$7FFF</c> for volatile work storage (overflow
    /// user-storage and/or a library's RAM block, #4234), leaving <c>$A001 = $80</c> enabled from bootstrap.
    /// </summary>
    public bool HasVolatilePrgRam { get; private init; }

    /// <summary>
    /// The same MMC3 board with 8 KiB PRG-RAM at <c>$6000-$7FFF</c>: when <paramref name="volatileWorkRam"/> is
    /// false, keeps the existing iNES 1.0 Save-only header (<c>$4A</c>, preserving Save-only ROMs byte-for-byte);
    /// when true, emits a NES 2.0 header declaring 8 KiB of volatile PRG-RAM (<c>$07</c>, no battery bit) or 8 KiB
    /// of battery-backed PRG-NVRAM (<c>$70</c>, battery bit set).
    /// </summary>
    public NesCartridgeLayout WithPrgRam(bool batteryBacked, bool volatileWorkRam)
    {
        if (!volatileWorkRam)
        {
            return batteryBacked
                ? this with { HasBatteryRam = true, HeaderFlags6 = (byte)(HeaderFlags6 | BatteryFlag) }
                : this;
        }

        return this with
        {
            HasBatteryRam = batteryBacked,
            HasVolatilePrgRam = true,
            HeaderFlags6 = batteryBacked ? (byte)(HeaderFlags6 | BatteryFlag) : HeaderFlags6,
            HeaderFlags7 = Nes2HeaderIdentifier,
            HeaderPrgRamSize = batteryBacked ? Nes2BatteryPrgRam8KiB : Nes2VolatilePrgRam8KiB,
        };
    }

    // The iNES header's flags 6 bit that says the cartridge keeps its PRG-RAM with a battery.
    private const byte BatteryFlag = 0x02;

    // NES 2.0 header byte 7 bits 2-3 = 10 ($08): identifies NES 2.0 while keeping mapper high nibble 0.
    private const byte Nes2HeaderIdentifier = 0x08;

    // NES 2.0 byte 10: shift count 7 (64 << 7 = 8,192 B) in low nibble for volatile PRG-RAM, high nibble for battery PRG-NVRAM.
    private const byte Nes2VolatilePrgRam8KiB = 0x07;
    private const byte Nes2BatteryPrgRam8KiB = 0x70;

    /// <summary>Physical banks reachable through R6 at <c>$8000-$9FFF</c>, in placement order.</summary>
    public IReadOnlyList<int> R6PoolBanks => PrgSections
        .Where(section => section.Kind is NesPrgSectionKind.PayloadR6)
        .OrderBy(section => section.PhysicalOffset)
        .Select(section => section.PhysicalBank)
        .ToArray();

    public static NesCartridgeLayout Create(NesCartridgeProfile profile, bool useFourScreenNametables) =>
        Create(profile, useFourScreenNametables, Mmc3SmallestPrgBankCount);

    public static NesCartridgeLayout Create(
        NesCartridgeProfile profile,
        bool useFourScreenNametables,
        int mmc3PrgBankCount) =>
        profile switch
        {
            NesCartridgeProfile.Mapper0 => new NesCartridgeLayout
            {
                Profile = NesCartridgeProfile.Mapper0,
                Name = "mapper-0",
                PrgRomSize = 32 * 1_024,
                PrgSections =
                [
                    new NesPrgSectionLayout(0, 0, 32 * 1_024, NesPrgSectionKind.FixedRuntime),
                ],
                ChrRomSize = 8 * 1_024,
                HeaderFlags6 = (byte)(useFourScreenNametables ? 0x09 : 0x01),
                UseFourScreenNametables = useFourScreenNametables,
                FixedRuntimeCpuBaseAddress = 0x8000,
                FixedRuntimePhysicalOffset = 0,
                FixedRuntimeSize = 32 * 1_024,
                FixedTrailerStartAddress = 0xFFFA,
                EmitMmc3Foundation = false,
            },
            NesCartridgeProfile.Mmc3Tvrom => CreateMmc3Tvrom(mmc3PrgBankCount),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null),
        };

    /// <summary>
    /// Builds the MMC3 PRG mode 0 board of <paramref name="prgBankCount"/> 8 KiB banks. The
    /// contract is identical at every size: bank 1 is pinned R7 data, bank 2 is the boot-only R7
    /// upload, the top two banks are the fixed <c>$C000-$FFFF</c> region, and every remaining bank
    /// belongs to the R6 pool shared by <c>payload</c> and the banked program.
    /// </summary>
    private static NesCartridgeLayout CreateMmc3Tvrom(int prgBankCount)
    {
        if (!Mmc3PrgBankCounts.Contains(prgBankCount))
        {
            throw new ArgumentOutOfRangeException(
                nameof(prgBankCount),
                prgBankCount,
                $"NES MMC3/TVROM supports {string.Join(
                    ", ",
                    Mmc3PrgBankCounts.Select(count => $"{count * Mmc3PrgBankSize / 1_024} KiB"))} PRG boards.");
        }

        // MMC3 R6/R7 bank-select values are 6-bit, so no emitted bank number may exceed 63. A
        // board past that ceiling is unbuildable on this mapper, so it is not a promotion signal.
        if (prgBankCount - 1 > Mmc3MaximumBankNumber)
        {
            throw NesLinkConstraints.Failure(
                NesLinkConstraint.Mmc3BankNumberCeiling,
                $"NES MMC3/TVROM PRG board of {prgBankCount} banks needs bank number {prgBankCount - 1}, " +
                $"beyond the mapper's 6-bit maximum of {Mmc3MaximumBankNumber}.");
        }

        var sections = new NesPrgSectionLayout[prgBankCount];
        for (var bank = 0; bank < prgBankCount; bank++)
        {
            var kind = bank switch
            {
                PinnedR7Bank => NesPrgSectionKind.PinnedR7,
                BootR7Bank => NesPrgSectionKind.BootR7,
                _ when bank >= prgBankCount - FixedRuntimeBankCount => NesPrgSectionKind.FixedRuntime,
                _ => NesPrgSectionKind.PayloadR6,
            };
            sections[bank] = new NesPrgSectionLayout(bank, bank * Mmc3PrgBankSize, Mmc3PrgBankSize, kind);
        }

        var prgRomSize = prgBankCount * Mmc3PrgBankSize;
        return new NesCartridgeLayout
        {
            Profile = NesCartridgeProfile.Mmc3Tvrom,
            Name = prgBankCount == Mmc3SmallestPrgBankCount
                ? "MMC3/TVROM"
                : $"MMC3/TVROM-{prgRomSize / 1_024}K",
            PrgRomSize = prgRomSize,
            PrgSections = sections,
            ChrRomSize = 16 * 1_024,
            HeaderFlags6 = 0x48,
            UseFourScreenNametables = true,
            FixedRuntimeCpuBaseAddress = 0xC000,
            FixedRuntimePhysicalOffset = (prgBankCount - FixedRuntimeBankCount) * Mmc3PrgBankSize,
            FixedRuntimeSize = FixedRuntimeBankCount * Mmc3PrgBankSize,
            FixedTrailerStartAddress = 0xFF80,
            EmitMmc3Foundation = true,
        };
    }
}

internal sealed class BranchOutOfRangeException(string label, int delta)
    : CompilerDiagnosticException(RetroSharp.Core.Diagnostics.At(SourceSpan.Program, DiagnosticCodes.TargetLinkError, $"Branch to '{label}' is out of range."))
{
    public string Label { get; } = label;

    public int Delta { get; } = delta;
}
