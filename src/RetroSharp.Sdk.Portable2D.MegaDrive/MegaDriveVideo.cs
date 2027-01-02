namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Parser;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Language.Frontend;

public sealed partial class Portable2DMegaDriveLowering
{
    private MegaDriveAudio? audio;
    private MegaDriveAnimations? animations;
    public override IReadOnlyList<Diagnostic> Warnings => [.. effects.Warnings, .. setup.Audio.Warnings, .. rooms.Select(scene => scene.Warning).OfType<Diagnostic>()];
    public override MegaDriveRuntime? Runtime => audio?.Runtime;
    private Vdp video = null!;
    private Cartridge rom => video.Rom;
    private VdpArt art = null!;
    private bool applies;
    private sealed class ScrollRam(RamBlockFields fields, bool strip, int planes, int runs, int cells, int taken, bool activates, int changes)
        : PlaneRam(fields, RunBytes(runs, cells), !strip, activates)
    {
        public RamField Phase { get; } = fields.Field(2, used: strip);
        public RamField TargetY { get; } = fields.Field(2);
        public RamField Pending { get; } = fields.Field(2, used: strip);
        public RamField TargetX { get; } = fields.Field(2, used: !strip);
        public RamField Across { get; } = fields.Field(ScrollBytes * planes, used: !strip);
        public RamField Down { get; } = fields.Field(ScrollBytes * planes, used: !strip);
        public RamField Queued { get; } = fields.Field(2, used: changes != 0);
        public RamField Changes { get; } = fields.Field(4 * MegaDriveRoom.ChangeCapacity, used: changes != 0);
        public RamField Request { get; } = fields.Field(2, used: activates);
        public RamField Active { get; } = fields.Field(2, used: activates);
        public RamField Flags { get; } = fields.Field(4, used: activates);
        public RamField Held { get; } = fields.Field(1, used: activates);
        public RamField Taken { get; } = fields.Field(Math.Max(taken, 1), used: taken != 0);
        public RamField Visible { get; } = fields.Field(1, used: !strip);
        public RamField Restart { get; } = fields.Field(1);
    }

    private const int ScrollBytes = 2;
    private ScrollRam scroll = null!;

    public override void Configure(IFrontendProgram program, SharedBodyPlan bodies, Vdp vdp)
    {
        video = vdp;
        rooms = [];
        animations = null;
        readsFlags = false;
        applies = false;
        codes.Clear();
        art = program.Locations.Read(() => Build(program, bodies));
        var index = program.ProgramIndex;
        audio = SdkAudioOperationCollector.Collect(index.Main!.Block, index.Functions, program.TargetIntrinsics,
            program.ResourceDeclarations).Count == 0 ? null : new(rom, setup.Audio);
        if (art.Tiles.Length == 0) return;
        video.Patterns(art.Tiles, art.Colors, art.Entries);
        video.TransientSprites = art.Entries;
        if (plans.Setup.ScreenEffects)
        {
            var fields = new RamBlockFields("screen");
            rows = fields.Field(4, name: "rows");
            fade = fields.Field(1, name: "level");
            repaint = fields.Field(1, name: "repaint");
            video.Reserve(fields);
            video.ExtraClocks += 1800;
        }
        if (art.Strip != null || room != null)
        {
            var fields = new RamBlockFields(room == null ? "strip" : "room");
            PlanBands();
            scroll = new(fields, art.Strip != null, Planes, FrontRuns - EdgeRuns, FrontCells - EdgeCells, TakenBytes, Activates, ChangeSlots);
            video.Reserve(fields);
            if (HasBack)
            {
                var behind = new RamBlockFields("back");
                back = new(behind, Activates);
                video.Reserve(behind);
            }
            if (work != null) ReserveBands(work);
            if (SetsTiles) ReserveChanges();
            video.ExtraClocks += room == null ? 1300 : PlaneScrollClocks(Planes);
            if (room != null && QueuesFront) video.ExtraClocks += Vdp.RunClocks(FrontRuns, FrontCells);
            if (BackStreams) video.ExtraClocks += Vdp.RunClocks(EdgeRuns, EdgeCells);
            var animated = rooms.Where(scene => scene.Frames.Count != 0).ToArray();
            if (animated.Length != 0 && SdkAnimationTimers.HasTimers(index)) animations = new(animated, video);
            video.WidePlane = room != null;
            video.HoldDisplay = room != null && (plans.Program.WorldActivation.HoldsBootDisplay || rooms.Length > 1);
            video.PollCounter = Activates;
        }
        if (effects.Shows)
        {
            var fields = new RamBlockFields("spriteEffects");
            asked = fields.Field(1, name: "asked");
            level = fields.Field(1, name: "level");
            video.Reserve(fields);
            video.ExtraClocks += 180 + 24 * effectCount;
        }
        // The HUD takes more frames over a change where the rest of the picture leaves it less of the blank.
        textCapacity = Math.Clamp(video.SpareCells, 1, Capabilities.TilemapQueueCapacity - ChangeSlots);
        if (Covers)
        {
            var fields = new RamBlockFields("page");
            page = new(fields, LargePage);
            video.Reserve(fields);
            video.ExtraClocks += LargePage ? 28 : 16;
        }
        video.QueuesCells = Board && cellWrites.IsUsed;
        if (scrollsBoard)
        {
            var fields = new RamBlockFields("board");
            boardX = fields.Field(2, name: "x");
            boardY = fields.Field(2, name: "y");
            video.Reserve(fields);
            video.ExtraClocks += 120;
        }
        if (Window != null) ReserveWindow(Window);
    }

    public override void Initialize()
    {
        if (plans.Setup.ScreenEffects)
        {
            rom.Reference(0x21FC, "$screen"); rom.Word(rows);
            rom.Instruction(0x4278, fade); // Clear level and repaint together.
        }
        if (effects.Shows) rom.Instruction(0x4278, asked);
        if (art.Strip != null)
        {
            ResetScroll();
            rom.Reference(0x4EB9, "$seed");
        }
        if (room != null)
        {
            if (Activates)
            {
                rom.Instruction(0x4278, scroll.Request);
                rom.Instruction(0x4278, scroll.Active);
                rom.Instruction(0x4238, scroll.Held);
                rom.Instruction(0x4238, scroll.Visible);
                rom.Instruction(0x42B8, scroll.Width);
            }
            if (rooms.Length == 1) LoadRoom(room);
            else
            {
                rom.Instruction(0x4278, scroll.Left); // no active map
                rom.Instruction(0x4278, scroll.Top);
                rom.Instruction(0x4278, scroll.X);
                rom.Instruction(0x4278, scroll.Y);
                rom.Instruction(0x4278, scroll.TargetX);
                rom.Instruction(0x4278, scroll.TargetY);
                if (HasBack)
                {
                    rom.Instruction(0x4278, back!.X);
                    rom.Instruction(0x4278, back.Y);
                }
                if (HasBands) BootBands();
                if (SetsTiles) rom.Instruction(0x4238, change.Count);
                if (ChangeSlots != 0) rom.Instruction(0x4278, scroll.Queued);
            }
            if (Activates || !video.HasWait)
            {
                UploadArt();
                rom.Instruction(0x50F8, Vdp.Loaded);
            }
        }
        if (Covers)
        {
            rom.Instruction(0x4238, page.State);
            if (LargePage) rom.Instruction(0x4238, page.Turning);
            rom.Instruction(0x31FC, 0x9280 | kept.HudTop); rom.Word(page.Split);
        }
        if (!video.HasWait && room == null && art.Strip == null && (Board || setup.Palettes.Count != 0))
        {
            UploadArt();
            rom.Instruction(0x50F8, Vdp.Loaded);
        }
        if (Board) BootBoard();
        if (Window != null) BootWindow(Window);
        if (scrollsBoard) rom.Instruction(0x42B8, boardX);
    }

    private void UploadArt()
    {
        video.Write(32);
        rom.Reference(0x45F9, "$patterns");
        video.Copy(art.Tiles.Length);
        video.Palette();
    }

    private void ResetScroll(MegaDriveRoom? scene = null)
    {
        if (room != null)
        {
            void Reset(MegaDriveRoom start)
            {
                rom.Instruction(0x31FC, start.X); rom.Word(scroll.TargetX);
                rom.Instruction(0x31FC, start.X); rom.Word(scroll.X);
                rom.Instruction(0x31FC, start.Y); rom.Word(scroll.TargetY);
                rom.Instruction(0x31FC, start.Y); rom.Word(scroll.Y);
            }
            if (scene == null) ForActive(Reset);
            else Reset(scene);
            return;
        }
        rom.Instruction(0x11F8, Vdp.Loaded); rom.Word(scroll.Restart);
        rom.Instruction(0x42B8, scroll.TargetY); // target and pending
        rom.Instruction(0x42B8, scroll.Y); // Y and source phase
    }

    private void Apply()
    {
        applies = true;
        rom.Reference(0x4EB9, "$apply");
    }

    public override bool EmitRoutines(bool waits)
    {
        if (art.Strip is { } strip)
        {
            rom.Label("$rows");
            rom.Data(strip.Map);
            rom.Label("$seed");
            video.Write(Vdp.PlaneA);
            for (int row = 0; row <= strip.Bottom; row += strip.Rows)
            {
                rom.Reference(0x45F9, "$rows");
                video.Copy(64 * Math.Min(strip.Rows, strip.Bottom + 1 - row));
            }
            if (!waits && !applies && Window == null)
            {
                // With no frame boundary the boot is the only publication.
                UploadArt();
            }
            rom.Word(0x4E75);
        }
        if (room != null) RoomRoutines(room);
        if (Activates) ActivationRoutine();
        if (SetsTiles) ChangeRoutines();
        if (TakenBytes != 0 || changes.CollectsChanges) CollectProbe();
        if (LargePage)
        {
            rom.Label("$blankPage");
            BlankPage(Window!);
            rom.Word(0x4E75);
        }
        if (applies)
        {
            rom.Label("$apply");
            if (art.Strip is { } background) ApplyStrip(background);
            else
            {
                rom.Instruction(0x31F8, scroll.TargetX); rom.Word(scroll.X);
                rom.Instruction(0x31F8, scroll.TargetY); rom.Word(scroll.Y);
            }
            if (waits) rom.Word(0x4E75);
        }
        return applies && !waits;
    }

    public override void PrepareBlank(Func<string, int> address)
    {
        if (room != null)
        {
            if (QueuesFront || HasBack) PrepareEdges(room);
            StageScroll();
        }
        animations?.Prepare(program.ProgramIndex, address, ForActive);
        if (Window != null && !BoardText) PrepareWindow(Window);
    }

    public override void EnterBlank()
    {
        if (Streams || BackStreams || art.Strip != null)
        {
            rom.Instruction(0x4A38, scroll.Restart);
            rom.JumpUnless(0x6600, "$ready");
            // A restart replaces the whole visible plane. Keep the display
            // off until a fresh blank so the new origin never shows old rows.
            video.Register(0x8104);
            if (room == null) rom.Reference(0x4EB9, "$seed");
            if (Streams) SeedView(Front);
            if (BackStreams)
                ForActive(scene =>
                {
                    if (scene.BackLayers is { Resident: false }) SeedView(Back);
                });
            rom.Instruction(0x4238, scroll.Restart);
            video.CounterEdge();
            if (room != null)
            {
                rom.Instruction(0x4A38, scroll.Visible);
                rom.Branch(0x6700, "$ready");
            }
            video.Register(0x8144);
            rom.Label("$ready");
        }
    }

    public override void FinishBlank()
    {
        if (scrollsBoard)
        {
            video.Scroll(1, boardX, 1, boardY);
        }
        if (art.Strip != null) Scroll(art.Strip);
        if (room != null)
        {
            if (QueuesFront) video.Runs(scroll.Edges);
            if (BackStreams) video.Runs(back!.Edges);
            RoomScroll();
        }
        animations?.Upload();
        if (plans.Setup.ScreenEffects && !video.HasPaletteWrites)
        {
            rom.Instruction(0x4A38, repaint);
            var unchanged = rom.Branch(0x6700);
            UploadScreen();
            rom.Label(unchanged);
        }
        if (effects.Shows) UploadEffect();
        if (LargePage) video.Register(0x8300 | Vdp.Window >> 10);
        if (Covers) rom.Instruction(0x32B8, page.Split); // MOVE.W split,(A1)
        if (Window != null && !BoardText) video.Drain(windowRam.Queue, Vdp.Window);
    }

    public override void EmitData()
    {
        if (plans.Setup.ScreenEffects)
        {
            rom.Label("$screen");
            rom.Data(FadeRows(art.Colors));
        }
        foreach (var (sprite, pattern) in patterns)
        {
            if (pattern.Parts == null) continue;
            rom.AlignWord();
            rom.Label(PartsLabel(sprite));
            rom.Data(PartsTable(pattern.Parts));
        }
        if (effects.Shows)
        {
            rom.Label("$effectColors");
            rom.Data(plans.Setup.ScreenEffects ? FadeRows(effectColors) : effectColors);
        }
        foreach (var scene in rooms)
        {
            if (rooms.Length > 1)
            {
                rom.Label(scene.Label("patterns"));
                rom.Data(scene.Patterns);
                rom.Label(scene.Label("colors"));
                rom.Data(scene.Colors);
                if (plans.Setup.ScreenEffects)
                {
                    rom.Label(scene.Label("screen"));
                    rom.Data(FadeRows(scene.Colors));
                }
            }
            if (scene.Items != null) CollectibleData(scene);
            foreach (var picture in new[] { scene.Front, scene.Back }.OfType<MegaDrivePicture>())
            {
                rom.Label(picture.Label);
                rom.Data(picture.Cells);
            }
            if (HasBands) BandData(scene);
            animations?.Data(scene);
            if (readsFlags || Activates && rooms.Length == 1)
            {
                rom.Label(scene.Label("flags"));
                rom.Data(scene.Flags);
                rom.AlignWord();
            }
        }
        if (SetsTiles) ChangeData();
        foreach (var (table, label) in codes)
        {
            rom.Label(label);
            foreach (int cell in table) rom.Word(cell);
        }
    }

    // A word delta takes the short way across wrap. Walk at most one
    // tile per application, retaining the source phase across word wrap.
    private void ApplyStrip(VdpStrip strip)
    {
        rom.Instruction(0x3038, scroll.TargetY);
        rom.Instruction(0x9078, scroll.Y); // SUB.W scroll.Y,D0
        rom.Instruction(0x0C40, strip.Step);
        var checkLower = rom.Branch(0x6F00); // BLE
        rom.Word(0x7000 | strip.Step);
        rom.Label(checkLower);
        rom.Instruction(0x0C40, -strip.Step);
        var bounded = rom.Branch(0x6C00); // BGE
        rom.Word(0x7000 | (byte)-strip.Step);
        rom.Label(bounded);
        rom.Instruction(0xD078, scroll.Y);
        rom.Instruction(0x31C0, scroll.Pending); // Text and scroll publish the same position.
    }

    private void Scroll(VdpStrip strip)
    {
        int period = strip.Rows * 8;
        rom.Instruction(0x3038, scroll.Pending);
        rom.Instruction(0x9078, scroll.Y);
        rom.Instruction(0x3238, scroll.Phase);
        rom.Word(0xD240); // ADD.W D0,D1
        var nonnegative = rom.Branch(0x6A00); // BPL
        rom.Instruction(0x0641, period);
        rom.Label(nonnegative);
        Wrap();
        rom.Instruction(0x31C1, scroll.Phase);
        rom.Instruction(0x3238, scroll.Pending);
        rom.Instruction(0xB378, scroll.Y); // EOR.W D1,Y: bit 3 changes exactly on a crossing
        rom.Instruction(0x0838, 3); rom.Word(scroll.Y + 1);
        rom.JumpUnless(0x6600, "$scroll");

        rom.Word(0x4A40);
        rom.JumpUnless(0x6A00, "$top"); // down brings in the bottom row, up the new top
        rom.Word(0x3001);
        rom.Instruction(0x3238, scroll.Phase);
        rom.Instruction(0x0640, strip.Bottom * 8);
        rom.Instruction(0x0641, strip.Bottom * 8 % period);
        Wrap();

        rom.Reference(0x4EF9, "$row");
        rom.Label("$top");
        rom.Word(0x3001);
        rom.Instruction(0x3238, scroll.Phase);
        rom.Label("$row");
        rom.Instruction(0x0240, 0xF8);
        rom.Word(0xE748); // LSL.W #3,D0: plane byte offset
        rom.Instruction(0x0040, Vdp.WriteCommand(Vdp.PlaneA));
        rom.Word(0x3280);
        video.Register(Vdp.PlaneA >> 14);
        rom.Instruction(0x0241, -8);
        rom.Word(0xE749);
        rom.Reference(0x45F9, "$rows");
        rom.Word(0xD4C1); // ADDA.W D1,A2
        video.Copy(64);
        rom.Label("$scroll");
        rom.Instruction(0x31F8, scroll.Pending); rom.Word(scroll.Y);
        video.Scroll(0, 0, 1, scroll.Y);

        void Wrap()
        {
            rom.Instruction(0x0C41, period);
            var wrapped = rom.Branch(0x6500); // BCS
            rom.Instruction(0x0441, period);
            rom.Label(wrapped);
        }
    }

    private void Draw(FunctionCall call, M68kOperands operands)
    {
        var draw = reader.ReadDraw(call);
        var plan = placement.ForDraw(draw.Site);
        var pattern = Target.Asset(patterns, draw.SpriteId);
        var counter = draw.Band?.Index switch
        {
            null => null,
            SdkByteExpression.Variable { Location: SdkStorageLocation.Local local } => local.Name,
            _ => throw new InternalCompilerError("A counted draw needs a loop variable."),
        };
        rom.Instruction(0x41F8, Vdp.Shadow + plan.FirstSprite * 8);
        if (counter != null)
        {
            rom.Word(0x7000);
            rom.Instruction(0x1038, operands.Address(counter));
            rom.Instruction(0x0440, draw.Band!.Start);
            rom.Instruction(0xC0FC, plan.Stride * 8);
            rom.Word(0xD0C0); // ADDA.W D0,A0
        }

        // Replace any earlier pose at this site before publication.
        for (int i = 0; i < plan.Stride; i++) rom.Instruction(0x4268, i * 8);
        var done = rom.NewLabel("drawn");
        operands.Word(3, 0);
        rom.Instruction(0x0C40, pattern.Frames);
        rom.JumpUnless(0x6500, done);
        if (pattern.Parts != null)
        {
            DrawParts(operands, draw, done);
            rom.Label(done);
            return;
        }

        rom.Instruction(0xC0FC, pattern.Tiles);
        Flip(4, 0x0800);
        if (draw.FlipY is not null) Flip(5, 0x1000);
        if (effects.Asks(draw)) Recolor(operands, draw);
        rom.Word(0x3240); // keep frame tile + flips in A1
        for (int i = 0; i < pattern.Pieces.Count; i++)
        {
            var p = pattern.Pieces[i];
            var next = rom.NewLabel("clipped");
            int at = 8 * i;
            Axis(1, 4, p.X, p.MirroredX, p.Columns * 8, 256, at + 6);
            Axis(2, draw.FlipY is not null ? 5 : 0, p.Y, p.MirroredY, p.Rows * 8, 224, at);
            rom.Instruction(0x117C, (p.Columns - 1) << 2 | (p.Rows - 1)); rom.Word(at + 2);
            rom.Word(0x3009);
            rom.Instruction(0x0640, p.Tile);
            rom.Instruction(0x3140, at + 4);
            rom.Label(next);

            void Axis(int slot, int flip, int offset, int mirror, int extent, int limit, int dest)
            {
                operands.Word(slot, 0);
                if (flip != 0 && offset != mirror)
                {
                    operands.Byte(flip, 1);
                    rom.Word(0x4A01);
                    var unmirrored = rom.Branch(0x6700);
                    rom.Instruction(0x0640, mirror - offset);
                    rom.Label(unmirrored);
                }
                // Compare in the full word before narrowing to VDP coordinates.
                rom.Instruction(0x0640, offset + extent - 1);
                rom.Instruction(0x0C40, limit + extent - 1);
                rom.JumpUnless(0x6500, next);
                rom.Instruction(0x0640, 129 - extent);
                rom.Instruction(0x3140, dest);
            }
        }
        rom.Label(done);

        void Flip(int slot, int mask)
        {
            operands.Byte(slot, 1);
            rom.Word(0x4A01);
            var unchanged = rom.Branch(0x6700);
            rom.Instruction(0x0040, mask);
            rom.Label(unchanged);
        }
    }
}
