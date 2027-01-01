namespace RetroSharp.CrossTarget.Tests;

using System.IO.Compression;
using MdSharp.Core.Bus;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.MegaDrive;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

public sealed class PsgPlaybackTests : IDisposable
{
    private readonly DirectoryInfo folder = TestTemp.NewDirectory("psg-playback");
    public void Dispose() => folder.Delete(true);

    [Fact]
    public void Both_Sega_consoles_write_the_same_bytes_each_frame_through_loops_effects_and_song_changes()
    {
        PsgVgm.Write(Path.Combine(folder.FullName, "first.sms.vgm"),
            [[], [0x85, 3, 0x92], [0x86, 4, 0x93, 0xB4], [], [0x87, 5, 0x94]], 2);
        PsgVgm.Write(Path.Combine(folder.FullName, "next.sms.vgm"), [[0xAC, 1, 0xB2], []], 0);
        PsgVgm.Write(Path.Combine(folder.FullName, "hit.sms.vgm"), [[0x89, 2, 0x91], [0x97]], null);
        PsgVgm.Write(Path.Combine(folder.FullName, "hiss.sms.vgm"), [[0xE7, 0xF3], [], []], null);
        const string source = """
            import RetroSharp.Portable2D;
            MusicAsset First = Music.Asset("first.vgm");
            MusicAsset Next = Music.Asset("next.vgm");
            SfxAsset Hit = Sfx.Asset("hit.vgm");
            SfxAsset Hiss = Sfx.Asset("hiss.vgm");
            struct Player : IGame
            {
                u8 step;
                void Start() { Music.Play(First); }
                void Update()
                {
                    step++;
                    if (step == 5) { Sfx.Play(Hit); }
                    if (step == 9) { Sfx.Play(Hit); }
                    if (step == 10) { Sfx.Play(Hiss); }
                    if (step == 11) { Music.Play(Next); }
                    if (step == 12) { Sfx.Stop(); }
                    if (step == 15) { Music.Stop(); }
                }
                void Draw() { }
            }
            void Main() { Player game; Game.Run(ref game); }
            """;
        var plugins = Portable2DTestLibrary.WithPortable2D(null);
        var sms = new MasterSystemTestMachine(MasterSystemRomCompiler.CompileSource(Portable2DFrontend.Instance,
            source, folder.FullName, Portable2DTestLibrary.Registry, sdkPluginRegistry: plugins,
            machineExtensions: Portable2DMasterSystemLowering.ForPlugins(plugins)));
        var md = MegaDrive(source);
        var writes = new List<byte>();
        md.Core.Bus.AudioObserver = access =>
        {
            Assert.Equal(AudioChip.Psg, access.Chip);
            Assert.Equal(AudioAccessSource.M68k, access.Source);
            writes.Add(access.Value);
        };
        var expected = new List<byte[]>();
        var actual = new List<byte[]>();
        for (int i = 0; i < 32; i++)
        {
            sms.RunFrame();
            expected.Add([.. sms.LastFramePsgWrites]);
            writes.Clear();
            md.RunWholeFrameFast();
            actual.Add([.. writes]);
        }
        Assert.Equal([0x9F, 0xBF, 0xDF, 0xFF], actual.SelectMany(frame => frame).Take(4));
        Assert.Equal(expected.SelectMany(frame => frame), actual.SelectMany(frame => frame));
        // Boot lengths differ. Align at the first note and keep every silent frame thereafter.
        static byte[][] Song(List<byte[]> frames) => frames.SkipWhile(frame => !frame.Contains((byte)0x85)).Take(18).ToArray();
        var reference = Song(expected);
        Assert.Equal(18, reference.Length);
        Assert.Contains(reference, frame => frame.Contains((byte)0x89));
        Assert.Contains(reference, frame => frame.Contains((byte)0xAC));
        Assert.Equal(reference, Song(actual));
    }

    [Fact]
    public void Mega_Drive_loops_both_FM_banks_over_PSG_effects_and_releases_notes_on_switch_and_stop()
    {
        PsgVgm.Write(Path.Combine(folder.FullName, "theme.sms.vgz"), [[0x85, 3, 0x92]], 0);
        PsgVgm.Write(Path.Combine(folder.FullName, "hit.sms.vgm"), [[0x89, 2, 0x91]], null);
        PsgVgm.Write(Path.Combine(folder.FullName, "next.sms.vgm"), [[0xAC, 1, 0xB2]], 0);
        // Two notes, one empty frame at the loop point, then a pitch change.
        byte[] commands = [0x52, 0x28, 0xF0, 0x52, 0x28, 0xF4, 0x62, 0x62, 0x53, 0xA0, 0x56, 0x62, 0x66];
        WriteTheme(commands);

        var md = MegaDrive("""
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("theme.vgz");
            MusicAsset Next = Music.Asset("next.vgm");
            SfxAsset Hit = Sfx.Asset("hit.vgm");
            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Audio.Update();
                Sfx.Play(Hit);
                Audio.Update();
                Audio.Update();
                Audio.Update();
                Audio.Update();
                Music.Play(Next);
                Audio.Update();
                Music.Play(Theme);
                Audio.Update();
                Music.Stop();
                while (true) { Video.WaitVBlank(); Audio.Update(); }
            }
            """);
        var writes = new List<AudioAccess>();
        md.Core.Bus.AudioObserver = writes.Add;
        for (int i = 0; i < 20; i++) md.RunWholeFrameFast();

        var data = writes.Where(w => w.Kind == AudioAccessKind.Data).ToList();
        Assert.All(data, w => Assert.Equal(AudioAccessSource.M68k, w.Source));
        Assert.DoesNotContain(data, w => w.Chip == AudioChip.Psg && w.Value == 0x85);
        var hit = data.FindIndex(w => w.Chip == AudioChip.Psg && w.Value == 0x89);
        var next = data.FindIndex(w => w.Chip == AudioChip.Psg && w.Value == 0xAC);
        Assert.True(hit > 0 && next > hit);
        var pitches = data.FindAll(w => w.Port == 1 && w.Register == 0xA0);
        Assert.Equal([0x56, 0x56], pitches.Select(w => w.Value));
        Assert.InRange(data.IndexOf(pitches[0]), hit + 1, next - 1);
        var firstNote = data.FindIndex(w => w.Register == 0x28 && w.Value == 0xF0);
        Assert.InRange(firstNote, 0, hit - 1);
        var lastPitch = data.IndexOf(pitches[1]);
        Assert.Equal([0xF0, 0xF4], data[firstNote..lastPitch].Where(w => w.Register == 0x28).Select(w => w.Value));
        Assert.Contains(data[lastPitch..next], w => w.Register == 0x28 && w.Value == 4);
        Assert.Contains(data[next..], w => w.Register == 0x28 && w.Value == 0xF4);
        // The log leaves routing at its stereo default. Key-off alone can
        // leave a release tail audible over the next song.
        var routes = data.Where(w => w.Port == 1 && w.Register == 0xB4);
        Assert.Equal(0xC0, routes.Last(w => w.MasterCycle < pitches[0].MasterCycle).Value & 0xC0);
        Assert.Equal(0, routes.Last(w => w.MasterCycle < data[next].MasterCycle).Value & 0xC0);
        var stopped = md.Core.Ym2612.CaptureState();
        Assert.All(stopped.KeyOn, key => Assert.Equal(0, key));
        Assert.Equal(0, stopped.Registers[1, 0xB4] & 0xC0);
    }

    [Fact]
    public void Mega_Drive_streams_PCM_on_the_Z80_and_loops_without_repeating_the_intro()
    {
        PsgVgm.Write(Path.Combine(folder.FullName, "theme.sms.vgz"), [[0x85, 3, 0x92]], 0);
        byte[] commands =
        [
            0x52, 0x2B, 128, 0x52, 0x2A, 42, 0x62,
            0x52, 0x2A, 80, 0x62, 0x52, 0x2A, 99, 0x62, 0x66,
        ];
        WriteTheme(commands);
        var md = MegaDrive("""
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("theme.vgz");
            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Video.WaitVBlank();
                Audio.Update();
                Video.WaitVBlank();
                Audio.Update();
                Video.WaitVBlank();
                Audio.Update();
                Video.WaitVBlank();
                Audio.Update();
                Video.WaitVBlank();
                Music.Stop();
                while (true) { Video.WaitVBlank(); Audio.Update(); }
            }
            """);
        var writes = new List<AudioAccess>();
        md.Core.Bus.AudioObserver = writes.Add;
        for (int i = 0; i < 15; i++) md.RunWholeFrameFast();

        var samples = writes.Where(w => w.Source == AudioAccessSource.Z80 && w.Kind == AudioAccessKind.Data).ToArray();
        Assert.All(samples, w => Assert.Equal(0x2A, w.Register));
        var expected = Enumerable.Repeat(42, 267).Concat(Enumerable.Repeat(80, 267))
            .Concat(Enumerable.Repeat(99, 266)).Concat(Enumerable.Repeat(80, 267));
        Assert.Equal(expected, samples.Select(w => (int)w.Value));
        Assert.False(md.Core.Ym2612.CaptureState().DacEnabled);
    }

    // Three frames, with the first seven command bytes forming the intro.
    private void WriteTheme(byte[] commands)
    {
        var header = new byte[64];
        "Vgm "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4), 60 + commands.Length);
        BitConverter.TryWriteBytes(header.AsSpan(8), 0x150);
        BitConverter.TryWriteBytes(header.AsSpan(0x18), 3 * 735);
        BitConverter.TryWriteBytes(header.AsSpan(0x1C), 64 + 7 - 0x1C);
        BitConverter.TryWriteBytes(header.AsSpan(0x20), 2 * 735);
        BitConverter.TryWriteBytes(header.AsSpan(0x2C), 7_670_454);
        using (var file = File.Create(Path.Combine(folder.FullName, "theme.md.vgz")))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
        {
            gzip.Write(header);
            gzip.Write(commands);
        }
    }

    private MegaDriveMachine MegaDrive(string source)
    {
        var plugins = Portable2DTestLibrary.WithPortable2D(null);
        var program = Portable2DFrontend.Instance.Prepare(new(source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities)
        {
            BaseDirectory = folder.FullName,
            BaseLibraryRegistry = Portable2DTestLibrary.Registry,
            PluginRegistry = plugins,
        });
        return new MegaDriveMachine(MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering()).Rom, "ntsc");
    }
}
