namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RetroSharp.AI.Host;

/// <summary>
/// A RetroArch's network commands on a loopback UDP port, answered on a memory in this process by bus address, as the Game
/// Boy debugging server answers them for its emulator: the port a host started with <c>--port</c> and
/// <c>--addressing bus</c> reaches. Like RetroArch, it answers between frames: <see cref="Serve"/> answers the commands that
/// arrived since the last call.
/// </summary>
internal sealed class RetroArchCommandPort(IEmulatorMemoryTransport memory) : IDisposable
{
    private readonly UdpClient udp = new(new IPEndPoint(IPAddress.Loopback, 0));

    public int Port => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;

    /// <summary>Whether a command waits for <see cref="Serve"/>: the host that sent it waits for the next frame.</summary>
    public bool Asked() => udp.Available > 0;

    /// <summary>
    /// RetroArch's reply to <paramref name="command"/> on <paramref name="memory"/>, a memory that answers at once, or none:
    /// <c>VERSION</c> gives a version, <c>READ_CORE_RAM &lt;hex address&gt; &lt;count&gt;</c> the bytes there,
    /// <c>READ_CORE_MEMORY &lt;hex address&gt; &lt;count&gt;</c> the bytes of the CPU bus there
    /// (<see cref="IEmulatorMemoryTransport.ReadBusAsync"/>), or <c>-1</c> and the memory's refusal, and
    /// <c>WRITE_CORE_RAM &lt;hex address&gt; &lt;hex bytes&gt;...</c> and
    /// <c>WRITE_CORE_MEMORY &lt;hex address&gt; &lt;hex bytes&gt;...</c> write them and get no reply, as on RetroArch 1.19.
    /// </summary>
    public static string? Answer(string command, IEmulatorMemoryTransport memory)
    {
        switch (command.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            case ["VERSION"]:
                return "1.19.1\n";
            case ["READ_CORE_RAM", var at, var count]:
                var address = int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var bytes = memory.ReadRamAsync((ushort)address, int.Parse(count, CultureInfo.InvariantCulture)).GetAwaiter().GetResult();
                return $"READ_CORE_RAM {address:X} {Hex(bytes)}\n";
            case ["READ_CORE_MEMORY", var at, var count]:
                var start = (ushort)int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var read = memory.ReadBusAsync([new AIBusRange(start, int.Parse(count, CultureInfo.InvariantCulture))]).GetAwaiter().GetResult();
                return read.Refusal is { } refusal
                    ? $"READ_CORE_MEMORY {start:x} -1 {refusal.Answer}\n"
                    : $"READ_CORE_MEMORY {start:x} {Hex(read.Ranges[0])}\n";
            case ["WRITE_CORE_RAM" or "WRITE_CORE_MEMORY", var at, .. var values]:
                memory.WriteRamAsync(
                    (ushort)int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    values.Select(value => byte.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray()).GetAwaiter().GetResult();
                return null;
            default:
                return null;
        }
    }

    private static string Hex(byte[] bytes) => string.Join(' ', bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>Answers each command received since the last call.</summary>
    public void Serve()
    {
        while (udp.Available > 0)
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            var command = Encoding.ASCII.GetString(udp.Receive(ref from)).Trim();
            if (Answer(command, memory) is { } reply)
            {
                udp.Send(Encoding.ASCII.GetBytes(reply), from);
            }
        }
    }

    public void Dispose() => udp.Dispose();
}
