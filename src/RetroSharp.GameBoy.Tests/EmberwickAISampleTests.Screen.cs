namespace RetroSharp.GameBoy.Tests;

using RetroSharp.AI.Host;
using RetroSharp.Core.Imaging;
using RetroSharp.GameBoy.Testing;
using Xunit;

/// <summary>
/// The view of the screen the host rebuilds from the console's video memory (#4459), against the frame a reference
/// emulator with a real PPU draws from that memory: the sample's ROM runs on <see cref="GameBoyReferenceMachine"/>,
/// which is the headless console the host looks at.
/// </summary>
public sealed partial class EmberwickAISampleTests
{
    // The scanline a look is taken at unless a test names one: the vertical blank's publication is over, and the frame
    // the machine completes next is the one it draws from the memory the look read.
    private const byte LookLine = 1;

    // The Tree scene of #4457: the overworld with the HUD, the hero, Lyra and a pickup on screen.
    [Fact]
    public async Task The_view_of_the_overworld_is_the_reference_emulators_frame_and_takes_one_read_of_the_bus()
    {
        using var console = ScreenConsole.Start();
        console.Player.PlaceHero(216, 192, "Up");
        console.Run(180);
        console.RunUntilLine(LookLine);

        var view = await console.ViewAsync(pageBand: true);

        Assert.True(
            console.Sprites().Count >= 5 && (console.Read(Lcdc) & 0x20) != 0,
            "The scene no longer shows the HUD's window and five sprites (the hero's two, Lyra's two and a pickup's).");
        AssertShows(console.NextFrame(), view);
        Assert.Contains(view.Locate(216, 192), console.Sprites());
        Assert.Equal((1, 0), (console.BusReads.Count, console.OtherAccesses));
        // RetroArch matches an answer to its read by the address it echoes: no byte may be asked twice.
        var asked = console.BusReads.Single().SelectMany(range => Enumerable.Range(range.Start, range.Length)).ToArray();
        Assert.Equal(asked.Length, asked.Distinct().Count());
    }

    // The hall is the third scene of the map: the camera's X includes its origin there, so the hero's sprite is where the
    // view places him only with the origin taken off. A bat flies and a turret shoots, so the sprite table changes from
    // frame to frame.
    [Fact]
    public async Task The_view_of_the_hall_with_its_foes_is_the_reference_emulators_frame()
    {
        using var console = ScreenConsole.Start();
        // Through the doors: up into the cave mouth, then left out of the entry into WestHall.
        console.Player.PlaceHero(320, 56, "Up");
        console.Run(60, "Up");
        console.Player.PlaceHero(32, 112, "Left");
        console.Run(60, "Left");
        console.Player.PlaceHero(56, 80, "Right");
        console.Run(220);
        Assert.Equal("WestHall", console.Player.Room);

        // The bat hurts the hero, who then blinks: his sprites show on some frames only.
        var heroShown = new List<bool>();
        for (var look = 0; look < 4; look++)
        {
            console.Run(7);
            console.RunUntilLine(LookLine);
            var view = await console.ViewAsync(pageBand: true);
            var hero = console.Player.Hero;
            heroShown.Add(console.Sprites().Contains(view.Locate(hero.X, hero.Y)));

            Assert.True(console.Sprites().Count >= 4, $"The hall no longer shows a bat's two sprites and a turret's two: {string.Join(" ", console.Sprites())}.");
            AssertShows(console.NextFrame(), view);
        }

        Assert.Contains(true, heroShown);
    }

    // Select beside Lyra with no host connected opens the box with her fallback line: the page over a band of rows, which
    // two interrupts switch in and out within each frame, so the registers hold the scene's map and scroll above the
    // band's line and the page's below it.
    [Fact]
    public async Task The_view_draws_the_dialogue_box_when_asked_and_the_scene_under_it_by_default()
    {
        const int BoxTop = OfflineBoxTop * 8;
        const int HudTop = PlayfieldRows * 8;
        using var console = ScreenConsole.Start();
        var lyra = console.Player.Companion;
        console.Player.PlaceHero(lyra.X - 16, lyra.Y, "Right");
        console.Run(180);
        console.RunUntilLine(LookLine);
        var before = console.NextFrame();
        console.Run(4, "Select");
        console.Run(120);

        console.RunUntilLine(LookLine);
        var drawn = await console.ViewAsync(pageBand: true);
        var scene = await console.ViewAsync(pageBand: false);
        var frame = console.NextFrame();
        // Within the band, where LCDC and the scroll registers are the page's.
        console.RunUntilLine((byte)(BoxTop + 8));
        var pageLcdc = console.Read(Lcdc);
        var drawnWithin = await console.ViewAsync(pageBand: true);
        var sceneWithin = await console.ViewAsync(pageBand: false);
        var frameWithin = console.NextFrame();

        // The page's row above the box is blank, as the scene's last line above the band happens to be. With the last
        // line of that row's first tile made the darkest colour, a band drawn a line early would show it. The tile's
        // picture is where the page's LCDC addresses it: from $8000, or around $9000 for a split background (#4485).
        console.RunUntilLine(152);
        var tileAbove = console.Read(SecondMap + ((HudRows + OfflineBoxTop - 1) * 32));
        var pictureAbove = (pageLcdc & 0x10) != 0 ? 0x8000 + (tileAbove * 16) : 0x9000 + ((sbyte)tileAbove * 16);
        console.Write(pictureAbove + 14, 0xFF);
        console.Write(pictureAbove + 15, 0xFF);
        var drawnOverRow = await console.ViewAsync(pageBand: true);
        var frameOverRow = console.NextFrame();
        Assert.True(
            Rows(frameOverRow, BoxTop - 1, BoxTop).Take(8).Any(tone => tone != 3),
            "The scene's line above the box is as dark as the line poked into the page.");
        AssertShows(frameOverRow, drawnOverRow);
        Assert.False(
            Rows(before, BoxTop, HudTop).SequenceEqual(Rows(frame, BoxTop, HudTop)),
            "Select beside Lyra no longer opens a box over the rows above the HUD.");
        AssertShows(frame, drawn);
        AssertShows(frameWithin, drawnWithin);
        foreach (var view in new[] { scene, sceneWithin })
        {
            Assert.Equal(Rows(frame, 0, BoxTop), Rows(view.Pixels, 0, BoxTop));
            Assert.Equal(Rows(before, BoxTop, HudTop), Rows(view.Pixels, BoxTop, HudTop));
        }
    }

    // What the hardware does with registers and sprites the sample does not use, poked into the machine at the end of a
    // vertical blank, after the game's publication, so the next frame is drawn with them.
    [Fact]
    public async Task The_view_draws_as_the_hardware_does_what_the_sample_does_not_use()
    {
        const int Oam = 0xFE00;
        const int ObjectPalette1 = 0xFF49;
        const int WindowY = 0xFF4A;
        const int WindowX = 0xFF4B;
        using var console = ScreenConsole.Start();
        console.Player.PlaceHero(216, 192, "Up");
        console.Run(180);

        void EachSprite(Action<int> poke)
        {
            for (var entry = 0; entry < 40; entry++)
            {
                poke(Oam + (entry * 4));
            }
        }

        // Twelve copies of the hero's first sprite on one line, each 4 pixels from the last, so each covers half of the next.
        // Its picture becomes four columns of colours 0, 0, 2, 2, 1, 1, 3, 3, so where two overlap they differ.
        void Row(Func<int, int> x) => EachSprite(entry =>
        {
            for (var line = 0; line < 16; line++)
            {
                console.Write(0x8000 + ((console.Read(Oam + 2) & 0xFE) * 16) + (line * 2), 0x0F);
                console.Write(0x8000 + ((console.Read(Oam + 2) & 0xFE) * 16) + (line * 2) + 1, 0x33);
            }

            var index = (entry - Oam) / 4;
            console.Write(entry, (byte)(index < 12 ? 80 : 0));
            console.Write(entry + 1, (byte)x(index));
            console.Write(entry + 2, console.Read(Oam + 2));
            console.Write(entry + 3, 0);
        });

        var cases = new (string Name, Action Poke)[]
        {
            ("sprites of 8x8", () => console.Write(Lcdc, (byte)(console.Read(Lcdc) & ~0x04))),
            ("sprites flipped upside down, in the second palette", () =>
            {
                console.Write(ObjectPalette1, 0x1B);
                EachSprite(entry => console.Write(entry + 3, (byte)(console.Read(entry + 3) | 0x50)));
            }),
            ("sprites behind the background", () => EachSprite(entry => console.Write(entry + 3, (byte)(console.Read(entry + 3) | 0x80)))),
            ("tiles' pictures addressed from the other base, $8000 or $8800", () => console.Write(Lcdc, (byte)(console.Read(Lcdc) ^ 0x10))),
            ("the background and the window off", () => console.Write(Lcdc, (byte)(console.Read(Lcdc) & ~0x01))),
            ("the background and the window on the other tile maps", () => console.Write(Lcdc, (byte)(console.Read(Lcdc) ^ 0x48))),
            ("the window from part-way across and down", () =>
            {
                console.Write(WindowX, 87);
                console.Write(WindowY, 60);
            }),
            ("more sprites on a line than it shows, leftmost last in the table", () => Row(index => 100 - (index * 4))),
            ("sprites overlapping, leftmost first in the table", () => Row(index => 20 + (index * 4))),
            ("no sprites", () => console.Write(Lcdc, (byte)(console.Read(Lcdc) & ~0x02))),
        };
        foreach (var (name, poke) in cases)
        {
            console.RunUntilLine(152);
            var registers = Enumerable.Range(Lcdc, 12).Select(console.Read).ToArray();
            var unpoked = await console.ViewAsync(pageBand: true);
            poke();

            var view = await console.ViewAsync(pageBand: true);
            var frame = console.NextFrame();

            Assert.False(unpoked.Pixels.SequenceEqual(view.Pixels), $"The case of {name} no longer changes the screen.");
            Assert.True(frame.SequenceEqual(view.Pixels), $"With {name}: {Difference(frame, view)}");
            // The game publishes the sprite table again each frame, and keeps the registers it does not write.
            for (var register = 0; register < registers.Length; register++)
            {
                // LY, at $FF44, and DMA, at $FF46, which starts a transfer, are not written back.
                if (register is not (4 or 6))
                {
                    console.Write(Lcdc + register, registers[register]);
                }
            }

            console.Run(2);
        }
    }

    [Fact]
    public async Task A_window_of_the_view_around_the_hero_at_4x_is_that_part_of_the_view_and_its_png_decodes_to_it()
    {
        using var console = ScreenConsole.Start();
        console.Player.PlaceHero(216, 192, "Up");
        console.Run(180);
        console.RunUntilLine(LookLine);
        var view = await console.ViewAsync(pageBand: false);

        var window = view.Around(216 + 8, 192 + 8, 64, 64).Zoom(4);

        var (left, top) = view.Locate(window.WorldX, window.WorldY);
        var part =
            from y in Enumerable.Range(0, 256)
            from x in Enumerable.Range(0, 256)
            select view.Pixels[((top + (y / 4)) * view.Width) + left + (x / 4)];
        Assert.Equal((256, 256, 4), (window.Width, window.Height, window.Scale));
        Assert.Equal(part, window.Pixels);
        // The hero, 16 pixels wide and tall, stands in the middle of the window.
        Assert.Equal(((32 - 8) * 4, (32 - 8) * 4), window.Locate(216, 192));
        Assert.Equal(view.Locate(216, 192), (left + 32 - 8, top + 32 - 8));
        Assert.Equal(window.Pixels, view.Zoom(4).Around(216 + 8, 192 + 8, 64, 64).Pixels);
        // A window around a place at the screen's edge stays on the screen.
        Assert.Equal((view.WorldX, view.WorldY), Corner(view.Around(view.WorldX, view.WorldY, 64, 64)));
        Assert.Equal((view.WorldX + 160 - 64, view.WorldY + 144 - 64), Corner(view.Around(view.WorldX + 159, view.WorldY + 143, 64, 64)));

        var file = Path.Combine(Path.GetTempPath(), $"retrosharp-view-{Guid.NewGuid():N}.png");
        try
        {
            var bytes = window.ToPng();
            File.WriteAllBytes(file, bytes);
            var png = PngImage.Read(file);
            // The last chunk, IEND, is always these bytes: its length, its name and their CRC-32.
            Assert.Equal([0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82], bytes[^12..]);
            Assert.Equal((window.Width, window.Height), (png.Width, png.Height));
            Assert.Equal(
                window.Pixels.SelectMany(pixel => new[] { (byte)(view.Palette[pixel] >> 16), (byte)(view.Palette[pixel] >> 8), (byte)view.Palette[pixel], (byte)0xFF }),
                png.RgbaPixels);
        }
        finally
        {
            File.Delete(file);
        }

        static (int X, int Y) Corner(AIScreenView window) => (window.WorldX, window.WorldY);
    }

    [Fact]
    public async Task A_console_with_no_video_memory_and_a_target_with_no_renderer_on_a_console_with_no_frame_give_no_view_and_say_why()
    {
        using var console = ScreenConsole.Start();
        var manifest = CompiledSample.Bundle.Manifest;

        var noBus = await AIScreen.LookAsync(new AIGameSession(manifest, new HeadlessEmulatorTransport(console.Read, (_, _) => { })));
        var noRenderer = await AIScreen.LookAsync(new AIGameSession(manifest with { Target = "sms" }, console));

        Assert.Null(noBus.View);
        Assert.Equal($"The console gives no video memory: asked for 12 byte(s) at 0xFF40, it answered '{HeadlessEmulatorTransport.NoBus}'.", noBus.Reason);
        Assert.Null(noRenderer.View);
        Assert.Equal("The console gives no frame: this console has no way to give its frame.", noRenderer.Reason);
        Assert.Empty(console.BusReads);
    }

    private static void AssertShows(byte[] frame, AIScreenView view) => Assert.True(frame.SequenceEqual(view.Pixels), Difference(frame, view));

    private static string Difference(byte[] frame, AIScreenView view)
    {
        var differing = Enumerable.Range(0, frame.Length).Where(pixel => frame[pixel] != view.Pixels[pixel]).ToArray();
        return differing.Length == 0
            ? "no pixel differs"
            : $"{differing.Length} of {frame.Length} pixels differ, the first at ({differing[0] % view.Width}, {differing[0] / view.Width}): the frame's tone is {frame[differing[0]]}, the view's {view.Pixels[differing[0]]}.";
    }

    // The screen's lines from one to another, the last excluded.
    private static IEnumerable<byte> Rows(IEnumerable<byte> pixels, int from, int to) =>
        pixels.Skip(from * GameBoyReferenceMachine.Width).Take((to - from) * GameBoyReferenceMachine.Width);

    /// <summary>
    /// The sample's ROM on the reference emulator, as the console the host looks at: its memory, the whole CPU bus
    /// included, counted as the host reads and writes it.
    /// </summary>
    private sealed class ScreenConsole : IEmulatorMemoryTransport, IDisposable
    {
        private readonly GameBoyReferenceMachine machine = new(CompiledSample.Build.Rom);
        private readonly AIManifest manifest = CompiledSample.Bundle.Manifest;
        private readonly HeadlessEmulatorTransport memory;
        private readonly AIGameSession host;

        private ScreenConsole()
        {
            memory = new HeadlessEmulatorTransport(Read, Write, readBus: Read);
            host = new AIGameSession(manifest, this);
            Player = new GamePlayer(manifest, address => machine.Read(address), (address, value) => machine.Write(address, value));
        }

        /// <summary>The hero and companion's places and room, by what the manifest says of them.</summary>
        public GamePlayer Player { get; }

        /// <summary>The reads of the bus the host made, each its ranges, and its other reads and writes.</summary>
        public List<IReadOnlyList<AIBusRange>> BusReads { get; } = [];

        public int OtherAccesses { get; private set; }

        public static ScreenConsole Start()
        {
            var console = new ScreenConsole();
            console.Run(60);
            return console;
        }

        public int Read(int address) => machine.Read(address);

        public void Write(int address, int value) => machine.Write(address, (byte)value);

        public void Run(int frames, params string[] held) => machine.RunFrames(frames, held);

        public void RunUntilLine(byte line) => machine.RunUntilLine(line);

        /// <summary>The frame the machine completes next: the one it draws from the memory it holds now.</summary>
        public byte[] NextFrame()
        {
            machine.RunFrames(1);
            return machine.Frame();
        }

        public async Task<AIScreenView> ViewAsync(bool pageBand)
        {
            var look = await AIScreen.LookAsync(host, pageBand);
            return look.View ?? throw new InvalidOperationException(look.Reason);
        }

        /// <summary>The top-left corners of the sprites on screen: the table's entries with Y from 1 to 159 and X from 1 to 167.</summary>
        public IReadOnlyList<(int X, int Y)> Sprites() =>
            [.. from entry in Enumerable.Range(0, 40)
                let y = Read(0xFE00 + (entry * 4))
                let x = Read(0xFE01 + (entry * 4))
                where y is > 0 and < 160 && x is > 0 and < 168
                select (x - 8, y - 16)];

        public Task<string> PingAsync(CancellationToken cancellationToken = default) => memory.PingAsync(cancellationToken);

        public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
        {
            OtherAccesses++;
            return memory.ReadRamAsync(cpuAddress, length, cancellationToken);
        }

        public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            OtherAccesses++;
            return memory.WriteRamAsync(cpuAddress, data, cancellationToken);
        }

        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default)
        {
            BusReads.Add(ranges);
            return memory.ReadBusAsync(ranges, cancellationToken);
        }

        public void Dispose() => machine.Dispose();

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
