namespace RetroSharp.Cli.Tests;

using System.Diagnostics;
using System.Text.Json;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class CrossTargetCliAcceptanceTests
{
    [Fact]
    public void Cli_rejects_the_retired_z80_target()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        File.WriteAllText(source, "void Main() { }");

        var result = RunCli("--target", "z80", source);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            TargetBuildExecutor.UnknownTargetMessage("z80"),
            result.StandardError,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"target\": \"Z80\"", 11)]
    [InlineData("\"targets\": [\"gb\", \"Z80\"]", 19)]
    public void Unknown_project_target_is_located_before_package_restore(string declaration, int column)
    {
        using var workspace = TemporaryWorkspace();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(project, $$"""
            {
            {{declaration}},
            "sources": ["main.rcs"],
            "packageDependencies": { "Acme.P": "1.0.0" }
            }
            """);

        var result = RunCli("--offline", project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"{project}:2:{column}: error RS3001: Unknown target 'Z80'", result.StandardError);
        Assert.Contains("Supported targets", result.StandardError);
    }

    [Fact]
    public void A_missing_project_library_points_to_its_path()
    {
        using var workspace = TemporaryWorkspace();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"],
            "libraryPaths": ["missing"] }
            """);

        var result = RunCli(project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"{project}:2:18: error RS3401:", result.StandardError);
        Assert.Contains("missing", result.StandardError);
    }

    [Fact]
    public void Cli_requires_an_explicit_cartridge_target()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        File.WriteAllText(source, "void Main() { }");

        var result = RunCli(source);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            ProjectBuildInputResolver.MissingTargetMessage,
            result.StandardError,
            StringComparison.Ordinal);
    }

    // Every name of every target that writes a runtime ABI sidecar.
    public static TheoryData<string> TargetNamesWithRuntimeAbi => new(SupportedTargets.All
        .Where(target => target.WritesRuntimeAbi)
        .SelectMany(target => target.Aliases.Prepend(target.Id)));

    // Every name of every target that writes a debugger symbol sidecar.
    public static TheoryData<string> TargetNamesWithSymbols => new(SupportedTargets.All
        .Where(target => target.WritesSymbols)
        .SelectMany(target => target.Aliases.Prepend(target.Id)));

    // Where each target with a runtime ABI places the first user variable: a per-target contract.
    private static readonly Dictionary<string, int> FirstUserVariableAddress = new(StringComparer.Ordinal)
    {
        ["gb"] = 0xC000,
        ["nes"] = 0x0000,
    };

    [Theory]
    [MemberData(nameof(TargetNamesWithRuntimeAbi))]
    public void Cli_runtime_abi_sidecar_is_bound_to_the_emitted_rom(string name)
    {
        var supported = SupportedTargets.Find(name)!;
        var (target, targetName, extension) = (name, supported.DisplayName, supported.RomExtension);
        var contract = $"retrosharp.{supported.Id}.runtime-abi";
        Assert.True(
            FirstUserVariableAddress.TryGetValue(supported.Id, out var playerAddress),
            $"Target {supported.Id} writes a runtime ABI: add the address of its first user variable to FirstUserVariableAddress.");
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var rom = Path.Combine(workspace.Path, $"probe{extension}");
        var abi = Path.Combine(workspace.Path, "diagnostics", "probe.runtime-abi.json");
        File.WriteAllText(
            source,
            "void Main() { i16 playerX = 0; i16 playerY = 0; }");

        var result = RunCli(
            "--target", target,
            "--out", rom,
            "--runtime-abi-out", abi,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(rom), result.CombinedOutput);
        Assert.True(File.Exists(abi), result.CombinedOutput);
        using var document = JsonDocument.Parse(File.ReadAllText(abi));
        var root = document.RootElement;
        Assert.Equal(contract, root.GetProperty("contract").GetString());
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(rom))),
            root.GetProperty("romSha256").GetString());
        Assert.Equal(
            [("playerX", "i16", playerAddress, 2), ("playerY", "i16", playerAddress + 2, 2)],
            root.GetProperty("userVariables").EnumerateArray().Select(variable => (
                variable.GetProperty("name").GetString(),
                variable.GetProperty("type").GetString(),
                variable.GetProperty("address").GetInt32(),
                variable.GetProperty("size").GetInt32())));
        var constants = root.GetProperty("constants").EnumerateArray().Select(constant => constant.GetProperty("name").GetString()).ToArray();
        Assert.All(
            ["packed camera.Empty", "packed camera.Released", "packed camera.NoSlot", "packed camera.SlotMetadataBytes"],
            name => Assert.Contains(name, constants));
        Assert.Contains(
            $"Wrote {targetName} runtime ABI: {abi}",
            result.StandardError,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sms", "Master System", ".sms")]
    [InlineData("gg", "Game Gear", ".gg")]
    public void Cli_builds_master_system_and_game_gear_roms_with_symbols_and_rejects_runtime_abi(
        string target,
        string displayName,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var rom = Path.Combine(workspace.Path, $"probe{extension}");
        var symbols = Path.Combine(workspace.Path, "probe.sym");
        File.WriteAllText(source, "void Main() { u8 ticks = 0; ticks = ticks + 1; }");

        var result = RunCli("--target", target, "--out", rom, "--symbols-out", symbols, source);
        var withRuntimeAbi = RunCli("--target", target, "--runtime-abi-out", Path.Combine(workspace.Path, "probe.abi.json"), source);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0x8000, File.ReadAllBytes(rom).Length);
        Assert.Contains($"Wrote {displayName} ROM: {rom}", result.StandardError, StringComparison.Ordinal);
        Assert.Contains($"Wrote {displayName} symbols: {symbols}", result.StandardError, StringComparison.Ordinal);
        Assert.Contains(" ticks\n", File.ReadAllText(symbols), StringComparison.Ordinal);
        Assert.Equal(1, withRuntimeAbi.ExitCode);
        Assert.Contains($"not supported for target {target} yet", withRuntimeAbi.StandardError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sms", ".sms")]
    [InlineData("md", ".gen")]
    public void Cli_reports_what_psg_audio_transcoding_loses_as_warnings(string target, string extension)
    {
        using var workspace = TemporaryWorkspace();
        var rom = Path.Combine(workspace.Path, "audio-sfx-priority" + extension);

        var result = RunCli("--target", target, "--out", rom, TestRepository.Path("samples/audio-sfx-priority/audio-sfx-priority.retrosharp.json"));

        Assert.Equal(0, result.ExitCode);
        // A warning about a declared resource sits on its declaration.
        Assert.Matches(@"(?m)^/\S+/main\.rcs:3:1: warning RS2007: RunnerTheme: no SN76489 PSG variant; converted from the NES 2A03 trace", result.StandardError);
        Assert.Matches(@"(?m)^/\S+/main\.rcs:5:1: warning RS2007: DpcmEffect: the NES 2A03 trace 'pull.vgm' plays nothing on the SN76489 PSG and was skipped\.", result.StandardError);
    }

    [Theory]
    [InlineData("gb", "overworld.nes.vgz", "NES 2A03", "Game Boy DMG")]
    [InlineData("nes", "overworld.gb.vgz", "Game Boy DMG", "NES 2A03")]
    public void Cli_reports_cross_target_audio_conversion_warnings_at_the_declaration_on_gb_and_nes(
        string target,
        string variantFile,
        string sourceChip,
        string targetChip)
    {
        using var workspace = TemporaryWorkspace();
        Directory.CreateDirectory(Path.Combine(workspace.Path, "audio"));
        File.Copy(
            TestRepository.File(Path.Combine("samples", "shared", "emberwick", "assets", "music", variantFile)),
            Path.Combine(workspace.Path, "audio", variantFile));
        var source = Path.Combine(workspace.Path, "main.rcs");
        File.WriteAllText(
            source,
            """
            import RetroSharp.Portable2D;

            MusicAsset Theme = Music.Asset("audio/overworld.vgz");
            void Main() { Video.Init(); Audio.Init(); Music.Play(Theme); while (true) { Video.WaitVBlank(); Audio.Update(); } }
            """);

        var result = RunCli("--target", target, "--out", Path.Combine(workspace.Path, $"game.{target}"), source);

        Assert.Equal(0, result.ExitCode);
        Assert.Matches(
            $@"(?m)^/\S+/main\.rcs:3:1: warning RS2007: Theme: no {targetChip} variant; converted from the {sourceChip} trace '{variantFile}'\.",
            result.StandardError);
    }

    [Theory]
    [MemberData(nameof(TargetNamesWithSymbols))]
    public void Cli_symbol_sidecar_is_utf8_creates_directories_and_keeps_rom_bytes(string name)
    {
        var supported = SupportedTargets.Find(name)!;
        var (target, targetName, extension) = (name, supported.DisplayName, supported.RomExtension);
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var baselineRom = Path.Combine(workspace.Path, $"baseline{extension}");
        var rom = Path.Combine(workspace.Path, $"with-symbols{extension}");
        var symbols = Path.Combine(workspace.Path, "diagnostics", "probe.sym");
        File.WriteAllText(source, "void Main() { u8 playerX = 0; }");

        var baseline = RunCli("--target", target, "--out", baselineRom, source);
        var result = RunCli(
            "--target", target,
            "--out", rom,
            "--symbols-out", symbols,
            source);

        Assert.Equal(0, baseline.ExitCode);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(File.ReadAllBytes(baselineRom), File.ReadAllBytes(rom));
        Assert.True(File.Exists(symbols), result.CombinedOutput);
        var symbolBytes = File.ReadAllBytes(symbols);
        Assert.False(symbolBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        var symbolText = File.ReadAllText(symbols);
        Assert.EndsWith("\n", symbolText, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', symbolText);
        Assert.Contains(
            symbolText.Split('\n'),
            line => line.EndsWith(" playerX", StringComparison.Ordinal));
        Assert.Contains($"Wrote {targetName} symbols: {symbols}", result.StandardError, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> SupportedTargetsWithExtension =>
        Rows(SupportedTargets.All.Select(target => (target.Id, target.RomExtension)));

    public static TheoryData<string, string, string> SupportedTargetsWithNameAndExtension =>
        Rows(SupportedTargets.All.Select(target => (target.Id, target.DisplayName, target.RomExtension)));

    private static TheoryData<string, string> Rows(IEnumerable<(string, string)> rows)
    {
        var data = new TheoryData<string, string>();
        foreach (var (first, second) in rows)
        {
            data.Add(first, second);
        }

        return data;
    }

    private static TheoryData<string, string, string> Rows(IEnumerable<(string, string, string)> rows)
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (first, second, third) in rows)
        {
            data.Add(first, second, third);
        }

        return data;
    }

    // Only these targets lay their build report out in segments and price the CPU work per segment. A new target
    // that does so belongs here; one that does not keeps the report's common fields, which every target checks.
    private static readonly string[] TargetsWithSegmentedBuildReports = ["gb", "nes"];

    [Theory]
    [MemberData(nameof(SupportedTargetsWithNameAndExtension))]
    public void Cli_build_report_describes_the_rom_and_keeps_its_bytes(
        string target,
        string targetName,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var baselineRom = Path.Combine(workspace.Path, $"baseline{extension}");
        var rom = Path.Combine(workspace.Path, $"with-report{extension}");
        var report = Path.Combine(workspace.Path, "diagnostics", "probe.build-report.json");
        File.WriteAllText(source, "void Main() { u8 playerX = 0; playerX = playerX + 1; }");

        var baseline = RunCli("--target", target, "--out", baselineRom, source);
        var result = RunCli("--target", target, "--out", rom, "--build-report-out", report, source);

        Assert.Equal(0, baseline.ExitCode);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(File.ReadAllBytes(baselineRom), File.ReadAllBytes(rom));
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var root = json.RootElement;
        Assert.Equal("retrosharp.build-report", root.GetProperty("contract").GetString());
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.Contains(root.GetProperty("codeOwners").EnumerateArray(), range => range.GetProperty("owner").GetString() == "Main");
        Assert.Equal(target, root.GetProperty("target").GetString());
        Assert.Equal(File.ReadAllBytes(rom).Length, root.GetProperty("romSize").GetInt32());
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(rom))),
            root.GetProperty("romSha256").GetString());
        if (TargetsWithSegmentedBuildReports.Contains(target))
        {
            Assert.NotEmpty(root.GetProperty("segments").EnumerateArray());
            Assert.Equal(target, root.GetProperty("cpuWork").GetProperty("target").GetString());
        }

        Assert.Contains($"Wrote {targetName} build report: {report}", result.StandardError, StringComparison.Ordinal);
    }

    // What each function costs (#3748): a function copied at each of three calls reads three copies with their bytes,
    // the copies nested in them included in their bytes and not in their own, and the functions' own bytes with the
    // bytes no function owns are the program's code, as its code owners place it.
    [Theory]
    [MemberData(nameof(AllTargetIds))]
    public void Cli_build_report_prices_each_function_by_its_copies(string target)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var report = Path.Combine(workspace.Path, "probe.build-report.json");
        File.WriteAllText(
            source,
            """
            static class Score
            {
                static u8 points;
                static u8 bonus;
                static inline void Bump() { bonus = bonus + 1; }
                static inline void Add(u8 amount) { points = points + amount; Score.Bump(); }
                static void Reset() { points = 0; bonus = 0; points = points + bonus; bonus = points + 2; }
            }

            void Main() { Score.Add(1); Score.Add(2); Score.Add(3); Score.Reset(); Score.Reset(); Score.Reset(); }
            """);

        var result = RunCli("--target", target, "--out", Path.Combine(workspace.Path, "probe.rom"), "--build-report-out", report, source);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var functions = json.RootElement.GetProperty("functions");
        var rows = functions.GetProperty("byFunction").EnumerateArray().ToArray();
        var add = Assert.Single(rows, row => row.GetProperty("function").GetString() == "Score.Add");
        var bump = Assert.Single(rows, row => row.GetProperty("function").GetString() == "Score.Bump");
        Assert.Equal(3, add.GetProperty("copies").GetInt32());
        Assert.Equal(3, bump.GetProperty("copies").GetInt32());
        Assert.True(add.GetProperty("ownBytes").GetInt32() > 0 && bump.GetProperty("ownBytes").GetInt32() > 0);
        Assert.Equal(add.GetProperty("ownBytes").GetInt32() + bump.GetProperty("bytes").GetInt32(), add.GetProperty("bytes").GetInt32());
        Assert.True(
            json.RootElement.GetProperty("sharedBodies").EnumerateArray().Single(choice => choice.GetProperty("function").GetString() == "Score.Reset").GetProperty("shared").GetBoolean(),
            "Score.Reset no longer has a shared body, so the test does not price one.");
        var reset = Assert.Single(rows, row => row.GetProperty("function").GetString() == "Score.Reset");
        Assert.Equal(1, reset.GetProperty("copies").GetInt32());
        Assert.True(reset.GetProperty("ownBytes").GetInt32() > 0);
        var main = Assert.Single(rows, row => row.GetProperty("function").GetString() == "Main");
        Assert.True(main.GetProperty("ownBytes").GetInt32() > 0, "Main's own code, outside the copies, is Main's");
        Assert.Equal(main.GetProperty("ownBytes").GetInt32() + add.GetProperty("bytes").GetInt32(), main.GetProperty("bytes").GetInt32());
        var codeBytes = json.RootElement.GetProperty("codeOwners").EnumerateArray().Sum(owner => owner.GetProperty("length").GetInt32());
        Assert.Equal(codeBytes, functions.GetProperty("codeBytes").GetInt32());
        Assert.Equal(
            codeBytes,
            rows.Sum(row => row.GetProperty("ownBytes").GetInt32()) + functions.GetProperty("runtimeBytes").GetInt32());
    }

    // The frozen adventure sample's doors (#3750): Door.OnEnter activates the scene a field holds, once in the code of
    // each of the four scenes' trigger layers, whose loops count their objects, while the scenes still collect
    // remembered tiles (#4139 moved the live sample's pickups to sprites). The scenes' memory's hold at a request is
    // one body there, which every activation calls (on NES in a switchable R6 bank since #4573). The Game Gear shares
    // the Master System's backend and decision.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    public void Cli_build_report_holds_the_adventure_samples_scene_memory_in_one_body(string target)
    {
        using var workspace = TemporaryWorkspace();
        var report = Path.Combine(workspace.Path, "emberwick.build-report.json");

        var result = RunCli("--target", target, "--capacity-report", "--out", Path.Combine(workspace.Path, "emberwick.rom"), "--build-report-out", report, TestRepository.Path("benchmarks/emberwick/emberwick.retrosharp.json"));

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var hold = Assert.Single(
            json.RootElement.GetProperty("functions").GetProperty("byFunction").EnumerateArray(),
            row => row.GetProperty("function").GetString() == "__rs_scene_Hold");
        Assert.Equal(1, hold.GetProperty("copies").GetInt32());
        if (target == "nes")
        {
            Assert.DoesNotContain(
                json.RootElement.GetProperty("sharedBodies").EnumerateArray(),
                choice => choice.TryGetProperty("reason", out var reason)
                          && reason.GetString() == RetroSharp.Language.Frontend.SharedBodyChoice.NoRoomForBodies);
            using var capacity = JsonDocument.Parse(result.StandardOutput);
            var fixedHeadroom = capacity.RootElement.GetProperty("fixedRegion").GetProperty("headroomBytes").GetInt32();
            Assert.True(fixedHeadroom >= 1_024, $"Expected >= 1,024 bytes free in fixed-prg on NES benchmarks/emberwick, got {fixedHeadroom}.");
        }
    }

    // The frozen multi-region adventure benchmark (#4574, roadmap #4565): 9 scenes, 26 distinct regional enemy
    // sprite assets, 76-frame single portable hero sheet, zero [target] variants. Verifies per-actor Hero paging,
    // per-scene enemy residency, zero RS1700/RS2010 diagnostics, and every roadmap capacity bound across all four targets.
    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Emberwick_regions_meets_multi_region_scale_bounds(string target)
    {
        using var workspace = TemporaryWorkspace();
        var rom = Path.Combine(workspace.Path, "emberwick-regions.rom");
        var report = Path.Combine(workspace.Path, "emberwick-regions.build-report.json");

        var result = RunCli(
            "--target", target,
            "--capacity-report",
            "--out", rom,
            "--build-report-out", report,
            TestRepository.Path("benchmarks/emberwick-regions/emberwick-regions.retrosharp.json"));

        Assert.True(result.ExitCode == 0, result.StandardError);
        Assert.DoesNotContain("RS1700", result.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("RS2010", result.StandardError, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var sprites = json.RootElement.GetProperty("sprites");
        var assets = sprites.GetProperty("assets").EnumerateArray().ToArray();
        var hero = Assert.Single(assets, a => a.GetProperty("name").GetString() == "Hero");
        Assert.Equal("paged", hero.GetProperty("residency").GetString());

        var villager = Assert.Single(assets, a => a.GetProperty("name").GetString() == "VillagerArt");
        Assert.Equal("scene", villager.GetProperty("residency").GetString());
        var sceneAssets = assets.Where(a => a.GetProperty("residency").GetString() == "scene").ToArray();
        Assert.True(sceneAssets.Length >= 28, $"Expected >= 28 scene-scoped sprite assets (26 enemies + Boss + Villager + pickups) on {target}, got {sceneAssets.Length}.");
        var singleSceneEnemies = sceneAssets.Where(a =>
            a.GetProperty("scenes").GetArrayLength() == 1
            && a.GetProperty("name").GetString() is not ("BossArt" or "VillagerArt")).ToArray();
        Assert.True(singleSceneEnemies.Length >= 26, $"Expected >= 26 distinct single-scene enemy sprite assets on {target}, got {singleSceneEnemies.Length}.");

        using var capacity = JsonDocument.Parse(result.StandardOutput);
        if (target == "gb")
        {
            var fixedFree = capacity.RootElement.GetProperty("resources").EnumerateArray()
                .Single(r => r.GetProperty("name").GetString() == "fixed-bank-helpers")
                .GetProperty("headroom").GetInt32();
            Assert.True(fixedFree >= 512, $"Expected >= 512 bytes free in GB bank 0, got {fixedFree}.");
            Assert.True(json.RootElement.GetProperty("romSize").GetInt32() <= 512 * 1024);
        }
        else if (target == "nes")
        {
            Assert.DoesNotContain(
                json.RootElement.GetProperty("sharedBodies").EnumerateArray(),
                choice => choice.TryGetProperty("reason", out var reason)
                          && reason.GetString() == RetroSharp.Language.Frontend.SharedBodyChoice.NoRoomForBodies);
            var fixedHeadroom = capacity.RootElement.GetProperty("fixedRegion").GetProperty("headroomBytes").GetInt32();
            Assert.True(fixedHeadroom >= 1_024, $"Expected >= 1,024 bytes free in fixed-prg on NES, got {fixedHeadroom}.");
        }
        else
        {
            Assert.True(json.RootElement.GetProperty("romSize").GetInt32() <= 512 * 1024);
        }
    }

    public static TheoryData<string> AllTargetIds => new(SupportedTargets.Ids);

    // These scenarios assume display support, banked memory or software arithmetic loops.
    public static TheoryData<string> SupportedTargetIds => new(SupportedTargets.Ids.Except([SupportedTargets.MegaDrive.Id]));

    // The runtime arithmetic cost table of each target, which the language specification (§5) prints, and the unit
    // its build report names: a per-target contract.
    private static readonly Dictionary<string, (RuntimeArithmeticCostTable Table, string Unit)> RuntimeArithmeticPricing = new(StringComparer.Ordinal)
    {
        ["gb"] = (GameBoyRuntimeArithmeticCosts.Table, "t-cycles"),
        ["nes"] = (NesRuntimeArithmeticCosts.Table, "cpu-cycles"),
        ["sms"] = (MasterSystemRuntimeArithmeticCosts.Table, "t-states"),
        ["gg"] = (MasterSystemRuntimeArithmeticCosts.Table, "t-states"),
    };

    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Cli_build_report_prices_each_runtime_arithmetic_loop_per_function(string target)
    {
        Assert.True(
            RuntimeArithmeticPricing.TryGetValue(target, out var pricing),
            $"Add target {target}'s runtime arithmetic cost table and unit to RuntimeArithmeticPricing.");
        var (prices, unit) = pricing;
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var baselineRom = Path.Combine(workspace.Path, "baseline.rom");
        var rom = Path.Combine(workspace.Path, "with-report.rom");
        var report = Path.Combine(workspace.Path, "probe.build-report.json");
        File.WriteAllText(source, RuntimeArithmeticCostCases.ReportSource);

        var baseline = RunCli("--target", target, "--out", baselineRom, source);
        var result = RunCli("--target", target, "--out", rom, "--build-report-out", report, source);

        Assert.Equal(0, baseline.ExitCode);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(File.ReadAllBytes(baselineRom), File.ReadAllBytes(rom));
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var arithmetic = json.RootElement.GetProperty("runtimeArithmetic");
        Assert.Equal(unit, arithmetic.GetProperty("unit").GetString());
        var functions = arithmetic.GetProperty("functions").EnumerateArray().ToArray();
        Assert.Equal(
            RuntimeArithmeticCostCases.ReportedOperations.Select(function => function.Function),
            functions.Select(function => function.GetProperty("function").GetString()));
        var programCount = 0;
        var programTotal = 0L;
        foreach (var (function, expected) in functions.Zip(RuntimeArithmeticCostCases.ReportedOperations))
        {
            var operations = function.GetProperty("operations").EnumerateArray().ToArray();
            Assert.Equal(
                expected.Operations,
                operations.Select(operation => (
                    operation.GetProperty("operation").GetString()!,
                    operation.GetProperty("operator").GetString()!,
                    operation.GetProperty("count").GetInt32())));
            foreach (var operation in operations)
            {
                var price = prices[RuntimeArithmeticCostCases.Operation(operation.GetProperty("operation").GetString()!)];
                Assert.Equal(price, operation.GetProperty("worstCase").GetInt64());
                Assert.Equal(price * operation.GetProperty("count").GetInt32(), operation.GetProperty("worstCaseTotal").GetInt64());
            }

            var count = expected.Operations.Sum(operation => operation.Count);
            var total = operations.Sum(operation => operation.GetProperty("worstCaseTotal").GetInt64());
            Assert.Equal(count, function.GetProperty("count").GetInt32());
            Assert.Equal(total, function.GetProperty("worstCaseTotal").GetInt64());
            programCount += count;
            programTotal += total;
        }

        Assert.Equal(programCount, arithmetic.GetProperty("count").GetInt32());
        Assert.Equal(programTotal, arithmetic.GetProperty("worstCaseTotal").GetInt64());
        Assert.Contains(
            $"Runtime arithmetic: {programCount} loops, worst case {programTotal.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} {unit} (",
            result.StandardError,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Runtime arithmetic:", baseline.StandardError, StringComparison.Ordinal);
    }

    // Each local the compiler declares on its own is listed where its construct is written, with its size and why: an
    // argument a call reads in place, in a function or in a method two classes declare, and the same argument passed to
    // that method of each class; the index of a struct copy, in the function or in a helper it expands; the index of an
    // element a helper takes by ref, at each of two identical calls; a value converted to a union for a call; and an
    // argument with effects that a helper reads twice, evaluated once; a button the helper's loop would query again
    // (`WaitFor(Input.IsDown(...))`), held as the value at the call; the part of a compound assignment's target that
    // calls something, evaluated once; and the value of a helper computed by statements, the program's own passed as
    // an argument and the SDK's used as an operand; and an argument a helper writes as its own copy
    // (`Zero(hits)`, `Outer(hits)`), held as the value at the call; the index of a ref local and an argument captured
    // inside its block; and the arguments of the cases a union dispatches to, each at the case's own expression, also when a case passes
    // its parameter twice; and a ref local passed twice, each use located at the use; and an argument without effects
    // that a value helper reads twice (`Wide(points[i].X + 1)`), evaluated once where it is first read. Its address is where the compiler
    // placed the local: the Game Boy symbols name a local the compiler declared there.
    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Cli_build_report_lists_each_compiler_storage_slot_at_its_construct(string target)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var report = Path.Combine(workspace.Path, "probe.build-report.json");
        var symbols = Path.Combine(workspace.Path, "probe.sym");
        File.WriteAllText(source, CompilerStorageProbe);
        string[] symbolsOut = target == "gb" ? ["--symbols-out", symbols] : [];

        var result = RunCli(
            ["--target", target, "--out", Path.Combine(workspace.Path, "probe.rom"), "--build-report-out", report, .. symbolsOut, source]);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        // Main holds the fields in turn, so each starts where the one before it ends.
        var slots = json.RootElement.GetProperty("compilerStorage").EnumerateArray().ToList();
        const string Overlap = "value of Camera.AabbOverlaps, computed by its statements before the statement that uses it";
        var tiles = ("Camera.AabbOverlaps", 1, "Camera.AabbTiles(screenX, worldY, width, height, flags)",
            "value of Camera.AabbTiles, computed by its statements before the statement that uses it", (string?)null);
        const string Spill = "needed at or across a call, or out of registers";
        Assert.Equal(
            [
                .. (target == "nes" ? new[] { 2, 1 } : new[] { 2 }).Select(bytes => ("Main", bytes, "expression value", Spill, (string?)null)),
                // The fields of Input, which Portable2D's source declares and the program reads, with no position in it.
                ("Main", 1, "Input.held", "static field 'Input.held', stored for the whole program", null),
                ("Main", 1, "Input.previous", "static field 'Input.previous', stored for the whole program", null),
                ("Main", 8, "Input.holds", "static field 'Input.holds', stored for the whole program", null),
                ("Main", 1, "Camera.AabbOverlaps(px + py, py + 8, 8, 8, 1)", Overlap, "probe.rcs:45:13"),
                ("Main", 2, "px + py", "argument for Camera.AabbOverlaps parameter screenX, which reads it in place, stored once before the call", "probe.rcs:45:33"),
                tiles,
                ("Main", 1, "points[0].X", "index of the struct copy 'points[points[0].X] = p', evaluated once", "probe.rcs:46:16"),
                ("Main", 1, "points[i + 1]", "index of the element passed to 'Bump', fixed for the call", "probe.rcs:47:18"),
                ("Main", 1, "points[i + 1]", "index of the element passed to 'Bump', fixed for the call", "probe.rcs:48:18"),
                ("Main", 1, "points[i + 2]", "index of the element passed to 'Push', fixed for the call", "probe.rcs:48:48"),
                ("Put", 1, "Pick(b.items[1].Y)", "index of the struct copy 'b.items[Pick(b.items[1].Y)] = q', evaluated once", "probe.rcs:15:47"),
                ("Main", 1, "points[i + 3]", "index of the element passed to 'Gear.Nudge', fixed for the call", "probe.rcs:49:41"),
                ("Main", 3, "p", "'Point' converted to the union 'Shape' for Measure parameter shape, built once before the call", "probe.rcs:50:27"),
                ("Hero.Check", 1, "Camera.AabbOverlaps(x + y, y, 8, 8, 1)", Overlap, "probe.rcs:21:46"),
                ("Hero.Check", 2, "x + y", "argument for Camera.AabbOverlaps parameter screenX, which reads it in place, stored once before the call", "probe.rcs:21:66"),
                tiles,
                ("Foe.Check", 1, "Camera.AabbOverlaps(x - y, y, 8, 8, 1)", Overlap, "probe.rcs:22:45"),
                ("Foe.Check", 2, "x - y", "argument for Camera.AabbOverlaps parameter screenX, which reads it in place, stored once before the call", "probe.rcs:22:65"),
                tiles,
                ("Main", 2, "px + py", "argument for Hero.Near parameter y, which reads it in place, stored once before the call", "probe.rcs:53:19"),
                ("Hero.Near", 1, "Camera.AabbOverlaps(y, y, 8, 8, 1)", Overlap, "probe.rcs:21:122"),
                tiles,
                ("Main", 2, "px + py", "argument for Foe.Near parameter y, which reads it in place, stored once before the call", "probe.rcs:54:18"),
                ("Foe.Near", 1, "Camera.AabbOverlaps(y, y, 8, 8, 1)", Overlap, "probe.rcs:22:121"),
                tiles,
                ("Main", 1, "size.Grow()", "value of Grow, computed by its statements before the statement that uses it", "probe.rcs:55:22"),
                ("Main", 1, "rng.Next(4)", "value of Random.Next, computed by its statements before the statement that uses it", "probe.rcs:56:23"),
                ("Main", 1, "Input.IsDown(Button.A)", "argument for WaitFor parameter pressed, held as the value at the call", "probe.rcs:57:17"),
                ("Main", 1, "p.Y", "value of field 'X' in 'p = Point { ... }', read before the target changes", "probe.rcs:59:24"),
                ("Main", 1, "p.X", "value of field 'Y' in 'p = Point { ... }', read before the target changes", "probe.rcs:59:32"),
                ("Main", 1, "points[0].X", "index of the struct initializer 'points[points[0].X] = Point { ... }', evaluated once", "probe.rcs:60:16"),
                ("Main", 1, "size.Grow()", "value of field 'X' in 'p = Point { ... }', read before the target changes", "probe.rcs:61:24"),
                ("Main", 1, "p.X", "value of field 'Y' in 'p = Point { ... }', read before the target changes", "probe.rcs:61:40"),
                ("Main", 2, "Roll(i)", "value of field 'A' in 'phase = Walk { ... }', read before the union changes", "probe.rcs:62:27"),
                ("Main", 1, "size.Grow()", "value of field 'B' in 'phase = Walk { ... }', read before the union changes", "probe.rcs:62:39"),
                ("Main", 1, "points[Slot()].X", "part of the target of 'points[Slot()].X <<= 1', evaluated once", "probe.rcs:63:9"),
                ("Main", 1, "hits", "argument for Zero parameter n, held as the value at the call", "probe.rcs:64:14"),
                ("Tail", 1, "crew[i]", "index of the alias 'other', fixed for its block", "probe.rcs:83:27"),
                ("Tail", 2, "lead.x + px", "argument for Hero.Near parameter y, which reads it in place, stored once before the call", "probe.rcs:87:15"),
                ("Hero.Near", 1, "Camera.AabbOverlaps(y, y, 8, 8, 1)", Overlap, "probe.rcs:21:122"),
                tiles,
                ("Tail", 1, "Camera.AabbOverlaps(x + y, y, 8, 8, 1)", Overlap, "probe.rcs:93:55"),
                ("Tail", 2, "x + y", "argument for Camera.AabbOverlaps parameter screenX, which reads it in place, stored once before the call", "probe.rcs:93:75"),
                tiles,
                ("Tail", 1, "Camera.AabbOverlaps(x - y, y, 8, 8, 1)", Overlap, "probe.rcs:94:54"),
                ("Tail", 2, "x - y", "argument for Camera.AabbOverlaps parameter screenX, which reads it in place, stored once before the call", "probe.rcs:94:74"),
                tiles,
                ("Tail", 1, "1", "argument for Zero parameter n, held as the value at the call", "probe.rcs:89:32"),
                ("Tail", 1, "1", "argument for Zero parameter n, held as the value at the call", "probe.rcs:89:32"),
                ("Tail", 1, "1", "argument for Zero parameter n, held as the value at the call", "probe.rcs:89:32"),
                ("Aliases", 1, "crew[i].X", "index of the alias 'sx', fixed for its block", "probe.rcs:102:21"),
                ("Aliases", 1, "sx", "argument for Zero parameter n, held as the value at the call", "probe.rcs:104:10"),
                ("Aliases", 1, "sx", "argument for Zero parameter n, held as the value at the call", "probe.rcs:105:10"),
                ("Aliases", 1, "sy", "argument for Zero parameter n, held as the value at the call", "probe.rcs:108:10"),
                ("Aliases", 1, "sy", "argument for Zero parameter n, held as the value at the call", "probe.rcs:109:10"),
                ("Outer", 1, "hits", "argument for Zero parameter n, held as the value at the call", "probe.rcs:65:15"),
            ],
            slots.OrderByDescending(slot => slot.GetProperty("reason").GetString() == Spill)
                .ThenByDescending(slot => slot.GetProperty("reason").GetString() == Spill ? slot.GetProperty("bytes").GetInt32() : 0)
                .Select(slot => (
                slot.GetProperty("function").GetString(),
                slot.GetProperty("bytes").GetInt32(),
                slot.GetProperty("construct").GetString(),
                slot.GetProperty("reason").GetString(),
                slot.TryGetProperty("position", out var position) ? position.GetString() : null)));
        if (symbolsOut.Length > 0)
        {
            var compilerLocals = File.ReadAllLines(symbols).Where(line => line.Contains('$')).ToList();
            Assert.All(
                slots.Where(slot => slot.TryGetProperty("position", out _)),
                slot => Assert.Contains(compilerLocals, line => line.StartsWith($"{slot.GetProperty("address").GetInt32():X4} ", StringComparison.Ordinal)));
        }
    }

    // A static field the program names is storage the compiler reserves for the whole program, so the report lists
    // each one with its name and size, an array, a struct or a union as a whole, from where it starts (a union's tag,
    // which its layout lists after the payload). One of an empty struct, or an array of them, takes no byte, so it builds and is not listed.
    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Cli_build_report_lists_each_static_field_with_its_size(string target)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "fields.rcs");
        var report = Path.Combine(workspace.Path, "fields.build-report.json");
        File.WriteAllText(source, """
            struct Vec { u8 x; u8 y; }
            struct Path { Vec points[2]; u8 count; }
            struct Count { u8 n; }
            union Shape(Vec, Count);
            static class Score
            {
                static u16 total = 1000;
                static Vec pos;
                static u8 history[4];
                static Vec trail[3];
                static Shape shape;
                static Shape shapes[2];
                static Path path;
                static Empty none;
                static Empty nones[2];
            }
            struct Empty { }
            void Main()
            {
                Score.total += 1;
                Score.pos.x = 1;
                Score.history[1] = 2;
                Score.trail[2].y = 3;
                Count count = { n: 1 };
                Score.shape = count;
                Score.shapes[1] = count;
                Score.path.count = 1;
                Empty empty;
                Score.none = empty;
                Score.nones[1] = empty;
                while (true) { }
            }
            """);

        var result = RunCli(["--target", target, "--out", Path.Combine(workspace.Path, "fields.rom"), "--build-report-out", report, source]);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(
            [
                (2, "static field 'Score.total', stored for the whole program", "fields.rcs:7:5"),
                (2, "static field 'Score.pos', stored for the whole program", "fields.rcs:8:5"),
                (4, "static field 'Score.history', stored for the whole program", "fields.rcs:9:5"),
                (6, "static field 'Score.trail', stored for the whole program", "fields.rcs:10:5"),
                (3, "static field 'Score.shape', stored for the whole program", "fields.rcs:11:5"),
                (6, "static field 'Score.shapes', stored for the whole program", "fields.rcs:12:5"),
                (5, "static field 'Score.path', stored for the whole program", "fields.rcs:13:5"),
            ],
            json.RootElement.GetProperty("compilerStorage").EnumerateArray().Select(slot => (
                slot.GetProperty("bytes").GetInt32(),
                slot.GetProperty("reason").GetString(),
                slot.GetProperty("position").GetString())));
        // Within each user RAM region, Main places the fields in declaration order without gaps:
        // scalars share user-locals while arrays (and Path, whose first field is an array) share user-storage.
        var slots = json.RootElement.GetProperty("compilerStorage").EnumerateArray()
            .Select(slot => (Address: slot.GetProperty("address").GetInt32(), Bytes: slot.GetProperty("bytes").GetInt32()))
            .ToList();
        Assert.Equal(slots[0].Address + slots[0].Bytes, slots[1].Address); // Score.total -> Score.pos in user-locals
        Assert.Equal(slots[1].Address + slots[1].Bytes, slots[4].Address); // Score.pos -> Score.shape in user-locals
        Assert.Equal(slots[2].Address + slots[2].Bytes, slots[3].Address); // Score.history -> Score.trail in user-storage
        Assert.Equal(slots[3].Address + slots[3].Bytes, slots[5].Address); // Score.trail -> Score.shapes in user-storage
        Assert.Equal(slots[5].Address + slots[5].Bytes, slots[6].Address); // Score.shapes -> Score.path.points in user-storage
        Assert.True(slots[2].Address > slots[4].Address + slots[4].Bytes);
    }

    // A text sink's one instance is storage the compiler reserves for the whole program, at the sink's declaration, and a
    // hole that may have effects is stored once before the sink starts, at the hole (#1224).
    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Cli_build_report_lists_a_text_sinks_instance_and_each_hole_it_stores(string target)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "text.rcs");
        var report = Path.Combine(workspace.Path, "text.build-report.json");
        File.WriteAllText(source, """
            [text_sink] struct Line
            {
                u8 column; u8 written;
                void Begin() { written = 0; }
                void Text(string text) { written += 1; }
                void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { written += (u8)value; }
            }
            static class Out { static u8 shown; static void Print(Line text) { shown = text.written; } }
            u8 Roll() { return 3; }
            void Main()
            {
                Out.Print($"HP {Roll()}");
                u8 hp = Roll();
                Out.Print($"HP {hp}");
                while (true) { }
            }
            """);

        var result = RunCli(["--target", target, "--out", Path.Combine(workspace.Path, "text.rom"), "--build-report-out", report, source]);

        Assert.True(result.ExitCode == 0, result.StandardError);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(
            [
                (1, "static field 'Out.shown', stored for the whole program", "text.rcs:8:20"),
                (2, "the one instance of the text sink 'Line', which every text passed to it is written through", "text.rcs:1:20"),
                (1, "evaluated once before a text sink writes the text it is passed with", "text.rcs:12:21"),
            ],
            json.RootElement.GetProperty("compilerStorage").EnumerateArray().Select(slot => (
                slot.GetProperty("bytes").GetInt32(),
                slot.GetProperty("reason").GetString(),
                slot.GetProperty("position").GetString())));
    }

    private const string CompilerStorageProbe = """
        import RetroSharp.Portable2D;

        struct Point { u8 X; u8 Y; }
        struct Bag { Point items[4]; }
        struct Span { u8 W; }
        union Shape(Point, Span);
        struct Holder { Point p; }
        struct Walk { u16 A; u8 B; }
        struct Fly { u8 Wing; }
        union Phase(Walk, Fly);
        u16 Roll(u16 n) { return n + 400; } u8 Slot() { return 2; }

        inline void Bump(ref Point point) { point.X += 1; }
        inline u8 Pick(u8 v) { u8 k = v + 1; return k; }
        inline void Put(ref Bag b, Point q) { b.items[Pick(b.items[1].Y)] = q; }
        void Measure(ref Span size, Shape shape)
        {
            switch (shape) { case Point point { size.W = point.X; } case Span span { size.W = span.W; } }
        }

        struct Hero { i16 x; void Check(i16 y) { if (Camera.AabbOverlaps(x + y, y, 8, 8, 1)) { x = 0; } } void Near(i16 y) { if (Camera.AabbOverlaps(y, y, 8, 8, 1)) { x = 2; } } void Push(ref Point q) { q.X += 1; } }
        struct Foe { i16 x; void Check(i16 y) { if (Camera.AabbOverlaps(x - y, y, 8, 8, 1)) { x = 1; } } void Near(i16 y) { if (Camera.AabbOverlaps(y, y, 8, 8, 1)) { x = 3; } } }

        void Main()
        {
            Video.Init();
            Scene.Column(0, 0, 4, 0);
            Scene.Map(1, 11, 1);
            Camera.Init(1, 11, 1);
            Point points[4];
            Bag bag;
            Point p = { X: 3, Y: 4 };
            Hero hero;
            Foe foe;
            u8 i = 0;
            Span size;
            i16 px = 1;
            i16 py = 2;
            u8 hits = 0;
            Random rng;
            Holder holder;
            Phase phase;
            while (true)
            {
                if (Camera.AabbOverlaps(px + py, py + 8, 8, 8, 1)) { hits = hits + 1; }
                points[points[0].X] = p;
                Bump(ref points[i + 1]);
                Bump(ref points[i + 1]); hero.Push(ref points[i + 2]);
                Put(ref bag, p); Gear.Nudge(ref points[i + 3]);
                Measure(ref size, p);
                hero.Check(3);
                foe.Check(4);
                hero.Near(px + py);
                foe.Near(px + py);
                hits = Twice(size.Grow());
                hits = hits + rng.Next(4);
                WaitFor(Input.IsDown(Button.A));
                holder.p = Point { X: p.Y, Y: p.X };
                p = Point { X: p.Y, Y: p.X };
                points[points[0].X] = Point { X: 6 };
                p = Point { X: size.Grow(), Y: p.X };
                phase = Walk { A: Roll(i), B: size.Grow() };
                points[Slot()].X <<= 1;
                Zero(hits); Tail(px); Aliases();
                Outer(hits); hits = Wide(points[i].X + 1);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }

        inline u8 Grow(this Span span) { span.W += 1; return span.W; }
        inline u8 Twice(u8 v) { return v + v; }
        inline void Zero(u8 n) { n = 0; }
        inline void Outer(u8 n) { Zero(n); }
        inline void WaitFor(bool pressed) { while (!pressed) { Video.WaitVBlank(); Input.Poll(); } }

        void Tail(i16 px)
        {
            Point crew[4];
            Hero squad[2];
            Mover mover;
            u8 i = 0;
            ref Point other = ref crew[i];
            i = Slot();
            other.X = 4;
            ref Hero lead = ref squad[i];
            lead.Near(lead.x + px);
            mover = Walk2 { x: 3 };
            mover.Show(px); mover.Poke(1);
        }

        interface IMover { void Show(i16 y); void Poke(u8 y); }
        struct Walk2 : IMover { i16 x; void Show(i16 y) { if (Camera.AabbOverlaps(x + y, y, 8, 8, 1)) { x = 0; } } void Poke(u8 y) { Zero(y); Zero(y); } }
        struct Fly2 : IMover { i16 x; void Show(i16 y) { if (Camera.AabbOverlaps(x - y, y, 8, 8, 1)) { x = 1; } } void Poke(u8 y) { Zero(y); } }
        union Mover(Walk2, Fly2) : IMover;
        static class Gear { static void Nudge(ref Point q) { q.X += 1; } }

        void Aliases()
        {
            Point crew[4];
            u8 i = 0;
            ref u8 sx = ref crew[i].X;
            i = Slot();
            Zero(sx);
            Zero(sx);
            u8 j = 0;
            ref u8 sy = ref crew[j].Y;
            Zero(sy);
            Zero(sy);
        }

        inline u8 Wide(u8 v) => v + v;
        """;

    [Fact]
    public void Cli_build_report_rejects_multi_target_projects()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        var report = Path.Combine(workspace.Path, "probe.build-report.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "targets": [ "gb", "nes" ],
              "outputs": {
                "gb": "probe.gb",
                "nes": "probe.nes"
              },
              "sources": [ "probe.rcs" ]
            }
            """);

        var result = RunCli("--build-report-out", report, project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            "--build-report-out can only be used with a single target.",
            result.StandardError,
            StringComparison.Ordinal);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public void Cli_symbol_sidecar_rejects_multi_target_projects()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        var symbols = Path.Combine(workspace.Path, "probe.sym");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "targets": [ "gb", "nes" ],
              "outputs": {
                "gb": "probe.gb",
                "nes": "probe.nes"
              },
              "sources": [ "probe.rcs" ]
            }
            """);

        var result = RunCli("--symbols-out", symbols, project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            "--symbols-out can only be used with a single target.",
            result.StandardError,
            StringComparison.Ordinal);
        Assert.False(File.Exists(symbols));
    }

    [Fact]
    public void Cli_symbol_sidecar_rejects_world_budget_reports()
    {
        using var workspace = TemporaryWorkspace();
        var symbols = Path.Combine(workspace.Path, "probe.sym");

        var result = RunCli(
            "--target", "gb",
            "--world-budget-report",
            "--symbols-out", symbols,
            TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj"));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            "--world-budget-report inspects a scene without building and cannot be combined with --symbols-out.",
            result.StandardError,
            StringComparison.Ordinal);
        Assert.False(File.Exists(symbols));
    }

    [Fact]
    public void Cli_game_boy_capacity_report_writes_json_to_stdout_without_changing_the_rom()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var quiet = Path.Combine(workspace.Path, "quiet.gb");
        var reported = Path.Combine(workspace.Path, "reported.gb");
        File.WriteAllText(source, "void Main() { i16 playerX = 0; u8 tick = 0; tick = tick + 1; }");

        var normal = RunCli("--target", "gb", "--out", quiet, source);
        var withReport = RunCli("--target", "gb", "--capacity-report", "--out", reported, source);

        Assert.Equal(0, normal.ExitCode);
        Assert.Equal(string.Empty, normal.StandardOutput);
        Assert.Equal(0, withReport.ExitCode);
        Assert.Equal(File.ReadAllBytes(quiet), File.ReadAllBytes(reported));
        Assert.Contains($"Wrote Game Boy ROM: {reported}", withReport.StandardError, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(withReport.StandardOutput);
        var root = json.RootElement;
        Assert.Equal("retrosharp.gb-capacity/v1", root.GetProperty("schema").GetString());
        Assert.Equal("gb", root.GetProperty("target").GetString());
        AssertLocalsAddUp(root);
        var program = root.GetProperty("program");
        Assert.True(program.GetProperty("headroomBytes").GetInt32() > 0);
        Assert.Equal(
            program.GetProperty("programBytes").GetInt32() + program.GetProperty("headroomBytes").GetInt32(),
            program.GetProperty("capacityBytes").GetInt32());
        Assert.NotEmpty(root.GetProperty("banks").EnumerateArray());
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.DoesNotContain("warning RS", withReport.StandardError, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> TargetsWithCapacityReport =>
        Rows(SupportedTargets.All.Where(target => target.SupportsCapacityReport).Select(target => (target.Id, target.DisplayName)));

    [Theory]
    [MemberData(nameof(TargetsWithCapacityReport))]
    public void Cli_capacity_report_on_a_locals_overflow_fails_and_names_the_exhausted_resource(
        string target,
        string targetName)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var rom = Path.Combine(workspace.Path, $"probe.{target}");
        // Inside a block scope, live locals are temporaries and stay in user-locals on every target.
        File.WriteAllText(source, "void Main() { { u8 a[200]; u8 b[200]; a[0] = 1; b[0] = 1; } }");

        var result = RunCli("--target", target, "--capacity-report", "--out", rom, source);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StandardOutput);
        Assert.False(File.Exists(rom));
        Assert.Contains($"{targetName} user-locals is exhausted", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("but its capacity is ", result.StandardError, StringComparison.Ordinal);
        Assert.Contains("user-storage holds", result.StandardError, StringComparison.Ordinal);

        Assert.Contains("No capacity report: the build failed.", result.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("cpu", result.StandardError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cli_capacity_report_writes_json_to_stdout_without_changing_the_rom()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var quiet = Path.Combine(workspace.Path, "quiet.nes");
        var reported = Path.Combine(workspace.Path, "reported.nes");
        File.WriteAllText(source, "void Main() { i16 playerX = 0; u8 tick = 0; tick = tick + 1; }");

        var normal = RunCli("--target", "nes", "--out", quiet, source);
        var withReport = RunCli("--target", "nes", "--capacity-report", "--out", reported, source);

        Assert.Equal(0, normal.ExitCode);
        Assert.Equal(string.Empty, normal.StandardOutput);
        Assert.Equal(0, withReport.ExitCode);
        Assert.Equal(File.ReadAllBytes(quiet), File.ReadAllBytes(reported));
        Assert.Contains($"Wrote NES ROM: {reported}", withReport.StandardError, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(withReport.StandardOutput);
        var root = json.RootElement;
        Assert.Equal("retrosharp.nes-capacity/v1", root.GetProperty("schema").GetString());
        Assert.Equal("nes", root.GetProperty("target").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("selectedProfile").GetString()));
        var fixedRegion = root.GetProperty("fixedRegion");
        Assert.True(fixedRegion.GetProperty("headroomBytes").GetInt32() > 0);
        Assert.Equal(
            fixedRegion.GetProperty("usedBytes").GetInt32() + fixedRegion.GetProperty("headroomBytes").GetInt32(),
            fixedRegion.GetProperty("capacityBytes").GetInt32());

        AssertLocalsAddUp(root);

        // A program this small is nowhere near its region, so the build stays quiet.
        Assert.Empty(root.GetProperty("warnings").EnumerateArray());
        Assert.DoesNotContain("warning RS", withReport.StandardError, StringComparison.Ordinal);
    }

    private static void AssertLocalsAddUp(JsonElement root)
    {
        var locals = root.GetProperty("locals");
        Assert.True(locals.GetProperty("usedBytes").GetInt32() >= 3, "the probe declares three bytes of locals");
        Assert.Equal(
            locals.GetProperty("usedBytes").GetInt32() + locals.GetProperty("headroomBytes").GetInt32(),
            locals.GetProperty("capacityBytes").GetInt32());
        Assert.Contains(
            root.GetProperty("resources").EnumerateArray(),
            resource => resource.GetProperty("name").GetString() == "user-locals");
    }

    public static TheoryData<string, string> MasterSystemProfiles => new() { { "sms", "Master System" }, { "gg", "Game Gear" } };

    [Theory]
    [MemberData(nameof(MasterSystemProfiles))]
    public void Cli_master_system_capacity_report_lists_the_actor_pools_without_changing_the_rom(
        string target,
        string targetName)
    {
        using var workspace = TemporaryWorkspace();
        var source = TestRepository.File("samples/actor-slots-spawn/spawns.rcs");
        var quiet = Path.Combine(workspace.Path, $"quiet.{target}");
        var reported = Path.Combine(workspace.Path, $"reported.{target}");

        var normal = RunCli("--target", target, "--out", quiet, source);
        var withReport = RunCli("--target", target, "--capacity-report", "--out", reported, source);

        Assert.True(normal.ExitCode == 0, normal.StandardError);
        Assert.Equal(string.Empty, normal.StandardOutput);
        Assert.True(withReport.ExitCode == 0, withReport.StandardError);
        Assert.Equal(File.ReadAllBytes(quiet), File.ReadAllBytes(reported));
        Assert.Contains($"Wrote {targetName} ROM: {reported}", withReport.StandardError, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(withReport.StandardOutput);
        var root = json.RootElement;
        Assert.Equal("retrosharp.sms-capacity/v1", root.GetProperty("schema").GetString());
        Assert.Equal(target, root.GetProperty("target").GetString());
        AssertLocalsAddUp(root);
        var userStorage = root.GetProperty("userStorage");
        Assert.Equal(
            userStorage.GetProperty("usedBytes").GetInt32() + userStorage.GetProperty("headroomBytes").GetInt32(),
            userStorage.GetProperty("capacityBytes").GetInt32());
        Assert.Contains(
            root.GetProperty("resources").EnumerateArray(),
            resource => resource.GetProperty("name").GetString() == "user-storage");
        var breakdown = userStorage.GetProperty("breakdown");
        var pool = Assert.Single(breakdown.GetProperty("pools").EnumerateArray());
        Assert.Equal("ActorSlots pool", pool.GetProperty("group").GetString());
        Assert.Equal("game.enemies", pool.GetProperty("name").GetString());
        Assert.Equal(4, pool.GetProperty("slots").GetInt32());
        Assert.Equal(
            userStorage.GetProperty("headroomBytes").GetInt32(),
            breakdown.GetProperty("freeBytes").GetInt32());
    }

    [Fact]
    public void Cli_error_for_a_pool_too_large_for_the_reserve_names_the_pool()
    {
        using var workspace = TemporaryWorkspace();
        // 36 pools of 22 slots (8,748 bytes) exceed both NES's 8 KiB PRG-RAM user-storage (#4234) and Game Gear's WRAM user-storage.
        var poolsSource = Path.Combine(workspace.Path, "pools.rcs");
        var pools = string.Join("\n", Enumerable.Range(0, 36).Select(index => $"    ActorSlots<Crate, 22> pool{index};"));
        var touches = string.Join("\n", Enumerable.Range(0, 36).Select(index => $"    pool{index}.slots[0].x = 1;"));
        File.WriteAllText(poolsSource, $$"""
            import RetroSharp.Portable2D;
            struct Crate : IActor {
                i16 x; i16 y; i16 vx; i16 vy; u8 frame; u8 timer; bool live;
                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }
            void Main() {
            {{pools}}
            {{touches}}
                u8 done = 1;
            }
            """);

        foreach (var (target, targetName) in new[] { ("nes", "NES"), ("gg", "Game Gear") })
        {
            var result = RunCli("--target", target, "--capacity-report", "--out", Path.Combine(workspace.Path, $"pools.{target}"), poolsSource);

            Assert.Equal(1, result.ExitCode);
            Assert.Equal(string.Empty, result.StandardOutput);
            Assert.Contains($"{targetName} user-storage is exhausted", result.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("needs at least", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("bytes to free;", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("user-locals holds", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("ActorSlots pool 'pool", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("No capacity report: the build failed.", result.StandardError, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Cli_capacity_report_rejects_world_budget_reports()
    {
        var result = RunCli(
            "--target", "nes",
            "--world-budget-report",
            "--capacity-report",
            TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj"));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(
            "--world-budget-report inspects a scene without building and cannot be combined with --capacity-report.",
            result.StandardError,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_world_budget_report_is_explicit_deterministic_json_and_default_output_is_byte_compatible()
    {
        using var workspace = TemporaryWorkspace();
        var source = TestRepository.File("samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs");
        var map = TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj");
        var rom = Path.Combine(workspace.Path, "cross-target-2d-scroll.gb");

        var normal = RunCli("--target", "gb", "--out", rom, source);

        Assert.Equal(0, normal.ExitCode);
        Assert.Equal(string.Empty, normal.StandardOutput);
        Assert.Equal($"Wrote Game Boy ROM: {rom}{Environment.NewLine}", normal.StandardError);

        var nesRom = Path.Combine(workspace.Path, "cross-target-2d-scroll.nes");
        var normalNes = RunCli("--target", "nes", "--out", nesRom, source);

        Assert.Equal(0, normalNes.ExitCode);
        Assert.Equal(string.Empty, normalNes.StandardOutput);
        Assert.Equal($"Wrote NES ROM: {nesRom}{Environment.NewLine}", normalNes.StandardError);

        var first = RunCli("--target", "gb", "--world-budget-report", map);
        var second = RunCli("--target", "gb", "--world-budget-report", map);

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(string.Empty, first.StandardError);
        Assert.Equal(first.StandardOutput, second.StandardOutput);
        using var json = JsonDocument.Parse(first.StandardOutput);
        var root = json.RootElement;
        Assert.Equal("retrosharp.world-budget/v1", root.GetProperty("schema").GetString());
        Assert.Equal("gb", root.GetProperty("target").GetString());
        Assert.Equal(50, root.GetProperty("world").GetProperty("hardwareWidth").GetInt32());
        Assert.Equal(60, root.GetProperty("world").GetProperty("hardwareHeight").GetInt32());
        Assert.True(root.GetProperty("pack").GetProperty("totalBytes").GetInt32() > 0);
        Assert.Equal(
            new[] { "addressing", "rom-prg", "chr-tile-count", "staging-ram", "vblank" },
            root.GetProperty("diagnostics").EnumerateArray()
                .Select(item => item.GetProperty("category").GetString()));
    }

    [Theory]
    [InlineData("gb", 7_187, 3_000, 3_000, 5_362, 770, 3_120, 86, 298, 554, 8_192, 21, 0)]
    [InlineData("nes", 7_205, 3_000, 3_000, 7_924, 3_120, 3_120, 90, 408, 616, 2_048, 40, 12)]
    public void Cli_world_budget_report_uses_real_small_and_full_stage1_packs(
        string target,
        int smallPackBytes,
        int smallVisualStoredBytes,
        int smallCollisionStoredBytes,
        int stage1PackBytes,
        int stage1VisualStoredBytes,
        int stage1CollisionStoredBytes,
        int stage1BackgroundTileBudget,
        int stage1StagingBytes,
        int stagingLimitBytes,
        int physicalRamCapacityBytes,
        int tileWrites,
        int attributeWrites)
    {
        var small = RunCli(
            "--target",
            target,
            "--world-budget-report",
            TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj"));
        var smallSecond = RunCli(
            "--target",
            target,
            "--world-budget-report",
            TestRepository.File("samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj"));

        Assert.Equal(0, small.ExitCode);
        Assert.Equal(string.Empty, small.StandardError);
        Assert.Equal(small.StandardOutput, smallSecond.StandardOutput);
        using var smallJson = JsonDocument.Parse(small.StandardOutput);
        Assert.Equal(smallPackBytes, smallJson.RootElement.GetProperty("pack").GetProperty("totalBytes").GetInt32());
        Assert.Equal(smallVisualStoredBytes, smallJson.RootElement.GetProperty("pack").GetProperty("visualStoredBytes").GetInt32());
        Assert.Equal(smallCollisionStoredBytes, smallJson.RootElement.GetProperty("pack").GetProperty("collisionStoredBytes").GetInt32());
        AssertWorldPackAccounting(smallJson.RootElement, target == "nes" ? 2 : 1);

        using var stage1Workspace = CreateNormalizedFullStage1();
        var stage1 = RunCli(
            "--target",
            target,
            "--world-budget-report",
            Path.Combine(stage1Workspace.Path, "stage1.normalized.tmx"));
        var stage1Second = RunCli(
            "--target",
            target,
            "--world-budget-report",
            Path.Combine(stage1Workspace.Path, "stage1.normalized.tmx"));

        Assert.Equal(0, stage1.ExitCode);
        Assert.Equal(string.Empty, stage1.StandardError);
        Assert.Equal(stage1.StandardOutput, stage1Second.StandardOutput);
        using var stage1Json = JsonDocument.Parse(stage1.StandardOutput);
        var root = stage1Json.RootElement;
        Assert.Equal(156, root.GetProperty("world").GetProperty("sourceWidth").GetInt32());
        Assert.Equal(20, root.GetProperty("world").GetProperty("sourceHeight").GetInt32());
        Assert.Equal(312, root.GetProperty("world").GetProperty("hardwareWidth").GetInt32());
        Assert.Equal(40, root.GetProperty("world").GetProperty("hardwareHeight").GetInt32());
        Assert.Equal(12_480, root.GetProperty("world").GetProperty("hardwareCells").GetInt32());
        Assert.Equal(3_120, root.GetProperty("world").GetProperty("metatilePlacements").GetInt32());
        Assert.Equal(53, root.GetProperty("world").GetProperty("uniqueVisualMetatiles").GetInt32());
        Assert.Equal(60, root.GetProperty("world").GetProperty("chunks").GetInt32());
        Assert.Equal(stage1PackBytes, root.GetProperty("pack").GetProperty("totalBytes").GetInt32());
        Assert.Equal(
            (stage1VisualStoredBytes, stage1CollisionStoredBytes),
            (root.GetProperty("pack").GetProperty("visualStoredBytes").GetInt32(),
             root.GetProperty("pack").GetProperty("collisionStoredBytes").GetInt32()));
        AssertWorldPackAccounting(root, target == "nes" ? 2 : 1);
        var generatedBackgroundTiles = root.GetProperty("targetTiles").GetProperty("generatedBackgroundTiles").GetInt32();
        Assert.InRange(generatedBackgroundTiles, 1, stage1BackgroundTileBudget);
        Assert.Equal(stage1StagingBytes, root.GetProperty("stagingRam").GetProperty("usedBytes").GetInt32());
        Assert.Equal(stagingLimitBytes, root.GetProperty("stagingRam").GetProperty("limitBytes").GetInt32());
        Assert.Equal(physicalRamCapacityBytes, root.GetProperty("stagingRam").GetProperty("physicalRamCapacityBytes").GetInt32());
        var stagingDiagnostic = Assert.Single(
            root.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("category").GetString() == "staging-ram");
        Assert.Equal("worldpack-v1-staging-maximum", stagingDiagnostic.GetProperty("profile").GetString());
        // Usage is the per-frame commit this world demands; the limit is what the target's edge
        // commit can publish. They are separate numbers, so the category can actually overflow.
        Assert.Equal(tileWrites, root.GetProperty("vblank").GetProperty("tileWritesUsed").GetInt32());
        Assert.Equal(attributeWrites, root.GetProperty("vblank").GetProperty("attributeWritesUsed").GetInt32());
        Assert.True(
            root.GetProperty("vblank").GetProperty("tileWritesUsed").GetInt32()
            <= root.GetProperty("vblank").GetProperty("tileWriteLimit").GetInt32());
        Assert.True(
            root.GetProperty("vblank").GetProperty("attributeWritesUsed").GetInt32()
            <= root.GetProperty("vblank").GetProperty("attributeWriteLimit").GetInt32());
        Assert.True(root.GetProperty("cartridge").GetProperty("romPrgBytesUsed").GetInt32() > 0);
        Assert.True(root.GetProperty("cartridge").GetProperty("requiredBanks").GetInt32() > 0);
        Assert.Contains(
            target == "nes" ? "nes-mmc3-tvrom-v1-accepted-future" : "gb-simple-mbc1-current",
            root.GetProperty("acceptedProfiles").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("selectedProfile").ValueKind);

        if (target == "nes")
        {
            var tiles = root.GetProperty("targetTiles");
            Assert.Equal(16_384, tiles.GetProperty("acceptedFuturePhysicalChrCapacityBytes").GetInt32());
            Assert.Equal(8_192, tiles.GetProperty("currentPhysicalChrCapacityBytes").GetInt32());
            Assert.Equal(8_192, tiles.GetProperty("residentChrByteLimit").GetInt32());
            Assert.Equal(256, tiles.GetProperty("tileIndexLimit").GetInt32());
            var profiles = root.GetProperty("profileRequirements").EnumerateArray().ToArray();
            var current = Assert.Single(profiles, profile => profile.GetProperty("name").GetString() == "nes-mapper-0-current");
            var future = Assert.Single(profiles, profile => profile.GetProperty("name").GetString() == "nes-mmc3-tvrom-v1-accepted-future");
            Assert.True(current.GetProperty("implementedByCurrentCompiler").GetBoolean());
            Assert.Equal(32_768, current.GetProperty("bankBytes").GetInt32());
            Assert.False(future.GetProperty("implementedByCurrentCompiler").GetBoolean());
            Assert.Equal(8_192, future.GetProperty("bankBytes").GetInt32());
            Assert.Equal(65_536, future.GetProperty("romPrgAllocationBytes").GetInt32());
            Assert.Equal(16_384, future.GetProperty("physicalChrCapacityBytes").GetInt32());
            Assert.Equal(8_192, future.GetProperty("residentChrByteLimit").GetInt32());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty("cartridge").GetProperty("allocatedRomBytes").ValueKind);
        }

        var chrDiagnostic = Assert.Single(
            root.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("category").GetString() == "chr-tile-count");
        // Game Boy patterns follow the blank tile 0; NES keeps its built-in tiles 1-5 first.
        var firstGeneratedTile = target == "gb" ? 1 : 6;
        Assert.Equal(firstGeneratedTile + generatedBackgroundTiles, chrDiagnostic.GetProperty("usage").GetProperty("tileIndexes").GetInt32());
        Assert.Equal((firstGeneratedTile + generatedBackgroundTiles) * 16, chrDiagnostic.GetProperty("usage").GetProperty("residentChrBytes").GetInt32());
        Assert.Equal(256, chrDiagnostic.GetProperty("limit").GetProperty("tileIndexes").GetInt32());
    }

    private static void AssertWorldPackAccounting(JsonElement root, int targetCellStride)
    {
        var world = root.GetProperty("world");
        var pack = root.GetProperty("pack");
        var metatileCells = world.GetProperty("metatileWidth").GetInt32()
            * world.GetProperty("metatileHeight").GetInt32();
        var metadataBytes = WorldPackDescriptor.V1HeaderBytes
            + world.GetProperty("collisionProfiles").GetInt32() * metatileCells
            + world.GetProperty("uniqueVisualMetatiles").GetInt32() * metatileCells * targetCellStride
            + world.GetProperty("chunks").GetInt32() * WorldPackDescriptor.V1DirectoryEntryBytes;
        var visualStoredBytes = pack.GetProperty("visualStoredBytes").GetInt32();
        var collisionStoredBytes = pack.GetProperty("collisionStoredBytes").GetInt32();

        Assert.Equal(world.GetProperty("metatilePlacements").GetInt32(), collisionStoredBytes);
        Assert.Equal(metadataBytes + visualStoredBytes + collisionStoredBytes, pack.GetProperty("totalBytes").GetInt32());
    }

    [Fact]
    public void Cli_host_composes_the_portable2d_input_descriptor_with_its_default_library()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "input-poll.rcs");
        var output = Path.Combine(workspace.Path, "input-poll.gb");
        File.WriteAllText(source, "import RetroSharp.Portable2D; void Main() { Input.Poll(); }");

        var hosted = RunCli("--target", "gb", "--out", output, source);

        Assert.Equal(0, hosted.ExitCode);
        Assert.True(File.Exists(output), hosted.CombinedOutput);

        var optedOut = RunCli(
            "--target", "gb",
            "--no-default-libraries",
            "--lib-path", TestRepository.Path("sdk/RetroSharp.Portable2D"),
            "--out", Path.Combine(workspace.Path, "input-poll-no-default.gb"),
            source);

        Assert.NotEqual(0, optedOut.ExitCode);
        Assert.Contains("Function '__rs_game_Init' called in function 'Game.Run' is not declared", optedOut.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Targets_command_prints_every_supported_target_with_its_extension_and_sidecars_as_json()
    {
        // tools/roms/build_all.py and the tools built on it read this answer instead of keeping a list of their own.
        var result = RunCli("targets");

        Assert.Equal(0, result.ExitCode);
        var printed = JsonDocument.Parse(result.StandardOutput).RootElement.EnumerateArray()
            .Select(target => (
                target.GetProperty("id").GetString(),
                target.GetProperty("romExtension").GetString(),
                target.GetProperty("writesRuntimeAbi").GetBoolean(),
                target.GetProperty("writesSymbols").GetBoolean()));
        Assert.Equal(
            SupportedTargets.All.Select(target => ((string?)target.Id, (string?)target.RomExtension, target.WritesRuntimeAbi, target.WritesSymbols)),
            printed);
    }

    [Fact]
    public void Cli_builds_game_boy_rom_with_platformer2d_plugin_path()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "ground-probe.rcs");
        var outputPath = Path.Combine(workspace.Path, "ground-probe.gb");
        File.WriteAllText(
            sourcePath,
            """
            import RetroSharp.Platformer2D;

            void Main()
            {
                Platformer.GroundProbe();
            }
            """);

        var result = RunCli(
            "--target", "gb",
            "--sdk-plugin-path", Platformer2DPluginAssemblyPath(workspace.Path),
            "--out", outputPath,
            sourcePath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_process_builds_game_boy_rom_with_an_unreferenced_sdk_plugin_assembly()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "dynamic-plugin.rcs");
        var outputPath = Path.Combine(workspace.Path, "dynamic-plugin.gb");
        File.WriteAllText(
            sourcePath,
            """
            import RetroSharp.TestPlugin;

            void Main()
            {
                TestPlugin.Ping();
            }
            """);
        var pluginPath = Path.GetRelativePath(TestRepository.Root(), TestPluginFixtureAssemblyPath(workspace.Path));
        var cliAssemblyPath = Path.Combine(AppContext.BaseDirectory, "RetroSharp.Cli.dll");
        Assert.True(File.Exists(cliAssemblyPath), $"CLI assembly '{cliAssemblyPath}' does not exist.");

        var result = RunProcess(
            "dotnet",
            cliAssemblyPath,
            "--target", "gb",
            "--sdk-plugin-path", pluginPath,
            "--out", outputPath,
            sourcePath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains(
            "--sdk-plugin-path loads trusted code into the compiler process",
            result.StandardError,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_process_builds_game_boy_rom_with_the_platformer2d_plugin_path()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "ground-probe.rcs");
        var outputPath = Path.Combine(workspace.Path, "ground-probe.gb");
        File.WriteAllText(
            sourcePath,
            """
            import RetroSharp.Platformer2D;

            void Main()
            {
                Platformer.GroundProbe();
            }
            """);
        var cliAssemblyPath = Path.Combine(AppContext.BaseDirectory, "RetroSharp.Cli.dll");
        Assert.True(File.Exists(cliAssemblyPath), $"CLI assembly '{cliAssemblyPath}' does not exist.");

        var result = RunProcess(
            "dotnet",
            cliAssemblyPath,
            "--target", "gb",
            "--sdk-plugin-path", Platformer2DPluginAssemblyPath(workspace.Path),
            "--out", outputPath,
            sourcePath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_process_reports_platformer2d_plugin_feature_unsupported_on_nes_with_nonzero_exit_code()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "ground-probe.rcs");
        var outputPath = Path.Combine(workspace.Path, "ground-probe.nes");
        File.WriteAllText(
            sourcePath,
            """
            import RetroSharp.Platformer2D;

            void Main()
            {
                Platformer.GroundProbe();
            }
            """);

        var cliAssemblyPath = Path.Combine(AppContext.BaseDirectory, "RetroSharp.Cli.dll");
        Assert.True(File.Exists(cliAssemblyPath), $"CLI assembly '{cliAssemblyPath}' does not exist.");

        var result = RunProcess(
            "dotnet",
            cliAssemblyPath,
            "--target", "nes",
            "--sdk-plugin-path", Platformer2DPluginAssemblyPath(workspace.Path),
            "--out", outputPath,
            sourcePath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains(
            "Target 'nes' does not support SDK plugin feature 'RetroSharp.Platformer2D.GroundProbe'",
            result.CombinedOutput,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_project_builds_game_boy_rom_with_platformer2d_plugin_path()
    {
        using var workspace = TemporaryWorkspace();
        File.WriteAllText(
            Path.Combine(workspace.Path, "ground-probe.rcs"),
            """
            import RetroSharp.Platformer2D;

            void Main()
            {
                Platformer.GroundProbe();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "ground-probe.retrosharp.json");
        File.WriteAllText(
            projectPath,
            """
            {
                "target": "gb",
                "sources": ["ground-probe.rcs"],
                "output": "ground-probe.gb"
            }
            """);

        var outputPath = Path.Combine(workspace.Path, "ground-probe.gb");
        var result = RunCli(
            "--target", "gb",
            "--sdk-plugin-path", Platformer2DPluginAssemblyPath(workspace.Path),
            "--out", outputPath,
            projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_build_accepts_sdk_plugin_path_from_the_command_line()
    {
        using var workspace = TemporaryWorkspace();
        File.WriteAllText(
            Path.Combine(workspace.Path, "dynamic-plugin.rcs"),
            """
            import RetroSharp.TestPlugin;

            void Main()
            {
                TestPlugin.Ping();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "dynamic-plugin.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "dynamic-plugin.gb");
        File.WriteAllText(
            projectPath,
            """
            {
                "target": "gb",
                "sources": ["dynamic-plugin.rcs"],
                "output": "dynamic-plugin.gb"
            }
            """);

        var result = RunCli(
            "--sdk-plugin-path", TestPluginFixtureAssemblyPath(workspace.Path),
            "--out", outputPath,
            projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_reports_plugin_path_failure_before_source_compilation_without_a_stack_trace()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "invalid-source.rcs");
        var outputPath = Path.Combine(workspace.Path, "invalid-source.gb");
        var missingPluginPath = Path.Combine(workspace.Path, "missing-plugin.dll");
        File.WriteAllText(sourcePath, "this source must not be parsed");

        var result = RunCli(
            "--target", "gb",
            "--sdk-plugin-path", missingPluginPath,
            "--out", outputPath,
            sourcePath);

        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains(
            $"SDK plugin path '{missingPluginPath}' does not exist.",
            result.StandardError,
            StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_builds_game_boy_rom_with_local_library_manifest_from_lib_path()
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "lib");
        WriteLibraryPackage(
            libraryRoot,
            "acme-wait",
            "Acme.Wait",
            "wait.rcs",
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void acme_vblank_wait();

            [target("nes")]
            [intrinsic("vblank_wait")]
            extern void acme_vblank_wait();

            static class AcmeWait
            {
                static inline void Tick()
                {
                    acme_vblank_wait();
                }
            }
            """,
            "gb",
            "nes");
        var sourcePath = Path.Combine(workspace.Path, "use-acme.rcs");
        File.WriteAllText(
            sourcePath,
            """
            import Acme.Wait;

            void Main() {
                AcmeWait.Tick();
            }
            """);
        var outputPath = Path.Combine(workspace.Path, "use-acme.gb");

        var result = RunCli("--target", "gb", "--lib-path", libraryRoot, "--out", outputPath, sourcePath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_builds_game_boy_rom_with_physical_namespace_library_manifest_from_lib_path()
    {
        using var workspace = TemporaryWorkspace();
        var packageDirectory = Path.Combine(workspace.Path, "lib", "acme-motion");
        var sourceRoot = Path.Combine(packageDirectory, "src");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "player"));
        Directory.CreateDirectory(Path.Combine(sourceRoot, "camera"));
        File.WriteAllText(
            Path.Combine(sourceRoot, "player", "rules.rcs"),
            """
            static class Rules
            {
                const Start = 1;
                const u8 Steps[] = [4, 5, 6, 7];
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceRoot, "camera", "rules.rcs"),
            """
            static class Rules
            {
                const Start = 2;
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceRoot, "api.rcs"),
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void acme_motion_vblank_wait();

            static class Tables { const u8 Steps[] = [1, 2, 3]; }

            static class MotionApi
            {
                static inline void Tick()
                {
                    const playerStart = Player.Rules.Start;
                    const cameraStart = Camera.Rules.Start;
                    acme_motion_vblank_wait();
                }
            }
            """);
        File.WriteAllText(
            Path.Combine(packageDirectory, "retrosharp-library.json"),
            """
            {
              "import": "Acme.Motion",
              "rootNamespace": "Acme.Motion",
              "sourceRoot": "src",
              "namespaceMode": "physical",
              "sources": [
                "src/player/rules.rcs",
                "src/camera/rules.rcs",
                "src/api.rcs"
              ],
              "targets": [ "gb" ]
            }
            """);
        var sourcePath = Path.Combine(workspace.Path, "use-acme-motion.rcs");
        File.WriteAllText(
            sourcePath,
            """
            import Acme.Motion;

            u8 Twice(this u8 v) => v + v;

            void Main() {
                const playerStart = Player.Rules.Start;
                const cameraStart = Camera.Rules.Start;
                // A library's const array, of a root class and of a namespaced one, is read by countof and by an
                // indexed receiver call as by an index.
                u8 i = Tables.Steps[1];
                u8 rootCount = countof(Tables.Steps);
                u8 rootTwice = Tables.Steps[i].Twice();
                u8 nestedCount = countof(Player.Rules.Steps);
                u8 nestedTwice = Player.Rules.Steps[i].Twice();
                MotionApi.Tick();
            }
            """);
        var outputPath = Path.Combine(workspace.Path, "use-acme-motion.gb");

        var result = RunCli("--target", "gb", "--lib-path", Path.Combine(workspace.Path, "lib"), "--out", outputPath, sourcePath);

        Assert.True(result.ExitCode == 0, result.CombinedOutput);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_reports_missing_library_path_with_nonzero_exit_code()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        var missingLibraryPath = Path.Combine(workspace.Path, "missing-lib");
        var outputPath = Path.Combine(workspace.Path, "main.gb");
        File.WriteAllText(
            sourcePath,
            """
            void Main() {
            }
            """);

        var result = RunCli("--target", "gb", "--lib-path", missingLibraryPath, "--out", outputPath, sourcePath);

        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains($"Library path '{missingLibraryPath}' does not exist.", result.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_builds_game_boy_rom_from_retrosharp_project_file()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "Program.rcs"),
            """
            void Main() {
                Startup.Wait();
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "Startup.rcs"),
            """
            static class Startup
            {
                static inline void Wait()
                {
                    Video.WaitVBlank();
                }
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "libraries": [
                "RetroSharp.Portable2D"
              ],
              "sources": [
                "src/Program.rcs",
                "src/Startup.rcs"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains($"Wrote Game Boy ROM: {outputPath}", result.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_builds_all_declared_project_targets_to_declared_outputs()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "main.rcs"),
            """
            void Main() {
                Video.WaitVBlank();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var gameBoyOutput = Path.Combine(workspace.Path, "bin", "runner.gb");
        var nesOutput = Path.Combine(workspace.Path, "bin", "runner.nes");
        File.WriteAllText(
            projectPath,
            """
            {
              "targets": [ "gb", "nes" ],
              "outputs": {
                "gb": "bin/runner.gb",
                "nes": "bin/runner.nes"
              },
              "libraries": [
                "RetroSharp.Portable2D"
              ],
              "sources": [
                "src/main.rcs"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(gameBoyOutput), result.CombinedOutput);
        Assert.True(File.Exists(nesOutput), result.CombinedOutput);
        // Each target's output is named at its final path, not at the path it was staged at until every target built.
        var lines = result.CombinedOutput.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains($"Wrote Game Boy ROM: {gameBoyOutput}", lines);
        Assert.Contains($"Wrote NES ROM: {nesOutput}", lines);
    }

    [Fact]
    public void Cli_builds_a_neutral_project_immutable_table_on_both_targets_without_a_plugin()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        var dataPath = Path.Combine(workspace.Path, "numbers.json");
        var projectPath = Path.Combine(workspace.Path, "neutral.retrosharp.json");
        var gameBoyOutput = Path.Combine(workspace.Path, "neutral.gb");
        var nesOutput = Path.Combine(workspace.Path, "neutral.nes");
        File.WriteAllText(sourcePath, File.ReadAllText(TestRepository.File("validation/fixtures/immutable-data-neutral/main.rcs")));
        File.WriteAllText(dataPath, File.ReadAllText(TestRepository.File("validation/fixtures/immutable-data-neutral/data.json")));
        File.WriteAllText(
            projectPath,
            """
            {
              "targets": ["gb", "nes"],
              "outputs": { "gb": "neutral.gb", "nes": "neutral.nes" },
              "sources": ["main.rcs"],
              "immutableData": [{ "name": "signals", "path": "numbers.json" }]
            }
            """);

        var result = RunCli(projectPath);

        Assert.True(result.ExitCode == 0, result.CombinedOutput);
        Assert.True(File.Exists(gameBoyOutput), result.CombinedOutput);
        Assert.True(File.Exists(nesOutput), result.CombinedOutput);
        Assert.DoesNotContain("plugin", result.CombinedOutput, StringComparison.OrdinalIgnoreCase);
        var firstGameBoy = File.ReadAllBytes(gameBoyOutput);
        var firstNes = File.ReadAllBytes(nesOutput);
        File.WriteAllText(dataPath, File.ReadAllText(dataPath).Replace("X..", "XX.", StringComparison.Ordinal));
        var edited = RunCli(projectPath);
        Assert.True(edited.ExitCode == 0, edited.CombinedOutput);
        Assert.NotEqual(firstGameBoy, File.ReadAllBytes(gameBoyOutput));
        Assert.NotEqual(firstNes, File.ReadAllBytes(nesOutput));
    }

    [Fact]
    public void Cli_carries_project_resource_identity_to_frontend_importer_resolution()
    {
        using var workspace = TemporaryWorkspace();
        var sourcePath = Path.Combine(workspace.Path, "main.rcs");
        var assetDirectory = Path.Combine(workspace.Path, "assets");
        var assetPath = Path.Combine(assetDirectory, "levels.sok");
        var projectPath = Path.Combine(workspace.Path, "push-box.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "push-box.gb");
        Directory.CreateDirectory(assetDirectory);
        File.WriteAllText(sourcePath, "void Main() { }");
        File.WriteAllText(assetPath, "; level: probe");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "push-box.gb",
              "sources": [ "main.rcs" ],
              "resources": [
                {
                  "name": "levels",
                  "importer": "RetroSharp.PushBox.Levels",
                  "path": "assets/levels.sok"
                }
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(File.Exists(outputPath), result.CombinedOutput);
        Assert.Contains($"{projectPath}:8:19: error RS3001:", result.CombinedOutput);
        Assert.Contains(
            $"SDK plugin asset 'levels' declared at 'assets/levels.sok' (resolved to '{Path.GetFullPath(assetPath)}') failed: " +
            "No SDK plugin asset importer is registered for resource 'RetroSharp.PushBox.Levels'.",
            result.CombinedOutput,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_project_physical_namespaces_follow_source_folders()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "player"));
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "camera"));
        File.WriteAllText(
            Path.Combine(sourceDirectory, "player", "rules.rcs"),
            """
            static class Rules
            {
                const Start = 1;
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "camera", "rules.rcs"),
            """
            static class Rules
            {
                const Start = 2;
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "main.rcs"),
            """
            void Main() {
                const playerStart = Player.Rules.Start;
                const cameraStart = Camera.Rules.Start;
                Video.WaitVBlank();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "rootNamespace": "Game",
              "sourceRoot": "src",
              "namespaceMode": "physical",
              "libraries": [
                "RetroSharp.Portable2D"
              ],
              "sources": [
                "src/player/rules.rcs",
                "src/camera/rules.rcs",
                "src/main.rcs"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_file_accepts_root_qualified_physical_namespace_types_and_static_calls()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "player"));
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "frame"));
        File.WriteAllText(
            Path.Combine(sourceDirectory, "player", "state.rcs"),
            """
            struct PlayerState
            {
                u8 x;

                inline void Reset()
                {
                    x = 0;
                }
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "frame", "presenter.rcs"),
            """
            inline void PresentFrame(Runner.Player.PlayerState player)
            {
                Video.WaitVBlank();
            }

            static class FramePresenter
            {
                static inline void Present(Runner.Player.PlayerState player)
                {
                    PresentFrame(player);
                }
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "main.rcs"),
            """
            void Main() {
                Runner.Player.PlayerState player;
                player.Reset();
                Runner.Frame.PresentFrame(player);
                Runner.Frame.FramePresenter.Present(player);
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "rootNamespace": "Runner",
              "sourceRoot": "src",
              "namespaceMode": "physical",
              "libraries": [
                "RetroSharp.Portable2D"
              ],
              "sources": [
                "src/player/state.rcs",
                "src/frame/presenter.rcs",
                "src/main.rcs"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.True(result.ExitCode == 0, result.CombinedOutput);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_file_accepts_physical_namespace_usings()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "player"));
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "frame"));
        File.WriteAllText(
            Path.Combine(sourceDirectory, "player", "state.rcs"),
            """
            struct PlayerState
            {
                u8 x;

                inline void Reset()
                {
                    x = 0;
                }
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "frame", "presenter.rcs"),
            """
            using Runner.Player;

            inline void PresentFrame(PlayerState player)
            {
                Video.WaitVBlank();
            }

            static class FramePresenter
            {
                static inline void Present(PlayerState player)
                {
                    PresentFrame(player);
                }
            }
            """);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "main.rcs"),
            """
            using Runner.Player;
            using Runner.Frame;

            void Main() {
                PlayerState player;
                player.Reset();
                PresentFrame(player);
                FramePresenter.Present(player);
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "rootNamespace": "Runner",
              "sourceRoot": "src",
              "namespaceMode": "physical",
              "libraries": [
                "RetroSharp.Portable2D"
              ],
              "sources": [
                "src/player/state.rcs",
                "src/frame/presenter.rcs",
                "src/main.rcs"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.True(result.ExitCode == 0, result.CombinedOutput);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_file_uses_declared_library_paths()
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "lib");
        WriteLibraryPackage(
            libraryRoot,
            "acme-wait",
            "Acme.Wait",
            "wait.rcs",
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void acme_vblank_wait();

            static class AcmeWait
            {
                static inline void Tick()
                {
                    acme_vblank_wait();
                }
            }
            """,
            "gb");
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "Program.rcs"),
            """
            import Acme.Wait;

            void Main() {
                AcmeWait.Tick();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "sources": [
                "src/Program.rcs"
              ],
              "libraryPaths": [
                "lib"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_file_loads_manifest_libraries()
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "lib");
        WriteLibraryPackage(
            libraryRoot,
            "acme-wait",
            "Acme.Wait",
            "wait.rcs",
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void acme_vblank_wait();

            static class AcmeWait
            {
                static inline void Tick()
                {
                    acme_vblank_wait();
                }
            }
            """,
            "gb");
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "Program.rcs"),
            """
            void Main() {
                AcmeWait.Tick();
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        var outputPath = Path.Combine(workspace.Path, "bin", "runner.gb");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "output": "bin/runner.gb",
              "sources": [
                "src/Program.rcs"
              ],
              "libraryPaths": [
                "lib"
              ],
              "libraries": [
                "Acme.Wait"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(outputPath), result.CombinedOutput);
    }

    [Fact]
    public void Cli_project_file_rejects_unknown_manifest_library()
    {
        using var workspace = TemporaryWorkspace();
        var sourceDirectory = Path.Combine(workspace.Path, "src");
        Directory.CreateDirectory(sourceDirectory);
        File.WriteAllText(
            Path.Combine(sourceDirectory, "Program.rcs"),
            """
            void Main() {
            }
            """);
        var projectPath = Path.Combine(workspace.Path, "runner.retrosharp.json");
        File.WriteAllText(
            projectPath,
            """
            {
              "target": "gb",
              "sources": [
                "src/Program.rcs"
              ],
              "libraries": [
                "Acme.Missing"
              ]
            }
            """);

        var result = RunCli(projectPath);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("runner.retrosharp.json:7:5: error RS3410: Unknown import 'Acme.Missing'.", result.CombinedOutput, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Isolated_cli_process_without_sdk_or_ancestors_compiles_language_only_when_opted_out(
        string target,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var cliPath = CopyCliWithoutSdk(workspace.Path);
        var source = Path.Combine(workspace.Path, "language-only.rcs");
        var output = Path.Combine(workspace.Path, "language-only" + extension);
        File.WriteAllText(source, "void Main() { }");

        var result = RunProcessInDirectory(
            workspace.Path,
            "dotnet",
            cliPath,
            "--target", target,
            "--no-default-libraries",
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Isolated_cli_process_reports_missing_bundle_before_resolving_portable2d_import(
        string target,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var cliPath = CopyCliWithoutSdk(workspace.Path);
        var source = Path.Combine(workspace.Path, "portable2d.rcs");
        var output = Path.Combine(workspace.Path, "portable2d" + extension);
        File.WriteAllText(source, "import RetroSharp.Portable2D; void Main() { Video.WaitVBlank(); }");

        var result = RunProcessInDirectory(
            workspace.Path,
            "dotnet",
            cliPath,
            "--target", target,
            "--out", output,
            source);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("The CLI bundled Portable2D SDK plugin was not found at", result.CombinedOutput, StringComparison.Ordinal);
        Assert.Contains("--no-default-libraries to opt out of Portable2D", result.CombinedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("Unknown import 'RetroSharp.Portable2D'.", result.CombinedOutput, StringComparison.Ordinal);
        Assert.False(File.Exists(output));

        var optedOut = RunProcessInDirectory(
            workspace.Path,
            "dotnet",
            cliPath,
            "--target", target,
            "--no-default-libraries",
            "--out", output,
            source);

        Assert.Equal(1, optedOut.ExitCode);
        Assert.Contains("Unknown import 'RetroSharp.Portable2D'.", optedOut.CombinedOutput, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Isolated_cli_process_compiles_an_explicit_external_source_only_library(
        string target,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var cliPath = CopyCliWithoutSdk(workspace.Path);
        var libraryRoot = Path.Combine(workspace.Path, "external");
        WriteLibraryPackage(
            libraryRoot,
            "acme",
            "Acme.External",
            "api.rcs",
            "static class Acme { static inline void Tick() { } }",
            [.. SupportedTargets.Ids]);
        var source = Path.Combine(workspace.Path, "external.rcs");
        var output = Path.Combine(workspace.Path, "external" + extension);
        File.WriteAllText(source, "import Acme.External; void Main() { Acme.Tick(); }");

        var result = RunProcessInDirectory(
            workspace.Path,
            "dotnet",
            cliPath,
            "--target", target,
            "--no-default-libraries",
            "--lib-path", libraryRoot,
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Cli_rejects_an_explicit_portable2d_package_that_collides_with_the_default_bundle(
        string target,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "libraries");
        WriteLibraryPackage(
            libraryRoot,
            "replacement",
            "RetroSharp.Portable2D",
            "replacement.rcs",
            "static class Replacement { static inline void Tick() { } }",
            [.. SupportedTargets.Ids]);
        var source = Path.Combine(workspace.Path, "replacement.rcs");
        var output = Path.Combine(workspace.Path, "replacement" + extension);
        File.WriteAllText(source, "import RetroSharp.Portable2D; void Main() { Replacement.Tick(); }");

        var result = RunCli("--target", target, "--lib-path", libraryRoot, "--out", output, source);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("error RS3404: Bundled SDK 'RetroSharp.Portable2D' has a partial local override", result.CombinedOutput, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Cli_opt_out_replaces_portable2d_with_an_explicit_package_for_each_target(
        string target,
        string extension)
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "libraries");
        WriteLibraryPackage(
            libraryRoot,
            "replacement",
            "RetroSharp.Portable2D",
            "replacement.rcs",
            "static class Replacement { static inline void Tick() { } }",
            [.. SupportedTargets.Ids]);
        var source = Path.Combine(workspace.Path, "replacement.rcs");
        var output = Path.Combine(workspace.Path, "replacement" + extension);
        File.WriteAllText(source, "import RetroSharp.Portable2D; void Main() { Replacement.Tick(); }");

        var result = RunCli(
            "--target", target,
            "--no-default-libraries",
            "--lib-path", libraryRoot,
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Fact]
    public void Cli_rejects_distinct_explicit_packages_with_the_same_import_id_deterministically()
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "libraries");
        WriteLibraryPackage(libraryRoot, "first", "Acme.Conflict", "api.rcs", "struct First { }", "gb");
        WriteLibraryPackage(libraryRoot, "second", "Acme.Conflict", "api.rcs", "struct Second { }", "gb");
        var source = Path.Combine(workspace.Path, "conflict.rcs");
        File.WriteAllText(source, "import Acme.Conflict; void Main() { }");

        var result = RunCli("--target", "gb", "--no-default-libraries", "--lib-path", libraryRoot, source);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("error RS3404: Library import 'Acme.Conflict' is supplied by both", result.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_deduplicates_repeated_canonical_library_manifest_paths()
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "libraries");
        WriteLibraryPackage(
            libraryRoot,
            "acme",
            "Acme.Deduplicated",
            "api.rcs",
            "static class Acme { static inline void Tick() { } }",
            "gb");
        var packageDirectory = Path.Combine(libraryRoot, "acme");
        var source = Path.Combine(workspace.Path, "deduplicated.rcs");
        var output = Path.Combine(workspace.Path, "deduplicated.gb");
        File.WriteAllText(source, "import Acme.Deduplicated; void Main() { Acme.Tick(); }");

        var result = RunCli(
            "--target", "gb",
            "--no-default-libraries",
            "--lib-path", libraryRoot,
            "--lib-path", Path.Combine(packageDirectory, ".", "retrosharp-library.json"),
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Fact]
    public void Isolated_cli_process_keeps_an_explicit_plugin_when_default_libraries_are_opted_out()
    {
        using var workspace = TemporaryWorkspace();
        var cliPath = CopyCliWithoutSdk(workspace.Path);
        var source = Path.Combine(workspace.Path, "plugin.rcs");
        var output = Path.Combine(workspace.Path, "plugin.gb");
        File.WriteAllText(source, "import RetroSharp.TestPlugin; void Main() { TestPlugin.Ping(); }");

        var result = RunProcessInDirectory(
            workspace.Path,
            "dotnet",
            cliPath,
            "--target", "gb",
            "--no-default-libraries",
            "--sdk-plugin-path", TestPluginFixtureAssemblyPath(workspace.Path),
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Cli_source_opt_out_compiles_an_explicit_custom_library_without_the_bundle(string target, string extension)
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "lib");
        WriteLibraryPackage(
            libraryRoot,
            "acme",
            "Acme.Empty",
            "api.rcs",
            "static class Acme { static inline void Tick() { } }",
            [.. SupportedTargets.Ids]);
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var output = Path.Combine(workspace.Path, "probe" + extension);
        File.WriteAllText(source, "import Acme.Empty; void Main() { Acme.Tick(); }");

        var result = RunCli(
            "--target", target,
            "--no-default-libraries",
            "--lib-path", libraryRoot,
            "--out", output,
            source);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    [Theory]
    [MemberData(nameof(SupportedTargetsWithExtension))]
    public void Cli_project_opt_out_composes_only_manifest_libraries(string target, string extension)
    {
        using var workspace = TemporaryWorkspace();
        var libraryRoot = Path.Combine(workspace.Path, "lib");
        WriteLibraryPackage(
            libraryRoot,
            "acme",
            "Acme.Empty",
            "api.rcs",
            "static class Acme { static inline void Tick() { } }",
            [.. SupportedTargets.Ids]);
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        var output = Path.Combine(workspace.Path, "probe" + extension);
        File.WriteAllText(source, "void Main() { Acme.Tick(); }");
        File.WriteAllText(
            project,
            $$"""
              {
                "target": "{{target}}",
                "output": "probe{{extension}}",
                "sources": [ "probe.rcs" ],
                "libraryPaths": [ "lib" ],
                "libraries": [ "Acme.Empty" ]
              }
              """);

        var result = RunCli("--no-default-libraries", project);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(output), result.CombinedOutput);
    }

    private static CliResult RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = RetroSharp.Cli.CliRunner.Run(args, stdout, stderr);
        return new CliResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    private static string TestPluginFixtureAssemblyPath(string workspace)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "RetroSharp.Sdk.Plugin.TestFixture.dll");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Test SDK plugin fixture '{path}' does not exist.");
        }

        return SdkPluginPackageFixture.Stage(workspace, path, "RetroSharp.TestPlugin", "1.0.0-test",
            "RetroSharp.Sdk.Plugin.TestFixture.TestSdkPluginEntryPoint");
    }

    private static string Platformer2DPluginAssemblyPath(string workspace)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "RetroSharp.Sdk.Plugins.Platformer2D.dll");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Platformer2D SDK plugin '{path}' does not exist.");
        }

        return SdkPluginPackageFixture.Stage(workspace, path, "RetroSharp.Platformer2D", "0.1.0",
            "RetroSharp.Sdk.Plugins.Platformer2D.Platformer2DPluginEntryPoint");
    }

    private static CliResult RunProcess(string fileName, params string[] args)
    {
        return RunProcessInDirectory(TestRepository.Root(), fileName, args);
    }

    private static CliResult RunProcessInDirectory(string workingDirectory, string fileName, params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new CliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string CopyCliWithoutSdk(string workspace)
    {
        var appDirectory = Path.Combine(workspace, "isolated-cli");
        Directory.CreateDirectory(appDirectory);
        foreach (var sourcePath in Directory.GetFiles(AppContext.BaseDirectory))
        {
            File.Copy(sourcePath, Path.Combine(appDirectory, Path.GetFileName(sourcePath)), overwrite: true);
        }

        Assert.False(Directory.Exists(Path.Combine(appDirectory, "sdk")));
        for (var directory = new DirectoryInfo(appDirectory); directory is not null; directory = directory.Parent)
        {
            Assert.False(Directory.Exists(Path.Combine(directory.FullName, "sdk")));
        }

        var cliPath = Path.Combine(appDirectory, "RetroSharp.Cli.dll");
        Assert.True(File.Exists(cliPath), $"CLI assembly '{cliPath}' does not exist.");
        return cliPath;
    }

    private static TemporaryDirectory TemporaryWorkspace()
    {
        var path = Path.Combine(Path.GetTempPath(), "retrosharp-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return new TemporaryDirectory(path);
    }

    private static TemporaryDirectory CreateNormalizedFullStage1()
    {
        var workspace = TemporaryWorkspace();
        File.Copy(
            TestRepository.File("validation/fixtures/full-stage1-v1/assets/stage1.tmx"),
            Path.Combine(workspace.Path, "stage1.normalized.tmx"));
        File.Copy(TestRepository.File("validation/fixtures/full-stage1-v1/assets/stage1.tsx"), Path.Combine(workspace.Path, "stage1.tsx"));
        File.Copy(TestRepository.File("validation/fixtures/full-stage1-v1/assets/stage1.png"), Path.Combine(workspace.Path, "stage1.png"));
        return workspace;
    }

    private static void WriteLibraryPackage(
        string libraryRoot,
        string packageDirectoryName,
        string importPath,
        string sourceName,
        string source,
        params string[] targets)
    {
        var packageDirectory = Path.Combine(libraryRoot, packageDirectoryName);
        Directory.CreateDirectory(packageDirectory);
        var targetList = string.Join(", ", targets.Select(target => "\"" + target + "\""));
        File.WriteAllText(
            Path.Combine(packageDirectory, "retrosharp-library.json"),
            $$"""
              {
                "import": "{{importPath}}",
                "sources": [ "{{sourceName}}" ],
                "targets": [ {{targetList}} ]
              }
              """);
        File.WriteAllText(Path.Combine(packageDirectory, sourceName), source);
    }

    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => $"{StandardOutput}{StandardError}";
    }

    private sealed class TemporaryDirectory(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
