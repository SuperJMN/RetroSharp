namespace RetroSharp.NES.Lowering;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The NES's answers to a program's logical sprites, for the library-owned lowering of their draws, widths, animation
/// clips and the palette their Flash and Glow take: the program's data, the tenant of the object pattern table and the
/// palette slots the target placed.
/// </summary>
public sealed class NesSpriteDrawBridge
{
    private readonly Func<string, int, IReadOnlyList<int>> paletteSlots;

    internal NesSpriteDrawBridge(
        INesObjectPatterns patterns,
        Func<string, int, IReadOnlyList<int>> paletteSlots,
        int playfieldRows,
        bool sharesRepeatedOperations,
        IReadOnlyList<byte> bootPalette)
    {
        Patterns = patterns;
        this.paletteSlots = paletteSlots;
        PlayfieldRows = playfieldRows;
        SharesRepeatedOperations = sharesRepeatedOperations;
        BootPalette = bootPalette;
    }

    /// <summary>The tenant of the object pattern table, which compiled and placed the program's art.</summary>
    public INesObjectPatterns Patterns { get; }

    /// <summary>The rows of the playfield, below which the HUD hides sprites (#3394).</summary>
    public int PlayfieldRows { get; }

    /// <summary>Whether repeated draws of one shape share a subroutine (the build's option).</summary>
    public bool SharesRepeatedOperations { get; }

    /// <summary>The 32 palette bytes the program boots with: the background's 16, then the sprites' 16.</summary>
    public IReadOnlyList<byte> BootPalette { get; }

    /// <summary>The palette slots the target placed for a sprite drawn at <paramref name="requestedBaseSlot"/> (#1687).</summary>
    public IReadOnlyList<int> PaletteSlots(string spriteId, int requestedBaseSlot) => paletteSlots(spriteId, requestedBaseSlot);
}
