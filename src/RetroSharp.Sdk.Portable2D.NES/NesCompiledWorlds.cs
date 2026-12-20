namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Language.Frontend;

/// <summary>
/// The static setup's compilation of the scenes a program activates into the <see cref="NesActivatedMaps"/> the run
/// time reads: their packing into WorldPacks of one shape under a camera that streams them, the checks that they fit the
/// name tables, and their animated placements. It reads the library's own scene
/// records (<see cref="Portable2DNesActivatedScene"/>) and leaves the run time each scene's plain
/// <see cref="NesRuntimeMap"/>.
/// </summary>
internal static class NesCompiledWorlds
{
    /// <summary>
    /// Compiles the loaded <paramref name="loaded"/> scenes, which are <paramref name="scenes"/> in the same order, into
    /// the scenes the run time activates: under a camera that scrolls scenes the two name tables cannot hold whole,
    /// packed into WorldPacks of one shape, each scene's run-time map then that pack's, else checked to fit the name
    /// tables.
    /// </summary>
    internal static NesActivatedMaps Compile(
        IEnumerable<NesActivatedMap> loaded,
        IReadOnlyList<Portable2DNesActivatedScene> scenes,
        bool useFourScreenNametables,
        bool usesCamera,
        bool holdsDisplay,
        bool cameraMovesVertically,
        bool cameraUsesSignedStillRingX,
        ScrollAxes keepsStartOn)
    {
        IReadOnlyList<NesActivatedMap> worlds = loaded.ToArray();
        if (worlds.Count < 1)
        {
            throw new InternalCompilerError("NES explicit scene compilation requires at least one scene descriptor.");
        }

        if (worlds.Count > byte.MaxValue)
        {
            throw Diagnostics.Error(
                SourceSpan.Program,
                DiagnosticCodes.ResourceLimitExceeded,
                "NES explicit scene activation supports at most 255 declared scenes.");
        }

        var packsWorlds = usesCamera && !FitsResidentSurface(scenes.Select(scene => ShapeOf(scene.Packed.LoweredWorld)).ToArray());
        if (packsWorlds)
        {
            RequirePackable(scenes, useFourScreenNametables);
            var uniformPacks = NesUniformWorldPacks.Build([.. scenes.Select(scene => scene.Packed.Pack)]);
            worlds = worlds
                .Select((world, index) => world with
                {
                    PackedWorld = (scenes[index].Packed with
                    {
                        Pack = uniformPacks[index].Pack,
                        SerializedBytes = uniformPacks[index].SerializedBytes,
                    }).ForRunTime(world.PackedWorld.BandRow),
                })
                .ToArray();
            var prefix = (int)uniformPacks[0].Pack.Descriptor.ChunkDataOffset;
            if (worlds.Any(world => !world.PackedWorld.SerializedBytes.AsSpan(0, prefix)
                    .SequenceEqual(worlds[0].PackedWorld.SerializedBytes.AsSpan(0, prefix))))
            {
                throw new InternalCompilerError(
                    "The packed scenes' headers, tables and chunk directories differ, so the runtimes linked for the first scene cannot read the others.");
            }
        }
        else
        {
            RequireResidentSurface(scenes);
        }

        // Slots are scene-local, as in the source timer array. Packed worlds share visual IDs,
        // so their streamed columns stamp animated cells by run rather than by pre-pack ID.
        var animations = worlds.Select((world, index) =>
        {
            var plan = world.PackedWorld.Animations;
            if (packsWorlds)
            {
                plan = plan with { Definitions = [.. plan.Definitions.Select(definition => definition with { VisualIds = [] })] };
            }

            return new NesActivatedMapAnimation(world.Index, plan, scenes[index].Packed.AnimatedCollectibles(plan));
        }).ToArray();

        return new NesActivatedMaps
        {
            Worlds = worlds,
            Animations = animations,
            UsesFourScreenNametables = useFourScreenNametables,
            PacksWorlds = packsWorlds,
            HoldsDisplay = holdsDisplay,
            CameraMovesVertically = cameraMovesVertically,
            CameraUsesSignedStillRingX = cameraUsesSignedStillRingX,
            KeepsStartOn = keepsStartOn,
        };
    }

    // Whether the two nametables hold each world whole, all of one shape: what decides, before the worlds are built,
    // whether a camera streams them.
    internal static bool FitsResidentSurface(IReadOnlyList<(int Width, int Height, int StreamY)> shapes) =>
        shapes.All(shape => FitsNametables(shape) && shape == shapes[0]);

    private static (int Width, int Height, int StreamY) ShapeOf(NesTiledWorld world) => (world.Width, world.Height, world.StreamY);

    private static bool FitsNametables((int Width, int Height, int StreamY) world)
    {
        var screen = NesTarget.Capabilities.ScreenTiles;
        return world.Width <= screen.Width * 2
               && world.Height <= screen.Height
               && world.StreamY >= 0
               && world.StreamY + world.Height <= screen.Height;
    }

    // Worlds a camera scrolls stream their columns from packs of one shape: each starts at one stream row and fits the
    // nametables' rows below it, they share one tile size, and a world shorter or narrower than the others, padded
    // with empty cells, has no background layer they would cover.
    private static void RequirePackable(IReadOnlyList<Portable2DNesActivatedScene> worlds, bool useFourScreenNametables)
    {
        const string Prefix = "A NES program whose camera scrolls scenes that the two nametables cannot hold whole streams them as one shape, the widest and tallest scene's";
        var rows = useFourScreenNametables ? NesCameraConfig.FourScreenRows : NesTarget.Capabilities.ScreenTiles.Height;
        var first = worlds[0];
        var (width, height, _) = SdkWorldSetShape.Of(worlds.Select(descriptor => (descriptor.Packed.LoweredWorld.Width, descriptor.Packed.LoweredWorld.Height)));
        foreach (var descriptor in worlds)
        {
            var world = descriptor.Packed.LoweredWorld;
            var named = $"SceneAsset '{descriptor.Name}' is {world.Width}x{world.Height} tiles from row {world.StreamY}";
            if (world.StreamY < 0 || world.StreamY + world.Height > rows)
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceLimitExceeded,
                    $"{Prefix}, so each fits the nametables' {rows} rows below its stream row; {named}. Make the scene at most {rows - world.StreamY} rows tall{(rows == NesTarget.Capabilities.ScreenTiles.Height ? $", or move the camera vertically, which gives the scenes {NesCameraConfig.FourScreenRows} rows" : "")}.");
            }

            if (world.StreamY != first.Packed.LoweredWorld.StreamY)
            {
                var shape = first.Packed.LoweredWorld;
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"{Prefix}, so all of them start at one stream row; SceneAsset '{first.Name}' is {shape.Width}x{shape.Height} tiles from row {shape.StreamY} and {named}. Start the scenes at one row.");
            }

            var pack = descriptor.Packed.Pack.Descriptor;
            var firstPack = first.Packed.Pack.Descriptor;
            if (pack.MetatileWidth != firstPack.MetatileWidth || pack.MetatileHeight != firstPack.MetatileHeight)
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"{Prefix}, so all of them have one tile size; SceneAsset '{first.Name}' has {firstPack.MetatileWidth * 8}x{firstPack.MetatileHeight * 8}-pixel tiles and {named} with {pack.MetatileWidth * 8}x{pack.MetatileHeight * 8}-pixel tiles. Draw the scenes with one tile size.");
            }

            if (world.BackgroundTileIds is not null && (world.Width < width || world.Height < height))
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"{Prefix}, {width}x{height} tiles, and fills a smaller scene's other cells with the empty tile; {named} and has a background layer those cells would cover. Give it the shape of the others, or remove the background layer.");
            }
        }
    }

    // A program whose camera does not scroll its worlds keeps each whole in the two nametables, so every world is at most
    // 64 8x8 columns wide and 30 rows high, starts inside them and shares one width, height and stream row.
    private static void RequireResidentSurface(IReadOnlyList<Portable2DNesActivatedScene> worlds)
    {
        const string Prefix = "A NES program whose camera does not scroll its scenes keeps each whole in the two nametables";
        var screen = NesTarget.Capabilities.ScreenTiles;
        var shape = worlds[0].Packed.LoweredWorld;
        var shapeSize = ShapeOf(shape);
        foreach (var descriptor in worlds)
        {
            var world = descriptor.Packed.LoweredWorld;
            if (!FitsNametables(ShapeOf(world)))
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceLimitExceeded,
                    $"{Prefix}, so each is at most {screen.Width * 2} 8x8 columns wide and {screen.Height} rows high; SceneAsset '{descriptor.Name}' is {world.Width}x{world.Height} tiles from row {world.StreamY}. Scroll the scenes with the camera (Camera.Follow or {SdkCameraInit.SetPositionCall}) and they stream, or make the scene smaller, or split it into rooms of one shape.");
            }

            if (ShapeOf(world) != shapeSize)
            {
                throw Diagnostics.Error(
                    SourceSpan.Program,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"{Prefix}, so all of them share one width, height and stream row; SceneAsset '{worlds[0].Name}' is {shape.Width}x{shape.Height} tiles from row {shape.StreamY} and SceneAsset '{descriptor.Name}' is {world.Width}x{world.Height} tiles from row {world.StreamY}. Scroll the scenes with the camera (Camera.Follow or {SdkCameraInit.SetPositionCall}) and they stream, or give the scenes one shape.");
            }
        }
    }
}
