namespace RetroSharp.Timeline;

using RetroSharp.AI.Host;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The timeline tool: runs a ROM headless from power-on under an input timeline, with the AI host attached, and prints
/// one JSON line for each thing that changed (<see cref="TimelineRun"/>). <c>docs/Timeline.md</c> shows how to check a
/// scenario with it.
/// </summary>
public static class TimelineTool
{
    internal const string Usage = """
        Usage: RetroSharp.Timeline --rom <rom> --timeline <timeline.json> --frames <n>
               [--symbols <rom>.sym] [--watch <symbol>[:<bytes>]]... [--field <prefix>]...

        Runs the ROM from power-on for --frames frames on its target's test machine (gb, sms, gg), with the AI host of its
        game bundle attached: the one the build writes beside the ROM, in the catalog <rom>.ai-catalog. The timeline is
        a JSON array of steps run in order:
          { "frames": 30, "buttons": ["down"] }   holds the buttons (up down left right a b start select)
          { "call": "dialogue_reply", "arguments": { "text": "HELLO" } }   calls a host tool by its MCP name
        Afterwards no button is held. Prints one JSON line per change, stamped with the frame and the ROM's tick:
        input, field (the manifest's typed fields, dialogue.*, each --watch symbol), call, rom_event and
        synthetic_event (what game_wait_event would return; it is no step), unsafe_write, reset, and the host's
        own trace lines. --field keeps the manifest's and dialogue's fields whose names start with a prefix.
        Steps past the last frame do not run. Exit codes: 0 ran, 2 bad arguments, 3 the ROM or its files could
        not be run, or the ROM stopped the machine (the lines until then are printed).
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        TimelineOptions options;
        try
        {
            options = TimelineOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message);
            await error.WriteLineAsync(Usage);
            return 2;
        }

        try
        {
            var steps = TimelineStep.Load(options.Timeline);
            var bundle = AIGameBundle.BesideRom(options.Rom);
            var symbols = options.Symbols is { } path
                ? SymbolFileProjection.ParseSymbols(File.ReadAllText(path))
                : new Dictionary<string, DebuggerSymbol>();
            await TimelineRun.RunAsync(options, bundle, symbols, steps, File.ReadAllBytes(options.Rom), output);
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or AIHostException or TimelineStoppedException)
        {
            await error.WriteLineAsync(exception.Message);
            return 3;
        }
    }
}

/// <summary>The command line of the timeline tool; see <see cref="TimelineTool.Usage"/>.</summary>
internal sealed record TimelineOptions(
    string Rom,
    string Timeline,
    int Frames,
    string? Symbols,
    IReadOnlyList<(string Name, int Length)> Watches,
    IReadOnlyList<string> Fields)
{
    internal static TimelineOptions Parse(string[] args)
    {
        string? rom = null, timeline = null, symbols = null;
        int? frames = null;
        var watches = new List<(string Name, int Length)>();
        var fields = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            string Value() => index + 1 < args.Length ? args[++index] : throw new ArgumentException($"{args[index]} needs a value.");

            switch (args[index])
            {
                case "--rom": rom = Value(); break;
                case "--timeline": timeline = Value(); break;
                case "--frames": frames = Positive("--frames", Value()); break;
                case "--symbols": symbols = Value(); break;
                case "--watch": watches.Add(Watch(Value())); break;
                case "--field": fields.Add(Value()); break;
                default: throw new ArgumentException($"Unknown option '{args[index]}'.");
            }
        }

        if (watches.Count > 0 && symbols is null)
        {
            throw new ArgumentException("--watch needs --symbols, the file that names the symbol's address.");
        }

        if (rom is null)
        {
            throw new ArgumentException("--rom is required.");
        }

        return new TimelineOptions(
            rom,
            timeline ?? throw new ArgumentException("--timeline is required."),
            frames ?? throw new ArgumentException("--frames is required."),
            symbols,
            watches,
            fields);
    }

    private static (string Name, int Length) Watch(string text)
    {
        // A symbol's name may hold colons (Type::field): only digits after the last one are a length.
        var colon = text.LastIndexOf(':');
        return colon > 0 && text[(colon + 1)..] is { Length: > 0 } length && length.All(char.IsAsciiDigit)
            ? (text[..colon], Positive("--watch", length))
            : (text, 1);
    }

    private static int Positive(string option, string text) =>
        int.TryParse(text, out var number) && number > 0
            ? number
            : throw new ArgumentException($"{option} needs a positive number, not '{text}'.");
}
