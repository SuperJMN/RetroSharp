extern alias targetMasterSystem;

namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

public sealed class MasterSystemActorProjectileFunctionalAcceptanceTests(ITestOutputHelper output)
    : ActorProjectileFunctionalAcceptanceTests(output)
{
    // The tile each sample's world holds at a column and row: shots-simple's world is blank, and the
    // other two lay floor tiles 4 and 5 along rows 16 and 17 of their 32 columns and 18 rows, which
    // the camera starts 24 pixels above (#3635).
    private static readonly Dictionary<string, Func<int, int, int>> Worlds = new(StringComparer.Ordinal)
    {
        ["shots-simple"] = (_, _) => 0,
        ["shots-bouncy"] = FloorWorld,
        ["runner-projectile"] = FloorWorld,
    };

    internal override string Extension => "sms";

    // The samples draw every sprite in frame 0, so each asset is that frame's pieces, from the tile
    // the pattern table lays the asset at.
    internal override ActorProjectileBuild Build(SdkProjectSources source, string directory)
    {
        // The shared builds keep no sprite patterns.
        var plugins = SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create());
        var compiled = targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler.CompileSourceWithReport(
            SharedFrontend.Instance,
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: plugins,
            machineExtensions: Portable2DMasterSystemLowering.ForPlugins(plugins));
        var world = Worlds[Path.GetFileName(directory)];
        return new(
            compiled.Rom,
            compiled.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            Portable2DMasterSystemSpritePatterns.Of(compiled.ObjectPatterns).Assets.ToDictionary(
                asset => asset.Name,
                asset => new ActorProjectileAsset(
                    asset.Frames.Select(frame => (IReadOnlyList<ActorProjectilePiece>)frame.Pieces
                        .Select(piece => new ActorProjectilePiece(piece.XOffset, piece.YOffset, piece.TileOffset, 0))
                        .ToArray()).ToArray())),
            rom => new Machine(rom, compiled, world));
    }

    internal override IFunctionalRomAdapter Adapter(IFunctionalRomMachineFactory factory, FunctionalAdapterCapabilities capabilities) =>
        new MasterSystemFunctionalRomAdapter(factory, capabilities);

    private static int FloorWorld(int column, int row) => row switch
    {
        16 => 4,
        17 => 5,
        _ => 0,
    };

    // A frame ends at the first active line, after its VBlank uploaded the SAT shadow. The transfer is
    // that upload: the frame wait clears the frame flag, the IM 1 handler sets it, and the upload
    // follows before the loop runs again, so the RAM at that write, the shadow included, is what the
    // upload publishes. Only the IM 1 handler writes the flag nonzero, and it does at every frame
    // interrupt: a set that comes while the loop still runs, with no clear since the last set, ends
    // no wait and uploads nothing. The gameplay ticks are the frame wait's clears.
    private sealed class Machine : ActorProjectileMachine
    {
        private const ushort Ram = 0xC000;
        private const int RamBytes = 0x2000;
        private const ushort SatY = 0x3F00;
        private const ushort SatXPattern = 0x3F80;

        // A Y of $D0 ends the sprite list; the frame end hides a sprite with a Y of $E0, under the picture.
        private const byte EndOfList = 0xD0;
        private const byte HiddenY = 0xE0;
        private static readonly int[] Hidden = [HiddenY, HiddenY, HiddenY, HiddenY];

        private readonly MasterSystemTestMachine machine;
        private readonly MasterSystemCompileResult build;
        private readonly Func<int, int, int> world;
        private readonly List<byte[]> uploads = [];
        private int[] sat;
        private FunctionalVideoWriteObservation[] videoWrites = [];
        private long frameWaits;
        private bool waiting;

        public Machine(byte[] rom, MasterSystemCompileResult build, Func<int, int, int> world)
        {
            machine = new MasterSystemTestMachine(rom);
            this.build = build;
            this.world = world;
            machine.TraceWritesTo(Layout.Interrupts.FramePending);
            machine.OnTracedWrite = write =>
            {
                if (write.Value == 0)
                {
                    frameWaits++;
                    waiting = true;
                }
                else if (waiting)
                {
                    waiting = false;
                    uploads.Add(machine.Debugger.ReadMemory(Ram, RamBytes).Bytes);
                }
            };
            sat = FourBytesPerSprite(machine.Vram(SatY, 64), machine.Vram(SatXPattern, 128));
        }

        public override int Transfers => uploads.Count;

        // Register 9 shows the image's start, which is the camera's above a scene shorter than the playfield (#3635).
        public override (int X, int Y) ScrollCamera => (-machine.VdpRegister(8) & 0xFF, machine.VdpRegister(9) + MasterSystemCameraTests.ImageStartY(machine, build));

        public override (int X, int Y) RequestedCamera => MasterSystemSampleObservation.RequestedCamera(machine, build);

        public override int SpriteCount => 64;

        public override int EmptyOamByte => HiddenY;

        public override bool TakesSpriteEntriesAsDrawsRun => true;

        public override int ScreenWidth => MasterSystemSampleObservation.ScreenWidth;

        // A gameplay tick is a loop that reached its frame wait.
        public override long Ticks => frameWaits;

        public override long AudioTicks => 0;

        public override int Resets => machine.ResetCount;

        public override bool DisplayOn => machine.DisplayEnabled;

        // The machine starts at frame 0 with nothing run.
        public override void Run(int frame, IReadOnlySet<string> held)
        {
            if (frame == 0)
            {
                return;
            }

            machine.Held.Clear();
            machine.Held.UnionWith(held.Select(PadButton));
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            videoWrites = machine.LastFrameVramWrites.Select(write => VideoWrite(write, displayOn)).ToArray();
            sat = FourBytesPerSprite(machine.Vram(SatY, 64), machine.Vram(SatXPattern, 128));
        }

        public override byte Memory(int address) => machine.Peek((ushort)address);

        public override Func<int, byte> TransferMemory(int transfer)
        {
            var ram = uploads[transfer];
            return address => ram[address - Ram];
        }

        // The shadow as the frame end is about to upload it: its entries up to the cursor, where the frame end ends
        // the list (#4516).
        public override IReadOnlyList<byte> TransferSource(int transfer)
        {
            var ram = uploads[transfer];
            var shadow = Layout.Sprites.YTableStart - Ram;
            var ys = ram[shadow..(shadow + 64)].Take(ram[build.RamAddress("sprites.Cursor") - Ram]).Append(EndOfList).Take(64).ToArray();
            return FourBytesPerSprite([.. ys, .. new byte[64 - ys.Length]], ram[(shadow + 64)..(shadow + 192)]).Select(value => (byte)value).ToArray();
        }

        // Signed words: the camera starts above a scene shorter than the playfield (#3635).
        public override (int X, int Y) PublishedCamera(Func<int, byte> memory) => (
            SignedWord(memory, build.RamAddress("camera.XLow")),
            SignedWord(memory, build.RamAddress("camera.YLow")));

        private static short SignedWord(Func<int, byte> memory, ushort address) => (short)(memory(address) | (memory(address + 1) << 8));

        public override int Oam(int offset) => sat[offset];

        // A draw places a piece whose left edge is on the screen, as the VDP has no negative X, and
        // whose top is at most 7 lines above it.
        public override bool OnScreen(int x, int y) => x is >= 0 and < 256 && y is >= -7 and < ScreenHeight;

        // The VDP draws a sprite from the line after its Y.
        public override IEnumerable<int> PieceOam(ActorProjectilePiece piece, int tile, (int X, int Y)? shownAt) =>
            shownAt is { } at ? [(at.Y - 1) & 0xFF, at.X, tile, 0] : Hidden;

        public override bool PieceVisible(int[] oam) => Shows(oam[0]);

        public override IReadOnlyList<FunctionalBackgroundObservation> ShownBackground((int X, int Y) camera) => ScrolledBackground(machine);

        public override IReadOnlyList<FunctionalBackgroundExpectation> ExpectedBackground((int X, int Y) camera) =>
            MasterSystemSampleObservation.ExpectedBackground(world, camera);

        public override IReadOnlyList<FunctionalVideoWriteObservation> TakeVideoWrites()
        {
            var writes = videoWrites;
            videoWrites = [];
            return writes;
        }

        // The SAT is in VRAM: its writes are among the video writes.
        public override IReadOnlyList<FunctionalOamWriteObservation> TakeOamWrites() => [];

        // The SAT as four bytes a sprite, Y, X, pattern and 0. A sprite the VDP does not draw, from the
        // $D0 that ends the list on or with a Y under the picture, reads as four hidden bytes, whatever X
        // and pattern it keeps.
        private static int[] FourBytesPerSprite(byte[] ys, byte[] xPatterns)
        {
            var end = Array.IndexOf(ys, EndOfList) is var index and >= 0 ? index : ys.Length;
            return Enumerable.Range(0, ys.Length)
                .SelectMany(sprite => sprite < end && Shows(ys[sprite]) ? new int[] { ys[sprite], xPatterns[sprite * 2], xPatterns[(sprite * 2) + 1], 0 } : Hidden)
                .ToArray();
        }

        // Line Y + 1 is on the picture, or Y wraps to show the lower rows of a sprite above it.
        private static bool Shows(int y) => y < ScreenHeight - 1 || y > 255 - 8;
    }
}
