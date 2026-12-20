namespace RetroSharp.MasterSystem.Tests;

using System.Collections.Concurrent;
using System.Text.Json;
using RetroSharp.Core.Imaging;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// What the sample tests read from the headless Master System to judge a frame the way a player
/// sees it: the name table under the scroll registers, the hardware sprites the SAT shows, the video
/// writes and their timing, the mapper bank, and the camera's request-to-visible lifecycle.
/// </summary>
internal static class MasterSystemSampleObservation
{
    internal const ushort NameTable = 0x3800;
    internal const int NameTableRows = 28;
    internal const int ScreenWidth = 256;
    internal const int ScreenHeight = 192;
    private const byte EndOfList = 0xD0;

    // The shared platformer player: Sprite.Asset(..., ".../pilot-player.png", 18, 32), frame 0 on the
    // ground and frame 4 in the air. With no Master System art, the target takes the NES art.
    internal const string PilotArt = "samples/shared/platformer-assets/sprites/pilot-player.nes.png";
    internal const int PilotWidth = 18;
    internal const int PilotHeight = 32;

    /// <summary>
    /// Every 8 pixels from the first column past the blanked one, plus the last pixel, of every row:
    /// together they reach every world tile the screen shows.
    /// </summary>
    internal static IEnumerable<(int X, int Y)> ScreenSamples()
    {
        var xs = Enumerable.Range(1, (ScreenWidth / 8) - 1).Select(column => column * 8).Append(ScreenWidth - 1);
        var ys = Enumerable.Range(0, ScreenHeight / 8).Select(row => row * 8).Append(ScreenHeight - 1);
        return xs.SelectMany(x => ys.Select(y => (x, y)));
    }

    /// <summary>
    /// The name table entry each screen sample shows, read the way the VDP reads it: screen pixel
    /// (px, py) shows name table pixel (px - register 8, py + register 9 mod 224).
    /// </summary>
    internal static IReadOnlyList<FunctionalBackgroundObservation> ScrolledBackground(MasterSystemTestMachine machine)
    {
        var horizontalScroll = machine.VdpRegister(8);
        var verticalScroll = machine.VdpRegister(9);
        var nameTable = machine.Vram(NameTable, 32 * NameTableRows * 2);
        return ScreenSamples()
            .Select(sample =>
            {
                var column = ((sample.X - horizontalScroll) & 0xFF) >> 3;
                var row = ((sample.Y + verticalScroll) % (NameTableRows * 8)) >> 3;
                var entry = ((row * 32) + column) * 2;
                return new FunctionalBackgroundObservation(SampleLocation(sample), nameTable[entry], nameTable[entry + 1]);
            })
            .ToArray();
    }

    /// <summary>The world tile each screen sample shows under the camera, in palette 0.</summary>
    internal static IReadOnlyList<FunctionalBackgroundExpectation> ExpectedBackground(Func<int, int, int> world, (int X, int Y) camera) =>
        ScreenSamples()
            .Select(sample => new FunctionalBackgroundExpectation(
                SampleLocation(sample),
                world((camera.X + sample.X) >> 3, (camera.Y + sample.Y) >> 3),
                Palette: 0))
            .ToArray();

    private static string SampleLocation((int X, int Y) sample) => $"screen:{sample.X:D3},{sample.Y:D3}";

    /// <summary>
    /// A Scene.Load world as the raw route lowers it, as the camera shows it: once, with the blank tile outside its columns
    /// (#3330), or, where the program declares Scene.RepeatHorizontally (<paramref name="repeats"/>), repeated every
    /// width columns (#3900).
    /// </summary>
    internal static Func<int, int, int> TiledWorld(string map, MasterSystemProfile? profile = null, bool repeats = false)
    {
        var shown = profile ?? MasterSystemProfile.MasterSystem;
        var world = MasterSystemTiledWorldImporter.Import(shown, TestRepository.Path(map)).World;
        return (x, y) => !repeats && (x < 0 || x >= world.Width) ? 0 : world.TileAt(((x % world.Width) + world.Width) % world.Width, y % world.Height);
    }

    /// <summary>The frame's VRAM writes, none for the initial observation.</summary>
    internal static FunctionalVideoWriteObservation[] VideoWrites(MasterSystemTestMachine machine, int frame, bool displayOnAtStart) =>
        frame == 0 ? [] : machine.LastFrameVramWrites.Select(write => VideoWrite(write, displayOnAtStart)).ToArray();

    /// <summary>A VRAM, CRAM or VDP register write, judged by <see cref="MasterSystemVideoWriteSafety"/>.</summary>
    internal static FunctionalVideoWriteObservation VideoWrite(Zafiro.MasterSystem.Debug.Core.BusAccess write, bool displayOn)
    {
        var phase = MasterSystemVideoWriteSafety.Phase(write.Scanline, displayOn);
        return new FunctionalVideoWriteObservation(
            $"sms-{write.Space}",
            write.Address,
            MasterSystemVideoWriteSafety.IsSafe(write, displayOn),
            new FunctionalWriteTimingObservation(write.Cycle, write.Scanline, Dot: 0, phase, displayOn));
    }

    /// <summary>Slot 2 holds the bank the program flow runs in once each frame's work is done.</summary>
    internal static FunctionalBankObservation Bank(MasterSystemTestMachine machine)
    {
        var selected = machine.Peek(Layout.Banking.Slot2Bank);
        var flow = machine.Peek(Layout.ProgramBank.Current);
        return new FunctionalBankObservation(selected, flow, selected == flow, "bank/sega-mapper");
    }

    /// <summary>
    /// Runs on from the first active line to <paramref name="line"/> of the same picture, for a
    /// program whose loop runs from VBlank into the top of the picture: there its work is done and its
    /// state quiet. Returns the run's VRAM writes, the accesses the machine's own watches stopped it at
    /// (its traced writes, watched reads, and CRAM and VDP register writes), in order, and the times
    /// execution returned to the reset vector.
    /// </summary>
    internal static LineRun RunToLine(MasterSystemTestMachine machine, int line)
    {
        var vram = new List<Zafiro.MasterSystem.Debug.Core.BusAccess>();
        var watched = new List<Zafiro.MasterSystem.Debug.Core.BusAccess>();
        var resets = 0;
        var vramWatch = machine.Debugger.SetWatchpoint(0, 0x4000, "vram").Id;
        try
        {
            while (true)
            {
                var run = machine.RunUntilCondition($"SCANLINE == {line}");
                switch (run.Reason)
                {
                    case "condition":
                        return new LineRun(vram, watched, resets);
                    case "watchpoint" when run.Access is { } access:
                        (run.WatchpointId == vramWatch ? vram : watched).Add(access);

                        // A watched access may end the line's last instruction: the run would then
                        // never see the line itself.
                        if (machine.Vdp.Scanline >= line)
                        {
                            return new LineRun(vram, watched, resets);
                        }

                        break;
                    // The machine's only breakpoint is the reset vector.
                    case "breakpoint":
                        resets++;
                        break;
                    default:
                        throw new InvalidOperationException($"The run to line {line} stopped early: {run.Reason}.");
                }
            }
        }
        finally
        {
            machine.Debugger.ClearWatchpoint(vramWatch);
        }
    }

    internal static IReadOnlyDictionary<string, ushort> Variables(MasterSystemCompileResult compiled) =>
        compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

    internal static int Word(MasterSystemTestMachine machine, ushort address) =>
        machine.Peek(address) | (machine.Peek((ushort)(address + 1)) << 8);

    internal static int SignedWord(MasterSystemTestMachine machine, ushort address) => (short)Word(machine, address);

    /// <summary>The camera Camera.SetPosition stored: the camera the game requests.</summary>
    internal static (int X, int Y) RequestedCamera(MasterSystemTestMachine machine, MasterSystemCompileResult build) => (
        Word(machine, build.RamAddress("camera.TargetXLow")),
        Word(machine, build.RamAddress("camera.TargetYLow")));

    /// <summary>
    /// The sprites the screen shows, in the program's screen pixels: on the Game Gear, those that reach
    /// the LCD window, moved by its offset in the VDP's image.
    /// </summary>
    internal static IReadOnlyList<PixelBox> ScreenSprites(MasterSystemTestMachine machine, MasterSystemProfile profile)
    {
        if (!machine.DisplayEnabled)
        {
            return [];
        }

        var screen = profile.Capabilities.ScreenPixels;
        return ShownPieces(machine)
            .Select(piece => new PixelBox(piece.X - profile.WindowX, piece.Y - profile.WindowY, 8, 8))
            .Where(piece => piece.X + 8 > 0 && piece.X < screen.Width && piece.Y + 8 > 0 && piece.Y < screen.Height)
            .ToList();
    }

    /// <summary>
    /// The hardware sprites the VDP shows among <paramref name="slots"/> SAT slots from
    /// <paramref name="firstSlot"/>, as their top-left screen pixel and the opaque pixels of their
    /// pattern, one bit per pixel and value per row: a SAT Y shows its sprite from the line after it,
    /// up to the list end, and a Y past the picture shows on the top lines once the line wraps.
    /// </summary>
    internal static List<SpritePiece> ShownPieces(MasterSystemTestMachine machine, int firstSlot = 0, int slots = 64) =>
        ShownSprites(machine, firstSlot, slots)
            .Select(sprite => new SpritePiece(
                sprite.X,
                sprite.Y,
                Enumerable.Range(0, 8).Select(row => sprite.Pattern[row * 4] | sprite.Pattern[(row * 4) + 1] | sprite.Pattern[(row * 4) + 2] | sprite.Pattern[(row * 4) + 3]).ToArray()))
            .OrderBy(piece => piece.Y)
            .ThenBy(piece => piece.X)
            .ToList();

    /// <summary>
    /// The SAT's entries up to the Y of $D0 that ends the list, the one reading of the table: the SAT is where
    /// register 5 puts it (its bits 1-6 are the address divided by 128), the Y and X and tile bytes come apart
    /// at +$80, a sprite shows from the line after its Y, and a line past the picture wraps to above the top.
    /// The tile counts the 32-byte patterns from $0000 of the VDP's memory: the sprites use the upper
    /// half (register 6 is always $FF), and are 8x8 (register 1 bit 1 clear).
    /// </summary>
    internal static IReadOnlyList<SatSprite> SatSprites(MasterSystemTestMachine machine)
    {
        Assert.True((machine.VdpRegister(1) & 0x02) == 0, "The Master System runs 8x16 sprites; the reader reads 8x8 only. The change that makes the compiler pick them adds that reading with its test.");
        var sat = (machine.VdpRegister(5) & 0x7E) << 7;
        var ys = machine.Vram(sat, 64);
        var xs = machine.Vram(sat + 0x80, 128);
        return [.. Enumerable.Range(0, 64).TakeWhile(slot => ys[slot] != EndOfList).Select(slot =>
        {
            var line = ys[slot] + 1;
            return new SatSprite(slot, xs[slot * 2], line >= ScreenHeight ? line - 256 : line, 256 + xs[(slot * 2) + 1]);
        })];
    }

    // The sprites on the screen among the slots, as their top-left screen pixel and 4bpp pattern.
    private static IEnumerable<(int X, int Y, byte[] Pattern)> ShownSprites(MasterSystemTestMachine machine, int firstSlot, int slots) =>
        SatSprites(machine)
            .Where(sprite => sprite.Slot >= firstSlot && sprite.Slot < firstSlot + slots && sprite.Y > -8)
            .Select(sprite => (sprite.X, sprite.Y, machine.Vram(sprite.Tile * 32, 32)));

    /// <summary>The top-left screen pixels of the sprites <see cref="ShownPieces"/> finds.</summary>
    internal static HashSet<(int X, int Y)> ShownPositions(MasterSystemTestMachine machine, int firstSlot = 0, int slots = 64) =>
        ShownPieces(machine, firstSlot, slots).Select(piece => (piece.X, piece.Y)).ToHashSet();

    /// <summary>Pieces as one comparable list: x, y and the eight pixel rows of each.</summary>
    internal static int[] Flatten(IEnumerable<SpritePiece> pieces) =>
        pieces.SelectMany(piece => new[] { piece.X, piece.Y }.Concat(piece.Rows)).ToArray();

    /// <summary>The pad names of the portable buttons scenarios and tests hold: A and B are buttons 2 and 1 (ADR 0008).</summary>
    internal static string PadButton(string button) => button.ToLowerInvariant() switch
    {
        "a" => "2",
        "b" => "1",
        var name => name,
    };

    internal static string Diagnostic(FunctionalAcceptanceReport report) =>
        $"{report.ScenarioId}: {report.Summary}{Environment.NewLine}"
        + string.Join(Environment.NewLine, report.TimingChecks.Select(check => $"{check.Metric}: passed={check.Passed} observed={check.Observed} limit={check.Limit}"))
        + Environment.NewLine
        + string.Join(Environment.NewLine, report.IntegrityFailures.Take(24));
}

/// <summary>A SAT entry: its slot, X, signed top line and tile (see <see cref="MasterSystemSampleObservation.SatSprites"/>).</summary>
internal sealed record SatSprite(int Slot, int X, int Y, int Tile);

internal sealed record SpritePiece(int X, int Y, int[] Rows);

/// <summary>A run to a line: its VRAM writes, the accesses the machine's watches saw, and its resets.</summary>
internal sealed record LineRun(
    IReadOnlyList<Zafiro.MasterSystem.Debug.Core.BusAccess> Vram,
    IReadOnlyList<Zafiro.MasterSystem.Debug.Core.BusAccess> Watched,
    int Resets);

/// <summary>
/// A sprite sheet's frames as opaque pixels, and the 8x8 pieces the Master System shows of one:
/// the frame cut from its origin, flipped inside its own box, without the empty pieces; a piece
/// shows while its left edge is on the screen and its top is at most 7 lines above it.
/// </summary>
internal sealed class SpriteArt(int width, int height, IReadOnlyList<bool[,]> frames)
{
    public static SpriteArt Load(string path, int width, int height)
    {
        var image = PngImage.Read(path);
        var frames = new List<bool[,]>();
        for (var top = 0; top < image.Height; top += height)
        {
            for (var left = 0; left < image.Width; left += width)
            {
                var opaque = new bool[height, width];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        opaque[y, x] = image.RgbaPixels[image.PixelOffset(left + x, top + y) + 3] >= 128;
                    }
                }

                frames.Add(opaque);
            }
        }

        return new SpriteArt(width, height, frames);
    }

    public static SpriteArt Pilot() => Load(
        TestRepository.Path(MasterSystemSampleObservation.PilotArt),
        MasterSystemSampleObservation.PilotWidth,
        MasterSystemSampleObservation.PilotHeight);

    public int FrameCount => frames.Count;

    /// <summary>The most pieces a frame needs unflipped: the sprites a draw site of it reserves.</summary>
    public int MaximumPieces => Enumerable.Range(0, frames.Count).Max(frame => Pieces(frame, flipX: false, 0, 0).Count);

    public List<SpritePiece> Pieces(int frame, bool flipX, int screenX, int screenY, bool flipY = false)
    {
        var pieces = new List<SpritePiece>();
        for (var cellY = 0; cellY * 8 < height; cellY++)
        {
            for (var cellX = 0; cellX * 8 < width; cellX++)
            {
                var rows = Enumerable.Range(0, 8).Select(row => Enumerable.Range(0, 8).Sum(column =>
                {
                    var x = (cellX * 8) + column;
                    var y = (cellY * 8) + row;
                    return x < width && y < height && frames[frame][flipY ? height - 1 - y : y, flipX ? width - 1 - x : x] ? 0x80 >> column : 0;
                })).ToArray();
                var pieceX = screenX + (cellX * 8);
                var pieceY = screenY + (cellY * 8);
                if (rows.Any(row => row != 0) && pieceX is >= 0 and <= 255 && pieceY is >= -7 and < MasterSystemSampleObservation.ScreenHeight)
                {
                    pieces.Add(new SpritePiece(pieceX, pieceY, rows));
                }
            }
        }

        return pieces.OrderBy(piece => piece.Y).ThenBy(piece => piece.X).ToList();
    }
}

/// <summary>
/// A game that runs through Game.Run, observed frame by frame at a quiet line inside the picture: its
/// managed loop starts at VBlank and runs into the picture, so at that line it has gone back to wait,
/// the screen shows what VBlank published, and the state is the one the next loop draws. Each
/// <see cref="Step"/> covers a whole frame, from the previous quiet line to this one, so every VRAM,
/// CRAM and VDP register write is seen with its line and every return to the reset vector counted.
/// </summary>
internal static class MasterSystemManagedGame
{
    /// <summary>
    /// A line near the bottom of the picture where a game's loop has gone back to wait for the next
    /// frame: what a test reads there does not depend on how far the loop has run, and a loop still
    /// running there is a few lines from missing the frame interrupt.
    /// </summary>
    internal const int QuietLine = 200;

    internal const ushort Slot2Register = 0xFFFF;

    /// <summary>
    /// A game project as the CLI builds it: its sources composed into its root namespace in the
    /// physical namespace mode, or in manifest order without one, its immutable data, its libraries from the checked-out
    /// SDK, and its assets from the game directory. <paramref name="edit"/> may change a source, by
    /// its project-relative path, before it is composed. Equal inputs share one compilation across
    /// the tests of a run.
    /// </summary>
    internal static MasterSystemCompileResult CompileProject(string gameDirectory, Func<string, string, string>? edit = null, MasterSystemProfile? profile = null)
    {
        var directory = TestRepository.Path(gameDirectory);
        var projectFile = Directory.GetFiles(directory, "*.retrosharp.json").Single();
        using var project = JsonDocument.Parse(File.ReadAllText(projectFile));
        var root = project.RootElement;
        var sources = root.GetProperty("sources").EnumerateArray()
            .Select(entry => entry.GetString()!)
            .Select(relative =>
            {
                var path = Path.Combine(directory, relative);
                var text = File.ReadAllText(path);
                return new PhysicalNamespaceSourceFile(path, edit is null ? text : edit(relative, text));
            })
            .ToArray();
        // The game as the CLI reads it.
        var source = root.TryGetProperty("namespaceMode", out _)
            ? SdkProjectSources.InNamespaces(sources, root.GetProperty("rootNamespace").GetString()!, Path.Combine(directory, root.GetProperty("sourceRoot").GetString()!))
            : SdkProjectSources.Plain(sources);
        var tables = root.TryGetProperty("immutableData", out var declaredTables)
            ? declaredTables.EnumerateArray()
                .Select(table => (
                    Name: table.GetProperty("name").GetString()!,
                    Path: table.GetProperty("path").GetString()!,
                    Text: File.ReadAllText(Path.Combine(directory, table.GetProperty("path").GetString()!))))
                .ToArray()
            : null;
        var libraries = root.GetProperty("libraries").EnumerateArray().Select(library => library.GetString()!).ToArray();
        var key = string.Join(
            '\0',
            [(profile ?? MasterSystemProfile.MasterSystem).Id, directory, .. libraries, .. (tables ?? []).Select(table => $"{table.Name}\0{table.Path}\0{table.Text}"), .. sources.Select(file => $"{file.Path}\0{file.Source}")]);
        return CompiledProjects.GetOrAdd(key, _ => new(() => MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories(libraries.Select(library => TestRepository.Path($"sdk/{library}")).ToArray()),
            sdkLibraryImports: libraries,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            projectImmutableData: tables?.SelectMany(table => ProjectImmutableDataReader.Read(table.Name, table.Path, table.Text)).ToArray(),
            profile: profile))).Value;
    }

    // Compilations by their inputs; the assets they read from the game directory do not change during a run.
    private static readonly ConcurrentDictionary<string, Lazy<MasterSystemCompileResult>> CompiledProjects = new(StringComparer.Ordinal);

    /// <summary>
    /// A machine that runs <paramref name="build"/>, traces the frame flag and the mapper's slot 2 and flow bank, counts
    /// music services, and records the video register writes, for <see cref="Step"/>.
    /// </summary>
    internal static MasterSystemTestMachine NewMachine(MasterSystemCompileResult build, bool gameGear = false) =>
        NewMachine(build.Rom, gameGear, MusicActive(build));

    /// <summary>
    /// A machine that runs <paramref name="rom"/>, as <see cref="NewMachine(MasterSystemCompileResult, bool)"/> does; it
    /// counts music services when it is given where the player keeps whether the music plays.
    /// </summary>
    internal static MasterSystemTestMachine NewMachine(byte[] rom, bool gameGear = false, ushort? musicActive = null)
    {
        var machine = new MasterSystemTestMachine(rom, gameGear);
        machine.TraceWritesTo(Layout.Interrupts.FramePending, Slot2Register, Layout.ProgramBank.Current);
        if (musicActive is { } active)
        {
            machine.WatchReads(active);
        }

        machine.WatchVideoRegisterWrites();
        return machine;
    }

    /// <summary>Where the PSG player of <paramref name="build"/> keeps whether the music plays, or null when it plays no audio.</summary>
    internal static ushort? MusicActive(MasterSystemCompileResult build) =>
        build.TryRamAddress("audio.MusicActive", out var address) ? address : null;

    /// <summary>Where <paramref name="build"/>'s player keeps whether the music plays and the effect's channels.</summary>
    internal static MasterSystemAudioAddresses AudioAddresses(MasterSystemCompileResult build) =>
        new(build.RamAddress("audio.MusicActive"), build.RamAddress("audio.SfxMask"));

    /// <summary>
    /// One observed frame, from the previous quiet line to this one: the machine's frame up to the
    /// first active line, then the run to <paramref name="quietLine"/>.
    /// </summary>
    internal static ManagedFrame Step(MasterSystemTestMachine machine, int quietLine)
    {
        var displayOnBefore = machine.DisplayEnabled;
        var resetsBefore = machine.ResetCount;
        machine.RunFrame();
        var video = Judged(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOnBefore);
        var writes = machine.LastFrameTracedWrites.ToList();
        var services = machine.LastFrameWatchedReads;
        var psg = machine.LastFramePsgAccesses.ToList();
        var displayOnInPicture = machine.DisplayEnabled;
        var run = MasterSystemSampleObservation.RunToLine(machine, quietLine);
        video.AddRange(Judged(run.Vram.Concat(run.Watched.Where(access => access.Space is "cram" or "vdp")), displayOnInPicture));
        writes.AddRange(run.Watched.Where(access => access.Space == "cpu" && access.Access == "write"));
        // The machine watches one CPU read, the player's music flag, as its frame's count does.
        services += run.Watched.Count(access => access.Space == "cpu" && access.Access == "read");
        psg.AddRange(run.Watched.Where(access => access.Space == "io"));
        // The writes that leave a display that was off on: the register 1 writes that turn it on.
        var displayOnWrites = machine.LastFrameVideoRegisterWrites.Concat(run.Watched)
            .Where(write => MasterSystemVideoWriteSafety.DisplayAfter(write, displayOn: false))
            .ToList();
        return new ManagedFrame(video, writes, services, psg, machine.ResetCount - resetsBefore + run.Resets, displayOnWrites);
    }

    // Each write in order, judged with the display as the writes before it left it: a write after the frame turned the
    // display off is safe on any line (#3635).
    private static List<FunctionalVideoWriteObservation> Judged(IEnumerable<Zafiro.MasterSystem.Debug.Core.BusAccess> writes, bool displayOn) =>
        [.. MasterSystemVideoWriteSafety.InOrder(writes, displayOn).Select(judged => MasterSystemSampleObservation.VideoWrite(judged.Write, judged.DisplayOn))];

    /// <summary>
    /// Every register 1 write of the frame that turns the display on lands outside the active lines, so the
    /// first picture after it is whole (#1507).
    /// </summary>
    internal static void AssertDisplayComesOnOutsideThePicture(ManagedFrame frame, string context)
    {
        var drawn = (frame.DisplayOnWrites ?? []).Where(write => MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline)).ToArray();
        Assert.True(drawn.Length == 0,
            $"{context} turned the display on during line {(drawn.Length == 0 ? 0 : drawn[0].Scanline)}, while the VDP drew the picture.");
    }

    internal static void AssertSafe(ManagedFrame frame, string context)
    {
        Assert.Equal(0, frame.Resets);
        Assert.True(
            frame.VideoWrites.All(write => write.Safe),
            $"{context} wrote {string.Join(", ", frame.VideoWrites.Where(write => !write.Safe).Take(4).Select(write => $"{write.Space} ${write.Address:X4} on line {write.Timing!.Scanline}"))} with the display on");
    }

    /// <summary>
    /// A displayed frame runs exactly one loop, and that loop is back waiting by the quiet line: a
    /// loop still running there would be observed half-updated and be close to missing a frame.
    /// </summary>
    internal static void AssertOneFinishedLoop(ManagedFrame frame, int quietLine, string context)
    {
        Assert.True(frame.FrameWaits == 1, $"{context}: {frame.FrameWaits} loops reached the frame wait");
        Assert.True(frame.LoopFinished, $"{context}: the loop was still running at line {quietLine}");
    }
}

/// <summary>
/// The cumulative counts a functional machine reports for a managed game: a gameplay tick per frame
/// wait, an audio service tick per music service, and the mapper judged at each frame wait, where the
/// loop has finished its work: slot 2 must hold the bank the program flow runs in.
/// </summary>
internal sealed class ManagedFrameCounter(MasterSystemTestMachine machine)
{
    private int slot2Bank = machine.Peek(Layout.Banking.Slot2Bank);
    private int flowBank = machine.Peek(Layout.ProgramBank.Current);
    private int slot2BankAtLastFrameWait;
    private int flowBankAtLastFrameWait;
    private bool slot2RestoredAtEveryFrameWait = true;

    public long GameplayTicks { get; private set; }

    public long AudioServiceTicks { get; private set; }

    public FunctionalBankObservation Bank => new(slot2BankAtLastFrameWait, flowBankAtLastFrameWait, slot2RestoredAtEveryFrameWait, "bank/sega-mapper");

    public void Add(ManagedFrame frame)
    {
        AudioServiceTicks += frame.MusicServices;
        slot2RestoredAtEveryFrameWait = true;
        foreach (var write in frame.CpuWrites)
        {
            if (write.Address == MasterSystemManagedGame.Slot2Register)
            {
                slot2Bank = write.Value;
            }
            else if (write.Address == Layout.ProgramBank.Current)
            {
                flowBank = write.Value;
            }
            else if (write.Address == Layout.Interrupts.FramePending && write.Value == 0)
            {
                GameplayTicks++;
                slot2RestoredAtEveryFrameWait &= slot2Bank == flowBank;
                slot2BankAtLastFrameWait = slot2Bank;
                flowBankAtLastFrameWait = flowBank;
            }
        }
    }
}

/// <summary>
/// A frame of a managed game: its video writes with their safety, the traced CPU writes in order, its
/// music services, its PSG writes, and its returns to the reset vector.
/// </summary>
internal sealed record ManagedFrame(
    IReadOnlyList<FunctionalVideoWriteObservation> VideoWrites,
    IReadOnlyList<Zafiro.MasterSystem.Debug.Core.BusAccess> CpuWrites,
    int MusicServices,
    IReadOnlyList<Zafiro.MasterSystem.Debug.Core.BusAccess> PsgWrites,
    int Resets,
    IReadOnlyList<Zafiro.MasterSystem.Debug.Core.BusAccess>? DisplayOnWrites = null)
{
    private IEnumerable<Zafiro.MasterSystem.Debug.Core.BusAccess> FrameFlagWrites => CpuWrites.Where(write => write.Address == Layout.Interrupts.FramePending);

    // The frame wait clears the frame interrupt flag before it waits; the interrupt sets it.
    public int FrameWaits => FrameFlagWrites.Count(write => write.Value == 0);

    public bool LoopFinished => FrameFlagWrites.LastOrDefault() is { Value: 0 };
}
