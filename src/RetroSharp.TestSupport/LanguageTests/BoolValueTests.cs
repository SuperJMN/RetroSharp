namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// Boolean values are exactly 0 or 1 like C#, reads that cannot be trusted still negate to 0 or 1,
/// and values not known to be bool do not reach a bool, on every target. Each target project
/// derives a sealed class that names its <see cref="ITargetUnderTest"/> and keeps the cost budgets
/// of its own CPU.
/// </summary>
public abstract class BoolValueTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void RunnerAnimationSwitch() => CheckRunnerAnimationSwitch(Target);

    internal static void CheckRunnerAnimationSwitch(ITargetUnderTest target)
    {
        var run = target.RunToDone(target.Build("""
            import RetroSharp.Portable2D;
            SpriteAsset PlayerArt = Sprite.Asset("player.aseprite");
            AnimationClip PlayerRun = Animation.Clip(PlayerArt, "run");
            struct Player {
                bool grounded;
                u8 animTick;
                SpriteFrame displayFrame;
                inline void SelectDisplayFrame(bool moving) {
                    bool run = grounded switch { true => moving, _ => false };
                    displayFrame = grounded switch {
                        false => 4,
                        _ => run switch { false => 0, _ => Animation.Frame(PlayerRun, animTick) }
                    };
                }
            }
            void Main() {
                bool flag = true;
                u8 v = 2;
                bool x = v switch { 0 => flag, _ => false };
                Player player;
                player.animTick = 48;
                player.grounded = false;
                player.SelectDisplayFrame(false);
                u8 falling = (u8)player.displayFrame;
                player.SelectDisplayFrame(true);
                u8 jumping = (u8)player.displayFrame;
                player.grounded = true;
                player.SelectDisplayFrame(false);
                u8 idle = (u8)player.displayFrame;
                player.SelectDisplayFrame(true);
                u8 running = (u8)player.displayFrame;
                u8 done = 1;
                while (true) { }
            }
            """, TestAseprite.OfTicks(48, 48, 48, 48).Tag("run", 1, 3).WriteAlone("player.aseprite")));

        run.AssertValues("x=0 falling=4 jumping=4 idle=0 running=2");
    }

    [Theory]
    [InlineData("v switch { 0 => flag, _ => 1 }")]
    [InlineData("v switch { 0 => v, _ => false }")]
    public void RunnerAnimationSwitch_rejects_mixed_values(string selection)
    {
        var source = $"void Main() {{ bool flag = true; u8 v = 2; u8 frame = {selection}; while (true) {{ }} }}";
        DiagnosticAssert.ThrowsAt(() => Target.Compile(source), DiagnosticCodes.InvalidSwitchExpression, selection);
    }

    public static TheoryData<string> Groups => new(BoolValueProgram.Groups);

    [Theory]
    [MemberData(nameof(Groups))]
    public void Boolean_values_are_exactly_0_or_1_like_csharp(string group)
    {
        var source = $$"""
            {{BoolValueProgram.Declarations}}

            void Main() {
                {{BoolValueProgram.Locals}}
                {{BoolValueProgram.Checks(group)}}
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).AssertChecksPassed();
    }

    public static TheoryData<string> ZeroResultSources => BoolValueProgram.ZeroResultSources;

    [Theory]
    [MemberData(nameof(ZeroResultSources))]
    public void Bool_reads_that_cannot_be_trusted_still_negate_to_0_or_1(string source)
    {
        var run = Target.RunToDone(source);

        Assert.Equal(0, run.Byte("r"));
    }

    public static TheoryData<string> RejectedSources => BoolValueProgram.RejectedSources;

    [Theory]
    [MemberData(nameof(RejectedSources))]
    public void Values_not_known_to_be_bool_do_not_reach_a_bool(string source)
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Build(source), DiagnosticCodes.BoolConversion);

        Assert.Contains("bool", exception.Message, StringComparison.Ordinal);
    }
}
