namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A machine the Master System backend builds for (ADR 0013). The Game Gear runs the same Z80, VDP
/// and PSG: its LCD shows a 160x144 window of the VDP's 256x192 image, its CRAM holds 12-bit
/// colors, and Start is a bit of port $00 instead of the Pause NMI.
/// </summary>
public sealed class MasterSystemProfile
{
    public static MasterSystemProfile MasterSystem { get; } = new(
        "sms",
        "Master System",
        ".sms",
        MasterSystemTarget.Intrinsics,
        MasterSystemTarget.Capabilities,
        windowX: 0,
        windowY: 0,
        region: 0x40,
        isGameGear: false);

    public static MasterSystemProfile GameGear { get; } = new(
        "gg",
        "Game Gear",
        ".gg",
        MasterSystemTarget.GameGearIntrinsics,
        MasterSystemTarget.GameGearCapabilities,
        windowX: 48,
        windowY: 24,
        region: 0x70,
        isGameGear: true);

    private MasterSystemProfile(
        string id,
        string displayName,
        string romExtension,
        TargetIntrinsicCatalog intrinsics,
        Target2DCapabilities capabilities,
        int windowX,
        int windowY,
        byte region,
        bool isGameGear)
    {
        Id = id;
        DisplayName = displayName;
        RomExtension = romExtension;
        Intrinsics = intrinsics;
        Capabilities = capabilities;
        WindowX = windowX;
        WindowY = windowY;
        Region = region;
        IsGameGear = isGameGear;
    }

    /// <summary>The target id: <c>sms</c> or <c>gg</c>.</summary>
    public string Id { get; }

    public string DisplayName { get; }

    /// <summary>The ROM file extension, with its dot.</summary>
    public string RomExtension { get; }

    public TargetIntrinsicCatalog Intrinsics { get; }

    public Target2DCapabilities Capabilities { get; }

    /// <summary>Where the screen the program sees starts in the VDP's 256x192 image.</summary>
    public int WindowX { get; }

    public int WindowY { get; }

    /// <summary>The header's region nibble: export Master System, or international Game Gear.</summary>
    internal byte Region { get; }

    /// <summary>The Game Gear's 12-bit CRAM, Start port and stereo PSG, rather than the Master System's.</summary>
    internal bool IsGameGear { get; }

    /// <summary>CRAM bytes per color: one RGB222 byte, or a little-endian 12-bit word.</summary>
    internal int CramBytesPerColor => IsGameGear ? 2 : 1;

    /// <summary>Start is port $00 bit 7, active low, instead of Pause's NMI.</summary>
    internal bool ReadsStartFromPort => IsGameGear;

    /// <summary>
    /// Converts a hardware color identity (%RRGGBB on Master System, 0xRGB on Game Gear) into VDP CRAM bit order
    /// (%00BBGGRR on Master System, %0000BBBBGGGGRRRR on Game Gear).
    /// </summary>
    public ushort CramFromIdentity(int identity) => IsGameGear
        ? (ushort)(((identity & 0x00F) << 8) | (identity & 0x0F0) | ((identity >> 8) & 0x00F))
        : (ushort)(((identity & 0x03) << 4) | (identity & 0x0C) | ((identity >> 4) & 0x03));

    /// <summary>The levels a CRAM entry shows: each red, green and blue level of its two or four bits spread over 0-255.</summary>
    public (byte Red, byte Green, byte Blue) CramLevels(ushort color)
    {
        var (bits, scale) = IsGameGear ? (4, 17) : (2, 85);
        var mask = (1 << bits) - 1;
        return ((byte)((color & mask) * scale), (byte)(((color >> bits) & mask) * scale), (byte)(((color >> (2 * bits)) & mask) * scale));
    }

    /// <summary>
    /// An RGB222 CRAM byte (%00BBGGRR), as Palette.Set and the built-in grays name colors, in this
    /// machine's CRAM: on the Game Gear each two-bit level spreads over four bits (0, 5, 10, 15).
    /// </summary>
    public ushort CramFromSmsColor(int smsColor)
    {
        if (!IsGameGear)
        {
            return (ushort)smsColor;
        }

        var red = (smsColor & 0x03) * 5;
        var green = ((smsColor >> 2) & 0x03) * 5;
        var blue = ((smsColor >> 4) & 0x03) * 5;
        return (ushort)((blue << 8) | (green << 4) | red);
    }

    /// <summary>CRAM colors as the bytes the VDP's data port takes, in entry order.</summary>
    public byte[] CramBytes(IEnumerable<ushort> colors) => IsGameGear
        ? colors.SelectMany(color => new[] { (byte)color, (byte)(color >> 8) }).ToArray()
        : colors.Select(color => (byte)color).ToArray();
}
