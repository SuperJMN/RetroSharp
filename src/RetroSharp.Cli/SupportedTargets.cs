namespace RetroSharp.Cli;

/// <summary>
/// A machine the CLI builds ROMs for, with what a build for it can write besides the ROM.
/// </summary>
/// <param name="Id">The name a project manifest or <c>--target</c> uses.</param>
/// <param name="DisplayName">The machine's name in build messages.</param>
/// <param name="RomExtension">The extension of the ROM a build writes when no output path is given.</param>
/// <param name="WritesRuntimeAbi">Whether a build can write a runtime ABI sidecar.</param>
/// <param name="WritesSymbols">Whether a build can write a debugger symbol sidecar.</param>
/// <param name="SupportsCapacityReport">Whether a build can print a capacity report.</param>
public sealed record SupportedTarget(string Id, string DisplayName, string RomExtension, bool WritesRuntimeAbi, bool WritesSymbols, bool SupportsCapacityReport)
{
    /// <summary>Other names that select the same target.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>Whether <paramref name="name"/> is this target's id or one of its aliases.</summary>
    public bool IsNamed(string name) => name == Id || Aliases.Contains(name);
}

/// <summary>
/// The targets the CLI builds for. The language compiler stays target-neutral; this composition-layer list is the
/// one place that names every target, so the build switches and the tests that cover "every target" take it from
/// here instead of repeating it. Adding a target starts here (see the checklist in docs/workflow/AddingATarget.md).
/// </summary>
public static class SupportedTargets
{
    public static SupportedTarget Nes { get; } = new("nes", "NES", ".nes", WritesRuntimeAbi: true, WritesSymbols: true, SupportsCapacityReport: true);

    public static SupportedTarget GameBoy { get; } = new("gb", "Game Boy", ".gb", WritesRuntimeAbi: true, WritesSymbols: true, SupportsCapacityReport: true)
    {
        Aliases = ["gameboy"],
    };

    public static SupportedTarget MasterSystem { get; } = new(
        "sms",
        RetroSharp.MasterSystem.MasterSystemProfile.MasterSystem.DisplayName,
        RetroSharp.MasterSystem.MasterSystemProfile.MasterSystem.RomExtension,
        WritesRuntimeAbi: false,
        WritesSymbols: true,
        SupportsCapacityReport: true);

    public static SupportedTarget GameGear { get; } = new(
        "gg",
        RetroSharp.MasterSystem.MasterSystemProfile.GameGear.DisplayName,
        RetroSharp.MasterSystem.MasterSystemProfile.GameGear.RomExtension,
        WritesRuntimeAbi: false,
        WritesSymbols: true,
        SupportsCapacityReport: true);

    public static SupportedTarget MegaDrive { get; } = new("md", "Mega Drive", ".gen",
        WritesRuntimeAbi: false, WritesSymbols: true, SupportsCapacityReport: false);

    /// <summary>Every target, in the order the CLI lists them.</summary>
    public static IReadOnlyList<SupportedTarget> All { get; } = [Nes, GameBoy, MasterSystem, GameGear, MegaDrive];

    /// <summary>The id of every target, in the order of <see cref="All"/>.</summary>
    public static IReadOnlyList<string> Ids { get; } = All.Select(target => target.Id).ToArray();

    /// <summary>The target that <paramref name="name"/> selects by id or alias, or null when none does.</summary>
    public static SupportedTarget? Find(string name) => All.FirstOrDefault(target => target.IsNamed(name));
}
