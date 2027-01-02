namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's per-compilation Master System / Game Gear RAM reservations. Every block is carved on demand from the
/// target's RAM allocator (<see cref="IZ80FamilyRamAllocator"/>) only when the program uses that family, and the
/// fields of each block, in order, are declared here rather than in <c>RetroSharp.MasterSystem</c>.
/// </summary>
internal sealed class Portable2DMasterSystemRam
{
    internal CameraBlock? Camera { get; private set; }

    internal CameraEdgesBlock? CameraEdges { get; private set; }

    internal SceneRowsBlock? SceneRows { get; private set; }

    internal ScenePageBlock? ScenePage { get; private set; }

    internal ScenePrintsBlock? ScenePrints { get; private set; }

    internal StagedRowBlock? StagedRow { get; private set; }

    internal StagedColumnBlock? StagedColumn { get; private set; }

    internal BandsBlock? Bands { get; private set; }

    internal WorldActivationBlock? WorldActivation { get; private set; }

    internal DisplayHoldBlock? DisplayHold { get; private set; }

    internal CollisionBlock? Collision { get; private set; }

    internal TileTouchBlock? TileTouch { get; private set; }

    internal Z80FamilyTextCellsBlock? TextCells { get; private set; }

    internal HudSpritesBlock? HudSprites { get; private set; }

    internal TileChangesBlock? TileChanges { get; private set; }

    internal TileChangeScratchBlock? TileChangeScratch { get; private set; }

    internal RedrawQueueBlock? RedrawQueue { get; private set; }

    internal CollectiblesBlock? Collectibles { get; private set; }

    internal ColumnListBlock? ColumnList { get; private set; }

    internal CollectibleRowsBlock? CollectibleRows { get; private set; }

    internal SpritePassesBlock? SpritePasses { get; private set; }

    internal SpriteTableBlock? SpriteTable { get; private set; }

    internal SpriteDrawBlock? SpriteDraw { get; private set; }

    internal PagedSpritesBlock? PagedSprites { get; private set; }

    internal SpriteEffectBlock? SpriteEffect { get; private set; }

    internal AudioBlock? Audio { get; private set; }

    /// <summary>
    /// The sprites' RAM (#4919): the passes' marks and entries, the table's state and the draw's for a program that draws
    /// sprites, the paged sprites' queue and the records of the program's <paramref name="pagedSlots"/> instances, and the
    /// recolored palette entries' state for a program whose draws show Flash or Glow. The sprites' blocks are the first
    /// the library reserves, so the passes' alignment pads from the pool's start and the paged sprites' page follows them.
    /// </summary>
    internal void ReserveSprites(IZ80FamilyRamAllocator ram, bool draws, int pagedSlots, bool recolors)
    {
        if (draws)
        {
            SpritePasses = ram.Reserve(fields => new SpritePassesBlock(fields));
        }

        if (pagedSlots > 0)
        {
            PagedSprites = ram.Reserve(fields => new PagedSpritesBlock(fields, pagedSlots));
        }

        if (draws)
        {
            SpriteTable = ram.Reserve(fields => new SpriteTableBlock(fields));
            SpriteDraw = ram.Reserve(fields => new SpriteDrawBlock(fields));
        }

        if (recolors)
        {
            SpriteEffect = ram.Reserve(fields => new SpriteEffectBlock(fields));
        }
    }

    /// <summary>
    /// The PSG player's state, for a program that plays audio (#4827). It is the last block the library reserves, so its
    /// small alignment pads after the others' larger ones.
    /// </summary>
    internal void ReserveAudio(IZ80FamilyRamAllocator ram) =>
        Audio = ram.Reserve(fields => new AudioBlock(fields));

    /// <summary>
    /// The camera's state, each block only for the program whose paths read it: its position, for a camera that resets
    /// or whose position a path reads; its edges, for a camera the program places; the band of rows written again, for
    /// a camera that stages the scene's rows; and the staged row, 32-aligned so a column's byte never crosses a page,
    /// for one that streams rows or stages the scene's. The camera's blocks are the first the library reserves, at the
    /// pool's start, so the aligned row comes first there and pads less than after the others.
    /// </summary>
    internal void ReserveCamera(IZ80FamilyRamAllocator ram, bool position, bool edges, bool sceneRows, bool stagedRow)
    {
        if (stagedRow)
        {
            StagedRow = ram.Reserve(fields => new StagedRowBlock(fields));
        }

        if (position)
        {
            Camera = ram.Reserve(fields => new CameraBlock(fields));
        }

        if (edges)
        {
            CameraEdges = ram.Reserve(fields => new CameraEdgesBlock(fields));
        }

        if (sceneRows)
        {
            SceneRows = ram.Reserve(fields => new SceneRowsBlock(fields));
        }
    }

    /// <summary>
    /// The state of the page that covers the scene, for a program that calls its operation: its hold of the display where
    /// frame waits publish it, its rows where it shows over a band of them, and the HUD's byte where it may cover the HUD.
    /// </summary>
    internal void ReserveScenePage(IZ80FamilyRamAllocator ram, bool published, bool band, bool hud) =>
        ScenePage = ram.Reserve(fields => new ScenePageBlock(fields, published, band, hud));

    /// <summary>Whether the scene printed a kept cell, for a program that saves those cells while a page covers them.</summary>
    internal void ReserveScenePrints(IZ80FamilyRamAllocator ram) =>
        ScenePrints = ram.Reserve(fields => new ScenePrintsBlock(fields));

    /// <summary>
    /// The column a camera that streams columns stages when its step queues one, in a program that collects or changes
    /// tiles (#4715) or shows <paramref name="bands"/>: at the start of a page, so its routines reach a row's byte by the
    /// row alone. Reserved after the tile changes' blocks, whose smaller alignments then pad little.
    /// </summary>
    internal void ReserveStagedColumn(IZ80FamilyRamAllocator ram, int nameTableRows, bool bands) =>
        StagedColumn = ram.Reserve(fields => new StagedColumnBlock(fields, nameTableRows, bands));

    /// <summary>The state of the bands of a program's scenes, of which one scene has <paramref name="bands"/> at most.</summary>
    internal void ReserveBands(IZ80FamilyRamAllocator ram, int bands, int cells) =>
        Bands = ram.Reserve(fields => new BandsBlock(fields, bands, cells));

    /// <summary>
    /// The state of a program that activates scenes: what every one keeps, then the active scene's size where the scenes
    /// differ in size, the column and the row the camera starts at over it where its descriptor gives them, and whether it
    /// repeats horizontally where the program mixes both kinds of scene.
    /// </summary>
    internal void ReserveWorldActivation(IZ80FamilyRamAllocator ram, bool sizes, bool startColumn, bool startRow, bool repeats) =>
        WorldActivation = ram.Reserve(fields => new WorldActivationBlock(fields, sizes, startColumn, startRow, repeats));

    /// <summary>
    /// Whether the boot or a registered follow holds the display off, apart from the activation's state because a program
    /// with one scene that no call activates may hold its boot's display too (#2370).
    /// </summary>
    internal void ReserveDisplayHold(IZ80FamilyRamAllocator ram) =>
        DisplayHold = ram.Reserve(fields => new DisplayHoldBlock(fields));

    /// <summary>
    /// The state of the box queries and the reads of a cell's kind, whose X a query of a world's box passes in a register
    /// (<paramref name="originX"/>) and whose last row only a query that answers a row reads (<paramref name="rowEnd"/>).
    /// </summary>
    internal void ReserveCollision(IZ80FamilyRamAllocator ram, bool originX, bool rowEnd) =>
        Collision = ram.Reserve(fields => new CollisionBlock(fields, originX, rowEnd));

    /// <summary>The answer Scene.TouchTiles' walk builds row by row (#3703).</summary>
    internal void ReserveTileTouch(IZ80FamilyRamAllocator ram) =>
        TileTouch = ram.Reserve(fields => new TileTouchBlock(fields));

    /// <summary>
    /// The state of Scene.Collect and Scene.SetTile (#1444, #1502), each block only for the program whose paths read it:
    /// the shared routines' scratch and the column list of one that collects or sets tiles, which need no alignment and
    /// fill the pool's start up to the 32-byte boundary of its redraw queue; the change list of one that sets tiles, in
    /// one page; the bits of one that collects; and the row list of one whose camera stages rows with their changed and
    /// collected cells.
    /// </summary>
    internal void ReserveTileChanges(IZ80FamilyRamAllocator ram, bool collects, bool setsTiles, bool rowLists)
    {
        if (!collects && !setsTiles)
        {
            return;
        }

        ReserveTileChangeScratch(ram);
        ColumnList = ram.Reserve(fields => new ColumnListBlock(fields));
        RedrawQueue = ram.Reserve(fields => new RedrawQueueBlock(fields));
        if (setsTiles)
        {
            TileChanges = ram.Reserve(fields => new TileChangesBlock(fields));
        }

        if (collects)
        {
            Collectibles = ram.Reserve(fields => new CollectiblesBlock(fields));
        }

        if (rowLists)
        {
            CollectibleRows = ram.Reserve(fields => new CollectibleRowsBlock(fields));
        }
    }

    /// <summary>
    /// The scratch of the shared tile-change routines and the cell they locate, which Scene.Collect, Scene.SetTile and the
    /// reads of a cell's kind (Scene.TileKindAt, Scene.TouchTiles) share: reserved once, by whichever of them comes first.
    /// </summary>
    internal void ReserveTileChangeScratch(IZ80FamilyRamAllocator ram) =>
        TileChangeScratch ??= ram.Reserve(fields => new TileChangeScratchBlock(fields));

    /// <summary>
    /// The run-time text cells (#3233, <see cref="Z80FamilyTextCellLayout"/>): <paramref name="cells"/> kept cells, those
    /// the prints keep and, in a program whose page saves the scene's prints, the ones outside the HUD again. None in a
    /// program that keeps no cell.
    /// </summary>
    internal void ReserveTextCells(IZ80FamilyRamAllocator ram, int cells) =>
        TextCells = Z80FamilyTextCellsBlock.Reserve(ram, cells);

    /// <summary>The cursors of the <paramref name="rows"/> rows of a HUD drawn with sprites (#3241), and the byte that says it is drawn.</summary>
    internal void ReserveHudSprites(IZ80FamilyRamAllocator ram, int rows) =>
        HudSprites = ram.Reserve(fields => new HudSpritesBlock(fields, rows));

    /// <summary>
    /// The camera's position (#1566): the position the screen shows and the one Camera.SetPosition asked for, as words;
    /// the source row and name-table row of the top edge tile; and the vertical scroll register (the camera's Y modulo
    /// 224). A camera's reset clears the whole block.
    /// </summary>
    internal sealed class CameraBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera";

        internal RamField XLow { get; } = ram.Field(2, "camera");

        internal RamField YLow { get; } = ram.Field(2, "camera");

        internal RamField TargetXLow { get; } = ram.Field(2, "camera");

        internal RamField TargetYLow { get; } = ram.Field(2, "camera");

        internal RamField TopSource { get; } = ram.Field(1, "camera");

        internal RamField TopSlot { get; } = ram.Field(1, "camera");

        internal RamField VScroll { get; } = ram.Field(1, "camera");
    }

    /// <summary>
    /// The edges of a camera the program places: the source columns (words) of the left and right edge tiles, the source
    /// row and name-table row of the bottom edge tile, and one past the last tile of the column being written, where its
    /// source wraps; then the column and the row a step brought into view and left for the frame wait to write (0: none,
    /// <see cref="PendingForward"/>: the leading column or the bottom row, <see cref="PendingBack"/>: the left column or
    /// the top row), whether the camera moved since the last frame wait, which then takes no other step (#1571), and the
    /// pixels the walk toward the target may still move on the axis it steps this frame (#1790).
    /// </summary>
    internal sealed class CameraEdgesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_edges";

        internal const byte PendingForward = 1;
        internal const byte PendingBack = 2;

        internal RamField LeftSource { get; } = ram.Field(2, "camera edges");

        internal RamField RightSource { get; } = ram.Field(2, "camera edges");

        internal RamField BottomSource { get; } = ram.Field(1, "camera edges");

        internal RamField BottomSlot { get; } = ram.Field(1, "camera edges");

        internal RamField ColumnEnd { get; } = ram.Field(1, "camera edges");

        internal RamField PendingColumn { get; } = ram.Field(1, "camera edges");

        internal RamField PendingRow { get; } = ram.Field(1, "camera edges");

        internal RamField Moved { get; } = ram.Field(1, "camera edges");

        internal RamField PixelsLeft { get; } = ram.Field(2, "camera edges");
    }

    /// <summary>
    /// A band of the scene's rows being written again (#3975), which a page over a band of rows starts (#4012,
    /// <see cref="Portable2DMasterSystemScenePage"/>): the band's next row, counted from the screen's first, and the rows
    /// it still has to write; the source row and the name-table row of the band's row the stage holds; whether the staged
    /// row is the band's and waits for the vertical blank; the first screen row the band writes blank, a page's, in place
    /// of the scene's cells (<see cref="NoBlank"/> when every row is the scene's); and, under a page that may cover the HUD's rows (#4282), whether it writes the rows past the playfield's
    /// blank too.
    /// </summary>
    internal sealed class SceneRowsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_rows";

        /// <summary>The <see cref="Blank"/> value of a band whose rows are all the scene's.</summary>
        internal const byte NoBlank = 0xFF;

        internal RamField Row { get; } = ram.Field(1, "scene rows");

        internal RamField Count { get; } = ram.Field(1, "scene rows");

        internal RamField Source { get; } = ram.Field(1, "scene rows");

        internal RamField Slot { get; } = ram.Field(1, "scene rows");

        internal RamField Staged { get; } = ram.Field(1, "scene rows");

        internal RamField Blank { get; } = ram.Field(1, "scene rows");

        internal RamField HudBlank { get; } = ram.Field(1, "scene rows");
    }

    /// <summary>Nonzero once a run-time print wrote a kept cell of the scene outside the HUD (#4788); 0 after a scene activation.</summary>
    internal sealed class ScenePrintsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_prints";

        internal RamField Printed { get; } = ram.Field(1, "scene prints");
    }

    /// <summary>
    /// The row a camera that streams rows stages outside the vertical blank, or a band's row (#2232, #3975): the tile of
    /// each of the 32 name-table columns, which the row's edge list patches in a program that collects or sets tiles and
    /// the commit copies to the name table. 32-aligned, so a column's byte never crosses a page.
    /// </summary>
    internal sealed class StagedRowBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_staged_row";

        public static int Alignment => 32;

        internal RamField Tiles { get; } = ram.Field(32, "camera staged row");
    }

    /// <summary>
    /// The column a camera that streams columns stages when its step queues one, in a program that collects or changes
    /// tiles (#4715): the tile of each of the 28 name-table rows, which the column's collected and changed cells are
    /// written into and the commit copies to the name table. At the start of a page, so its routines reach a row's byte
    /// by the row alone. In a program with bands, who moves each of those rows follows, 0 for the scene or a band from 1, at
    /// <see cref="MoversOffset"/>, whose bits below it hold a row.
    /// </summary>
    internal sealed class StagedColumnBlock(RamBlockFields ram, int nameTableRows, bool movers) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_staged_column";

        public static int Alignment => 256;

        private const int MoversOffset = 32;

        internal RamField Tiles { get; } = ram.Field(nameTableRows, "camera staged column");

        private RamField Gap { get; } = ram.Field(MoversOffset - nameTableRows, used: movers);

        internal RamField Movers { get; } = ram.Field(nameTableRows, "camera staged column", used: movers);
    }

    /// <summary>
    /// The bands of the scene that move across at a speed of their own: the camera's X their positions were worked out for,
    /// and the scratch of that; the position the row being staged shows from, and the scene's column it starts at; the band
    /// whose columns are being staged and the place of a column in a row of the name table, in bytes; for the scene and
    /// each band, its position and the column the name table holds it from, both words; and the cells the commit
    /// writes, how many, whether they are more than a column's and where the next goes, each a VDP write command and a name table entry.
    /// </summary>
    internal sealed class BandsBlock(RamBlockFields ram, int bands, int cells) : RamBlock(ram), IRamBlock
    {
        private const int MoverBytes = 4;

        private const int CellBytes = 4;

        public static string Name => "camera_bands";

        internal RamField PlacedX { get; } = ram.Field(2, "camera bands");

        internal RamField Placing { get; } = ram.Field(LayerMotion.ScratchBytes, "camera bands");

        internal RamField RowX { get; } = ram.Field(2, "camera bands");

        internal RamField RowLeft { get; } = ram.Field(2, "camera bands");

        internal RamField Band { get; } = ram.Field(1, "camera bands");

        internal RamField Place { get; } = ram.Field(1, "camera bands");

        internal RamField Movers { get; } = ram.Field(MoverBytes * (bands + 1), "camera bands");

        internal RamField Count { get; } = ram.Field(1, "camera bands");

        internal RamField SecondColumn { get; } = ram.Field(1, "camera bands");

        internal RamField NextCell { get; } = ram.Field(2, "camera bands");

        internal RamField Cells { get; } = ram.Field(CellBytes * cells, "camera bands");

        /// <summary>The place of the scene, 0, or of a band, from 1.</summary>
        internal ushort Mover(int index) => (ushort)(Movers + (MoverBytes * index));
    }

    /// <summary>The state of the page that covers the scene (<see cref="Portable2DMasterSystemScenePage"/>, #3746).</summary>
    internal sealed class ScenePageBlock(RamBlockFields ram, bool published, bool band, bool hud) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_page";

        /// <summary>The state the program last set: bit 0 while the run-time prints are the page's, bit 1 while the display is to show it.</summary>
        internal RamField State { get; } = ram.Field(1, "scene page");

        /// <summary>
        /// What the name table shows: 0 the scene, 1 the page, 3 a page to blank for its next use, and 2 the rows of a page
        /// over a band of rows while they are being written, blank or with the scene's cells again.
        /// </summary>
        internal RamField Shown { get; } = ram.Field(1, "scene page");

        /// <summary>Not zero while the page's publication holds the display off for the frame wait's vertical blank to turn on.</summary>
        internal RamField Held { get; } = ram.Field(1, "scene page", used: published);

        /// <summary>The first screen row the program last gave the page (#4012), 0 for the whole playfield.</summary>
        internal RamField Row { get; } = ram.Field(1, "scene page", used: band);

        /// <summary>
        /// The first screen row from which the name table holds a page's rows, blank or printed, in place of the scene's; 0
        /// while it holds none, or the whole page.
        /// </summary>
        internal RamField Band { get; } = ram.Field(1, "scene page", used: band);

        /// <summary>
        /// Not zero while the name table's rows at the HUD's are a page's, or a band that starts writing them so, which hides
        /// the HUD (#4282).
        /// </summary>
        internal RamField Hud { get; } = ram.Field(1, "scene page", used: hud);
    }

    /// <summary>
    /// The scene on screen and the one Scene.BeginActivate asked for, as 1-based scene ids (0: none); the data banks of the
    /// active scene's tile columns and flag rows, which the camera and the collision readers map; the pending scene's next
    /// transfer, then the one being copied: where its bytes come from, how many are left, the VDP command word of where
    /// they go, which a descriptor gives in that order, and the source's bank; and what a descriptor gives in one copy: the
    /// active scene's line-table bounds in slot 2 (the tile columns' start and end and the flag rows' start, #4577), then,
    /// in a program whose scenes differ in size (#2271), its width and height in tiles and the rows of it a camera that
    /// scrolls only horizontally holds. After them, for the programs that have them, the column and the row the camera
    /// starts at over it, signed bytes (#3524, #3635), and 1 while it repeats horizontally, 0 otherwise (#4016).
    /// </summary>
    internal sealed class WorldActivationBlock(RamBlockFields ram, bool sizes, bool startColumn, bool startRow, bool repeats) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_activation";

        /// <summary>The bytes of the line-table bounds, <see cref="TilesStart"/> to <see cref="FlagsStart"/>.</summary>
        internal const int TableBytes = 6;

        /// <summary>The bytes of the size, <see cref="WidthLow"/> to <see cref="BandRows"/>, right after the bounds.</summary>
        internal const int SizeBytes = 5;

        internal RamField ActiveWorld { get; } = ram.Field(1, "world activation");

        internal RamField PendingWorld { get; } = ram.Field(1, "world activation");

        internal RamField TilesBank { get; } = ram.Field(1, "world activation");

        internal RamField FlagsBank { get; } = ram.Field(1, "world activation");

        internal RamField NextTransfer { get; } = ram.Field(1, "world activation");

        internal RamField Source { get; } = ram.Field(2, "world activation");

        internal RamField Remaining { get; } = ram.Field(2, "world activation");

        internal RamField Destination { get; } = ram.Field(2, "world activation");

        internal RamField SourceBank { get; } = ram.Field(1, "world activation");

        private RamField Table { get; } = ram.Field(TableBytes);

        internal RamField TilesStart { get; } = ram.Field(2, "world activation", over: nameof(Table));

        internal RamField TilesEnd { get; } = ram.Field(2, "world activation", over: nameof(Table));

        internal RamField FlagsStart { get; } = ram.Field(2, "world activation", over: nameof(Table));

        private RamField Size { get; } = ram.Field(SizeBytes, used: sizes);

        internal RamField WidthLow { get; } = ram.Field(2, "world activation", used: sizes, over: nameof(Size));

        internal RamField HeightLow { get; } = ram.Field(2, "world activation", used: sizes, over: nameof(Size));

        internal RamField BandRows { get; } = ram.Field(1, "world activation", used: sizes, over: nameof(Size));

        internal RamField StartColumn { get; } = ram.Field(1, "world activation", used: startColumn);

        internal RamField StartRow { get; } = ram.Field(1, "world activation", used: startRow);

        internal RamField RepeatsHorizontally { get; } = ram.Field(1, "world activation", used: repeats);
    }

    /// <summary>
    /// The PSG player's state (Portable2DMasterSystemAudio). First the music's shadow: the last latch byte of each of the
    /// eight PSG registers, then the data byte of each tone, which the block's alignment keeps on one page, where the
    /// player reaches a register's latch by its low byte. Then the music: playing or not, its next event, the frames until
    /// it, and the event its end continues at; the sound effect: the channels it owns (0 when none plays), its next event
    /// and the frames until it; and, when streams live in data banks, the banks the music, the effect and the music's
    /// loop event are read from.
    /// </summary>
    internal sealed class AudioBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "audio";

        public static int Alignment => 16;

        internal RamField ShadowLatches { get; } = ram.Field(8, Name);

        internal RamField ShadowData { get; } = ram.Field(3, Name);

        internal RamField MusicActive { get; } = ram.Field(1, Name);

        internal RamField MusicPointer { get; } = ram.Field(2, Name);

        internal RamField MusicWait { get; } = ram.Field(1, Name);

        internal RamField MusicLoop { get; } = ram.Field(2, Name);

        internal RamField SfxMask { get; } = ram.Field(1, Name);

        internal RamField SfxPointer { get; } = ram.Field(2, Name);

        internal RamField SfxWait { get; } = ram.Field(1, Name);

        internal RamField MusicBank { get; } = ram.Field(1, Name);

        internal RamField SfxBank { get; } = ram.Field(1, Name);

        internal RamField MusicLoopBank { get; } = ram.Field(1, Name);
    }

    /// <summary>
    /// Nonzero while the display is the program's to show: a commit then leaves it off once Camera.Follow is registered in
    /// a program that shows each scene itself (bit 0, #1507), and the boot leaves it off for a follow's first settle (#2370)
    /// or the first activation (#3384) (bit 1).
    /// </summary>
    internal sealed class DisplayHoldBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "display_hold";

        internal RamField HoldsDisplay { get; } = ram.Field(1, "display hold");
    }

    /// <summary>
    /// Where a query's box starts, as words: the world pixel, or for a camera query the screen X, a byte or, for a camera
    /// box's that is a word, the signed word; then the world column of the tile it starts in, how many columns the box
    /// covers, and its tile rows counted from the one it starts in to the last it probes.
    /// </summary>
    internal sealed class CollisionBlock(RamBlockFields ram, bool originX, bool rowEnd) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collision";

        internal RamField OriginXLow { get; } = ram.Field(2, "collision", used: originX);

        internal RamField OriginYLow { get; } = ram.Field(2, "collision");

        internal RamField ColumnLow { get; } = ram.Field(2, "collision");

        internal RamField ColumnCount { get; } = ram.Field(1, "collision");

        internal RamField RowEnd { get; } = ram.Field(1, "collision", used: rowEnd);
    }

    /// <summary>
    /// The read of the rows of a box of cells that hold a kind (#3703), behind Scene.TouchTiles: the rows found so far, the
    /// bit of the row being read and the first column found so far (#4773).
    /// </summary>
    internal sealed class TileTouchBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_touch";

        internal RamField Mask { get; } = ram.Field(1, "tile touch");

        internal RamField RowBit { get; } = ram.Field(1, "tile touch");

        internal RamField FirstColumn { get; } = ram.Field(1, "tile touch");
    }

    /// <summary>
    /// A cursor a row of a HUD drawn with sprites (#3241), the column its walk starts at; after them, the byte that says
    /// the HUD is drawn: 0 once a print to its cells may have changed them, which the RAM clear gives at boot, so the next
    /// frame wait draws it (#4515, #4517).
    /// </summary>
    internal sealed class HudSpritesBlock(RamBlockFields ram, int rows) : RamBlock(ram), IRamBlock
    {
        public static string Name => "hud_sprites";

        internal RamField Cursors { get; } = ram.Field(rows, "hud sprites");

        internal RamField Drawn { get; } = ram.Field(1, "hud sprites");
    }

    /// <summary>
    /// Scene.SetTile's change list (#1502): the count of changes and each change (the authored column, the authored row
    /// and the tile's number), in one page, so the block is 128-aligned.
    /// </summary>
    internal sealed class TileChangesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_changes";

        public static int Alignment => 128;

        internal RamField Count { get; } = ram.Field(1, "tile changes");

        internal RamField Entries { get; } = ram.Field(WorldTileChanges.Capacity * WorldTileChanges.EntryBytes, "tile changes");
    }

    /// <summary>
    /// The scratch of the shared tile-change routines (ADR 0016 D3.2), whose world pixel Scene.Collect's probes and the
    /// reads of a cell's kind use too (#1669).
    /// </summary>
    internal sealed class TileChangeScratchBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_change_scratch";

        internal RamField Tile { get; } = ram.Field(1);

        internal RamField Column { get; } = ram.Field(1);

        internal RamField Row { get; } = ram.Field(1);

        internal RamField Mask { get; } = ram.Field(1);

        internal RamField TilesLow { get; } = ram.Field(2);

        internal RamField XLow { get; } = ram.Field(2, "tile change scratch");

        internal RamField YLow { get; } = ram.Field(2);

        internal RamField SubColumn { get; } = ram.Field(1);

        internal RamField CellRow { get; } = ram.Field(1);

        internal RamField Left { get; } = ram.Field(1);

        internal RamField LocatedColumnLow { get; } = ram.Field(2, "tile change scratch");

        internal RamField LocatedRow { get; } = ram.Field(1);
    }

    /// <summary>
    /// The name-table writes that redraw collected and changed cells in a later vertical blank: the queued writes (the
    /// VDP command word and the tile), in one page, so the block is 32-aligned; their count; and the bits of a queued
    /// write's place a camera route compares, with the value they hold in the writes it drops (#3389).
    /// </summary>
    internal sealed class RedrawQueueBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "redraw_queue";

        public static int Alignment => 32;

        internal const int Capacity = 8;
        internal const int EntryBytes = 3;

        internal RamField Entries { get; } = ram.Field(Capacity * EntryBytes, "redraw queue");

        internal RamField Count { get; } = ram.Field(1, "redraw queue");

        internal RamField DropMask { get; } = ram.Field(2);

        internal RamField DropValue { get; } = ram.Field(2);
    }

    /// <summary>
    /// Scene.Collect (#1444): a bit per collectible of the active world, in one page, so the block is 32-aligned; then
    /// a call's box corner, the kind it takes, how many it took, and the index and the end of a collectible's lookup.
    /// </summary>
    internal sealed class CollectiblesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectibles";

        public static int Alignment => 32;

        internal const int BitBytes = 32;

        internal RamField Bits { get; } = ram.Field(BitBytes, "collectibles");

        internal RamField XLow { get; } = ram.Field(2, "collectibles");

        internal RamField YLow { get; } = ram.Field(2);

        internal RamField KindBits { get; } = ram.Field(1);

        internal RamField Count { get; } = ram.Field(1);

        internal RamField Index { get; } = ram.Field(1);

        internal RamField End { get; } = ram.Field(1);
    }

    /// <summary>
    /// The edge list of the column the camera has queued and not committed (ADR 0016 D3.2): its header alone (the source
    /// column, its name-table column and whether it is taken), since the column's collected and changed cells go into the
    /// staged column (#4715), then the scratch of the routines that fill it. Every program that collects or sets tiles
    /// reserves it: the shared enqueue keeps each write's source column at SourceLow, and its name-table column at
    /// TargetColumn.
    /// </summary>
    internal sealed class ColumnListBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "column_list";

        internal const byte Free = 0xFF;

        internal RamField List { get; } = ram.Field(Z80FamilyColumnLists.HeaderBytes, "column list");

        internal RamField ListLow { get; } = ram.Field(2);

        internal RamField SourceLow { get; } = ram.Field(2);

        internal RamField TargetColumn { get; } = ram.Field(1, "column list");

        internal RamField Scratch { get; } = ram.Field(1);

        internal RamField Tile { get; } = ram.Field(1);
    }

    /// <summary>
    /// The row a camera stages with its collected and changed cells, under one that streams rows over a world whose tiles
    /// change (#1503) or for a band of rows (#3984): the scratch of the routines that fill the row's edge list and join a
    /// write to it (ADR 0016 D3.2), then that list: its source row, its name-table row, its span, its count and up to 32
    /// writes of a VDP command and a tile, one per name-table column of its row; then the tiles a fill reads.
    /// </summary>
    internal sealed class CollectibleRowsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectible_rows";

        internal const int Entries = 32;

        internal RamField ListLow { get; } = ram.Field(2, "collectible rows");

        internal RamField SourceRow { get; } = ram.Field(1);

        internal RamField TargetRow { get; } = ram.Field(1);

        internal RamField Span { get; } = ram.Field(4);

        internal RamField LocalColumn { get; } = ram.Field(1);

        internal RamField LocalColumnHigh { get; } = ram.Field(1);

        internal RamField Joined { get; } = ram.Field(1);

        internal RamField Capacity { get; } = ram.Field(1);

        internal RamField CountLow { get; } = ram.Field(2);

        internal RamField SubRow { get; } = ram.Field(1);

        internal RamField List { get; } = ram.Field(Z80FamilyRowLists.HeaderBytes + (Entries * 3), "collectible rows");

        internal RamField TilesLow { get; } = ram.Field(2);
    }

    /// <summary>
    /// For each hardware sprite that starts a draw's pass, the mark of the period in which the pass last took entries of
    /// the shadow, and the first entry it took at the same place of the next page (#4516): the table's routines move from
    /// one to the other with the page alone, so the marks stay within a page (the alignment) and the entries lie a page on.
    /// </summary>
    internal sealed class SpritePassesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_passes";

        public static int Alignment => 64;

        private const int PageBytes = 0x100;

        internal RamField PassMarks { get; } = ram.Field(MasterSystemLoweringMemory.Sprites.HardwareSpriteCount, "sprites");

        internal RamField BetweenTables { get; } = ram.Field(PageBytes - MasterSystemLoweringMemory.Sprites.HardwareSpriteCount);

        internal RamField PassEntries { get; } = ram.Field(MasterSystemLoweringMemory.Sprites.HardwareSpriteCount, "sprites");
    }

    /// <summary>
    /// The sprite table's state (#4516, Z80FamilySpriteTable): the end of the shadow the last publication wrote, the next
    /// entry a draw's pass takes and the mark of the sprites' period.
    /// </summary>
    internal sealed class SpriteTableBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_table";

        internal RamField PublishedEnd { get; } = ram.Field(1, "sprites");

        internal RamField Cursor { get; } = ram.Field(1, "sprites");

        internal RamField Mark { get; } = ram.Field(1, "sprites");
    }

    /// <summary>The draw being written: its position as signed words and the screen X of the piece being placed.</summary>
    internal sealed class SpriteDrawBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_draw";

        internal RamField XLow { get; } = ram.Field(2, "sprites");

        internal RamField YLow { get; } = ram.Field(2, "sprites");

        internal RamField PieceX { get; } = ram.Field(1, "sprites");
    }

    /// <summary>
    /// The paged sprites' state (#4587): at a page's start, the FIFO queue of the slots waiting for their upload, which its
    /// routines index with L alone, then its head, tail and count, the tile base a draw adds to its pieces, whether the
    /// frame end uploaded tiles, the upload cursor the vertical blank resumes and the scratch of a slot's selection; then,
    /// on the next page, so a slot's record is its index times 8 above it, the record of each slot: its shown, other and
    /// loading frames (words, 0 for none and f + 1 for frame f), the buffer it shows and whether a draw claimed it this
    /// period.
    /// </summary>
    internal sealed class PagedSpritesBlock(RamBlockFields ram, int slots) : RamBlock(ram), IRamBlock
    {
        public static string Name => "paged_sprites";

        public static int Alignment => PageBytes;

        private const int PageBytes = 0x100;

        internal const int MaxSlots = 64;
        internal const int QueueEntries = MaxSlots;
        internal const int BytesPerSlot = 8;
        internal const int ShownFrameLoOffset = 0;
        internal const int ShownFrameHiOffset = 1;
        internal const int OtherFrameLoOffset = 2;
        internal const int OtherFrameHiOffset = 3;
        internal const int LoadingFrameLoOffset = 4;
        internal const int LoadingFrameHiOffset = 5;
        internal const int ShownBufferBitOffset = 6;
        internal const int ClaimFlagOffset = 7;
        private const int StateBytes = 15;

        internal RamField Queue { get; } = ram.Field(QueueEntries, "paged sprites");

        internal RamField QueueHead { get; } = ram.Field(1, "paged sprites");

        internal RamField QueueTail { get; } = ram.Field(1, "paged sprites");

        internal RamField QueueCount { get; } = ram.Field(1, "paged sprites");

        internal RamField DrawTileBase { get; } = ram.Field(1, "paged sprites");

        internal RamField Uploaded { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorSlot { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorRemain { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorBank { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorSrcLo { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorSrcHi { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorVramLo { get; } = ram.Field(1, "paged sprites");

        internal RamField CursorVramHi { get; } = ram.Field(1, "paged sprites");

        internal RamField UploadBudget { get; } = ram.Field(1, "paged sprites");

        internal RamField UploadVisits { get; } = ram.Field(1, "paged sprites");

        internal RamField SelectScratch { get; } = ram.Field(1, "paged sprites");

        internal RamField BeforeSlots { get; } = ram.Field(PageBytes - QueueEntries - StateBytes);

        internal RamField Slots { get; } = ram.Field(slots * BytesPerSlot, "paged sprites");

        internal byte QueuePage => (byte)(Queue >> 8);

        internal byte SlotsPage => (byte)(Slots >> 8);

        internal ushort SlotAddress(int slotIndex, int offset = 0) =>
            checked((ushort)(Slots + (slotIndex * BytesPerSlot) + offset));
    }

    /// <summary>
    /// The sprite palette entries Flash and Glow recolor (#4637): what the draws ask of the next frame wait and whether
    /// the draw being made shows its sprite's recolored copy.
    /// </summary>
    internal sealed class SpriteEffectBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_effect";

        internal RamField Asked { get; } = ram.Field(1, "sprite effect");

        internal RamField Recolored { get; } = ram.Field(1, "sprite effect");
    }
}
