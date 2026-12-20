namespace RetroSharp.FrameBudget;

/// <summary>The command line of the frame budget tool; see the usage text in Program.cs.</summary>
internal sealed record FrameBudgetOptions(
    string Target,
    string Rom,
    string Script,
    string? BuildReport,
    string? RuntimeAbi,
    bool Profile,
    int? ProfileSteps,
    bool CheckInput)
{
    internal static FrameBudgetOptions Parse(string[] args)
    {
        string? target = null, rom = null, script = null, buildReport = null, runtimeAbi = null;
        var profile = false;
        int? profileSteps = null;
        var checkInput = true;
        for (var index = 0; index < args.Length; index++)
        {
            string Value() => index + 1 < args.Length ? args[++index] : throw new ArgumentException($"{args[index]} needs a value.");
            int Number()
            {
                var text = Value();
                return int.TryParse(text, out var number) && number > 0
                    ? number
                    : throw new ArgumentException($"{args[index - 1]} needs a positive number, not '{text}'.");
            }

            switch (args[index])
            {
                case "--target": target = Value(); break;
                case "--rom": rom = Value(); break;
                case "--script": script = Value(); break;
                case "--build-report": buildReport = Value(); break;
                case "--runtime-abi": runtimeAbi = Value(); break;
                case "--profile": profile = true; break;
                case "--profile-steps": profileSteps = Number(); profile = true; break;
                case "--no-input-check": checkInput = false; break;
                default: throw new ArgumentException($"Unknown option '{args[index]}'.");
            }
        }

        return new FrameBudgetOptions(
            target ?? throw new ArgumentException("--target is required."),
            rom ?? throw new ArgumentException("--rom is required."),
            script ?? throw new ArgumentException("--script is required."),
            buildReport,
            runtimeAbi,
            profile,
            profileSteps,
            checkInput);
    }
}
