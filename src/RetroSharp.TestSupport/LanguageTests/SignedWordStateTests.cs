namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Signed word state edited through fields, references and receiver methods keeps negative values
/// through arithmetic and comparisons on every target. Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class SignedWordStateTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Editable_word_state_preserves_negative_arithmetic_and_comparisons()
    {
        const string source = """
            struct Rules { i16 acceleration; i16 speed; }
            struct State {
                i16 velocity;
                inline void Step(Rules rules) {
                    velocity -= rules.acceleration;
                    if (velocity < 0 - rules.speed) { velocity = 0 - rules.speed; }
                }
            }
            inline void Edit(ref State state, i16 change) { state.velocity += change; }
            void Main()
            {
                Video.Init();
                State state;
                i16 speed = 12;
                state.velocity = 0 - speed;
                i16 smallNegative = state.velocity;
                state.velocity = -300;
                Edit(ref state, -257);
                i16 wideNegative = state.velocity;
                i16 copied = wideNegative;
                i16 difference = copied - 300;
                i16 sum = copied + 600;
                bool negative = wideNegative < 0;
                bool ordered = difference < wideNegative;
                bool positive = sum > 0;
                state.velocity = 300;
                Edit(ref state, -600);
                i16 edited = state.velocity;
                Rules rules;
                rules.acceleration = 2;
                rules.speed = 12;
                state.velocity = 0;
                i16 count = 0;
                while (count < 20) { state.Step(rules); count += 1; }
                i16 capped = state.velocity;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var run = Target.RunToDone(source);

        run.AssertValues("smallNegative=-12 wideNegative=-557 copied=-557 difference=-857 sum=43 edited=-300 capped=-12 negative=1 ordered=1 positive=1");
        Assert.Equal(0, run.Resets);
    }
}
