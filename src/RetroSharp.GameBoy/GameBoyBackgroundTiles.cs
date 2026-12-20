namespace RetroSharp.GameBoy;

/// <summary>
/// The numbers of the background's tiles and where video memory keeps their patterns (#4485). The background's tiles
/// are allocated in order as slots: tile 0, the glyphs, then a scene's own. Slot <c>s</c> is tile number <c>s</c> below
/// 128 and <c>s + <see cref="Skip"/></c> from 128 on, where <see cref="Skip"/> is the sprite tiles past 128. Once sprites
/// and background pass 256 tiles together they split (LCDC bit 4 clear): sprites take tiles from <c>$8000</c>, and the
/// background reads numbers 0 to 127 at <c>$9000-$97FF</c> and 128 to 255 at <c>$8800-$8FFF</c>, where the sprite
/// tiles past 128 lie, so its numbers from 128 on start after those. Without a split, or beside sprites of 128 tiles or
/// fewer, the numbers are the slots.
/// </summary>
public readonly record struct GameBoyBackgroundTiles(int Skip)
{
    /// <summary>The first number the signed background reads at <c>$8800</c>, and the first slot past <c>$97FF</c>.</summary>
    public const int SignedHigh = 128;

    /// <summary>The background beside <paramref name="spriteTiles"/> sprite tiles.</summary>
    public static GameBoyBackgroundTiles Beside(int spriteTiles) => new(Math.Max(0, spriteTiles - SignedHigh));

    /// <summary>The first slot past the background's numbers: 256 less the sprite tiles past 128.</summary>
    public int End => 256 - Skip;

    public int Number(int slot) => slot < SignedHigh ? slot : slot + Skip;

    /// <summary>Where the pattern of background tile <paramref name="number"/> is, as the hardware reads it.</summary>
    public static ushort PatternAddress(int number, bool signed) =>
        checked((ushort)((signed && number < SignedHigh ? 0x9000 : 0x8000) + number * 16));

    /// <summary>
    /// The slots from <paramref name="first"/> on, <paramref name="count"/> of them, as runs consecutive in video
    /// memory, each with the address of its first pattern: two where a signed background's slots pass 127.
    /// </summary>
    public IEnumerable<(int Slot, int Count, ushort Address)> Runs(int first, int count, bool signed)
    {
        var low = signed ? Math.Clamp(SignedHigh - first, 0, count) : count;
        if (low != 0)
        {
            yield return (first, low, PatternAddress(Number(first), signed));
        }

        if (count - low != 0)
        {
            yield return (first + low, count - low, PatternAddress(Number(first + low), signed));
        }
    }
}
