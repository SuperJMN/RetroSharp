namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The effects of Sprite.Draw, Sprite.DrawWorld and Sprite.DrawTransformed (#2400) and of Screen.Play (#2408). Their
/// rhythm, fallback and steps live in SDK source (the plugin's Sprite and Screen). This analyzer supplies their clock and reports what source
/// cannot, at the effect argument: it fails the build where a constant effect is one the call does not play, a screen
/// effect in a draw or a sprite effect in Screen.Play, and declares the draws whose effect can be Flash or Glow, at their call, which
/// the host shows in colors of their own where the target has room for them, and else reports as blinking.
/// </summary>
internal static class Portable2DSpriteEffects
{
    public static SdkPluginProgramAnalyzer Descriptor { get; } = new("RetroSharp.Portable2D.SpriteEffects", Analyze);

    // A draw's effect can be supplied through a helper. Follow the arguments of the visibility
    // check back to its callers so unused helpers and constant None draws add no clock work.
    internal static void AddClock(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main)
    {
        if (sdk.Find("__rs_sprite_shows") is not [var shows] || sdk.Find("Effect") is not [var effect]) return;
        var none = effect.Members.Single(member => member.Name == "None").Value;
        var edges = walk.Edges(main, live: true);
        foreach (var edge in edges.Where(edge => edge.Callee.Function == shows))
        {
            var argument = walk.Bound(edge.Call, shows, shows.Parameters[0]);
            if (walk.ResolveArguments(argument, edge.Caller, edges, includeDefaults: true).Any(arg => arg.Values is not { } values || values.Any(value => !Equals(value, none))))
            {
                analysis.AddSource("sprite_clock", """
                    u8 __rs_clock_Read() { return __rs_clock.ticks; }
                    void __rs_clock_Step()
                    {
                        if (portable2d_world_display_frames()) { __rs_clock.ticks += 1; }
                    }
                    """);
                return;
            }
        }
    }

    private static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var sdk = new Portable2DViewSymbols(analysis.View);
        if (sdk.Find("Effect") is not [var effect])
        {
            return;
        }

        // The members of Effect by their value, so an effect is named however the program writes its constant.
        var names = effect.Members.Where(member => member.Value is not null).ToDictionary(member => member.Value!, member => member.Name);
        var draws = new[] { "Draw", "DrawWorld", "DrawTransformed" }.SelectMany(name => sdk.Find("Sprite." + name)).ToHashSet();
        var plays = sdk.Find("Screen.Play").ToHashSet();
        var asking = new List<SdkPluginSourceSpan>();
        SdkPluginSourceSpan? playing = null;
        foreach (var call in sdk.Functions.SelectMany(Portable2DViewSymbols.Calls).Where(call => call.Target is { } target && (draws.Contains(target) || plays.Contains(target))))
        {
            if (call.Arguments.FirstOrDefault(argument => argument.Parameter?.Type?.Symbol == effect) is not { } argument)
            {
                continue;
            }

            var constant = argument.Constant is { } value ? names.GetValueOrDefault(value) : null;
            if (plays.Contains(call.Target!))
            {
                playing ??= call.Span;
                if (constant is "Blink" or "Glow")
                {
                    analysis.Report(argument.Span,
                        $"Screen.Play cannot play Effect.{constant}: it is a sprite effect, and the screen plays FadeOut, FadeIn and Flash. "
                        + $"Write Screen.Play(Effect.Flash, frames) for the whole screen, or draw one sprite with effect: Effect.{constant}.");
                }
            }
            else if (constant is "FadeOut" or "FadeIn")
            {
                analysis.Report(argument.Span,
                    $"Sprite.{call.Target!.Name}: Effect.{constant} is a screen effect. Write Screen.Play(Effect.{constant}, frames) for the whole screen; a sprite plays Blink, Flash or Glow.");
            }
            // A draw asks when its effect can be Flash or Glow: one of the values it can take is, or one is not known
            // before the game runs. The fact names the draw, which the targets find among their draws by its call.
            else if (argument.Values is not { } values || values.Any(each => names.GetValueOrDefault(each) is "Flash" or "Glow"))
            {
                asking.Add(call.Span);
            }
        }

        foreach (var draw in asking)
        {
            analysis.DeclareFact(Portable2DPlugin.SpriteEffectDrawFactId, 0, draw);
        }

        // The effects show in colors of their own where a draw asks: SDK source steps them and reads them in a draw's
        // visibility (Video.WaitVBlank, __rs_sprite_shows), and the target looks for those colors.
        if (asking.Count != 0)
        {
            analysis.DeclareConstant("", "__rs_sprite_palette_effects", 1, asking[0]);
        }

        // A screen effect keeps the game's colors to darken them (__rs_screen.Load) where the program plays one.
        if (playing is { } play)
        {
            analysis.DeclareConstant("", "__rs_screen_effects", 1, play);
        }
    }
}
