namespace RetroSharp.Art;

using RetroSharp.Core;

/// <summary>
/// <c>retrosharp-art</c>: what a build reads in a character's Aseprite file, as JSON and pictures. The SDK's reader and its
/// checks decide everything; the tool only asks them and prints.
/// </summary>
public static class Program
{
    public const int Done = 0;
    public const int Found = 1;
    public const int Refused = 2;

    private const string Usage = """
        retrosharp-art: inspect, check, compare and draw a character's Aseprite file. Answers are JSON.

          retrosharp-art info <file> [filters] [--only <section>,...]
              Canvas, box, tags, layers, frames, drawings, colors, points, and the file of each console.
              Sections: files, tags, layers, frames, drawings, colors, points, variants.
          retrosharp-art check <file>
              Problems a build stops at, and hints of what deserves a look, in every file of the character.
          retrosharp-art compare <file> <other> [filters]
              The frames that look different, and where.
          retrosharp-art draw <file> --out <picture.png|animation.gif> [filters] [options]
              A numbered sheet of frames, one frame alone (--frame), or an animation at its pace (.gif with --tag).
              --scale <n>             pixels for each pixel of the art, 1 to 32 (4)
              --background <color>    #rrggbb, checker or none (checker)
              --box                   outline the box
              --points                mark each point, in a color the answer gives
              --from-tick <n>         play the tag from this tick of 60 Hz, up to 36000 (0)
              --ticks <n>             play the tag for this many ticks, up to 36000 (one time through)

        Filters:
          --console <gb|nes|sms|gg|md>   the file that console reads
          --tag <name>                   the frames of an animation
          --frame <n>                    one frame, counted from 1 as Aseprite does
          --layer <path>                 a layer or group, such as body/arm, with what is inside; may repeat

        Exit codes: 0 done; 1 a problem, or a difference; 2 the command cannot run.
        """;

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            switch (args)
            {
                case [] or ["help", ..] or [.., "--help" or "-h"]:
                    output.WriteLine(Usage);
                    return args.Length == 0 ? Refused : Done;
                case ["info", .. var rest]:
                    return InfoCommand.Run(Arguments.Parse(rest, 1, [.. Selection.Filters, "--only"]), output);
                case ["check", .. var rest]:
                    return CheckCommand.Run(Arguments.Parse(rest, 1, []), output);
                case ["compare", .. var rest]:
                    return CompareCommand.Run(Arguments.Parse(rest, 2, Selection.Filters), output);
                case ["draw", .. var rest]:
                    return DrawCommand.Run(Arguments.Parse(rest, 1, [.. Selection.Filters, "--out", "--scale", "--background", "--box", "--points", "--from-tick", "--ticks"]), output);
                default:
                    throw new RefusedException($"there is no command '{args[0]}'; the commands are info, check, compare and draw");
            }
        }
        catch (CompilerDiagnosticException problem)
        {
            error.WriteLine(problem.Diagnostics[0].Message);
            return Found;
        }
        catch (Exception refused) when (refused is RefusedException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"retrosharp-art: {refused.Message}");
            return Refused;
        }
    }
}

/// <summary>A command that cannot run as it was written.</summary>
internal sealed class RefusedException(string message) : Exception(message);
