namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    /// <summary>What a plane keeps in RAM: the cells it holds of its picture, and where the screen lies on them.</summary>
    private class PlaneRam(RamBlockFields fields, int queued, bool scene, bool activates) : RamBlock(fields)
    {
        public RamField Left { get; } = fields.Field(2, used: scene);
        public RamField Top { get; } = fields.Field(2, used: scene);
        public RamField Width { get; } = fields.Field(2, used: activates);
        public RamField Height { get; } = fields.Field(2, used: activates);
        public RamField Map { get; } = fields.Field(4, used: activates);
        public RamField Edges { get; } = fields.Field(Math.Max(SeedBytes, QueueBytes + queued), used: scene);
        public RamField X { get; } = fields.Field(2, used: scene);
        public RamField Y { get; } = fields.Field(2); // last, next to the strip's phase

        private static int SeedBytes => RunBytes(2, Capabilities.BackgroundBufferTiles.Width) + 2;
        private static int QueueBytes => RunBytes(EdgeRuns, EdgeCells) + 2;
    }

    private sealed class BackRam(RamBlockFields fields, bool activates) : PlaneRam(fields, 0, true, activates)
    {
        /// <summary>The camera the layers' position was worked out for.</summary>
        public RamField PlacedX { get; } = fields.Field(2);
        public RamField PlacedY { get; } = fields.Field(2);
        public RamField Placing { get; } = fields.Field(LayerMotion.ScratchBytes);
    }

    // Plane A shows the scene and takes its edits and pickups. Plane B shows the layers behind it that move apart.
    private sealed record Plane(string Suffix, int Table, PlaneRam Ram, Func<MegaDriveRoom, MegaDrivePicture> Picture)
    {
        public bool IsFront => Table == Vdp.PlaneA;
        public string Label(string name) => "$" + name + Suffix;
    }

    private BackRam? back;
    private Plane Front => new("", Vdp.PlaneA, scroll, scene => scene.Front);
    private Plane Back => new(".back", Vdp.PlaneB, back!, scene => scene.Back!);

    private const int EdgeRuns = 4; // a column and a row, each across the plane's end
    private static int EdgeCells => Capabilities.MaxBackgroundTileWritesPerFrame;
    private int FrontRuns => (work?.Runs ?? EdgeRuns) + ChangeSlots;
    private int FrontCells => (work?.Cells ?? EdgeCells) + ChangeSlots;
    private static int RunBytes(int runs, int cells) => Vdp.RunHeaderBytes * runs + 2 * cells;

    private bool HasBack => rooms.Any(scene => scene.Back != null);
    private bool BackStreams => rooms.Any(scene => scene.BackLayers is { Resident: false });
    private bool QueuesFront => Streams || ChangeSlots != 0;
    private int Planes => HasBack ? 2 : 1;

    private void StageScroll()
    {
        Stage(0, scroll);
        if (HasBack) Stage(2, back!);
        if (HasBands) rom.Reference(0x4EB9, "$spanBands");

        void Stage(int at, PlaneRam plane)
        {
            rom.Instruction(0x3038, plane.X);
            rom.Word(0x4440); // NEG.W D0
            rom.Instruction(0x31C0, scroll.Across + at);
            rom.Instruction(0x31F8, plane.Y); rom.Word(scroll.Down + at);
        }
    }

    private void RoomScroll()
    {
        if (work != null) video.Spans(bands.Spans, work.Planes, work.LinesAnEntry);
        video.Scroll(work == null ? 1 : 0, scroll.Across, Planes, scroll.Down);
    }

    private void PrepareEdges(MegaDriveRoom scene)
    {
        rom.Word(0x2A42); rom.Word(0x2C43); // preserve D2/D3 in A5/A6
        rom.Instruction(0x4238, scroll.Restart);
        if (HasBands) PlaceBands();
        if (QueuesFront)
        {
            rom.Instruction(0x47F8, scroll.Edges);
            if (Streams) StageEdges(Front, scene);
            if (ChangeSlots != 0) StageChanges(scene);
            rom.Word(0x4253); // queue terminator
        }
        if (HasBack)
        {
            rom.Instruction(0x47F8, back!.Edges);
            ForActive(active =>
            {
                if (active.BackLayers is not { } layers) return;
                Place(active, 0, layers.X, scroll.X, back.PlacedX);
                Place(active, 1, layers.Y, scroll.Y, back.PlacedY);
                if (!layers.Resident) rom.Reference(0x4EB9, Back.Label("edges"));
            });
            rom.Word(0x4253);
        }
        rom.Word(0x240D); rom.Word(0x260E);

        // The camera this blank shows decides the place, and only a camera that moved on the axis changes it.
        void Place(MegaDriveRoom active, int axis, LayerMotion motion, int camera, int placed)
        {
            if (motion.Step == 0) return;
            rom.Instruction(0x3038, camera);
            rom.Instruction(0xB078, placed);
            var same = rom.Branch(0x6700);
            rom.Instruction(0x31C0, placed);
            rom.Reference(0x4EB9, PlaceLabel(active, axis));
            rom.Label(same);
        }
    }

    private static string PlaceLabel(MegaDriveRoom scene, int axis) => scene.Label("place" + axis);

    // Stage both edges from the final position, so their shared corner agrees
    // even on reversal or after several Apply calls between waits.
    private void StageEdges(Plane plane, MegaDriveRoom scene)
    {
        rom.Instruction(0x3038, plane.Ram.X);
        rom.Instruction(0x3238, plane.Ram.Y);
        rom.Word(0xE640); rom.Word(0xE641); // signed tile coordinates
        rom.Word(0x3F00); rom.Word(0x3F01);
        bool strips = plane.IsFront && HasBands;
        if (strips) StageStripColumns(scene);
        else Edge(plane.Ram.Left, scene.Stream.Columns, scene.Step.Horizontal, 0, plane.Label("column"));
        rom.Word(0x3217); rom.Instruction(0x302F, 2);
        Edge(plane.Ram.Top, scene.Stream.Rows, scene.Step.Vertical, 1, strips ? "$stripRow" : plane.Label("row"));
        rom.Instruction(0x31DF, plane.Ram.Top);
        rom.Instruction(0x31DF, plane.Ram.Left);

        void Edge(int previous, SdkCameraCursorAxis axis, SdkCameraAxisStep step, int reg, string label)
        {
            rom.Word(0x3400 | reg); // MOVE.W Dn,D2
            rom.Instruction(0x9478, previous);
            var same = rom.Branch(0x6700);
            int edges = step.MaxPixels / SdkCameraStreamPlan.TilePixels;
            rom.Instruction(0x0C42, -edges);
            var backwards = rom.Branch(0x6700);
            rom.Instruction(0x0C42, edges);
            var forward = rom.Branch(0x6700);
            rom.Instruction(0x50F8, scroll.Restart); // ST
            rom.Branch(0x6000, same);
            rom.Label(forward);
            rom.Instruction(0x0640 | reg, axis.LeadingEdge);
            rom.Label(backwards);
            rom.Reference(0x4EB9, label);
            rom.Label(same);
        }
    }

    private void BeginPlaneRead(Plane plane)
    {
        rom.Instruction(0x0280, 0); rom.Word(0xFFFF); // zero extend D0
        if (Activates) rom.Instruction(0x2478, plane.Ram.Map);
        else rom.Reference(0x45F9, plane.Picture(room!).Label);
    }

    private void ReadPlaneWord(Plane plane)
    {
        rom.Word(0x3401);
        if (Activates) rom.Instruction(0xC4F8, plane.Ram.Width);
        else rom.Instruction(0xC4FC, plane.Picture(room!).Width);
        rom.Word(0xD480); // ADD.L D0,D2
        rom.Word(0xD482);
        rom.Instruction(0x3432, 0x2800); // MOVE.W (A2,D2.L),D2
    }

    // Fill a plane with the display off, from its Left and Top cells on.
    private void Seed(Plane plane, int columns, int rows)
    {
        rom.Instruction(0x303C, columns - 1);
        rom.Instruction(0x323C, rows - 1);
        rom.Reference(0x4EB9, plane.Label("seed"));
    }

    private void SeedView(Plane plane) => Seed(plane, room!.Stream.Columns.LeadingEdge + 1, room.Stream.Rows.LeadingEdge + 1);

    private void SeedBack(MegaDriveRoom scene)
    {
        if (scene.BackLayers is { Resident: true }) Seed(Back, scene.Stream.Columns.RingCells, scene.Stream.Rows.RingCells);
        else SeedView(Back);
    }

    private void RoomRoutines(MegaDriveRoom scene)
    {
        video.RunRoutine();
        PlaneRoutines(Front, scene, Streams);
        if (HasBands) BandRoutines();
        if (!HasBack) return;
        PlaneRoutines(Back, scene, BackStreams);
        if (BackStreams)
        {
            rom.Label(Back.Label("edges"));
            StageEdges(Back, scene);
            rom.Word(0x4E75);
        }
        foreach (var active in rooms)
        {
            if (active.BackLayers is not { } layers) continue;
            Place(0, layers.X, back!.PlacedX, back.X);
            Place(1, layers.Y, back.PlacedY, back.Y);

            void Place(int axis, LayerMotion motion, int camera, int position)
            {
                if (motion.Step == 0) return;
                rom.Label(PlaceLabel(active, axis));
                Routine(motion.Place(Word(camera), Word(position), back.Placing));
            }
        }
    }

    private static RuntimeWord Word(int address) => new((ushort)(address + 1), (ushort)address);

    // The same span writer fills the view at boot and on a jump, and takes
    // the edges and single cells of a step.
    private void PlaneRoutines(Plane plane, MegaDriveRoom scene, bool streams)
    {
        var stream = scene.Stream;
        rom.Label(plane.Label("seed"));
        rom.Word(0x2A42); rom.Word(0x2C43); // preserve D2/D3 in A5/A6
        rom.Word(0x3F00); rom.Word(0x3F01);
        rom.Instruction(0x3238, plane.Ram.Top);
        var next = rom.Here();
        bool strips = plane.IsFront && HasBands;
        if (strips)
        {
            rom.Reference(0x4EB9, "$mover");
            rom.Instruction(0x302C, 2); // the column the plane holds
        }
        else rom.Instruction(0x3038, plane.Ram.Left);
        rom.Instruction(0x362F, 2); // MOVE.W 2(SP),D3
        rom.Instruction(0x47F8, plane.Ram.Edges);
        rom.Reference(0x4EB9, plane.Label("span"));
        rom.Word(0x4253);
        video.Runs(plane.Ram.Edges);
        rom.Word(0x5241);
        rom.Word(0x5357); // SUBQ.W #1,(SP)
        rom.Branch(0x6A00, next);
        rom.Word(0x588F);
        rom.Instruction(0x4278, plane.Ram.Edges);
        rom.Word(0x240D); rom.Word(0x260E);
        rom.Word(0x4E75);

        if (strips)
        {
            rom.Label("$stripRow");
            rom.Reference(0x4EB9, "$mover");
            rom.Word(0x3014);
            rom.Word(0xE640);
        }
        Span("row", stream.Columns, 0);
        if (streams) Span("column", stream.Rows, 1);

        // D0/D1 are signed world column/row, D3 the cells after the first. A3 appends runs,
        // and a new one starts where the plane wraps. Outside the source emit pattern zero.
        void Span(string label, SdkCameraCursorAxis along, int advance)
        {
            rom.Label(plane.Label(label));
            rom.Word(0x7600 | along.LeadingEdge);
            if (advance == 0) rom.Label(plane.Label("span"));
            else if (strips) rom.Label("$columnSpan");
            BeginPlaneRead(plane);
            var open = rom.Here();
            rom.Word(0x3400 | advance);
            rom.Instruction(0x0242, along.RingCells - 1);
            rom.Instruction(0x0A42, along.RingCells - 1); // EORI.W, cells left before the wrap
            rom.Word(0xB443); // CMP.W D3,D2
            var fits = rom.Branch(0x6300);
            rom.Word(0x3403);
            rom.Label(fits);
            rom.Word(0x5242);
            rom.Word(0xD442);
            rom.Word(0x4442); // NEG.W D2
            rom.Word(0x36C2);
            rom.Instruction(0x36FC, Vdp.AutoIncrement(advance == 0 ? 2 : 2 * stream.Columns.RingCells));
            rom.Word(0x3401);
            rom.Instruction(0x0242, stream.Rows.RingCells - 1);
            rom.Word(0xEF4A); // LSL.W #7,D2
            rom.Instruction(0x0042, Vdp.WriteCommand(plane.Table));
            rom.Word(0x36C2);
            rom.Word(0x3400);
            rom.Instruction(0x0242, stream.Columns.RingCells - 1);
            rom.Word(0xD442);
            rom.Instruction(0xD56B, -2); // ADD.W D2,-2(A3)
            rom.Instruction(0x36FC, plane.Table >> 14);
            var loop = rom.Here();
            rom.Word(0x7400);
            CompareWidth(plane);
            var outside = rom.Branch(0x6400);
            CompareHeight(plane);
            rom.Branch(0x6400, outside);
            if (plane.IsFront && SetsTiles)
            {
                rom.Reference(0x4EB9, "$changedWord");
                rom.Branch(0x6600, outside);
            }
            ReadPlaneWord(plane);
            if (plane.IsFront && TakenBytes != 0)
            {
                rom.Branch(0x6A00, outside); // ordinary plane word
                rom.Word(0x2F0A); // save map base
                ReadCollectible();
                rom.Word(0x0512); // BTST D2,(A2)
                var present = rom.Branch(0x6700);
                rom.Word(0x544C); // ADDQ.W #2,A4
                rom.Label(present);
                rom.Instruction(0x342C, 4);
                rom.Word(0x245F);
            }
            rom.Label(outside);
            rom.Word(0x36C2);
            rom.Word(0x5240 | advance);
            rom.Word(0x3400 | advance);
            rom.Instruction(0x0242, along.RingCells - 1);
            var same = rom.Branch(0x6600);
            rom.Dbcc(0x51CB, open);
            rom.Word(0x4E75);
            rom.Label(same);
            rom.Dbcc(0x51CB, loop);
            rom.Word(0x4E75);
        }
    }
}
