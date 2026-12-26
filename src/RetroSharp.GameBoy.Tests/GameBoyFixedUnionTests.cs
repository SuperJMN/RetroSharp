namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Compiler = RetroSharp.TestSupport.ExplicitPortable2DTestHost.GameBoy;

/// <summary>Fixed unions on the Game Boy: the cases every target shares, then a capture that writes the tilemap.</summary>
public sealed class GameBoyFixedUnionTests : FixedUnionTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void The_build_accounts_for_index_storage_across_nested_switches()
    {
        var report = Compiler.CompileSourceWithReport(EvaluationAndInlineSource).Report;
        var captures = report.CompilerStorage.Where(slot => slot.Construct == "captured value").ToArray();

        Assert.NotEmpty(captures);
        Assert.All(captures, slot => Assert.Equal(1, slot.Bytes));
        Assert.True(captures.Select(slot => slot.Address).Distinct().Count() >= 2);
    }

    [Fact]
    public void Runtime_tilemap_set_preserves_active_transient_union_capture_offsets()
    {
        var build = Compiler.CompileSourceWithReport(TilemapCaptureSource, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunFrames(3);

        Assert.Equal(5, cpu.Vram(0x9843));
        Assert.Equal(GameBoyRuntimeMemoryLayout.InitialStackPointer, cpu.StackPointer);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    private const string TilemapCaptureSource = """
        import RetroSharp.Portable2D;
        struct TileCommand { u8 x; u8 y; u8 tile; }
        struct Noop { u8 value; }
        union Command(TileCommand, Noop);
        void Main()
        {
            Video.Init();
            TileCommand command = { x: 3, y: 2, tile: 5 };
            Command commands[1] = [command];
            u8 index = 0;
            while (true)
            {
                Video.WaitVBlank();
                switch (commands[index])
                {
                    case TileCommand selected { Tilemap.Set(selected.x, selected.y, selected.tile); }
                    case Noop other { other.value += 0; }
                }
            }
        }
        """;
}
