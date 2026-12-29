namespace RetroSharp.MasterSystem.Tests;

using System.Text;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemRomCompilerTests
{
    // The first local lives at the start of the user locals.
    private const ushort TicksAddress = 0xC000;

    private const ushort PauseCountAddress = MasterSystemRuntimeMemoryLayout.Interrupts.PauseCount;

    // Boot clears video memory with the display off before the program starts.
    private const int BootFrames = 10;

    private const string TickingProgram = """
                                          import RetroSharp.Portable2D;

                                          void Main() {
                                              Video.Init();
                                              u8 ticks = 0;
                                              while (true) {
                                                  Video.WaitVBlank();
                                                  ticks = ticks + 1;
                                              }
                                          }
                                          """;

    [Fact]
    public void Pure_language_program_runs_one_tick_per_frame_with_the_display_on()
    {
        var machine = new MasterSystemTestMachine(Compile(TickingProgram));
        machine.RunFrames(BootFrames);
        var before = machine.Peek(TicksAddress);

        machine.RunFrames(30);

        Assert.Equal(30, (byte)(machine.Peek(TicksAddress) - before));
        Assert.True(machine.Vdp.Mode4);
        Assert.True(machine.Vdp.DisplayEnabled);
        Assert.Equal(0xFF, machine.VdpRegister(2));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Video_memory_is_written_only_during_boot_with_the_display_off()
    {
        var machine = new MasterSystemTestMachine(Compile(TickingProgram));
        var wroteVram = false;

        // Every frame that writes VRAM starts with the display off; once it is on, nothing writes.
        for (var frame = 0; frame < BootFrames + 30; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            if (machine.LastFrameVramWrites.Count == 0)
            {
                continue;
            }

            wroteVram = true;
            Assert.False(displayOnAtStart, $"VRAM written in frame {frame} with the display on");
        }

        Assert.True(wroteVram);
        Assert.True(machine.DisplayEnabled);
    }

    [Fact]
    public void Boot_clears_video_memory_whitens_cram_and_ends_the_sprite_list()
    {
        var machine = new MasterSystemTestMachine(Compile(TickingProgram));
        machine.RunFrames(BootFrames);

        Assert.All(machine.Vram(0x0000, 0x3F00), value => Assert.Equal(0, value));
        Assert.Equal(0xD0, machine.Vram(0x3F00, 1)[0]);
        Assert.All(machine.Cram(0, 32), value => Assert.Equal(0x3F, value & 0x3F));
    }

    [Fact]
    public void Pause_increments_the_pause_count()
    {
        var machine = new MasterSystemTestMachine(Compile(TickingProgram));
        machine.RunFrames(BootFrames);
        Assert.Equal(0, machine.Peek(PauseCountAddress));

        machine.Held.Add("pause");
        machine.RunFrames(2);

        Assert.Equal(1, machine.Peek(PauseCountAddress));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void World_activation_queries_without_world_assets_fail_with_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  bool busy = Scene.IsActivating();
                              }
                              """;

        var exception = Assert.Throws<CompilerDiagnosticException>(() => Compile(source));
        Assert.Contains("Scene.IsActivating", exception.Message, StringComparison.Ordinal);
        Assert.Contains("only over SceneAsset scenes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rom_carries_a_valid_tmr_sega_header()
    {
        var rom = Compile(TickingProgram);

        Assert.Equal(0x8000, rom.Length);
        Assert.Equal("TMR SEGA", Encoding.ASCII.GetString(rom, 0x7FF0, 8));
        var checksum = rom.Take(0x7FF0).Sum(value => value) & 0xFFFF;
        Assert.Equal(checksum, rom[0x7FFA] | (rom[0x7FFB] << 8));
        Assert.Equal(0x4C, rom[0x7FFF]);
    }

    [Fact]
    public void Logical_palette_slots_beyond_the_four_fail_with_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  Video.Init();
                                  Palette.Background(4, 0, 1, 2, 3);
                                  Video.Present();
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => Compile(source), RetroSharp.Core.DiagnosticCodes.SdkArgumentOutOfRange);
        Assert.Contains("'Palette.Background' argument 1 must be between 0 and 3 on Master System.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_world_repeat_is_located_at_the_repeated_call()
    {
        const string source = "inline [resource(\"world_repeat_y\")] void Repeat() { }\nvoid Main() {\n    Repeat();\n    Repeat();\n}";

        var exception = DiagnosticAssert.Throws(() => Compile(source), RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, source, "Repeat()");

        Assert.Equal(source.LastIndexOf("Repeat()", StringComparison.Ordinal), exception.Diagnostics[0].Location.Start);
    }

    [Fact]
    public void Neutral_project_data_executes_every_bounded_lookup()
    {
        var root = Path.GetDirectoryName(TestRepository.Path("validation/fixtures/immutable-data-neutral/main.rcs"))!;
        var tables = ProjectImmutableDataReader.Read("signals", "data.json", File.ReadAllText(Path.Combine(root, "data.json")));

        var run = MasterSystemCodegenRun.Run(
            MasterSystemRomCompiler.CompileSourceWithReport(File.ReadAllText(Path.Combine(root, "main.rcs")), projectImmutableData: tables));

        Assert.Equal(0, run.Value("failed"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void Boot_turns_the_display_on_outside_the_picture(bool gameGear, bool waitsForFrames)
    {
        var source = waitsForFrames
            ? TickingProgram
            : """
              import RetroSharp.Portable2D;

              void Main() {
                  Video.Init();
              }
              """;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var rom = MasterSystemRomCompiler.CompileSource(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var machine = MasterSystemManagedGame.NewMachine(rom, gameGear);

        for (var frame = 1; frame <= BootFrames; frame++)
        {
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            MasterSystemManagedGame.AssertDisplayComesOnOutsideThePicture(step, $"boot frame {frame}");
        }

        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Multi_scene_program_with_follow_in_start_shows_its_display_before_any_scene_activates(bool gameGear)
    {
        // A multi-scene game that registers Camera.Follow in Start before activating a scene (e.g. a title screen)
        // must still turn the display on outside the picture and keep it on until activation begins.
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("../shared/world-activation/stage1.tmj");
                              SceneAsset Stage2 = Scene.Load("../shared/world-activation/stage2.tmj");
                              SpriteAsset Hero = Sprite.Asset("../shared/platformer-assets/sprites/crawler.png", 16, 16);

                              struct Runner : ICameraTarget
                              {
                                  i16 x;
                                  i16 y;
                                  pure i16 X() => x;
                                  pure i16 Y() => y;
                              }

                              struct TitleGame : IGame
                              {
                                  Runner runner;
                                  u16 ticks;

                                  void Start()
                                  {
                                      Camera.Follow(runner);
                                  }

                                  void Update()
                                  {
                                      ticks += 1;
                                      if (ticks == 120) { Scene.Activate(Stage1); }
                                      if (ticks == 240) { Scene.Activate(Stage2); }
                                  }

                                  void Draw()
                                  {
                                      Sprite.Draw(Hero, 40, 40, 0);
                                  }
                              }

                              void Main()
                              {
                                  TitleGame game;
                                  Game.Run(ref game);
                              }
                              """;
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var rom = MasterSystemRomCompiler.CompileSource(
            source,
            TestRepository.Path("samples/world-activation"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var machine = MasterSystemManagedGame.NewMachine(rom, gameGear);

        for (var frame = 1; frame <= 30; frame++)
        {
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            MasterSystemManagedGame.AssertDisplayComesOnOutsideThePicture(step, $"frame {frame}");
        }

        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    private static byte[] Compile(string source) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
