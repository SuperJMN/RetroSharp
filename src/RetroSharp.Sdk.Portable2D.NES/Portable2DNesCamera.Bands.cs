namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

// Strips of a scene that move across at a speed of their own, over name tables that hold the scene whole: each from the
// column its position says, by an event of the picture's scroll schedule. Whoever moves the screen's first line gives the
// frame's own scroll.
internal sealed partial class Portable2DNesCamera
{
    private sealed record BandScene(int Index, int Start, LayerStrip First, IReadOnlyList<(NesScrollEvent Event, LayerStrip Strip)> Events);

    private IReadOnlyList<BandScene>? bandScenes;

    private bool HasBands => Background.Image.Schedule is { Bands: > 0 };

    private Portable2DNesRam.BandsBlock Bands => ram.Bands.Required();

    private NesScrollTable Table => ram.ScrollTable.Required();

    private IReadOnlyList<BandScene> BandScenes => bandScenes ??= Background.Image.Runtime is { ActivatedMaps: { } maps }
        ? [.. maps.Worlds.Select(world => BandsOf(world.Index, world.PackedWorld, world.StartColumn, world.StartScrollRow))]
        : [BandsOf(0, Background.Image.Runtime.PackedMap!, 0, Background.Image.Runtime.MapStartScrollRow)];

    // The camera never moves down, so each strip keeps its lines: those from the row its start shows on.
    private BandScene BandsOf(int index, NesRuntimeMap map, int startColumn, int startRow)
    {
        var top = startRow + (cameraConfig?.InsetRows ?? 0);
        var end = Background.Image.Schedule?.Split?.Line ?? NesTarget.Capabilities.ScreenPixels.Height;
        int Line(int row) => (map.BandRow + row - top) * setup.TileHeight;
        return new BandScene(
            index,
            startColumn * NesTarget.Capabilities.TileSize.Width,
            map.Strips.First(strip => Line(strip.End) > 0),
            [
                .. from strip in map.Strips
                   let line = Line(strip.First)
                   where line > 0 && line < end
                   select (new NesScrollEvent(line, (map.BandRow + strip.First) % NesHardwareGeometry.FourScreenRows, 0), strip),
            ]);
    }

    private static string PlaceBandsLabel(BandScene scene) => $"nes_camera_bands_{scene.Index}";

    // At boot the bands are placed for no camera.
    private void EmitInitialBands()
    {
        if (HasBands)
        {
            builder.LoadAImmediate(0x80);
            builder.StoreAAbsolute(HighOf(Bands.PlacedX));
        }
    }

    /// <summary>A is 0: the next frame shows the whole picture at one scroll.</summary>
    internal void EmitStageNoBands()
    {
        if (HasBands)
        {
            builder.StoreAAbsolute(Table.Staged);
        }
    }

    // After the camera's scroll was captured: the bands for it, placed again when it moved, and the scroll of the screen's
    // first line.
    private void EmitStageBands()
    {
        if (!HasBands)
        {
            return;
        }

        var x = CameraRamAxis(ScrollAxes.Horizontal, visible: true);
        EmitForBandScene(active: true, scene =>
        {
            var moved = builder.CreateLabel("nes_camera_bands_moved");
            var placed = builder.CreateLabel("nes_camera_bands_placed");
            EmitLoadAxisByte(AxisLowAddress(x));
            builder.CompareAbsolute(Bands.PlacedX);
            builder.BranchRelative(0xD0, moved); // BNE
            EmitHighToA();
            builder.CompareAbsolute(HighOf(Bands.PlacedX));
            builder.BranchRelative(0xF0, placed); // BEQ
            builder.Label(moved);
            EmitLoadAxisByte(AxisLowAddress(x));
            builder.StoreAAbsolute(Bands.PlacedX);
            EmitHighToA();
            builder.StoreAAbsolute(HighOf(Bands.PlacedX));
            builder.CallSubroutine(PlaceBandsLabel(scene));
            builder.Label(placed);
            EmitStageReadyBands();
            builder.LoadAAbsolute(Bands.First);
            builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.X);
            builder.LoadAAbsolute(NesLoweringMemory.VBlankScroll.Control);
            EmitFirstNameTableToControl();
            builder.StoreAAbsolute(NesLoweringMemory.VBlankScroll.Control);
        });

        void EmitHighToA()
        {
            if (AxisHighAddress(x) is { } high)
            {
                EmitLoadAxisByte(high);
            }
            else
            {
                builder.LoadAImmediate(0);
            }
        }
    }

    /// <summary>
    /// Before a scene's commit, while the screen is dark: its bands where the camera's start shows them, for the commit to
    /// show.
    /// </summary>
    internal void EmitPrepareBands()
    {
        if (HasBands)
        {
            EmitForBandScene(active: false, scene =>
            {
                builder.LoadAImmediate(scene.Start & 0xFF);
                builder.StoreAAbsolute(Bands.PlacedX);
                builder.LoadAImmediate((scene.Start >> 8) & 0xFF);
                builder.StoreAAbsolute(HighOf(Bands.PlacedX));
                builder.CallSubroutine(PlaceBandsLabel(scene));
            });
        }
    }

    private void EmitStageReadyBands()
    {
        builder.LoadAAbsolute(Bands.Ready);
        builder.StoreAAbsolute(Table.Staged);
    }

    // A = PPUCTRL with the left or the right name table the screen's first line starts in.
    private void EmitFirstNameTableToControl()
    {
        builder.AndImmediate(0xFE);
        builder.OrAbsolute(HighOf(Bands.First));
    }

    // Each scene's part, for the active scene or the one about to be; the whole picture at one scroll before the first.
    private void EmitForBandScene(bool active, Action<BandScene> emit)
    {
        var done = builder.CreateLabel("nes_camera_bands_done");
        foreach (var scene in BandScenes)
        {
            var other = builder.CreateLabel("nes_camera_bands_other");
            if (setup.HasCompiledWorlds)
            {
                builder.LoadAAbsolute(active ? ram.WorldActivation.Required().ActiveWorld : ram.WorldActivation.Required().PendingWorld);
                builder.CompareImmediate(scene.Index);
                builder.JumpIf(0xD0, other); // BNE
            }

            emit(scene);
            builder.JumpAbsolute(done);
            builder.Label(other);
        }

        if (active && setup.HasCompiledWorlds)
        {
            builder.LoadAImmediate(0);
            EmitStageNoBands();
        }

        builder.Label(done);
    }

    // For each scene, the positions of its bands for the camera they are to be placed for, the events of the list that the
    // picture does not show, and the scroll of the screen's first line.
    private void EmitPlaceBandsRoutines()
    {
        foreach (var scene in HasBands ? BandScenes : [])
        {
            builder.Label(PlaceBandsLabel(scene));
            foreach (var strip in scene.Events.Select(item => item.Strip).Append(scene.First).DistinctBy(strip => strip.Mover))
            {
                if (strip.Band is { X: { Step: not 0 } motion })
                {
                    loweringContext!.Expressions.EmitRuntime(motion.Place(Word(Bands.PlacedX), Word(Position(strip)), Bands.Placing));
                }
            }

            EmitLoadPosition(scene.First, high: false);
            builder.StoreAAbsolute(Bands.First);
            EmitLoadPosition(scene.First, high: true);
            builder.AndImmediate(1);
            builder.StoreAAbsolute(HighOf(Bands.First));
            if (scene.Events.Count == 0)
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Bands.Ready);
                builder.Return();
                continue;
            }

            var list = builder.CreateLabel("nes_camera_bands_list");
            builder.LoadXImmediate(Table.First);
            builder.LoadAAbsolute(Table.Shown);
            builder.CompareImmediate(Table.First);
            builder.BranchRelative(0xD0, list); // BNE: the picture shows the second list or none
            builder.LoadXImmediate(Table.Second);
            builder.Label(list);
            var line = 0;
            var entry = 0;
            foreach (var (shown, strip) in scene.Events)
            {
                EmitEntry(shown, () => EmitLoadPosition(strip, high: false), () => EmitLoadPosition(strip, high: true));
            }

            if (Background.Image.Schedule!.Split is { } hud)
            {
                EmitEntry(hud.Event, () => builder.LoadAImmediate(0), () => builder.LoadAImmediate(0));
            }

            builder.LoadAImmediate(0);
            Store(Table.Latch);
            builder.StoreXAbsolute(Bands.Ready);
            builder.Return();

            void EmitEntry(NesScrollEvent shown, Action lowToA, Action highToA)
            {
                builder.LoadAImmediate(shown.LatchAfter(line));
                Store(Table.Latch);
                builder.LoadAImmediate(shown.Y);
                Store(Table.Y);
                highToA();
                builder.AndImmediate(1);
                builder.ShiftLeftA();
                builder.ShiftLeftA();
                builder.OrImmediate(shown.High);
                Store(Table.High);
                lowToA();
                Store(Table.X);
                builder.ShiftRightA();
                builder.ShiftRightA();
                builder.ShiftRightA();
                builder.OrImmediate(shown.Low);
                Store(Table.Low);
                line = shown.Line;
                entry++;
            }

            void Store(ushort field) => builder.StoreAAbsoluteX((ushort)(field + entry));
        }

        static RuntimeWord Word(ushort address) => new(address, HighOf(address));
    }

    private static ushort HighOf(ushort word) => (ushort)(word + 1);

    private ushort Position(LayerStrip strip) => strip.Mover == 0 ? Bands.PlacedX : Bands.Position(strip.Mover);

    private void EmitLoadPosition(LayerStrip strip, bool high)
    {
        if (strip.Band is { X: { Step: 0 } still })
        {
            builder.LoadAImmediate((int)(still.At(0) >> (high ? 8 : 0)) & 0xFF);
            return;
        }

        builder.LoadAAbsolute(high ? HighOf(Position(strip)) : Position(strip));
    }
}
