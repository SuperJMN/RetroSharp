namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The hardware sprites a target takes on every frame before the program's draws, and what takes them, as the frame
/// budget's error names it: the HUD a Master System draws with sprites under a camera that scrolls the map (#3241).
/// </summary>
public sealed record Sdk2DReservedSprites(int Count, string Holder)
{
    /// <summary>No sprite taken before the draws.</summary>
    public static Sdk2DReservedSprites None { get; } = new(0, string.Empty);

    /// <summary>The clause a sprite budget's error adds after the target's sprites: what takes how many, or nothing.</summary>
    public string Taken => Count == 0 ? string.Empty : $", of which {Holder} takes {Count}";
}

public static class Portable2DChecks
{
    // A program with no scene can still read the camera coordinates and the (empty) change list.
    // Check calls as the walk reaches them, before splitting them into separate operation streams.
    internal static void RequireScene(ResolvedTargetIntrinsicCall call)
    {
        if (SdkCameraOperations.TryClassify(call.Descriptor, out var camera)
            && camera is not (SdkCameraOperationKind.ReadX or SdkCameraOperationKind.ReadY))
        {
            var sources = camera is SdkCameraOperationKind.VerticalScrollMax or SdkCameraOperationKind.FollowVerticalLimit
                ? SdkTileAnimationPlan.LoadedWorld
                : $"{SdkTileAnimationPlan.LoadedWorld} or {SdkWorldStrip.Declaration}";
            throw Target(call.Location, $"The camera needs a scene. Load one with {sources}.");
        }

        if (SdkCollisionOperations.TryClassify(call.Descriptor, out _))
        {
            throw Target(call.Location, $"This query reads tiles of a scene, and the program shows none. Load a Tiled map with {SdkTileAnimationPlan.LoadedWorld}.");
        }
    }

    // Tile changes bind their tile names and kinds during setup, even past a return.
    // Check them there, before the target tries to look up a name in a missing map.
    internal static void RequireScene(SdkTileChangeProgram changes, bool showsScene)
    {
        if (showsScene) return;
        foreach (var operation in changes.InCallOrder())
        {
            if (operation is not (SdkCollectWorldTilesCall or SdkSetWorldTileCall)) continue;
            var name = operation is SdkCollectWorldTilesCall ? "Scene.Collect" : WorldTileChanges.Call;
            throw Target(operation.Span, $"{name} changes the tiles of a scene, and the program shows none; load one from a Tiled map.");
        }
    }

    /// <summary>
    /// Checks every operation of a collected program against the target's capabilities: the main stream's and each
    /// shared body's, and the camera, collision and tile-change programs' calls, each once.
    /// </summary>
    internal static void ValidateProgram(Target2DCapabilities capabilities, Sdk2DProgram program, SdkCameraStreamingFeatures? camera)
    {
        foreach (var operation in program.EachOnce())
        {
            Validate(capabilities, operation);
        }

        foreach (var cameraOperation in program.CameraProgram.EachOnce())
        {
            Validate(capabilities, cameraOperation, camera);
        }

        foreach (var collisionOperation in program.CollisionProgram.EachOnce())
        {
            Validate(capabilities, collisionOperation);
        }

        foreach (var tileChangeOperation in program.TileChangeProgram.EachOnce())
        {
            Validate(capabilities, tileChangeOperation);
        }
    }

    public static void ValidateFrameBudget(Target2DCapabilities capabilities, Sdk2DFrameBudget budget, Sdk2DReservedSprites? reserved = null)
    {
        reserved ??= Sdk2DReservedSprites.None;
        if (budget.HardwareSprites > capabilities.SpriteCount - reserved.Count)
        {
            throw Target(budget.Span,
                $"Target '{capabilities.Name}' supports {capabilities.SpriteCount} hardware sprites per frame{reserved.Taken}, but {budget.HardwareSprites} are required for drawing logical sprites in one frame.");
        }

        RequireSpriteSizeModes(budget, capabilities);

        if (budget.WidestSingleDraw is { } singleDraw && singleDraw.Sprites > capabilities.MaxSpritesPerScanline)
        {
            var subject = singleDraw.Actor is { } actor
                ? $"actor '{actor}' sprite '{singleDraw.SpriteId}'"
                : $"sprite '{singleDraw.SpriteId}'";
            throw Target(singleDraw.Span,
                $"Target '{capabilities.Name}' supports {capabilities.MaxSpritesPerScanline} hardware sprites per scanline, but {subject} uses {singleDraw.Sprites} hardware sprites on its busiest scanline. Make the sprite narrower or split it across rows.");
        }

        var maxScanline = budget.HardwareSpritesByScanline
            .OrderBy(pair => pair.Key)
            .FirstOrDefault(pair => pair.Value > capabilities.MaxSpritesPerScanline);
        if (maxScanline.Value > capabilities.MaxSpritesPerScanline)
        {
            throw Target(budget.ScanlineSpan(maxScanline.Key),
                $"Target '{capabilities.Name}' supports {capabilities.MaxSpritesPerScanline} hardware sprites per scanline, but {maxScanline.Value} are required on scanline {maxScanline.Key} for drawing logical sprites in one frame.");
        }
    }

    private static void RequireSpriteSizeModes(Sdk2DFrameBudget budget, Target2DCapabilities capabilities)
    {
        foreach (var mode in Sdk2DFrameBudget.SizeModeList(budget.SpriteSizeModes))
        {
            if (capabilities.SupportsSpriteSize(mode))
            {
                continue;
            }

            throw Target(budget.SizeModeSpan(mode), $"Target '{capabilities.Name}' does not support {FormatSpriteSizeMode(mode)} sprite size mode.");
        }
    }

    private static CompilerDiagnosticException Target(SourceSpan span, string message) =>
        Diagnostics.Error(span, DiagnosticCodes.SdkOperationTarget, message);

    private static CompilerDiagnosticException Value(SourceSpan span, string message) =>
        Diagnostics.Error(span, DiagnosticCodes.SdkArgumentOutOfRange, message);

    private static string FormatSpriteSizeMode(SpriteSizeMode mode)
    {
        return mode switch
        {
            SpriteSizeMode.Sprite8x8 => "8x8",
            SpriteSizeMode.Sprite8x16 => "8x16",
            SpriteSizeMode.Sprite16x16 => "16x16",
            _ => mode.ToString(),
        };
    }

    public static void Validate(Target2DCapabilities capabilities, SdkCollisionOperation operation)
    {
        var span = operation.Span;
        switch (operation)
        {
            case SdkWorldTileFlagsCall flags:
                ValidateByteExpression(span, flags.WorldX, "scene tile flags X");
                ValidateByteExpression(span, flags.WorldY, "scene tile flags Y");
                return;
            case SdkWorldTileKindScanCall touch:
                ValidateWordExpression(span, touch.Left, "scene tile kind X", allowNegative: true);
                ValidateWordExpression(span, touch.Top, "scene tile kind Y", allowNegative: true);
                ValidateByteExpression(span, touch.Columns, "scene tile kind columns");
                ValidateByteExpression(span, touch.Rows, "scene tile kind rows");
                return;
            case SdkWorldAabbCall { Run: { } run } row:
                ValidateWordExpression(span, row.WorldX, "map run X", allowNegative: true);
                ValidateWordExpression(span, row.WorldY, "map run Y", allowNegative: true);
                ValidateByteExpression(span, run.Last, "last pixel offset");
                ValidateByteExpression(span, run.Mask, "map run flags");
                return;
            case SdkWorldAabbCall worldAabb:
                ValidateWorldAabb(span, worldAabb.WorldX, worldAabb.WorldY, worldAabb.Width, worldAabb.Height, worldAabb.Flags);
                return;
            case SdkCameraAabbCall cameraAabb:
                ValidateCameraAabbGeometry(span, capabilities, cameraAabb.ScreenX, cameraAabb.Width, cameraAabb.Height, cameraAabb.WorldY, cameraAabb.Flags);
                return;
            default:
                throw new InternalCompilerError($"Unsupported SDK collision operation '{operation.GetType().Name}'.");
        }
    }

    public static void Validate(Target2DCapabilities capabilities, SdkTileChangeOperation operation)
    {
        var span = operation.Span;
        switch (operation)
        {
            case SdkCollectWorldTilesCall collect:
                ValidateWordExpression(span, collect.WorldX, "collected tile X", allowNegative: true);
                ValidateWordExpression(span, collect.WorldY, "collected tile Y", allowNegative: true);
                return;
            case SdkSetWorldTileCall setTile:
                ValidateWordExpression(span, setTile.WorldX, "changed tile X", allowNegative: true);
                ValidateWordExpression(span, setTile.WorldY, "changed tile Y", allowNegative: true);
                if (setTile.RuntimeTile is { } number)
                {
                    ValidateWordExpression(span, number, "changed tile number");
                }

                return;
            case SdkReadChangeListCall list:
                if (list.Index is { } index)
                    ValidateByteExpression(span, index, "tile change index");
                return;
            case SdkReadWorldTileChangeCall readChange:
                ValidateWordExpression(span, readChange.WorldX, "changed tile X", allowNegative: true);
                ValidateWordExpression(span, readChange.WorldY, "changed tile Y", allowNegative: true);
                return;
            default:
                throw new InternalCompilerError($"Unsupported SDK tile-change operation '{operation.GetType().Name}'.");
        }
    }

    public static void Validate(Target2DCapabilities capabilities, SdkCameraOperation operation, SdkCameraStreamingFeatures? features = null)
    {
        switch (operation)
        {
            case SdkCameraInitCall:
                return;
            case SdkCameraSetPositionCall camera:
                var span = camera.Span;
                ValidateWordExpression(span, camera.X, "camera X", allowNegative: true);
                ValidateWordExpression(span, camera.Y, "camera Y", allowNegative: true);
                // A bounded follow cannot move on an axis the scene fits on.
                var moves = features == null ? camera.Moves : camera.MovesFrom(features.StartsOffOrigin) & (~camera.Within | features.MovingAxes);
                RequireAxes(span, capabilities, moves);
                RequireFineScroll(span, capabilities, moves);
                RequireCameraMovementBudget(span, capabilities, moves);
                return;
            case SdkCameraApplyCall apply:
                RequireAxes(apply.Span, capabilities, apply.Axes);
                return;
            default:
                throw new InternalCompilerError($"Unsupported SDK camera operation '{operation.GetType().Name}'.");
        }
    }

    public static void ValidateStreamMapColumn(Target2DCapabilities capabilities, int height, SourceSpan span = default)
    {
        RequireRuntimeBackgroundStreamingAxis(span, capabilities, ScrollAxes.Horizontal);
        RequireBackgroundTileWriteBudget(span, capabilities, height, "streaming a visible map column");
    }

    public static void ValidateStreamMapRow(Target2DCapabilities capabilities, int width, SourceSpan span = default)
    {
        RequireRuntimeBackgroundStreamingAxis(span, capabilities, ScrollAxes.Vertical);
        RequireBackgroundTileWriteBudget(span, capabilities, width, "streaming a visible map row");
    }

    public static void Validate(Target2DCapabilities capabilities, SpriteDraw draw)
    {
        var span = draw.Span;
        ValidateWordExpression(span, draw.X, "sprite X", allowNegative: true);
        ValidateWordExpression(span, draw.Y, "sprite Y", allowNegative: true);
        ValidateByteExpression(span, draw.Frame, "sprite frame");
        // A flip that is the constant false asks for nothing, so only a possible flip needs the
        // target to support it.
        if (draw.FlipX is not null)
        {
            ValidateByteExpression(span, draw.FlipX, "sprite FlipX");
            if (MayFlip(draw.FlipX))
            {
                TargetCapabilityChecks.RequireSpriteTransform(span, capabilities, SpriteTransform.FlipX);
            }
        }

        if (draw.FlipY is not null)
        {
            ValidateByteExpression(span, draw.FlipY, "sprite FlipY");
            if (MayFlip(draw.FlipY))
            {
                TargetCapabilityChecks.RequireSpriteTransform(span, capabilities, SpriteTransform.FlipY);
            }
        }

        if (draw.PaletteSlot < 0 || draw.PaletteSlot >= capabilities.SpritePaletteSlots)
        {
            throw Target(span,
                $"Target '{capabilities.Name}' supports sprite palette slots 0..{capabilities.SpritePaletteSlots - 1}, but slot {draw.PaletteSlot} was requested. Choose a supported slot or omit the palette argument.");
        }

        TargetCapabilityChecks.RequireSpriteTransform(span, capabilities, draw.StaticTransform);
    }

    private static bool MayFlip(SdkByteExpression flip) => flip is not SdkByteExpression.Constant { Value: 0 };

    private static void ValidateWorldAabb(SourceSpan span, SdkWordExpression x, SdkWordExpression y,
        SdkAabbExtent width, int height, WorldTileFlags flags)
    {
        ValidateWordExpression(span, x, "scene AABB X", allowNegative: true);
        ValidateWordExpression(span, y, "scene AABB Y", allowNegative: true);
        if (width is not SdkAabbExtent.Constant { Value: >= 0 and <= 255 } && width is not SdkAabbExtent.SpriteWidth { SpriteId.Length: > 0 })
            throw Value(span, "scene AABB width must be 0..255 or the width of a declared sprite.");
        if (height is < 0 or > 255)
            throw Value(span, "scene AABB height must be 0..255.");
        ValidateCollisionFlags(span, flags, "scene AABB flags");
    }

    private static void ValidateCameraAabbGeometry(
        SourceSpan span,
        Target2DCapabilities capabilities,
        SdkWordExpression screenX,
        SdkAabbExtent width,
        int height,
        SdkWordExpression worldY,
        WorldTileFlags flags)
    {
        ValidateWordExpression(span, screenX, "camera AABB screen X", allowNegative: true);
        ValidateAabbWidth(span, capabilities, screenX.ConstantValue, width);

        if (height < 0 || height > 255)
        {
            throw Value(span, $"camera AABB height must be between 0 and 255 for target '{capabilities.Name}'.");
        }

        ValidateWordExpression(span, worldY, "camera AABB world Y");
        ValidateCollisionFlags(span, flags, "camera AABB flags");
    }

    // A box at a constant screen X, `constantScreenX`, ends within the visible width, and a camera box's may start left
    // of it; one at a screen X the program computes may lie anywhere.
    private static void ValidateAabbWidth(SourceSpan span, Target2DCapabilities capabilities, int? constantScreenX, SdkAabbExtent width)
    {
        switch (width)
        {
            case SdkAabbExtent.Constant constant when constant.Value < 0 || constant.Value > capabilities.ScreenPixels.Width:
                throw Value(span, $"camera AABB width must be between 0 and {capabilities.ScreenPixels.Width} for target '{capabilities.Name}'.");
            case SdkAabbExtent.Constant constant:
                if (constantScreenX is { } screenX)
                {
                    if (screenX >= capabilities.ScreenPixels.Width)
                    {
                        throw Value(span, $"camera AABB screen X must be below {capabilities.ScreenPixels.Width} for target '{capabilities.Name}'.");
                    }

                    if (screenX + constant.Value > capabilities.ScreenPixels.Width)
                    {
                        throw Value(span, $"camera AABB screen span must fit within target '{capabilities.Name}' visible width {capabilities.ScreenPixels.Width}.");
                    }
                }

                return;
            case SdkAabbExtent.SpriteWidth { SpriteId.Length: > 0 }:
                return;
            case SdkAabbExtent.SpriteWidth:
                throw new InternalCompilerError("camera AABB sprite width asset id must not be empty.");
            default:
                throw new InternalCompilerError($"camera AABB width uses unsupported SDK extent '{width.GetType().Name}'.");
        }
    }

    private static void ValidateCollisionFlags(SourceSpan span, WorldTileFlags flags, string context)
    {
        const WorldTileFlags allowed = WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform;
        if ((flags & ~allowed) != 0)
        {
            throw Value(span, $"{context} contains unsupported collision flags '{flags}'.");
        }
    }

    private static void ValidateByteExpression(SourceSpan span, SdkByteExpression expression, string context)
    {
        switch (expression)
        {
            case SdkByteExpression.Constant { Value: < 0 or > 255 } constant:
                throw Value(span, $"{context} constant must be between 0 and 255, got {constant.Value}.");
            case SdkByteExpression.Constant:
                return;
            case SdkByteExpression.Variable variable:
                ValidateStorageLocation(span, variable.Location, context);
                return;
            default:
                throw new InternalCompilerError($"{context} uses unsupported SDK byte expression '{expression.GetType().Name}'.");
        }
    }

    private static void ValidateWordExpression(SourceSpan span, SdkWordExpression expression, string context, bool allowNegative = false)
    {
        switch (expression)
        {
            case SdkWordExpression.Constant constant when constant.Value > short.MaxValue || constant.Value < (allowNegative ? short.MinValue : 0):
                throw Value(span, $"{context} constant must be between {(allowNegative ? short.MinValue : 0)} and {short.MaxValue}, got {constant.Value}.");
            case SdkWordExpression.Constant:
                return;
            case SdkWordExpression.Variable variable:
                ValidateStorageLocation(span, variable.Location, context);
                return;
            default:
                throw new InternalCompilerError($"{context} uses unsupported SDK word expression '{expression.GetType().Name}'.");
        }
    }

    private static void ValidateStorageLocation(SourceSpan span, SdkStorageLocation location, string context)
    {
        switch (location)
        {
            case SdkStorageLocation.Local { Name.Length: > 0 }:
                return;
            case SdkStorageLocation.Local:
                throw new InternalCompilerError($"{context} local storage name must not be empty.");
            case SdkStorageLocation.Field field:
                ValidateStorageLocation(span, field.Target, context);
                if (field.FieldName.Length == 0)
                {
                    throw new InternalCompilerError($"{context} field name must not be empty.");
                }

                return;
            case SdkStorageLocation.IndexedElement { BaseName.Length: > 0, Index: >= 0 and <= 255 }:
                return;
            case SdkStorageLocation.IndexedElement { BaseName.Length: 0 }:
                throw new InternalCompilerError($"{context} indexed storage base name must not be empty.");
            case SdkStorageLocation.IndexedElement indexed:
                throw Value(span, $"{context} indexed storage index must be between 0 and 255, got {indexed.Index}.");
            case SdkStorageLocation.RuntimeIndexedField { BaseName.Length: 0 }:
                throw new InternalCompilerError($"{context} runtime indexed field base name must not be empty.");
            case SdkStorageLocation.RuntimeIndexedField { FieldName.Length: 0 }:
                throw new InternalCompilerError($"{context} runtime indexed field name must not be empty.");
            case SdkStorageLocation.RuntimeIndexedField runtimeIndexed:
                ValidateByteExpression(span, runtimeIndexed.Index, context);
                return;
            default:
                throw new InternalCompilerError($"{context} uses unsupported SDK storage location '{location.GetType().Name}'.");
        }
    }

    private static void RequireAxes(SourceSpan span, Target2DCapabilities capabilities, ScrollAxes axes)
    {
        if (axes.HasFlag(ScrollAxes.Horizontal))
        {
            TargetCapabilityChecks.RequireScrollAxis(span, capabilities, ScrollAxes.Horizontal);
        }

        if (axes.HasFlag(ScrollAxes.Vertical))
        {
            RequireVerticalCameraAxis(span, capabilities);
        }
    }

    private static void RequireVerticalCameraAxis(SourceSpan span, Target2DCapabilities capabilities)
    {
        if (capabilities.SupportsScrollAxis(ScrollAxes.Vertical))
        {
            return;
        }

        TargetCapabilityChecks.RequireScrollAxis(span, capabilities, ScrollAxes.Vertical);
    }

    private static void RequireFineScroll(SourceSpan span, Target2DCapabilities capabilities, ScrollAxes axes)
    {
        if (axes.HasFlag(ScrollAxes.Horizontal) && !capabilities.SupportsFineScrollX)
        {
            throw Target(span, $"Target '{capabilities.Name}' does not support horizontal fine scrolling.");
        }

        if (axes.HasFlag(ScrollAxes.Vertical) && !capabilities.SupportsFineScrollY)
        {
            throw Target(span, $"Target '{capabilities.Name}' does not support vertical fine scrolling.");
        }
    }

    private static void RequireCameraMovementBudget(SourceSpan span, Target2DCapabilities capabilities, ScrollAxes axes)
    {
        // A target that prices its scroll commits in cycles bounds them itself (the NES), and one that writes no
        // background tile at run time has none to count; the others fit the column and row a move uncovers into the
        // per-frame budget, together or one a frame as the target writes them.
        if (capabilities.ScrollEdgeWrites == ScrollEdgeWrites.PricedInCycles || capabilities.MaxBackgroundTileWritesPerFrame == 0)
        {
            return;
        }

        var columnWrites = axes.HasFlag(ScrollAxes.Horizontal)
            ? (capabilities.SupportsFineScrollY ? capabilities.ScreenTiles.Height + 1 : capabilities.ScreenTiles.Height)
            : 0;
        var rowWrites = axes.HasFlag(ScrollAxes.Vertical)
            ? (capabilities.SupportsFineScrollX ? capabilities.ScreenTiles.Width + 1 : capabilities.ScreenTiles.Width)
            : 0;
        var requiredWrites = RequiredCameraMovementWrites(capabilities, axes, columnWrites, rowWrites);
        if (requiredWrites == 0)
        {
            return;
        }

        RequireBackgroundTileWriteBudget(span,
            capabilities,
            requiredWrites,
            CameraMovementDescription(axes, columnWrites, rowWrites, capabilities.ScrollEdgeWrites == ScrollEdgeWrites.Alternating));
    }

    private static void RequireRuntimeBackgroundStreamingAxis(SourceSpan span, Target2DCapabilities capabilities, ScrollAxes axis)
    {
        if (capabilities.SupportsRuntimeBackgroundStreamingAxis(axis))
        {
            return;
        }

        var axisName = axis == ScrollAxes.Horizontal ? "horizontal" : "vertical";
        throw Target(span,
            $"Target '{capabilities.Name}' does not support runtime {axisName} background streaming.");
    }

    private static string CameraMovementDescription(ScrollAxes axes, int columnWrites, int rowWrites, bool staggered)
    {
        if (axes.HasFlag(ScrollAxes.Horizontal) && axes.HasFlag(ScrollAxes.Vertical))
        {
            if (staggered)
            {
                return $"moving the camera diagonally with staggered streaming (max of {columnWrites} column tiles and {rowWrites} row tiles)";
            }

            return $"moving the camera diagonally ({columnWrites} column tiles + {rowWrites} row tiles)";
        }

        if (axes.HasFlag(ScrollAxes.Horizontal))
        {
            return $"moving the camera horizontally ({columnWrites} column tiles)";
        }

        return $"moving the camera vertically ({rowWrites} row tiles)";
    }

    private static int RequiredCameraMovementWrites(
        Target2DCapabilities capabilities,
        ScrollAxes axes,
        int columnWrites,
        int rowWrites)
    {
        if (axes.HasFlag(ScrollAxes.Horizontal)
            && axes.HasFlag(ScrollAxes.Vertical)
            && capabilities.ScrollEdgeWrites == ScrollEdgeWrites.Alternating)
        {
            return Math.Max(columnWrites, rowWrites);
        }

        return columnWrites + rowWrites;
    }

    private static void RequireBackgroundTileWriteBudget(SourceSpan span, Target2DCapabilities capabilities, int requiredWrites, string operationDescription)
    {
        if (capabilities.MaxBackgroundTileWritesPerFrame >= requiredWrites)
        {
            return;
        }

        throw Target(span,
            $"Target '{capabilities.Name}' supports {capabilities.MaxBackgroundTileWritesPerFrame} background tile writes per frame, but {requiredWrites} are required for {operationDescription}.");
    }
}
