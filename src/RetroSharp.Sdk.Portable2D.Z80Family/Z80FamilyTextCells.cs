namespace RetroSharp.Sdk.Portable2D.Z80Family;

using System.Numerics;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Where a Z80-family target keeps the cells of its run-time Text.Print calls (<see cref="SdkKeptCells"/>): at
/// <see cref="Changed"/> the ranges of the cells that changed (#4730), the playfield's and then the HUD's, each the
/// address past its last changed cell, which has 0 in its high byte while the range holds none, as the boot's RAM clear
/// leaves it, and its first changed cell's address; at <see cref="Cursor"/> the address of the cell the next walk
/// starts at; and from <see cref="Cells"/> two bytes a cell, its tile and whether it changed, with room for every
/// cell of the target's screen, which the kept cells are among.
/// <paramref name="PendingWorld"/> is the byte that holds 0 unless a scene activation is pending, the one
/// Scene.IsActivating reads, in a program that activates scenes; null in one that does not. <paramref name="HudCellZero"/>
/// is the place of the HUD's top-left cell in a map of the HUD's own, the Game Boy's window map (#1225), where the HUD's
/// rows follow each other as the background's do; null on a target whose HUD is the background's last rows.
/// <paramref name="HudSprites"/>, where the HUD is drawn with sprites from its kept cells (#3241), is the byte that says
/// it is drawn, which a print to the HUD's cells sets to 0 (#4515); the HUD's cells lie in no tilemap, so the frame
/// boundary moves none of them into the queue, and such a print leaves <see cref="Changed"/> as it is (#4517): the
/// byte is the HUD's own, which its draw sets and clears too.
/// Null where the HUD is not drawn with sprites. A program that keeps no cell has no address for the first three.
/// </summary>
public sealed record Z80FamilyTextCellLayout(ushort? ChangedAddress, ushort? CursorAddress, ushort? CellsAddress, ushort? PendingWorld, ushort? HudCellZero, ushort? HudSprites = null)
{
    public ushort Changed => ChangedAddress ?? throw Absent(nameof(Changed));

    public ushort Cursor => CursorAddress ?? throw Absent(nameof(Cursor));

    public ushort Cells => CellsAddress ?? throw Absent(nameof(Cells));

    private static InternalCompilerError Absent(string name) =>
        new($"The run-time text routines read {name}, whose RAM a program that keeps no cell reserves none for.");

    /// <summary>The spare page a program that sets its background's page prints on; null in a program that does not.</summary>
    public Z80FamilyTextPage? Page { get; init; }
}

/// <summary>
/// The RAM block a Z80-family target reserves for the run-time text cells through its allocator: the ranges of the
/// cells that changed, the playfield's and the HUD's, four bytes each (#4730), the address of the cell the next feed
/// starts at (#3269), then two bytes a cell, its tile and whether it changed (#3233); the layout
/// <see cref="Z80FamilyTextCellLayout"/> reads.
/// </summary>
public sealed class Z80FamilyTextCellsBlock(RamBlockFields ram, int cells) : RamBlock(ram), IRamBlock
{
    public static string Name => "text_cells";

    public RamField Changed { get; } = ram.Field(8, "text cells");

    public RamField Cursor { get; } = ram.Field(2, "text cells");

    public RamField Cells { get; } = ram.Field(cells * SdkKeptCells.CellBytes, "text cells");

    /// <summary>The block of <paramref name="cells"/> cells; none in a program that keeps no cell.</summary>
    public static Z80FamilyTextCellsBlock? Reserve(IZ80FamilyRamAllocator ram, int cells) =>
        cells <= 0 ? null : ram.Reserve(fields => new Z80FamilyTextCellsBlock(fields, cells));
}

/// <summary>
/// The background's spare page (ScenePage, #3705), as the run-time prints find it: cells each
/// <paramref name="Offset"/> bytes past the place its screen cell has in the scrolled background's map, below the
/// place of every HUD cell in a map of the HUD's own. <paramref name="State"/> is the byte whose bit 0 is set while
/// the screen cells' writes land on the spare page.
/// </summary>
public sealed record Z80FamilyTextPage(ushort State, ushort Offset)
{
    /// <summary>
    /// On a target whose camera may write a column over some of its rows only: with A = a row, emits the jump to the label
    /// when the column leaves it as it was, and keeps BC. Null where a column takes every row.
    /// </summary>
    public Action<string>? EmitJumpIfRowStays { get; init; }

    /// <summary>
    /// On a target whose page is a map of its own, which takes its writes unseen and is blanked through the queue: two
    /// bytes, where in the table of the kept cells' places the blanking of the page has got to, with 0 in the high
    /// byte when none is under way. Null on a target that blanks its page itself.
    /// </summary>
    public ushort? Erase { get; init; }

    /// <summary>
    /// On a target whose page is the scrolled background's own map, written over it (#3746): the byte that holds 1
    /// while that map shows the page, whole, 0 while it shows the scrolled background and another value while the page
    /// it shows waits to be blanked. The feed moves the cells outside the HUD only while it equals bit 0 of
    /// <see cref="State"/>, so a print waits for the screen it was made for. Null on a target whose page is a map of
    /// its own.
    /// </summary>
    public ushort? Shown { get; init; }

    /// <summary>
    /// On such a target, where the kept cells outside the HUD are copied while the page takes the writes (#3971), two
    /// bytes a cell, and the byte that is nonzero once a print wrote a scene cell outside the HUD (#4788): the scene's
    /// prints, which come back with it. Null when the target has no room for the copy.
    /// </summary>
    public Z80FamilyScenePrints? ScenePrints { get; init; }

    /// <summary>
    /// On such a target, when its page may show over a band of the screen's rows, whose cells are the scrolled
    /// background's own under the scroll (#4012): the label of the target's routine that places a cell outside the
    /// HUD as the feed moves it. HL = the place the cell has in the map shown from its first cell: HL = its place as
    /// the map shows it now, with carry clear, or carry set for a cell the page does not hold, whose write is dropped.
    /// It keeps BC. Null on a target whose page always shows the map from its first cell.
    /// </summary>
    public string? Place { get; init; }

    /// <summary>
    /// On such a target, when its page may take the HUD's rows of that map too (#4290): the byte that is not 0 while
    /// those rows are the page's. The feed then moves no HUD cell, which stays changed: the target writes the HUD's
    /// rows again, whole, from the kept cells (<see cref="Z80FamilyTextCells.EmitStageHudRowCall"/>) before it clears
    /// the byte, and where it does so a row a frame the map shows neither screen meanwhile
    /// (<see cref="Shown"/>), so the feed's walks go on and move a cell printed after its row was written. Null
    /// where the page never takes the HUD's rows, or the HUD is not in that map.
    /// </summary>
    public ushort? HudHeld { get; init; }
}

/// <summary>
/// Where a target whose page shares the scrolled background's map holds the scene's playfield prints while the page
/// takes the writes (<paramref name="Saved"/>, two bytes a cell, #3971) and the byte that is nonzero once a print
/// wrote a kept cell of the scene outside the HUD (<paramref name="Active"/>, #4788), cleared by boot's RAM clear and
/// by a scene activation's discard so idle scrolls, row staging and page switches skip scanning empty scene cells.
/// </summary>
public sealed record Z80FamilyScenePrints(ushort Saved, ushort Active);

/// <summary>
/// The run-time Text.Print of the family (#3233), built on its tilemap queue (<see cref="Z80FamilyCellWriteQueue"/>): a
/// print copies its glyphs' tiles into the cells the build keeps for it and marks them changed, without writing video
/// memory or waiting, so a later print to the same cells replaces what is pending there and nothing can overflow, and
/// widens the range of the changed cells they are in, the playfield's or the HUD's, to hold them (#4730), once a
/// print at a constant position and once a run at another; the frame boundary, before it waits for the vertical
/// blank, walks those ranges once around from where its last walk stopped, and not the other kept cells, and moves
/// each changed one into the queue while the queue has room, so the queue's drain writes them in the
/// vertical blank the boundary waits for, its capacity each frame, never meets a full queue, and every changed cell
/// shows within its share of frames even when a print longer than a frame's writes is made on every frame (#3269). A
/// program that never waits for a frame moves them all as each print makes them, and the queue writes each in the next
/// vertical blank. A run-time tilemap write to a kept cell after a print to it is
/// the last, so it drops what the print left pending there (<see cref="EmitDropCall"/>). A print at a constant position
/// copies to the first kept cell the build computes; one whose column or row is not a constant finds it at run time,
/// by its row's entry in the table the drop reads, and drops its cells past the screen's edge (#3264). A print
/// (<see cref="SdkTextPrintEmission"/>) copies its constant text at the print, a run of it between its numbers at a time, and
/// a number's cells where the sink writes them, each through the placement a print at a column that is not a constant
/// takes, with the tile of its code in the font's table of number glyphs (#3235). A scene activation replaces the
/// screen (#3293) but the HUD's rows, which it leaves as they are (#4121): the cells a print left changed outside the
/// HUD when it begins belong to the screen it replaces and go with the queue (<see cref="EmitDiscard"/>), the HUD's
/// keep what they have pending, and while it is pending the feed moves nothing, so a print made then shows once the
/// new scene does. In a program that sets its background's
/// page (<see cref="Z80FamilyTextPage"/>, #3705) the feed places a cell outside the HUD on the spare page while the
/// page takes the writes, so a print shows on the page the program names when the frame boundary places it; the call
/// that sends the writes back to the scrolled background drops the cells still changed, which were the spare page's
/// (<see cref="EmitDropPagePrints"/>), and the feeds after the page stops showing (<see cref="EmitErasePage"/>) blank
/// the page's cells that a print can have written, the kept cells outside the HUD, before they move any cell, so the
/// page shows blank the next time and its prints follow the blanking in the queue. On a target whose page is the
/// scrolled background's own map (<see cref="Z80FamilyTextPage.Shown"/>, #3746) a cell's place is the same on both,
/// the target blanks the page itself, and the feed moves the cells outside the HUD only while the map shows the
/// screen the writes are for. There the page's prints would leave their tiles in the cells of the scene's, so the
/// cells outside the HUD are the scene's until the writes go to the page, which copies them away and starts with none
/// (<see cref="EmitKeepScenePrints"/>), and the scene's again once the writes go back (<see cref="EmitDropPagePrints"/>);
/// a cell's second byte says in its bit 1 that a print wrote it, so what writes a row of the scene again patches those
/// into the staged row (<see cref="EmitPatchRowPrintsCall"/>), and what writes over a cell's place after the print forgets it: a
/// run-time tilemap write and the redraw of a collected or changed cell (<see cref="EmitDropCall"/>), and a camera
/// that writes a column or a row over it (<see cref="EmitForgetColumnCall"/>, <see cref="EmitForgetRowCall"/>), which
/// takes no step while the page takes the writes, so the cells it finds are the scene's. Where such a page may show
/// over a band of rows, the scrolled background's own under the scroll, the target places each cell the feed moves
/// (<see cref="Z80FamilyTextPage.Place"/>, #4012). Where the page may cover the HUD's rows too (#4281), the kept cells
/// copy the HUD's for the page (<see cref="SdkKeptCells.PageHudFirst"/>), cells outside the HUD that every path above
/// treats as such, and a Text.Print at a HUD row, not a Hud.Print, writes the copy while the page takes the prints and
/// covers the HUD (<see cref="PagesHud"/>). Where the HUD's rows are the scrolled background's own and the page takes
/// them (<see cref="Z80FamilyTextPage.HudHeld"/>, #4290), the HUD's cells wait meanwhile, and the target gets each of
/// the HUD's rows back from them (<see cref="EmitStageHudRowCall"/>).
/// </summary>
public sealed class Z80FamilyTextCells(
    IZ80FamilyCodeBuilder builder,
    Z80FamilyCellWriteQueueLayout queueLayout,
    Action emitQueueDiscard,
    Action emitQueueCall,
    Z80FamilyTextCellLayout layout,
    SdkKeptCells kept,
    bool waitsForFrames,
    SdkTextPrinting printing)
{
    private const string AtLabel = "text_at";
    private const string AtPageLabel = "text_at_page";
    private const string KeepLabel = "text_keep";
    private const string PutLabel = "text_put";
    private const string MarkLabel = "text_mark";
    private const string ChangedLabel = "text_changed";
    private const string FromLabel = "text_from";
    private const string ToLabel = "text_to";
    private const string FeedLabel = "text_feed";
    private const string WalkLabel = "text_walk";
    private const string DropLabel = "text_drop";
    private const string PlacesLabel = "text_places";
    private const string RowsLabel = "text_rows";
    private const string CellLabel = "text_cell";
    private const string NumbersLabel = "text_numbers";
    private const string CharsLabel = "text_chars";
    private const string BlankCharLabel = "text_char_blank";
    private const string PatchRowLabel = "text_patch_row";
    private const string HudRowLabel = "text_hud_row";
    private const string ForgetRowLabel = "text_forget_row";
    private const string ForgetColumnLabel = "text_forget_column";
    private const string KeepSceneLabel = "text_keep_scene";
    private const string DropPageLabel = "text_drop_page";

    // A kept cell's second byte: it changed, and a print wrote it, which only the cells outside the HUD are asked.
    private const byte Changed = 1;
    private const byte Printed = 2;

    // The bits of the page's state (ScenePage) while it takes the prints and covers the HUD's rows (#4281).
    private const byte HudPageState = 1 | 4;

    private readonly SdkTextPrintEmission prints = new(printing.Functions, printing.Resources);

    private bool recorded;

    private IZ80FamilyCodeBuilder Builder => builder;

    /// <summary>Whether the program prints at run time.</summary>
    public bool IsUsed => kept.Cells.Count != 0;

    // The kept cells the frame boundary moves into the tilemap queue, the first ones: all of them, but the HUD's when it
    // is drawn with sprites (#3241).
    private int Placed => layout.HudSprites is not null ? kept.HudFirst : kept.Cells.Count;

    /// <summary>
    /// Emits the start, each part and the call of a call that passes text to a sink through <paramref name="emit"/>,
    /// knowing which it emits when the call is a print (<see cref="SdkTextPrintEmission"/>, #3404).
    /// </summary>
    public void EmitTextSinkCall(TextSinkCallSyntax call, Action emit) => prints.Emit(call, emit);

    /// <summary>
    /// Lowers a runtime resource-declaration call: first any print/digit part via <see cref="Emit"/>, then each runtime
    /// <c>Tilemap.Set</c> expansion via <paramref name="sets"/>. Shared by every Z80-family target.
    /// </summary>
    public void EmitResourceDeclarationCall(
        Z80FamilyTilemapSetEmitter sets,
        FunctionCall call,
        Sdk2DCallSite site,
        IZ80FamilyExpressionEmitter expressions)
    {
        var inSetup = expressions.IsSetupPosition;
        Emit(call, site, inSetup, expressions);

        foreach (var set in printing.Sets.RuntimeSets(call, site, printing.Functions, printing.Resources, inSetup))
        {
            sets.EmitSet(set, expressions);
        }
    }

    /// <summary>
    /// Emits <paramref name="call"/> when it is a call of the print being emitted (<see cref="SdkTextPrintEmission"/>):
    /// the print itself when it writes its cells at run time, and a digit of one of its numbers; any other call, and any
    /// other part of a print, emits nothing. <paramref name="site"/> is the copy of the call (<see cref="Sdk2DCallSite"/>).
    /// </summary>
    public void Emit(FunctionCall call, Sdk2DCallSite site, bool inSetupPosition, IZ80FamilyExpressionEmitter core)
    {
        prints.Read(call, out var print, out var digit, out var hud);
        if (print is not null && printing.Sets.IsRuntimePrint(print, site, inSetupPosition))
        {
            EmitPrint(print, printing.Plan.RuntimePrint(print), hud, core);
        }

        // A digit goes through the placement, which the build has when it keeps a cell: the kept cells cover every cell
        // of every run-time print that may show, numbers included, so with none no digit can show.
        if (digit is { } number && IsUsed)
        {
            EmitDigit(call, number.Begin, number.Offset, number.Width, number.IsAscii, hud, core);
        }
    }

    // The run-time print of the calls: the tiles of its constant text the screen shows go to their kept cells, a run
    // between its numbers at a time, and the first print emitted records the kept cells in the build report's compiler
    // storage, at the print. A column or row that is not a constant is evaluated by core as the word it is, for each run,
    // which the routine reads whole. A Text.Print, not a Hud.Print (hud), at a HUD row writes the page's copy of the
    // HUD's cells while the page takes the prints and covers the HUD (PagesHud).
    private void EmitPrint(SdkTextPrint calls, SdkStaticSetupStep.PrintText print, bool hud, IZ80FamilyExpressionEmitter core)
    {
        Record(print, core);
        var runs = printing.Glyphs.Copied(print, kept.Screen).ToList();
        var markedOnce = print is { X: not null, Y: not null } && !(runs is [var only] && only.Tiles.Length == SdkTextPrints.Visible(print, kept.Screen).Count());
        foreach (var (offset, tiles) in runs)
        {
            if (print is not { X: not null, Y: not null })
            {
                EmitPosition(calls.Begin, offset, cell: null, core);
            }

            // HL = the tiles, here between a jump over them and the copy; at a constant position DE = the first kept
            // cell and B = the cells, else A = the characters, for the routine that finds them. The routine reads the
            // tiles in the bank the call is made from, so the run stays in the bank its tiles lie in (#4312).
            Builder.InOneBank("a print's tiles and the copy that reads them", () =>
            {
                var label = Builder.CreateLabel("text_tiles");
                var copy = Builder.CreateLabel("text_copy");
                Builder.JumpAbsolute(0xC3, copy); // JP: over up to 255 tiles
                Builder.Label(label);
                Builder.Emit([.. tiles.Select(tile => checked((byte)tile))]);
                Builder.Label(copy);
                Builder.LoadHl(label);
                if (print is { X: { } column, Y: { } row })
                {
                    EmitConstantCellToDe(column + offset, row, hud);
                    Builder.Emit(0x06, checked((byte)tiles.Length)); // LD B,n
                    Builder.JumpAbsolute(0xCD, markedOnce ? PutLabel : KeepLabel); // CALL
                }
                else
                {
                    Builder.LoadAImmediate(checked((byte)tiles.Length));
                    Builder.JumpAbsolute(0xCD, At(hud)); // CALL
                }
            });
        }

        if (markedOnce)
        {
            EmitConstantMark(print, hud);
        }

        if (!waitsForFrames)
        {
            EmitFeedCall();
        }
    }

    // A print at a constant position that shows more than one run's cells marks them once, from the first to the last,
    // those its runs copied and those its numbers' digits wrote before it, as the range they are in holds them
    // (text_mark); a print whose one run is all it shows, or whose column or row is not a constant, marks each run as it
    // places it (text_keep).
    private void EmitConstantMark(SdkStaticSetupStep.PrintText print, bool hud)
    {
        if (print is not { Y: { } row } || SdkTextPrints.Visible(print, kept.Screen).Select(cell => cell.Column).ToList() is not { Count: > 0 } columns)
        {
            return;
        }

        if (PagesHud && !hud && row >= kept.HudTop)
        {
            // The cells may be the page's copy of the HUD's, as the copy found them.
            EmitConstantCellToDe(columns.Min(), row, hud);
            Builder.Emit(0x42, 0x4B); // LD B,D; LD C,E
            EmitConstantCellToDe(columns.Max(), row, hud);
            Builder.Emit(0x13, 0x13); // INC DE; INC DE
        }
        else
        {
            Builder.LoadBc(checked((ushort)(layout.Cells + (kept.Slot(columns.Min(), row) * SdkKeptCells.CellBytes))));
            Builder.LoadDe(checked((ushort)(layout.Cells + ((kept.Slot(columns.Max(), row) + 1) * SdkKeptCells.CellBytes))));
        }

        Builder.JumpAbsolute(0xCD, MarkLabel); // CALL
    }

    // A cell of a dynamic run of the print begin starts, whose first cell is offset cells into the print: the tile of its
    // code, in the font's table of number glyphs (or clamped into the font's trimmed ASCII table when isAscii is true), goes
    // to its cell's kept cell, through the placement a print at a column that is not a constant takes, which drops a cell
    // past the screen's edge. The print that closes the run feeds its cells in a program that never waits for a frame.
    private void EmitDigit(FunctionCall digit, FunctionCall begin, int offset, int width, bool isAscii, bool hud, IZ80FamilyExpressionEmitter core)
    {
        var font = printing.Plan.PrintFont(begin);
        var direct = width > 0
            && SdkTextPrint.Position(begin.Parameters.ElementAt(1)) is { } column
            && SdkTextPrint.Position(begin.Parameters.ElementAt(2)) is { } row
            && row >= 0 && row < kept.Screen.Height
            && column + offset >= 0 && column + offset + width <= kept.Screen.Width
                ? (Column: column, Row: row)
                : ((int Column, int Row)?)null;

        if (direct is { } at)
        {
            core.EmitSourceWordExpressionToDe(digit.Parameters.ElementAt(0));
            Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
            Builder.Emit(0x29); // ADD HL,HL: two bytes per kept cell
            EmitConstantCellToDe(at.Column + offset, at.Row, hud);
            Builder.AddHlDe();
            Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L: kept cell address
            core.PushTemporaryDe();
        }
        else
        {
            EmitPosition(begin, offset, digit.Parameters.ElementAt(0), core);
            core.PushTemporaryDe();
            core.PushTemporaryBc();
        }

        core.EmitSourceWordExpressionToDe(digit.Parameters.ElementAt(1));
        if (isAscii)
        {
            var tables = printing.Glyphs.AsciiTables.ToList();
            var tableIndex = tables.FindIndex(entry => entry.Font == font);
            if (tableIndex < 0 || tables[tableIndex].Count == 0)
            {
                Builder.LoadHl(BlankCharLabel);
            }
            else
            {
                var table = tables[tableIndex];
                var clamp = Builder.CreateLabel("text_char_clamp");
                var ready = Builder.CreateLabel("text_char_ready");
                Builder.LoadAFromE();
                Builder.SubtractAImmediate(table.FirstCode);
                Builder.JumpRelative(0x38, clamp); // JR C: byte < FirstCode (including 0)
                Builder.CompareImmediate(table.Count);
                Builder.JumpRelative(0x38, ready); // JR C: (byte - FirstCode) < Count
                Builder.Label(clamp);
                Builder.LoadAImmediate(table.Count); // trailing blank tile entry
                Builder.Label(ready);
                Builder.LoadEFromA();
                Builder.LoadDImmediate(0);
                Builder.LoadHl($"{CharsLabel}_{tableIndex}");
                Builder.AddHlDe(); // HL = the clamped ASCII byte's tile
            }
        }
        else
        {
            var table = printing.Glyphs.NumberTiles.Select(tiles => tiles.Font).ToList().IndexOf(font);
            Builder.LoadHl($"{NumbersLabel}_{table}");
            Builder.AddHlDe(); // HL = the code's tile
        }

        if (direct is not null)
        {
            core.PopTemporaryDe();
            Builder.Emit(0x06, 0x01); // LD B,1
            Builder.JumpAbsolute(0xCD, PutLabel); // CALL: its print marks it
        }
        else
        {
            core.PopTemporaryBc();
            core.PopTemporaryDe();
            Builder.LoadAImmediate(1);
            Builder.JumpAbsolute(0xCD, At(hud)); // CALL
        }
    }

    // DE = the kept cell at constant (column, row), redirecting to the page's copy of the HUD's rows when PagesHud
    // applies (#4281). Preserves HL; clobbers A when PagesHud redirects.
    private void EmitConstantCellToDe(int column, int row, bool hud)
    {
        var cell = layout.Cells + (kept.Slot(column, row) * SdkKeptCells.CellBytes);
        Builder.LoadDe(checked((ushort)cell));
        if (PagesHud && !hud && row >= kept.HudTop)
        {
            var keep = Builder.CreateLabel("text_hud_keep");
            EmitJumpUnlessHudPage(keep);
            Builder.LoadDe(checked((ushort)(cell - (kept.PageHudCells * SdkKeptCells.CellBytes))));
            Builder.Label(keep);
        }
    }

    // The routine that places a print at run time: a Hud.Print's (hud) writes the HUD's cells, any other's the page's
    // copy of them at a HUD row while the page takes the prints and covers the HUD (PagesHud).
    private string At(bool hud) => PagesHud && !hud ? AtPageLabel : AtLabel;

    /// <summary>
    /// Whether the page may cover the HUD's rows too (#4281): the program prints on its page and the kept cells copy
    /// the HUD's for it (<see cref="SdkKeptCells.PageHudFirst"/>).
    /// </summary>
    private bool PagesHud => PrintsOnPage && kept.PageHudCells != 0;

    // JR NZ to other unless the page takes the prints and covers the HUD's rows. Clobbers A.
    private void EmitJumpUnlessHudPage(string other)
    {
        Builder.LoadA(layout.Page!.State);
        Builder.AndImmediate(HudPageState);
        Builder.CompareImmediate(HudPageState);
        Builder.JumpRelative(0x20, other); // JR NZ
    }

    // DE = the column of the print begin starts plus offset and, for a digit, its cell, BC = its row: words, as the
    // placement reads them.
    private void EmitPosition(FunctionCall begin, int offset, ExpressionSyntax? cell, IZ80FamilyExpressionEmitter core)
    {
        var builder = Builder;
        if (cell is not null)
        {
            core.EmitSourceWordExpressionToDe(cell);
            core.PushTemporaryDe();
        }

        core.EmitSourceWordExpressionToDe(begin.Parameters.ElementAt(1));
        builder.LoadHl(checked((ushort)offset));
        builder.AddHlDe();
        if (cell is not null)
        {
            core.PopTemporaryDe();
            builder.AddHlDe();
        }

        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        core.PushTemporaryDe();
        core.EmitSourceWordExpressionToDe(begin.Parameters.ElementAt(2));
        builder.LoadBcFromDe();
        core.PopTemporaryDe();
    }

    // The first print emitted records the kept cells in the build report's compiler storage, at the print.
    private void Record(SdkStaticSetupStep.PrintText print, IZ80FamilyExpressionEmitter core)
    {
        if (!recorded && IsUsed)
        {
            recorded = true;
            core.StorageRecorder.Record(
                layout.Cells - layout.Changed + (kept.Cells.Count * SdkKeptCells.CellBytes), // the range and the cursor too
                layout.Changed,
                print.InvocationName,
                kept.Description,
                print.Span);
        }
    }

    /// <summary>
    /// At a scene activation's start: the queued writes go, and the kept cells outside the HUD are no longer changed,
    /// while the HUD's, whose rows the activation leaves as they are (#4121), keep what they have pending, which the
    /// feed, waiting while the activation is pending, writes once it ends. The queue holds no HUD cell then: the feed
    /// fills it just before the frame wait's drain empties it. A blanking of the spare page under way
    /// (<see cref="EmitErasePage"/>), whose queued writes went too, starts over. The cursor stays, and so do the ranges
    /// of the changed cells, since they only have to hold every changed cell, a walk that finds no changed cell in them
    /// empties them, and any cursor starts a walk. Clobbers A, and in a program that prints at run time BC and HL.
    /// </summary>
    public void EmitDiscard()
    {
        emitQueueDiscard();
        if (ErasesPage)
        {
            // A blanking of the spare page under way may have had writes in the queue: it starts over.
            var none = Builder.CreateLabel("text_discard_blanking");
            Builder.LoadA(checked((ushort)(layout.Page!.Erase!.Value + 1)));
            Builder.OrAFromA();
            Builder.JumpRelative(0x28, none); // JR Z
            EmitErasePage();
            Builder.Label(none);
        }

        if (!IsUsed)
        {
            return;
        }

        // HL = the first kept cell's changed byte, then each in turn before the HUD's: they become 0.
        Builder.LoadHl(checked((ushort)(layout.Cells + 1)));
        EmitMark(0, kept.HudFirst);
        if (HoldsScenePrints)
        {
            Builder.XorA();
            Builder.StoreA(layout.Page!.ScenePrints!.Active);
        }
    }

    /// <summary>
    /// At boot, after the RAM clear, in a program with a HUD in the background's last rows (#3236): every HUD cell has
    /// changed, so the first frames draw the HUD's rows whole over the scene, the blank background where nothing is
    /// printed, and every activation leaves them so (#4121). A HUD in a map of its own, which no scene draws, needs
    /// none. Clobbers A, BC, DE and HL.
    /// </summary>
    public void EmitHudStart()
    {
        if (Placed > kept.HudFirst)
        {
            Builder.LoadHl(checked((ushort)(layout.Cells + 1 + (kept.HudFirst * SdkKeptCells.CellBytes))));
            EmitMark(1, kept.Cells.Count - kept.HudFirst);
            EmitChangedCall(kept.HudFirst, Placed);
        }
    }

    // The kept cells from slot first to slot end, past the last, all the HUD's or none, may have changed: the range they
    // are in holds them. Clobbers A, BC, DE and HL.
    private void EmitChangedCall(int first, int end)
    {
        Builder.LoadHl(first >= kept.HudFirst && HasHudRange ? HudRange : PlayfieldRange);
        Builder.LoadBc(checked((ushort)(layout.Cells + (first * SdkKeptCells.CellBytes))));
        Builder.LoadDe(checked((ushort)(layout.Cells + (end * SdkKeptCells.CellBytes))));
        Builder.JumpAbsolute(0xCD, ChangedLabel); // CALL
    }

    // From HL on, count kept cells' changed bytes become changed, 0 or 1. Clobbers A and BC.
    private void EmitMark(int changed, int count)
    {
        if (count == 0)
        {
            return;
        }

        var loop = Builder.CreateLabel("text_discard");
        Builder.LoadBc(checked((ushort)count));
        Builder.Label(loop);
        if (changed == 0)
        {
            Builder.Emit(0xAF); // XOR A
        }
        else
        {
            Builder.LoadAImmediate(changed);
        }

        Builder.Emit(0x77, 0x23, 0x23); // LD (HL),A; INC HL; INC HL
        Builder.Emit(0x0B, 0x78, 0xB1); // DEC BC; LD A,B; OR C
        Builder.JumpRelative(0x20, loop); // JR NZ
    }

    /// <summary>Whether the spare page has cells to blank after it shows: the program sets its page and keeps cells outside the HUD.</summary>
    public bool ErasesPage => PrintsOnPage && layout.Page!.Erase is not null;

    /// <summary>Whether a print can land on the spare page: the program sets its page and keeps cells outside the HUD.</summary>
    public bool PrintsOnPage => layout.Page is not null && KeepsCellsOutsideHud(kept);

    /// <summary>
    /// Whether a program that keeps <paramref name="kept"/> keeps cells outside the HUD, which a page takes the prints of
    /// (<see cref="PrintsOnPage"/>): the first of them, slot 0, is not the HUD's.
    /// </summary>
    public static bool KeepsCellsOutsideHud(SdkKeptCells kept) => kept.HudFirst != 0;

    /// <summary>
    /// Whether the scene's prints outside the HUD are kept apart from the page's and come back with the scene (#3971):
    /// a print can land on a page that is the scrolled background's own map, and the target has room for the copy.
    /// </summary>
    public bool HoldsScenePrints => PrintsOnPage && layout.Page!.ScenePrints is not null;

    // The screen rows above the HUD's that keep a cell, from the first to the last.
    private (int First, int Count) RowsOutsideHud
    {
        get
        {
            var rows = Enumerable.Range(0, kept.HudTop).Where(row => kept.Rows[row].Count != 0).ToList();
            return rows.Count == 0 ? (0, 0) : (rows[0], rows[^1] - rows[0] + 1);
        }
    }

    /// <summary>
    /// A = the tilemap column a camera writes a column over: the scene's prints in its cells above the HUD are under
    /// it, and do not come back. Nothing where the scene's prints do not come back. Clobbers every register.
    /// </summary>
    public void EmitForgetColumnCall()
    {
        if (HoldsScenePrints)
        {
            Builder.JumpAbsolute(0xCD, ForgetColumnLabel); // CALL
        }
    }

    /// <summary>A = the tilemap row a camera writes a row over, as <see cref="EmitForgetColumnCall"/> a column.</summary>
    public void EmitForgetRowCall()
    {
        if (HoldsScenePrints)
        {
            Builder.JumpAbsolute(0xCD, ForgetRowLabel); // CALL
        }
    }

    // text_forget_column: the kept cell of the column in each row that keeps one above the HUD, found as a print at
    // run time finds it (text_cell), returning at once while no scene print is active (#4788). text_forget_row: the
    // row's kept cells, from its entry of text_rows, none for a HUD row or one that keeps no cell, returning at once
    // while no scene print is active.
    private void EmitForget()
    {
        var (first, count) = RowsOutsideHud;
        var active = layout.Page!.ScenePrints!.Active;
        var loop = Builder.CreateLabel($"{ForgetColumnLabel}_loop");
        var next = Builder.CreateLabel($"{ForgetColumnLabel}_next");
        Builder.Label(ForgetColumnLabel);
        Builder.LoadCFromA();
        Builder.LoadA(active);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z: no scene print is active
        Builder.LoadAImmediate(first);
        Builder.Emit(0x06, checked((byte)count)); // LD B,rows
        Builder.Label(loop);
        Builder.Emit(0xF5); // PUSH AF
        if (layout.Page.EmitJumpIfRowStays is { } emitJumpIfRowStays)
        {
            emitJumpIfRowStays(next);
            Builder.Emit(0xF1, 0xF5); // POP AF; PUSH AF
        }

        Builder.JumpAbsolute(0xCD, CellLabel); // CALL: keeps BC
        Builder.JumpRelative(0x30, next); // JR NC: not kept
        Builder.Emit(0x23, 0x36, 0x00); // INC HL; LD (HL),0
        Builder.Label(next);
        Builder.Emit(0xF1); // POP AF
        Builder.IncrementA();
        Builder.DecrementBJumpIfNotZero(loop);
        Builder.Emit(0xC9); // RET

        var cells = Builder.CreateLabel($"{ForgetRowLabel}_loop");
        Builder.Label(ForgetRowLabel);
        Builder.LoadCFromA();
        Builder.LoadA(active);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z: no scene print is active
        Builder.LoadAFromC();
        EmitRowCellsOrReturn(keepsFirstColumn: false, kept.HudTop);
        Builder.Label(cells);
        Builder.Emit(0x36, 0x00, 0x23, 0x23); // LD (HL),0; INC HL; INC HL
        Builder.DecrementBJumpIfNotZero(cells);
        Builder.Emit(0xC9); // RET
    }

    // A = a tilemap row: returns from the routine being emitted for a row at or past `rows`, the HUD's first row or the
    // screen's rows, or one that keeps no cell; else B = the row's kept cells, which lie in consecutive columns, and
    // HL = the second byte of the first, from the row's entry of text_rows, with C = that cell's column when asked.
    // Clobbers A and DE.
    private void EmitRowCellsOrReturn(bool keepsFirstColumn, int rows)
    {
        Builder.CompareImmediate(rows);
        Builder.Emit(0xD0); // RET NC: a HUD row, or one past the screen's
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.Emit(0x29, 0x29); // ADD HL,HL; ADD HL,HL: four bytes a row
        Builder.LoadDe(RowsLabel);
        Builder.AddHlDe();
        if (keepsFirstColumn)
        {
            Builder.Emit(0x4E); // LD C,(HL)
        }

        Builder.Emit(0x23, 0x7E); // INC HL; LD A,(HL): the row's count
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z: it keeps no cell
        Builder.LoadBFromA();
        Builder.Emit(0x23, 0x7E, 0x23, 0x66, 0x6F); // INC HL; LD A,(HL); INC HL; LD H,(HL); LD L,A: the row's slot
        Builder.Emit(0x29); // ADD HL,HL: two bytes a cell
        Builder.LoadDe(checked((ushort)(layout.Cells + 1)));
        Builder.AddHlDe();
    }

    /// <summary>
    /// A = a tilemap row a target is about to write again from a buffer it staged, one tile for each of the row's
    /// columns, while the page does not take the writes: the tile of each of the row's cells outside the HUD that a
    /// print of the scene wrote goes into the buffer, so the row's write shows it (#3975). It writes no video memory.
    /// Nothing where the scene's prints do not come back. Clobbers every register.
    /// </summary>
    public void EmitPatchRowPrintsCall()
    {
        if (HoldsScenePrints)
        {
            Builder.JumpAbsolute(0xCD, PatchRowLabel); // CALL
        }
    }

    // text_patch_row: the row's kept cells, as text_forget_row finds them; DE walks the buffer from the first one's
    // column. Returns at once while no scene print is active (#4788). While the page takes the writes (a box that
    // shrinks, or uncovering over a page that still takes them), the scene's cells are the copy's.
    private void EmitPatchRow(ushort buffer)
    {
        var scenePrints = layout.Page!.ScenePrints!;
        var loop = Builder.CreateLabel($"{PatchRowLabel}_loop");
        var next = Builder.CreateLabel($"{PatchRowLabel}_next");
        var scenes = Builder.CreateLabel($"{PatchRowLabel}_scenes");
        Builder.Label(PatchRowLabel);
        Builder.LoadCFromA();
        Builder.LoadA(scenePrints.Active);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z: no scene print is active
        Builder.LoadAFromC();
        EmitRowCellsOrReturn(keepsFirstColumn: true, kept.HudTop);
        Builder.LoadA(layout.Page.State);
        Builder.Emit(0x1F); // RRA
        Builder.JumpRelative(0x30, scenes); // JR NC
        Builder.LoadDe(checked((ushort)(scenePrints.Saved - layout.Cells)));
        Builder.AddHlDe();
        Builder.Label(scenes);

        EmitBufferColumnToDe(buffer);
        Builder.Label(loop);
        Builder.Emit(0xCB, 0x4E); // BIT 1,(HL)
        Builder.JumpRelative(0x28, next); // JR Z: no print wrote it
        Builder.Emit(0x2B, 0x7E, 0x23, 0x12); // DEC HL; LD A,(HL); INC HL; LD (DE),A: its tile
        Builder.Label(next);
        Builder.Emit(0x23, 0x23, 0x13); // INC HL; INC HL; INC DE
        Builder.DecrementBJumpIfNotZero(loop);
        Builder.Emit(0xC9); // RET
    }

    // DE = the byte of column C in the buffer of a row's tiles. Clobbers A.
    private void EmitBufferColumnToDe(ushort buffer)
    {
        Builder.Emit(0x79, 0xC6, (byte)(buffer & 0xFF), 0x5F); // LD A,C; ADD A,low; LD E,A
        Builder.Emit(0x3E, (byte)(buffer >> 8), 0xCE, 0x00, 0x57); // LD A,high; ADC A,0; LD D,A
    }

    /// <summary>
    /// A = a screen row of the HUD, in a program whose page may take the HUD's rows of the scrolled background's map
    /// (<see cref="Z80FamilyTextPage.HudHeld"/>), as the target stages it to write it again: the tile of each of the
    /// row's kept cells, the HUD as last printed, goes into the buffer of the row's tiles. It writes no video memory.
    /// Clobbers every register.
    /// </summary>
    public void EmitStageHudRowCall() => Builder.JumpAbsolute(0xCD, HudRowLabel); // CALL

    // text_hud_row: the row's kept cells, as text_patch_row finds a row's above the HUD, each one's tile.
    private void EmitHudRow(ushort buffer)
    {
        var loop = Builder.CreateLabel($"{HudRowLabel}_loop");
        Builder.Label(HudRowLabel);
        EmitRowCellsOrReturn(keepsFirstColumn: true, kept.Screen.Height);
        EmitBufferColumnToDe(buffer);
        Builder.Label(loop);
        Builder.Emit(0x2B, 0x7E, 0x23, 0x12); // DEC HL; LD A,(HL); INC HL; LD (DE),A: its tile
        Builder.Emit(0x23, 0x23, 0x13); // INC HL; INC HL; INC DE
        Builder.DecrementBJumpIfNotZero(loop);
        Builder.Emit(0xC9); // RET
    }

    // The kept cells outside the HUD, the first ones, copied from one place to another, with the opcodes both CPUs of
    // the family have. Clobbers A, BC, DE and HL.
    private void EmitCopyOutsideHud(ushort from, ushort to)
    {
        var loop = Builder.CreateLabel("text_copy_cells");
        Builder.LoadHl(from);
        Builder.LoadDe(to);
        Builder.LoadBc(checked((ushort)(kept.HudFirst * SdkKeptCells.CellBytes)));
        Builder.Label(loop);
        Builder.Emit(0x7E, 0x12, 0x23, 0x13); // LD A,(HL); LD (DE),A; INC HL; INC DE
        Builder.Emit(0x0B, 0x78, 0xB1); // DEC BC; LD A,B; OR C
        Builder.JumpRelative(0x20, loop); // JR NZ
    }

    /// <summary>
    /// As the writes go to the spare page, where the scene's prints come back with it: when a scene print is active
    /// (#4788), the cells outside the HUD are copied away as the scene left them and the page starts with none
    /// printed; otherwise those cells are already clear and neither the copy nor the clear runs. Clobbers A, BC, DE
    /// and HL.
    /// </summary>
    public void EmitKeepScenePrints()
    {
        if (HoldsScenePrints)
        {
            Builder.JumpAbsolute(0xCD, KeepSceneLabel); // CALL
        }
    }

    // text_keep_scene: copies the scene's kept playfield cells to Saved and clears their flags, returning at once
    // while no scene print is active (#4788).
    private void EmitKeepSceneRoutine()
    {
        var scenePrints = layout.Page!.ScenePrints!;
        Builder.Label(KeepSceneLabel);
        Builder.LoadA(scenePrints.Active);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z: no scene print to save; playfield cells are already clear
        EmitCopyOutsideHud(layout.Cells, scenePrints.Saved);
        Builder.LoadHl(checked((ushort)(layout.Cells + 1)));
        EmitMark(0, kept.HudFirst);
        Builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// As the writes go back to the scrolled background: the cells outside the HUD a print left changed were the spare
    /// page's, and are no longer changed; where the scene's prints come back, when a scene print is active (#4788) the
    /// cells are the scene's again, as the copy holds them, and a walk moves those it had left changed; otherwise only
    /// the page's prints in those cells are cleared (a feed walk that finds none empties the playfield range).
    /// Clobbers A, BC and HL, and DE where the scene's prints come back.
    /// </summary>
    public void EmitDropPagePrints()
    {
        if (HoldsScenePrints)
        {
            Builder.JumpAbsolute(0xCD, DropPageLabel); // CALL
        }
        else if (PrintsOnPage)
        {
            Builder.LoadHl(checked((ushort)(layout.Cells + 1)));
            EmitMark(0, kept.HudFirst);
        }
    }

    // text_drop_page: restores the scene's saved playfield cells and widens the playfield range when a scene print is
    // active (#4788); otherwise clears only the page's prints.
    private void EmitDropPageRoutine()
    {
        var scenePrints = layout.Page!.ScenePrints!;
        var clear = Builder.CreateLabel($"{DropPageLabel}_clear");
        Builder.Label(DropPageLabel);
        Builder.LoadA(scenePrints.Active);
        Builder.OrAFromA();
        Builder.JumpRelative(0x28, clear); // JR Z: no scene print to restore; only drop the page's prints
        EmitCopyOutsideHud(scenePrints.Saved, layout.Cells);
        Builder.LoadHl(PlayfieldRange);
        Builder.LoadBc(layout.Cells);
        Builder.LoadDe(checked((ushort)(layout.Cells + (kept.HudFirst * SdkKeptCells.CellBytes))));
        Builder.JumpAbsolute(0xC3, ChangedLabel); // JP: tail-call text_changed
        Builder.Label(clear);
        Builder.LoadHl(checked((ushort)(layout.Cells + 1)));
        EmitMark(0, kept.HudFirst);
        Builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// Where a target wrote its map again under a page that still takes the writes, so the page's cells there are gone
    /// (#4012): each cell outside the HUD a print wrote has changed again, and the feeds that follow place it once the
    /// page shows. Nothing where no bit says a print wrote a cell (<see cref="HoldsScenePrints"/>). Clobbers A, BC, DE
    /// and HL.
    /// </summary>
    public void EmitPrintPageAgain()
    {
        if (!HoldsScenePrints)
        {
            return;
        }

        var loop = Builder.CreateLabel("text_again");
        var next = Builder.CreateLabel("text_again_next");
        Builder.LoadHl(checked((ushort)(layout.Cells + 1)));
        Builder.LoadBc(checked((ushort)kept.HudFirst));
        Builder.Label(loop);
        Builder.Emit(0xCB, 0x4E); // BIT 1,(HL)
        Builder.JumpRelative(0x28, next); // JR Z: no print wrote it
        Builder.Emit(0xCB, 0xC6); // SET 0,(HL)
        Builder.Label(next);
        Builder.Emit(0x23, 0x23); // INC HL; INC HL
        Builder.Emit(0x0B, 0x78, 0xB1); // DEC BC; LD A,B; OR C
        Builder.JumpRelative(0x20, loop); // JR NZ
        EmitChangedCall(0, kept.HudFirst);
    }

    /// <summary>
    /// As the spare page stops showing: its blanking starts at the first kept cell's place, for the feeds that follow.
    /// Clobbers A and HL.
    /// </summary>
    public void EmitErasePage()
    {
        if (!ErasesPage)
        {
            return;
        }

        var erase = layout.Page!.Erase!.Value;
        Builder.LoadHl(PlacesLabel);
        Builder.LoadAFromL();
        Builder.StoreA(erase);
        Builder.LoadAFromH();
        Builder.StoreA(checked((ushort)(erase + 1)));
    }

    /// <summary>The frame boundary's move of the changed cells into the queue, before it waits for the vertical blank.</summary>
    public void EmitFeedCall()
    {
        if (Placed != 0)
        {
            Builder.JumpAbsolute(0xCD, FeedLabel); // CALL
        }
    }

    /// <summary>
    /// HL = the place of a cell a run-time tilemap write sets, C = its tile, before the write joins the queue: a kept
    /// cell there is no longer changed, so a print's tile still pending does not replace the later write, and no
    /// print wrote it, so it does not come back over the write. The redraw of a collected or changed cell calls it too.
    /// It finds the cell by its row's entry in a table, in the same time whatever the cells kept. Keeps BC and HL.
    /// </summary>
    public void EmitDropCall()
    {
        if (IsUsed)
        {
            Builder.JumpAbsolute(0xCD, DropLabel); // CALL
        }
    }

    /// <summary>
    /// The copy, the feed, the drop, the lookup of a kept cell that the drop and a print at run time share, each kept cell's place in the tilemap, the last followed by a place of high byte 0,
    /// which no tilemap has, and each screen row's kept cells (<see cref="SdkKeptCells.Rows"/>), four bytes a row, in the
    /// fixed region; and, where the scene's prints come back with it (<see cref="HoldsScenePrints"/>), the routine that
    /// writes them and, under a <paramref name="camera"/> that writes columns or rows over the cells' places, those
    /// that forget the prints of a column and of a row, and, in a program that writes a row of its scene again from
    /// a buffer of the row's tiles (<paramref name="rowBuffer"/>, its first column's byte), the routine that puts a
    /// row's prints into it; and, where the page may take the HUD's rows of the scrolled background's map
    /// (<see cref="Z80FamilyTextPage.HudHeld"/>), the routine that puts a row of the HUD into that buffer.
    /// </summary>
    public void EmitRoutines(bool camera = false, ushort? rowBuffer = null)
    {
        if (!IsUsed)
        {
            return;
        }

        if (kept.PlacesAtRunTime)
        {
            if (PagesHud)
            {
                EmitAtPage();
            }

            EmitAt();
        }

        EmitKeep();
        EmitPut();
        if (Placed != 0)
        {
            EmitFeed();
        }

        EmitDrop();
        EmitCell();
        if (layout.Page is { HudHeld: not null } && rowBuffer is { } hudBuffer)
        {
            EmitHudRow(hudBuffer);
        }

        if (HoldsScenePrints)
        {
            EmitKeepSceneRoutine();
            EmitDropPageRoutine();
            if (rowBuffer is { } buffer)
            {
                EmitPatchRow(buffer);
            }

            if (camera)
            {
                EmitForget();
            }
        }

        Builder.Label(PlacesLabel);
        foreach (var ((column, row), slot) in kept.Cells.Take(Placed).Select((cell, slot) => (cell, slot)))
        {
            var place = layout.HudCellZero is { } hud && slot >= kept.HudFirst
                ? hud + ((((row - kept.HudTop) * Z80FamilyCellWriteQueueLayout.Columns) + column) * queueLayout.CellBytes)
                : queueLayout.CellZero + (((row * Z80FamilyCellWriteQueueLayout.Columns) + column) * queueLayout.CellBytes);
            Builder.Emit((byte)(place & 0xFF), (byte)(place >> 8));
        }

        Builder.Emit(0x00, 0x00);
        Builder.Label(RowsLabel);
        foreach (var (first, count, slot) in kept.Rows)
        {
            Builder.Emit(checked((byte)first), checked((byte)count), (byte)(slot & 0xFF), (byte)(slot >> 8));
        }

        // Past the screen's rows, where the page covers the HUD's: its copy of the HUD's rows, which text_at_page names.
        foreach (var (first, count, slot) in kept.Rows.Skip(kept.HudTop).Where(_ => PagesHud))
        {
            var copy = slot - kept.PageHudCells;
            Builder.Emit(checked((byte)first), checked((byte)count), (byte)(copy & 0xFF), (byte)(copy >> 8));
        }

        foreach (var ((_, tiles), index) in printing.Glyphs.NumberTiles.Select((font, index) => (font, index)))
        {
            Builder.Label($"{NumbersLabel}_{index}");
            Builder.Emit([.. tiles.Select(tile => checked((byte)tile))]);
        }

        var asciiTables = printing.Glyphs.AsciiTables.ToList();
        foreach (var (table, index) in asciiTables.Select((table, index) => (table, index)))
        {
            Builder.Label($"{CharsLabel}_{index}");
            Builder.Emit([.. table.Tiles.Select(tile => checked((byte)tile))]);
        }

        if (printing.Plan.RuntimePrints.Any(print => print.Numbers.Any(run => run.IsAscii) && asciiTables.All(table => table.Font != print.Font.Handle.Name)))
        {
            Builder.Label(BlankCharLabel);
            Builder.Emit(0x00);
        }
    }

    // text_at for a Text.Print where the page may cover the HUD's rows (#4281), with what text_at takes: while the page
    // takes the prints and covers them, a HUD row becomes the row of the page's copy of it past the screen's
    // (text_rows), and a row past the screen's writes nothing, as text_at refuses it; any other row goes to text_at as
    // it is. It runs on into text_at, which EmitRoutines emits right after it.
    private void EmitAtPage()
    {
        var refuse = Builder.CreateLabel($"{AtPageLabel}_refuse");
        var plain = Builder.CreateLabel($"{AtPageLabel}_plain");
        Builder.Label(refuse);
        Builder.Emit(0xF1, 0xC9); // POP AF; RET
        Builder.Label(AtPageLabel);
        Builder.Emit(0xF5); // PUSH AF: the characters
        Builder.LoadAFromB();
        Builder.OrAFromA();
        Builder.JumpRelative(0x20, plain); // JR NZ: a row below 0 or past 255, which text_at refuses
        Builder.LoadAFromC();
        Builder.CompareImmediate(kept.Screen.Height);
        Builder.JumpRelative(0x30, refuse); // JR NC: past the screen's rows
        Builder.CompareImmediate(kept.HudTop);
        Builder.JumpRelative(0x38, plain); // JR C: above the HUD's
        EmitJumpUnlessHudPage(plain);
        Builder.LoadAFromC();
        Builder.Emit(0xC6, checked((byte)(kept.Screen.Height - kept.HudTop))); // ADD A,n: the copy's row
        Builder.LoadCFromA();
        Builder.Label(plain);
        Builder.Emit(0xF1); // POP AF
    }

    // A = the characters of a print, BC = its row, DE = its column, both signed words, HL = its tiles: a row outside the
    // screen, or a column at or past its right edge or with every character before its left edge, writes nothing;
    // otherwise the characters from the first the screen shows, max(0, -column), to the last, min(length, width -
    // column), go to their kept cells, from the first shown column's (text_cell); they are kept cells, since the build
    // keeps every cell such a print may write (SdkKeptCells). It runs on into the copy, text_keep, which EmitRoutines
    // emits right after it.
    private void EmitAt()
    {
        var columns = kept.Screen.Width;
        var before = Builder.CreateLabel($"{AtLabel}_before");
        var tiles = Builder.CreateLabel($"{AtLabel}_tiles");
        var placed = Builder.CreateLabel($"{AtLabel}_placed");
        Builder.Label(AtLabel);
        Builder.Emit(0x04, 0x05, 0xC0); // INC B; DEC B; RET NZ: a row below 0 or past 255
        Builder.LoadBFromA(); // B = the characters
        Builder.LoadAFromD();
        Builder.OrAFromA();
        Builder.JumpRelative(0x20, before); // JR NZ: a column below 0 or past 255
        Builder.LoadAImmediate(columns);
        Builder.SubtractE(); // the columns from it to the edge; text_cell refuses a column past it
        Builder.CompareB();
        Builder.JumpRelative(0x30, placed); // JR NC: room for every character
        Builder.LoadBFromA();
        Builder.JumpRelative(0x18, placed); // JR
        Builder.Label(before);
        Builder.IncrementA();
        Builder.Emit(0xC0); // RET NZ: a column below -256 or past 255
        Builder.SubtractE(); // A = -column, the characters before the screen's left edge
        Builder.Emit(0xC8); // RET Z: a column of -256
        Builder.CompareB();
        Builder.Emit(0xD0); // RET NC: no character left
        Builder.LoadDFromA();
        Builder.Emit(0x85, 0x6F); // ADD A,L; LD L,A
        Builder.JumpRelative(0x30, tiles); // JR NC
        Builder.Emit(0x24); // INC H: HL = the first character shown
        Builder.Label(tiles);
        Builder.LoadAFromB();
        Builder.Emit(0x92); // SUB D
        Builder.LoadBFromA(); // B = the characters left
        Builder.Emit(0x1E, 0x00); // LD E,0: from the first column
        Builder.LoadAImmediate(columns);
        Builder.CompareB();
        Builder.JumpRelative(0x30, placed); // JR NC: at most a row of them
        Builder.LoadBFromA();
        Builder.Label(placed); // C = the row, E = the column, B = the cells shown, HL = the first's tile
        Builder.PushHl();
        Builder.LoadAFromC();
        Builder.Emit(0x4B); // LD C,E
        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L: the first cell
        Builder.PopHl();
        Builder.Emit(0xD0); // RET NC: a row past the screen's; else on into the copy, which follows
    }

    // A = a row, C = a column of the screen: carry clear when the cell there is not kept, as for a row past the screen's
    // or a column outside its row's kept ones; otherwise carry set and HL = the kept cell, the row's first slot plus
    // the column less the row's first kept column (text_rows). Clobbers A, DE and HL.
    private void EmitCell()
    {
        Builder.Label(CellLabel);
        Builder.CompareImmediate(kept.Rows.Count + (PagesHud ? kept.Rows.Count - kept.HudTop : 0));
        Builder.Emit(0xD0); // RET NC: a row past the screen's, or past the page's copy of the HUD's rows
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.Emit(0x29, 0x29); // ADD HL,HL; ADD HL,HL: four bytes a row
        Builder.LoadDe(RowsLabel);
        Builder.AddHlDe();
        Builder.LoadAFromC();
        Builder.Emit(0x96); // SUB (HL): the column less the row's first, past 223 for a column before it
        Builder.Emit(0x23, 0xBE); // INC HL; CP (HL): the row's count, at most 32
        Builder.Emit(0xD0); // RET NC: not kept
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.Emit(0x23, 0x7E, 0x23, 0x66, 0x6F); // INC HL; LD A,(HL); INC HL; LD H,(HL); LD L,A: the row's slot
        Builder.AddHlDe();
        Builder.Emit(0x29); // ADD HL,HL: two bytes a cell
        Builder.LoadDe(layout.Cells);
        Builder.AddHlDe();
        Builder.Emit(0x37); // SCF: kept
        Builder.Emit(0xC9); // RET
    }

    // The ranges of the changed cells (#4730): the playfield's, the cells before the HUD's, and, where the feed moves the
    // HUD's cells, the HUD's, each four bytes from its address: the address past its last changed cell, which has 0 in
    // its high byte while the range holds none, and its first changed cell's.
    private ushort PlayfieldRange => layout.Changed;

    private ushort HudRange => checked((ushort)(layout.Changed + 4));

    // Whether the HUD's cells have a range of their own: the feed moves them, after the playfield's.
    private bool HasHudRange => layout.HudSprites is null && Placed > kept.HudFirst;

    // text_keep: HL = the tiles, DE = the first kept cell, B = the cells: text_put copies them, and text_mark marks the
    // run. A print at run time (text_at) writes its runs here. It runs on into text_mark. Clobbers A, BC, DE and HL.
    private void EmitKeep()
    {
        Builder.Label(KeepLabel);
        Builder.PushDe(); // the run's first cell
        Builder.JumpAbsolute(0xCD, PutLabel); // CALL
        Builder.PopBc(); // BC = the run's first cell, DE = past its last
        EmitMark();
    }

    // text_put: HL = the tiles, DE = the first kept cell, B = the cells: each takes its tile and is marked changed. DE
    // ends past the last. A print at a constant position copies its runs here and marks its cells once
    // (EmitConstantMark). Clobbers A and B.
    private void EmitPut()
    {
        var loop = Builder.CreateLabel($"{PutLabel}_loop");
        Builder.Label(PutLabel);
        Builder.Label(loop);
        Builder.LoadAFromHlIncrement();
        Builder.Emit(0x12); // LD (DE),A
        Builder.Emit(0x13); // INC DE
        Builder.LoadAImmediate(HoldsScenePrints ? Changed | Printed : Changed);
        Builder.Emit(0x12); // LD (DE),A
        Builder.Emit(0x13); // INC DE
        Builder.DecrementBJumpIfNotZero(loop);
        Builder.Emit(0xC9); // RET
    }

    // text_mark: BC = a kept cell, DE = the one past a run of cells from it in one row that may have changed: the range
    // the run's cells are in holds them. A run lies in one row, so it is the HUD's when DE is past the HUD's first
    // cell. Where the HUD is drawn with sprites (#3241), its cells are in no range: the HUD's byte becomes 0 and the
    // next frame wait draws it again (#4517). It runs on into text_changed where there is one. Clobbers A and HL.
    private void EmitMark()
    {
        Builder.Label(MarkLabel);
        if (layout.HudSprites is { } drawn)
        {
            var placed = Builder.CreateLabel($"{MarkLabel}_placed");
            if (Placed != 0)
            {
                EmitCompareHudFirst(Placed);
                Builder.JumpRelative(0x30, placed); // JR NC: not the HUD's cells
            }

            Builder.XorA();
            Builder.StoreA(drawn);
            Builder.Emit(0xC9); // RET
            if (Placed == 0)
            {
                return;
            }

            Builder.Label(placed);
            EmitRecordScenePrint();
            Builder.LoadHl(PlayfieldRange);
        }
        else if (HasHudRange)
        {
            if (HoldsScenePrints)
            {
                var playfield = Builder.CreateLabel($"{MarkLabel}_playfield");
                EmitCompareHudFirst(kept.HudFirst);
                Builder.JumpRelative(0x30, playfield); // JR NC: not the HUD's cells
                Builder.LoadHl(HudRange);
                Builder.JumpRelative(0x18, ChangedLabel); // JR
                Builder.Label(playfield);
                EmitRecordScenePrint();
                Builder.LoadHl(PlayfieldRange);
            }
            else
            {
                Builder.LoadHl(PlayfieldRange);
                EmitCompareHudFirst(kept.HudFirst);
                Builder.JumpRelative(0x30, ChangedLabel); // JR NC: not the HUD's cells
                Builder.LoadHl(HudRange);
            }
        }
        else
        {
            EmitRecordScenePrint();
            Builder.LoadHl(PlayfieldRange);
        }

        EmitChanged();
    }

    // On a playfield run, where the scene's prints come back with it (#4788): marks a scene print active when writes
    // target the scene (page state bit 0 clear); a print while the page takes the writes leaves the flag as it is.
    // Preserves BC and DE; clobbers A.
    private void EmitRecordScenePrint()
    {
        if (HoldsScenePrints)
        {
            var page = Builder.CreateLabel($"{MarkLabel}_page");
            Builder.LoadA(layout.Page!.State);
            Builder.Emit(0x1F); // RRA
            Builder.JumpRelative(0x38, page); // JR C: writes go to the page, not the scene
            Builder.LoadAImmediate(1);
            Builder.StoreA(layout.Page.ScenePrints!.Active);
            Builder.Label(page);
        }
    }

    // Carry when DE is past the kept cell of slot first. Clobbers A.
    private void EmitCompareHudFirst(int first)
    {
        var cell = layout.Cells + (first * SdkKeptCells.CellBytes);
        Builder.LoadAImmediate(cell & 0xFF);
        Builder.SubtractE();
        Builder.LoadAImmediate(cell >> 8);
        Builder.SbcD();
    }

    // text_changed: HL = a range, BC = a kept cell, DE = the one past a run of cells from it: the range becomes the
    // smallest that holds both itself and the run, the run alone where it held none. Clobbers A and HL.
    private void EmitChanged()
    {
        var take = Builder.CreateLabel($"{ChangedLabel}_take");
        var endKept = Builder.CreateLabel($"{ChangedLabel}_end");
        Builder.Label(ChangedLabel);
        Builder.Emit(0x23, 0x7E, 0x2B); // INC HL; LD A,(HL); DEC HL: the end's high byte
        Builder.OrAFromA();
        Builder.JumpRelative(0x28, take); // JR Z: the range holds none
        Builder.Emit(0x7E, 0x93, 0x23, 0x7E, 0x9A); // LD A,(HL); SUB E; INC HL; LD A,(HL); SBC A,D: the end less DE
        Builder.JumpRelative(0x30, endKept); // JR NC: the run ends in the range
        Builder.Emit(0x72, 0x2B, 0x73, 0x23); // LD (HL),D; DEC HL; LD (HL),E; INC HL
        Builder.Label(endKept);
        Builder.Emit(0x23, 0x7E, 0x91, 0x23, 0x7E, 0x98); // INC HL; LD A,(HL); SUB C; INC HL; LD A,(HL); SBC A,B
        Builder.Emit(0xD8); // RET C: the range starts before the run
        Builder.Emit(0x78, 0x77, 0x2B, 0x71, 0xC9); // LD A,B; LD (HL),A; DEC HL; LD (HL),C; RET
        Builder.Label(take);
        Builder.Emit(0x73, 0x23, 0x72, 0x23, 0x71, 0x23); // LD (HL),E; INC HL; LD (HL),D; INC HL; LD (HL),C; INC HL
        Builder.Emit(0x78, 0x77, 0xC9); // LD A,B; LD (HL),A; RET
    }

    // Walks the ranges of the changed cells once around from the cursor, the playfield's and then the HUD's, as their
    // cells follow each other, and each changed cell joins the queue and is no longer changed: first each range's cells
    // from the cursor, then each one's before it. A walk that finds the queue full leaves the cursor at the cell it could
    // not move and the ranges as they are, and one that goes all around empties them: it leaves none changed, but the
    // HUD's while their rows are the page's (Z80FamilyTextPage.HudHeld), which whatever gives the rows back writes whole
    // from the cells. Without frame waits the queue writes each cell as it joins, so it always has room.
    private void EmitFeed()
    {
        Builder.Label(FeedLabel);
        if (layout.PendingWorld is { } pending)
        {
            Builder.LoadA(pending);
            Builder.OrAFromA();
            Builder.Emit(0xC0); // RET NZ: a scene activation is pending, and the cells wait for its screen
        }

        if (ErasesPage)
        {
            EmitErase(layout.Page!, layout.Page!.Erase!.Value);
        }

        Builder.LoadA(checked((ushort)(PlayfieldRange + 1)));
        if (HasHudRange)
        {
            Builder.LoadBFromA();
            Builder.LoadA(checked((ushort)(HudRange + 1)));
            Builder.OrAFromB();
        }
        else
        {
            Builder.OrAFromA();
        }

        Builder.Emit(0xC8); // RET Z: the ranges hold none
        if (PrintsOnPage && layout.Page!.Shown is { } shown)
        {
            // The map shows one screen at a time: the cells outside the HUD wait for the one the writes are for. The
            // HUD's rows, which the page leaves (#3942), show on both, so their range goes on to the queue, and the
            // playfield's stays for a later walk.
            Builder.LoadA(layout.Page.State);
            Builder.AndImmediate(1);
            Builder.LoadBFromA();
            Builder.LoadA(shown);
            Builder.Emit(0xB8); // CP B
            if (HasHudRange)
            {
                var whole = Builder.CreateLabel($"{FeedLabel}_whole");
                Builder.JumpRelative(0x28, whole); // JR Z
                EmitWalkCall(FromLabel, HudRange);
                Builder.Emit(0xD8); // RET C: the queue is full
                Builder.LoadHl(HudRange);
                Builder.JumpAbsolute(0xC3, ToLabel); // JP
                Builder.Label(whole);
            }
            else
            {
                Builder.Emit(0xC0); // RET NZ
            }
        }

        foreach (var part in new[] { FromLabel, ToLabel })
        {
            foreach (var range in HasHudRange ? new[] { PlayfieldRange, HudRange } : [PlayfieldRange])
            {
                EmitWalkCall(part, range);
                Builder.Emit(0xD8); // RET C: the queue is full
            }
        }

        Builder.XorA();
        Builder.StoreA(checked((ushort)(PlayfieldRange + 1))); // the ranges hold none
        if (HasHudRange)
        {
            Builder.StoreA(checked((ushort)(HudRange + 1)));
        }

        Builder.Emit(0xC9); // RET
        EmitParts();
        EmitWalk();
    }

    // CALL part, text_from or text_to, with HL = range.
    private void EmitWalkCall(string part, ushort range)
    {
        Builder.LoadHl(range);
        Builder.JumpAbsolute(0xCD, part); // CALL
    }

    // text_to: HL = a range: its cells from its first to the cursor, or to its end where the cursor is past it. Then
    // text_from: HL = a range: its cells from the cursor, or from its first where the cursor is before it, to its end.
    // A range that holds none ends before any cell, so neither visits a cell of it. Both go on into text_walk.
    private void EmitParts()
    {
        var toEnd = Builder.CreateLabel($"{ToLabel}_end");
        Builder.Label(ToLabel);
        EmitLoadRange();
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H: the end less the cursor
        Builder.JumpRelative(0x38, toEnd); // JR C: to the end
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L: to the cursor
        Builder.Label(toEnd);
        Builder.Emit(0x60, 0x69); // LD H,B; LD L,C: from the first
        Builder.JumpRelative(0x18, WalkLabel); // JR

        Builder.Label(FromLabel);
        EmitLoadRange();
        Builder.LoadAFromC();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromB();
        Builder.Emit(0x9C); // SBC A,H: the first less the cursor
        Builder.JumpRelative(0x38, WalkLabel); // JR C: from the cursor
        Builder.Emit(0x60, 0x69); // LD H,B; LD L,C: from the first, on into text_walk
    }

    // HL = a range: DE = its end, BC = its first cell, HL = the cursor. Clobbers A.
    private void EmitLoadRange()
    {
        Builder.Emit(0x5E, 0x23, 0x56, 0x23, 0x4E, 0x23, 0x46); // LD E,(HL); INC HL; LD D,(HL); INC HL; LD C,(HL); INC HL; LD B,(HL)
        Builder.LoadHlAbsolute(layout.Cursor);
    }

    // text_walk: HL = a kept cell, DE = a kept cell or the one past the last: each changed cell from HL to the one
    // before DE joins the queue and is no longer changed. It returns with carry clear once it has visited them all,
    // none when DE is not past HL, and with carry set when the queue is full, the cursor at the cell it could not move.
    // HL = a cell, DE = its place, BC = the cells left to visit.
    private void EmitWalk()
    {
        var none = Builder.CreateLabel($"{WalkLabel}_none");
        var loop = Builder.CreateLabel($"{WalkLabel}_loop");
        var next = Builder.CreateLabel($"{WalkLabel}_next");
        var full = Builder.CreateLabel($"{WalkLabel}_full");
        Builder.Label(WalkLabel);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadCFromA();
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.LoadBFromA(); // BC = the cells' bytes
        Builder.JumpRelative(0x38, none); // JR C: DE is before HL
        Builder.Emit(0xB1); // OR C
        Builder.Emit(0xC8); // RET Z: no cell, carry clear
        Builder.Emit(0xCB, 0x38, 0xCB, 0x19); // SRL B; RR C: two bytes a cell
        Builder.PushHl();
        Builder.LoadAFromL();
        Builder.SubtractAImmediate(layout.Cells & 0xFF);
        Builder.LoadEFromA();
        Builder.LoadAFromH();
        Builder.SbcAImmediate(layout.Cells >> 8);
        Builder.LoadDFromA(); // DE = the cell's offset, the same among the cells and among the places
        Builder.LoadHl(PlacesLabel);
        Builder.AddHlDe();
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        Builder.PopHl();
        Builder.Label(loop);
        Builder.Emit(0x23, 0x7E, 0x2B); // INC HL; LD A,(HL); DEC HL: whether the cell changed
        if (HoldsScenePrints)
        {
            Builder.Emit(0x1F); // RRA
            Builder.JumpRelative(0x30, next); // JR NC
        }
        else
        {
            Builder.OrAFromA();
            Builder.JumpRelative(0x28, next); // JR Z
        }

        if (layout.Page is { HudHeld: { } held })
        {
            // While the map's HUD rows are the page's, a HUD cell, one of the last, waits, still changed.
            var hudFirst = layout.Cells + (kept.HudFirst * SdkKeptCells.CellBytes);
            var moves = Builder.CreateLabel($"{WalkLabel}_moves");
            Builder.LoadA(held);
            Builder.OrAFromA();
            Builder.JumpRelative(0x28, moves); // JR Z
            Builder.LoadAFromL();
            Builder.SubtractAImmediate(hudFirst & 0xFF);
            Builder.LoadAFromH();
            Builder.SbcAImmediate(hudFirst >> 8);
            Builder.JumpRelative(0x30, next); // JR NC: a HUD cell
            Builder.Label(moves);
        }

        if (waitsForFrames)
        {
            Builder.LoadA(queueLayout.Count);
            Builder.CompareImmediate(queueLayout.Capacity);
            Builder.JumpRelative(0x30, full); // JR NC: the queue is full
        }

        Builder.PushBc();
        Builder.PushDe();
        Builder.PushHl();
        Builder.Emit(0x4E); // LD C,(HL): the tile
        Builder.Emit(0x1A, 0x6F, 0x13, 0x1A, 0x67); // LD A,(DE); LD L,A; INC DE; LD A,(DE); LD H,A: its place
        if (layout.Page is { Shown: null } page)
        {
            // While the spare page takes the writes, a cell outside the HUD is the page's.
            var placed = Builder.CreateLabel($"{WalkLabel}_placed");
            Builder.LoadA(page.State);
            Builder.Emit(0x1F); // RRA
            Builder.JumpRelative(0x30, placed); // JR NC: the scrolled background's
            EmitJumpIfHudPlace(placed, high: () => Builder.LoadAFromH());
            Builder.LoadDe(page.Offset);
            Builder.AddHlDe();
            Builder.Label(placed);
        }

        var dropped = Builder.CreateLabel($"{WalkLabel}_dropped");
        if (layout.Page is { Place: { } place })
        {
            // The cell where the map shows it now; one the page does not hold is no longer changed, and is not written.
            Builder.JumpAbsolute(0xCD, place); // CALL
            Builder.JumpRelative(0x38, dropped); // JR C
        }

        emitQueueCall();
        Builder.Label(dropped);
        Builder.PopHl();
        Builder.PopDe();
        Builder.PopBc();
        if (HoldsScenePrints)
        {
            Builder.Emit(0x23, 0x35, 0x2B); // INC HL; DEC (HL); DEC HL: no longer changed, and still a print's
        }
        else
        {
            Builder.Emit(0x23, 0xAF, 0x77, 0x2B); // INC HL; XOR A; LD (HL),A; DEC HL: no longer changed
        }

        Builder.Label(next);
        Builder.Emit(0x23, 0x23, 0x13, 0x13); // INC HL; INC HL; INC DE; INC DE
        Builder.Emit(0x0B); // DEC BC
        Builder.LoadAFromB();
        Builder.Emit(0xB1); // OR C
        Builder.JumpRelative(0x20, loop); // JR NZ: cells left
        Builder.Emit(0xC9); // RET: carry clear
        Builder.Label(none);
        Builder.XorA();
        Builder.Emit(0xC9); // RET: carry clear
        if (waitsForFrames)
        {
            // HL = the cell the queue had no room for: the next walk starts at it.
            Builder.Label(full);
            Builder.StoreHlAbsolute(layout.Cursor);
            Builder.Emit(0x37); // SCF
            Builder.Emit(0xC9); // RET
        }
    }

    // JR NC to `hud` when the place whose high byte `high` loads into A is a HUD cell's in a map of the HUD's own, which
    // lies past every other kept cell's place and every page cell's.
    private void EmitJumpIfHudPlace(string hud, Action high)
    {
        if (layout.HudCellZero is { } hudCellZero && layout.HudSprites is null)
        {
            high();
            Builder.CompareImmediate(hudCellZero >> 8);
            Builder.JumpRelative(0x30, hud); // JR NC
        }
    }

    // The blanking of the spare page, before the feed's walk: from where the last feed stopped, each kept cell's place
    // outside the HUD takes tile 0 on the page, through the queue while it has room; a queue that fills leaves the
    // rest, and the cells, to a later feed, so the page's blanking is queued before any print made for its next use.
    // HL = the next place's entry in the table.
    private void EmitErase(Z80FamilyTextPage page, ushort erase)
    {
        var none = Builder.CreateLabel($"{FeedLabel}_erase_none");
        var loop = Builder.CreateLabel($"{FeedLabel}_erase_loop");
        var done = Builder.CreateLabel($"{FeedLabel}_erase_done");
        var room = Builder.CreateLabel($"{FeedLabel}_erase_room");
        Builder.LoadA(checked((ushort)(erase + 1)));
        Builder.OrAFromA();
        Builder.JumpRelative(0x28, none); // JR Z: no blanking under way
        Builder.LoadHFromA();
        Builder.LoadA(erase);
        Builder.LoadLFromA();
        Builder.Label(loop);
        Builder.LoadA(queueLayout.Count);
        Builder.CompareImmediate(queueLayout.Capacity);
        Builder.JumpRelative(0x38, room); // JR C
        Builder.LoadAFromL();
        Builder.StoreA(erase);
        Builder.LoadAFromH();
        Builder.StoreA(checked((ushort)(erase + 1)));
        Builder.Emit(0xC9); // RET: the queue is full
        Builder.Label(room);
        Builder.Emit(0x5E, 0x23, 0x56, 0x23); // LD E,(HL); INC HL; LD D,(HL); INC HL: the place
        Builder.LoadAFromD();
        Builder.OrAFromA();
        Builder.JumpRelative(0x28, done); // JR Z: past the last place
        EmitJumpIfHudPlace(done, high: () => { });
        Builder.PushHl();
        Builder.LoadHl(page.Offset);
        Builder.AddHlDe();
        Builder.Emit(0x0E, 0x00); // LD C,0: the blank tile
        emitQueueCall();
        Builder.PopHl();
        Builder.JumpRelative(0x18, loop); // JR
        Builder.Label(done);
        Builder.XorA();
        Builder.StoreA(checked((ushort)(erase + 1)));
        Builder.Label(none);
    }

    // HL = a place, C = a tile: the kept cell at that place's row and column (text_cell), if any, is no longer changed.
    // With the HUD in a map of its own (#1225) a place in the HUD's rows has none: its kept cells are in that map. Without
    // a HUD those rows are none, as the screen's rows end there.
    private void EmitDrop()
    {
        var done = Builder.CreateLabel($"{DropLabel}_done");
        var cellZero = queueLayout.CellZero;
        Builder.Label(DropLabel);
        Builder.PushBc();
        Builder.PushHl();
        Builder.LoadAFromL();
        Builder.SubtractAImmediate(cellZero & 0xFF);
        Builder.LoadEFromA();
        Builder.LoadAFromH();
        Builder.SbcAImmediate(cellZero >> 8);
        Builder.LoadDFromA(); // DE = the place's bytes past the tilemap's first
        for (var halving = 0; halving < BitOperations.TrailingZeroCount(queueLayout.CellBytes); halving++)
        {
            Builder.Emit(0xCB, 0x3A, 0xCB, 0x1B); // SRL D; RR E
        }

        Builder.LoadAFromE();
        Builder.AndImmediate(Z80FamilyCellWriteQueueLayout.Columns - 1);
        Builder.LoadCFromA(); // C = the column
        for (var halving = 0; halving < BitOperations.TrailingZeroCount(Z80FamilyCellWriteQueueLayout.Columns); halving++)
        {
            Builder.Emit(0xCB, 0x3A, 0xCB, 0x1B); // SRL D; RR E: E = the row
        }

        Builder.LoadAFromE();
        if (layout.HudCellZero is not null)
        {
            Builder.CompareImmediate(kept.HudTop);
            Builder.JumpRelative(0x30, done); // JR NC: a HUD row, whose cells are in the HUD's map
        }

        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpRelative(0x30, done); // JR NC: not kept
        Builder.Emit(0x23); // INC HL: whether it changed
        Builder.XorA();
        Builder.Emit(0x77); // LD (HL),A: no longer changed
        Builder.Label(done);
        Builder.PopHl();
        Builder.PopBc();
        Builder.Emit(0xC9); // RET
    }
}
