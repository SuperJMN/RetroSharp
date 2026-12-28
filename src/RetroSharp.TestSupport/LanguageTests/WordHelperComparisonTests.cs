namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A word-returning expression helper compares as a word, including against constants that do not
/// fit a byte and values whose low byte alone would give the opposite answer, on every target. Each
/// target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class WordHelperComparisonTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Word_helper_results_compare_with_both_bytes()
    {
        var run = Target.Run("""
            const i16 Far = 2304;
            struct Point
            {
                i16 x;
                inline pure i16 X() => x;
            }
            void Main()
            {
                Point near;
                Point beyond;
                near.x = 300;
                beyond.x = 2310;
                u8 nearIsFar = 0;
                u8 beyondIsFar = 0;
                u8 nearAboveLowByte = 0;
                if (near.X() > Far) { nearIsFar = 1; }
                if (beyond.X() > Far) { beyondIsFar = 1; }
                if (near.X() - 100 > 100) { nearAboveLowByte = 1; }
                u8 done = 1;
                while (true) { }
            }
            """);

        run.RunUntil("done", 1);

        run.AssertValues("nearIsFar=0 beyondIsFar=1 nearAboveLowByte=1");
    }
}
