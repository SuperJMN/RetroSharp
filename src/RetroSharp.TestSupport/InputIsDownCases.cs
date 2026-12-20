namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// <c>Input.IsDown</c> on one target, the same on every target (#1395): it reads the snapshot the last
/// <c>Input.Poll</c> took in a branch, a store, a word and a helper's result, keeps its argument
/// diagnostics, and folds constant button forms; what each button answers is
/// <see cref="ButtonStateScenario"/>'s. The Game Boy and NES projects run these through their
/// <see cref="ITargetUnderTest"/>; what a query costs and which hardware registers a poll touches stay
/// in each project, over the shared <see cref="QueryCostProgram"/> and <see cref="FrameBudgetProgram"/>.
/// </summary>
internal static class InputIsDownCases
{
    public const string ExpressionContextsProgram = """
        import RetroSharp.Portable2D;

        bool QueryA()
        {
            return Input.IsDown(Button.A);
        }

        void Main()
        {
            Video.Init();

            u8 branchTrue = 0;
            u8 notTrue = 0;
            bool boolVal = false;
            i16 wordVal = 0;
            u8 ternVal = 0;
            u8 helperVal = 0;
            u8 step = 0;

            while (true)
            {
                Video.WaitVBlank();
                Input.Poll();

                if (Input.IsDown(Button.A))
                {
                    branchTrue = 1;
                }
                else
                {
                    branchTrue = 0;
                }

                if (!Input.IsDown(Button.A))
                {
                    notTrue = 1;
                }
                else
                {
                    notTrue = 0;
                }

                boolVal = Input.IsDown(Button.A);
                wordVal = 257;
                wordVal = Input.IsDown(Button.A);
                ternVal = Input.IsDown(Button.A) ? 10 : 20;
                helperVal = QueryA() ? 1 : 0;
                step += 1;
            }
        }
        """;

    /// <summary>
    /// Polls once, then marks <c>queryStart</c>, stores four queries (the last into a word that held
    /// 257) and marks <c>completed</c>: the span a project bounds and checks for hardware access.
    /// </summary>
    public const string QueryCostProgram = """
        import RetroSharp.Portable2D;
        void Main()
        {
            Video.Init();
            Input.Poll();

            u8 q1 = 0;
            u8 q2 = 0;
            u8 q3 = 0;
            i16 word = 257;
            u8 queryStart = 1;

            q1 = Input.IsDown(Button.A);
            q2 = Input.IsDown(Button.B);
            q3 = Input.IsDown(Button.Start);
            word = Input.IsDown(Button.Down);

            u8 completed = 1;
        }
        """;

    /// <summary>A query between two sprite draws before one frame wait: one frame budget, three operations.</summary>
    public const string FrameBudgetProgram = """
        import RetroSharp.Portable2D;
        SpriteAsset Marker = Sprite.Asset("assets/sprites/marker.png");
        void Main()
        {
            Video.Init();
            Sprite.Draw(Marker, 0, 0, 0);
            u8 down = Input.IsDown(Button.A);
            Sprite.Draw(Marker, 0, 0, 0);
            Video.WaitVBlank();
        }
        """;

    /// <summary>The directory that holds the sprite <see cref="FrameBudgetProgram"/> draws.</summary>
    public static string FrameBudgetAssetDirectory =>
        Path.Combine(TestRepository.Root(), "samples", "cross-target-camera");

    /// <summary>One hardware sprite per draw, the cost the frame-budget walk adds for each.</summary>
    public static Sdk2DFrameBudget FrameBudgetOfDraw(SpriteDraw draw) => new(hardwareSprites: 1);

    // A wrong argument, the message it reports and, when the call's own rules reject it, the diagnostic code; {target} stands for the target's name.
    public static TheoryData<string, string, string?> ArgumentDiagnostics => new()
    {
        { "Camera.AabbOverlaps(0, 0, 8, 8, 8)", "camera_aabb_tiles argument 5 must be between 0 and 7.", DiagnosticCodes.SdkArgumentOutOfRange },
        { "Camera.AabbHitTop(0, 0, 8, 8, 8)", "camera_aabb_hit_top argument 5 must be between 0 and 7.", DiagnosticCodes.SdkArgumentOutOfRange },
        { "Input.IsDown()", "Expected argument 1 for 'Input.IsDown' because parameter 'button' has no default value.", DiagnosticCodes.CallArgumentMismatch },
        { "Input.IsDown(Button.A, Button.B)", "Expected at most 1 argument(s) for 'Input.IsDown', but got 2.", DiagnosticCodes.CallArgumentMismatch },
        { "Input.IsDown(x: Button.A)", "Call 'Input.IsDown' has no parameter named 'x'.", DiagnosticCodes.CallArgumentMismatch },
        { "Input.IsDown(button: Button.A, button: Button.B)", "Call 'Input.IsDown' supplies parameter 'button' more than once.", DiagnosticCodes.CallArgumentMismatch },
        { "Input.IsDown(button: Button.A, Button.B)", "Call 'Input.IsDown' cannot use positional arguments after named arguments.", DiagnosticCodes.CallArgumentMismatch },
    };

    public static TheoryData<string> FoldedConstantForms => new()
    {
        "Input.IsDown(Button.A)",
        "Input.IsDown(0)",
    };

    /// <summary>
    /// validation/fixtures/portable2d-input-poll-v1 samples A once per poll through five causal states:
    /// up, newly down, held, released, and down with every other button. Each poll writes the previous
    /// snapshot once; no query writes it. Returns the run, stopped
    /// after the fifth poll.
    /// </summary>
    public static ProgramRun IsDownMatchesBaselineAcrossCausalStates(ITargetUnderTest target)
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-input-poll-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories([TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var run = target.Run(source, fixture, registry);

        PollAndObserve(1, down: 0);
        var snapshots = run.Writes(RuntimeByte.InputPrevious);
        run.Held.Add("a");
        PollAndObserve(2, down: 1);
        PollAndObserve(3, down: 1);
        run.Held.Clear();
        PollAndObserve(4, down: 0);
        run.Held.UnionWith(ButtonStateScenario.Buttons);
        PollAndObserve(5, down: 1);

        Assert.InRange(run.Rom.Length, 1, target.SmallRomBytes);
        Assert.Equal(snapshots + 4, run.Writes(RuntimeByte.InputPrevious));
        Assert.Equal(0, run.Resets);
        return run;

        void PollAndObserve(int count, int down)
        {
            run.RunUntil("pollCount", count);
            Assert.Equal(down, run.Byte("sampledDown"));
        }
    }

    /// <summary>A query decides a branch and its negation, and stores as a bool, a word with its high byte cleared, a choice and a helper's result.</summary>
    public static void IsDownWorksInBranchStoredAndReturnedContexts(ITargetUnderTest target)
    {
        var run = target.Run(ExpressionContextsProgram);

        run.RunUntil("step", 1);
        Assert.Equal(0, run.Byte("branchTrue"));
        Assert.Equal(1, run.Byte("notTrue"));
        Assert.Equal(0, run.Byte("boolVal"));
        Assert.Equal(0, run.Word("wordVal"));
        Assert.Equal(20, run.Byte("ternVal"));
        Assert.Equal(0, run.Byte("helperVal"));

        run.Held.Add("a");
        run.RunUntil("step", 2);
        Assert.Equal(1, run.Byte("branchTrue"));
        Assert.Equal(0, run.Byte("notTrue"));
        Assert.Equal(1, run.Byte("boolVal"));
        Assert.Equal(1, run.Word("wordVal"));
        Assert.Equal(10, run.Byte("ternVal"));
        Assert.Equal(1, run.Byte("helperVal"));
    }

    public static void AssertArgumentDiagnostic(ITargetUnderTest target, string query, string diagnostic, string? code, Action<string> output)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Button b = Button.A;
                if ({{query}}) {}
            }
            """;

        var exception = code is null
            ? Assert.ThrowsAny<InvalidOperationException>(() => target.Compile(source))
            : DiagnosticAssert.ThrowsCode(() => target.Compile(source), code);
        output(exception.Message);
        Assert.Equal(diagnostic.Replace("{target}", target.Name, StringComparison.Ordinal), exception.Message);
    }

    /// <summary>A constant button form reads A held.</summary>
    public static void FoldedConstantFormReadsA(ITargetUnderTest target, string query)
    {
        var run = target.Run($$"""
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Input.Poll();
                u8 result = {{query}};
                u8 completed = 1;
            }
            """);
        run.Held.Add("a");
        run.RunUntil("completed", 1);
        Assert.Equal(1, run.Byte("result"));
    }
}
