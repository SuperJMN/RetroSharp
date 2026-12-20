namespace RetroSharp.FrameBudget;

using RetroSharp.AI.Host;

/// <summary>
/// Measures a ROM: plays the script from power-on, records its measured steps, the resets and unsafe
/// video writes of the run and, when asked, the owner profile of the first profiled ones. Unless told not to, it plays the same steps again with
/// an idle pad: unless the player sees another picture than with the idle pad from the first measured
/// step on, the measured steps are not all gameplay the input drives (the script never reached it, or
/// reached it only during the measurement), and the report says so. Cycles cannot tell: the runtime's
/// own input handling costs more while a button is held. A script with a host plays it on both runs, with
/// <paramref name="hostBundle"/>, the game's RetroSharp.AI bundle.
/// </summary>
internal static class FrameBudgetMeasurement
{
    internal static FrameBudgetReport Measure(
        FrameTarget target,
        byte[] rom,
        string? buildReportPath,
        InputScript script,
        int profiledSteps,
        bool checkInput,
        AIGameBundle? hostBundle = null)
    {
        ScriptedHost? Host() => script.Host is { } host
            ? new ScriptedHost(hostBundle ?? throw new InvalidDataException("The script has a host, but the game has no RetroSharp.AI bundle."), host)
            : null;
        var owners = (profiledSteps > 0 || target.NeedsOwners) && buildReportPath is not null && File.Exists(buildReportPath)
            ? CodeOwners.FromBuildReport(buildReportPath, target.WindowStart)
            : null;
        var played = new StepRecorder(script, applyInput: true, profiledSteps: owners is null ? 0 : profiledSteps, Host());
        var safety = target.Run(rom, played, owners);

        int? inputEffectFrom = null;
        if (checkInput)
        {
            var idle = new StepRecorder(script, applyInput: false, profiledSteps: 0, Host());
            target.Run(rom, idle, owners);
            var differs = played.Measured.Zip(idle.Measured, (scripted, still) => scripted.Picture != still.Picture).ToList();
            inputEffectFrom = differs.IndexOf(true) is var first and >= 0 ? first : script.MeasuredSteps;
        }

        return FrameBudgetReport.Create(target, script, played, safety, inputEffectFrom, owners is not null, profiledSteps > 0);
    }
}
