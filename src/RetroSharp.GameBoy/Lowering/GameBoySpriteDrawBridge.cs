namespace RetroSharp.GameBoy.Lowering;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The Game Boy's answers to a program's logical sprites, for the library-owned lowering of their draws, widths,
/// animation clips and effects: what the pass knows, and the tenant of the object patterns.
/// </summary>
public sealed class GameBoySpriteDrawBridge
{
    internal GameBoySpriteDrawBridge(
        bool isStoragePlanning,
        IGameBoyObjectPatterns patterns,
        int playfieldRows)
    {
        IsStoragePlanning = isStoragePlanning;
        Patterns = patterns;
        PlayfieldRows = playfieldRows;
    }

    /// <summary>The pass only plans the program's storage, and emits no library statement.</summary>
    public bool IsStoragePlanning { get; }

    /// <summary>The tenant of the object patterns, which the library that created it reads its own plans from.</summary>
    public IGameBoyObjectPatterns Patterns { get; }

    /// <summary>The rows of the playfield, below which the HUD hides sprites (#3394).</summary>
    public int PlayfieldRows { get; }
}
