namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class NesSdkProgramTests
{
    [Fact]
    public void Runtime_work_counts_each_call_while_the_body_is_collected_once()
    {
        var program = TickProgram();

        var collected = program.EachOnce();
        var runtimeWork = program.InCallOrder();

        Assert.Equal(["hero", "enemy"], collected.Select(draw => draw.SpriteId));
        Assert.Equal(["hero", "enemy", "enemy"], runtimeWork.Select(draw => draw.SpriteId));
    }

    private static Sdk2DProgram TickProgram() =>
        new(
            [
                new SpriteStreamItem.Op(new SpriteDraw("hero", 0, 0, 0, 0, SpriteTransform.None)),
                new SpriteStreamItem.CallSubroutine("tick"),
                new SpriteStreamItem.CallSubroutine("tick"),
            ],
            new Dictionary<string, IReadOnlyList<SpriteStreamItem>>(StringComparer.Ordinal)
            {
                ["tick"] = [new SpriteStreamItem.Op(new SpriteDraw("enemy", 0, 0, 0, 0, SpriteTransform.None))],
            });
}
