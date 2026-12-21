namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Rt = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.Runtime;

/// <summary>
/// Portable2D's Game Boy collision queries (<c>Scene.Aabb*</c>, <c>Camera.Aabb*</c>, <c>Scene.TileFlagsAt</c>,
/// <c>Scene.TileKindAt</c>, and <c>Scene.TouchTiles</c>) over <see cref="SdkAabbQueryPlan"/> and
/// <see cref="SdkAabbBoxCoordinates"/>.
/// </summary>
internal sealed partial class Portable2DGameBoyCollision
{
    private const WorldTileFlags SupportedCollisionFlags =
        WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform;

    private const string CameraWordColumnLabel = "camera_word_pixel_column";

    private readonly GameBoyFlagQuerySetup setup;
    private readonly IReadOnlyList<SdkCollisionWorld> flagMaps;
    private readonly Portable2DGameBoyRam ram;
    private readonly Portable2DGameBoyCamera? camera;
    private readonly Portable2DGameBoyTileChanges tileChanges;
    private readonly SdkAabbQueryTarget queryTarget;
    private readonly SdkAabbHorizontalRepeat horizontalRepeat;

    internal Portable2DGameBoyCollision(
        GameBoyFlagQuerySetup setup,
        SdkCollisionProgram collisionProgram,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyCamera? camera,
        Portable2DGameBoyTileChanges tileChanges,
        Portable2DGameBoyBackgroundSetup background)
    {
        flagMaps = background.FlagMaps;
        this.setup = setup;
        this.ram = ram;
        this.camera = camera;
        this.tileChanges = tileChanges;
        var patterns = Portable2DGameBoySpritePatterns.Of(setup.ObjectPatterns);
        var streaming = patterns.StaticSetup.Camera;
        horizontalRepeat = SdkAabbQueryPlan.HorizontalRepeatOf(streaming.MixesHorizontalRepeat, streaming.RepeatsAnySceneHorizontally);
        Func<string, int> spriteWidth = patterns.LogicalWidth;
        queryTarget = new SdkAabbQueryTarget("gb", setup.ScreenWidth, spriteWidth, WorldTileLimit: 256)
        {
            RepeatsVertically = setup.RepeatsVertically,
            HorizontalRepeat = horizontalRepeat,
            StartsWithoutWorld = setup.StartsWithoutActive,
        };

        var operations = collisionProgram.EachOnce();
        ReadsFlags = collisionProgram.ReadsWorldFlags;
        AsksBoxQueries = collisionProgram.AsksBoxQueries;

        var scans = operations.OfType<SdkWorldTileKindScanCall>().ToArray();
        ReadsOneCellKinds = scans
            .Where(scan => scan.IsOneCell)
            .Select(TouchPlan)
            .Any(plan => !plan.AlwaysMisses);
        ReadsKindRows = scans
            .Where(scan => !scan.IsOneCell)
            .Select(TouchPlan)
            .Any(plan => !plan.AlwaysMisses);

        var splitsBoxes = tileChanges.HasTileChangeMaps && ReadsFlags && (AsksBoxQueries || ReadsKindRows);
        UsesWorldBoxRoutine = operations
            .OfType<SdkWorldAabbCall>()
            .Select(SdkAabbQuery.Of)
            .Any(query => !SdkAabbQueryPlan.AlwaysMiss(query.Probes(spriteWidth), query.Flags, flagMaps))
            || splitsBoxes;
        WalksWorldBoxes = UsesWorldBoxRoutine || ReadsKindRows;

        UsesCameraWordColumnRoutine = (camera?.HasCameraSetup ?? false)
            && operations
                .OfType<SdkCameraAabbCall>()
                .Where(call => call.ScreenX.MayBeWord)
                .Select(SdkAabbQuery.Of)
                .Any(query => !SdkAabbQueryPlan.AlwaysMiss(query.Probes(spriteWidth), query.Flags, flagMaps));

        var hasProbingCameraBox = operations
            .OfType<SdkCameraAabbCall>()
            .Select(SdkAabbQuery.Of)
            .Any(query => !SdkAabbQueryPlan.AlwaysMiss(query.Probes(spriteWidth), query.Flags, flagMaps));
        BoxColumnWrap = hasProbingCameraBox ? CameraColumnWrap : SdkAabbColumnWrap.Bounded;

        if (WalksWorldBoxes)
        {
            ram.ReserveWorldBox(setup.Ram);
        }

        if (ReadsOneCellKinds || ReadsKindRows)
        {
            ram.ReserveTileTouchScratch(setup.Ram);
        }

        if (ReadsFlags)
        {
            ram.ReserveTileFlagsScratch(setup.Ram);
        }
    }

    /// <summary>How the box routine wraps its columns: as the camera's boxes that probe do, or bounded without one.</summary>
    internal SdkAabbColumnWrap BoxColumnWrap { get; }

    internal bool ReadsFlags { get; }

    internal bool AsksBoxQueries { get; }

    internal bool ReadsOneCellKinds { get; }

    internal bool ReadsKindRows { get; }

    internal bool UsesWorldBoxRoutine { get; }

    internal bool WalksWorldBoxes { get; }

    internal bool UsesCameraWordColumnRoutine { get; }

    internal bool HasFixedRoutines =>
        UsesCameraWordColumnRoutine || WalksWorldBoxes || ReadsOneCellKinds || ReadsKindRows;

    private SdkAabbColumnWrap CameraColumnWrap => SdkAabbQueryPlan.ColumnWrapOf(horizontalRepeat);

    // Scene.TileFlagsAt, the Game Boy's own read (#1772): the collision flags of the tile under a byte world pixel,
    // read as Scene.TileKindAt reads a kind, through the plan of a one-pixel world box over the collision flags
    // (SdkAabbQuery), so it reads the flags of the tiles SetTile may draw as well; 0 when no world the program may
    // show, nor any such tile, carries one.
    private Portable2DGameBoyTileChanges AttachTileChanges(GameBoyLoweringContext context)
    {
        tileChanges.AttachLoweringContext(context);
        return tileChanges;
    }

    internal void EmitReadWorldTileFlags(SdkWorldTileFlagsCall operation, GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        var plan = AabbQueryPlan(operation);
        if (plan.AlwaysMisses)
        {
            builder.LoadAImmediate(0);
            return;
        }

        AttachTileChanges(context).EmitSetTileFlagsGuard(operation.WorldX, operation.WorldY, () =>
            EmitWorldAabbFlagsAt(context, SdkWordExpression.ZeroExtended(operation.WorldX), 0, SdkWordExpression.ZeroExtended(operation.WorldY), 0, plan));

        // A world with game-defined kinds keeps them in the flags' high bits (#1442); the flags are the low ones.
        if (flagMaps.Any(world => world.HasAny((WorldTileFlags)WorldTileKinds.Mask)))
        {
            builder.AndImmediate((int)SupportedCollisionFlags);
        }
    }

    // A = the flags of the active world's tile at the local tile the actions leave in A, read from the composite
    // world at the active world's first column. The tile is compared with the active world's size, read at runtime,
    // unless the actions bound it already (boundsAtRuntime false).
    private void EmitActivatedWorldTileFlagsAt(GameBoyLoweringContext context, Action emitLocalTileX, Action emitLocalTileY, bool boundsAtRuntime)
    {
        var activation = ram.WorldActivation.Required();
        var builder = context.Builder;
        var xInBounds = builder.CreateLabel("world_activation_x_in_bounds");
        var yInBounds = builder.CreateLabel("world_activation_y_in_bounds");
        var outOfBounds = builder.CreateLabel("world_activation_flags_oob");
        var end = builder.CreateLabel("world_activation_flags_end");

        emitLocalTileX();
        builder.StoreA(ram.ScreenTileFlagsColumn);
        if (boundsAtRuntime)
        {
            EmitActivatedWorldBound(builder, ram.ScreenTileFlagsColumn, activation.WidthLow, activation.WidthHigh, xInBounds, outOfBounds);
        }

        emitLocalTileY();
        builder.StoreA(Rt.WordScratchHigh);
        if (boundsAtRuntime)
        {
            EmitActivatedWorldBound(builder, Rt.WordScratchHigh, activation.HeightLow, activation.HeightHigh, yInBounds, outOfBounds);
        }

        builder.LoadA(ram.ScreenTileFlagsColumn);
        builder.LoadBFromA();
        builder.LoadA(activation.OriginTileXLow);
        builder.AddAFromB();
        builder.StoreA(ram.ScreenTileFlagsColumn);
        builder.LoadA(activation.OriginTileXHigh);
        builder.AdcAImmediate(0);
        builder.StoreA(ram.ScreenTileFlagsColumnHigh);
        builder.LoadA(Rt.WordScratchHigh);
        builder.LoadCFromA();
        builder.LoadA(ram.ScreenTileFlagsColumn);
        builder.LoadBFromA();
        EmitCameraMapFlagsAtSourceColumnInBAndRowInC(context, context.Video.MultiMap!.CompositeWidth);
        builder.JumpAbsolute(end);

        builder.Label(outOfBounds);
        builder.LoadAImmediate(0);
        builder.Label(end);
    }

    // Jumps to outOfBounds unless the byte tile stored at `tile` is below the active world's size on its axis, a
    // word at `low` and `high`: every byte tile is when the size is 256 or more.
    private static void EmitActivatedWorldBound(IZ80FamilyCodeBuilder builder, ushort tile, ushort low, ushort high, string inBounds, string outOfBounds)
    {
        builder.LoadA(high);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, inBounds); // A byte coordinate is in range when the size is 256 or more.
        builder.LoadA(tile);
        builder.LoadBFromA();
        builder.LoadA(low);
        builder.CompareB();
        builder.JumpAbsolute(0xDA, outOfBounds); // size < tile
        builder.JumpAbsolute(0xCA, outOfBounds); // size == tile
        builder.Label(inBounds);
    }

    internal void EmitWorldAabb(SdkWorldAabbCall operation, GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        var plan = AabbQueryPlan(operation);
        var hitTop = plan.Query.HitTop;
        var flags = plan.Query.Flags;
        if (plan.AlwaysMisses)
        {
            EmitAabbNoHit(builder, plan.Query);
            return;
        }

        Action emitWorldBoxCall = () =>
        {
            var miss = builder.CreateLabel("world_aabb_miss");
            var end = builder.CreateLabel("world_aabb_end");
            builder.LoadBc((ushort)(((plan.Probes.Width - 1) << 8) | (plan.Probes.Height - 1)));
            builder.LoadAImmediate((int)flags);
            builder.JumpAbsolute(0xCD, WorldBoxLabel);
            builder.JumpAbsolute(0xD2, miss); // JP NC: no tile with a flag asked
            if (hitTop)
            {
                // The top of the hit's row: its row times 8, a word.
                builder.LoadLFromA();
                builder.LoadHImmediate(0);
                builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times
            }
            else
            {
                builder.LoadAImmediate(1);
            }

            builder.JumpAbsolute(end);
            builder.Label(miss);
            EmitAabbNoHit(builder, plan.Query);
            builder.Label(end);
        };

        if (!tileChanges.ReadsChangedCells && !tileChanges.HasTileChangeMaps)
        {
            EmitWorldBoxCorner(context, operation.WorldX, operation.WorldXOffset, operation.WorldY, operation.WorldYOffset);
            emitWorldBoxCall();
            return;
        }

        AttachTileChanges(context).EmitSetTileWorldBoxGuard(
            operation.WorldX,
            operation.WorldXOffset,
            operation.WorldY,
            operation.WorldYOffset,
            plan.Probes,
            flags,
            hitTop,
            emitWorldBoxCall);
    }

    // Game Boy world_box takes X in HL and Y in DE.
    private static void EmitWorldBoxCorner(GameBoyLoweringContext context, SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset)
    {
        context.Expressions.EmitWordExpressionToDe(y, yOffset);
        context.Expressions.EmitWordExpressionToHl(x, xOffset, keepDe: true);
    }

    // A = the flags of the world tile under a pixel, 0 when the pixel has none (SdkAabbWorldTiles), past the
    // active world's edges included (SdkAabbActiveWorld): the plan's size bounds the tile, or, where the
    // activatable worlds differ in size, the active world's, read at runtime. While no world is active, no pixel has one.
    private void EmitWorldAabbFlagsAt(
        GameBoyLoweringContext context,
        SdkWordExpression x,
        int xOffset,
        SdkWordExpression y,
        int yOffset,
        SdkAabbQueryPlan plan)
    {
        var builder = context.Builder;
        var outOfBounds = builder.CreateLabel("world_aabb_oob");
        var end = builder.CreateLabel("world_aabb_flags_end");
        var tiles = plan.WorldTiles;
        var world = plan.ActiveWorld;
        EmitNoActiveWorldJump(builder, world, outOfBounds);
        int? width = world.SizeVaries ? null : world.Width;
        int? height = world.SizeVaries ? null : world.Height;
        if (setup.HasMultiMap)
        {
            EmitActivatedWorldTileFlagsAt(
                context,
                () => EmitWorldTileOrSkip(context, x, xOffset, tiles, width, outOfBounds),
                () => EmitWorldTileOrSkip(context, y, yOffset, tiles, height, outOfBounds),
                boundsAtRuntime: world.SizeVaries);
        }
        else
        {
            EmitWorldTileOrSkip(context, x, xOffset, tiles, width, outOfBounds);
            builder.StoreA(ram.ScreenTileFlagsColumn);
            EmitWorldTileOrSkip(context, y, yOffset, tiles, height, outOfBounds);
            builder.LoadCFromA();
            builder.LoadA(ram.ScreenTileFlagsColumn);
            builder.LoadBFromA();
            EmitMapFlagsAtSourceColumnInBAndRowInC(context);
        }

        builder.JumpAbsolute(end);
        builder.Label(outOfBounds);
        builder.LoadAImmediate(0);
        builder.Label(end);
    }

    // A = the tile under a world pixel word, or a jump to outside when the pixel has none (SdkAabbWorldTiles):
    // at or past the target's limit, whose 256 tiles put its first pixel at a whole high byte, or at or past
    // the world's last tile (worldTiles, when the world ends before the limit; none when the target compares
    // the tile itself). Below the limit the high byte is under 8, so it shifts straight into the tile's top
    // three bits: the tile is H << 5 | L >> 3.
    private static void EmitWorldTileOrSkip(GameBoyLoweringContext context, SdkWordExpression pixel, int offset, SdkAabbWorldTiles tiles, int? worldTiles, string outside)
    {
        if (tiles is not { Limit: 256, LimitPixel: { } limitPixel })
        {
            throw new InternalCompilerError(
                $"The Game Boy finds a scene tile from a pixel's high byte under a limit of 256 tiles, not {tiles.Limit?.ToString() ?? "none"}.");
        }

        var builder = context.Builder;
        context.Expressions.EmitWordExpressionToHl(pixel, offset);
        builder.LoadAFromH();
        builder.CompareImmediate(limitPixel >> 8);
        builder.JumpAbsolute(0xD2, outside); // JP NC,outside
        builder.Emit(0xCB, 0x37); // SWAP A
        builder.AddAFromA();
        builder.LoadBFromA();
        builder.LoadAFromL();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.OrAFromB();
        if (worldTiles is { } end && tiles.EndsBeforeLimit(end))
        {
            builder.CompareImmediate(end);
            builder.JumpAbsolute(0xD2, outside); // JP NC,outside
        }
    }

    // A = the world row under a world pixel Y, or a jump to skipLabel when the world has no row
    // there. Rows counted from the camera's have a row everywhere (see EmitRepeatingWorldPixelToSourceRow).
    // The rows of an active world shorter than the tallest carry no flag.
    private void EmitCameraWorldRowOrSkip(GameBoyLoweringContext context, SdkWordExpression worldY, int offset, SdkAabbQueryPlan query, string skipLabel)
    {
        if (query.ActiveWorld.RepeatingRows is { } repeating && query.Coordinates.Rows == SdkAabbRows.Camera)
        {
            EmitRepeatingWorldPixelToSourceRow(context, worldY, offset, repeating);
            return;
        }

        EmitWorldTileOrSkip(context, worldY, offset, query.WorldTiles, query.ActiveWorld.Height, skipLabel);
    }

    // A = the row of a repeating world under a world pixel Y, counted from the camera's top source
    // row as the screen shows it: the signed tile rows from the camera's top tile to the pixel, plus
    // that row, modulo the height (SdkVerticalRepeat). It takes the same time wherever the camera is.
    private void EmitRepeatingWorldPixelToSourceRow(GameBoyLoweringContext context, SdkWordExpression worldY, int offset, SdkAabbRepeatingRows rows)
    {
        var cam = ram.Camera.Required();
        var builder = context.Builder;
        context.Expressions.EmitWordExpressionToHl(worldY, offset);
        builder.LoadA(cam.YLow);
        builder.AndImmediate(0xF8);
        builder.LoadBFromA();
        builder.LoadAFromL();
        builder.SubtractB();
        builder.LoadLFromA();
        builder.LoadA(cam.YHigh);
        builder.LoadBFromA();
        builder.LoadAFromH();
        builder.SbcB();
        builder.LoadHFromA();
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        builder.LoadA(cam.TopSourceRow);
        builder.LoadBFromA();
        builder.LoadAFromL();
        builder.AddAFromB();
        if (rows.WrapsByMask)
        {
            builder.AndImmediate(rows.Height - 1);
            return;
        }

        builder.LoadLFromA();
        builder.LoadAFromH();
        builder.AdcAImmediate(0);
        builder.LoadHFromA();
        builder.LoadDe((ushort)rows.Bias);
        builder.AddHlDe();
        foreach (var step in rows.DivisionSteps)
        {
            builder.LoadAFromL();
            builder.SubtractAImmediate(step & 0xFF);
            builder.LoadEFromA();
            builder.LoadAFromH();
            builder.SbcAImmediate(step >> 8);
            builder.Emit(0x38, 0x02); // JR C,+2: HL was below the step
            builder.LoadHFromA();
            builder.LoadLFromE();
        }

        builder.LoadAFromL();
    }

    private static void EmitWorldPixelTileTop(GameBoyLoweringContext context, SdkWordExpression expression, int offset)
    {
        var builder = context.Builder;
        context.Expressions.EmitWordExpressionToHl(expression, offset);
        builder.LoadAFromL();
        builder.AndImmediate(0xF8);
        builder.LoadLFromA();
    }

    internal void EmitCameraAabb(SdkCameraAabbCall operation, GameBoyLoweringContext context, Portable2DGameBoyCamera activeCamera)
    {
        var query = AabbQueryPlan(operation);
        if (query.AlwaysMisses)
        {
            EmitAabbNoHit(context.Builder, query.Query);
            return;
        }

        var config = activeCamera.SetupCameraRuntimeConfig;
        AttachTileChanges(context).EmitSetTileCameraBoxGuard(
            operation.ScreenX,
            operation.WorldY,
            operation.WorldYOffset,
            query.Probes,
            query.Coordinates,
            operation.Flags,
            operation.HitTop,
            () => EmitCameraAabbProbes(context, activeCamera, operation.ScreenX, operation.WorldY, operation.WorldYOffset, (int)operation.Flags, config, query, operation.HitTop));
    }

    // The world-space probe walk shared by the tiles and hit-top queries: rows, columns, the constant-world-Y
    // shortcut and the out-of-world row skip. Only the action on a hit differs.
    private void EmitCameraAabbProbes(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkWordExpression screenX,
        SdkWordExpression worldY,
        int worldYOffset,
        int flags,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        SdkAabbQueryPlan query,
        bool hitTop)
    {
        var builder = context.Builder;
        var coordinates = query.Coordinates;
        var hasBoundedScene = coordinates.ColumnWrap != SdkAabbColumnWrap.CountedRound;
        var name = hitTop ? "camera_aabb_hit_top" : "camera_aabb_tiles";
        var foundLabel = builder.CreateLabel(name + "_found");
        var endLabel = builder.CreateLabel(name + "_end");
        var missLabel = builder.CreateLabel(name + "_miss");
        EmitNoActiveWorldJump(builder, query.ActiveWorld, missLabel);
        int? constantWorldY = coordinates.Rows == SdkAabbRows.World && TrySdkConst(worldY, out var constant) ? constant : null;
        foreach (var yOffset in query.Probes.RowOffsets)
        {
            var hitTopOffset = worldYOffset + yOffset;
            var nextRowLabel = builder.CreateLabel(name + "_next_row");
            if (constantWorldY is null)
            {
                EmitCameraWorldRowOrSkip(context, worldY, hitTopOffset, query, nextRowLabel);
                builder.StoreA(Rt.WordScratchHigh);
            }

            foreach (var xOffset in query.Probes.ColumnOffsets)
            {
                var nextProbeLabel = hasBoundedScene || hitTop
                    ? builder.CreateLabel(name + "_next")
                    : null;
                if (constantWorldY is { } worldYPixel)
                {
                    EmitCameraTileFlagsAtRow(context, activeCamera, screenX, xOffset, coordinates.ColumnWrap, query.WorldTiles.TileAt(worldYPixel + hitTopOffset, query.ActiveWorld.Height), config, nextProbeLabel);
                }
                else
                {
                    EmitCameraTileFlagsAtStoredRow(context, activeCamera, screenX, xOffset, coordinates.ColumnWrap, config, nextProbeLabel);
                }

                EmitAabbHit(builder, flags, name, hitTop, foundLabel, endLabel, nextProbeLabel, () => EmitWorldPixelTileTop(context, worldY, hitTopOffset));
            }

            builder.Label(nextRowLabel);
        }

        EmitAabbWalkTail(builder, query.Query, hitTop, foundLabel, endLabel, missLabel);
    }

    // After a probe's flags are in A: tiles jump to the found tail when any wanted flag is set; hit-top skips to
    // the next probe when none is, otherwise loads the hit tile's top and leaves. When `nextProbeLabel` is given,
    // an out-of-scene column probe can jump straight to it without emitting a trailing `JP end / XOR A` per probe.
    private static void EmitAabbHit(IZ80FamilyCodeBuilder builder, int flags, string name, bool hitTop, string foundLabel, string endLabel, string? nextProbeLabel, Action emitTileTop)
    {
        builder.AndImmediate(flags);
        builder.CompareImmediate(0);
        if (!hitTop)
        {
            builder.JumpAbsolute(0xC2, foundLabel); // JP NZ,foundLabel
            if (nextProbeLabel is not null)
            {
                builder.Label(nextProbeLabel);
            }

            return;
        }

        var nextLabel = nextProbeLabel ?? builder.CreateLabel(name + "_next");
        builder.JumpAbsolute(0xCA, nextLabel); // JP Z,nextLabel
        emitTileTop();
        builder.JumpAbsolute(endLabel);
        builder.Label(nextLabel);
    }

    private static void EmitAabbWalkTail(IZ80FamilyCodeBuilder builder, SdkAabbQuery query, bool hitTop, string foundLabel, string endLabel, string missLabel)
    {
        builder.Label(missLabel);
        EmitAabbNoHit(builder, query);
        if (!hitTop)
        {
            builder.JumpAbsolute(endLabel);
            builder.Label(foundLabel);
            builder.LoadAImmediate(1);
        }

        builder.Label(endLabel);
    }

    // A camera box, or a one-pixel world read, jumps to its no-hit tail while no world is active, before the
    // program's first activation commits (SdkAabbActiveWorld.MayBeNone).
    private void EmitNoActiveWorldJump(IZ80FamilyCodeBuilder builder, SdkAabbActiveWorld world, string missLabel)
    {
        if (!world.MayBeNone)
        {
            return;
        }

        builder.LoadA(ram.WorldActivation.Required().ActiveWorld);
        builder.Emit(0xB7); // OR A: 0 while none is active
        builder.JumpAbsolute(0xCA, missLabel); // JP Z
    }

    // A = the flags of the tile at a camera column and a constant world row, 0 when the row's pixel
    // has no tile (SdkAabbWorldTiles.TileAt).
    private void EmitCameraTileFlagsAtRow(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        int? row,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene = null)
    {
        var builder = context.Builder;
        if (row is not { } tileRow)
        {
            if (outsideScene is not null)
            {
                builder.JumpAbsolute(outsideScene);
            }
            else
            {
                builder.LoadAImmediate(0);
            }

            return;
        }

        EmitCameraColumnFlags(
            context,
            activeCamera,
            screenPixelX,
            screenPixelXOffset,
            columnWrap,
            config,
            () => EmitCameraMapFlagsAtSourceColumnInA(context, tileRow, config.MapWidth),
            outsideScene);
    }

    private void EmitCameraTileFlagsAtStoredRow(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene = null) =>
        EmitCameraColumnFlags(
            context,
            activeCamera,
            screenPixelX,
            screenPixelXOffset,
            columnWrap,
            config,
            () =>
            {
                var builder = context.Builder;
                builder.LoadBFromA();
                builder.LoadA(Rt.WordScratchHigh);
                builder.LoadCFromA();
                EmitCameraMapFlagsAtSourceColumnInBAndRowInC(context, config.MapWidth);
            },
            outsideScene);

    // A = the flags of the tile at a camera pixel's column, which `emitFlagsAtSourceColumnInA` reads from the source
    // column in A; over a bounded scene, jumps to `outsideScene` (or returns 0 when omitted) for a column outside it.
    private void EmitCameraColumnFlags(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        Action emitFlagsAtSourceColumnInA,
        string? outsideScene = null)
    {
        if (columnWrap == SdkAabbColumnWrap.CountedRound)
        {
            EmitCameraPixelToSourceColumn(context, activeCamera, screenPixelX, screenPixelXOffset, columnWrap, config, outsideScene: null);
            emitFlagsAtSourceColumnInA();
            return;
        }

        if (outsideScene is not null)
        {
            EmitCameraPixelToSourceColumn(context, activeCamera, screenPixelX, screenPixelXOffset, columnWrap, config, outsideScene);
            emitFlagsAtSourceColumnInA();
            return;
        }

        var builder = context.Builder;
        var outside = builder.CreateLabel("camera_probe_outside_scene");
        var end = builder.CreateLabel("camera_probe_flags_end");
        EmitCameraPixelToSourceColumn(context, activeCamera, screenPixelX, screenPixelXOffset, columnWrap, config, outside);
        emitFlagsAtSourceColumnInA();
        builder.JumpAbsolute(end);
        builder.Label(outside);
        builder.XorA();
        builder.Label(end);
    }

    // A = the source column of a camera pixel: the camera's left column plus the pixel's tile offset. Over a bounded
    // scene, a column outside it jumps to `outsideScene` instead. A byte screen X (or a word screen X whose runtime
    // high byte is 0 and +offset does not carry) takes the measured inline byte shortcut; every other word screen X
    // calls camera_word_pixel_column, which shares the same EmitAddCameraLeftColumnWord step.
    private void EmitCameraPixelToSourceColumn(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene)
    {
        if (!screenPixelX.IsWord(context.Expressions.IsWordStorage))
        {
            EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideScene);
            return;
        }

        if (screenPixelX.ConstantValue is { } constant)
        {
            if (constant >= 0 && constant + screenPixelXOffset <= byte.MaxValue)
            {
                EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideScene);
            }
            else
            {
                EmitCallCameraWordPixelColumn(context, screenPixelX, screenPixelXOffset, columnWrap, outsideScene);
            }

            return;
        }

        var builder = context.Builder;
        var wordLabel = builder.CreateLabel("camera_pixel_word");
        var endLabel = builder.CreateLabel("camera_pixel_column_known");
        context.Expressions.EmitWordExpressionToA(screenPixelX, highByte: true);
        builder.OrAFromA();
        builder.JumpRelative(0x20, wordLabel); // JR NZ: below 0 or past 255
        EmitCameraBytePixelToSourceColumn(context, activeCamera, screenPixelX.LowByte, screenPixelXOffset, columnWrap, config, outsideScene, wordLabel);
        builder.JumpRelative(0x18, endLabel); // JR
        builder.Label(wordLabel);
        EmitCallCameraWordPixelColumn(context, screenPixelX, screenPixelXOffset, columnWrap, outsideScene);
        builder.Label(endLabel);
    }

    // A = the source column of a camera pixel at a word screen X, through camera_word_pixel_column.
    private void EmitCallCameraWordPixelColumn(
        GameBoyLoweringContext context,
        SdkWordExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        string? outsideScene)
    {
        var builder = context.Builder;
        context.Expressions.EmitWordExpressionToHl(screenPixelX, 0);
        builder.LoadDe(checked((ushort)screenPixelXOffset));
        if (!UsesCameraWordColumnRoutine)
        {
            throw new InternalCompilerError("Game Boy camera: a camera box at a word screen X in a program that emits no camera_word_pixel_column.");
        }

        builder.JumpAbsolute(0xCD, CameraWordColumnLabel); // CALL
        if (columnWrap != SdkAabbColumnWrap.CountedRound)
        {
            builder.JumpAbsolute(0xDA, outsideScene ?? throw new InternalCompilerError("A camera box over a scene the screen shows once needs the label of a pixel outside it.")); // JP C
        }
    }

    /// <summary>
    /// camera_word_pixel_column, of the program's one camera (SetupCamera), for a camera box at a word screen X (#4030):
    /// A = the source column of HL, a signed screen pixel, plus the probe offset in DE and the camera's fine X, shifted right arithmetically to its
    /// tile offset and added to the camera's left column through the shared <see cref="EmitAddCameraLeftColumnWord"/> step.
    /// Carry is set for a column outside a bounded scene, clear otherwise. Keeps BC.
    /// </summary>
    internal void EmitCameraWordColumnRoutine(GameBoyLoweringContext context, Portable2DGameBoyCamera activeCamera)
    {
        if (!UsesCameraWordColumnRoutine)
        {
            return;
        }

        var cam = ram.Camera.Required();
        var builder = context.Builder;
        var columnWrap = CameraColumnWrap;
        builder.Label(CameraWordColumnLabel);
        builder.LoadA(cam.FineX);
        builder.Emit(0x83); // ADD A,E: a sprite's last pixel plus fine X can exceed 255.
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.AdcAImmediate(0);
        builder.LoadDFromA();
        Portable2DZ80FamilyLowering.EmitCameraColumn(builder);

        builder.Emit(0x54); // LD D,H
        builder.Emit(0x5D); // LD E,L
        var outside = columnWrap != SdkAabbColumnWrap.CountedRound ? builder.CreateLabel("camera_word_pixel_outside") : null;
        EmitAddCameraLeftColumnWord(builder, activeCamera, columnWrap, activeCamera.SetupCameraRuntimeConfig, outside, signedOffset: true);
        builder.OrAFromA(); // carry clear
        builder.Emit(0xC9); // RET
        if (outside is not null)
        {
            builder.Label(outside);
            builder.Emit(0x37); // SCF
            builder.Emit(0xC9); // RET
        }
    }

    // The inline byte shortcut; falls through to the shared EmitAddCameraLeftColumnWord when the column does not fit a byte.
    private void EmitCameraBytePixelToSourceColumn(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkByteExpression screenPixelX,
        int screenPixelXOffset,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene,
        string? carriedLabel = null)
    {
        var cam = ram.Camera.Required();
        var builder = context.Builder;
        int? constantPixel = TrySdkConst(screenPixelX, out var constantScreenX) ? constantScreenX + screenPixelXOffset : null;
        if (constantPixel is { } pixel)
        {
            builder.LoadA(cam.FineX);
            if (pixel != 0)
            {
                builder.AddAImmediate(pixel);
            }
        }
        else
        {
            context.Expressions.EmitByteExpressionToA(screenPixelX);
            if (screenPixelXOffset != 0)
            {
                builder.AddAImmediate(screenPixelXOffset);
                if (carriedLabel is not null)
                {
                    builder.JumpRelative(0x38, carriedLabel); // JR C: past 255
                }
            }

            builder.LoadBFromA();
            builder.LoadA(cam.FineX);
            builder.AddAFromB();
        }

        if (SdkCameraBoxColumn.PixelFitsAByte(constantPixel))
        {
            builder.ShiftRightLogicalA();
        }
        else
        {
            builder.Emit(0x1F); // RRA
        }

        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        EmitAddCameraLeftColumn(context, activeCamera, columnWrap, config, outsideScene);
    }

    // Inline 8-bit shortcut for byte-bounded columns; falls straight into the shared EmitAddCameraLeftColumnWord otherwise.
    private void EmitAddCameraLeftColumn(
        GameBoyLoweringContext context,
        Portable2DGameBoyCamera activeCamera,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene)
    {
        var cam = ram.Camera.Required();
        var builder = context.Builder;
        var mapWidth = config.MapWidth;
        if (columnWrap == SdkAabbColumnWrap.CountedRound && SdkCameraBoxColumn.FitsAByte(activeCamera.SetupCameraColumnBounds))
        {
            var wrapLabel = builder.CreateLabel("camera_pixel_column_wrap");
            var endLabel = builder.CreateLabel("camera_pixel_column_end");
            builder.LoadBFromA();
            builder.LoadA(cam.ScreenLeftColumn);
            builder.AddAFromB();
            builder.Label(wrapLabel);
            builder.CompareImmediate(mapWidth);
            builder.JumpAbsolute(0xDA, endLabel); // JP C,endLabel
            builder.SubtractAImmediate(mapWidth);
            builder.JumpAbsolute(wrapLabel);
            builder.Label(endLabel);
            return;
        }

        // Fast 8-bit path when every horizontal placement keeps the camera within [0, width - screen] over a single
        // non-repeating scene whose width fits a byte (e.g. Camera.Follow in frost-arena): ScreenLeftColumnHigh is
        // always 0 and ScreenLeftColumn <= singleWidth - 20.
        if (columnWrap == SdkAabbColumnWrap.Bounded
            && activeCamera.ShownOnceSingleWidth is <= byte.MaxValue and var singleWidth
            && activeCamera.Streaming.StaysWithinScene(ScrollAxes.Horizontal))
        {
            var outside = outsideScene ?? throw new InternalCompilerError("A camera box over a scene the screen shows once needs the label of a pixel outside it.");
            builder.LoadBFromA();
            builder.LoadA(cam.ScreenLeftColumn);
            builder.AddAFromB();
            if (singleWidth > 212)
            {
                builder.JumpAbsolute(0xDA, outside); // JP C: sum >= 256 > singleWidth
            }

            builder.CompareImmediate(singleWidth);
            builder.JumpAbsolute(0xD2, outside); // JP NC: sum >= singleWidth
            return;
        }

        builder.LoadEFromA();
        builder.Emit(0x16, 0x00); // LD D,0
        EmitAddCameraLeftColumnWord(builder, activeCamera, columnWrap, config, outsideScene, signedOffset: false);
    }

    // The single Game Boy column step: A = the camera's left column plus the tile offset in DE, as a word in HL,
    // governed by SdkAabbColumnWrap (CountedRound / Bounded / PerActiveScene).
    private void EmitAddCameraLeftColumnWord(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyCamera activeCamera,
        SdkAabbColumnWrap columnWrap,
        Portable2DGameBoyCamera.GameBoyCameraConfig config,
        string? outsideScene,
        bool signedOffset)
    {
        var cam = ram.Camera.Required();
        var mapWidth = config.MapWidth;
        activeCamera.EmitLoadColumnToHl(cam.ScreenLeftColumn, activeCamera.SetupUsesColumnWord ? ram.ExtendedCameraStreaming.Required().ScreenLeftColumnHigh : null);
        builder.AddHlDe();
        if (activeCamera.CameraWalksActiveWorld)
        {
            activeCamera.EmitCallActiveWorldColumn();
        }
        else if (columnWrap == SdkAabbColumnWrap.CountedRound)
        {
            if (signedOffset)
            {
                // Up a width at a time while the column is below 0.
                var addLabel = builder.CreateLabel("camera_pixel_column_add");
                var notBelowLabel = builder.CreateLabel("camera_pixel_column_not_below");
                builder.LoadDe(checked((ushort)mapWidth));
                builder.Label(addLabel);
                builder.Emit(0xCB, 0x7C); // BIT 7,H
                builder.JumpRelative(0x28, notBelowLabel); // JR Z: not below 0
                builder.AddHlDe();
                builder.JumpRelative(0x18, addLabel); // JR
                builder.Label(notBelowLabel);
            }

            // Down a width at a time while the column is not below it.
            var subtractLabel = builder.CreateLabel("camera_pixel_column_subtract");
            var belowLabel = builder.CreateLabel("camera_pixel_column_end");
            builder.Label(subtractLabel);
            builder.LoadAFromL();
            builder.SubtractAImmediate((byte)mapWidth);
            builder.LoadEFromA();
            builder.LoadAFromH();
            builder.Emit(0xDE, (byte)(mapWidth >> 8)); // SBC A,n
            builder.JumpRelative(0x38, belowLabel); // JR C: the column is below the width
            builder.LoadHFromA();
            builder.Emit(0x6B); // LD L,E
            builder.JumpRelative(0x18, subtractLabel); // JR
            builder.Label(belowLabel);
        }

        if (columnWrap != SdkAabbColumnWrap.CountedRound)
        {
            activeCamera.EmitJumpIfHlOutsideShownOnce(
                outsideScene ?? throw new InternalCompilerError("A camera box over a scene the screen shows once needs the label of a pixel outside it."));
        }

        if (config.Plan.WideColumnCursor)
        {
            builder.LoadAFromH();
            builder.StoreA(ram.ScreenTileFlagsColumnHigh);
        }

        builder.LoadAFromL();
    }

    private SdkAabbQueryPlan AabbQueryPlan(SdkCollisionOperation operation) =>
        SdkAabbQueryPlan.Create(operation, queryTarget, flagMaps);

    // A hit answers a byte in A; a world hit top answers a word in HL.
    private static void EmitAabbNoHit(IZ80FamilyCodeBuilder builder, SdkAabbQuery query)
    {
        if (query.Answer == SdkAabbAnswer.WorldTop)
        {
            builder.LoadHl((ushort)query.NoHit);
            return;
        }

        builder.LoadAImmediate(query.NoHit);
    }

    private static bool TrySdkConst(SdkByteExpression expression, out int value)
    {
        if (expression is SdkByteExpression.Constant constant)
        {
            value = constant.Value;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TrySdkConst(SdkWordExpression expression, out int value)
    {
        if (expression is SdkWordExpression.Constant constant)
        {
            value = constant.Value;
            return true;
        }

        value = 0;
        return false;
    }
}
