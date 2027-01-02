namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

// Bands of plane A that move across at a speed of their own, through the VDP's scroll table. A table in the cartridge
// says for each scene who moves each strip of rows, the scene or a band, and every question about a row reads it.
public sealed partial class Portable2DMegaDriveLowering
{
    /// <summary>
    /// Rows of the scene, the position they move with, where 0 is the scene's and the next ones its bands', and the
    /// columns they can take in a frame in which the scene takes one. The first strip has every row above it too, which a
    /// camera above the scene shows.
    /// </summary>
    private readonly record struct Strip(int First, int End, int Mover, int Columns)
    {
        // Past any scene, and far enough from a word's end to take a camera away from it.
        public const int Last = 0x4000;

        /// <summary>The strips of a scene with some bands, downwards; the rows no band holds are the scene's.</summary>
        public static IReadOnlyList<Strip> Of(IEnumerable<LayerGroup> bands)
        {
            var strips = new List<Strip>();
            foreach (var (band, mover) in bands.Select((band, index) => (band, index + 1)).OrderBy(band => band.band.SceneRows.First))
            {
                var (first, end) = band.SceneRows;
                if (first > (strips.Count == 0 ? 0 : strips[^1].End)) Add(first, 0, 1);
                Add(end, mover, Math.Max(1, (Math.Abs(band.X.Step) + MegaDriveLayers.WholeStep - 1) / MegaDriveLayers.WholeStep));
            }
            Add(Last, 0, 1);
            return strips;

            void Add(int end, int mover, int columns) => strips.Add(new(strips.Count == 0 ? -Last : strips[^1].End, end, mover, columns));
        }

        public bool IsFast => Columns > 1;
    }

    /// <summary>
    /// The most a frame of a program with bands does: its strips, the ones faster than the scene with their rows on
    /// screen, which take a second column, and the entries of the scroll table.
    /// </summary>
    private sealed record BandWork(int Strips, int FastStrips, int FastRows, int Entries, int Planes)
    {
        private static int ScreenRows => Capabilities.ScreenTiles.Height + 1;

        public static BandWork Of(IEnumerable<IReadOnlyList<LayerGroup>> scenes, bool movesDown, int planes)
        {
            IReadOnlyList<Strip>[] strips = [.. scenes.Select(Strip.Of)];
            return new(strips.Max(scene => scene.Count), strips.Max(scene => scene.Count(strip => strip.IsFast)),
                strips.Max(scene => Math.Min(ScreenRows, scene.Where(strip => strip.IsFast).Sum(strip => strip.End - strip.First))),
                // On a cell boundary a camera that never moves down stays. Two planes' entries follow each other in lines only.
                movesDown || planes == 2 ? Capabilities.ScreenPixels.Height : Capabilities.ScreenTiles.Height, planes);
        }

        public int LinesAnEntry => Capabilities.ScreenPixels.Height / Entries;
        // Each strip's columns, one strip across the plane's end, and a row, which crosses it too.
        public int Runs => Strips + FastStrips + (FastStrips == 0 ? 1 : 2) + 2;
        public int Cells => Capabilities.MaxBackgroundTileWritesPerFrame + FastRows;
        public int ScrollClocks => Vdp.SpanClocks(Strips, Entries, Planes);
        public int ListBytes => (2 + 2 * Planes) * Strips + 2;
    }

    private sealed class BandRam(RamBlockFields fields, int bands, int listBytes, bool activates) : RamBlock(fields)
    {
        public RamField Table { get; } = fields.Field(4, used: activates);
        /// <summary>The camera the bands' positions were worked out for.</summary>
        public RamField PlacedX { get; } = fields.Field(2);
        public RamField Placing { get; } = fields.Field(LayerMotion.ScratchBytes);
        /// <summary>For the scene and each band, the position on screen and the first column plane A holds of it.</summary>
        public RamField Movers { get; } = fields.Field(MoverBytes * (bands + 1));
        /// <summary>The scroll table as the next blank writes it (<see cref="Vdp.Spans"/>).</summary>
        public RamField Spans { get; } = fields.Field(listBytes);

        public int Mover(int index) => Movers + MoverBytes * index;
    }

    private const int MoverBytes = 4;
    private BandWork? work;
    private BandRam bands = null!;
    private bool HasBands => work != null;

    private void PlanBands()
    {
        work = rooms.Any(scene => scene.Bands.Count != 0)
            ? BandWork.Of(rooms.Select(scene => scene.Bands), plans.Setup.Camera.MovingAxes.HasFlag(ScrollAxes.Vertical), Planes)
            : null;
    }

    private void ReserveBands(BandWork work)
    {
        var fields = new RamBlockFields("bands");
        bands = new(fields, rooms.Max(scene => scene.Bands.Count), work.ListBytes, Activates);
        video.Reserve(fields);
        video.ExtraClocks += work.ScrollClocks;
    }

    private static string BandsLabel(MegaDriveRoom scene) => scene.Label("bands");

    private void LoadBands(MegaDriveRoom scene)
    {
        if (Activates) { rom.Reference(0x21FC, BandsLabel(scene)); rom.Word(bands.Table); }
        rom.Instruction(0x31FC, scene.X); rom.Word(bands.PlacedX);
        SetMover(0, scene.X);
        foreach (var (band, index) in scene.Bands.Select((band, index) => (band, index))) SetMover(index + 1, (int)band.X.At(scene.X));
        video.Register(0x8B00 | (scene.Bands.Count == 0 ? 0 : work!.LinesAnEntry == 1 ? 3 : 2));

        void SetMover(int index, int x)
        {
            rom.Word(0x21FC); rom.Word(x); rom.Word(x >> 3); // MOVE.L
            rom.Word(bands.Mover(index));
        }
    }

    // Before the first scene is active the plane is blank and nothing moves.
    private void BootBands()
    {
        rom.Reference(0x21FC, BandsLabel(room!)); rom.Word(bands.Table);
        rom.Instruction(0x4278, bands.PlacedX);
        for (int i = 0; i <= rooms.Max(scene => scene.Bands.Count); i++) rom.Instruction(0x42B8, bands.Mover(i));
    }

    private void BandData(MegaDriveRoom scene)
    {
        rom.AlignWord();
        rom.Label(BandsLabel(scene));
        // A scene without bands moves the whole plane by the table's first entry.
        rom.Word(scene.Bands.Count == 0 ? 1 : work!.Entries);
        foreach (var strip in Strip.Of(scene.Bands))
        {
            rom.Word(strip.End);
            rom.Word(bands.Mover(strip.Mover));
            rom.Word(strip.Columns);
        }
    }

    private void ReadBandTable()
    {
        if (Activates) rom.Instruction(0x2478, bands.Table);
        else rom.Reference(0x45F9, BandsLabel(room!));
    }

    private void PlaceBands()
    {
        ForActive(scene =>
        {
            if (scene.Bands.All(band => band.X.Step == 0)) return;
            var same = rom.NewLabel("placed");
            rom.Instruction(0x3038, scroll.X);
            rom.Instruction(0xB078, bands.PlacedX);
            rom.JumpUnless(0x6600, same);
            rom.Instruction(0x31C0, bands.PlacedX);
            for (int i = 0; i < scene.Bands.Count; i++)
                if (scene.Bands[i].X.Step != 0) rom.Reference(0x4EB9, BandLabel(scene, i));
            rom.Label(same);
        });
    }

    private static string BandLabel(MegaDriveRoom scene, int index) => scene.Label("band" + index);

    // The columns each strip's own position brings in, over its rows on screen. It works from the columns the plane
    // holds, which SpanBands brings up to date once every strip has read them.
    private void StageStripColumns(MegaDriveRoom scene)
    {
        int ring = scene.Stream.Columns.LeadingEdge, rows = scene.Stream.Rows.LeadingEdge + 1;
        rom.Instruction(0x48E7, 0x0F00); // MOVEM.L D4-D7,-(SP)
        rom.Instruction(0x31F8, scroll.X); rom.Word(bands.Mover(0));
        ReadBandTable();
        rom.Word(0x548A);
        rom.Word(0x2E0A); // D7 = next strip
        rom.Instruction(0x3838, scroll.Y);
        rom.Word(0xE644); // D4 = first row of the strip
        rom.Word(0x3004);
        rom.Instruction(0x0640, rows);
        rom.Word(0x3F00); // the row past the last on screen
        var strip = rom.Here();
        rom.Word(0x2447);
        rom.Word(0x361A); // D3 = its end
        rom.Word(0x385A); // A4 = who moves it
        rom.Word(0x341A); // D2 = the columns it can take
        rom.Word(0x2E0A);
        rom.Word(0xB657); // CMP.W (SP),D3
        var whole = rom.Branch(0x6F00);
        rom.Word(0x3617);
        rom.Label(whole);
        rom.Word(0x3F03);
        rom.Word(0x9644); // SUB.W D4,D3
        var next = rom.Branch(0x6F00);
        rom.Word(0x5343);
        rom.Word(0x3F03); // rows after the first
        rom.Word(0x3C14);
        rom.Word(0xE646); // D6 = column of the position
        rom.Instruction(0x3A2C, 2); // D5 = column the plane holds
        rom.Word(0x3005);
        rom.Word(0x9046);
        rom.Word(0xD042);
        rom.Word(0xD442);
        rom.Word(0xB042); // CMP.W D2,D0
        var near = rom.Branch(0x6300);
        rom.Instruction(0x50F8, scroll.Restart);
        rom.Word(0x3A06);
        rom.Label(near);
        var column = rom.Here();
        rom.Word(0xBA46); // CMP.W D6,D5
        var done = rom.Branch(0x6700);
        var back = rom.Branch(0x6E00);
        rom.Word(0x5245);
        rom.Word(0x3005);
        rom.Instruction(0x0640, ring);
        var draw = rom.Branch(0x6000);
        rom.Label(back);
        rom.Word(0x5345);
        rom.Word(0x3005);
        rom.Label(draw);
        rom.Word(0x3204);
        rom.Word(0x3617);
        rom.Reference(0x4EB9, "$columnSpan");
        rom.Branch(0x6000, column);
        rom.Label(done);
        rom.Word(0x548F);
        rom.Label(next);
        rom.Word(0x361F);
        rom.Word(0xB644); // CMP.W D4,D3
        var above = rom.Branch(0x6F00);
        rom.Word(0x3803);
        rom.Label(above);
        rom.Word(0xB857); // CMP.W (SP),D4
        rom.Branch(0x6D00, strip);
        rom.Word(0x548F);
        rom.Instruction(0x4CDF, 0x00F0);
    }

    private void BandRoutines()
    {
        foreach (var scene in rooms)
            for (int i = 0; i < scene.Bands.Count; i++)
            {
                if (scene.Bands[i].X.Step == 0) continue;
                rom.Label(BandLabel(scene, i));
                Routine(scene.Bands[i].X.Place(Word(bands.PlacedX), Word(bands.Mover(i + 1)), bands.Placing));
            }

        // D1 = a row of the scene. Return in A4 who moves it. Changes A2 too.
        rom.Label("$mover");
        ReadBandTable();
        rom.Word(0x548A);
        var strip = rom.Here();
        rom.Word(0xB25A); // CMP.W (A2)+,D1
        rom.Word(0x385A); // MOVEA.W (A2)+,A4
        rom.Word(0x548A); // neither changes the flags
        rom.Branch(0x6C00, strip);
        rom.Word(0x4E75);

        if (Window != null && !BoardText && kept.HudFirst != 0 && !PageOnly)
        {
            // D1 = the index of a cell of text. Return in D0 the position of the strip it is printed on.
            rom.Label("$textX");
            rom.Instruction(0x48E7, 0x4028); // MOVEM.L D1/A2/A4,-(SP)
            rom.Instruction(0x3235, 0x1000); // MOVE.W (A5,D1.W),D1
            rom.Word(0xEE49); // LSR.W #7,D1
            rom.Instruction(0x3038, scroll.Y);
            rom.Word(0x5E40);
            rom.Word(0xE640);
            rom.Word(0xD240);
            rom.Reference(0x4EB9, "$mover");
            rom.Word(0x3014);
            rom.Instruction(0x4CDF, 0x1402);
            rom.Word(0x4E75);
        }

        SpanBands();
        video.SpanRoutine(work!.Entries, work.Planes);
    }

    // Cut the strips by the camera the next blank shows, into spans of the scroll table, and keep the column each
    // position is at as the one the plane holds.
    private void SpanBands()
    {
        bool lines = work!.LinesAnEntry == 1;
        rom.Label("$spanBands");
        rom.Instruction(0x48E7, 0x3C00); // MOVEM.L D2-D5,-(SP)
        ReadBandTable();
        rom.Instruction(0x47F8, bands.Spans);
        rom.Word(0x381A); // D4 = entries of the scroll table
        rom.Word(0x7200); // D1 = entries done
        rom.Instruction(0x3638, scroll.Y);
        rom.Word(0xE643);
        var strip = rom.Here();
        rom.Word(0x301A);
        rom.Word(0x9043); // rows from the first on screen
        rom.Word(0x385A);
        rom.Word(0x548A);
        rom.Word(0x3414);
        rom.Word(0x3A02);
        rom.Word(0xE645);
        rom.Instruction(0x3945, 2);
        if (lines)
        {
            int most = Capabilities.ScreenTiles.Height + 1;
            rom.Instruction(0x0C40, most);
            var near = rom.Branch(0x6F00);
            rom.Word(0x7000 | most);
            rom.Label(near);
            rom.Word(0xE748);
            rom.Instruction(0x3A38, scroll.Y);
            rom.Instruction(0x0245, 7);
            rom.Word(0x9045);
        }
        rom.Word(0xB044); // CMP.W D4,D0
        var fits = rom.Branch(0x6F00);
        rom.Word(0x3004);
        rom.Label(fits);
        rom.Word(0x3A00);
        rom.Word(0x9A41);
        var hidden = rom.Branch(0x6F00);
        rom.Word(0x3200);
        rom.Word(0xDA45);
        rom.Word(0x4445);
        rom.Word(0x36C5); // minus twice the entries
        rom.Word(0x4442);
        rom.Word(0x36C2);
        if (work.Planes == 2) rom.Instruction(0x36F8, scroll.Across + ScrollBytes);
        rom.Label(hidden);
        rom.Instruction(0x0C6A, Strip.Last); rom.Word(-6); // CMPI.W #last,-6(A2)
        rom.Branch(0x6600, strip);
        rom.Word(0x4253);
        rom.Instruction(0x4CDF, 0x003C);
        rom.Word(0x4E75);
    }
}
