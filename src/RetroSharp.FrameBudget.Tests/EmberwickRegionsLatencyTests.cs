namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using RetroSharp.Core.Imaging;
using RetroSharp.GameBoy.Testing;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;
using Zafiro.MasterSystem.Debug.Emulator;

/// <summary>
/// Cross-target displayed hero-paging latency, coherence, multi-scene coverage, and Hall density tests
/// for the frozen <c>benchmarks/emberwick-regions</c> benchmark (#4574, roadmap #4565).
/// Runs through the real <see cref="GameBoyFrameTarget"/>, <see cref="NesFrameTarget"/>, and
/// <see cref="MasterSystemFrameTarget"/> step cadence so this scenario and <see cref="FrozenBenchmarkTests"/>
/// share one definition of <c>script.json</c> steps with zero duplicated poll detectors.
/// </summary>
[LongRunning]
public sealed class EmberwickRegionsLatencyTests
{
    private const string ProjectDirectory = "benchmarks/emberwick-regions";
    private const string ProjectFile = "benchmarks/emberwick-regions/emberwick-regions.retrosharp.json";
    private const int HallSceneId = 6;
    private const int HeroFrameCount = 76;
    private const int SpriteSize = 16;
    private const int SpritePixels = SpriteSize * SpriteSize;

    private static readonly Lazy<HeroSheet> SharedSheet = new(HeroSheet.Load);
    private static readonly Lazy<InputScript> SharedScript = new(() => InputScript.Load(TestRepository.File($"{ProjectDirectory}/script.json")));

    private static readonly string[] RequiredClips =
    [
        "Walk",
        "ShieldIdle",
        "Push",
        "Slash",
        "Charge",
        "Spin",
        "Cast",
        "Lift",
        "Carry",
        "Throw",
        "Hop",
        "Hurt",
        "Celebrate",
    ];

    [Fact]
    public void Emberwick_regions_pages_hero_within_two_displayed_frames_on_gb()
    {
        var build = FrameBudgetBuilds.Project(ProjectFile, "gb");
        var report = BuildReportInfo.Load(build.BuildReport, build.Symbols!);
        Assert.Equal("paged", report.HeroResidency);
        Assert.Equal(8, report.PagedBufferTiles);

        // Derive Hero's 8-tile double-buffer base directly from the build report's sprite tile layout:
        // when WindowTiles > 128 Game Boy uses the unified 256-tile space starting at (256 - WindowTiles);
        // otherwise it uses the split 0..127 sprite window starting at 0.
        var firstSpriteTile = report.WindowTiles > 128 ? 256 - report.WindowTiles : 0;
        var heroBufferFirstTile = ((firstSpriteTile + report.ResidentTiles + report.MaxSceneTiles) + 1) & ~1;
        var heroBufferStartAddr = (ushort)(0x8000 + (heroBufferFirstTile * 16));
        var heroBufferEndAddr = (ushort)(heroBufferStartAddr + (report.PagedBufferTiles * 16));

        var tracker = new LatencyTracker("gb", maxAllowedDisplayedFrames: 2, SharedScript.Value, SharedSheet.Value);
        var prevVramWriteCount = 0;
        var sawLiveUpload = false;
        HeroPose? updatedPose = null;
        HeroPose? drawnPose = null;

        var target = new GameBoyFrameTarget
        {
            StepObserver = (cpu, recorded) =>
            {
                var vars = new MemoryReader(report.UserVariables, address => cpu.Wram((ushort)address));
                var lcdc = cpu.IoRegister(0xFF40);
                var displayOn = recorded.DisplayOn && !recorded.DisplayOffInStep && (lcdc & 0x80) != 0;

                if (displayOn)
                {
                    for (var i = prevVramWriteCount; i < cpu.VramWrites.Count; i++)
                    {
                        var write = cpu.VramWrites[i];
                        if (write.Address >= heroBufferStartAddr && write.Address < heroBufferEndAddr)
                        {
                            sawLiveUpload = true;
                        }
                    }
                }

                prevVramWriteCount = cpu.VramWrites.Count;

                // Game.Run executes WaitVBlank -> Draw (renders previous Update's state) -> Update (writes next state).
                // At FrameWait(S), OAM/VRAM show the state drawn during step S-1 (which Update wrote at S-2).
                var publishedPose = drawnPose;
                drawnPose = updatedPose;
                updatedPose = ReadPose(vars, report.CameraVars);
                var pixels = displayOn ? DecodeGameBoyHeroPixels(cpu, heroBufferFirstTile, (lcdc & 0x04) != 0) : null;
                var (liveFoes, liveShots) = ReadActiveActors(vars);
                tracker.ObserveStep(recorded, displayOn, publishedPose, pixels, liveFoes, liveShots);
            },
        };

        RunTarget(target, build);
        tracker.AssertPassed();
        Assert.True(sawLiveUpload, "Expected live VBlank paged hero tile uploads inside Hero's Game Boy double buffer.");
    }

    [Fact]
    public void Emberwick_regions_pages_hero_same_frame_via_mmc3_r0_on_nes()
    {
        var build = FrameBudgetBuilds.Project(ProjectFile, "nes");
        var report = BuildReportInfo.Load(build.BuildReport, build.Symbols!);
        Assert.Equal("paged", report.HeroResidency);
        Assert.Equal(4, report.PagedBufferTiles);

        var tracker = new LatencyTracker("nes", maxAllowedDisplayedFrames: 1, SharedScript.Value, SharedSheet.Value);
        var observedR0Banks = new HashSet<int>();
        HeroPose? updatedPose = null;
        HeroPose? drawnPose = null;
        NesTestCpu? observedCpu = null;

        var target = new NesFrameTarget(build.RuntimeAbi)
        {
            StepObserver = (cpu, recorded) =>
            {
                observedCpu = cpu;
                var vars = new MemoryReader(report.UserVariables, address => cpu.Ram((ushort)address));
                var displayOn = recorded.DisplayOn && !recorded.DisplayOffInStep && cpu.RenderingEnabled;

                // Game.Run executes WaitVBlank -> Draw (renders previous Update's state) -> Update (writes next state).
                // NesFrameTarget ends FrameWait right before EmitOamPublication() + EmitPagedSpriteChrSwitch(),
                // so OAM + ChrBanks[0] hold the exact frame drawn during step S-1 (which Update wrote at S-2).
                var publishedPose = drawnPose;
                drawnPose = updatedPose;
                updatedPose = ReadPose(vars, report.CameraVars);
                byte[]? pixels = null;
                if (displayOn)
                {
                    observedR0Banks.Add(cpu.ChrBanks[0]);
                    if (publishedPose is { } pose)
                    {
                        pixels = DecodeNesHeroPixels(cpu, pose);
                    }
                }

                var (liveFoes, liveShots) = ReadActiveActors(vars);
                tracker.ObserveStep(recorded, displayOn, publishedPose, pixels, liveFoes, liveShots);
            },
        };

        RunTarget(target, build);
        tracker.AssertPassed();

        Assert.NotNull(observedCpu);
        var r0Writes = observedCpu!.ChrBankWrites.Where(w => w.Register == 0).Select(w => w.Bank).Distinct().ToArray();
        Assert.True(r0Writes.Length >= 2, $"Expected multiple distinct NES MMC3 R0 banks switched for 76-frame Hero, got [{string.Join(",", r0Writes)}].");
        Assert.True(observedR0Banks.Count >= 2, $"Expected >= 2 live R0 banks observed during play, got [{string.Join(",", observedR0Banks)}].");
        Assert.NotEmpty(observedCpu.NmiObservations);
        Assert.All(observedCpu.NmiObservations, obs => Assert.Equal(obs.MapperBefore, obs.MapperAfter));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void Emberwick_regions_pages_hero_within_the_displayed_frame_budget_on_sms_and_gg(bool gameGear, int frames)
    {
        var targetId = gameGear ? "gg" : "sms";
        var build = FrameBudgetBuilds.Project(ProjectFile, targetId);
        var report = BuildReportInfo.Load(build.BuildReport, build.Symbols!);
        Assert.Equal("paged", report.HeroResidency);
        Assert.Equal(8, report.PagedBufferTiles);

        const int smsSpritePatterns = 0x2000;
        const int smsNameTable = 0x3800;
        const int smsTileBytes = 32;
        const int smsMaxSpriteTiles = (smsNameTable - smsSpritePatterns) / smsTileBytes; // 192 tiles in pattern bank 1 (256..447)

        var sceneGapTiles = smsMaxSpriteTiles - report.WindowTiles;
        var heroBufferRelativeTile = report.ResidentTiles + sceneGapTiles + report.MaxSceneTiles;
        var heroBufferFirstTile = 256 + heroBufferRelativeTile;
        var heroBufferStartAddr = smsSpritePatterns + (heroBufferRelativeTile * smsTileBytes);
        var heroBufferEndAddr = heroBufferStartAddr + (report.PagedBufferTiles * smsTileBytes);

        var tracker = new LatencyTracker(targetId, frames, SharedScript.Value, SharedSheet.Value);
        var pagedWrites = 0;
        var unexpectedStaticWrites = new List<string>();
        HeroPose? updatedPose = null;
        HeroPose? drawnPose = null;

        var target = new MasterSystemFrameTarget(gameGear)
        {
            VideoWriteObserver = (write, displayOnBeforeWrite) =>
            {
                if (!displayOnBeforeWrite || write.Space != "vram")
                {
                    return;
                }

                if (write.Address is >= smsSpritePatterns and < smsNameTable)
                {
                    if (write.Address >= heroBufferStartAddr && write.Address < heroBufferEndAddr)
                    {
                        pagedWrites++;
                    }
                    else if (unexpectedStaticWrites.Count < 8)
                    {
                        unexpectedStaticWrites.Add(
                            $"${write.Address:X4} (outside Hero double buffer ${heroBufferStartAddr:X4}..${heroBufferEndAddr - 1:X4})");
                    }
                }
            },
            StepObserver = (session, recorded) =>
            {
                var vars = new MemoryReader(report.UserVariables, address => session.ReadMemory((ushort)address, 1).Bytes[0]);
                var displayOn = recorded.DisplayOn && !recorded.DisplayOffInStep;

                // Game.Run executes WaitVBlank -> Draw (renders previous Update's state) -> Update (writes next state).
                // At FrameWait(S), SAT/VRAM reflect the commit of step S-1's Draw (which Update wrote at S-2).
                var publishedPose = drawnPose;
                drawnPose = updatedPose;
                updatedPose = ReadPose(vars, report.CameraVars);
                var pixels = displayOn ? DecodeSmsHeroPixels(session, heroBufferFirstTile) : null;
                var (liveFoes, liveShots) = ReadActiveActors(vars);
                tracker.ObserveStep(recorded, displayOn, publishedPose, pixels, liveFoes, liveShots);
            },
        };

        RunTarget(target, build);
        Assert.True(
            unexpectedStaticWrites.Count == 0,
            $"{targetId}: unexpected active-display sprite VRAM write(s): {string.Join(", ", unexpectedStaticWrites)}.");
        tracker.AssertPassed();
        Assert.True(pagedWrites > 0, $"Expected VBlank paged hero tile uploads on {targetId}.");
    }

    private static void RunTarget(FrameTarget target, FrameBudgetBuilds.Build build)
    {
        var owners = target.NeedsOwners
            ? CodeOwners.FromBuildReport(build.BuildReport, target.WindowStart)
            : null;
        var recorder = new StepRecorder(SharedScript.Value, applyInput: true, profiledSteps: 0);
        target.Run(build.Rom, recorder, owners);
        Assert.Equal(SharedScript.Value.MeasuredSteps, recorder.Measured.Count);
    }

    private static byte[]? DecodeGameBoyHeroPixels(GameBoyTestCpu cpu, int bufferFirstTile, bool tall)
    {
        var cells = new List<(int X, int Y, int Tile, bool FlipX, bool FlipY)>();
        for (var slot = 0; slot < 40; slot++)
        {
            var y = cpu.Oam((ushort)(0xFE00 + (slot * 4))) - 16;
            var x = cpu.Oam((ushort)(0xFE01 + (slot * 4))) - 8;
            if (y <= -16 || y >= 144 || x <= -8 || x >= 160)
            {
                continue;
            }

            var tile = cpu.Oam((ushort)(0xFE02 + (slot * 4)));
            var effectiveTile = tall ? (tile & 0xFE) : tile;
            if (effectiveTile < bufferFirstTile || effectiveTile >= bufferFirstTile + 8)
            {
                continue;
            }

            var attr = cpu.Oam((ushort)(0xFE03 + (slot * 4)));
            cells.Add((x, y, effectiveTile, (attr & 0x20) != 0, (attr & 0x40) != 0));
        }

        var expectedCells = tall ? 2 : 4;
        if (cells.Count != expectedCells)
        {
            return null;
        }

        var minX = cells.Min(c => c.X);
        var minY = cells.Min(c => c.Y);
        var raw = new int[SpritePixels];
        Array.Fill(raw, -1);
        var cellHeight = tall ? 16 : 8;
        foreach (var cell in cells)
        {
            var dx = cell.X - minX;
            var dy = cell.Y - minY;
            if (dx is not (0 or 8) || dy < 0 || dy + cellHeight > SpriteSize)
            {
                return null;
            }

            for (var ly = 0; ly < cellHeight; ly++)
            {
                var sy = cell.FlipY ? cellHeight - 1 - ly : ly;
                var tileIndex = tall ? (sy < 8 ? cell.Tile : cell.Tile + 1) : cell.Tile;
                var row = sy & 7;
                var lo = cpu.Vram((ushort)(0x8000 + (tileIndex * 16) + (row * 2)));
                var hi = cpu.Vram((ushort)(0x8000 + (tileIndex * 16) + (row * 2) + 1));
                for (var lx = 0; lx < 8; lx++)
                {
                    var sx = cell.FlipX ? 7 - lx : lx;
                    var color = ((lo >> (7 - sx)) & 1) | (((hi >> (7 - sx)) & 1) << 1);
                    raw[((dy + ly) * SpriteSize) + dx + lx] = color == 0 ? -1 : color;
                }
            }
        }

        return HeroSheet.Canonicalize(raw);
    }

    private static byte[]? DecodeNesHeroPixels(NesTestCpu cpu, HeroPose pose)
    {
        var expectedX = pose.PlayerX - pose.CamX;
        var expectedY = pose.PlayerY - pose.CamY;
        var tableBase = (cpu.PpuControl & 0x08) != 0 ? 0x100 : 0;

        // Hero lives in R0 (tiles 0..127), while scene enemies live in R1 (tiles 128..255).
        var r0Cells = new List<(int Slot, int X, int Y, int Tile, bool FlipX, bool FlipY)>();
        for (var slot = 0; slot < 64; slot++)
        {
            var yByte = cpu.Oam((byte)(slot * 4));
            if (yByte >= 0xEF)
            {
                continue;
            }

            var tile = cpu.Oam((byte)((slot * 4) + 1));
            if (tile >= 128)
            {
                continue;
            }

            var attr = cpu.Oam((byte)((slot * 4) + 2));
            var x = cpu.Oam((byte)((slot * 4) + 3));
            r0Cells.Add((slot, x, yByte + 1, tile, (attr & 0x40) != 0, (attr & 0x80) != 0));
        }

        (int Slot, int X, int Y, int Tile, bool FlipX, bool FlipY)[]? best = null;
        var bestDist = int.MaxValue;
        foreach (var tl in r0Cells)
        {
            var dist = Math.Abs(tl.X - expectedX) + Math.Abs(tl.Y - expectedY);
            if (dist > 8 || dist >= bestDist)
            {
                continue;
            }

            var tr = r0Cells.FirstOrDefault(c => c.X == tl.X + 8 && c.Y == tl.Y);
            var bl = r0Cells.FirstOrDefault(c => c.X == tl.X && c.Y == tl.Y + 8);
            var br = r0Cells.FirstOrDefault(c => c.X == tl.X + 8 && c.Y == tl.Y + 8);
            if (tr.X == tl.X + 8 && bl.Y == tl.Y + 8 && br.X == tl.X + 8 && br.Y == tl.Y + 8)
            {
                best = [tl, tr, bl, br];
                bestDist = dist;
            }
        }

        if (best is null)
        {
            return null;
        }

        var raw = new int[SpritePixels];
        Array.Fill(raw, -1);
        var minX = best[0].X;
        var minY = best[0].Y;
        foreach (var cell in best)
        {
            var dx = cell.X - minX;
            var dy = cell.Y - minY;
            for (var ly = 0; ly < 8; ly++)
            {
                var sy = cell.FlipY ? 7 - ly : ly;
                var lo = cpu.PpuVram((ushort)(((tableBase + cell.Tile) * 16) + sy));
                var hi = cpu.PpuVram((ushort)(((tableBase + cell.Tile) * 16) + sy + 8));
                for (var lx = 0; lx < 8; lx++)
                {
                    var sx = cell.FlipX ? 7 - lx : lx;
                    var entry = ((lo >> (7 - sx)) & 1) | (((hi >> (7 - sx)) & 1) << 1);
                    raw[((dy + ly) * SpriteSize) + dx + lx] = entry == 0 ? -1 : entry;
                }
            }
        }

        return HeroSheet.Canonicalize(raw);
    }

    private static byte[]? DecodeSmsHeroPixels(SmsDebugSession session, int bufferFirstTile)
    {
        var regs = session.ReadVdpState().Registers;
        Assert.True((regs[1] & 0x02) == 0, "Expected 8x8 sprites on Master System / Game Gear.");
        var satBase = (regs[5] & 0x7E) << 7;
        var patternBase = (regs[6] & 0x04) != 0 ? 256 : 0;
        var ys = session.ReadMemory(satBase, 64, "vram").Bytes;
        var xs = session.ReadMemory(satBase + 0x80, 128, "vram").Bytes;

        var cells = new List<(int X, int Y, int Tile)>();
        for (var slot = 0; slot < 64; slot++)
        {
            if (ys[slot] == 0xD0)
            {
                break;
            }

            var tile = patternBase + xs[(slot * 2) + 1];
            if (tile >= bufferFirstTile && tile < bufferFirstTile + 8)
            {
                cells.Add((xs[slot * 2], ys[slot] + 1, tile));
            }
        }

        if (cells.Count != 4)
        {
            return null;
        }

        var minX = cells.Min(c => c.X);
        var minY = cells.Min(c => c.Y);
        var raw = new int[SpritePixels];
        Array.Fill(raw, -1);
        foreach (var cell in cells)
        {
            var dx = cell.X - minX;
            var dy = cell.Y - minY;
            if (dx is not (0 or 8) || dy is not (0 or 8))
            {
                return null;
            }

            var tile = session.ReadMemory(cell.Tile * 32, 32, "vram").Bytes;
            for (var ly = 0; ly < 8; ly++)
            {
                var p0 = tile[(ly * 4) + 0];
                var p1 = tile[(ly * 4) + 1];
                var p2 = tile[(ly * 4) + 2];
                var p3 = tile[(ly * 4) + 3];
                for (var lx = 0; lx < 8; lx++)
                {
                    var bit = 7 - lx;
                    var entry = ((p0 >> bit) & 1)
                        | (((p1 >> bit) & 1) << 1)
                        | (((p2 >> bit) & 1) << 2)
                        | (((p3 >> bit) & 1) << 3);
                    raw[((dy + ly) * SpriteSize) + dx + lx] = entry == 0 ? -1 : entry;
                }
            }
        }

        return HeroSheet.Canonicalize(raw);
    }

    private static HeroPose ReadPose(MemoryReader vars, (string X, string Y) cameraVars)
    {
        var camX = vars.Word(cameraVars.X);
        var camY = vars.Word(cameraVars.Y);
        var step = vars.Byte("game.player.step");
        var facing = vars.Byte("game.player.facing");
        var strike = vars.Byte("game.player.strike");
        var lift = vars.Byte("game.player.lift");
        var stun = vars.Byte("game.player.body.stun");
        var celebrate = vars.Byte("game.player.celebrate");
        var spin = vars.Byte("game.player.spin");
        var hop = vars.Byte("game.player.hop");
        var charge = vars.Byte("game.player.charge");
        var cast = vars.Byte("game.player.cast");
        var carrying = vars.Byte("game.player.carrying") != 0;
        var throwTicks = vars.Byte("game.player.throwTicks");
        var pushing = vars.Byte("game.player.pushing") >= 2;
        var idle = vars.Byte("game.player.idle");
        var hurt = vars.Byte("game.player.hurt");
        var scene = vars.Byte("game.player.scene");
        var px = vars.Word("game.player.body.x");
        var py = vars.Word("game.player.body.y");
        var mode = vars.Byte("game.mode");

        var vertical = facing == 0 || facing == 1;
        var cam = (byte)(vertical ? camY : camX);
        var scr = (byte)(vertical ? py - camY : px - camX);
        var walk = ((((byte)(cam + 4)) >> 3) + (scr >> 3)) & 1;
        var dir = facing == 0 ? 0 : facing == 1 ? 2 : 4;
        var flip = facing == 3;
        int frame;
        string clip;

        if (stun > 0)
        {
            frame = 61 + (stun <= 6 ? stun - 1 : 6);
            flip = false;
            clip = "Hurt";
        }
        else if (celebrate > 0)
        {
            var phase = celebrate >> 2;
            frame = 68 + (phase < 6 ? phase : 5);
            flip = false;
            clip = "Celebrate";
        }
        else if (spin > 0)
        {
            frame = 28 + ((spin >> 2) & 3);
            flip = false;
            clip = "Spin";
        }
        else if (hop > 0)
        {
            var dir3 = facing == 0 ? 0 : facing == 1 ? 3 : 6;
            var phase = hop > 8 ? 0 : hop > 4 ? 1 : 2;
            frame = 52 + dir3 + phase;
            clip = "Hop";
        }
        else if (strike > 0)
        {
            frame = 18 + dir + (strike <= 6 ? 1 : 0);
            clip = "Slash";
        }
        else if (charge >= 10)
        {
            frame = facing == 0 ? 24 : facing == 1 ? 25 : 26 + ((charge >> 2) & 1);
            clip = "Charge";
        }
        else if (cast > 0)
        {
            frame = 32 + dir + (cast <= 4 ? 1 : 0);
            clip = "Cast";
        }
        else if (lift > 0)
        {
            frame = 38 + dir + (lift <= 5 ? 1 : 0);
            clip = "Lift";
        }
        else if (carrying)
        {
            frame = 44 + dir + walk;
            clip = "Carry";
        }
        else if (throwTicks > 0)
        {
            frame = 50 + (throwTicks <= 4 ? 1 : 0);
            clip = "Throw";
        }
        else if (pushing)
        {
            frame = 12 + dir + ((step >> 3) & 1);
            clip = "Push";
        }
        else if (idle >= 36)
        {
            frame = 74 + ((idle >> 3) & 1);
            flip = false;
            clip = "ShieldFlourish";
        }
        else if (idle >= 12)
        {
            frame = 6 + dir + ((idle >> 4) & 1);
            clip = "ShieldIdle";
        }
        else
        {
            frame = dir + walk;
            clip = "Walk";
        }

        return new HeroPose(frame, flip, hurt > 0, scene, clip, px, py, camX, camY, mode == 1);
    }

    private static (int LiveFoes, int LiveShots) ReadActiveActors(MemoryReader vars)
    {
        var liveFoes = 0;
        for (var i = 0; i < 4; i++)
        {
            var tag = vars.Byte($"game.foes.slots[{i}].__rs_union_tag");
            var live = tag switch
            {
                0 => vars.Byte($"game.foes.slots[{i}].__rs_union_case_0_live"),
                1 => vars.Byte($"game.foes.slots[{i}].__rs_union_case_1_live"),
                _ => vars.Byte($"game.foes.slots[{i}].__rs_union_case_2_live"),
            };
            if (live != 0)
            {
                liveFoes++;
            }
        }

        var liveShots = 0;
        for (var i = 0; i < 4; i++)
        {
            if (vars.Byte($"game.shots.slots[{i}].kind") != 0)
            {
                liveShots++;
            }
        }

        return (liveFoes, liveShots);
    }

    private readonly record struct HeroPose(
        int Frame,
        bool Flip,
        bool Blinking,
        int SceneId,
        string ClipName,
        int PlayerX,
        int PlayerY,
        int CamX,
        int CamY,
        bool InTalkMode);

    private sealed class MemoryReader(IReadOnlyDictionary<string, int> addresses, Func<int, byte> readByte)
    {
        public byte Byte(string name) => readByte(addresses[name]);

        public short Word(string name)
        {
            var address = addresses[name];
            return (short)(readByte(address) | (readByte(address + 1) << 8));
        }
    }

    private sealed record BuildReportInfo(
        IReadOnlyDictionary<string, int> UserVariables,
        (string X, string Y) CameraVars,
        string HeroResidency,
        int WindowTiles,
        int ResidentTiles,
        int MaxSceneTiles,
        int PagedBufferTiles)
    {
        public static BuildReportInfo Load(string buildReportPath, string symbolsPath)
        {
            var userVariables = SymbolFileProjection.ParseSymbols(File.ReadAllText(symbolsPath))
                .ToDictionary(pair => pair.Key, pair => (int)pair.Value.Address, StringComparer.Ordinal);

            var camX = userVariables.Keys.Single(k => k.EndsWith("__rs_follow_Camera.x", StringComparison.Ordinal) || k.EndsWith("__rs_follow_Camera::x", StringComparison.Ordinal));
            var camY = userVariables.Keys.Single(k => k.EndsWith("__rs_follow_Camera.y", StringComparison.Ordinal) || k.EndsWith("__rs_follow_Camera::y", StringComparison.Ordinal));

            using var document = JsonDocument.Parse(File.ReadAllText(buildReportPath));
            var root = document.RootElement;

            var sprites = root.GetProperty("sprites");
            var heroResidency = sprites.GetProperty("assets").EnumerateArray()
                .Single(a => a.GetProperty("name").GetString() == "Hero")
                .GetProperty("residency").GetString()!;
            var windowTiles = sprites.GetProperty("windowTiles").GetInt32();
            var residentTiles = sprites.GetProperty("residentTiles").GetInt32();
            var pagedBufferTiles = sprites.GetProperty("pagedBufferTiles").GetInt32();
            var maxSceneTiles = sprites.GetProperty("scenes").EnumerateArray()
                .Select(s => s.GetProperty("sceneTiles").GetInt32())
                .DefaultIfEmpty(0)
                .Max();

            return new BuildReportInfo(
                userVariables,
                (camX, camY),
                heroResidency,
                windowTiles,
                residentTiles,
                maxSceneTiles,
                pagedBufferTiles);
        }
    }

    private sealed class HeroSheet
    {
        private readonly byte[][,] templates;

        private HeroSheet(byte[][,] templates) => this.templates = templates;

        public static HeroSheet Load()
        {
            var image = PngImage.Read(TestRepository.File($"{ProjectDirectory}/assets/sprites/hero.png"));
            Assert.Equal(HeroFrameCount * SpriteSize, image.Width);
            Assert.Equal(SpriteSize, image.Height);

            var templates = new byte[HeroFrameCount][,];
            var raw = new int[SpritePixels];
            for (var frame = 0; frame < HeroFrameCount; frame++)
            {
                templates[frame] = new byte[2, SpritePixels];
                for (var flip = 0; flip < 2; flip++)
                {
                    var flipped = flip != 0;
                    for (var y = 0; y < SpriteSize; y++)
                    {
                        for (var x = 0; x < SpriteSize; x++)
                        {
                            var sx = (frame * SpriteSize) + (flipped ? SpriteSize - 1 - x : x);
                            var offset = ((y * image.Width) + sx) * 4;
                            var a = image.RgbaPixels[offset + 3];
                            raw[(y * SpriteSize) + x] = a == 0
                                ? -1
                                : (image.RgbaPixels[offset] << 16) | (image.RgbaPixels[offset + 1] << 8) | image.RgbaPixels[offset + 2];
                        }
                    }

                    var canonical = Canonicalize(raw);
                    for (var i = 0; i < SpritePixels; i++)
                    {
                        templates[frame][flip, i] = canonical[i];
                    }
                }
            }

            return new HeroSheet(templates);
        }

        public static byte[] Canonicalize(ReadOnlySpan<int> raw16x16)
        {
            Assert.Equal(SpritePixels, raw16x16.Length);
            var result = new byte[SpritePixels];
            Span<int> seen = stackalloc int[16];
            var count = 0;
            for (var i = 0; i < SpritePixels; i++)
            {
                var color = raw16x16[i];
                if (color < 0)
                {
                    result[i] = 0;
                    continue;
                }

                var mapped = 0;
                for (var j = 0; j < count; j++)
                {
                    if (seen[j] == color)
                    {
                        mapped = j + 1;
                        break;
                    }
                }

                if (mapped == 0)
                {
                    if (count < seen.Length)
                    {
                        seen[count] = color;
                    }

                    count++;
                    mapped = count;
                }

                result[i] = (byte)mapped;
            }

            return result;
        }

        public bool Matches(ReadOnlySpan<byte> canonicalPixels, int frame, bool flip)
        {
            if ((uint)frame >= (uint)templates.Length || canonicalPixels.Length != SpritePixels)
            {
                return false;
            }

            var expected = templates[frame];
            var flipIndex = flip ? 1 : 0;
            for (var i = 0; i < SpritePixels; i++)
            {
                if (canonicalPixels[i] != expected[flipIndex, i])
                {
                    return false;
                }
            }

            return true;
        }

        public bool IsAnyValidFrame(ReadOnlySpan<byte> canonicalPixels)
        {
            for (var frame = 0; frame < templates.Length; frame++)
            {
                if (Matches(canonicalPixels, frame, false) || Matches(canonicalPixels, frame, true))
                {
                    return true;
                }
            }

            return false;
        }

        public string Describe(ReadOnlySpan<byte> canonicalPixels)
        {
            for (var frame = 0; frame < templates.Length; frame++)
            {
                if (Matches(canonicalPixels, frame, false))
                {
                    return $"frame {frame} (flip=False)";
                }

                if (Matches(canonicalPixels, frame, true))
                {
                    return $"frame {frame} (flip=True)";
                }
            }

            return "corrupted/torn pixels";
        }
    }

    private sealed class LatencyTracker(string targetName, int maxAllowedDisplayedFrames, InputScript script, HeroSheet sheet)
    {
        private readonly List<string> failures = [];
        private readonly HashSet<(int Frame, bool Flip)> verifiedPoses = [];
        private readonly HashSet<string> measuredClips = new(StringComparer.Ordinal);
        private readonly HashSet<int> measuredScenes = [];
        private readonly List<string> sceneHistory = [];
        private readonly List<string> measuredCheckpoints = [];

        private int nextCheckpointStep = script.WarmupSteps;
        private int lastLoggedScene = -1;
        private HeroPose? finalPose;
        private HeroPose? lastPublishedPose;
        private HeroPose? pendingPose;
        private int pendingFrames;
        private int pendingRepeats;
        private int visibleSinceDisplayOn;
        private int maxObservedLatency;
        private int verifiedTransitions;
        private int maxHallFoes;
        private int maxHallShots;

        public void ObserveStep(RecordedStep recorded, bool displayOn, HeroPose? publishedPose, byte[]? pixels, int liveFoes, int liveShots)
        {
            var step = recorded.Step;
            var inMeasured = step >= script.WarmupSteps;
            if (!displayOn)
            {
                lastPublishedPose = null;
                pendingPose = null;
                pendingFrames = 0;
                pendingRepeats = 0;
                visibleSinceDisplayOn = 0;
                return;
            }

            var vblanks = (int)Math.Max(1, recorded.VBlanksInStep);
            var repeats = vblanks - 1;
            visibleSinceDisplayOn++;

            if (publishedPose is { } observedPose)
            {
                finalPose = observedPose;
                if (observedPose.SceneId != lastLoggedScene)
                {
                    lastLoggedScene = observedPose.SceneId;
                    sceneHistory.Add($"s{observedPose.SceneId}@{step}({observedPose.PlayerX},{observedPose.PlayerY})");
                }

                if (inMeasured)
                {
                    if (step >= nextCheckpointStep)
                    {
                        measuredCheckpoints.Add($"s{observedPose.SceneId}@{step}({observedPose.PlayerX},{observedPose.PlayerY},{observedPose.ClipName})");
                        nextCheckpointStep = step + 120;
                    }

                    measuredScenes.Add(observedPose.SceneId);
                    measuredClips.Add(observedPose.ClipName);
                    if (observedPose.SceneId == HallSceneId)
                    {
                        maxHallFoes = Math.Max(maxHallFoes, liveFoes);
                        maxHallShots = Math.Max(maxHallShots, liveShots);
                    }
                }
            }

            if (pixels is null)
            {
                if (publishedPose is not { Blinking: true })
                {
                    lastPublishedPose = null;
                    pendingPose = null;
                    pendingFrames = 0;
                    pendingRepeats = 0;
                }

                return;
            }

            if (!sheet.IsAnyValidFrame(pixels))
            {
                if (failures.Count < 12)
                {
                    failures.Add($"step {step}: displayed hero sprite showed torn or corrupted pixels.");
                }

                return;
            }

            // Skip the very first visible frame after a scene load turns the display back on.
            if (visibleSinceDisplayOn < 2)
            {
                lastPublishedPose = publishedPose;
                pendingPose = null;
                pendingFrames = 0;
                pendingRepeats = 0;
                return;
            }

            if (publishedPose is not { } pose)
            {
                return;
            }

            var changed = lastPublishedPose is not { } prev
                || prev.Frame != pose.Frame
                || prev.Flip != pose.Flip;

            if (changed)
            {
                if (inMeasured && pendingPose is { } abandoned && !abandoned.Blinking && pendingFrames >= maxAllowedDisplayedFrames && failures.Count < 12)
                {
                    failures.Add(
                        $"step {step} (scene {abandoned.SceneId}): pose ({abandoned.Frame}, flip={abandoned.Flip}, clip={abandoned.ClipName}) never appeared within {pendingFrames} displayed frames (repeats={pendingRepeats}, > {maxAllowedDisplayedFrames}).");
                }

                lastPublishedPose = pose;
                if (sheet.Matches(pixels, pose.Frame, pose.Flip))
                {
                    if (inMeasured)
                    {
                        maxObservedLatency = Math.Max(maxObservedLatency, 1);
                        verifiedTransitions++;
                        verifiedPoses.Add((pose.Frame, pose.Flip));
                    }

                    pendingPose = null;
                    pendingFrames = 0;
                    pendingRepeats = 0;
                }
                else if (maxAllowedDisplayedFrames == 1)
                {
                    if (inMeasured && failures.Count < 12)
                    {
                        failures.Add(
                            $"step {step} (scene {pose.SceneId}): expected pose ({pose.Frame}, flip={pose.Flip}, clip={pose.ClipName}) on the same displayed frame, got {sheet.Describe(pixels)}.");
                    }

                    pendingPose = null;
                    pendingFrames = 0;
                    pendingRepeats = 0;
                }
                else
                {
                    pendingPose = pose;
                    pendingFrames = 1;
                    pendingRepeats = 0;
                }
            }
            else if (pendingPose is { } waiting)
            {
                pendingFrames += vblanks;
                pendingRepeats += repeats;
                if (sheet.Matches(pixels, waiting.Frame, waiting.Flip))
                {
                    if (inMeasured)
                    {
                        maxObservedLatency = Math.Max(maxObservedLatency, pendingFrames);
                        if (pendingFrames > maxAllowedDisplayedFrames && failures.Count < 12)
                        {
                            failures.Add(
                                $"step {step} (scene {waiting.SceneId}, pos=({waiting.PlayerX},{waiting.PlayerY}), cam=({waiting.CamX},{waiting.CamY}), blink={waiting.Blinking}): pose ({waiting.Frame}, flip={waiting.Flip}, clip={waiting.ClipName}) took {pendingFrames} displayed frames (repeats={pendingRepeats}, > {maxAllowedDisplayedFrames}).");
                        }

                        verifiedTransitions++;
                        verifiedPoses.Add((waiting.Frame, waiting.Flip));
                    }

                    pendingPose = null;
                    pendingFrames = 0;
                    pendingRepeats = 0;
                }
            }
            else if (inMeasured && maxAllowedDisplayedFrames == 1 && !sheet.Matches(pixels, pose.Frame, pose.Flip))
            {
                if (failures.Count < 12)
                {
                    failures.Add(
                        $"step {step} (scene {pose.SceneId}): held pose ({pose.Frame}, flip={pose.Flip}, clip={pose.ClipName}) drifted to {sheet.Describe(pixels)}.");
                }
            }
            else if (inMeasured && sheet.Matches(pixels, pose.Frame, pose.Flip))
            {
                verifiedPoses.Add((pose.Frame, pose.Flip));
            }
        }

        public void AssertPassed()
        {
            if (pendingPose is { } finalPending && !finalPending.Blinking && pendingFrames >= maxAllowedDisplayedFrames && failures.Count < 12)
            {
                failures.Add(
                    $"end of script: pose ({finalPending.Frame}, flip={finalPending.Flip}, clip={finalPending.ClipName}) never appeared within {pendingFrames} displayed frames (repeats={pendingRepeats}, > {maxAllowedDisplayedFrames}).");
            }

            Assert.True(
                failures.Count == 0,
                $"{targetName} hero display latency / coherence failures on {ProjectDirectory}/script.json (limit <= {maxAllowedDisplayedFrames} displayed frame(s)):\n  "
                + string.Join("\n  ", failures));
            Assert.True(
                maxObservedLatency >= 1 && maxObservedLatency <= maxAllowedDisplayedFrames,
                $"{targetName}: max observed displayed hero latency was {maxObservedLatency} (expected 1..{maxAllowedDisplayedFrames}).");
            Assert.True(
                verifiedTransitions >= 40,
                $"{targetName}: expected >= 40 verified hero pose transitions, saw {verifiedTransitions}.");
            Assert.True(
                verifiedPoses.Count >= 25,
                $"{targetName}: expected >= 25 distinct visually verified hero poses, saw {verifiedPoses.Count}.");
            Assert.True(
                measuredScenes.Count >= 3,
                $"{targetName}: measured window must cross >= 3 scenes, saw [{string.Join(", ", measuredScenes.Order())}] (history: {string.Join(" -> ", sceneHistory)}; checkpoints: {string.Join(", ", measuredCheckpoints)}; final={finalPose}).");
            Assert.True(
                maxHallFoes >= 4,
                $"{targetName}: Hall must put >= 4 distinct enemies active simultaneously, saw {maxHallFoes}.");
            Assert.True(
                maxHallShots >= 3,
                $"{targetName}: Hall must put >= 3 shots active simultaneously, saw {maxHallShots}.");

            var missingClips = RequiredClips.Where(c => !measuredClips.Contains(c)).ToArray();
            Assert.True(
                missingClips.Length == 0,
                $"{targetName}: measured window missed hero clips [{string.Join(", ", missingClips)}]; saw [{string.Join(", ", measuredClips.Order())}].");
        }
    }
}
