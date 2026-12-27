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
    public override IReadOnlyList<Diagnostic> Warnings => room?.Warning is { } warning ? [.. setup.Audio.Warnings, warning] : setup.Audio.Warnings;
    public override MegaDriveRuntime? Runtime => audio?.Runtime;
    private Vdp video = null!;
    private Cartridge rom => video.Rom;
    private VdpArt art = null!;
    private bool applies;
    private sealed class ScrollRam(RamBlockFields fields, bool strip, MegaDriveRoom? scene) : RamBlock(fields)
    {
        public RamField TargetY { get; } = fields.Field(2);
        public RamField Pending { get; } = fields.Field(2, used: strip);
        public RamField Y { get; } = fields.Field(2);
        public RamField Phase { get; } = fields.Field(2, used: strip);
        public RamField TargetX { get; } = fields.Field(2, used: !strip);
        public RamField X { get; } = fields.Field(2, used: !strip);
        public RamField Left { get; } = fields.Field(2, used: !strip);
        public RamField Edges { get; } = fields.Field(4 * Math.Max(Capabilities.BackgroundBufferTiles.Width, Capabilities.MaxBackgroundTileWritesPerFrame + (scene?.ChangeSlots ?? 0)) + 2, used: !strip);
        public RamField Top { get; } = fields.Field(2, used: !strip);
        public RamField Queued { get; } = fields.Field(2, used: scene?.Items != null);
        public RamField Changes { get; } = fields.Field(4 * MegaDriveRoom.ChangeCapacity, used: scene?.Items != null);
        public RamField Taken { get; } = fields.Field(scene?.Items?.StateBytes ?? 1, used: scene?.Items != null);
        public RamField Visible { get; } = fields.Field(1, used: !strip);
        public RamField Restart { get; } = fields.Field(1);
    }

    private ScrollRam scroll = null!;

    public override void Configure(IFrontendProgram program, SharedBodyPlan bodies, Vdp vdp)
    {
        video = vdp;
        room = null;
        animations = null;
        readsFlags = false;
        applies = false;
        codes.Clear();
        art = Build(program, bodies);
        var index = program.ProgramIndex;
        audio = SdkAudioOperationCollector.Collect(index.Main!.Block, index.Functions, program.TargetIntrinsics,
            program.ResourceDeclarations).Count == 0 ? null : new(rom, setup.Audio);
        if (art.Tiles.Length == 0) return;
        video.Patterns(art.Tiles, art.Colors, art.Entries);
        video.TransientSprites = art.Entries;
        if (art.Strip != null || room != null)
        {
            var fields = new RamBlockFields(room == null ? "strip" : "room");
            scroll = new(fields, art.Strip != null, room);
            video.Reserve(fields);
            video.ExtraClocks = room == null ? 1300 : 200;
            if (room != null && (!room.Resident || room.Items != null))
                video.ExtraClocks += Vdp.CellClocks((room.Resident ? 0 : Capabilities.MaxBackgroundTileWritesPerFrame) + room.ChangeSlots);
            animations = room?.Frames.Count > 0 && SdkAnimationTimers.HasTimers(index) ? new(room, video) : null;
            video.WidePlane = room != null;
            video.HoldDisplay = room != null && plans.Program.WorldActivation.HoldsBootDisplay;
        }
        if (Window != null) ReserveWindow(Window);
    }

    public override void Initialize()
    {
        if (art.Strip != null)
        {
            ResetScroll();
            rom.Reference(0x4EB9, "$seed");
        }
        if (art.Room != null)
        {
            ResetScroll();
            if (room!.Items is { } items)
            {
                rom.Instruction(0x4278, scroll.Queued);
                for (int i = 0; i < items.StateBytes; i++) rom.Instruction(0x4238, scroll.Taken + i);
            }
            rom.Instruction(0x31FC, room.X / 8); rom.Word(scroll.Left);
            rom.Instruction(0x31FC, room.Y / 8); rom.Word(scroll.Top);
            rom.Instruction(0x11FC, video.HoldDisplay ? 0 : 1); rom.Word(scroll.Visible);
            rom.Reference(0x4EB9, "$seed");
            RoomScroll();
            animations?.Initialize();
            if (!video.HasWait)
            {
                UploadArt();
            }
        }
        if (Window != null) BootWindow(Window);
    }

    private void UploadArt()
    {
        video.Write(32);
        rom.Reference(0x45F9, "$patterns");
        video.Copy(art.Tiles.Length);
        video.Palette();
    }

    private void ResetScroll()
    {
        if (room != null)
        {
            rom.Instruction(0x31FC, room.X); rom.Word(scroll.TargetX);
            rom.Instruction(0x31FC, room.X); rom.Word(scroll.X);
            rom.Instruction(0x31FC, room.Y); rom.Word(scroll.TargetY);
            rom.Instruction(0x31FC, room.Y); rom.Word(scroll.Y);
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
        if (room?.Items != null) CollectProbe(room.Items);
        if (applies)
        {
            rom.Label("$apply");
            if (room != null) { rom.Instruction(0x31F8, scroll.TargetX); rom.Word(scroll.X); }
            rom.Instruction(0x31F8, scroll.TargetY); rom.Word(room == null ? scroll.Pending : scroll.Y);
            if (waits) rom.Word(0x4E75);
        }
        return applies && !waits;
    }

    public override void PrepareBlank(Func<string, int> address)
    {
        if (room != null && (!room.Resident || room.Items != null)) PrepareEdges(room);
        animations?.Prepare(program.ProgramIndex, address);
        if (Window != null) PrepareWindow(Window);
    }

    public override void EnterBlank()
    {
        if (room is { Resident: false } || art.Strip != null)
        {
            rom.Instruction(0x4A38, scroll.Restart);
            rom.JumpUnless(0x6600, "$ready");
            // A restart replaces the whole visible plane. Keep the display
            // off until a fresh blank so the new origin never shows old rows.
            video.Register(0x8104);
            rom.Reference(0x4EB9, "$seed");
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
        if (art.Strip != null) Scroll(art.Strip);
        if (room != null)
        {
            if (!room.Resident || room.Items != null) video.Drain(scroll.Edges, Vdp.PlaneA);
            RoomScroll();
        }
        animations?.Upload();
        if (Window != null) video.Drain(windowRam.Queue, Vdp.Window);
    }

    public override void EmitData()
    {
        if (art.Room != null)
        {
            if (room!.Items != null) CollectibleData(room);
            rom.Label("$room");
            rom.Data(art.Room);
            animations?.Data();
        }
        if (readsFlags)
        {
            rom.Label("$flags");
            rom.Data(room!.Flags);
            rom.AlignWord();
        }
        foreach (var (table, label) in codes)
        {
            rom.Label(label);
            foreach (int cell in table) rom.Word(cell);
        }
    }

    // A word delta takes the short way across wrap. Walk at most one
    // tile per application, retaining the source phase across word wrap.
    private void Scroll(VdpStrip strip)
    {
        int period = strip.Rows * 8;
        rom.Instruction(0x3038, scroll.Pending);
        rom.Instruction(0x9078, scroll.Y); // SUB.W scroll.Y,D0
        rom.Instruction(0x0C40, strip.Step);
        var checkLower = rom.Branch(0x6F00); // BLE
        rom.Word(0x7000 | strip.Step);
        rom.Label(checkLower);
        rom.Instruction(0x0C40, -strip.Step);
        var bounded = rom.Branch(0x6C00); // BGE
        rom.Word(0x7000 | (byte)-strip.Step);
        rom.Label(bounded);
        rom.Instruction(0x3238, scroll.Phase);
        rom.Word(0xD240); // ADD.W D0,D1
        var nonnegative = rom.Branch(0x6A00); // BPL
        rom.Instruction(0x0641, period);
        rom.Label(nonnegative);
        Wrap();
        rom.Instruction(0x31C1, scroll.Phase);
        rom.Instruction(0x3238, scroll.Y);
        rom.Word(0xD240);
        rom.Instruction(0x31C1, scroll.Pending); // consume this step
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
        video.Register(0x4000); video.Register(0x10);
        rom.Instruction(0x30B8, scroll.Y); // plane A scroll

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
        rom.Instruction(0xC0FC, pattern.Tiles);
        Flip(4, 0x0800);
        if (draw.FlipY is not null) Flip(5, 0x1000);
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
