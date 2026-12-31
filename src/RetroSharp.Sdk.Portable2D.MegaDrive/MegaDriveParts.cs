namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

// A character drawn from the drawings of its parts (SpriteParts): each distinct drawing is stored once, as hardware
// sprites of up to 4x4 tiles, and each frame number leads to the list of those it shows.
public sealed partial class Portable2DMegaDriveLowering
{
    // Large sprites, 16 on a line, and no sharing of repeated tiles: every combination drawn whole is stored again.
    private static SpriteFormTarget Forms => new(Target.Name, SpriteForm.Parts, Capabilities.SpriteCount, Capabilities.MaxSpritesPerScanline, SpritePixelsOnALine);
    private const int SpritePixelsOnALine = 256;
    // A piece of a list: its size byte, the place of its corner for each flip of each axis, and its tile.
    private const int PieceBytes = 12, ListEndBytes = 2;
    // What a place adds to the draw's coordinate so that one unsigned compare hides a sprite of any size past an edge.
    private const int PlaceBias = 31, SpriteOrigin = 128;

    private readonly List<SpriteFormChoice> forms = [];

    private readonly List<BuildReportSpriteVariants> variants = [];

    public override IEnumerable<BuildReportSection> ReportSections =>
        [.. forms.Count == 0 ? Array.Empty<BuildReportSection>() : [SpriteFormPlan.Report(forms)], .. BuildReportSpriteVariants.Section(variants)];

    // The hardware sprites a picture of the given size is cut into, as its corner and its columns and rows of tiles.
    private static IEnumerable<(int X, int Y, int Columns, int Rows)> Cut(int width, int height) =>
        from y in Enumerable.Range(0, (height + 31) / 32)
        from x in Enumerable.Range(0, (width + 31) / 32)
        select (x * 32, y * 32, Math.Min(4, (width - x * 32 + 7) / 8), Math.Min(4, (height - y * 32 + 7) / 8));

    // The rectangles of a whole frame, the same in every frame, each with its tile counted from the frame's first.
    private static IReadOnlyList<VdpPiece> WholePieces(SpriteSheet sheet)
    {
        var box = sheet.Box;
        var pieces = new List<VdpPiece>();
        int tiles = 0;
        foreach (var (x, y, columns, rows) in Cut(sheet.FrameWidth, sheet.FrameHeight))
        {
            int dx = x - box.OriginX, dy = y - box.OriginY;
            pieces.Add(new(dx, dy, SpriteDrawPlan.Mirror(box.Width, columns * 8, dx), SpriteDrawPlan.Mirror(box.Height, rows * 8, dy), columns, rows, tiles));
            tiles += columns * rows;
        }

        return pieces;
    }

    // The pieces of each frame of a character in parts, from the front: the first sprite of the table shows over the
    // next ones. Each has its tile counted from the character's first, drawing after drawing, Tiles in all.
    private static (IReadOnlyList<IReadOnlyList<VdpPiece>> Frames, int Tiles) PartsPieces(SpriteSheet sheet)
    {
        var (box, parts) = (sheet.Box, sheet.Parts!);
        int tiles = 0;
        var drawings = new List<List<((int X, int Y, int Columns, int Rows) Piece, int Tile)>>();
        foreach (var drawing in parts.Drawings)
        {
            drawings.Add([]);
            foreach (var piece in Cut(drawing.Width, drawing.Height))
            {
                drawings[^1].Add((piece, tiles));
                tiles += piece.Columns * piece.Rows;
            }
        }

        var frames = parts.Frames.Select(frame => frame.Reverse().SelectMany(place => drawings[place.Drawing].Select(drawn =>
        {
            var (x, y, columns, rows) = drawn.Piece;
            int dx = place.X + x - box.OriginX, dy = place.Y + y - box.OriginY;
            return new VdpPiece(dx, dy, SpriteDrawPlan.Mirror(box.Width, columns * 8, dx), SpriteDrawPlan.Mirror(box.Height, rows * 8, dy), columns, rows, drawn.Tile);
        })).ToArray()).ToArray();
        return (frames, tiles);
    }

    private static IReadOnlyList<SpriteFormPiece> Limits(IEnumerable<VdpPiece> frame) => [.. frame.Select(piece => new SpriteFormPiece(piece.Y, piece.Columns * 8, piece.Rows * 8))];

    private static IReadOnlyList<SdkSpriteBudgetFrame> Budget(IEnumerable<IReadOnlyList<VdpPiece>> frames, SpriteTransform flip) =>
        [.. frames.Select(frame => new SdkSpriteBudgetFrame([.. frame.Select(piece => new SdkSpriteBudgetPiece(
            flip.HasFlag(SpriteTransform.FlipY) ? piece.MirroredY : piece.Y, Height: piece.Rows * 8))]))];

    private static SpriteFormCost WholeCost(SpriteSheet sheet)
    {
        var pieces = WholePieces(sheet);
        int tiles = sheet.Frames.Count * pieces.Sum(piece => piece.Columns * piece.Rows);
        return new(SpriteForm.Whole, tiles, tiles * 32, [.. sheet.Frames.Select(_ => Limits(pieces))]);
    }

    // In parts a frame's entry of the table reaches its list with a signed word.
    private static SpriteFormCost PartsCost(SpriteSheet sheet, string? refused)
    {
        var (frames, tiles) = PartsPieces(sheet);
        int tables = frames.Count * 2 + frames.DistinctBy(frame => string.Join(' ', frame)).Sum(frame => frame.Count * PieceBytes + ListEndBytes);
        return new(SpriteForm.Parts, tiles, tiles * 32 + tables, [.. frames.Select(Limits)],
            refused ?? (tables > short.MaxValue ? $"in parts its lists of pieces take {tables} bytes, of {short.MaxValue}" : null));
    }

    // The form of each character among the sheets that has parts, by its symbol (SpriteFormPlan). draws gives the
    // entries of the table and the most sprites on a line that the program's draws take with the pieces it is given
    // for each frame of a sheet.
    private static IReadOnlyDictionary<string, SpriteFormChoice> ChooseForms(
        IReadOnlyList<SpriteSheet> sheets, bool showsTiles, Func<Func<string, IReadOnlyList<IReadOnlyList<VdpPiece>>>, (int Taken, int OnALine)> draws)
    {
        var characters = sheets.Where(sheet => sheet.Parts != null).Select(sheet => new SpriteFormCharacter(sheet, WholeCost(sheet),
            PartsCost(sheet, showsTiles ? "the program shows sprite tiles as background cells, which number the tiles of whole frames" : null))).ToArray();
        return SpriteFormPlan.Choose(Forms, characters, forms =>
        {
            var pieces = sheets.ToDictionary(sheet => sheet.Symbol, sheet => forms.GetValueOrDefault(sheet.Symbol) == SpriteForm.Parts
                ? PartsPieces(sheet).Frames : [.. Enumerable.Repeat(WholePieces(sheet), sheet.Frames.Count)]);
            var (taken, onALine) = draws(symbol => pieces[symbol]);
            return taken > Forms.Sprites ? $"in parts the program's draws take {taken} hardware sprites, of {Forms.Sprites}"
                : onALine > Forms.SpritesOnALine ? $"in parts the program's draws take {onALine} hardware sprites on a line, of {Forms.SpritesOnALine}"
                : null;
        });
    }

    // The drawings in one contiguous run of the asset, each in VDP order, and the pieces of each frame.
    private static Pattern PackParts(SpriteSheet sheet, SpriteFormCost cost, PaletteSetAssignment assignment, List<byte> tiles, SpriteOrientations orientations)
    {
        int bank = assignment.Palettes.SingleOrDefault();
        int first = bank << 13 | (tiles.Count / 32 + 1);
        foreach (var drawing in sheet.Parts!.Drawings)
        foreach (var piece in Cut(drawing.Width, drawing.Height))
        for (int col = 0; col < piece.Columns; col++)
        for (int row = 0; row < piece.Rows; row++)
            Tile(sheet, drawing.Pixels, assignment, piece.X + col * 8, piece.Y + row * 8, tiles);
        var layout = PartsPieces(sheet);
        IReadOnlyList<IReadOnlyList<VdpPiece>> frames = [.. layout.Frames.Select(frame => frame.Select(piece => piece with { Tile = first + piece.Tile }).ToArray())];
        orientations.PieceOffsetsAreSigned(sheet.Name, flip => frames.SelectMany(frame => frame).SelectMany(p => new[]
        {
            flip.HasFlag(SpriteTransform.FlipX) ? p.MirroredX : p.X,
            flip.HasFlag(SpriteTransform.FlipY) ? p.MirroredY : p.Y,
        }));
        return new(sheet.Name, sheet.SourcePath, frames.Count, 0, []) { Parts = frames, First = first, Block = layout.Tiles, TableBytes = cost.RomBytes - cost.Tiles * 32 };
    }

    // The table of a character in parts: the place of each frame's list from the table's start, and the lists.
    private void PartsData(string label, Pattern pattern)
    {
        var frames = pattern.Parts!;
        var lists = new List<byte>();
        var starts = new Dictionary<string, int>();
        void Word(int value) => lists.AddRange([(byte)(value >> 8), (byte)value]);
        var table = frames.Select(frame =>
        {
            var key = string.Join(' ', frame);
            if (starts.TryGetValue(key, out int start)) return start;
            starts.Add(key, start = frames.Count * 2 + lists.Count);
            foreach (var p in frame)
            {
                Word((p.Columns - 1) << 10 | (p.Rows - 1) << 8);
                foreach (int place in (int[])[p.X, p.MirroredX, p.Y, p.MirroredY]) Word(place + PlaceBias);
                Word(p.Tile);
            }
            Word(0xFF00);
            return start;
        }).ToArray();
        int bytes = frames.Count * 2 + lists.Count;
        if (bytes != pattern.TableBytes) throw new Core.InternalCompilerError($"The piece lists of '{pattern.Name}' take {bytes} bytes, and the build report says {pattern.TableBytes}.");
        rom.AlignWord();
        rom.Label(label);
        rom.Data([.. table.SelectMany(start => (byte[])[(byte)(start >> 8), (byte)start]), .. lists]);
    }

    // The draw of a character in parts, once A0 is at its sprites, all hidden, and D0 holds a frame it has: a loop over
    // the frame's list, which writes each piece that shows and leaves the others hidden.
    private void DrawParts(M68kOperands operands, SpriteDraw draw, string done)
    {
        rom.Word(0xD040); // ADD.W D0,D0
        rom.Reference(0x45F9, PartsLabel(draw.SpriteId)); // LEA table,A2
        rom.Instruction(0x3032, 0); // MOVE.W (A2,D0.W),D0
        rom.Word(0xD4C0); // ADDA.W D0,A2
        rom.Word(0x7000);
        // A3 and A4 choose each axis' place: 0, or 2 for the mirrored one.
        Flip(4, 0x0800, 3);
        if (draw.FlipY is not null) Flip(5, 0x1000, 4);
        if (effects.Asks(draw)) Recolor(operands, draw);
        rom.Word(0x3240); // keep flips and effect in A1
        var loop = rom.Here();
        rom.Word(0x4A12); // TST.B (A2)
        rom.Branch(0x6B00, done);
        var next = rom.NewLabel("clipped");
        Axis(1, 3, 2, 256, 6);
        Axis(2, draw.FlipY is not null ? 4 : 0, 6, 224, 0);
        rom.Instruction(0x1152, 2); // MOVE.B (A2),2(A0)
        rom.Word(0x3009); // MOVE.W A1,D0
        rom.Instruction(0xD06A, 10); // ADD.W 10(A2),D0
        rom.Instruction(0x3140, 4);
        rom.Label(next);
        rom.Instruction(0x45EA, PieceBytes); // LEA 12(A2),A2
        rom.Word(0x5088); // ADDQ.L #8,A0
        rom.Branch(0x6000, loop);

        void Flip(int slot, int mask, int selector)
        {
            rom.Word(0x91C8 | selector << 9 | selector); // SUBA.L An,An
            operands.Byte(slot, 1);
            rom.Word(0x4A01);
            var unchanged = rom.Branch(0x6700);
            rom.Instruction(0x0040, mask);
            rom.Word(0x5448 | selector); // ADDQ.W #2,An
            rom.Label(unchanged);
        }

        void Axis(int slot, int selector, int places, int limit, int dest)
        {
            operands.Word(slot, 0);
            if (selector == 0) rom.Instruction(0xD06A, places); // ADD.W places(A2),D0
            else rom.Instruction(0xD072, 0x8000 | selector << 12 | places); // ADD.W places(A2,An.W),D0
            rom.Instruction(0x0C40, limit + PlaceBias);
            rom.Branch(0x6400, next);
            rom.Instruction(0x0640, SpriteOrigin - PlaceBias);
            rom.Instruction(0x3140, dest);
        }
    }

    private static string PartsLabel(string sprite) => "$parts." + sprite;
}
