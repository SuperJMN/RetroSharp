namespace RetroSharp.NES.Lowering;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Facts available once a link attempt has chosen its layout and transfer space.</summary>
public sealed record NesVBlankSetup(bool WaitsForFrames, bool UsesPackedColumns, bool WritesCellPalettes,
    bool WritesSpriteEntries, bool SetsVBlankScroll, bool WritesPalette);

/// <summary>A column upload priced after the emitter has determined its exact nametable and attribute runs.</summary>
public sealed record NesColumnUpload(string Work, string Remedy, SourceSpan At);

/// <summary>
/// A library's work beside the hardware queues. The upload and drain run on separate blanks. Either may
/// share a blank with a column if the PPU window admits it. OAM and scroll publish every wait.
/// </summary>
public sealed record NesVBlankWork
{
    public int OamBytes { get; init; }
    /// <summary>First OAM entries whose Y is reset after each publication. Raw entries persist by default.</summary>
    public int HideAfterPublication { get; init; }
    public bool WritesScroll { get; init; }
    public bool ReleasesRendering { get; init; }
    public long UploadCycles { get; init; }
    public long DrainCycles { get; init; }
    /// <summary>Optional source diagnostic when this drain alone exceeds the available window.</summary>
    public Func<NesWindowCost, CompilerDiagnosticException>? DrainOverrun { get; init; }
    public NesColumnUpload? Column { get; init; }
    public string ContributorId { get; init; } = "target.vblank-transfer";
    public IReadOnlyList<SdkCpuWorkUnknown> Unknowns { get; init; } = [];
}

/// <summary>Joint worst-case cost of the transfers and the publication sharing the blank.</summary>
public sealed record NesWindowCost(long Cycles, long Limit, int OamBytes, long OamCycles);

/// <summary>While the byte at Address differs from Released, a transfer owns shadow OAM.</summary>
public readonly record struct NesOamHold(ushort Address, byte Released);
