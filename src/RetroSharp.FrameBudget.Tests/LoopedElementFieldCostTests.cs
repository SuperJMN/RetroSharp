namespace RetroSharp.FrameBudget.Tests;

using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What walking an array of shots in a counted loop costs over naming each slot (#1374): a shot body
/// as frost-arena's, a word position moved by a signed byte speed and a subpixel carried by two
/// <c>while</c> loops in an inline method, touches many fields of the element an index selects at run
/// time, while the slots a constant names are fixed addresses. Both programs step the same four live
/// shots on every step, with the same results, and the test holds the extra work per shot of the loop
/// to a bound on each target.
/// </summary>
public sealed class LoopedElementFieldCostTests(ITestOutputHelper output)
{
    private const int Shots = 4;

    private const string Hero = "samples/sprite-draw/assets/sprites/hero.png";

    // The extra work per shot and step the loop may cost over the named slots, in each target's
    // cycles. Before #1374 the Master System and the Game Gear spent about 585 T-states more per
    // shot and the Game Boy about 588 cycles more; now about 258 and 156: computing the element's
    // address once per pass, the loop's own counting, and reads through HL where the named slots read
    // fixed addresses. The NES, whose code #1374 left as it was, spends about 99. A saving in both
    // programs can widen the difference: the low byte a comparison with 0 no longer needs (#186)
    // costs the named slots a load from a fixed address, and the loop only one from E.
    private static readonly Dictionary<string, int> MaxExtraPerShot = new()
    {
        ["gb"] = 230,
        ["nes"] = 130,
        ["sms"] = 260,
        ["gg"] = 260,
    };

    private static readonly InputScript Idle = InputScript.Parse(
        """{ "warmupSteps": 10, "measuredSteps": 60, "hold": [] }""",
        "idle script");

    public static TheoryData<string> Targets => new(FrameBudgetBuilds.Targets);

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_loop_over_the_shots_costs_little_more_per_shot_than_naming_each_slot(string target)
    {
        var looped = FrameBudgetBuilds.Program("shots_looped", Source(looped: true), target, Hero).Measure(Idle);
        var named = FrameBudgetBuilds.Program("shots_named", Source(looped: false), target, Hero).Measure(Idle);
        var extraPerShot = (looped.Summary.MeanCycles - named.Summary.MeanCycles) / Shots;
        output.WriteLine(
            $"{target}: looped {looped.Summary.MeanCycles:0.#}, named {named.Summary.MeanCycles:0.#}, " +
            $"extra per shot {extraPerShot:0.#} {looped.Unit}");

        Assert.Equal(Idle.MeasuredSteps, looped.Steps.Count);
        Assert.Equal(Idle.MeasuredSteps, named.Steps.Count);
        Assert.Equal(0, looped.Summary.Overruns);
        Assert.Equal(0, named.Summary.Overruns);
        // Both programs move the shots alike, so their pictures, which draw them, match step by step.
        Assert.Equal(named.Steps.Select(step => step.Picture), looped.Steps.Select(step => step.Picture));
        Assert.True(
            looped.Steps.Select(step => step.Picture).Distinct().Count() > 1,
            $"{target}: the shots never moved on the screen, so the test no longer steps live shots.");
        Assert.True(
            extraPerShot <= MaxExtraPerShot[target],
            $"{target}: the loop costs {extraPerShot:0.#} {looped.Unit} more per shot than the named slots, " +
            $"over the bound of {MaxExtraPerShot[target]}.");
    }

    private static string Source(bool looped)
    {
        var update = looped
            ? $$"""
                for (u8 shotIndex in 0..countof(shots))
                {
                    UpdateShot(ref shots[shotIndex]);
                }
                """
            : string.Join('\n', Enumerable.Range(0, Shots).Select(slot => $"UpdateShot(ref shots[{slot}]);"));
        var draws = string.Join('\n', Enumerable.Range(0, Shots).Select(slot => $"Sprite.Draw(Dot, shots[{slot}].x, shots[{slot}].y, 0);"));
        return $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Dot = Sprite.Asset("assets/sprites/hero.png", 16, 16);

            class Shot
            {
                i16 x;
                i16 y;
                i16 verticalSubpixel;
                i8 velocityX;
                i8 velocitySubpixelY;
                u8 age;
                bool active;

                inline void Step(i8 gravity)
                {
                    x += velocityX;
                    verticalSubpixel += velocitySubpixelY;
                    while (verticalSubpixel < 0)
                    {
                        y--;
                        verticalSubpixel += 16;
                    }
                    while (verticalSubpixel >= 16)
                    {
                        y++;
                        verticalSubpixel -= 16;
                    }
                    velocitySubpixelY += gravity;
                }
            }

            void UpdateShot(ref Shot shot)
            {
                if (shot.active)
                {
                    i16 previousBottom = shot.y + 8;
                    shot.Step(1);
                    shot.age++;
                    if (shot.velocitySubpixelY >= 0 && shot.y + 8 >= 150 && previousBottom <= 150)
                    {
                        shot.velocitySubpixelY = -40;
                    }

                    if (shot.age >= 90)
                    {
                        shot.age = 0;
                        shot.x = 20;
                    }
                }
            }

            class ShotsGame : IGame
            {
                Shot shots[{{Shots}}];

                void Start()
                {
                    for (u8 slot in 0..countof(shots))
                    {
                        shots[slot].active = true;
                        shots[slot].x = 20 + slot * 30;
                        shots[slot].y = 40 + slot * 8;
                        shots[slot].velocityX = 1;
                        shots[slot].velocitySubpixelY = (i8)(-20 - slot * 4);
                    }
                }

                void Draw()
                {
            {{draws}}
                }

                void Update()
                {
            {{update}}
                }
            }

            void Main() { ShotsGame game; Game.Run(ref game); }
            """;
    }
}
