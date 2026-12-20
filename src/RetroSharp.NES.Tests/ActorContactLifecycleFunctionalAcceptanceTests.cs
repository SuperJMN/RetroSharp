namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class ActorContactLifecycleFunctionalAcceptanceTests
{
    [Fact]
    public void Complete_cartridge_preserves_contact_state_and_frees_one_defeated_crawler_after_three_steps()
    {
        var sourcePath = TestRepository.File("samples/actor-contact-lifecycle/lifecycle.rcs");
        var sampleDirectory = TestRepository.Path("samples/actor-contact-lifecycle");
        var source = File.ReadAllText(sourcePath);
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null).VideoProgram;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sampleDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var asset = Portable2DNesSpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName.Single(pair => pair.Key.EndsWith("CrawlerArt", StringComparison.Ordinal)).Value;
        var walkingSignature = FrameSignature(asset, 0);
        var defeatedSignature = FrameSignature(asset, 1);
        Assert.NotEqual(walkingSignature, defeatedSignature);
        var cpu = new NesTestCpu(build.Rom);
        var piecesPerCrawler = asset.Frames[0].Pieces.Count;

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
            var shown = bands.Where(band => band[0][0] < 239).ToArray();
            Assert.All(shown, band => Assert.Equal((40 - 1, 40), ((int)band[0][0], (int)band[0][3])));
            return (
                Walking: shown.Count(band => BandSignature(band).SequenceEqual(walkingSignature)),
                Defeated: shown.Count(band => BandSignature(band).SequenceEqual(defeatedSignature)));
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
        Assert.Equal(1, cpu.ResetCount);
    }

    private static (int Tile, int Flip)[] FrameSignature(NesCompiledSpriteAsset asset, int frame) =>
        asset.Frames[frame].Pieces
            .Select(piece => (
                piece.TileOffset,
                (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipX) ? 0x40 : 0)
                | (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipY) ? 0x80 : 0)))
            .ToArray();

    private static (int Tile, int Flip)[] BandSignature(byte[][] band) =>
        band.Select(oam => ((int)oam[1], oam[2] & 0xC0)).ToArray();

    private static int Byte(
        NesTestCpu cpu,
        IReadOnlyDictionary<string, NesRuntimeUserVariable> variables,
        string name) => cpu.Ram(Assert.Contains(name, variables).Address);
}
