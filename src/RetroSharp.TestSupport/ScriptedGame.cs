namespace RetroSharp.TestSupport;

/// <summary>
/// A test program that plays a script under <c>Game.Run</c>, where an own loop would run it straight through with
/// <c>Video.WaitVBlank()</c> between its statements. <c>Start</c> runs the start, and each frame's <c>Update</c> runs the
/// current step: a step that returns runs again at the next frame, as a loop's body would; one that does not hands the
/// next frame to the next step. A step that requests a scene with <c>Scene.Activate</c> as its last statement resumes
/// once the scene has committed and the camera has settled, since <c>Update</c> does not run in between. The game is
/// <c>game</c>, so its fields are read as <c>game.name</c>.
/// </summary>
internal static class ScriptedGame
{
    /// <summary>A script that ends after its last step.</summary>
    public static string Source(string declarations, string fields, string start, params string[] steps) =>
        Build(declarations, fields, start, steps, string.Empty);

    /// <summary>A script that runs its first step again after its last.</summary>
    public static string Cycle(string declarations, string fields, string start, params string[] steps) =>
        Build(declarations, fields, start, steps, $"if (step == {steps.Length}) {{ step = 0; }}");

    /// <summary>
    /// A step that waits: the step after it runs <paramref name="frames"/> + 1 frames after the step before it, as
    /// after that many <c>Video.WaitVBlank()</c>, since every step takes a frame of its own.
    /// </summary>
    public static string Wait(int frames) => $"wait += 1; if (wait < {frames}) {{ return; }} wait = 0;";

    /// <summary>
    /// A step that runs <paramref name="before"/> on each of <paramref name="frames"/> frames and <paramref name="after"/>
    /// once each of those frames has passed, as <c>for (…) { before; Video.WaitVBlank(); after; }</c> would.
    /// </summary>
    public static string EachFrame(int frames, string before, string after) =>
        $"if (wait > 0) {{ {after} }} if (wait < {frames}) {{ {before} wait += 1; return; }} wait = 0;";

    /// <summary>The script with <c>Main</c> declared before the game's struct.</summary>
    public static string MainFirst(string source) =>
        source.Replace(RunLine, string.Empty, StringComparison.Ordinal)
            .Replace("struct Script : IGame", RunLine + "\n\nstruct Script : IGame", StringComparison.Ordinal);

    private const string RunLine = "void Main() { Script game; Game.Run(ref game); }";

    private static string Build(string declarations, string fields, string start, string[] steps, string again) => $$"""
        import RetroSharp.Portable2D;

        {{declarations}}

        struct Script : IGame
        {
            u8 step;
            i16 wait;
            {{fields}}
            void Start() { {{start}} }
            void Update()
            {
                {{string.Join(" else ", steps.Select((body, index) => $"if (step == {index}) {{ {body} }}"))}}
                else { return; }
                step += 1;
                {{again}}
            }
            void Draw() { }
        }

        {{RunLine}}
        """;
}
