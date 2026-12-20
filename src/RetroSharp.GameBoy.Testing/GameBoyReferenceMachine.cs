namespace RetroSharp.GameBoy.Testing;

using Zafiro.GameBoy.Debug.Core;
using Zafiro.GameBoy.Debug.Emulator;

/// <summary>
/// A ROM on the emulator of the Zafiro.GameBoy.Debug.Mcp debugger, which has a real PPU and gives the frame it drew:
/// the reference for a test that compares a picture with what the hardware shows. <see cref="GameBoyTestCpu"/> runs
/// the target's other tests and draws no frame.
/// </summary>
public sealed class GameBoyReferenceMachine : IDisposable
{
    public const int Width = 160;
    public const int Height = 144;

    // The emulator's colours for the four tones, lightest first.
    private static readonly uint[] Tones = [0xE6F8DA, 0x99C886, 0x437969, 0x051F2A];

    private readonly ManagedGameBoyDebugSession session = new();

    public GameBoyReferenceMachine(byte[] rom)
    {
        var path = Path.Combine(Path.GetTempPath(), $"retrosharp-reference-{Guid.NewGuid():N}.gb");
        File.WriteAllBytes(path, rom);
        try
        {
            Check(session.LoadRom(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Runs whole frames, 70,224 cycles each from wherever the machine stands, with <paramref name="held"/> buttons down.</summary>
    public void RunFrames(int frames, params string[] held)
    {
        Check(session.SetJoypad([.. held.Select(Enum.Parse<JoypadButton>)]));
        Check(session.RunFrame(frames));
    }

    /// <summary>Runs to the next instruction at which LY reads <paramref name="line"/>.</summary>
    public void RunUntilLine(byte line)
    {
        // Leave the line first, so a machine that stands on it runs to its next visit.
        for (var steps = 0; Read(0xFF44) == line; steps++)
        {
            Step(steps);
        }

        for (var steps = 0; Read(0xFF44) != line; steps++)
        {
            Step(steps);
        }

        void Step(int steps)
        {
            if (steps > 100_000)
            {
                throw new InvalidOperationException($"LY did not reach {line}: the display is off, or the program is stuck.");
            }

            Check(session.StepInstruction(1));
        }
    }

    /// <summary>A byte of the CPU bus, with none of a read's side effects.</summary>
    public byte Read(int address) => Check(session.ReadMemory((ushort)address, 1)).Bytes[0];

    public void Write(int address, byte value) => Check(session.WriteMemory((ushort)address, [value]));

    /// <summary>The last frame the machine completed, row by row, each pixel its tone from 0, the lightest, to 3.</summary>
    public byte[] Frame()
    {
        var rgb = new uint[Width * Height];
        Check(session.CopyRgbFrame(rgb));
        return [.. rgb.Select(color => Array.IndexOf(Tones, color) is >= 0 and var tone
            ? (byte)tone
            : throw new InvalidOperationException($"The reference emulator drew a colour that is none of its four tones: {color:X6}."))];
    }

    public void Dispose() => session.Dispose();

    private static T Check<T>(DebugResult<T> result) =>
        result.IsSuccess ? result.Value! : throw new InvalidOperationException($"{result.Error!.Code}: {result.Error.Message}");
}
