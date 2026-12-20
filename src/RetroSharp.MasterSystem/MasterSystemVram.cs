namespace RetroSharp.MasterSystem;

/// <summary>Where the boot configuration places the VDP tables in the 16 KiB of VRAM.</summary>
public static class MasterSystemVram
{
    /// <summary>Bytes of a tile's pattern, 8 rows of 4 bitplanes.</summary>
    public const int TileBytes = 32;

    /// <summary>Background tiles, from tile 0.</summary>
    internal const ushort BackgroundPatterns = 0x0000;

    /// <summary>Sprite tiles (register 6 = $FF selects the upper pattern half).</summary>
    internal const ushort SpritePatterns = 0x2000;

    /// <summary>The 32x28 name table (register 2 = $FF).</summary>
    internal const ushort NameTable = 0x3800;

    /// <summary>The name table's columns.</summary>
    public const int NameTableColumns = 32;

    /// <summary>The name table's rows.</summary>
    public const int NameTableRows = 28;

    /// <summary>A name table cell's attribute bit 3, which shows its tile in the sprite palette.</summary>
    public const ushort SpritePaletteAttribute = 0x0800;

    /// <summary>The entries of the VDP's color RAM: the background palette's 16, then the sprite palette's.</summary>
    public const int CramEntries = 32;

    /// <summary>The sprite attribute table (register 5 = $FF).</summary>
    internal const ushort SpriteAttributeTable = 0x3F00;
}
