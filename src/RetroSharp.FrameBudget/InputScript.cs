namespace RetroSharp.FrameBudget;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

/// <summary>
/// The pad a run holds on each game step, indexed by step rather than by frame so that every build
/// plays the same steps whatever its timing. The first <see cref="WarmupSteps"/> steps are played but
/// not measured; the next <see cref="MeasuredSteps"/> are. Buttons are logical (up, down, left,
/// right, a, b, start, select); each target maps them to its own pad. A script with a <see cref="Host"/> plays a
/// RetroSharp.AI host beside the pad (<see cref="ScriptedHost"/>).
/// </summary>
internal sealed record InputScript(int WarmupSteps, int MeasuredSteps, IReadOnlyList<InputHold> Holds, HostScript? Host = null)
{
    internal static readonly IReadOnlySet<string> Buttons =
        new HashSet<string>(["up", "down", "left", "right", "a", "b", "start", "select"], StringComparer.Ordinal);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal int TotalSteps => WarmupSteps + MeasuredSteps;

    /// <summary>The logical buttons held on <paramref name="step"/>.</summary>
    internal IReadOnlySet<string> Held(int step)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hold in Holds)
        {
            if (hold.Covers(step))
            {
                held.UnionWith(hold.Buttons);
            }
        }

        return held;
    }

    internal static InputScript Load(string path) => Parse(File.ReadAllText(path), path);

    internal static InputScript Parse(string json, string origin)
    {
        var document = JsonSerializer.Deserialize<ScriptDocument>(json, Json)
            ?? throw new InvalidDataException($"{origin}: the input script is empty.");
        if (document.WarmupSteps is not { } warmup || warmup < 0)
        {
            throw new InvalidDataException($"{origin}: warmupSteps must be zero or more.");
        }

        if (document.MeasuredSteps is not { } measured || measured < 1)
        {
            throw new InvalidDataException($"{origin}: measuredSteps must be one or more.");
        }

        var holds = new List<InputHold>();
        foreach (var hold in document.Hold ?? [])
        {
            var buttons = hold.Buttons ?? [];
            var unknown = buttons.Where(button => !Buttons.Contains(button)).ToArray();
            if (buttons.Length == 0 || unknown.Length != 0)
            {
                throw new InvalidDataException(
                    $"{origin}: a hold names {(buttons.Length == 0 ? "no button" : $"unknown buttons {string.Join(", ", unknown)}")}; use {string.Join(", ", Buttons)}.");
            }

            var from = hold.From ?? 0;
            var to = hold.To ?? from;
            if (hold.Every is < 1 || from < 0 || to < from || (hold.Every is { } every && to >= every))
            {
                throw new InvalidDataException($"{origin}: a hold of {string.Join("+", buttons)} needs 0 <= from <= to < every.");
            }

            holds.Add(new InputHold(buttons, hold.Start ?? 0, hold.Every, from, to));
        }

        return new InputScript(warmup, measured, holds, document.Host is { } host ? ParseHost(host, warmup + measured, origin) : null);
    }

    private static HostScript ParseHost(HostCallDocument[] host, int totalSteps, string origin)
    {
        var calls = new List<HostCall>();
        foreach (var call in host)
        {
            if (string.IsNullOrEmpty(call.Call))
            {
                throw new InvalidDataException($"{origin}: a host call names no tool; name it as the MCP server and Timeline do, such as companion_follow.");
            }

            if (call.Step is not { } step || step < 0 || step >= totalSteps)
            {
                throw new InvalidDataException($"{origin}: the host call {call.Call} needs a step of the script, from 0 to {totalSteps - 1}.");
            }

            calls.Add(new HostCall(step, call.Call, call.Arguments ?? []));
        }

        return new HostScript([.. calls.OrderBy(call => call.Step)]);
    }

    private sealed record ScriptDocument(
        [property: JsonPropertyName("warmupSteps")] int? WarmupSteps,
        [property: JsonPropertyName("measuredSteps")] int? MeasuredSteps,
        [property: JsonPropertyName("hold")] HoldDocument[]? Hold,
        [property: JsonPropertyName("host")] HostCallDocument[]? Host);

    private sealed record HoldDocument(string[]? Buttons, int? Start, int? Every, int? From, int? To);

    private sealed record HostCallDocument(int? Step, string? Call, JsonObject? Arguments);
}

/// <summary>
/// The RetroSharp.AI host a script plays: it serves the game from the first step and makes its calls, in step order,
/// each on its step or as soon after it as the one before ends.
/// </summary>
internal sealed record HostScript(IReadOnlyList<HostCall> Calls);

/// <summary>A call of the host's tool <paramref name="Tool"/>, named as the MCP server and Timeline name it, with its arguments.</summary>
internal sealed record HostCall(int Step, string Tool, JsonObject Arguments);

/// <summary>
/// Buttons held on the steps from <paramref name="Start"/> on whose position in a period of
/// <paramref name="Every"/> steps lies in [<paramref name="From"/>, <paramref name="To"/>]; with no
/// period, on the steps from <paramref name="From"/> to <paramref name="To"/>.
/// </summary>
internal sealed record InputHold(IReadOnlyList<string> Buttons, int Start, int? Every, int From, int To)
{
    internal bool Covers(int step)
    {
        if (step < Start)
        {
            return false;
        }

        var position = Every is { } every ? step % every : step;
        return position >= From && position <= To;
    }
}
