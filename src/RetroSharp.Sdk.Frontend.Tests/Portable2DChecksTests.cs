namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class Portable2DChecksTests
{
    [Fact]
    public void World_camera_collision_queries_keep_complete_word_y_operands()
    {
        var worldY = new SdkWordExpression.Constant(304);

        var tiles = new SdkCameraAabbCall(
            WorldId: "level1",
            ScreenX: 72,
            WorldY: worldY,
            Width: 16,
            Height: 12,
            Flags: WorldTileFlags.Solid,
            HitTop: false);
        var hitTop = new SdkCameraAabbCall(
            WorldId: "level1",
            ScreenX: 72,
            WorldY: worldY,
            Width: 16,
            Height: 12,
            Flags: WorldTileFlags.Solid,
            HitTop: true);

        Assert.Equal(worldY, tiles.WorldY);
        Assert.Equal(worldY, hitTop.WorldY);
        Portable2DChecks.Validate(FullCapabilities(), tiles);
        Portable2DChecks.Validate(FullCapabilities(), hitTop);
    }

    [Fact]
    public void Operation_records_keep_semantic_sdk_data()
    {
        SpriteDraw[] operations =
        [
            new SpriteDraw(
                SpriteId: "player",
                X: new SdkWordExpression.Constant(72),
                Y: WordField("player", "y"),
                Frame: Field("player", "frame"),
                FlipX: Field("player", "flipX"),
                PaletteSlot: 1,
                StaticTransform: SpriteTransform.None),
        ];

        SdkCollisionOperation[] collisions =
        [
            new SdkWorldTileFlagsCall(WorldId: "level1", WorldX: 16, WorldY: 24),
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: 72,
                WorldY: WordField("player", "footY"),
                Width: 16,
                Height: 8,
                Flags: WorldTileFlags.Solid,
                HitTop: false),
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: 72,
                WorldY: WordField("player", "footY"),
                Width: 16,
                Height: 40,
                Flags: WorldTileFlags.Solid,
                HitTop: true),
        ];

        var sprite = Assert.IsType<SpriteDraw>(operations[0]);
        Assert.Equal("player", sprite.SpriteId);
        Assert.Equal(new SdkWordExpression.Constant(72), sprite.X);
        Assert.Equal(WordField("player", "y"), sprite.Y);
        Assert.Equal(Field("player", "frame"), sprite.Frame);
        Assert.Equal(Field("player", "flipX"), sprite.FlipX);
        Assert.Equal(SpriteTransform.None, sprite.StaticTransform);
        Assert.IsType<SdkWorldTileFlagsCall>(collisions[0]);
        var cameraAabb = Assert.IsType<SdkCameraAabbCall>(collisions[1]);
        Assert.False(cameraAabb.HitTop);
        Assert.Equal(new SdkWordExpression.Constant(72), cameraAabb.ScreenX);
        Assert.Equal(WordField("player", "footY"), cameraAabb.WorldY);
        Assert.Equal(new SdkAabbExtent.Constant(16), cameraAabb.Width);
        Assert.Equal(WorldTileFlags.Solid, cameraAabb.Flags);
        var cameraHitTop = Assert.IsType<SdkCameraAabbCall>(collisions[2]);
        Assert.True(cameraHitTop.HitTop);
        Assert.Equal(40, cameraHitTop.Height);
        Assert.Equal(WorldTileFlags.Solid, cameraHitTop.Flags);
    }

    // A camera position may be negative on either axis, left of a scene or above it, where the camera stands over one
    // narrower than the screen (#3524) or shorter than the playfield (#3637), whose blank columns and rows every target
    // shows; it stays a signed word.
    [Fact]
    public void A_constant_camera_position_may_be_negative_on_either_axis()
    {
        Portable2DChecks.Validate(FullCapabilities(), new SdkCameraSetPositionCall(X: -8, Y: 0, Sets: ScrollAxes.Horizontal));
        Portable2DChecks.Validate(FullCapabilities(), new SdkCameraSetPositionCall(X: 0, Y: -8, Sets: ScrollAxes.Vertical));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Portable2DChecks.Validate(
            FullCapabilities(),
            new SdkCameraSetPositionCall(X: 0, Y: -32769, Sets: ScrollAxes.Vertical)));

        Assert.Equal("camera Y constant must be between -32768 and 32767, got -32769.", error.Message);
    }

    // A target that cannot scroll vertically, and bounds its scroll commits itself, refuses a camera position that moves
    // the camera's Y, and keeps one that sets the Y to 0, where its camera stands (#3609).
    [Fact]
    public void A_camera_position_needs_the_scroll_axes_it_moves_the_camera_on()
    {
        var horizontal = FullCapabilities() with { ScrollAxes = ScrollAxes.Horizontal, ScrollEdgeWrites = ScrollEdgeWrites.PricedInCycles };
        Portable2DChecks.Validate(horizontal, new SdkCameraSetPositionCall(X: 8, Y: 0, Sets: ScrollAxes.Horizontal | ScrollAxes.Vertical));

        Assert.Throws<CompilerDiagnosticException>(() => Portable2DChecks.Validate(
            horizontal,
            new SdkCameraSetPositionCall(X: 8, Y: 8, Sets: ScrollAxes.Horizontal | ScrollAxes.Vertical)));
    }

    [Fact]
    public void Validator_accepts_operations_that_match_capabilities()
    {
        var capabilities = FullCapabilities();

        Portable2DChecks.Validate(
            capabilities,
            new SpriteDraw(
                "player",
                X: WordField("player", "x"),
                Y: WordField("player", "y"),
                Frame: Field("player", "frame"),
                FlipX: Field("player", "flipX"),
                PaletteSlot: 1,
                StaticTransform: SpriteTransform.None));
        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraSetPositionCall(X: 32, Y: 0, Sets: ScrollAxes.Horizontal));
        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraSetPositionCall(X: 0, Y: 16, Sets: ScrollAxes.Vertical));
        Portable2DChecks.Validate(capabilities, new SdkCameraApplyCall(ScrollAxes.Horizontal));
        Portable2DChecks.ValidateStreamMapColumn(capabilities, height: 18);
        Portable2DChecks.ValidateStreamMapRow(capabilities, width: 20);
        Portable2DChecks.Validate(capabilities, new SdkWorldTileFlagsCall("level1", WorldX: 16, WorldY: 24));
        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: 72,
                WorldY: WordField("player", "footY"),
                Width: 16,
                Height: 8,
                Flags: WorldTileFlags.Solid,
                HitTop: false));
        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: 72,
                WorldY: WordField("player", "footY"),
                Width: 16,
                Height: 40,
                Flags: WorldTileFlags.Solid,
                HitTop: true));
    }

    [Fact]
    public void Validator_rejects_camera_aabb_span_outside_screen_width()
    {
        var exception = OperationSpan.Rejects(DiagnosticCodes.SdkArgumentOutOfRange, FullCapabilities(), new SdkCameraAabbCall(
                    WorldId: "level1",
                    ScreenX: 150,
                    WorldY: WordField("player", "footY"),
                    Width: 16,
                    Height: 8,
                    Flags: WorldTileFlags.Solid,
                    HitTop: false));

        Assert.Equal(
            "camera AABB screen span must fit within target 'gb' visible width 160.",
            exception.Message);
    }

    [Fact]
    public void Validator_accepts_camera_aabb_with_a_variable_screen_x()
    {
        var capabilities = FullCapabilities();

        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: WordLocal("actorScreenX"),
                WorldY: WordField("actor", "footY"),
                Width: 16,
                Height: 8,
                Flags: WorldTileFlags.Solid,
                HitTop: false));
        Portable2DChecks.Validate(
            capabilities,
            new SdkCameraAabbCall(
                WorldId: "level1",
                ScreenX: WordLocal("actorScreenX"),
                WorldY: WordField("actor", "footY"),
                Width: 16,
                Height: 16,
                Flags: WorldTileFlags.Solid,
                HitTop: true));
    }

    [Fact]
    public void Validator_rejects_diagonal_camera_movement_on_streaming_target_when_combined_streaming_exceeds_budget_without_staggering()
    {
        var exception = OperationSpan.Rejects(DiagnosticCodes.SdkOperationTarget, FullCapabilities(), new SdkCameraSetPositionCall(
                    WordLocal("cameraX"),
                    WordLocal("cameraY"),
                    ScrollAxes.Horizontal | ScrollAxes.Vertical));

        Assert.Equal(
            "Target 'gb' supports 32 background tile writes per frame, but 40 are required for moving the camera diagonally (19 column tiles + 21 row tiles).",
            exception.Message);
    }

    [Fact]
    public void Validator_accepts_diagonal_camera_movement_when_streaming_target_staggers_edges_within_budget()
    {
        var target = FullCapabilities() with
        {
            MaxBackgroundTileWritesPerFrame = 21,
            ScrollEdgeWrites = ScrollEdgeWrites.Alternating,
        };

        Portable2DChecks.Validate(
            target,
            new SdkCameraSetPositionCall(
                WordLocal("cameraX"),
                WordLocal("cameraY"),
                ScrollAxes.Horizontal | ScrollAxes.Vertical));
    }

    [Fact]
    public void Validator_rejects_staggered_diagonal_camera_movement_when_one_edge_exceeds_budget()
    {
        var target = FullCapabilities() with
        {
            MaxBackgroundTileWritesPerFrame = 20,
            ScrollEdgeWrites = ScrollEdgeWrites.Alternating,
        };

        var exception = OperationSpan.Rejects(DiagnosticCodes.SdkOperationTarget, target, new SdkCameraSetPositionCall(
                    WordLocal("cameraX"),
                    WordLocal("cameraY"),
                    ScrollAxes.Horizontal | ScrollAxes.Vertical));

        Assert.Equal(
            "Target 'gb' supports 20 background tile writes per frame, but 21 are required for moving the camera diagonally with staggered streaming (max of 19 column tiles and 21 row tiles).",
            exception.Message);
    }

    [Fact]
    public void Validator_accepts_horizontal_fine_scroll_camera_on_target_without_streaming_budget()
    {
        var fineScrollOnlyTarget = FullCapabilities() with
        {
            ScrollAxes = ScrollAxes.Horizontal,
            MaxBackgroundTileWritesPerFrame = 0,
        };

        Portable2DChecks.Validate(
            fineScrollOnlyTarget,
            new SdkCameraSetPositionCall(X: 32, Y: 0, Sets: ScrollAxes.Horizontal));
    }

    [Fact]
    public void Validator_rejects_camera_position_when_target_lacks_required_fine_scroll()
    {
        var target = FullCapabilities() with
        {
            SupportsFineScrollX = false,
        };

        var exception = OperationSpan.Rejects(DiagnosticCodes.SdkOperationTarget, target, new SdkCameraSetPositionCall(X: 32, Y: 0, Sets: ScrollAxes.Horizontal));

        Assert.Equal(
            "Target 'gb' does not support horizontal fine scrolling.",
            exception.Message);
    }

    [Fact]
    public void Validator_rejects_stream_map_row_when_target_supports_vertical_camera_but_not_runtime_row_streaming()
    {
        var target = FullCapabilities() with
        {
            ScrollEdgeWrites = ScrollEdgeWrites.PricedInCycles,
            RuntimeBackgroundStreamingAxes = ScrollAxes.Horizontal,
        };

        Portable2DChecks.Validate(
            target,
            new SdkCameraSetPositionCall(X: 0, Y: 16, Sets: ScrollAxes.Vertical));

        var exception = OperationSpan.Located(DiagnosticCodes.SdkOperationTarget, () =>
            Portable2DChecks.ValidateStreamMapRow(target, width: 20, span: OperationSpan.At));

        Assert.Equal(
            "Target 'gb' does not support runtime vertical background streaming.",
            exception.Message);
    }

    [Fact]
    public void Validator_rejects_stream_map_column_when_height_exceeds_budget()
    {
        var exception = OperationSpan.Located(DiagnosticCodes.SdkOperationTarget, () =>
            Portable2DChecks.ValidateStreamMapColumn(FullCapabilities(), height: 33, span: OperationSpan.At));

        Assert.Equal(
            "Target 'gb' supports 32 background tile writes per frame, but 33 are required for streaming a visible map column.",
            exception.Message);
    }

    [Fact]
    public void Frame_validator_rejects_unsupported_sprite_size_modes()
    {
        var target = FullCapabilities() with
        {
            SpriteSizeModes = SpriteSizeMode.Sprite8x8,
        };

        var exception = OperationSpan.Located(DiagnosticCodes.SdkOperationTarget, () =>
            Portable2DChecks.ValidateFrameBudget(
                target,
                new Sdk2DFrameBudget(spriteSizeModes: SpriteSizeMode.Sprite8x16, span: OperationSpan.At)));

        Assert.Equal(
            "Target 'gb' does not support 8x16 sprite size mode.",
            exception.Message);
    }

    internal static Target2DCapabilities FullCapabilities()
    {
        return new Target2DCapabilities(
            Name: "gb",
            ScreenPixels: new Size2D(160, 144),
            ScreenTiles: new Size2D(20, 18),
            TileSize: new Size2D(8, 8),
            BackgroundBufferTiles: new Size2D(32, 32),
            ScrollAxes: ScrollAxes.Horizontal | ScrollAxes.Vertical,
            SupportsFineScrollX: true,
            SupportsFineScrollY: true,
            MaxBackgroundTileWritesPerFrame: 32,
            MaxAttributeWritesPerFrame: 0,
            SpriteCount: 40,
            SpriteSizeModes: SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite8x16,
            MaxSpritesPerScanline: 10,
            SpritePaletteSlots: 2,
            BackgroundPaletteSlots: 1,
            SupportedSpriteTransforms: SpriteTransform.FlipX | SpriteTransform.FlipY)
        {
            Color = new TargetColorCapabilities(
                ColorsPerPalette: 4,
                BitsPerPixel: 2,
                ColorSpace: TargetColorSpace.Grayscale4,
                SpriteTransparentIndex: 0,
                SpritesShareBackgroundPalettes: false,
                MaxPaletteSlotsPerSprite: 2,
                BackgroundPalettes: 1,
                SpritePalettes: 2,
                BackgroundPalettesShareFirstColor: false),
        };
    }

    private static SdkByteExpression.Variable Local(string name)
    {
        return new SdkByteExpression.Variable(new SdkStorageLocation.Local(name));
    }

    private static SdkWordExpression.Variable WordLocal(string name)
    {
        return new SdkWordExpression.Variable(new SdkStorageLocation.Local(name));
    }

    private static SdkWordExpression.Variable WordField(string baseName, string fieldName)
    {
        return new SdkWordExpression.Variable(
            new SdkStorageLocation.Field(
                new SdkStorageLocation.Local(baseName),
                fieldName));
    }

    private static SdkByteExpression.Variable Field(string baseName, string fieldName)
    {
        return new SdkByteExpression.Variable(
            new SdkStorageLocation.Field(
                new SdkStorageLocation.Local(baseName),
                fieldName));
    }

    // A frame over its limit is reported at the draw that completed it; two branches report the one that needs more.
    [Fact]
    public void A_frame_budget_is_placed_on_the_draw_that_completed_it()
    {
        var first = new SourceSpan(OperationSpan.At.Document, 1, 2);
        var second = new SourceSpan(OperationSpan.At.Document, 5, 2);
        var one = new Sdk2DFrameBudget(hardwareSprites: 1).At(first);
        var two = new Sdk2DFrameBudget(hardwareSprites: 2).At(second);

        Assert.Equal(second, one.Add(two).Span);
        Assert.Equal(second, one.Join(two).Span);
        Assert.Equal(second, two.Join(one).Span);
        Assert.Equal(first, Sdk2DFrameBudget.Empty.Add(one).Span);
    }

    // Each limit is reported at the draw that causes it, not at the last draw of the frame.
    [Fact]
    public void A_scanline_overflow_is_placed_on_a_draw_of_that_scanline_and_a_size_mode_on_its_draw()
    {
        var doc = OperationSpan.At.Document;
        SourceSpan Draw(int start) => new(doc, start, 2);
        Sdk2DFrameBudget OnLine(int scanline, SourceSpan span) =>
            new Sdk2DFrameBudget(1, SpriteSizeMode.None, new Dictionary<int, int> { [scanline] = 1 }).At(span);

        var frame = Sdk2DFrameBudget.Empty;
        foreach (var start in Enumerable.Range(0, 11))
        {
            frame = frame.Add(OnLine(24, Draw(start)));
        }

        frame = frame.Add(new Sdk2DFrameBudget(1, SpriteSizeMode.Sprite16x16).At(Draw(22))).Add(OnLine(150, Draw(30)));
        var withBoth = FullCapabilities() with { SpriteSizeModes = SpriteSizeMode.Sprite8x8 | SpriteSizeMode.Sprite16x16 };
        var without16 = FullCapabilities() with { SpriteSizeModes = SpriteSizeMode.Sprite8x8 };

        var scanline = Assert.Throws<CompilerDiagnosticException>(() => Portable2DChecks.ValidateFrameBudget(withBoth, frame));
        var mode = Assert.Throws<CompilerDiagnosticException>(() => Portable2DChecks.ValidateFrameBudget(without16, frame));

        Assert.Equal(Draw(10), scanline.Diagnostics[0].Location);
        Assert.Equal(Draw(22), mode.Diagnostics[0].Location);
    }

    [Fact]
    public void A_joined_scanline_overflow_is_placed_on_the_branch_whose_count_is_kept()
    {
        var doc = OperationSpan.At.Document;
        var thenBranch = new Sdk2DFrameBudget(11, SpriteSizeMode.None, new Dictionary<int, int> { [24] = 11 }, new SourceSpan(doc, 1, 2));
        var elseBranch = new Sdk2DFrameBudget(12, SpriteSizeMode.None, new Dictionary<int, int> { [24] = 1, [40] = 11 }, new SourceSpan(doc, 5, 2));

        var error = Assert.Throws<CompilerDiagnosticException>(() => Portable2DChecks.ValidateFrameBudget(FullCapabilities(), thenBranch.Join(elseBranch)));

        Assert.Equal(new SourceSpan(doc, 1, 2), error.Diagnostics[0].Location);
    }
}
