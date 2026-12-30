namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Game Boy capacity report is diagnostic, so these tests assert relationships rather than
/// sizes: the program's bank placement adds up to the program the linker placed, and the runtime
/// multiply costs program bytes rather than locals. What every target's report shows is in
/// <see cref="ProgramCapacityReportTests"/>. No byte count of a generated artifact is pinned.
/// </summary>
public sealed class GameBoyCapacityReportTests : ProgramCapacityReportTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    private protected override int CodeBytesPerClearedByte => ActorSlotsEmptyingCases.GameBoyCodeBytesPerClearedByte;

    internal override ProgramCapacityReading Program(string source, string? directory = null)
    {
        var build = Compile(source, directory);
        var report = GameBoyCapacityReportProjection.Create(build);
        return new(
            new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings, report.FastLocals),
            report.Program.ProgramBytes,
            GameBoyUnderTest.Of(build));
    }

    internal override CapacityReading CapacityWithUserRam(string source, int? userLocalsBytes = null, int? userStorageBytes = null, string? directory = null)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            programCapacity: new RetroSharp.Z80Family.Z80FamilyProgramCapacity
            {
                UserLocalsBytes = userLocalsBytes,
                UserStorageBytes = userStorageBytes,
            });
        var report = GameBoyCapacityReportProjection.Create(build);
        return new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings, report.FastLocals);
    }

    [Fact]
    public void The_trigger_flags_camera_follow_and_input_are_sdk_state()
    {
        var directory = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);
        var source = File.ReadAllText(Path.Combine(directory, TiledTriggersScenario.SourcePath));
        var storage = Capacity(source, directory).PoolRegion;

        // The player's scalars fit in locals. Only SDK fields use extended storage, including a byte of
        // enter/exit flags per room.
        Assert.True(storage.UsedBytes > 0, "The sample must keep state in extended storage.");
        Assert.Equal(0, storage.Breakdown.VariableBytes);
        Assert.Equal(storage.UsedBytes, storage.Breakdown.States.Where(state => state.Group == "SDK state").Sum(state => state.Bytes));
    }

    [Fact]
    public void A_pool_past_224_bytes_compiles_into_user_storage_and_reads_every_slot_back()
    {
        var build = Compile(ActorSlotsStorageCases.LargePoolRuntimeProgram());
        var report = GameBoyCapacityReportProjection.Create(build);

        var storage = Assert.IsType<UserLocalsCapacity>(report.UserStorage);
        Assert.Equal(2, storage.Breakdown.Pools.Count);
        Assert.True(storage.UsedBytes > GameBoyRuntimeMemoryLayout.UserLocals.Length, "The pools must exceed the 224-byte user-locals reserve.");
        Assert.All(
            build.Report.UserVariables.Where(variable =>
                variable.Name.StartsWith("crates.", StringComparison.Ordinal)
                || variable.Name.StartsWith("extra.", StringComparison.Ordinal)
                || variable.Name.StartsWith("marks[", StringComparison.Ordinal)),
            variable => Assert.True(GameBoyRuntimeMemoryLayout.UserStorage.Contains(variable.Address), $"Storage variable '{variable.Name}' at ${variable.Address:X4} must live in Game Boy user-storage."));

        Target.RunToDone(GameBoyUnderTest.Of(build))
            .AssertValues($"mismatches=0 checksum={ActorSlotsStorageCases.LargePoolExpectedChecksum}");
    }

    [Fact]
    public void A_subroutines_planned_parameter_slot_is_a_variable_of_the_program()
    {
        // Work, called twice, is a subroutine, and the Game Boy's storage plan places its parameter's slot.
        const string source = "void Work(u8 amount) {\n  u8 scratch = amount;\n  scratch += 2;\n  scratch += amount;\n  scratch += amount;\n}\nvoid Main() {\n  Work(1);\n  Work(2);\n}\n";

        var locals = Capacity(source).Locals;

        Assert.True(1 == locals.Breakdown.VariableBytes, "Work is a subroutine whose planned parameter slot is the program's one variable.");
        ActorSlotsStorageCases.AssertAddsUp(locals.Breakdown, locals.UsedBytes, locals.CapacityBytes);
    }

    [Fact]
    public void Rom_only_report_names_its_program_placement_and_banks()
    {
        var build = Compile(LocalsProgram(locals: 10));

        var report = GameBoyCapacityReportProjection.Create(build);

        Assert.Equal(GameBoyCapacityReportProjection.Schema, report.Schema);
        Assert.Equal("gb", report.Target);
        Assert.Equal(build.Report.SelectedProfile, report.SelectedProfile);
        Assert.Equal(build.Rom.Length, report.RomSizeBytes);

        var program = report.Program;
        Assert.Equal("rom-only", program.Layout);
        Assert.Equal(0, program.SwitchableProgramBanks);
        Assert.Null(program.FixedResidentBytes);
        AssertProgramPlacement(program);

        AssertBanksMatchSegments(build, report);
        var userStorage = AssertResource(report, CapacityResources.UserStorageName);
        Assert.Equal(GameBoyRuntimeMemoryLayout.UserStorage.Length, userStorage.Capacity);
        var romOnly = AssertResource(report, GameBoyCapacityReportProjection.RomOnlyProgramName);
        Assert.Equal(program.ProgramBytes, romOnly.Used);
        Assert.Equal(program.CapacityBytes, romOnly.Capacity);
        Assert.DoesNotContain(report.Resources, resource => resource.Name == GameBoyCapacityReportProjection.Mbc1BanksName);
        AssertBindingIsTheFullestResource(report);
        Assert.Empty(report.Warnings);
        Assert.Empty(report.LibraryRam);
    }

    [Fact]
    public void Reserved_library_ram_appears_under_its_library_and_reduces_remaining_user_ram()
    {
        var plainBuild = Compile("void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }");
        var cameraBuild = Compile(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Map(1, 10, 2);
                Camera.Init(1, 10, 2);
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """);

        var plainCapacity = GameBoyCapacityReportProjection.Create(plainBuild);
        var cameraCapacity = GameBoyCapacityReportProjection.Create(cameraBuild);

        Assert.Empty(plainCapacity.LibraryRam);
        Assert.NotEmpty(cameraCapacity.LibraryRam);
        Assert.All(cameraCapacity.LibraryRam, block => Assert.Equal("RetroSharp.Portable2D", block.Library));

        var reservedWram = cameraCapacity.LibraryRam.Where(b => b.MemoryClass == "WRAM").Sum(b => b.Bytes);
        var reservedHram = cameraCapacity.LibraryRam.Where(b => b.MemoryClass == "HRAM").Sum(b => b.Bytes);
        Assert.True(reservedWram > 0);
        Assert.True(reservedHram > 0);
        Assert.Equal(plainCapacity.UserStorage!.CapacityBytes - reservedWram, cameraCapacity.UserStorage!.CapacityBytes);
        Assert.Equal(plainCapacity.FastLocals.CapacityBytes - reservedHram, cameraCapacity.FastLocals.CapacityBytes);

        using var buildJson = JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(cameraBuild));
        var buildBlocks = buildJson.RootElement.GetProperty("libraryRam").EnumerateArray().ToArray();
        Assert.Equal(cameraCapacity.LibraryRam.Count, buildBlocks.Length);
        Assert.Contains(buildBlocks, block =>
            block.GetProperty("library").GetString() == "RetroSharp.Portable2D"
            && block.GetProperty("name").GetString() == "camera");
    }

    // The sprite table's state, the draw's and the passes' marks and entries are Portable2D's (#4908): a program
    // reserves them only when it draws sprites.
    [Fact]
    public void Only_a_program_that_draws_sprites_reserves_their_ram_under_portable2d()
    {
        var plainBuild = Compile("void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }");
        var drawingBuild = Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Box = Sprite.Asset("box.png", 16, 16);

            void Main()
            {
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(312, 0, 32);
                while (true)
                {
                    Sprite.Draw(Box, 8, 16, 0);
                    Video.WaitVBlank();
                }
            }
            """,
            SpriteAndStageDirectory());

        Assert.Empty(plainBuild.Report.LibraryRam);
        Assert.Equal(
            [("sprite_draw", "HRAM"), ("sprite_passes", "WRAM"), ("sprite_table", "HRAM")],
            drawingBuild.Report.LibraryRam
                .Where(block => block.Library == "RetroSharp.Portable2D" && block.Name.StartsWith("sprite_", StringComparison.Ordinal))
                .Select(block => (block.Name, block.MemoryClass))
                .Order());
        // The pass table comes before the world's and the camera's blocks, at the storage pool's start ($C337) rounded
        // up to its alignment.
        var passes = Assert.Single(drawingBuild.Report.LibraryRam, block => block.Name == "sprite_passes");
        Assert.Equal((0xC340, 296), (passes.Address, passes.Bytes));
        Assert.Contains(drawingBuild.Report.LibraryRam, block => block.MemoryClass == "WRAM" && block.Name.StartsWith("world_pack", StringComparison.Ordinal));
        Assert.Contains(drawingBuild.Report.LibraryRam, block => block.MemoryClass == "WRAM" && block.Name.StartsWith("camera", StringComparison.Ordinal));
        Assert.Equal(passes.Address, drawingBuild.Report.LibraryRam.Where(block => block.MemoryClass == "WRAM").Min(block => block.Address));
    }

    [Fact]
    public void Banked_program_reports_its_switchable_banks_fixed_helpers_and_bank_limit()
    {
        var small = GameBoyCapacityReportProjection.Create(Compile(Filler(100)));
        var larger = GameBoyCapacityReportProjection.Create(Compile(Filler(300)));
        var bytesPerStatement = (larger.Program.ProgramBytes - small.Program.ProgramBytes) / 200.0;
        Assert.True(bytesPerStatement > 0, "the filler must emit code");

        // Calibrate past the ROM-only payload instead of pinning a statement count.
        var statements = 300 + (int)((larger.Program.HeadroomBytes + 8_192) / bytesPerStatement);
        var build = Compile(Filler(statements));

        var report = GameBoyCapacityReportProjection.Create(build);

        var program = report.Program;
        Assert.Equal("mbc1", program.Layout);
        Assert.True(program.SwitchableProgramBanks > 0);
        Assert.True(program.ProgramBytes > larger.Program.CapacityBytes, "the program must outgrow ROM-only");
        AssertProgramPlacement(program);
        Assert.Equal(program.SwitchableProgramBanks + 1, program.Banks.Count);

        var fixedResident = Assert.IsType<int>(program.FixedResidentBytes);
        var helpers = AssertResource(report, GameBoyCapacityReportProjection.FixedBankHelpersName);
        Assert.Equal(fixedResident, helpers.Used);
        Assert.Equal(program.FixedBankCapacityBytes, helpers.Capacity);

        AssertBanksMatchSegments(build, report);
        var banks = AssertResource(report, GameBoyCapacityReportProjection.Mbc1BanksName);
        Assert.Equal(CapacityResources.BankUnit, banks.Unit);
        Assert.Equal(report.Banks[^1].Bank + 1, banks.Used);
        Assert.True(banks.Used >= program.Banks.Count);
        Assert.DoesNotContain(report.Resources, resource => resource.Name == GameBoyCapacityReportProjection.RomOnlyProgramName);
        AssertBindingIsTheFullestResource(report);
    }

    [Fact]
    public void Runtime_arithmetic_costs_program_bytes_and_not_locals()
    {
        var compact = GameBoyCapacityReportProjection.Create(Compile(ArithmeticProgram("a * 4")));
        var general = GameBoyCapacityReportProjection.Create(Compile(ArithmeticProgram("a * b")));

        // The SM83 multiply loop runs in registers, so the general form costs program bytes.
        Assert.True(general.Program.ProgramBytes > compact.Program.ProgramBytes);
        Assert.True(general.Program.HeadroomBytes < compact.Program.HeadroomBytes);
        Assert.Equal(compact.Locals.UsedBytes, general.Locals.UsedBytes);
    }

    // A call on an element a local selects reads that local where it lives as the element's index,
    // so it takes no more locals than the same call on an element a constant selects.
    [Fact]
    public void A_call_on_an_element_a_local_selects_takes_no_locals_for_its_index()
    {
        var constant = GameBoyCapacityReportProjection.Create(Compile(ElementCallSelectionCases.Source("walkers[1].Advance(3);")));
        var local = GameBoyCapacityReportProjection.Create(Compile(ElementCallSelectionCases.Source("walkers[index].Advance(3);")));

        Assert.Equal(constant.Locals.UsedBytes, local.Locals.UsedBytes);
    }

    [Fact]
    public void Bank_overflows_name_the_report_resource_and_its_capacity()
    {
        var helpers = GameBoyCapacityReportProjection.FixedBankHelpersExceeded(
            GameBoyProgramPlacement.FixedBankCapacityBytes + 1,
            GameBoyProgramPlacement.FixedBankCapacityBytes,
            [new GameBoyFixedBankRoutines("audio helpers", 2_000), new GameBoyFixedBankRoutines("world-pack runtime", 9_000)]);
        var banks = GameBoyCapacityReportProjection.Mbc1BanksExceeded(
            GameBoyRomLayout.MaxSimpleMbc1BankCount + 1,
            string.Empty);

        DiagnosticAssert.Program(helpers, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        DiagnosticAssert.Program(banks, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(GameBoyCapacityReportProjection.FixedBankHelpersName, helpers.Resource);
        Assert.Equal(GameBoyProgramPlacement.FixedBankCapacityBytes, helpers.Capacity);
        Assert.Contains("Game Boy fixed-bank-helpers is exhausted", helpers.Message, StringComparison.Ordinal);
        Assert.Contains("capacity is 16,048 bytes", helpers.Message, StringComparison.Ordinal);

        // It names what fills bank 0, largest first, and what to write instead.
        Assert.Contains(
            "Bank 0 holds world-pack runtime (9,000 bytes), startup code (5,049 bytes), audio helpers (2,000 bytes).",
            helpers.Message,
            StringComparison.Ordinal);
        Assert.Contains("fewer tile maps", helpers.Message, StringComparison.Ordinal);
        Assert.Equal(GameBoyCapacityReportProjection.Mbc1BanksName, banks.Resource);
        Assert.Equal(GameBoyRomLayout.MaxSimpleMbc1BankCount, banks.Capacity);
        Assert.Contains("Game Boy mbc1-banks is exhausted", banks.Message, StringComparison.Ordinal);
        Assert.Contains("needs at least 33 banks, but its capacity is 32 banks", banks.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialized_report_is_deterministic_json()
    {
        var build = Compile(LocalsProgram(locals: 10));

        var json = GameBoyCapacityReportProjection.Serialize(build);

        Assert.Equal(json, GameBoyCapacityReportProjection.Serialize(build));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(GameBoyCapacityReportProjection.Schema, root.GetProperty("schema").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("bindingConstraint").GetProperty("name").GetString()));
        Assert.Equal(
            build.Report.UserLocalBytes,
            root.GetProperty("locals").GetProperty("usedBytes").GetInt32());
        Assert.NotEmpty(root.GetProperty("program").GetProperty("banks").EnumerateArray());
        Assert.NotEmpty(root.GetProperty("banks").EnumerateArray());
    }

    private static void AssertProgramPlacement(GameBoyCapacityProgram program)
    {
        Assert.Equal(program.ProgramBytes, program.Banks.Sum(bank => bank.UsedBytes));
        Assert.Equal(program.CapacityBytes - program.ProgramBytes, program.HeadroomBytes);
        Assert.Equal(program.Banks[^1].HeadroomBytes, program.LastBankHeadroomBytes);
        Assert.All(program.Banks, bank =>
        {
            Assert.InRange(bank.UsedBytes, 0, bank.CapacityBytes);
            Assert.Equal(bank.CapacityBytes - bank.UsedBytes, bank.HeadroomBytes);
        });
        Assert.All(program.Banks.SkipLast(1), bank => Assert.Equal(0, bank.HeadroomBytes));
        Assert.Equal(program.FixedBankCapacityBytes, program.Banks[0].CapacityBytes);
    }

    private static void AssertBanksMatchSegments(GameBoyRomBuildResult build, GameBoyCapacityReport report)
    {
        Assert.Equal(build.Report.OccupiedBanks, report.Banks.Select(bank => bank.Bank));
        Assert.Equal(build.Report.Segments.Sum(segment => segment.Length), report.Banks.Sum(bank => bank.UsedBytes));
        Assert.All(report.Banks, bank =>
        {
            Assert.InRange(bank.UsedBytes, 1, bank.CapacityBytes);
            Assert.NotEmpty(bank.Owners);
        });
    }

    private static void AssertBindingIsTheFullestResource(GameBoyCapacityReport report)
    {
        var binding = Assert.Single(report.Resources, resource => resource.IsBindingConstraint);
        Assert.Equal(report.BindingConstraint.Name, binding.Name);
        Assert.Equal(report.Resources.Max(resource => resource.UsedPercent), binding.UsedPercent);
        Assert.All(report.Resources, resource =>
        {
            Assert.InRange(resource.Used, 0, resource.Capacity);
            Assert.Equal(resource.Capacity - resource.Used, resource.Headroom);
            Assert.False(string.IsNullOrWhiteSpace(resource.Remedy));
        });
    }

    private static CapacityResource AssertResource(GameBoyCapacityReport report, string expectedName) =>
        Assert.Single(report.Resources, resource => resource.Name == expectedName);

    private static string SpriteAndStageDirectory()
    {
        var directory = SpriteClippingScenario.AssetDirectory();
        var assets = Directory.CreateDirectory(Path.Combine(directory, "assets")).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(FullStage1ValidationFixture.Directory, "assets")))
        {
            File.Copy(file, Path.Combine(assets, Path.GetFileName(file)));
        }

        return directory;
    }

    private static GameBoyRomBuildResult Compile(string source, string? directory = null) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
}
