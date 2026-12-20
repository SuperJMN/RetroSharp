namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;

public sealed class ActorContactLifecycleFunctionalAcceptanceTests
{
    [Fact]
    public void Complete_cartridge_preserves_contact_state_and_frees_one_defeated_crawler_after_three_steps()
    {
        var sourcePath = TestRepository.File("samples/actor-contact-lifecycle/lifecycle.rcs");
        var sampleDirectory = TestRepository.Path("samples/actor-contact-lifecycle");
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            File.ReadAllText(sourcePath),
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var asset = Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName.Single(pair => pair.Key.EndsWith("CrawlerArt", StringComparison.Ordinal)).Value;
        var expectedDefeatedTile = asset.FirstTile + asset.TilesPerFrame + asset.Pieces[0].TileOffset;
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        var initialResetCount = cpu.ResetCount;
        var walkingTile = asset.FirstTile + asset.Pieces[0].TileOffset;
        var piecesPerCrawler = asset.Pieces.Count;

        cpu.RunFrames(60);

        Assert.Equal(1, Byte(cpu, variables, "noContactReturnedFalse"));
        Assert.Equal(1, Byte(cpu, variables, "unauthorizedDefeatSkipped"));
        Assert.Equal(1, Byte(cpu, variables, "staleContactReturnedFalse"));
        Assert.Equal(1, Byte(cpu, variables, "defeatSuccessCount"));
        Assert.Equal(1, Byte(cpu, variables, "firstIndexDefeated"));
        Assert.Equal(1, Byte(cpu, variables, "consumedContactReturnedFalse"));
        Assert.Equal(1, Byte(cpu, variables, "behaviorStatePreserved"));
        Assert.Equal(3, Byte(cpu, variables, "defeatedPresentationCount"));
        Assert.Equal(3, Byte(cpu, variables, "lifetimeActiveCount"));
        Assert.Equal(1, Byte(cpu, variables, "releaseObserved"));
        Assert.Equal(0, Byte(cpu, variables, "unexpectedSuccessCount"));

        // What each published sprite table shows of the two crawlers at (40, 40): how many walk and how
        // many show the defeated frame. The pool's two bands come first, one crawler each, and its Draw
        // rotates which slot each band shows, so a band is read by the frame its tiles show.
        var publications = cpu.OamDmaTransfers.Select(transfer =>
        {
            var bands = transfer.SourceSnapshot.Chunk(4).Chunk(piecesPerCrawler).Take(2).ToArray();
            var shown = bands.Where(band => band[0][0] is > 0 and < 160).ToArray();
            Assert.All(shown, band => Assert.Equal((40 + 16, 40 + 8), ((int)band[0][0], (int)band[0][1])));
            return (Walking: shown.Count(band => band[0][2] == walkingTile), Defeated: shown.Count(band => band[0][2] == expectedDefeatedTile));
        }).ToList();

        // Both walk until the stomp; then the defeated one shows its defeated frame for its three steps
        // while the other keeps walking; then its freed slot shows nothing and only the other is left.
        var firstDefeated = publications.FindIndex(shown => shown.Defeated != 0);
        Assert.True(firstDefeated > 0, "The defeated frame must be published.");
        Assert.All(publications.Take(firstDefeated), shown => Assert.True(shown == (0, 0) || shown == (2, 0), $"before the stomp a table showed {shown}"));
        Assert.Contains((2, 0), publications.Take(firstDefeated));
        Assert.Equal(new[] { (1, 1), (1, 1), (1, 1) }, publications.Skip(firstDefeated).Take(3));
        Assert.True(publications.Count > firstDefeated + 3, "No table was published after the defeated crawler left.");
        Assert.All(publications.Skip(firstDefeated + 3), shown => Assert.Equal((1, 0), shown));
        Assert.Equal(initialResetCount, cpu.ResetCount);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    private static int Byte(
        GameBoyTestCpu cpu,
        IReadOnlyDictionary<string, GameBoyRuntimeUserVariable> variables,
        string name) => cpu.Wram(Assert.Contains(name, variables).Address);
}
