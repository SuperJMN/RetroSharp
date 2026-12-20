namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The vertical limit over the active world's height, emitted once for the Game Boy, the Master System and the Game
/// Gear: Camera.Follow's word over worlds taller than a byte allows (#2270, #2277) and Camera.VerticalScrollMax's byte.
/// </summary>
public static class Portable2DZ80FamilyCameraFollowLimit
{
    /// <summary>
    /// A = (active world's rows - <paramref name="visibleRows"/>) * 8, or 0 when the world is no taller than the
    /// screen, from the active world's height low byte in RAM at <paramref name="heightLow"/>. Every world the program
    /// activates (<paramref name="worldRows"/>) must fit the byte, or this refuses the query's call <paramref name="at"/>.
    /// </summary>
    public static void EmitByteFromActiveWorldHeight(
        IZ80FamilyCodeBuilder builder,
        ushort heightLow,
        int visibleRows,
        IEnumerable<int> worldRows,
        SourceSpan at)
    {
        foreach (var rows in worldRows)
        {
            SdkCameraInit.RequireWorldWithinVerticalScrollMax(at, rows, visibleRows);
        }

        var zero = builder.CreateLabel("world_activation_vertical_scroll_zero");
        var end = builder.CreateLabel("world_activation_vertical_scroll_end");
        builder.LoadA(heightLow);
        builder.CompareImmediate(checked((byte)visibleRows));
        builder.JumpAbsolute(0xDA, zero); // JP C: height < visible rows
        builder.JumpAbsolute(0xCA, zero); // JP Z: height == visible rows
        builder.SubtractAImmediate(checked((byte)visibleRows));
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.JumpAbsolute(end);
        builder.Label(zero);
        builder.XorA();
        builder.Label(end);
    }

    /// <summary>
    /// HL = (active world's rows - <paramref name="visibleRows"/>) * 8, or, when the world is shorter than the screen, 0
    /// or what <paramref name="emitShorter"/> puts in HL (the camera's start above it, #3635), from the active world's
    /// height word in RAM at <paramref name="heightLow"/> (low byte, then high byte).
    /// </summary>
    public static void EmitFromActiveWorldHeight(
        IZ80FamilyCodeBuilder builder,
        ushort heightLow,
        int visibleRows,
        Action? emitShorter = null)
    {
        var zero = builder.CreateLabel("world_activation_follow_limit_zero");
        var end = builder.CreateLabel("world_activation_follow_limit_end");
        builder.LoadA(heightLow);
        builder.SubtractAImmediate(checked((byte)visibleRows));
        builder.LoadLFromA();
        builder.LoadA((ushort)(heightLow + 1));
        builder.SbcAImmediate(0);
        builder.JumpAbsolute(0xDA, zero); // JP C: height < visible rows
        builder.LoadHFromA();
        builder.AddHlHl();
        builder.AddHlHl();
        builder.AddHlHl();
        builder.JumpAbsolute(end);
        builder.Label(zero);
        if (emitShorter is null)
        {
            builder.LoadHl(0);
        }
        else
        {
            emitShorter();
        }

        builder.Label(end);
    }
}
