namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Text.Json.Nodes;

/// <summary>
/// A JSON-lines trace of the host's mailbox transactions (<c>--trace &lt;file&gt;</c>): one line per request seen, reply,
/// preload, view swap, command, bark, resync, look and model call, each with <c>tick</c>, the ROM's mailbox tick of the frame
/// it happened in (null before the host has verified the mailbox, or when it cannot read it), and <c>wall</c>, the host's
/// time, so it merges with a debugger's per-frame timeline, which reads the same tick. <see cref="AIGameSession"/> writes
/// it; each line is flushed as it is written, so a running trace can be followed.
/// </summary>
public sealed class AIHostTrace : IDisposable
{
    private readonly TextWriter writer;
    private readonly bool ownsWriter;
    private readonly object sync = new();

    public AIHostTrace(TextWriter writer)
        : this(writer, ownsWriter: false)
    {
    }

    private AIHostTrace(TextWriter writer, bool ownsWriter)
    {
        ArgumentNullException.ThrowIfNull(writer);
        this.writer = writer;
        this.ownsWriter = ownsWriter;
    }

    /// <summary>A trace written to <paramref name="path"/>, which it creates or empties.</summary>
    public static AIHostTrace Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            return new AIHostTrace(new StreamWriter(path, append: false), ownsWriter: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AIConfigurationException($"Cannot write the --trace file '{path}': {ex.Message}");
        }
    }

    internal void Write(ushort? tick, DateTimeOffset wall, string name, JsonObject? fields = null)
    {
        var line = new JsonObject
        {
            ["tick"] = tick,
            ["wall"] = wall.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["event"] = name,
        };
        // A field with no value, such as the phrase of a request that is not a Said, is left out.
        foreach (var (key, value) in fields ?? [])
        {
            if (value is not null)
            {
                line[key] = value.DeepClone();
            }
        }

        lock (sync)
        {
            writer.WriteLine(line.ToJsonString());
            writer.Flush();
        }
    }

    public void Dispose()
    {
        if (ownsWriter)
        {
            writer.Dispose();
        }
    }
}
