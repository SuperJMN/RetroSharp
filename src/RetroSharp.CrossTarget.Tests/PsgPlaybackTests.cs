namespace RetroSharp.CrossTarget.Tests;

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
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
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
            class Player : IGame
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
        var program = Portable2DFrontend.Instance.Prepare(new(source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities)
        {
            BaseDirectory = folder.FullName,
            BaseLibraryRegistry = Portable2DTestLibrary.Registry,
            PluginRegistry = plugins,
        });
        var md = new MegaDriveMachine(MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering()).Rom, "ntsc");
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
}
