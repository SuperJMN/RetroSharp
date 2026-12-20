namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// How the camera's start over a scene is kept and shown (#3524, #3603, #3626): where it starts, left of a scene narrower
/// than the screen or above one shorter than the playfield so the screen shows it centred, is the camera's description's
/// answer (<see cref="SdkCameraStreamingFeatures.StartOver"/>). The camera's RAM holds the start under every camera, so
/// whatever reads the camera as a world position reads it. A camera a call moves horizontally shows it through SCX; one
/// that streams no columns, or none, through the image (#3631), which shows the scene from the start, so SCX stays 0 and
/// the cells a program writes at screen columns stay there, as on the NES (#3611). The one scene's start is a constant;
/// under activation each world's descriptor carries its own, which its commit keeps in
/// <c>WorldActivation.StartColumn</c>, 0 before any activation. A program whose scenes are all at least as wide as the
/// screen starts every camera at 0, with the code it had before. Vertically (#3636) the rules are the same: SCY shows
/// the start under a camera a call moves vertically and the image under one no call moves vertically, or none, and
/// under activation the commit keeps each world's start row in <c>WorldActivation.StartRow</c>, 0 before any
/// activation (#3662).
/// </summary>
internal sealed class GameBoyCameraStart(GameBoyCameraSetupContext setup, Portable2DGameBoyRam ram, SdkCameraStart oneScene, SdkCameraStreamingFeatures streaming)
{
    /// <summary>Whether the camera may start left of a scene: a program with a scene narrower than the screen.</summary>
    public bool StartsLeft => streaming.StartsOffOrigin.HasFlag(ScrollAxes.Horizontal);

    /// <summary>Whether the image, not SCX, shows the start, as the camera's description says (#3631).</summary>
    public bool ImageHoldsStart => streaming.ImageHoldsStartOn.HasFlag(ScrollAxes.Horizontal);

    /// <summary>Whether the active world's start is kept in RAM: a camera that may start left over scenes that activate.</summary>
    public bool InRam => StartsLeft && setup.MultiMap is not null;

    /// <summary>The start over the program's one scene.</summary>
    public SdkCameraStart OneScene => oneScene;

    /// <summary>The start over a compiled map.</summary>
    public SdkCameraStart Over(Portable2DGameBoyMapImage world) => Over(world.Width, world.Height, world.StreamY);

    /// <summary>The start over a scene of the given dimensions.</summary>
    public SdkCameraStart Over(int width, int height, int streamY) =>
        streaming.StartOver(new Size2D(width, height), streamY);

    // The start at boot: the one scene's or the startup world's, the origin before any activation.
    private SdkCameraStart Boot =>
        setup.MultiMap is { } plan
            ? plan.StartupId == 0 ? default : Over(plan.Maps.Single(world => world.RuntimeId == plan.StartupId))
            : OneScene;

    /// <summary>SCX at boot: the camera's X then, or 0 where the image holds the start.</summary>
    public int BootScrollX => 8 * Boot.ScrollColumn;

    /// <summary>Whether the image, not SCY, shows the start row, as the camera's description says (#3636).</summary>
    public bool ImageHoldsStartRow => streaming.ImageHoldsStartOn.HasFlag(ScrollAxes.Vertical);

    /// <summary>
    /// Whether the active world's start row is kept in RAM: a camera that may start above a scene, over scenes that
    /// activate (#3662).
    /// </summary>
    public bool RowInRam => streaming.StartsOffOrigin.HasFlag(ScrollAxes.Vertical) && setup.MultiMap is not null;

    /// <summary>SCY at boot: the camera's Y then, or 0 where the image holds the start.</summary>
    public int BootScrollY => 8 * Boot.ScrollRow;

    /// <summary>
    /// A = SCY for the camera: its Y's low byte, or 0 where the image holds the start, which a camera no call moves
    /// vertically never leaves.
    /// </summary>
    public void EmitScrollYToA(IZ80FamilyCodeBuilder builder)
    {
        if (OneScene.ImageRow != 0 || (RowInRam && ImageHoldsStartRow))
        {
            builder.XorA();
        }
        else
        {
            builder.LoadA(ram.Camera.Required().YLow);
        }
    }

    /// <summary>
    /// A = SCX for the camera: its X's low byte, or 0 where the image holds the start, which a camera no call moves
    /// horizontally never leaves, a world's origin being a multiple of 256 pixels.
    /// </summary>
    public void EmitScrollXToA(IZ80FamilyCodeBuilder builder)
    {
        if (ImageHoldsStart)
        {
            builder.XorA();
        }
        else
        {
            builder.LoadA(ram.Camera.Required().XLow);
        }
    }

    /// <summary>
    /// A = A less the image's start column (<see cref="SdkCameraStart.ImageColumn"/>), the tilemap column of
    /// world column A: the one scene's start, or the active world's, read from RAM. Changes B under activation.
    /// </summary>
    public void EmitWorldColumnToImageColumn(IZ80FamilyCodeBuilder builder)
    {
        if (!ImageHoldsStart)
        {
            return;
        }

        if (setup.MultiMap is null)
        {
            builder.SubtractAImmediate(OneScene.ImageColumn & 0xFF);
            return;
        }

        EmitLessActiveStart(builder, ram.WorldActivation.Required().StartColumn);
    }

    /// <summary>
    /// A = A less the active world's start at <paramref name="start"/> (<c>WorldActivation.StartColumn</c> or
    /// <c>WorldActivation.StartRow</c>), a signed byte. Changes B.
    /// </summary>
    public static void EmitLessActiveStart(IZ80FamilyCodeBuilder builder, ushort start)
    {
        builder.LoadBFromA();
        builder.LoadA(start);
        builder.Emit(0x2F); // CPL
        builder.IncrementA(); // A = the start's negation
        builder.AddAFromB();
    }

    /// <summary>HL = the active world's start row, a signed byte, in pixels: the camera's Y at its start. Changes A.</summary>
    public void EmitActiveStartYToHl(IZ80FamilyCodeBuilder builder)
    {
        builder.LoadA(ram.WorldActivation.Required().StartRow);
        builder.LoadLFromA();
        builder.AddAFromA(); // the sign to carry
        builder.SbcAFromA();
        builder.LoadHFromA();
        builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the row's pixels
    }

    /// <summary>
    /// The camera's ring columns at a start <paramref name="start"/> columns from a world's first, or at the active world's
    /// start (<paramref name="start"/> null): a column is written before the camera steps onto it, so the cursors rest on
    /// the columns the next steps bring into view. A world's origin is a multiple of the ring's 32 columns. The ring
    /// counts tilemap columns: where the image holds the start, the start shows at tilemap column 0.
    /// </summary>
    public void EmitRingColumns(IZ80FamilyCodeBuilder builder, SdkCameraCursorAxis columns, int? start)
    {
        if (ImageHoldsStart)
        {
            start = 0;
        }

        var cam = ram.Camera.Required();
        foreach (var (offset, cursor) in new[]
                 {
                     (columns.NextLeading, cam.RightBackgroundColumn),
                     (columns.NextTrailing, cam.LeftBackgroundColumn),
                 })
        {
            if (start is { } constant)
            {
                builder.LoadAImmediate(columns.RingCell(constant + offset));
            }
            else
            {
                builder.LoadA(ram.WorldActivation.Required().StartColumn);
                builder.AddAImmediate(columns.RingCell(offset));
                builder.AndImmediate(columns.RingCells - 1);
            }

            builder.StoreA(cursor);
        }
    }

    /// <summary>HL = the active world's origin column plus its start, the camera's column at its start. Changes A and DE.</summary>
    public void EmitActiveStartColumnToHl(IZ80FamilyCodeBuilder builder)
    {
        var activation = ram.WorldActivation.Required();
        builder.LoadA(activation.StartColumn);
        builder.LoadEFromA();
        builder.AddAFromA(); // the sign to carry
        builder.SbcAFromA();
        builder.LoadDFromA(); // DE = the start, a signed byte
        builder.LoadA(activation.OriginTileXLow);
        builder.LoadLFromA();
        builder.LoadA(activation.OriginTileXHigh);
        builder.LoadHFromA();
        builder.AddHlDe();
    }
}
