namespace RetroSharp.Art;

/// <summary>The files of a command and its options, each with its values in order.</summary>
internal sealed class Arguments
{
    private static readonly string[] Flags = ["--box", "--points"];
    private readonly Dictionary<string, List<string>> options = new(StringComparer.Ordinal);

    public List<string> Files { get; } = [];

    public static Arguments Parse(string[] args, int files, IReadOnlyList<string> known)
    {
        var parsed = new Arguments();
        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (!option.StartsWith('-'))
            {
                parsed.Files.Add(option);
                continue;
            }

            if (!known.Contains(option))
            {
                throw new RefusedException($"there is no option '{option}' here" + (known.Count == 0 ? "" : $"; the options are {string.Join(", ", known)}"));
            }

            var values = parsed.options.TryGetValue(option, out var given) ? given : parsed.options[option] = [];
            if (Flags.Contains(option)) continue;
            if (values.Count > 0 && option != Selection.LayerFilter) throw new RefusedException($"option {option} is given twice");
            if (++index == args.Length) throw new RefusedException($"option {option} needs a value");
            values.Add(args[index]);
        }

        return parsed.Files.Count == files
            ? parsed
            : throw new RefusedException($"the command takes {files} file{(files == 1 ? "" : "s")}, and {parsed.Files.Count} were given");
    }

    public bool Has(string option) => options.ContainsKey(option);

    public IReadOnlyList<string> All(string option) => options.TryGetValue(option, out var values) ? values : [];

    public string? One(string option) => All(option).FirstOrDefault();

    public int? Number(string option, int least, int most = int.MaxValue)
    {
        if (One(option) is not { } text) return null;
        return int.TryParse(text, out var number) && number >= least && number <= most
            ? number
            : throw new RefusedException($"option {option} takes a number from {least}{(most == int.MaxValue ? " on" : $" to {most}")}, not '{text}'");
    }
}
