namespace RetroSharp.Cli.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Tests;
using Xunit;
using RetroSharp.Sdk.Portable2D.NES;

public sealed class NesTiledAnimationCliTests
{
    [Fact]
    public void Runtime_toggle_freezes_the_current_frame_without_ppu_commits_then_resumes()
    {
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var sourcePath = Path.Combine(Path.GetTempPath(), $"retrosharp-tiled-animation-toggle-{Guid.NewGuid():N}.rcs");
        var romPath = Path.ChangeExtension(sourcePath, ".nes");
        try
        {
            File.WriteAllText(
                sourcePath,
                $$"""
                import RetroSharp.Portable2D;

                void Main()
                {
                    Video.Init();
                    Scene.Load("{{mapPath.Replace("\\", "/", StringComparison.Ordinal)}}");
                    while (true)
                    {
                        Video.WaitVBlank();
                        Input.Poll();
                        if (Input.IsDown(Button.B))
                        {
                            BackgroundAnimation.SetEnabled(false);
                        }
                        else if (Input.IsDown(Button.A))
                        {
                            BackgroundAnimation.SetEnabled(true);
                        }
                    }
                }
                """);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = RetroSharp.Cli.CliRunner.Run(
                ["--target", "nes",
                    "--out", romPath, sourcePath],
                stdout,
                stderr);
            Assert.True(exitCode == 0, stdout + stderr.ToString());

            var cpu = new NesTestCpu(File.ReadAllBytes(romPath));
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            const ushort cell = 0x2144;
            var initial = cpu.PpuVram(cell);
            for (var attempt = 0; attempt < 20 && cpu.PpuVram(cell) == initial; attempt++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.NotEqual(initial, cpu.PpuVram(cell));
            cpu.Held.Add("b");
            cpu.RunFrames(cpu.PhysicalFrames + 2);
            var frozenFrame = cpu.PpuVram(cell);
            var writesBeforeFreeze = cpu.PpuWrites.Count;

            cpu.RunFrames(cpu.PhysicalFrames + 12);

            Assert.Equal(frozenFrame, cpu.PpuVram(cell));
            Assert.DoesNotContain(
                cpu.PpuWrites.Skip(writesBeforeFreeze),
                write => write.Register == 0x2007);

            cpu.Held.Remove("b");
            cpu.Held.Add("a");
            var writesBeforeResume = cpu.PpuWrites.Count;
            for (var attempt = 0;
                 attempt < 12 && !cpu.PpuWrites.Skip(writesBeforeResume).Any(write => write.Register == 0x2007);
                 attempt++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            var resumedWrites = cpu.PpuWrites.Skip(writesBeforeResume).ToArray();
            Assert.Contains(resumedWrites, write => write.Register == 0x2007);
            Assert.DoesNotContain(
                resumedWrites,
                cpu.IsUnsafe);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(romPath);
        }
    }

    [Fact]
    public void Native_tiled_animation_runs_without_a_camera_runtime()
    {
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var sourcePath = Path.Combine(Path.GetTempPath(), $"retrosharp-tiled-animation-{Guid.NewGuid():N}.rcs");
        var romPath = Path.ChangeExtension(sourcePath, ".nes");
        try
        {
            File.WriteAllText(
                sourcePath,
                $$"""
                import RetroSharp.Portable2D;

                void Main()
                {
                    Video.Init();
                    Scene.Load("{{mapPath.Replace("\\", "/", StringComparison.Ordinal)}}");
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                """);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = RetroSharp.Cli.CliRunner.Run(
                ["--target", "nes",
                    "--out", romPath, sourcePath],
                stdout,
                stderr);
            Assert.True(exitCode == 0, stdout + stderr.ToString());

            var cpu = new NesTestCpu(File.ReadAllBytes(romPath));
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            var writesBefore = cpu.PpuWrites.Count;
            cpu.RunFrames(cpu.PhysicalFrames + 40);
            var writes = cpu.PpuWrites.Skip(writesBefore).ToArray();
            Assert.Contains(writes, write => write.Register == 0x2007 && write.VramAddress == 0x2144);
            Assert.DoesNotContain(
                writes,
                cpu.IsUnsafe);
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(romPath);
        }
    }

    [Fact]
    public void Native_tiled_animation_preserves_enabled_for_six_subcell_frames()
    {
        const int mapWidth = 11;
        const int mapHeight = 15;
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            24,
            16,
            WideAnimationFrame(0),
            WideAnimationFrame(1));
        var mapPath = Path.Combine(baseDirectory, "level.tmj");
        var sourcePath = Path.Combine(baseDirectory, "animation.rcs");
        var romPath = Path.Combine(baseDirectory, "animation.nes");
        try
        {
            File.WriteAllText(
                Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "wide-animation",
                  "tilewidth": 24,
                  "tileheight": 16,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "tiles.png",
                  "imagewidth": 48,
                  "imageheight": 16,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            var background = Enumerable.Repeat(0, mapWidth * mapHeight).ToArray();
            background[5 * mapWidth + 2] = 1;
            File.WriteAllText(
                mapPath,
                $$"""
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "tilewidth": 24,
                  "tileheight": 16,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "background",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', background)}}]
                    },
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', Enumerable.Repeat(0, mapWidth * mapHeight))}}]
                    }
                  ]
                }
                """);
            File.WriteAllText(
                sourcePath,
                $$"""
                import RetroSharp.Portable2D;

                void Main()
                {
                    Video.Init();
                    Scene.Load("{{mapPath.Replace("\\", "/", StringComparison.Ordinal)}}");
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                """);

            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            var definition = Assert.Single(compiled.Animations.Definitions);
            Assert.All(definition.Frames, frame => Assert.Equal(6, frame.TileIds.Length));
            Assert.All(definition.Frames, frame => Assert.NotEqual(1, frame.TileIds[4]));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = RetroSharp.Cli.CliRunner.Run(
                ["--target", "nes",
                    "--out", romPath, sourcePath],
                stdout,
                stderr);
            Assert.True(exitCode == 0, stdout + stderr.ToString());

            var cpu = new NesTestCpu(File.ReadAllBytes(romPath));
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            var writesBefore = cpu.PpuWrites.Count;
            cpu.RunFrames(cpu.PhysicalFrames + 20);
            var changes = cpu.PpuWrites.Skip(writesBefore)
                .Where(write => write.Register == 0x2007 && write.VramAddress == 0x2146)
                .ToArray();
            Assert.True(changes.Length >= 2, "The six-cell animation stopped after writing its first frame.");
            Assert.DoesNotContain(changes, cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Native_tiled_animation_updates_visible_instances_and_keeps_streaming_safe()
    {
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
        var definition = Assert.Single(compiled.Animations.Definitions);

        Assert.Equal(new ushort[] { 6, 6, 6 }, definition.Frames.Select(frame => frame.DurationTicks));
        Assert.Equal(10, compiled.Animations.MaximumVisibleTileWrites);
        Assert.Equal(6, compiled.Animations.Runs.Count);
        Assert.InRange(definition.PaletteSlot, (byte)0, (byte)3);

        var romPath = Path.Combine(Path.GetTempPath(), $"retrosharp-tiled-animation-{Guid.NewGuid():N}.nes");
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = RetroSharp.Cli.CliRunner.Run(
                ["--target", "nes",
                    "--out", romPath, TestRepository.File("samples/tiled-animation/animation.rcs")],
                stdout,
                stderr);
            Assert.True(exitCode == 0, stdout + stderr.ToString());

            var cpu = new NesTestCpu(File.ReadAllBytes(romPath));
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            var writesBefore = cpu.PpuWrites.Count;
            cpu.RunFrames(cpu.PhysicalFrames + 40);
            var writes = cpu.PpuWrites.Skip(writesBefore).ToArray();
            Assert.Contains(writes, write => write.Register == 0x2007 && write.VramAddress == 0x2144);
            Assert.DoesNotContain(
                writes,
                cpu.IsUnsafe);
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    private static string[] WideAnimationFrame(int phase) =>
        Enumerable.Range(0, 16)
            .Select(y => new string(
                Enumerable.Range(0, 24)
                    .Select(x =>
                    {
                        var block = (y / 8) * 3 + x / 8;
                        var localX = x % 8;
                        var localY = y % 8;
                        var color = localX == block
                            ? 0
                            : localY == (block * 3) % 8
                                ? 1
                                : 2;
                        return (char)('1' + (color + phase) % 3);
                    })
                    .ToArray()))
            .ToArray();
}
