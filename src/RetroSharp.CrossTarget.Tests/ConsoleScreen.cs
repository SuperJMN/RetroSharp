namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.GameBoy.Testing;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Zafiro.MegaDrive.Debug.Emulator;

/// <summary>
/// A console running a ROM as its player sees it: one displayed frame at a time, with the picture an emulator drew
/// line by line. Colors compare only within one console.
/// </summary>
internal abstract class ConsoleScreen(int width, int height) : IDisposable
{
    internal int Width => width;

    internal int Height => height;

    /// <summary>The first column the console shows while it scrolls: the Master System blanks the eight before it.</summary>
    internal int Left { get; private init; }

    internal abstract void RunFrame();

    /// <summary>The color of each pixel of the last frame, row by row.</summary>
    internal abstract uint[] Picture();

    internal abstract byte ByteAt(int address);

    /// <summary>Whether a channel sounded as the last frame ended or, where the chip does not say, the frame wrote to it.</summary>
    internal abstract bool Sounded { get; }

    public virtual void Dispose() { }

    internal static ConsoleScreen PowerOn(string target, byte[] rom) => target switch
    {
        "gb" => new GameBoy(rom),
        "nes" => new Nes(rom),
        "sms" => new Sega8(rom, gameGear: false, 256, 192) { Left = 8 },
        "gg" => new Sega8(rom, gameGear: true, 160, 144),
        "md" => new MegaDrive(rom),
        _ => throw new ArgumentException($"No screen for target '{target}'."),
    };

    private sealed class GameBoy(byte[] rom) : ConsoleScreen(GameBoyReferenceMachine.Width, GameBoyReferenceMachine.Height)
    {
        private readonly GameBoyReferenceMachine machine = new(rom);

        internal override void RunFrame() => machine.RunFrames(1);

        internal override uint[] Picture() => [.. machine.Frame().Select(tone => (uint)tone)];

        internal override byte ByteAt(int address) => machine.Read(address);

        // NR52 holds a bit for each channel that is on.
        internal override bool Sounded => (machine.Read(0xFF26) & 0x0F) != 0;

        public override void Dispose() => machine.Dispose();
    }

    private sealed class Nes(byte[] rom) : ConsoleScreen(256, 240)
    {
        private readonly AprNesMachine machine = new(rom);
        private bool sounded;

        internal override bool Sounded => sounded;

        internal override void RunFrame()
        {
            sounded = false;
            machine.OnWrite = (address, _) => sounded |= address is >= 0x4000 and <= 0x4013;
            while (machine.Scanline >= 240) { machine.Step(); }
            while (machine.Scanline < 240) { machine.Step(); }
        }

        internal override uint[] Picture() => [.. machine.Frame().Select(color => (uint)color)];

        internal override byte ByteAt(int address) => machine.Ram((ushort)address);

        public override void Dispose() => machine.Dispose();
    }

    private sealed class Sega8(byte[] rom, bool gameGear, int width, int height) : ConsoleScreen(width, height)
    {
        private readonly MasterSystemTestMachine machine = new(rom, gameGear);

        internal override void RunFrame() => machine.RunFrame();

        internal override uint[] Picture() => machine.ScreenPixels();

        internal override byte ByteAt(int address) => machine.Peek((ushort)address);

        internal override bool Sounded => machine.LastFramePsgWrites.Count > 0;
    }

    private sealed class MegaDrive(byte[] rom) : ConsoleScreen(256, 224)
    {
        private readonly MegaDriveMachine machine = new(rom, "ntsc");
        private bool sounded;

        internal override bool Sounded => sounded;

        internal override void RunFrame()
        {
            sounded = false;
            machine.Core.Bus.AudioObserver = _ => sounded = true;
            machine.RunWholeFrameFast();
        }

        // The 256-pixel picture lies centred in the emulator's 320-pixel raster.
        internal override uint[] Picture()
        {
            var raster = machine.Core.RenderFrameRgb();
            var picture = new uint[Width * Height];
            for (var pixel = 0; pixel < picture.Length; pixel++)
            {
                var at = ((pixel / Width * 320) + 32 + (pixel % Width)) * 3;
                picture[pixel] = (uint)(raster[at] << 16 | raster[at + 1] << 8 | raster[at + 2]);
            }

            return picture;
        }

        internal override byte ByteAt(int address) => machine.Core.Bus.ReadByte((uint)address);
    }
}
