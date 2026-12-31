namespace RetroSharp.Cli;

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// <c>retrosharp guide [topic]</c>: the documentation for people who make games, read from the docs and
/// samples embedded in the assembly at build time (see the csproj), so the installed CLI needs no repository.
/// </summary>
internal static partial class GuideCommand
{
    /// <summary>The topics, in index order: name, source file of the embedded docs, one-line description.</summary>
    internal static readonly (string Name, string SourceFile, string Description)[] Topics =
    [
        ("start", "GettingStarted.md", "install, create a game, build it, the work cycle"),
        ("language", "LanguageReference.md", "the language, and what differs from C#"),
        ("sdk", "Portable2DSdk.md", "the Portable2D SDK: every call by area, and the rules they share"),
        ("scenes", "Portable2DScenes.md", "SDK: scenes, tiles, collision, collectibles"),
        ("camera", "Portable2DCamera.md", "SDK: camera, palettes, background color"),
        ("sprites", "Portable2DSprites.md", "SDK: sprites, animation, sprite and screen effects"),
        ("actors", "Portable2DActors.md", "SDK: enemies, shots, spawns and triggers from Tiled"),
        ("text", "Portable2DText.md", "SDK: text, numbers, HUD, pause pages, dialogue boxes"),
        ("input", "Portable2DInput.md", "SDK: input, audio, random numbers, saved progress"),
        ("limits", "Portable2DLimits.md", "SDK: what each console supports, and its limits"),
        ("examples", "GuideExamples.md", "complete programs without art, to copy and build"),
        ("debug", "RuntimeDebugging.md", "play and inspect a ROM with retrodebug"),
    ];

    // The art-free samples the csproj embeds, as guide/samples/<sample>/<file>, which the examples topic prints.
    internal const string SamplesPrefix = "guide/samples/";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            WriteIndex(stdout);
            return 0;
        }

        if (args is ["--help"] or ["-h"])
        {
            WriteIndex(stdout);
            return 0;
        }

        var topic = args.Length == 1 ? Array.Find(Topics, t => t.Name == args[0]) : default;
        if (topic.Name is null)
        {
            stderr.WriteLine($"Unknown guide topic '{string.Join(' ', args)}'. Topics: {string.Join(", ", Topics.Select(t => t.Name))}.");
            return 1;
        }

        stdout.Write(Render(Resource($"guide/{topic.Name}.md")));
        if (topic.Name == "examples") WriteSamples(stdout);
        return 0;
    }

    private static void WriteIndex(TextWriter stdout)
    {
        stdout.WriteLine("RetroSharp is a C#-inspired language and portable 2D SDK that compile to Game Boy, NES, Master System, Game Gear and Mega Drive (md) ROMs.");
        stdout.WriteLine();
        stdout.WriteLine("Topics (retrosharp guide <topic>):");
        foreach (var (name, _, description) in Topics)
            stdout.WriteLine($"  {name,-10}{description}");
        stdout.WriteLine();
        stdout.WriteLine("Start with `retrosharp guide start`; for a complete program to copy, `retrosharp guide examples`.");
    }

    private static void WriteSamples(TextWriter stdout)
    {
        var files = Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(name => name.StartsWith(SamplesPrefix, StringComparison.Ordinal))
            .Select(name => name[SamplesPrefix.Length..].Split('/'))
            .OrderBy(parts => parts[0], StringComparer.Ordinal)
            .ThenBy(parts => parts[1], StringComparer.Ordinal);
        foreach (var sample in files.GroupBy(parts => parts[0]))
        {
            foreach (var parts in sample)
            {
                var text = Resource(SamplesPrefix + string.Join('/', parts));
                stdout.Write($"\n## {sample.Key}: {parts[1]}\n\n```csharp\n{(text.EndsWith('\n') ? text : text + "\n")}```\n");
            }
        }
    }

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new RetroSharp.Core.InternalCompilerError($"The guide resource '{name}' is not embedded in this build.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// A relative link to the source file of another topic names `retrosharp guide &lt;topic&gt;`; a relative link
    /// to anything the CLI does not ship keeps only its text. Absolute links stay.
    /// </summary>
    internal static string Render(string markdown) => Link().Replace(markdown, match =>
    {
        var text = match.Groups[1].Value;
        var target = match.Groups[2].Value;
        if (target.Contains("://") || target.StartsWith("mailto:", StringComparison.Ordinal)) return match.Value;
        var parts = target.Split('#');
        var topic = Array.Find(Topics, t => t.SourceFile == parts[0]);
        if (topic.Name is null) return text;
        var section = parts.Length > 1 ? $", section \"{parts[1].Replace('-', ' ')}\"" : "";
        return $"{text} (`retrosharp guide {topic.Name}`{section})";
    });

    [GeneratedRegex(@"\[((?:[^\[\]]|\[[^\]]*\])+)\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
