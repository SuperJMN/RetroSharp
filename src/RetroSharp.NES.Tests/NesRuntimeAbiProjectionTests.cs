namespace RetroSharp.NES.Tests;

using System.Text.Json;
using Xunit;

public sealed class NesRuntimeAbiProjectionTests
{
    // The packed world's staging is Portable2D's block, which the projection shows as a range of its own and whose slots
    // it names, from the start of the page the block takes.
    [Fact]
    public void Projection_exposes_the_world_pack_staging_the_library_reserves()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(156, 0, 20);
                Camera.Apply();
            }
            """;
        var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        using var document = JsonDocument.Parse(SerializeProjection(result));
        var root = document.RootElement;
        Assert.Contains(
            root.GetProperty("ranges").EnumerateArray(),
            range => range.GetProperty("id").GetString() == "RetroSharp.Portable2D.world_pack_staging" && range.GetProperty("start").GetInt32() == 0x0400);
        var visualSlots = root.GetProperty("addresses")
            .EnumerateArray()
            .Where(address => address.GetProperty("name").GetString()!.StartsWith("WorldPack.VisualSlot", StringComparison.Ordinal))
            .Select(address => (
                address.GetProperty("name").GetString()!,
                address.GetProperty("address").GetInt32(),
                address.GetProperty("owner").GetString()!))
            .ToArray();

        Assert.Equal(
            Enumerable.Range(0, 2).Select(index => ($"WorldPack.VisualSlot{index}", 0x0400 + index * 64, "RetroSharp.Portable2D.world_pack_staging")),
            visualSlots);
    }

    private static string SerializeProjection(NesRomBuildResult result)
        => NesRuntimeAbiProjection.Serialize(result);
}
