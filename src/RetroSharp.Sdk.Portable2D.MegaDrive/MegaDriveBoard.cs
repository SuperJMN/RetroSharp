namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering
{
    private bool BoardText => plans.Setup.QueuesBoardText(Capabilities);
    private bool Board => !plans.Setup.PlacedTiles.IsEmpty;
    private SdkRuntimeTilemapSets cellWrites = null!;
    private bool scrollsBoard;
    private RamField boardX, boardY;
    private readonly List<int> boardCells = [];

    private void RequireBoard(FunctionCall call)
    {
        if (room != null || setup.Strip != null)
            throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkTargetUnsupported,
                "Mega Drive Tilemap calls require a screen without a scene. Use Scene.SetTile or Camera instead.");
    }

    private static PaletteRgb Gray(int tone)
    {
        byte channel = (byte)(255 - tone * 85);
        return new(channel, channel, channel);
    }

    private IEnumerable<PaletteRgb> BoardInk() => setup.Palettes.GetValueOrDefault((PaletteKind.Background, 0), [0, 1, 2, 3])
        .Skip(1).Select(Gray);

    private IEnumerable<(int Bank, int Entry, int Tone)> LogicalColors()
    {
        foreach (var ((kind, slot), tones) in setup.Palettes)
        {
            int bank = kind == PaletteKind.Background ? 0 : 1;
            for (int i = bank; i < tones.Count; i++)
                yield return (bank, slot * SdkLogicalPalette.ToneCount + i, tones[i]);
        }
    }

    private void ApplyPalettes(PalettePlan palette, byte[] colors)
    {
        foreach (var (bank, entry, tone) in LogicalColors())
            if (palette.Palettes.SingleOrDefault(p => p.Index == bank)?.HardwareColors[entry] == null)
                MegaDriveRoom.WriteColor(colors, 32 * bank + 2 * entry, TargetColorPalette.Rgb333.Identity(Gray(tone)));
    }

    private void PackBoard(PaletteSetAssignment palette, List<byte> tiles)
    {
        boardCells.Clear();
        boardCells.Add(0);
        AddCells(palette.Palettes.Single() << 13 | (tiles.Count / 32 + 1), BuiltinTilePatterns.Count - 1);
        tiles.AddRange(Vdp.BuiltinPatterns([0, .. BoardInk().Select(color => palette.EntryFor(color).Entry)]));
    }

    private void AddCells(int first, int count) => boardCells.AddRange(Enumerable.Range(first, count));

    private void BootBoard()
    {
        int count = setup.Cells.Keys.DefaultIfEmpty(-1).Max() + 1;
        count = Math.Max(count, setup.GlyphsOnBoard.Keys.DefaultIfEmpty(-1).Max() + 1);
        if (count == 0) return;
        var cells = new int[count];
        foreach (var (position, tile) in setup.Cells) cells[position] = boardCells.ElementAtOrDefault(tile);
        foreach (var (position, glyph) in setup.GlyphsOnBoard)
            cells[position] = (attributes & 0x7FFF) | Math.Max(1, glyph);
        video.Write(Vdp.PlaneA);
        rom.Reference(0x45F9, Codes(cells));
        video.Copy(cells.Length * 2);
    }

    private void WriteCells(FunctionCall call, M68kOperands input)
    {
        RequireBoard(call);
        var site = reader.Site(call);
        foreach (var set in cellWrites.RuntimeSets(call, site, program.ProgramIndex.Functions,
                     program.ResourceDeclarations, cellWrites.IsSetupWrite(site)))
        {
            if (ReferenceEquals(set, call))
            {
                SdkRuntimeTilemapSets.Validate(call, 32, program.TargetIntrinsics, 1);
                video.QueueCell(() => input.Word(0, 1), () => input.Word(1, 0), () =>
                {
                    ReplacePrint();
                    input.Word(2, 0);
                    rom.Instruction(0x0240, 255);
                    rom.Word(0xD040);
                    rom.Reference(0x45F9, Codes([.. boardCells, .. new int[256 - boardCells.Count]]));
                    rom.Instruction(0x3032, 0); // MOVE.W (A2,D0.W),D0
                });
            }
            else
            {
                var cell = set.Parameters.Select(arg => SdkCallReader.IntegerValue(arg)!.Value).ToArray();
                video.QueueCell(() => rom.Instruction(0x323C, cell[0]), () => rom.Instruction(0x303C, cell[1]),
                    () => { ReplacePrint(); rom.Instruction(0x303C, boardCells.ElementAtOrDefault(cell[2])); });
            }
        }
    }

    // A program with pages buffers prints until it knows the destination at the frame boundary.
    // The queued command is still in D0. Cancel an earlier board print at this cell only.
    private void ReplacePrint()
    {
        if (!Covers || kept.PageHudFirst == 0) return;
        var slots = new int[32 * kept.HudTop];
        for (int i = 0; i < kept.PageHudFirst; i++)
        {
            var (x, y) = kept.Cells[i];
            slots[y * 32 + x] = windowRam.Wanted + 2 * i;
        }
        rom.Instruction(0x0838, 0); rom.Word(page.State);
        var skip = rom.Branch(0x6600);
        rom.Instruction(0x0240, 0x7FF);
        rom.Instruction(0x0C40, slots.Length * 2);
        rom.Branch(0x6400, skip);
        rom.Reference(0x45F9, Codes(slots));
        rom.Instruction(0x3032, 0);
        rom.Branch(0x6700, skip);
        rom.Word(0x3440); // MOVEA.W D0,A2
        rom.Word(0x4252); // CLR.W (A2)
        rom.Label(skip);
    }
}
