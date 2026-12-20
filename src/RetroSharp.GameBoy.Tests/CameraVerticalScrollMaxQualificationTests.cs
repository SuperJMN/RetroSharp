namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

public sealed class CameraVerticalScrollMaxQualificationTests
{
    private const long MaximumSharedFixtureQueryTCycles = 1_000;
    private const long MaximumActiveWorldQueryTCycles = 1_000;

    [Fact]
    public void Same_source_clamps_to_zero_and_preserves_both_i16_bytes_safely_on_game_boy()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-camera-vertical-scroll-max-v1");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(fixture, "src/main.rcs")), fixture);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.TracedWramBytes.Add(variables["queryStarted"].Address);
        cpu.TracedWramBytes.Add(variables["queryDone"].Address);
        cpu.TracedWramBytes.Add(variables["observed"].Address);
        cpu.TracedWramBytes.Add((ushort)(variables["observed"].Address + 1));

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(0, cpu.Wram(variables["observed"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["observed"].Address + 1)));
        Assert.InRange(MarkerCycle("queryDone") - MarkerCycle("queryStarted"), 1, MaximumSharedFixtureQueryTCycles);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);

        long MarkerCycle(string name) => cpu.WramByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycles;
    }

    [Fact]
    public void Game_boy_active_world_maximum_is_248_and_every_activated_world_must_fit_the_byte()
    {
        var maximumDirectory = WriteBlankWorld(49);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(WorldAssetSource(49), maximumDirectory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.TracedWramBytes.Add(variables["queryStarted"].Address);
        cpu.TracedWramBytes.Add(variables["queryDone"].Address);

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(248, cpu.Wram(variables["observed"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["observed"].Address + 1)));
        Assert.InRange(MarkerCycle("queryDone") - MarkerCycle("queryStarted"), 1, MaximumActiveWorldQueryTCycles);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);

        var oversizedDirectory = WriteBlankWorld(50);
        var oversized = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.GameBoy.CompileSource(WorldAssetSource(50), oversizedDirectory),
            DiagnosticCodes.SdkOperationTarget,
            "Camera.VerticalScrollMax()");
        Assert.Equal("Camera.VerticalScrollMax() would be 256px, which exceeds its 8-bit result; use a scene of at most 49 rows.", oversized.Message);

        long MarkerCycle(string name) => cpu.WramByteWrites.Single(write => write.Address == variables[name].Address && write.Value == 1).Cycles;
    }

    [Fact]
    public void Game_boy_static_world_map_maximum_is_248()
    {
        var maximum = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(StaticWorldMapSource(49));
        var variables = maximum.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(maximum.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(248, cpu.Wram(variables["observed"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["observed"].Address + 1)));
    }

    [Fact]
    public void Game_boy_active_world_asset_query_uses_committed_height_without_camera_init()
    {
        var directory = WriteBlankWorld(49);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(WorldAssetSource(49, initializeCamera: false), directory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(248, cpu.Wram(variables["observed"].Address));
        Assert.Equal(0, cpu.Wram((ushort)(variables["observed"].Address + 1)));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    private static string WorldAssetSource(int cameraHeight, bool initializeCamera = true)
    {
        var cameraSetup = initializeCamera
            ? $$"""
                Camera.Init(1, 0, {{cameraHeight}});
                Camera.SetPosition(0, 1);
                """
            : string.Empty;
        return $$"""
                                            import RetroSharp.Portable2D;

                                            SceneAsset Level = Scene.Load("world.tmj");

                                            void Main()
                                            {
                                                Video.Init();
                                                {{cameraSetup}}
                                                Scene.BeginActivate(Level);
                                                while (!Scene.AdvanceActivation()) { }
                                                i16 observed = -1;
                                                u8 queryStarted = 0;
                                                u8 queryDone = 0;
                                                u8 done = 0;
                                                queryStarted = 1;
                                                observed = Camera.VerticalScrollMax();
                                                queryDone = 1;
                                                done = 1;
                                                while (true) { Video.WaitVBlank(); }
                                            }
                                            """;
    }

    private static string StaticWorldMapSource(int height)
    {
        var cells = string.Join(", ", Enumerable.Repeat("0", height));
        return $$"""
                  import RetroSharp.Portable2D;

                  void Main()
                  {
                      Video.Init();
                      Scene.Column(0, {{cells}});
                      Scene.Flags(0, {{cells}});
                      Scene.Map(1, 0, {{height}});
                      Camera.Init(1, 0, {{height}});
                      Camera.SetPosition(0, 1);
                      i16 observed = Camera.VerticalScrollMax();
                      u8 done = 1;
                      while (true) { Video.WaitVBlank(); }
                  }
                  """;
    }

    private static string WriteBlankWorld(int height)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "world.tmj"), $$"""
            {
              "type": "map", "orientation": "orthogonal", "infinite": false,
              "width": 1, "height": {{height}}, "tilewidth": 8, "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [],
              "layers": [ { "type": "tilelayer", "name": "scene", "width": 1, "height": {{height}}, "data": [{{string.Join(',', Enumerable.Repeat(0, height))}}] } ]
            }
            """);
        return directory;
    }
}
