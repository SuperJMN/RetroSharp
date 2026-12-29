namespace RetroSharp.FrameBudget.Tests;

using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What the frame budget tool reports for a program whose step is light unless Right is held, when
/// it burns several frames of CPU: the steps it measures, which overran, where they entered the frame
/// wait, where the cycles went, and whether the input mattered. Every target runs the same program
/// and script.
/// </summary>
[LongRunning]
public sealed class FrameBudgetMeasurementTests
{
    private const int HeavyFrom = 20;
    private const int HeavyTo = 29;

    private const string Hero = "samples/sprite-draw/assets/sprites/hero.png";

    // A light step runs one round of 250 additions; a step with Right held runs 40, several frames
    // of work on every target, and moves the sprite the player sees.
    private const string BurnSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

        struct BurnGame : IGame
        {
            u8 total;
            i16 x;
            void Start() { x = 40; }
            void Draw() { Sprite.Draw(Hero, x, 80, 0); }
            void Update()
            {
                u8 rounds = 1;
                if (Input.IsDown(Button.Right))
                {
                    rounds = 40;
                    x = x + 1;
                }

                for (u8 round = 0; round < rounds; round++)
                {
                    for (u8 i = 0; i < 250; i++) { total = total + i; }
                }
            }
        }

        void Main() { BurnGame game; Game.Run(ref game); }
        """;

    // The same picture and work, whatever the pad holds (the runtime still reads the pad).
    private const string DeafSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

        struct DeafGame : IGame
        {
            u8 total;
            void Start() { }
            void Draw() { Sprite.Draw(Hero, 40, 80, 0); }
            void Update()
            {
                for (u8 i = 0; i < 250; i++) { total = total + i; }
            }
        }

        void Main() { DeafGame game; Game.Run(ref game); }
        """;

    // Ten warm-up steps, then 30 measured ones; Right on steps 20 to 29, the measured steps 10 to 19,
    // and on warm-up steps 5 and 6, so that the sprite the player sees has moved before the measurement.
    private static readonly InputScript Script = InputScript.Parse(
        $$"""
        { "warmupSteps": 10, "measuredSteps": 30, "hold": [
            { "buttons": ["right"], "from": 5, "to": 6 },
            { "buttons": ["right"], "from": {{HeavyFrom}}, "to": {{HeavyTo}} } ] }
        """,
        "test script");

    // The same steps with Right only on the measured steps 10 to 19: the first ten measured steps look
    // as with an idle pad.
    private static readonly InputScript LateScript = Script with { Holds = [Script.Holds[1]] };

    public static TheoryData<string> Targets => new(FrameBudgetBuilds.Targets);

    [Theory]
    [MemberData(nameof(Targets))]
    public void Steps_that_overrun_the_frame_are_counted_and_light_ones_keep_their_margin(string target)
    {
        var report = Burn(target).Measure(Script);

        Assert.Equal(Script.MeasuredSteps, report.Steps.Count);
        // A frame wait ends as a new frame starts, so two steps never start in the same frame.
        var shortest = report.Steps.Zip(report.Steps.Skip(1), (step, next) => next.Start - step.Start).Min();
        Assert.True(
            shortest >= report.FrameCycles - (2 * report.LineCycles),
            $"{target}: two steps started {shortest} {report.Unit} apart, within one frame of {report.FrameCycles}.");
        var heavy = Measured(report, held: true);
        var light = Measured(report, held: false);
        Assert.True(
            heavy.Min(step => step.Cycles) > report.FrameCycles && light.Max(step => step.Cycles) < report.FrameCycles,
            $"{target}: steps with Right held must overrun the frame and the others fit, or the test no longer " +
            $"exercises an overrun: held {heavy.Min(step => step.Cycles)}..{heavy.Max(step => step.Cycles)}, " +
            $"others {light.Min(step => step.Cycles)}..{light.Max(step => step.Cycles)}, frame {report.FrameCycles}.");
        Assert.Equal(heavy.Count, report.Summary.Overruns);
        Assert.Equal(heavy.Max(step => step.Cycles), report.Summary.MaxCycles);
        Assert.True(report.Summary.MinMarginCycles < 0, $"{target}: the heaviest step's margin is {report.Summary.MinMarginCycles}.");
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_light_step_enters_its_frame_wait_as_many_lines_after_the_vertical_blank_as_its_work_takes(string target)
    {
        var report = Burn(target).Measure(Script);
        var linesPerFrame = (int)Math.Round(report.FrameCycles / report.LineCycles);

        foreach (var step in Measured(report, held: false))
        {
            // The work starts as the vertical blank begins; the wait's own latency costs a line or two.
            var expected = (report.VblankLine + (int)(step.Cycles / report.LineCycles)) % linesPerFrame;
            var distance = Math.Abs(step.EntryScanline - expected);
            distance = Math.Min(distance, linesPerFrame - distance);
            Assert.True(
                distance <= 4,
                $"{target}: a step of {step.Cycles} {report.Unit} entered its frame wait on scanline {step.EntryScanline}, " +
                $"not near {expected} ({report.VblankLine} plus {step.Cycles / report.LineCycles:0.#} lines).");
        }
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_profile_adds_up_to_the_measured_work_and_names_the_code(string target)
    {
        // Every measured step but the last is profiled.
        var profiledSteps = Script.MeasuredSteps - 1;
        var report = Burn(target).Measure(Script, profiledSteps);

        Assert.True(report.CodeOwners, $"{target}: the build report has no code owners to profile with.");
        var profile = Assert.IsType<FrameBudgetProfile>(report.Profile);
        Assert.Equal(profiledSteps, profile.Steps);
        var profiled = report.Steps.Take(profiledSteps).ToList();
        Assert.Equal(profiled.Sum(step => step.Cycles), profile.Labels.Sum(label => label.Cycles));
        Assert.Equal(profile.TotalCycles, profile.Labels.Sum(label => label.Cycles));
        // Each step's owners are its own work alone, so the heaviest step's can be read apart from the mean's.
        Assert.All(profiled, step => Assert.Equal(step.Cycles, Assert.IsAssignableFrom<IReadOnlyList<LabelCycles>>(step.Owners).Sum(owner => owner.Cycles)));
        Assert.Null(report.Steps[^1].Owners);
        var unnamed = profile.Labels.Where(label => label.Label == CodeOwners.Unnamed).Sum(label => label.Cycles);
        Assert.True(
            unnamed * 100 <= profile.TotalCycles,
            $"{target}: {unnamed} of {profile.TotalCycles} cycles ran where no owner covers the code.");
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_script_whose_input_changes_nothing_the_player_sees_is_reported(string target)
    {
        var played = Burn(target).Measure(Script, checkInput: true);
        Assert.Equal(0, played.InputEffectFrom);
        Assert.True(played.InputEffect);
        var deaf = FrameBudgetBuilds.Program("deaf", DeafSource, target, Hero).Measure(Script, checkInput: true);
        Assert.False(deaf.InputEffect);
        Assert.Equal(Script.MeasuredSteps, deaf.InputEffectFrom);
    }

    /// <summary>
    /// Each measured step carries a hash of the picture the player saw as it ended, so that two builds
    /// can be compared step by step: the same build and script show the same pictures again, a sprite
    /// that stands still shows one picture, and every move of it shows another.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void Each_step_reports_the_picture_the_player_saw(string target)
    {
        var report = Burn(target).Measure(Script);
        var pictures = report.Steps.Select(step => step.Picture).ToList();

        Assert.Equal(pictures, Burn(target).Measure(Script).Steps.Select(step => step.Picture));
        // The measured steps before Right is held again: the sprite has stood still since warm-up step 6.
        Assert.Single(pictures.Take(HeavyFrom - Script.WarmupSteps).Distinct());
        // Right moves the sprite a pixel on each of its ten steps: eleven positions in all.
        Assert.Equal(HeavyTo - HeavyFrom + 2, pictures.Distinct().Count());

        // #4635: the warm-up steps carry their pictures too, so two plays can be told apart before the measurement:
        // the sprite stands still where the measurement finds it by the last warm-up step, and stood elsewhere before
        // its warm-up move.
        Assert.Equal(Script.WarmupSteps, report.WarmupPictures.Count);
        Assert.Equal(pictures[0], report.WarmupPictures[^1]);
        Assert.NotEqual(pictures[0], report.WarmupPictures[0]);
    }

    // Two characters, the second shown from the measured step 5 on, once the script holds A.
    private static string TwoCharacters(string first, string second) => $$"""
        import RetroSharp.Portable2D;

        {{first}}
        {{second}}

        struct TwoGame : IGame
        {
            i16 y;
            void Start() { y = 40; }
            void Draw()
            {
                Sprite.Draw(Hero, 40, 80, 0);
                if (y > 40) { Sprite.Draw(Foe, 80, 80, 0); }
            }
            void Update() { if (Input.IsDown(Button.A)) { y = 41; } }
        }

        void Main() { TwoGame game; Game.Run(ref game); }
        """;

    private const string HeroAsset = """SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);""";
    private const string FoeAsset = """SpriteAsset Foe = Sprite.Asset("assets/sprites/foe.png", 16, 16);""";

    private static readonly InputScript TwoCharactersScript = InputScript.Parse(
        """{ "warmupSteps": 10, "measuredSteps": 15, "hold": [{ "buttons": ["a"], "from": 15, "to": 15 }] }""", "two characters script");

    // #358: where the compiler puts a tile is not what the player sees: declared the other way round, the two characters'
    // tiles change places and the pictures stay. A character drawn one pixel otherwise is reported from the step that
    // first shows it.
    [Theory]
    [MemberData(nameof(Targets))]
    public void Builds_are_compared_by_the_pixels_they_show_and_not_by_where_their_tiles_lie(string target)
    {
        var build = TwoCharactersBuild("two_characters", HeroAsset, FoeAsset, target);
        var moved = TwoCharactersBuild("two_characters_moved", FoeAsset, HeroAsset, target);
        var redrawn = TwoCharactersBuild("two_characters_redrawn", HeroAsset, FoeAsset, target, drawnOtherwise: true);
        Assert.False(build.Rom.SequenceEqual(moved.Rom), $"{target}: the order of the declarations no longer moves the tiles.");
        var report = build.Measure(TwoCharactersScript);
        ulong[] pictures = [.. report.WarmupPictures, .. report.Steps.Select(step => step.Picture)];
        var foeShown = Array.LastIndexOf(pictures, pictures[TwoCharactersScript.WarmupSteps]) + 1;
        Assert.True(foeShown > 15 && foeShown < pictures.Length, $"{target}: the foe shows from step {foeShown}, not after the script's A.");

        int? FirstDifference(FrameBudgetBuilds.Build other) => new FrameBudgetComparison(
            "two characters",
            target,
            "",
            new MeasuredSide(GameSource.WorkingTree, null, other.Measure(TwoCharactersScript)),
            new MeasuredSide(GameSource.WorkingTree, null, report),
            null).FirstDifference;

        Assert.Null(FirstDifference(moved));
        Assert.Equal(foeShown, FirstDifference(redrawn));
    }

    private static FrameBudgetBuilds.Build TwoCharactersBuild(string name, string first, string second, string target, bool drawnOtherwise = false) =>
        FrameBudgetBuilds.Program(name, TwoCharacters(first, second), target, [], directory =>
        {
            var sprites = Directory.CreateDirectory(Path.Combine(directory, "assets", "sprites")).FullName;
            TestPng.Write(Path.Combine(sprites, "hero.png"), 16, 16, (x, y) => Tone((x + y) % 3));
            TestPng.Write(Path.Combine(sprites, "foe.png"), 16, 16, (x, y) => Tone(drawnOtherwise && (x, y) == (9, 3) ? 0 : 1 + (x * y % 2)));
        });

    // Black and two grays, which every target tells apart.
    private static (byte R, byte G, byte B)? Tone(int index) => ((byte)(index * 0x55), (byte)(index * 0x55), (byte)(index * 0x55));

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_script_that_reaches_the_input_only_during_the_measurement_is_reported(string target)
    {
        var report = Burn(target).Measure(LateScript, checkInput: true);

        // The picture shows a step's draw a step or two after it, once the frame publishes it.
        Assert.False(report.InputEffect);
        Assert.InRange(report.InputEffectFrom!.Value, HeavyFrom - LateScript.WarmupSteps, HeavyFrom - LateScript.WarmupSteps + 3);
    }

    private static FrameBudgetBuilds.Build Burn(string target) => FrameBudgetBuilds.Program("burn", BurnSource, target, Hero);

    private static List<StepWork> Measured(FrameBudgetReport report, bool held) =>
        report.Steps
            .Where((_, index) => (index + Script.WarmupSteps is >= HeavyFrom and <= HeavyTo) == held)
            .ToList();
}
