namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

// The screen shows a scene shorter than the playfield once, centred vertically (#3666). Under a camera a call moves
// vertically (#3637) the camera starts above the scene, on the four-screen ring whose rows past the scene hold the blank
// tile (#3601), and its scroll shows that start, as the horizontal start does left of a narrow scene (NarrowScenes,
// #3602). Under a camera no call moves vertically, or none, the image holds the start (NesBackgroundWorld.ImageStartRow):
// the camera stands at the name tables' row 0, and what reads it as a world position reads the start.
internal sealed partial class Portable2DNesCamera
{
    // The row the scenes' images start at, above a scene shorter than the playfield, where the image holds the camera's
    // vertical start: one for every scene the program shows (NesBackgroundWorld.ImageStartRow); else 0.
    private int ImageStartRow => setup.WorldImageStartRow;

    // Follow vertical limit start row: negative for a constant short start, 0 when no short scene starts above,
    // or null when packed scenes vary and the active scene's start row is kept in RAM.
    internal int? FollowVerticalLimitStartRow() =>
        ImageStartRow < 0 ? ImageStartRow
            : cameraConfig is { } config && StartsAbove(config) ? ConstantStartRow
            : 0;

    // The camera starts above a scene shorter than the playfield, which then shows centred: on the four-screen ring of a
    // camera a call moves vertically, whose scroll shows the start (SceneStarts).
    private bool StartsAbove(NesCameraConfig config) => config.UseFourScreenNametables && SceneStarts().Any(start => start.ScrollRow < 0);

    // The start row the scroll shows: the scenes' one start, or none where the packed scenes' starts differ
    // (NesActivatedMaps.StartRowVaries) and the activation keeps the active scene's in RAM.
    private int? ConstantStartRow => setup.PacksWorlds && setup.StartRowVaries ? null : SceneStarts().First().ScrollRow;

    // The camera's position at its start, over the zeros EmitCameraStart or the commit stored, for a camera that starts
    // above: its Y, a signed word, whose top is the ring row 60 rows round from the start row, the tile row the scroll
    // shows from, and the packed camera's visible Y and row. The scenes' one start is above them all; where the starts
    // differ, a start of 0, a taller active scene's, keeps the zeros' Y.
    private void EmitStartAbove()
    {
        if (ConstantStartRow is { } start)
        {
            builder.LoadAImmediate((start * SdkCameraStreamPlan.TilePixels) & 0xFF);
            StoreY();
            builder.LoadAImmediate(start + NesCameraConfig.FourScreenRows);
            StoreRow();
            builder.LoadAImmediate(0xFF);
            StoreYHigh();
            return;
        }

        var row = builder.CreateLabel("nes_start_row_done");
        builder.LoadAAbsolute(Activation.StartRow);
        builder.BranchRelative(0xF0, row); // BEQ: a start of 0 keeps the zeros
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        StoreY();
        builder.LoadAAbsolute(Activation.StartRow);
        builder.ClearCarry();
        builder.AddImmediate(NesCameraConfig.FourScreenRows);
        StoreRow();
        builder.LoadAImmediate(0xFF);
        StoreYHigh();
        builder.Label(row);

        void StoreY()
        {
            builder.StoreAZeroPage(CameraRam.Y);
            builder.StoreAZeroPage(CameraRam.NewY);
            if (usePackedColumns)
            {
                builder.StoreAAbsolute(Packed.VisibleCameraYLow);
            }
        }

        void StoreRow()
        {
            builder.StoreAZeroPage(CameraRam.TileRow);
            if (usePackedColumns)
            {
                builder.StoreAAbsolute(Packed.VisibleCameraTileRow);
            }
        }

        void StoreYHigh()
        {
            builder.StoreAAbsolute(CameraRam.YHigh);
            if (usePackedColumns)
            {
                builder.StoreAAbsolute(Packed.VisibleCameraYHigh);
            }
        }
    }

    // The top Ys of the scenes the camera shows (NesHardwareGeometry.TopY, #3601): the packed scenes' own where the camera
    // starts above one of them, else the one top of the band the camera names, the one scene's or the shape packed
    // scenes stream as.
    private IEnumerable<int> SceneTopYs(NesCameraConfig config) =>
        setup.PacksWorlds && setup.StartsAboveAWorld && setup.CompiledSceneTopYs is { } tops
            ? tops
            : [NesHardwareGeometry.TopY(config.StreamY + config.MapHeight)];

    // The active scene's top Y bounds the camera's targets after the range's (CameraYRange), where the packed scenes' tops
    // differ (NesActivatedMaps.TopVaries).
    internal bool KeepsActiveTop() => setup.PacksWorlds && setup.TopVaries;

    /// <summary>
    /// The first picture after a world activation's commit shows the camera at its start (#3602, #3637): the commit writes
    /// PPUSCROLL and PPUCTRL from these, after <see cref="EmitActivationCameraStart"/> put the camera there. They run in
    /// the NMI and touch A and X only, never the main thread's zero-page scratch.
    /// </summary>
    internal NesActivationCameraStart ActivationCameraStart => new(
        EmitActivationCameraStart,
        HasBands ? () => builder.LoadAAbsolute(Bands.First) : CameraStartsLeft ? () => builder.LoadAZeroPage(CameraRam.X) : null,
        cameraConfig is { } config && (StartsAbove(config) || config.InsetRows != 0) ? () => EmitStartScrollYToA(config) : null,
        HasBands
            ? () =>
            {
                EmitStartControlToA();
                EmitFirstNameTableToControl();
            }
            : EmitStartControlToA)
    {
        ShowBands = HasBands ? EmitStageReadyBands : null,
    };

    // A = the start's vertical scroll, where the camera may start above a short scene or moves its picture down to clear
    // the bottom overscan (#3671): the start's tile row on the ring, moved by the bottom overscan's inset rows and counted
    // round the ring and its two name tables, as the camera's scroll takes it (EmitFourScreenCameraScroll). The start is a
    // whole row.
    private void EmitStartScrollYToA(NesCameraConfig config)
    {
        var top = builder.CreateLabel("nes_start_scroll_top_name_table");
        EmitStartRingRowToA(config);
        builder.CompareImmediate(setup.ScreenTileHeight);
        builder.BranchRelative(0x90, top); // BCC: the top name tables
        builder.SubtractImmediate(setup.ScreenTileHeight); // the carry is set
        builder.Label(top);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
    }

    // A = PPUCTRL for the camera's start: the name table bit 8 of its X picks, a signed word where it may start left of a
    // narrow scene (#3602), and the one its ring row picks where it may start above a short scene (#3637); else the top
    // left one.
    private void EmitStartControlToA()
    {
        const int Control = 0x88;
        var startsAbove = cameraConfig is { } config && StartsAbove(config);
        if (startsAbove)
        {
            // X = the bottom name tables' bit where the ring row lies in them.
            var top = builder.CreateLabel("nes_start_control_top_name_table");
            EmitStartRingRowToA(cameraConfig!.Value);
            builder.LoadXImmediate(0);
            builder.CompareImmediate(setup.ScreenTileHeight);
            builder.BranchRelative(0x90, top); // BCC: the top name tables
            builder.LoadXImmediate(0x02);
            builder.Label(top);
        }

        if (CameraStartsLeft)
        {
            builder.LoadAAbsolute(CameraRam.XHigh);
            if (startsAbove)
            {
                builder.ShiftRightA(); // the carry is X's bit 8
                builder.TransferXToA();
                builder.AddImmediate(Control);
                return;
            }

            builder.AndImmediate(0x01);
            builder.OrImmediate(Control);
            return;
        }

        if (startsAbove)
        {
            builder.TransferXToA();
            builder.OrImmediate(Control);
            return;
        }

        builder.LoadAImmediate(Control);
    }

    // A = the ring row the start's scroll shows from: its tile row moved by the bottom overscan's inset rows. The start's
    // row is 0 or an even row above a scene, at most the ring's last but one, so the inset's one row stays in the ring.
    private void EmitStartRingRowToA(NesCameraConfig config)
    {
        builder.LoadAZeroPage(CameraRam.TileRow);
        if (config.InsetRows != 0)
        {
            builder.ClearCarry();
            builder.AddImmediate(config.InsetRows);
        }
    }
}

/// <summary>
/// The camera's start at a scene activation commit: what puts
/// the camera there, and A = the scroll and PPUCTRL its first picture shows it with; no scroll on an axis whose start
/// is the origin's, 0.
/// </summary>
internal sealed record NesActivationCameraStart(Action Start, Action? ScrollXToA, Action? ScrollYToA, Action ControlToA)
{
    /// <summary>What has the scroll's arming show the scene's bands; null in a program without them.</summary>
    public Action? ShowBands { get; init; }
}
