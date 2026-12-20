namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's RAM reservations of one NES build attempt. Every block is reserved on demand from the target's allocator
/// (<see cref="INesRamAllocator"/>) only when the program uses that family, and the fields of each block, in order, are
/// declared here rather than in <c>RetroSharp.NES</c>.
/// </summary>
internal sealed class Portable2DNesRam(Portable2DNesRam.WorldPackRam worldPack)
{
    /// <summary>The world pack's blocks, which outlive this attempt's other blocks (see <see cref="WorldPackRam"/>).</summary>
    internal WorldPackRam WorldPack => worldPack;

    internal AudioBlock? Audio { get; private set; }

    internal AudioStateBlock? AudioState { get; private set; }

    internal CameraBlock? Camera { get; private set; }

    internal CameraControlBlock? CameraControl { get; private set; }

    internal PackedCameraBlock? PackedCamera { get; private set; }

    internal CollectiblesBlock? Collectibles { get; private set; }

    internal TileChangeScratchBlock? TileChangeScratch { get; private set; }

    internal TileChangeSplitBlock? TileChangeSplit { get; private set; }

    internal RedrawQueueBlock? RedrawQueue { get; private set; }

    internal TileChangesBlock? TileChanges { get; private set; }

    internal WorldActivationBlock? WorldActivation { get; private set; }

    internal WorldActivationUploadBlock? WorldActivationUpload { get; private set; }

    internal DisplayHoldBlock? DisplayHold { get; private set; }

    internal SceneRowsBlock? SceneRows { get; private set; }

    internal TextCellsBlock? TextCells { get; private set; }

    internal ScenePageBlock? ScenePage { get; private set; }

    internal ScenePageBandBlock? ScenePageBand { get; private set; }

    internal DrawOperandsBlock? DrawOperands { get; private set; }

    internal SpriteEffectBlock? SpriteEffect { get; private set; }

    /// <summary>
    /// The audio driver's bytes, for a program that has it: its stream pointers in zero page, from the top of the
    /// program's locals, and its channel, bank and tick state, the first of the libraries' blocks in each.
    /// </summary>
    internal void ReserveAudio(INesRamAllocator ram)
    {
        Audio = ram.Reserve(fields => new AudioBlock(fields), NesRamSpace.ZeroPage);
        AudioState = ram.Reserve(fields => new AudioStateBlock(fields));
    }

    /// <summary>
    /// The camera's bytes, for a program with a camera: its zero page, from the top of the program's locals, and
    /// its control bytes, reserved first so that they take the work RAM's first run.
    /// </summary>
    internal void ReserveCamera(INesRamAllocator ram)
    {
        Camera = ram.Reserve(fields => new CameraBlock(fields), NesRamSpace.ZeroPage);
        CameraControl = ram.Reserve(fields => new CameraControlBlock(fields));
    }

    /// <summary>The packed camera's slots, staging and shown position, for a camera that streams through it.</summary>
    internal void ReservePackedCamera(INesRamAllocator ram) =>
        PackedCamera = ram.Reserve(fields => new PackedCameraBlock(fields));

    /// <summary>The camera's bytes, for code that only runs in a program with a camera.</summary>
    internal CameraState CameraRam => new(Camera.Required(), CameraControl.Required());

    /// <summary>
    /// The blocks of a program that collects or sets tiles. The bits come with every such program, as its world
    /// activation clears them.
    /// </summary>
    internal void ReserveTileChanges(INesRamAllocator ram, bool setsTiles)
    {
        Collectibles = ram.Reserve(fields => new CollectiblesBlock(fields));
        ReserveTileChangeScratch(ram);
        RedrawQueue = ram.Reserve(fields => new RedrawQueueBlock(fields));
        if (setsTiles)
        {
            TileChanges = ram.Reserve(fields => new TileChangesBlock(fields));
        }
    }

    /// <summary>The scratch alone, for a program that reads a tile's kind or a box of the scene through it and changes no tile.</summary>
    internal void ReserveTileChangeScratch(INesRamAllocator ram)
    {
        TileChangeScratch ??= ram.Reserve(fields => new TileChangeScratchBlock(fields));
        TileChangeSplit ??= ram.Reserve(fields => new TileChangeSplitBlock(fields));
    }

    /// <summary>
    /// The blocks of a program that activates worlds, after the tile changes' so that those keep the addresses their page
    /// crossings were measured at, and the display hold of a program whose boot holds rendering. The state and the upload
    /// are two blocks so that each fits a run the target's own state leaves, as the tile changes fill the largest.
    /// </summary>
    internal void ReserveWorldActivation(INesRamAllocator ram, NesCameraSetupContext setup)
    {
        if (setup.HasCompiledWorlds)
        {
            WorldActivation = ram.Reserve(fields => new WorldActivationBlock(fields, setup));
            WorldActivationUpload = ram.Reserve(fields => new WorldActivationUploadBlock(fields));
        }

        if (setup.BootHoldsRendering)
        {
            DisplayHold = ram.Reserve(fields => new DisplayHoldBlock(fields));
        }
    }

    /// <summary>The scene rows' state, once the camera writes a band of rows or the whole scene again.</summary>
    internal SceneRowsBlock ReserveSceneRows(INesRamAllocator ram, bool keepsTarget) =>
        SceneRows ??= ram.Reserve(fields => new SceneRowsBlock(fields, keepsTarget));

    /// <summary>The page's state and what the first name table holds, in the zero page, for a program that covers its scene.</summary>
    internal void ReserveScenePage(INesRamAllocator ram) =>
        ScenePage = ram.Reserve(fields => new ScenePageBlock(fields), NesRamSpace.ZeroPage);

    /// <summary>The rows of a page that shows over a band of rows, a dialogue box (#4013).</summary>
    internal void ReserveScenePageBand(INesRamAllocator ram) =>
        ScenePageBand ??= ram.Reserve(fields => new ScenePageBandBlock(fields));

    /// <summary>
    /// The sprites' RAM (#4926), from the program's frame boundary: the draw's operands for a program that draws sprites,
    /// and the recolored palette's state for one whose draws show Flash or Glow in it.
    /// </summary>
    internal void ReserveSprites(INesRamAllocator ram, bool drawsSprites, bool recolorsSprites)
    {
        if (drawsSprites)
        {
            ReserveDrawOperands(ram);
        }

        if (recolorsSprites)
        {
            SpriteEffect = ram.Reserve(fields => new SpriteEffectBlock(fields));
        }
    }

    /// <summary>The operands of the shared draws and box queries, for the first family that calls through them.</summary>
    internal DrawOperandsBlock ReserveDrawOperands(INesRamAllocator ram) =>
        DrawOperands ??= ram.Reserve(fields => new DrawOperandsBlock(fields));

    /// <summary>
    /// The cells of a program that prints at run time (#3263, #4298): in the work RAM when the bytes past the staging its
    /// scenes use hold them (#3293), as they did when the staging took all its bytes, or else in cartridge PRG-RAM
    /// (#4234), whose build attempt this sends to a board that has it.
    /// </summary>
    internal void ReserveTextCells(INesRamAllocator ram, bool showsPage, SdkKeptCells kept)
    {
        if (kept.Cells.Count == 0)
        {
            return;
        }

        var saved = showsPage && kept.PrintsUncoveredScene ? kept.HudFirst : 0;
        var coversHud = kept.PageHudCells != 0;
        var bytes = new TextCellsBlock(new RamBlockFields(TextCellsBlock.Name), kept.Cells.Count, saved, coversHud).Length;
        var space = bytes <= NesWorldPackRuntimeLayout.MaximumStagingBytes - WorldPack.StagedBytes ? NesRamSpace.WorkRam : NesRamSpace.PrgRam;
        TextCells = ram.Reserve(fields => new TextCellsBlock(fields, kept.Cells.Count, saved, coversHud), space);
    }

    /// <summary>
    /// The audio driver's zero page: the pointers it reads the sound effect, the music's order and the music's frame
    /// body through, the frames the music's body still waits, and the commands left in it.
    /// </summary>
    internal sealed class AudioBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "audio";

        // A sound effect plays one frame body per audio update through this cursor.
        internal RamField SfxPointerLow { get; } = ram.Field(1, "audio");

        internal RamField SfxPointerHigh { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderPointerLow { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderPointerHigh { get; } = ram.Field(1, "audio");

        internal RamField MusicBodyPointerLow { get; } = ram.Field(1, "audio");

        internal RamField MusicBodyPointerHigh { get; } = ram.Field(1, "audio");

        internal RamField MusicTick { get; } = ram.Field(1, "audio");

        internal RamField MusicCommandCount { get; } = ram.Field(1, "audio");
    }

    /// <summary>
    /// The audio driver's state: where the music loops, which channels each owner plays, how long an effect lingers,
    /// the banks the music and the effect are read from, and the updates the packed camera's waits count.
    /// </summary>
    internal sealed class AudioStateBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "audio_state";

        internal RamField MusicLoopPointerLow { get; } = ram.Field(1, "audio");

        internal RamField MusicLoopPointerHigh { get; } = ram.Field(1, "audio");

        // One bit per 2A03 voice (pulse 1, pulse 2, triangle, noise, DPCM) the sound effect owns.
        internal RamField SfxActive { get; } = ram.Field(1, "audio");

        // The last $4015 channel enables the music and the sound effect wrote; the frame body's writer combines them
        // by SfxActive, so that neither owner's enable silences the other's channels.
        internal RamField MusicChannelEnable { get; } = ram.Field(1, "audio");

        internal RamField SfxChannelEnable { get; } = ram.Field(1, "audio");

        internal RamField SfxLinger { get; } = ram.Field(1, "audio");

        internal RamField SfxBank { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderBank { get; } = ram.Field(1, "audio");

        internal RamField MusicLoopBank { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderSegmentIndex { get; } = ram.Field(1, "audio");

        internal RamField MusicLoopSegmentIndex { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderBankTableLow { get; } = ram.Field(1, "audio");

        internal RamField MusicOrderBankTableHigh { get; } = ram.Field(1, "audio");

        internal RamField MusicEntryR7Bank { get; } = ram.Field(1, "audio");

        internal RamField MusicBodyBank { get; } = ram.Field(1, "audio");

        // The audio updates a program with a packed camera made, which tests and benchmarks count.
        internal RamField TickCount { get; } = ram.Field(1, "audio");
    }

    /// <summary>
    /// The camera's zero page: the low bytes of its position and of the tile column and row it shows, the columns a
    /// streamed column goes to and comes from, and the position a call asks for.
    /// </summary>
    internal sealed class CameraBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera";

        internal RamField X { get; } = ram.Field(1, "camera");

        internal RamField TileColumn { get; } = ram.Field(1, "camera");

        internal RamField TargetColumn { get; } = ram.Field(1, "camera");

        internal RamField SourceColumn { get; } = ram.Field(1, "camera");

        internal RamField NewX { get; } = ram.Field(1, "camera");

        internal RamField Y { get; } = ram.Field(1, "camera");

        internal RamField TileRow { get; } = ram.Field(1, "camera");

        internal RamField NewY { get; } = ram.Field(1, "camera");
    }

    /// <summary>
    /// The camera's control bytes: the edges it left for the next vertical blank and the column it streams, the high
    /// bytes of its position, whether a call applied the scroll, a walk's target and steps, and a call's target.
    /// </summary>
    internal sealed class CameraControlBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_control";

        internal RamField PendingStreamFlags { get; } = ram.Field(1, "camera");

        internal RamField PendingColumnTarget { get; } = ram.Field(1, "camera");

        internal RamField PendingColumnSource { get; } = ram.Field(1, "camera");

        internal RamField XHigh { get; } = ram.Field(1, "camera");

        internal RamField YHigh { get; } = ram.Field(1, "camera");

        internal RamField TileColumnHigh { get; } = ram.Field(1, "camera");

        internal RamField PendingColumnSourceHigh { get; } = ram.Field(1, "camera");

        internal RamField ScrollApplied { get; } = ram.Field(1, "camera");

        internal RamField WalkTarget { get; } = ram.Field(1, "camera");

        internal RamField WalkSteps { get; } = ram.Field(1, "camera");

        internal RamField WalkTargetHigh { get; } = ram.Field(1, "camera");

        internal RamField SetPositionTargetYLow { get; } = ram.Field(1, "camera");

        internal RamField SourceColumnHigh { get; } = ram.Field(1, "camera");

        internal RamField SetPositionTargetYHigh { get; } = ram.Field(1, "camera");
    }

    /// <summary>The camera's bytes as its routines read them, the zero-page ones as the byte their instructions take.</summary>
    internal sealed class CameraState(CameraBlock zeroPage, CameraControlBlock control)
    {
        internal byte X => zeroPage.X.ZeroPage();

        internal byte TileColumn => zeroPage.TileColumn.ZeroPage();

        internal byte TargetColumn => zeroPage.TargetColumn.ZeroPage();

        internal byte SourceColumn => zeroPage.SourceColumn.ZeroPage();

        internal byte NewX => zeroPage.NewX.ZeroPage();

        internal byte Y => zeroPage.Y.ZeroPage();

        internal byte TileRow => zeroPage.TileRow.ZeroPage();

        internal byte NewY => zeroPage.NewY.ZeroPage();

        internal ushort PendingStreamFlags => control.PendingStreamFlags;

        internal ushort PendingColumnTarget => control.PendingColumnTarget;

        internal ushort PendingColumnSource => control.PendingColumnSource;

        internal ushort XHigh => control.XHigh;

        internal ushort YHigh => control.YHigh;

        internal ushort TileColumnHigh => control.TileColumnHigh;

        internal ushort PendingColumnSourceHigh => control.PendingColumnSourceHigh;

        internal ushort ScrollApplied => control.ScrollApplied;

        internal ushort WalkTarget => control.WalkTarget;

        internal ushort WalkSteps => control.WalkSteps;

        internal ushort WalkTargetHigh => control.WalkTargetHigh;

        internal ushort SetPositionTargetYLow => control.SetPositionTargetYLow;

        internal ushort SourceColumnHigh => control.SourceColumnHigh;

        internal ushort SetPositionTargetYHigh => control.SetPositionTargetYHigh;
    }

    /// <summary>
    /// The packed camera's state (ADR 0015, ADR 0018): the edge a request stages for its slot, the two slots, the commit's
    /// cursor, the position and tile column the last frame showed, the pending column, and the vertical blank's share
    /// between the static band's columns and the collectible queue.
    /// </summary>
    internal sealed class PackedCameraBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "packed_camera";

        internal RamField SelectedSlot { get; } = ram.Field(1, "packed camera");

        // The staged edge: Axis to PayloadLength are consecutive, as NesPackedCameraRuntime.IndexedDescriptorRun needs.
        internal RamField CommitAxis { get; } = ram.Field(1, "packed camera");

        internal RamField CommitDirection { get; } = ram.Field(1, "packed camera");

        internal RamField CommitWorldEdgeLow { get; } = ram.Field(1, "packed camera");

        internal RamField CommitWorldEdgeHigh { get; } = ram.Field(1, "packed camera");

        internal RamField CommitTarget { get; } = ram.Field(1, "packed camera");

        internal RamField CommitOrthogonalLow { get; } = ram.Field(1, "packed camera");

        internal RamField CommitOrthogonalHigh { get; } = ram.Field(1, "packed camera");

        internal RamField CommitPayloadLength { get; } = ram.Field(1, "packed camera");

        // The direction a static band's lead fill fills in: the camera's last tile crossing.
        internal RamField FillDirection { get; } = ram.Field(1, "packed camera");

        internal RamField CommitTargetStart { get; } = ram.Field(1, "packed camera");

        internal RamField NextAxis { get; } = ram.Field(1, "packed camera");

        // The world columns the name-table ring is known to hold: the low byte of the first one and how many follow it, at
        // most the 64 ring columns. Committed columns extend it, and a camera crossing skips streaming only for a column
        // inside it.
        internal RamField ColumnWindowLow { get; } = ram.Field(1, "packed camera");

        internal RamField ColumnWindowWidth { get; } = ram.Field(1, "packed camera");

        // The two slots, one after the other, so that slot k is Slot0 + k * SlotMetadataBytes (SlotMetadata).
        internal RamField Slot0 { get; } = ram.Field(NesPackedCameraRuntime.SlotMetadataBytes, "packed camera");

        internal RamField Slot1 { get; } = ram.Field(NesPackedCameraRuntime.SlotMetadataBytes, "packed camera");

        internal RamField DestinationLow { get; } = ram.Field(1, "packed camera");

        internal RamField DestinationHigh { get; } = ram.Field(1, "packed camera");

        internal RamField Status { get; } = ram.Field(1, "packed camera");

        internal RamField TargetCursor { get; } = ram.Field(1, "packed camera");

        // The linear (unwrapped) column low byte staged for a column request when the scene repeats horizontally.
        internal RamField CommitWindowColumn { get; } = ram.Field(1, "packed camera");

        internal RamField PhaseRemaining { get; } = ram.Field(1, "packed camera");

        // Main-thread scratch holding the low byte of floor(Camera.X / 8) for the column lead's horizontal wrapping.
        internal RamField LinearColumnScratch { get; } = ram.Field(1, "packed camera");

        // The high byte of the shown tile column beside VisibleCameraTileColumn, for wide repeating animations (#4035).
        internal RamField VisibleCameraTileColumnHigh { get; } = ram.Field(1, "packed camera");

        internal RamField PendingAxes { get; } = ram.Field(1, "packed camera");

        internal RamField VisibleCameraXLow { get; } = ram.Field(1, "packed camera");

        internal RamField VisibleCameraXHigh { get; } = ram.Field(1, "packed camera");

        internal RamField VisibleCameraYLow { get; } = ram.Field(1, "packed camera");

        internal RamField VisibleCameraYHigh { get; } = ram.Field(1, "packed camera");

        internal RamField VisibleCameraTileColumn { get; } = ram.Field(1, "packed camera");

        internal RamField PendingColumn { get; } = ram.Field(NesPackedCameraRuntime.SlotMetadataBytes, "packed camera");

        internal RamField VisibleCameraTileRow { get; } = ram.Field(1, "packed camera");

        // A static column band's commit (ADR 0015, migration step 5). The main thread validates the slots before the
        // frame wait and sets bit k when slot k holds the column to commit; the vertical blank writes those columns, and
        // the bookkeeping after it clears the byte.
        internal RamField ReadyColumns { get; } = ram.Field(1, "packed camera");

        // How many frame waits the collectible queue has been waiting for its drain, at most
        // NesPackedCameraRuntime.DrainWaitFrames; bit 7 is set when this vertical blank drains it.
        internal RamField DrainWait { get; } = ram.Field(1, "packed camera");

        /// <summary>The first byte of slot <paramref name="slot"/>'s metadata.</summary>
        internal ushort SlotMetadata(int slot)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, NesPackedCameraRuntime.SlotCount);
            return checked((ushort)(Slot0 + (slot * NesPackedCameraRuntime.SlotMetadataBytes)));
        }

        /// <summary>The byte that stages <paramref name="field"/> between a request and its slot.</summary>
        internal ushort StagingAddress(PackedCameraSlotField field) =>
            field switch
            {
                PackedCameraSlotField.Axis => CommitAxis,
                PackedCameraSlotField.Direction => CommitDirection,
                PackedCameraSlotField.WorldEdgeLow => CommitWorldEdgeLow,
                PackedCameraSlotField.WorldEdgeHigh => CommitWorldEdgeHigh,
                PackedCameraSlotField.Target => CommitTarget,
                PackedCameraSlotField.TargetStart => CommitTargetStart,
                PackedCameraSlotField.OrthogonalLow => CommitOrthogonalLow,
                PackedCameraSlotField.OrthogonalHigh => CommitOrthogonalHigh,
                PackedCameraSlotField.PayloadLength => CommitPayloadLength,
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, "The slot state is not staged."),
            };
    }

    /// <summary>
    /// The inclusive world-pixel X bounds of the changed cells and the scratch of the split a box walk takes at a scene's
    /// seam (#4285), which no call to a row read changes (ADR 0016).
    /// </summary>
    internal sealed class TileChangeSplitBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_change_split";

        internal RamField ChangeLeftLow { get; } = ram.Field(1, "tile change split");

        internal RamField ChangeLeftHigh { get; } = ram.Field(1, "tile change split");

        internal RamField ChangeRightLow { get; } = ram.Field(1, "tile change split");

        internal RamField ChangeRightHigh { get; } = ram.Field(1, "tile change split");

        internal RamField CornerXLow { get; } = ram.Field(1, "tile change split");

        internal RamField CornerXHigh { get; } = ram.Field(1, "tile change split");

        internal RamField CornerYLow { get; } = ram.Field(1, "tile change split");

        internal RamField CornerYHigh { get; } = ram.Field(1, "tile change split");

        internal RamField EndXLow { get; } = ram.Field(1, "tile change split");

        internal RamField EndXHigh { get; } = ram.Field(1, "tile change split");

        internal RamField EndYLow { get; } = ram.Field(1, "tile change split");

        internal RamField EndYHigh { get; } = ram.Field(1, "tile change split");

        internal RamField BandTopLow { get; } = ram.Field(1, "tile change split");

        internal RamField BandTopHigh { get; } = ram.Field(1, "tile change split");

        internal RamField BandEndLow { get; } = ram.Field(1, "tile change split");

        internal RamField BandEndHigh { get; } = ram.Field(1, "tile change split");

        internal RamField PartXLow { get; } = ram.Field(1, "tile change split");

        internal RamField PartXHigh { get; } = ram.Field(1, "tile change split");

        internal RamField ListEnd { get; } = ram.Field(1, "tile change split");

        internal RamField Found { get; } = ram.Field(1, "tile change split");

        internal RamField SplitMask { get; } = ram.Field(1, "tile change split");

        internal RamField SplitMode { get; } = ram.Field(1, "tile change split");

        internal RamField CellLeftLow { get; } = ram.Field(1, "tile change split");

        internal RamField CellLeftHigh { get; } = ram.Field(1, "tile change split");
    }

    /// <summary>Scene.Collect (#1444): a bit per collectible of the active world.</summary>
    internal sealed class CollectiblesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectibles";

        internal const int BitBytes = 32;

        internal RamField Bits { get; } = ram.Field(BitBytes, "collectibles");
    }

    /// <summary>
    /// The scratch of the routines that collect, change, redraw and read tiles: the world pixel and the cell a call
    /// starts from, the kind it takes and how many it took, a collectible's lookup, and the cell and the name-table
    /// address of a redraw. A read of a tile's kind or of a box of the scene uses it in a program that changes none.
    /// </summary>
    internal sealed class TileChangeScratchBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_change_scratch";

        internal RamField XLow { get; } = ram.Field(1, "collectibles");

        internal RamField XHigh { get; } = ram.Field(1, "collectibles");

        internal RamField YLow { get; } = ram.Field(1, "collectibles");

        internal RamField YHigh { get; } = ram.Field(1, "collectibles");

        internal RamField Column { get; } = ram.Field(1, "collectibles");

        internal RamField Row { get; } = ram.Field(1, "collectibles");

        internal RamField KindBits { get; } = ram.Field(1, "collectibles");

        internal RamField Count { get; } = ram.Field(1, "collectibles");

        internal RamField Index { get; } = ram.Field(1, "collectibles");

        internal RamField End { get; } = ram.Field(1, "collectibles");

        internal RamField Mask { get; } = ram.Field(1, "collectibles");

        internal RamField TargetColumn { get; } = ram.Field(1, "collectibles");

        internal RamField SourceLow { get; } = ram.Field(1, "collectibles");

        internal RamField SourceHigh { get; } = ram.Field(1, "collectibles");

        internal RamField Scratch { get; } = ram.Field(1, "collectibles");

        internal RamField Tile { get; } = ram.Field(1, "collectibles");

        internal RamField TileIndex { get; } = ram.Field(1, "collectibles");

        internal RamField NameRow { get; } = ram.Field(1, "collectibles");

        internal RamField VramLow { get; } = ram.Field(1, "collectibles");

        internal RamField VramHigh { get; } = ram.Field(1, "collectibles");

        internal RamField EnqueueColumn { get; } = ram.Field(1, "collectibles");

        internal RamField EnqueueRow { get; } = ram.Field(1, "collectibles");

        internal RamField ListOffset { get; } = ram.Field(1, "collectibles");

        internal RamField Temp { get; } = ram.Field(1, "collectibles");

        internal RamField Temp2 { get; } = ram.Field(1, "collectibles");

        // The high bytes of Column and EnqueueColumn: a world may be wider than 256 columns of 8x8 cells.
        internal RamField ColumnHigh { get; } = ram.Field(1, "collectibles");

        internal RamField EnqueueColumnHigh { get; } = ram.Field(1, "collectibles");

        // What the changed cells' routines call the bytes above that no routine of both uses at once: the extent of a
        // walked box and the changes a patch has left, a staged column's attribute block or first subcolumn and a changed
        // cell's row (#1502), and where a prepared column's staged rows start and how many they are (#4714).
        internal RamField Left => KindBits;

        internal RamField WidthLess1 => KindBits;

        internal RamField HeightLess1 => Count;

        internal RamField SubColumn => Index;

        internal RamField CellRow => End;

        internal RamField PatchBase => Scratch;

        internal RamField PatchRows => NameRow;
    }

    /// <summary>
    /// The name-table writes that redraw collected and changed cells. The queue, which the next frame boundary writes, has
    /// for each the address (high, low), the tile and the camera's tile column when it was queued: at most
    /// <see cref="QueueTiles"/> tiles, and the attribute of a changed cell beside them, whose byte is its quadrant and
    /// palette (#3709). Each of the two edge lists has the source column (2 bytes), its ring column, its count
    /// (<see cref="FreeEdgeList"/> when free), then its writes, each the address (high, low) and the tile.
    /// </summary>
    internal sealed class RedrawQueueBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "redraw_queue";

        internal const int QueueEntryBytes = 4;
        internal const int QueueTiles = 4;
        internal const int EdgeListEntries = 8;
        internal const int EdgeListEntryBytes = 3;
        internal const int EdgeListBytes = 4 + EdgeListEntries * EdgeListEntryBytes;
        internal const int FreeEdgeList = 0xFF;

        internal RamField QueueCount { get; } = ram.Field(1, "collectibles");

        internal RamField Queue { get; } = ram.Field((QueueTiles + 1) * QueueEntryBytes, "collectibles");

        internal RamField EdgeList0 { get; } = ram.Field(EdgeListBytes, "collectibles");

        internal RamField EdgeList1 { get; } = ram.Field(EdgeListBytes, "collectibles");
    }

    /// <summary>
    /// SetTile (#1502): the count of changes, each change (the authored column, the authored row and the tile's number)
    /// and the change runtime's own scratch, beside what it takes of <see cref="TileChangeScratchBlock"/>.
    /// </summary>
    internal sealed class TileChangesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_changes";

        internal RamField Count { get; } = ram.Field(1, "tile changes");

        internal RamField Entries { get; } = ram.Field(WorldTileChanges.Capacity * WorldTileChanges.EntryBytes, "tile changes");

        internal RamField Tile { get; } = ram.Field(1, "tile changes");

        internal RamField Column { get; } = ram.Field(1, "tile changes");

        internal RamField Row { get; } = ram.Field(1, "tile changes");

        internal RamField BoxLeft { get; } = ram.Field(1, "tile changes");

        internal RamField BoxRight { get; } = ram.Field(1, "tile changes");

        internal RamField BoxTop { get; } = ram.Field(1, "tile changes");

        internal RamField BoxBottom { get; } = ram.Field(1, "tile changes");

        internal RamField ProbeX { get; } = ram.Field(1, "tile changes");

        internal RamField ProbeY { get; } = ram.Field(1, "tile changes");

        // The first and the last world pixel row the changed cells cover, a word each (#3933).
        internal RamField ChangeTopLow { get; } = ram.Field(1, "tile changes");

        internal RamField ChangeTopHigh { get; } = ram.Field(1, "tile changes");

        internal RamField ChangeBottomLow { get; } = ram.Field(1, "tile changes");

        internal RamField ChangeBottomHigh { get; } = ram.Field(1, "tile changes");

        // Offset of the current change entry in Entries during nes_settile_split (#4285).
        internal RamField PartChange { get; } = ram.Field(1, "tile changes");
    }

    /// <summary>
    /// Scene.Activate (#1507): the active and the pending world (<see cref="NesMapActivationRam.NoMap"/>: none), the next of
    /// the pending world's name-table chunks the vertical blank uploads (<see cref="NesMapActivationRam.NoNameTableChunk"/>:
    /// none), the request a frame wait serves and the flag that holds the tile animation from Scene.BeginActivate until the
    /// commit. Then the shape of the active world, each only in a program whose worlds differ in it: its width in 8x8 columns (#2267),
    /// whether it shows once (bit 7, #3522, #3902), its smallest still-ring camera X (#3902), its start column and row,
    /// signed (#3602, #3637), and the camera Y whose top is the four-screen ring's first row below it (#3637).
    /// </summary>
    internal sealed class WorldActivationBlock(RamBlockFields ram, NesCameraSetupContext shape) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_activation";

        internal RamField ActiveWorld { get; } = ram.Field(1, "world activation");

        internal RamField PendingWorld { get; } = ram.Field(1, "world activation");

        internal RamField NextNameTableChunk { get; } = ram.Field(1, "world activation");

        internal RamField Request { get; } = ram.Field(1, "world activation");

        internal RamField Activating { get; } = ram.Field(1, "world activation");

        internal RamField ActiveWidthLow { get; } = ram.Field(1, "world activation", used: shape.VariableWidth);

        internal RamField ActiveWidthHigh { get; } = ram.Field(1, "world activation", used: shape.VariableWidth);

        internal RamField ActiveShowsOnce { get; } = ram.Field(1, "world activation", used: shape.ShowsOnceVaries);

        internal RamField SmallestXLow { get; } = ram.Field(1, "world activation", used: shape.SmallestStillRingXVaries);

        internal RamField SmallestXHigh { get; } = ram.Field(1, "world activation", used: shape.SmallestStillRingXVaries);

        internal RamField StartColumn { get; } = ram.Field(1, "world activation", used: shape.StartVaries);

        internal RamField StartRow { get; } = ram.Field(1, "world activation", used: shape.StartRowVaries);

        internal RamField TopYLow { get; } = ram.Field(1, "world activation", used: shape.TopVaries);

        internal RamField TopYHigh { get; } = ram.Field(1, "world activation", used: shape.TopVaries);
    }

    /// <summary>
    /// The operands of the fixed-PRG readers of a program that activates worlds, while R6 maps world data, and the upload
    /// quantum the main thread prepares for the vertical blank: a name-table chunk, or the palette at the commit.
    /// </summary>
    internal sealed class WorldActivationUploadBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_activation_upload";

        internal const int UploadBufferBytes = 32;

        internal RamField LookupBank { get; } = ram.Field(1, "world activation");

        internal RamField LookupAddressLow { get; } = ram.Field(1, "world activation");

        internal RamField LookupAddressHigh { get; } = ram.Field(1, "world activation");

        internal RamField LookupValue { get; } = ram.Field(1, "world activation");

        internal RamField UploadBuffer { get; } = ram.Field(UploadBufferBytes, "world activation");
    }

    /// <summary>
    /// Nonzero once Camera.Follow is registered in a program that shows each world itself (#1507): the commit NMI then
    /// leaves rendering off. In a program whose boot leaves rendering off for the follow (#2370), 2 from the boot until a
    /// frame wait shows the scene (0) or the follow claims it (1).
    /// </summary>
    internal sealed class DisplayHoldBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "display_hold";

        internal RamField HoldsDisplay { get; } = ram.Field(1, "display hold");
    }

    /// <summary>
    /// The page behind Scene.Cover (#3747): the state the last call gave (bit 0, the run-time prints land on the page;
    /// bit 1, the display shows it; bit 2, it covers the HUD's rows too), and what the first name table holds (0 the
    /// scene, else the page or a box, <see cref="Portable2DNesScenePage"/>), which the target's scroll split and scroll
    /// write read as the first name table shown from its corner.
    /// </summary>
    internal sealed class ScenePageBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_page";

        internal RamField State { get; } = ram.Field(1, "scene page");

        internal RamField Shown { get; } = ram.Field(1, "scene page");
    }

    /// <summary>
    /// A page shown over a band of rows (#4013): the first screen row the last call gave, and the first screen row of the
    /// box the name tables hold or are being written for (0: none).
    /// </summary>
    internal sealed class ScenePageBandBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_page_band";

        internal RamField Row { get; } = ram.Field(1, "scene page");

        internal RamField Band { get; } = ram.Field(1, "scene page");
    }

    /// <summary>
    /// The operands a shared sprite draw or a shared camera box query reads across its JSR. The two never nest, so they
    /// share the bytes: a draw's position, frame and flip, the high bytes of its position in <see cref="ScreenX"/> and
    /// <see cref="RowYLow"/>; a query's screen X, with its high byte in <see cref="Y"/>, and the world row it reads.
    /// </summary>
    internal sealed class DrawOperandsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "draw_operands";

        internal RamField X { get; } = ram.Field(1, "draw operands");

        internal RamField Y { get; } = ram.Field(1, "draw operands");

        internal RamField Frame { get; } = ram.Field(1, "draw operands");

        internal RamField FlipX { get; } = ram.Field(1, "draw operands");

        internal RamField ScreenX { get; } = ram.Field(1, "draw operands");

        internal RamField RowYLow { get; } = ram.Field(1, "draw operands");

        internal RamField RowYHigh { get; } = ram.Field(1, "draw operands");

        /// <summary>The high byte of a draw's X.</summary>
        internal RamField XHigh => ScreenX;

        /// <summary>The high byte of a draw's Y.</summary>
        internal RamField YHigh => RowYLow;

        /// <summary>The high byte of a query's screen X.</summary>
        internal RamField ScreenXHigh => Y;
    }

    /// <summary>
    /// The sprite palette Flash and Glow recolor (#2404): what it asks of the next frame wait (the bits of
    /// <see cref="SdkSpriteEffectPalette"/>'s Asked constants, #4636), whether the draw being made takes it, and the base
    /// palette of the draw whose pieces take it.
    /// </summary>
    internal sealed class SpriteEffectBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_effect";

        internal RamField Asked { get; } = ram.Field(1, "sprite effect");

        internal RamField DrawEffect { get; } = ram.Field(1, "sprite effect");

        internal RamField DrawBase { get; } = ram.Field(1, "sprite effect");
    }

    /// <summary>
    /// A band of the scene's rows written again (#3983): a dialogue box's (Scene.Cover(rows), #4013), or the whole scene's
    /// as a page uncovers or a camera restarts (#3996): the ring row of the band's first screen row, the band's rows (0: no
    /// band), the next of the screen's columns to write, and the slot whose column waits for the vertical blank, plus one
    /// (0: none).
    /// </summary>
    /// <summary>
    /// The band of rows the scene rows engine writes, and, where no packed camera's slot 0 holds it
    /// (<paramref name="keepsTarget"/>), the name-table column the single column it stages goes to, which its patch of
    /// the scene's prints reads too.
    /// </summary>
    internal sealed class SceneRowsBlock(RamBlockFields ram, bool keepsTarget) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_rows";

        internal RamField Row { get; } = ram.Field(1, "scene rows");

        internal RamField Count { get; } = ram.Field(1, "scene rows");

        internal RamField Column { get; } = ram.Field(1, "scene rows");

        internal RamField Staged { get; } = ram.Field(1, "scene rows");

        internal RamField Target { get; } = ram.Field(1, "scene rows", used: keepsTarget);
    }

    /// <summary>
    /// The run-time prints' <paramref name="count"/> cells: whether any changed, the cell the next frame boundary's feed
    /// starts at (two bytes past <see cref="NarrowCapacity"/> cells, which an 8-bit index no longer reaches), what the
    /// first name table's HUD rows hold where the page may cover them (<paramref name="coversHud"/>, #4283: 0 the HUD's
    /// cells, ScenePage's state bit the page's), then the cells' tiles and whether each changed, and the copy of the
    /// <paramref name="savedCount"/> cells outside the HUD in which the scene's prints wait while the page's take them
    /// (#3974).
    /// </summary>
    internal sealed class TextCellsBlock(RamBlockFields ram, int count, int savedCount, bool coversHud) : RamBlock(ram), IRamBlock
    {
        /// <summary>The cells an 8-bit index reaches directly; past them the cells are reached through a pointer.</summary>
        internal const int NarrowCapacity = 256;

        /// <summary>A cell's flag: it changed since the frame boundary's feed last moved it.</summary>
        internal const byte ChangedFlag = 1;

        public static string Name => "text_cells";

        internal int Count => count;

        internal int SavedCount => savedCount;

        internal bool IsWide => count > NarrowCapacity;

        internal bool CoversHud => coversHud;

        internal RamField Changed { get; } = ram.Field(1, "text cells");

        internal RamField Cursor { get; } = ram.Field(1, "text cells");

        internal RamField CursorHigh { get; } = ram.Field(1, "text cells", used: count > NarrowCapacity);

        internal RamField HudPage { get; } = ram.Field(1, "text cells", used: coversHud);

        internal RamField Tiles { get; } = ram.Field(count, "text cells");

        internal RamField Flags { get; } = ram.Field(count, "text cells");

        internal RamField SavedTiles { get; } = ram.Field(Math.Max(savedCount, 1), "text cells", used: savedCount != 0);

        internal RamField SavedFlags { get; } = ram.Field(Math.Max(savedCount, 1), "text cells", used: savedCount != 0);
    }

    /// <summary>
    /// The blocks of a program with a packed world, or the column slot of a camera without one. The extension keeps one
    /// for its lifetime and reserves its blocks again on every build attempt, so that the packed runtime plans it creates
    /// before the attempt's RAM is reserved read the blocks of the attempt that emits them.
    /// </summary>
    internal sealed class WorldPackRam
    {
        internal Portable2DNesFrames Frames { get; set; } = null!;

        internal WorldPackBlock? State { get; private set; }

        internal WorldPackTablesBlock? Tables { get; private set; }

        internal WorldPackStagingBlock? Staging { get; private set; }

        internal ColumnSlotBlock? ColumnSlot { get; private set; }

        internal CellQueryBlock? Query { get; private set; }

        /// <summary>
        /// The staging first, from the start of a page, then the reader's state, and the active scene's tables when its
        /// scenes keep per-scene packed tables.
        /// </summary>
        internal void Reserve(INesRamAllocator ram, NesRamSetup setup, bool stagesColumns)
        {
            (State, Tables, Staging, ColumnSlot, Query) = (null, null, null, null, null);
            if (setup.PackedPlan is NesWorldPackRuntimePlan plan)
            {
                Staging = ram.Reserve(fields => new WorldPackStagingBlock(fields, plan.Offsets));
                State = ram.Reserve(fields => new WorldPackBlock(fields));
                ReserveQuery(ram);
                if (setup.UsesSeparateTables)
                {
                    Tables = ram.Reserve(fields => new WorldPackTablesBlock(fields));
                }
            }
            else if (stagesColumns)
            {
                ColumnSlot = ram.Reserve(fields => new ColumnSlotBlock(fields));
            }
        }

        /// <summary>The cell coordinates, reserved with the packed world's state or by the first query that converts a column.</summary>
        internal CellQueryBlock ReserveQuery(INesRamAllocator ram) => Query ??= ram.Reserve(fields => new CellQueryBlock(fields));

        /// <summary>Where the staged edges start: the packed world's two edge slots, or the camera's column slot.</summary>
        internal ushort FirstEdgeSlot => Staging is { } staging ? staging.EdgeSlot0 : ColumnSlot.Required().Slot;

        /// <summary>Whether the program stages columns in RAM: in the packed world's staging or in the column slot.</summary>
        internal bool StagesColumns => Staging is not null || ColumnSlot is not null;

        /// <summary>The bytes the packed world's staging or the column slot takes; none in a program that stages no column.</summary>
        internal int StagedBytes => Staging?.Length ?? ColumnSlot?.Length ?? 0;

        /// <summary>The two staged edge slots' starts, or null when no packed world stages them.</summary>
        internal IReadOnlyList<ushort>? EdgeSlotStarts => Staging is { } staging ? [staging.EdgeSlot0, staging.EdgeSlot1] : null;
    }

    /// <summary>
    /// The coordinates of the cell a query reads, in hardware cells: the column a camera query converts a screen x to,
    /// and the column and row the WorldPack reader looks up.
    /// </summary>
    internal sealed class CellQueryBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "cell_query";

        internal RamField HardwareXLow { get; } = ram.Field(1, "cell query");

        internal RamField HardwareXHigh { get; } = ram.Field(1, "cell query");

        internal RamField HardwareYLow { get; } = ram.Field(1, "cell query");

        internal RamField HardwareYHigh { get; } = ram.Field(1, "cell query");
    }

    /// <summary>
    /// The WorldPack reader's state (ADR 0011): the validation and the source offset it reads from, the plane a lookup
    /// reads and its offset, the coordinates a lookup converts and their chunk, metatile and cell, the arithmetic's
    /// operands, the lookup's result and the collision lookup's one-cell cache. Each multi-byte run is consecutive, as
    /// the copies and the <c>STA abs,Y</c> of a plane descriptor need.
    /// </summary>
    internal sealed class WorldPackBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_pack";

        /// <summary>The bytes of the column prepare's buffer of a chunk row's ids: at most eight ids of two bytes.</summary>
        internal const int IdBufferBytes = 16;

        internal RamField ValidationState { get; } = ram.Field(1, "WorldPack");

        internal RamField SourceOffset0 { get; } = ram.Field(1, "WorldPack");

        internal RamField SourceOffset1 { get; } = ram.Field(1, "WorldPack");

        internal RamField SourceOffset2 { get; } = ram.Field(1, "WorldPack");

        internal RamField SourceOffset3 { get; } = ram.Field(1, "WorldPack");

        internal RamField ReadValue { get; } = ram.Field(1, "WorldPack");

        internal RamField ValidationCrcLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ValidationCrcHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ValidationByte { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkIndexLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkIndexHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField PlaneKind { get; } = ram.Field(1, "WorldPack");

        // The column prepare's buffer of a chunk row's ids takes the 16 bytes from SourceOffset0, over the 11 bytes up to
        // PlaneKind, which a prepare does not keep; these end it before the plane offsets, which it keeps.
        internal RamField IdBufferTail { get; } = ram.Field(IdBufferBytes - 11, "WorldPack");

        internal RamField PlaneOffset0 { get; } = ram.Field(1, "WorldPack");

        internal RamField PlaneOffset1 { get; } = ram.Field(1, "WorldPack");

        internal RamField PlaneOffset2 { get; } = ram.Field(1, "WorldPack");

        internal RamField PlaneOffset3 { get; } = ram.Field(1, "WorldPack");

        internal RamField Codec { get; } = ram.Field(1, "WorldPack");

        internal RamField WorkLow { get; } = ram.Field(1, "WorldPack");

        internal RamField WorkHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField TempIdLow { get; } = ram.Field(1, "WorldPack");

        internal RamField TempIdHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ResultTile { get; } = ram.Field(1, "WorldPack");

        internal RamField ResultMetadata { get; } = ram.Field(1, "WorldPack");

        internal RamField ResultCollision { get; } = ram.Field(1, "WorldPack");

        internal RamField MetatileXLow { get; } = ram.Field(1, "WorldPack");

        internal RamField MetatileXHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField MetatileYLow { get; } = ram.Field(1, "WorldPack");

        internal RamField MetatileYHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField SubcellX { get; } = ram.Field(1, "WorldPack");

        internal RamField SubcellY { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkXLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkXHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkYLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ChunkYHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField LocalX { get; } = ram.Field(1, "WorldPack");

        internal RamField LocalY { get; } = ram.Field(1, "WorldPack");

        internal RamField CellIndex { get; } = ram.Field(1, "WorldPack");

        internal RamField SubcellIndexLow { get; } = ram.Field(1, "WorldPack");

        internal RamField SubcellIndexHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField IdLow { get; } = ram.Field(1, "WorldPack");

        internal RamField IdHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField MathValueLow { get; } = ram.Field(1, "WorldPack");

        internal RamField MathValueHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField MathCountLow { get; } = ram.Field(1, "WorldPack");

        internal RamField MathCountHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField MathResultLow { get; } = ram.Field(1, "WorldPack");

        internal RamField MathResultHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ValidWidth { get; } = ram.Field(1, "WorldPack");

        internal RamField CollisionCellYTag { get; } = ram.Field(1, "WorldPack");

        internal RamField CollisionCellXLow { get; } = ram.Field(1, "WorldPack");

        internal RamField CollisionCellXHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField CollisionCellResult { get; } = ram.Field(1, "WorldPack");
    }

    /// <summary>
    /// The active scene's packed tables, when several packed activation scenes share the pinned R7 bank (#4572): the pack
    /// segments' R6 banks, then the tables' R6 bank at slot <see cref="CopiesBankSlot"/> so that a straddling visual
    /// plane copy's segment selects it, the column attributes' and plane copies' pointers, and the column animation's
    /// header.
    /// </summary>
    internal sealed class WorldPackTablesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        internal const int CopiesBankSlot = 8;

        public static string Name => "world_pack_tables";

        internal RamField ActivePackBanks { get; } = ram.Field(CopiesBankSlot, "WorldPack");

        internal RamField ActiveTablesBank { get; } = ram.Field(1, "WorldPack");

        internal RamField ActiveColumnAttributesLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ActiveColumnAttributesHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ActiveColumnPlaneCopiesLow { get; } = ram.Field(1, "WorldPack");

        internal RamField ActiveColumnPlaneCopiesHigh { get; } = ram.Field(1, "WorldPack");

        internal RamField ActiveColumnAnimationHeader { get; } = ram.Field(Portable2DNesFrames.ColumnsTable.HeaderBytes, "WorldPack");
    }

    /// <summary>
    /// The staged world's slots (ADR 0011): two visual chunks, two collision chunks and the packed camera's two edges, as
    /// <paramref name="layout"/> lays them out, from the start of a page so that the staged reads cross pages where they
    /// did at <c>$0400</c>.
    /// </summary>
    internal sealed class WorldPackStagingBlock(RamBlockFields ram, NesWorldPackRuntimeLayout layout) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_pack_staging";

        public static int Alignment => 0x100;

        internal RamField VisualSlot0 { get; } = ram.Field(layout.VisualSlots[0].Length, "WorldPack");

        internal RamField VisualSlot1 { get; } = ram.Field(layout.VisualSlots[1].Length, "WorldPack");

        internal RamField CollisionSlot0 { get; } = ram.Field(layout.CollisionSlots[0].Length, "WorldPack");

        internal RamField CollisionSlot1 { get; } = ram.Field(layout.CollisionSlots[1].Length, "WorldPack");

        internal RamField EdgeSlot0 { get; } = ram.Field(layout.EdgeSlots[0].Length, "WorldPack");

        internal RamField EdgeSlot1 { get; } = ram.Field(layout.EdgeSlots[1].Length, "WorldPack");
    }

    /// <summary>
    /// The column a camera without a packed world stages before it writes it, from the start of a page as the staging
    /// it shared was.
    /// </summary>
    internal sealed class ColumnSlotBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "column_slot";

        public static int Alignment => 0x100;

        internal RamField Slot { get; } = ram.Field(NesPackedCameraRuntime.ColumnSlotBytes, "camera");
    }
}

/// <summary>Sentinels for the map index and the current name-table transfer.</summary>
internal static class NesMapActivationRam
{
    internal const byte NoMap = byte.MaxValue;
    internal const byte NoNameTableChunk = byte.MaxValue;
}
