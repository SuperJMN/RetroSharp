namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Portable2DCompiler = ExplicitPortable2DTestHost.GameBoy;

/// <summary>
/// <c>vblank_scroll_set</c> and <c>Tilemap.SetScroll</c> on the Game Boy (#1183, #3346, #4818): frame waits write
/// SCX and SCY in VBlank right after OAM DMA so sprites and background move together and the scroll registers never
/// change on a visible scanline.
/// </summary>
public sealed class GameBoyVBlankScrollTests : VBlankScrollTests
{
    private const ushort Scy = 0xFF42;
    private const ushort Scx = 0xFF43;
    private const byte MidPicture = 72;

    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    protected override int BackgroundWrapHeight => 256;

    [Fact]
    public void Vblank_scroll_set_reaches_the_scroll_registers_at_the_next_frame_wait()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  u8 camera = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Tilemap.SetScroll(camera, 3);
                                      camera = camera + 1;
                                  }
                              }
                              """;
        var build = Portable2DCompiler.CompileSourceWithReport(source);
        var camera = build.Report.UserVariables.Single(variable => variable.Name == "camera").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { Marks = build.Report.CodeMarks, CycleAccurateLy = true };
        cpu.RunFrames(4);
        cpu.RunUntilVBlankWaitCompletions(cpu.VBlankWaitCompletions + 1);
        var entries = 0;
        cpu.OnStep = _ =>
        {
            if (cpu.AtFrameWaitEntry)
            {
                entries++;
            }
        };
        cpu.RunUntilVBlankWaitCompletions(cpu.VBlankWaitCompletions + 3);
        Assert.Equal(3, entries);
        cpu.OnStep = null;
        // Completion exposes the published scroll before the next update changes the camera.
        Assert.Equal((byte)(cpu.Wram(camera) - 1), cpu.IoRegister(Scx));
        Assert.Equal(3, cpu.IoRegister(Scy));

        var shown = new HashSet<int>();
        for (var frame = 0; frame < 300; frame++)
        {
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(MidPicture);

            // Mid-picture the loop has set the next scroll and stepped, and waits: the registers show the
            // scroll this frame's wait wrote, the one the loop set a step before.
            var set = (byte)(cpu.Wram(camera) - 2);
            Assert.Equal(set, cpu.IoRegister(Scx));
            Assert.Equal(3, cpu.IoRegister(Scy));
            shown.Add(set);
        }

        Assert.Equal(256, shown.Count);
        AssertScrollWritesInVBlank(cpu);
    }

    [Fact]
    public void A_sprite_drawn_at_a_world_place_stays_on_it_while_tilemap_set_scroll_pans()
    {
        var directory = GameBoyTestSupport.WriteSpritePngAsset(
            HeroFile,
            Enumerable.Repeat(new string('3', HeroSize), HeroSize).ToArray());
        var rom = GameBoyRomCompiler.CompileSource(PanSource, directory);
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunFrames(4);

        var frames = new List<(int ScrollX, int ScrollY, (int X, int Y)? Sprite)>();
        for (var frame = 0; frame < PanFrames; frame++)
        {
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(MidPicture);
            frames.Add((cpu.IoRegister(Scx), cpu.IoRegister(Scy), ShownSprite(cpu)));
        }

        AssertSpriteStaysInTheWorld(frames, "Game Boy");
        AssertScrollWritesInVBlank(cpu);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Frame_waits_keep_the_boot_scroll_even_with_dirty_power_on_wram()
    {
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(LateSource)) { CycleAccurateLy = true };

        // WRAM holds whatever it held at power-on.
        cpu.SetWram(GameBoyRuntimeMemoryLayout.VBlankScroll.X, 0x5A);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.VBlankScroll.Y, 0xA5);
        var frames = new List<(int ScrollX, int ScrollY)>();
        for (var frame = 0; frame < 2 * LateFrames; frame++)
        {
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(MidPicture);
            frames.Add((cpu.IoRegister(Scx), cpu.IoRegister(Scy)));
        }

        AssertBootScrollUntilTheFirstSet(frames, "Game Boy");
        AssertScrollWritesInVBlank(cpu);
    }

    [Fact]
    public void Tilemap_set_scroll_with_band_cover_keeps_box_fixed_while_background_scrolls()
    {
        const string source = """
            import RetroSharp.Portable2D;

            FontAsset Block = Font.Asset("block.png", "X");

            void Main()
            {
                Video.Init();
                Text.Print(Block, 5, 5, "X");
                Tilemap.SetScroll(8, 16);
                u8 frame = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    frame = (u8)(frame + 1);
                    if (frame == 20)
                    {
                        Scene.Cover(rows: 4);
                        Text.Print(Block, 2, 15, "X");
                    }
                    else if (frame == 50)
                    {
                        Scene.Uncover();
                    }
                }
            }
            """;

        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-gb-vblank-scroll-band-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "block.png"), 8, 8, (_, _) => ((byte)0x00, (byte)0x00, (byte)0x00, (byte)0xFF));
            var run = Target.Run(source, directory);

            run.RunFrames(35);
            var backdrop = run.ScreenPixel(4, 4);
            Assert.Equal((8, 16), LogicalScroll(run));
            // Background cell (5, 5) scrolled by (8, 16) to screen (32..39, 24..31).
            Assert.NotEqual(backdrop, run.ScreenPixel(36, 28));
            // Hardware Window box glyph at screen cell (2, 15) stays fixed at (16..23, 120..127).
            Assert.NotEqual(backdrop, run.ScreenPixel(20, 124));

            run.RunFrames(70);
            Assert.Equal((8, 16), LogicalScroll(run));
            AssertSafe(run);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The one sprite on the screen, at its screen pixel.
    private static (int X, int Y)? ShownSprite(GameBoyTestCpu cpu)
    {
        var shown = Enumerable.Range(0, 40)
            .Select(slot => (Y: cpu.Oam((ushort)(0xFE00 + (slot * 4))), X: cpu.Oam((ushort)(0xFE01 + (slot * 4)))))
            .Where(sprite => sprite.Y is > 0 and < 160 && sprite.X is > 0 and < 168)
            .ToArray();
        return shown.Length == 1 ? (shown[0].X - 8, shown[0].Y - 16) : null;
    }

    private static void AssertScrollWritesInVBlank(GameBoyTestCpu cpu)
    {
        var writes = cpu.IoWrites.Where(write => write.Register is Scx or Scy && write.LcdEnabled).ToArray();
        Assert.NotEmpty(writes);
        Assert.All(writes, write => Assert.True(
            write.Ly is >= 144 and <= 153,
            $"The program wrote ${write.Register:X4} on visible line {write.Ly}."));
    }
}
