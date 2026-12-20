namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The camera's columns in a program that activates worlds (#1786). The map that holds every world places each from its
/// origin; the camera walks the active world's columns, and a column past either of its edges counts round to them, so
/// the screen shows, and the box queries read, that world's columns again and never the ones beside it. Before any
/// activation the camera walks the map's columns from its first.
/// </summary>
internal sealed partial class Portable2DGameBoyCamera
{
    internal const string ActiveWorldColumnLabel = "camera_active_world_column";
    internal const string ActiveWorldColumnFromLabel = "camera_active_world_column_from";
    private const string ActiveWorldLocalColumnLabel = "camera_active_world_local_column";

    // A camera over worlds that activate: its source columns count round the active world's.
    internal bool CameraWalksActiveWorld =>
        setup.MultiMap is not null && CameraSetup is not null;

    /// <summary>
    /// HL = the map column HL names, counted round the active world's columns: from its origin, one width at a time.
    /// Before any activation the world's width is 0 and its origin 0, and the column counts round the whole map. HL
    /// may lie up to 32767 columns before the origin. Keeps BC; changes A, DE and the flags. Emitted once in the fixed
    /// bank for a camera over worlds that activate, with camera_active_world_column_from, which counts the column HL
    /// names from the one DE names round in place, and camera_active_world_local_column, which counts a column from the
    /// origin round in place; both leave DE = the width.
    /// </summary>
    internal void EmitActiveWorldColumnRoutine()
    {
        if (!CameraWalksActiveWorld)
        {
            return;
        }

        builder.Label(ActiveWorldColumnLabel);
        builder.LoadA(Activation.OriginTileXLow);
        builder.LoadEFromA();
        builder.LoadA(Activation.OriginTileXHigh);
        builder.LoadDFromA(); // DE = the origin
        builder.PushDe();
        EmitCallActiveWorldColumnFrom();
        builder.PopDe();
        builder.AddHlDe(); // back from the origin
        builder.Emit(0xC9); // RET

        // HL = the column HL names from the one DE names, counted round the world's width. Keeps BC.
        builder.Label(ActiveWorldColumnFromLabel);
        builder.LoadAFromL();
        builder.Emit(0x93); // SUB E
        builder.LoadLFromA();
        builder.LoadAFromH();
        builder.Emit(0x9A); // SBC A,D
        builder.LoadHFromA();

        // HL = the column from the origin HL names, counted round the world's width. Keeps BC. A world the screen shows
        // once does not repeat, so its column stays as it is (#3596, #3901).
        builder.Label(ActiveWorldLocalColumnLabel);
        EmitActiveWorldWidthToDe();
        var compositeWidth = setup.MultiMap!.CompositeWidth;
        if (ActivatesSceneShownOnce && !ActivatesSceneThatRepeats)
        {
            builder.Emit(0xC9); // RET: no activated scene repeats horizontally
            GameBoySceneShownOnce.EmitActiveOutsideRoutine(builder, Activation, compositeWidth);
            return;
        }

        var below = builder.CreateLabel("camera_active_world_column_below");
        var above = builder.CreateLabel("camera_active_world_column_above");
        if (ActivatesSceneThatRepeats)
        {
            var shownOnce = builder.CreateLabel("camera_active_world_column_shown_once");
            GameBoySceneShownOnce.EmitJumpIfActiveSceneShowsOnce(builder, Activation, shownOnce);
            builder.JumpRelative(0x18, below); // JR
            builder.Label(shownOnce);
            builder.Emit(0xC9); // RET
        }

        EmitWrapSignedHlByDe(below, above);
        builder.Emit(0xC9); // RET
        if (ActivatesSceneShownOnce)
        {
            GameBoySceneShownOnce.EmitActiveOutsideRoutine(builder, Activation, compositeWidth);
        }
    }

    // HL = signed HL counted round DE (DE > 0) into [0, DE - 1]. Keeps BC and DE; changes A and flags.
    internal void EmitWrapSignedHlByDe(string belowLabel, string aboveLabel)
    {
        // Up a width at a time while it lies before 0.
        builder.Label(belowLabel);
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, aboveLabel); // JR Z
        builder.AddHlDe();
        builder.JumpRelative(0x18, belowLabel); // JR

        // Down a width at a time until it lies before 0, then up the last one.
        builder.Label(aboveLabel);
        builder.LoadAFromL();
        builder.Emit(0x93); // SUB E
        builder.LoadLFromA();
        builder.LoadAFromH();
        builder.Emit(0x9A); // SBC A,D
        builder.LoadHFromA();
        builder.JumpRelative(0x30, aboveLabel); // JR NC
        builder.AddHlDe();
    }

    // DE = the active world's width, or before any activation the map's. Changes A.
    private void EmitActiveWorldWidthToDe() =>
        EmitActiveWorldDimensionToDe(Activation.WidthLow, Activation.WidthHigh, setup.MultiMap!.CompositeWidth);

    // DE = the active world's dimension at `low` and `high`, or before any activation the composite map's, `map`, which
    // the camera walks then. Changes A.
    private void EmitActiveWorldDimensionToDe(ushort low, ushort high, int map)
    {
        var active = builder.CreateLabel("active_world_dimension_ready");
        builder.LoadA(low);
        builder.LoadEFromA();
        builder.LoadA(high);
        builder.LoadDFromA();
        builder.Emit(0xB3); // OR E
        builder.JumpRelative(0x20, active); // JR NZ: a world is active
        builder.LoadDe(checked((ushort)map));
        builder.Label(active);
    }

    // HL = the map column HL names, counted round the active world's (camera_active_world_column).
    internal void EmitCallActiveWorldColumn() => builder.JumpAbsolute(0xCD, ActiveWorldColumnLabel); // CALL

    // HL = the column HL names from the one DE names, counted round the active world's columns; DE = its width. Keeps
    // BC.
    internal void EmitCallActiveWorldColumnFrom() => builder.JumpAbsolute(0xCD, ActiveWorldColumnFromLabel); // CALL

    // HL = the column from the active world's origin HL names, counted round its columns; DE = its width. Keeps BC.
    internal void EmitCallActiveWorldLocalColumn() => builder.JumpAbsolute(0xCD, ActiveWorldLocalColumnLabel); // CALL

    // A step of a camera over worlds that activate: the background columns step in the ring, and the source columns,
    // with the camera's own, count round the active world's, or, while it shows once, step as words.
    private void EmitStepColumnCursorsInActiveWorld(GameBoyCameraConfig config, bool forward)
    {
        var axis = CameraEdgePrimitives.Columns;
        foreach (var cursor in axis.Ring)
        {
            CameraEdges.EmitStep(cursor, config.Plan.Columns.RingCells, forward);
        }

        foreach (var cursor in axis.Source)
        {
            var high = ColumnWord(config) ? cursor.High : null;
            EmitLoadColumnToHl(cursor.Low, high);
            if (forward)
            {
                builder.IncrementHl();
            }
            else
            {
                builder.DecrementHl();
            }

            EmitCallActiveWorldColumn();
            StoreHl(cursor.Low, high);
        }
    }

    // HL = the column at `low`, and its high byte at `high`, or 0 for a column of one byte.
    internal void EmitLoadColumnToHl(ushort low, ushort? high)
    {
        LoadHl(low, high);
        if (high is null)
        {
            builder.Emit(0x26, 0x00); // LD H,0
        }
    }
}
