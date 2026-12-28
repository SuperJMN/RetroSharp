namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Generic post-link plugin sidecars, target RAM regions, and structured tracked-storage resolution (#4212):
/// any SDK plugin analyzer can track static/global storage roots and declare post-link sidecars written as
/// <c>&lt;rom-file-name&gt;&lt;suffix&gt;</c> deterministically on every supported target.
/// </summary>
public sealed class SdkPluginPostLinkSidecarTests : IDisposable
{
    private const string StructuredProbeProgram = """
        enum Dir
        {
            Left = 0,
            Right = 1
        }

        struct Body
        {
            i16 x;
            i16 y;
        }

        struct Slime
        {
            Body body;
            u8 hp;
        }

        struct Idle
        {
        }

        union Foe(Slime, Idle, u8);

        struct Pool<T, const N>
        {
            T slots[N];
            u8 count;
        }

        struct Wrap<T>
        {
            T inner;
        }

        struct Mailbox
        {
            u8 magic;
            u8 version;
            u16 buildId;
            u16 tick;
        }

        struct Holder
        {
            u8 header;
            Foe current;
        }

        static class WorldState
        {
            static Mailbox mailbox;
            static u8 buffer[4];
            static Pool<Foe, 3> foes;
            static Holder holder;
            static Wrap<Body> wrapped;
            static Dir facing;
        }

        void Main()
        {
            WorldState.mailbox.magic = 0x52;
            WorldState.mailbox.version = 1;
            WorldState.mailbox.buildId = 0x1234;
            WorldState.mailbox.tick = 10;
            WorldState.buffer[0] = 7;
            WorldState.foes.count = 1;
            Slime slime;
            slime.body.x = 12;
            slime.body.y = 24;
            slime.hp = 5;
            WorldState.foes.slots[0] = slime;
            WorldState.holder.header = 3;
            WorldState.holder.current = (u8)9;
            WorldState.wrapped.inner.x = 77;
            WorldState.facing = Dir.Right;
        }
        """;

    private const string PinningProbeProgram = """
        import RetroSharp.Portable2D;

        static class Link
        {
            static u8 hostPulse;
            static u8 observed;
            static u16 unseenCounter;
        }

        void Main()
        {
            Video.Init();
            Video.Present();
            while (true)
            {
                u8 scratch = 99;
                if (Link.hostPulse != 0)
                {
                    Link.observed = Link.hostPulse;
                }
                else
                {
                    scratch = scratch + 1;
                }

                Video.WaitVBlank();
            }
        }
        """;

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-sidecars-");

    public void Dispose() => workspace.Delete(recursive: true);

    public static TheoryData<string> SupportedTargetIds => new(SupportedTargets.Ids.Except([SupportedTargets.MegaDrive.Id]));

    [Theory]
    [MemberData(nameof(SupportedTargetIds))]
    public void Plugin_post_link_sidecar_resolves_structured_storage_regions_and_writes_deterministically(string targetId)
    {
        var target = SupportedTargets.Find(targetId)!;
        SdkPluginLinkedStorage? resolvedMailbox = null;
        SdkPluginLinkedStorage? resolvedTick = null;
        SdkPluginLinkedStorage? resolvedBuffer = null;
        SdkPluginLinkedStorage? resolvedFoes = null;
        SdkPluginLinkedStorage? resolvedHolder = null;
        SdkPluginLinkedStorage? resolvedWrappedX = null;
        SdkPluginLinkedStorage? resolvedFacing = null;
        IReadOnlyList<SdkPluginMemoryRegion>? resolvedRegions = null;

        var plugin = Plugin(
            "Tests.Sidecar",
            analysis =>
            {
                var worldState = analysis.View.Find("WorldState").Single();
                SdkPluginSymbol StaticField(string name) => worldState.Members.Single(m => m.Name == name);
                var mailboxSymbol = StaticField("mailbox");
                var mailboxType = analysis.View.Find("Mailbox").Single();
                var tickField = mailboxType.Members.Single(m => m.Name == "tick");

                var wrapType = analysis.View.Find("Wrap").Single();
                var innerField = wrapType.Members.Single(m => m.Name == "inner");
                var bodyType = analysis.View.Find("Body").Single();
                var bodyXField = bodyType.Members.Single(m => m.Name == "x");

                var mailbox = analysis.TrackStorage(new SdkPluginFieldPath(mailboxSymbol, [], false));
                var tick = analysis.TrackStorage(new SdkPluginFieldPath(mailboxSymbol, [tickField], false));
                var buffer = analysis.TrackStorage(new SdkPluginFieldPath(StaticField("buffer"), [], false));
                var foes = analysis.TrackStorage(new SdkPluginFieldPath(StaticField("foes"), [], false));
                var holder = analysis.TrackStorage(new SdkPluginFieldPath(StaticField("holder"), [], false));
                var wrappedX = analysis.TrackStorage(new SdkPluginFieldPath(StaticField("wrapped"), [innerField, bodyXField], false));
                var facing = analysis.TrackStorage(new SdkPluginFieldPath(StaticField("facing"), [], false));

                analysis.DeclareSidecar(".meta.json", linked =>
                {
                    resolvedRegions = linked.Regions;
                    resolvedMailbox = linked.Resolve(mailbox);
                    resolvedTick = linked.Resolve(tick);
                    resolvedBuffer = linked.Resolve(buffer);
                    resolvedFoes = linked.Resolve(foes);
                    resolvedHolder = linked.Resolve(holder);
                    resolvedWrappedX = linked.Resolve(wrappedX);
                    resolvedFacing = linked.Resolve(facing);

                    return SdkPluginSidecar.OfText(JsonSerializer.Serialize(new
                    {
                        target = linked.TargetId,
                        romFileName = linked.RomFileName,
                        regions = linked.Regions.Select(r => new { r.Name, r.BusStart, r.Size }),
                        mailboxAddress = resolvedMailbox.Address,
                        tickAddress = resolvedTick.Address,
                        bufferAddress = resolvedBuffer.Address,
                        foeTagAddress = resolvedFoes.Field("slots")!.Element!.Tag!.Address,
                        foeTagStride = resolvedFoes.Field("slots")!.Element!.Tag!.Stride,
                        facingAddress = resolvedFacing.Address,
                    }));
                });
            });

        var firstDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, targetId + "-first")).FullName;
        var secondDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, targetId + "-second")).FullName;
        var firstRom = Path.Combine(firstDir, "probe" + target.RomExtension);
        var secondRom = Path.Combine(secondDir, "probe" + target.RomExtension);
        var symbolsPath = Path.Combine(firstDir, "probe.sym");

        var first = Execute(targetId, StructuredProbeProgram, firstRom, symbolsPath, new SdkPluginRegistry([plugin]));
        var second = Execute(targetId, StructuredProbeProgram, secondRom, null, new SdkPluginRegistry([plugin]));

        Assert.False(first.Failed, FormatFailure(first));
        Assert.False(second.Failed, FormatFailure(second));

        var expectedRomFileName = "probe" + target.RomExtension;
        var firstSidecar = Path.Combine(firstDir, expectedRomFileName + ".meta.json");
        var secondSidecar = Path.Combine(secondDir, expectedRomFileName + ".meta.json");
        Assert.True(File.Exists(firstSidecar));
        Assert.True(File.Exists(secondSidecar));

        var firstBytes = File.ReadAllBytes(firstSidecar);
        Assert.False(firstBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal(firstBytes, File.ReadAllBytes(secondSidecar));
        Assert.Contains(new WrittenOutput(".meta.json sidecar", firstSidecar) { SidecarSuffix = ".meta.json" }, first.Outputs);
        Assert.Equal($"Wrote .meta.json sidecar: {firstSidecar}", first.Outputs.Single(output => output.Path == firstSidecar).ToString());

        var expectedRegion = targetId switch
        {
            "gb" => new SdkPluginMemoryRegion("WRAM", 0xC000, 0x2000),
            "nes" => new SdkPluginMemoryRegion("RAM", 0x0000, 0x0800),
            "sms" or "gg" => new SdkPluginMemoryRegion("RAM", 0xC000, 0x2000),
            _ => throw new InvalidOperationException(targetId),
        };
        Assert.Equal([expectedRegion], resolvedRegions);

        var sym = ParseSymbolFile(symbolsPath);

        // Contiguous struct + sub-field tracking
        Assert.NotNull(resolvedMailbox);
        Assert.Equal(SdkPluginLinkedStorageKind.Struct, resolvedMailbox.Kind);
        Assert.Equal("Mailbox", resolvedMailbox.TypeName);
        Assert.Equal(6, resolvedMailbox.Size);
        Assert.Equal(expectedRegion, resolvedMailbox.Region);
        Assert.Equal(sym["WorldState::mailbox.magic"], resolvedMailbox.Address);
        Assert.Equal(sym["WorldState::mailbox.tick"], resolvedMailbox.Field("tick")!.Address);
        Assert.Equal(2, resolvedMailbox.Field("tick")!.Size);
        Assert.Equal(resolvedMailbox.Field("tick")!.Address, resolvedTick!.Address);

        // Scalar array: leaf address + stride + length
        Assert.Equal(SdkPluginLinkedStorageKind.Array, resolvedBuffer!.Kind);
        Assert.Equal(4, resolvedBuffer.Length);
        Assert.Equal(1, resolvedBuffer.Stride);
        Assert.Equal(sym["WorldState::buffer[0]"], resolvedBuffer.Address);
        Assert.Equal(sym["WorldState::buffer[0]"], resolvedBuffer.Element!.Address);
        Assert.Equal(1, resolvedBuffer.Element.Stride);
        Assert.Equal(4, resolvedBuffer.Element.Length);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(sym[$"WorldState::buffer[{i}]"], (ushort)(resolvedBuffer.Element.Address!.Value + (i * resolvedBuffer.Element.Stride!.Value)));
        }

        // Generic fixed pool of unions: nested struct case, empty struct case, scalar case
        Assert.Equal(SdkPluginLinkedStorageKind.Struct, resolvedFoes!.Kind);
        Assert.Null(resolvedFoes.Address);
        Assert.Equal(sym["WorldState::foes.count"], resolvedFoes.Field("count")!.Address);
        var slots = resolvedFoes.Field("slots")!;
        Assert.Equal(SdkPluginLinkedStorageKind.Array, slots.Kind);
        Assert.Equal(3, slots.Length);
        var foeUnion = slots.Element!;
        Assert.Equal(SdkPluginLinkedStorageKind.Union, foeUnion.Kind);
        Assert.Equal("Foe", foeUnion.TypeName);
        Assert.Equal(3, foeUnion.Tag!.Length);
        Assert.True(foeUnion.Tag.Stride > 0);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(sym[$"WorldState::foes.slots[{i}].__rs_union_tag"], (ushort)(foeUnion.Tag.Address!.Value + (i * foeUnion.Tag.Stride!.Value)));
        }

        Assert.Equal(3, foeUnion.Cases.Count);
        var slimeCase = foeUnion.Cases[0];
        Assert.Equal((0, "Slime"), (slimeCase.Tag, slimeCase.TypeName));
        var slimeX = slimeCase.Storage.Field("body")!.Field("x")!;
        var slimeHp = slimeCase.Storage.Field("hp")!;
        Assert.Equal(("i16", 2, 3), (slimeX.TypeName, slimeX.Size, slimeX.Length));
        Assert.Equal(("u8", 1, 3), (slimeHp.TypeName, slimeHp.Size, slimeHp.Length));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(sym[$"WorldState::foes.slots[{i}].__rs_union_case_0_body.x"], (ushort)(slimeX.Address!.Value + (i * slimeX.Stride!.Value)));
            Assert.Equal(sym[$"WorldState::foes.slots[{i}].__rs_union_case_0_hp"], (ushort)(slimeHp.Address!.Value + (i * slimeHp.Stride!.Value)));
        }

        var idleCase = foeUnion.Cases[1];
        Assert.Equal((1, "Idle"), (idleCase.Tag, idleCase.TypeName));
        Assert.Equal(0, idleCase.Storage.Size);
        Assert.Null(idleCase.Storage.Address);
        Assert.Empty(idleCase.Storage.Fields);

        var scalarCase = foeUnion.Cases[2];
        Assert.Equal((2, "u8"), (scalarCase.Tag, scalarCase.TypeName));
        Assert.Equal(SdkPluginLinkedStorageKind.Scalar, scalarCase.Storage.Kind);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(sym[$"WorldState::foes.slots[{i}].__rs_union_case_2_value"], (ushort)(scalarCase.Storage.Address!.Value + (i * scalarCase.Storage.Stride!.Value)));
        }

        // Single union flattened inside a struct
        Assert.Equal(SdkPluginLinkedStorageKind.Struct, resolvedHolder!.Kind);
        Assert.Equal(sym["WorldState::holder.header"], resolvedHolder.Field("header")!.Address);
        var holderUnion = resolvedHolder.Field("current")!;
        Assert.Equal(SdkPluginLinkedStorageKind.Union, holderUnion.Kind);
        Assert.Equal(sym["WorldState::holder.current.__rs_union_tag"], holderUnion.Tag!.Address);
        Assert.Null(holderUnion.Tag.Stride);
        Assert.Equal(sym["WorldState::holder.current.__rs_union_case_2_value"], holderUnion.Cases[2].Storage.Address);

        // Multi-step field path through a generic wrapper (Wrap<Body>.inner.x)
        Assert.Equal((SdkPluginLinkedStorageKind.Scalar, "i16", 2), (resolvedWrappedX!.Kind, resolvedWrappedX.TypeName, resolvedWrappedX.Size));
        Assert.Equal(sym["WorldState::wrapped.inner.x"], resolvedWrappedX.Address);

        // Byte enum leaf
        Assert.Equal((SdkPluginLinkedStorageKind.Scalar, "Dir", 1), (resolvedFacing!.Kind, resolvedFacing.TypeName, resolvedFacing.Size));
        Assert.Equal(sym["WorldState::facing"], resolvedFacing.Address);

        // No internal lowering names leak into any resolved node
        AssertNoInternalNames(resolvedMailbox);
        AssertNoInternalNames(resolvedBuffer);
        AssertNoInternalNames(resolvedFoes);
        AssertNoInternalNames(resolvedHolder);
        AssertNoInternalNames(resolvedFacing);

        using var document = JsonDocument.Parse(firstBytes);
        Assert.Equal(targetId, document.RootElement.GetProperty("target").GetString());
        Assert.Equal(expectedRomFileName, document.RootElement.GetProperty("romFileName").GetString());
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    public void Tracked_storage_is_never_dropped_folded_or_reused_across_targets(string targetId)
    {
        var target = SupportedTargets.Find(targetId)!;
        SdkPluginLinkedStorage? pulse = null;
        SdkPluginLinkedStorage? observed = null;
        SdkPluginLinkedStorage? unseen = null;

        var plugin = Plugin(
            "Tests.Pin",
            analysis =>
            {
                var link = analysis.View.Find("Link").Single();
                var pulseHandle = analysis.TrackStorage(new SdkPluginFieldPath(link.Members.Single(m => m.Name == "hostPulse"), [], false));
                var observedHandle = analysis.TrackStorage(new SdkPluginFieldPath(link.Members.Single(m => m.Name == "observed"), [], false));
                var unseenHandle = analysis.TrackStorage(new SdkPluginFieldPath(link.Members.Single(m => m.Name == "unseenCounter"), [], false));
                analysis.DeclareSidecar(".pin.json", linked =>
                {
                    pulse = linked.Resolve(pulseHandle);
                    observed = linked.Resolve(observedHandle);
                    unseen = linked.Resolve(unseenHandle);
                    return SdkPluginSidecar.OfText("{}");
                });
            });

        var romPath = Path.Combine(workspace.FullName, $"pin-{targetId}{target.RomExtension}");
        var symPath = Path.Combine(workspace.FullName, $"pin-{targetId}.sym");
        var registry = new SdkPluginRegistry([.. SdkRegistryResolver.ResolvePlugins([], includeHostPortable2D: true).Plugins, plugin]);
        var result = Execute(
            targetId,
            PinningProbeProgram,
            romPath,
            symPath,
            registry,
            noDefaultLibraries: false);

        Assert.False(result.Failed, FormatFailure(result));
        Assert.NotNull(pulse?.Address);
        Assert.NotNull(observed?.Address);
        Assert.NotNull(unseen?.Address);

        // Unseen tracked static field survived DropUnnamed and does not overlap pulse or observed
        var unseenLow = unseen.Address.Value;
        var unseenHigh = (ushort)(unseenLow + 1);
        Assert.DoesNotContain(pulse.Address.Value, new[] { unseenLow, unseenHigh });
        Assert.DoesNotContain(observed.Address.Value, new[] { unseenLow, unseenHigh });
        Assert.NotEqual(pulse.Address.Value, observed.Address.Value);

        // Runtime proof on real emulated hardware: poking hostPulse is observed (not folded to 0, not reused)
        var rom = File.ReadAllBytes(romPath);
        switch (targetId)
        {
            case "gb":
            {
                var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
                cpu.RunFrames(3);
                Assert.Equal(0, cpu.Wram(observed.Address.Value));
                cpu.SetWram(pulse.Address.Value, 0x42);
                cpu.RunAdditionalFrames(3);
                Assert.Equal(0x42, cpu.Wram(observed.Address.Value));
                Assert.Equal(0, cpu.Wram(unseenLow));
                Assert.Equal(0, cpu.Wram(unseenHigh));
                break;
            }
            case "nes":
            {
                var cpu = new NesTestCpu(rom);
                cpu.RunFrames(3);
                Assert.Equal(0, cpu.Ram(observed.Address.Value));
                cpu.SetRam(pulse.Address.Value, 0x42);
                cpu.RunFrames(6);
                Assert.Equal(0x42, cpu.Ram(observed.Address.Value));
                Assert.Equal(0, cpu.Ram(unseenLow));
                Assert.Equal(0, cpu.Ram(unseenHigh));
                break;
            }
            case "sms":
            {
                var machine = new MasterSystemTestMachine(rom);
                for (var frame = 0; frame < 30 && !machine.DisplayEnabled; frame++)
                {
                    machine.RunFrames(1);
                }

                Assert.True(machine.DisplayEnabled);
                Assert.Equal(0, machine.Peek(observed.Address.Value));
                machine.Poke(pulse.Address.Value, 0x42);
                machine.RunFrames(3);
                Assert.Equal(0x42, machine.Peek(observed.Address.Value));
                Assert.Equal(0, machine.Peek(unseenLow));
                Assert.Equal(0, machine.Peek(unseenHigh));
                break;
            }
        }
    }

    [Theory]
    [InlineData("local")]
    [InlineData("parameter")]
    [InlineData("indexed")]
    [InlineData("instance-field")]
    [InlineData("constant")]
    [InlineData("wrong-owner-field")]
    [InlineData("field-on-array")]
    [InlineData("foreign")]
    public void TrackStorage_rejects_non_static_or_indexed_places(string kind)
    {
        const string source = """
            const u8 Limit = 4;

            struct Other
            {
                u8 unrelated;
            }

            struct Box
            {
                static u8 slots[2];
                static Box instance;
                u8 value;
            }

            void Helper(u8 param)
            {
                u8 copy = param;
            }

            void Main()
            {
                u8 local = 1;
                Box.slots[0] = local;
                Box.instance.value = local;
                Helper(local);
            }
            """;

        var plugin = Plugin(
            "Tests.InvalidTrack",
            analysis =>
            {
                var box = analysis.View.Find("Box").Single();
                var other = analysis.View.Find("Other").Single();
                var main = analysis.View.Main!;
                var helper = analysis.View.Find("Helper").Single();
                var path = kind switch
                {
                    "local" => main.Calls.Single().Node.Call!.Arguments[0].Path!,
                    "parameter" => new SdkPluginFieldPath(helper.Parameters[0], [], false),
                    "indexed" => new SdkPluginFieldPath(box.Members.Single(m => m.Name == "slots"), [], Indexed: true),
                    "instance-field" => new SdkPluginFieldPath(box.Members.Single(m => m.Name == "value"), [], false),
                    "constant" => new SdkPluginFieldPath(analysis.View.Find("Limit").Single(), [], false),
                    "wrong-owner-field" => new SdkPluginFieldPath(
                        box.Members.Single(m => m.Name == "instance"),
                        [other.Members.Single(m => m.Name == "unrelated")],
                        false),
                    "field-on-array" => new SdkPluginFieldPath(
                        box.Members.Single(m => m.Name == "slots"),
                        [box.Members.Single(m => m.Name == "value")],
                        false),
                    "foreign" => new SdkPluginFieldPath(
                        new SdkPluginSymbol(SdkPluginSymbolKind.Field, "slots", "", () => throw new NotSupportedException()),
                        [],
                        false),
                    _ => throw new InvalidOperationException(kind),
                };

                analysis.TrackStorage(path);
            });

        var rom = Path.Combine(workspace.FullName, $"bad-track-{kind}.gb");
        var result = Execute("gb", source, rom, null, new SdkPluginRegistry([plugin]));

        Assert.True(result.Failed);
        Assert.Contains("Tests.InvalidTrack.Emit", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
    }

    [Fact]
    public void Resolve_rejects_foreign_tracked_storage_handle()
    {
        var plugin = Plugin(
            "Tests.ForeignResolve",
            analysis =>
            {
                var foreign = new SdkPluginTrackedStorage(new SdkPluginFieldPath(
                    new SdkPluginSymbol(SdkPluginSymbolKind.Field, "tick", "", () => throw new NotSupportedException()),
                    [],
                    false));
                analysis.DeclareSidecar(".meta.json", linked =>
                {
                    _ = linked.Resolve(foreign);
                    return SdkPluginSidecar.OfText("{}");
                });
            });

        var rom = Path.Combine(workspace.FullName, "foreign-resolve.gb");
        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([plugin]));

        Assert.True(result.Failed);
        Assert.Contains("Tests.ForeignResolve.Emit", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
    }

    [Fact]
    public void Unsafe_sidecar_suffix_fails_the_build_and_writes_no_sidecar()
    {
        var rom = Path.Combine(workspace.FullName, "unsafe.gb");
        var plugin = SidecarPlugin("Tests.Unsafe", "no-dot.json", _ => SdkPluginSidecar.OfText("{}"));

        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([plugin]));

        Assert.True(result.Failed);
        Assert.Contains("Tests.Unsafe.Emit", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
    }

    [Theory]
    [InlineData(".dup.json", ".dup.json")]
    [InlineData(".dup.json", ".DUP.JSON")]
    public void Duplicate_sidecar_suffix_across_plugins_is_rejected(string firstSuffix, string secondSuffix)
    {
        var rom = Path.Combine(workspace.FullName, "dup.gb");
        var first = SidecarPlugin("Tests.First", firstSuffix, _ => SdkPluginSidecar.OfText("{}"));
        var second = SidecarPlugin("Tests.Second", secondSuffix, _ => SdkPluginSidecar.OfText("{}"));

        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([first, second]));

        Assert.True(result.Failed);
        var error = Assert.Single(result.Errors);
        Assert.Contains("Tests.Second.Emit", error, StringComparison.Ordinal);
        Assert.Contains("Tests.First.Emit", error, StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
    }

    [Fact]
    public void Output_path_collisions_across_rom_cli_sidecars_and_plugin_sidecars_are_rejected()
    {
        var rom = Path.Combine(workspace.FullName, "collide.gb");
        var symbols = rom + ".sym";
        var plugin = SidecarPlugin("Tests.Collide", ".sym", _ => SdkPluginSidecar.OfText("plugin-content"));

        var sidecarVsSymbols = Execute("gb", StructuredProbeProgram, rom, symbols, new SdkPluginRegistry([plugin]));

        Assert.True(sidecarVsSymbols.Failed);
        Assert.Contains("Tests.Collide.Emit", Assert.Single(sidecarVsSymbols.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
        Assert.False(File.Exists(symbols));

        var romVsSymbols = Execute("gb", StructuredProbeProgram, rom, rom, SdkPluginRegistry.Empty);
        Assert.True(romVsSymbols.Failed);
        Assert.Contains("Multiple outputs resolve to the same path", Assert.Single(romVsSymbols.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));

        var reportPath = rom + ".report.json";
        var reportPlugin = SidecarPlugin("Tests.CollideReport", ".report.json", _ => SdkPluginSidecar.OfText("{}"));
        var sidecarVsReport = TargetBuildExecutor.Execute(
            BuildInput("gb", StructuredProbeProgram, rom, null, noDefaultLibraries: true) with { BuildReportOutputPath = reportPath },
            new SdkPluginRegistry([reportPlugin]),
            new StringWriter());
        Assert.True(sidecarVsReport.Failed);
        Assert.Contains("Tests.CollideReport.Emit", Assert.Single(sidecarVsReport.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
        Assert.False(File.Exists(reportPath));
    }

    [Fact]
    public void Null_sidecar_render_result_is_rejected_as_a_contract_error()
    {
        var rom = Path.Combine(workspace.FullName, "null-render.gb");
        var plugin = SidecarPlugin("Tests.NullRender", ".meta.json", _ => null!);

        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([plugin]));

        Assert.True(result.Failed);
        Assert.Contains("Tests.NullRender.Emit", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
        Assert.False(File.Exists(rom + ".meta.json"));
    }

    [Fact]
    public void Staged_multi_target_build_writes_distinct_sidecars_for_shared_rom_stem()
    {
        var gbRom = Path.Combine(workspace.FullName, "ship.gb");
        var nesRom = Path.Combine(workspace.FullName, "ship.nes");
        var gbStaged = gbRom + ".retrosharp-stage-gb";
        var nesStaged = nesRom + ".retrosharp-stage-nes";
        var stagedOutputs = new List<(string Staged, string Final)> { (gbStaged, gbRom), (nesStaged, nesRom) };
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var source = Path.Combine(workspace.FullName, "shared.bin");
        File.WriteAllBytes(source, [1, 2, 3]);
        var plugin = Plugin("Tests.Staged", analysis =>
        {
            analysis.DeclareSidecar(".meta.json", linked => SdkPluginSidecar.OfText($"{linked.TargetId}:{linked.RomFileName}"));
            analysis.DeclareSidecar(".files", linked => SdkPluginSidecar.OfFiles(
                [SdkPluginSidecarFile.OfText("target.txt", linked.TargetId), SdkPluginSidecarFile.CopyOf("data/shared.bin", source)]));
        });
        var registry = new SdkPluginRegistry([plugin]);

        var gbResult = TargetBuildExecutor.Execute(BuildInput("gb", StructuredProbeProgram, gbStaged, null, noDefaultLibraries: true), registry, new StringWriter(), stagedOutputs, gbRom, claimed);
        var nesResult = TargetBuildExecutor.Execute(BuildInput("nes", StructuredProbeProgram, nesStaged, null, noDefaultLibraries: true), registry, new StringWriter(), stagedOutputs, nesRom, claimed);

        Assert.False(gbResult.Failed, FormatFailure(gbResult));
        Assert.False(nesResult.Failed, FormatFailure(nesResult));

        var gbSidecar = Assert.Single(stagedOutputs, pair => pair.Final == gbRom + ".meta.json");
        var nesSidecar = Assert.Single(stagedOutputs, pair => pair.Final == nesRom + ".meta.json");
        Assert.Equal("gb:ship.gb", File.ReadAllText(gbSidecar.Staged));
        Assert.Equal("nes:ship.nes", File.ReadAllText(nesSidecar.Staged));
        Assert.Contains(new WrittenOutput(".meta.json sidecar", gbRom + ".meta.json") { SidecarSuffix = ".meta.json" }, gbResult.Outputs);
        Assert.Contains(new WrittenOutput(".meta.json sidecar", nesRom + ".meta.json") { SidecarSuffix = ".meta.json" }, nesResult.Outputs);
        Assert.Contains(new WrittenOutput("Game Boy ROM", gbStaged) { IsRom = true }, gbResult.Outputs);
        var gbFiles = Assert.Single(stagedOutputs, pair => pair.Final == gbRom + ".files");
        var nesFiles = Assert.Single(stagedOutputs, pair => pair.Final == nesRom + ".files");
        Assert.Equal("gb", File.ReadAllText(Path.Combine(gbFiles.Staged, "target.txt")));
        Assert.Equal("nes", File.ReadAllText(Path.Combine(nesFiles.Staged, "target.txt")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(nesFiles.Staged, "data", "shared.bin")));
        Assert.Contains(new WrittenOutput(".files sidecar", nesRom + ".files") { SidecarSuffix = ".files" }, nesResult.Outputs);
    }

    // #4437: a sidecar of files is the directory <rom><suffix>, holding its text and its copies alone: what the directory
    // held is gone, a copy of a file inside it included, which the build read before replacing it.
    [Fact]
    public void A_sidecar_of_files_replaces_its_directory_with_its_text_and_its_copies()
    {
        var rom = Path.Combine(workspace.FullName, "files.gb");
        var directory = rom + ".files";
        Directory.CreateDirectory(Path.Combine(directory, "old"));
        File.WriteAllText(Path.Combine(directory, "old", "stale.txt"), "stale");
        var kept = Path.Combine(directory, "kept.bin");
        File.WriteAllBytes(kept, [7, 8]);
        var plugin = SidecarPlugin("Tests.Files", ".files", linked => SdkPluginSidecar.OfFiles(
        [
            SdkPluginSidecarFile.OfText($"{linked.RomFileName}/readme.txt", "Hello"),
            SdkPluginSidecarFile.CopyOf($"{linked.RomFileName}/copies/kept.bin", kept),
        ]));

        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([plugin]));

        Assert.False(result.Failed, FormatFailure(result));
        Assert.Equal(
            ["files.gb/copies/kept.bin", "files.gb/readme.txt"],
            Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))
                .Order(StringComparer.Ordinal));
        Assert.Equal("Hello", File.ReadAllText(Path.Combine(directory, "files.gb", "readme.txt")));
        Assert.Equal([7, 8], File.ReadAllBytes(Path.Combine(directory, "files.gb", "copies", "kept.bin")));
        Assert.Contains(new WrittenOutput(".files sidecar", directory) { SidecarSuffix = ".files" }, result.Outputs);
    }

    // #4437: a file path of a sidecar's directory that would leave it, name a directory twice or put a file inside another
    // is a contract error of the plugin, and the build writes nothing.
    [Theory]
    [InlineData("../escape.txt", "a.txt")]
    [InlineData("a/./b.txt", "c.txt")]
    [InlineData("/rooted.txt", "c.txt")]
    [InlineData("A.txt", "a.txt")]
    [InlineData("a", "a/b.txt")]
    public void A_sidecar_of_files_with_a_path_it_cannot_hold_is_a_contract_error(string first, string second)
    {
        var rom = Path.Combine(workspace.FullName, "bad-files.gb");
        var plugin = SidecarPlugin("Tests.BadFiles", ".files", _ => SdkPluginSidecar.OfFiles(
            [SdkPluginSidecarFile.OfText(first, "1"), SdkPluginSidecarFile.OfText(second, "2")]));

        var result = Execute("gb", StructuredProbeProgram, rom, null, new SdkPluginRegistry([plugin]));

        Assert.True(result.Failed);
        Assert.Contains("Tests.BadFiles.Emit", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
        Assert.False(Directory.Exists(rom + ".files"));
    }

    [Fact]
    public void Multi_target_cli_build_rejects_colliding_final_outputs_and_cleans_up_staged_files()
    {
        var dir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "multi-collide")).FullName;
        var source = Path.Combine(dir, "main.rcs");
        var project = Path.Combine(dir, "game.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "targets": ["gb", "nes"],
              "sources": ["main.rcs"],
              "outputs": { "gb": "shared.rom", "nes": "shared.rom" }
            }
            """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliRunner.Run(["--no-default-libraries", project], stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("Multiple outputs resolve to the same path", stderr.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dir, "shared.rom")));
        Assert.Empty(Directory.GetFiles(dir, "*.retrosharp-stage-*"));
    }

    private static string FormatFailure(TargetBuildResult result) =>
        string.Join(Environment.NewLine, result.Errors.Concat(result.Diagnostics.Select(d => d.ToString())));

    private static void AssertNoInternalNames(SdkPluginLinkedStorage node)
    {
        Assert.DoesNotContain("__rs_", node.TypeName, StringComparison.Ordinal);
        Assert.DoesNotContain("::", node.TypeName, StringComparison.Ordinal);
        if (node.Element is not null)
        {
            AssertNoInternalNames(node.Element);
        }

        if (node.Tag is not null)
        {
            AssertNoInternalNames(node.Tag);
        }

        foreach (var field in node.Fields)
        {
            Assert.DoesNotContain("__rs_", field.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("::", field.Name, StringComparison.Ordinal);
            AssertNoInternalNames(field.Storage);
        }

        foreach (var unionCase in node.Cases)
        {
            Assert.DoesNotContain("__rs_", unionCase.TypeName, StringComparison.Ordinal);
            Assert.DoesNotContain("::", unionCase.TypeName, StringComparison.Ordinal);
            AssertNoInternalNames(unionCase.Storage);
        }
    }

    private TargetBuildResult Execute(
        string targetId,
        string source,
        string romPath,
        string? symbolsPath,
        SdkPluginRegistry registry,
        bool noDefaultLibraries = true) =>
        TargetBuildExecutor.Execute(BuildInput(targetId, source, romPath, symbolsPath, noDefaultLibraries), registry, new StringWriter());

    private static RetroSharpBuildInput BuildInput(
        string targetId,
        string source,
        string romPath,
        string? symbolsPath,
        bool noDefaultLibraries) =>
        new(
            Sources: SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("probe.rcs", source)]),
            BaseDirectory: null,
            Target: targetId,
            OutputPath: romPath,
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: symbolsPath,
            LibraryPaths: [],
            LibraryImports: [],
            PrimaryPath: "probe.rcs",
            PluginPaths: [],
            AssetImports: [],
            CapacityReport: false,
            NoDefaultLibraries: noDefaultLibraries);

    private static SdkPluginDescriptor SidecarPlugin(string pluginId, string suffix, Func<SdkPluginLinkedOutput, SdkPluginSidecar> render) =>
        Plugin(pluginId, analysis => analysis.DeclareSidecar(suffix, render));

    private static SdkPluginDescriptor Plugin(string pluginId, Action<SdkPluginProgramAnalysis> analyze) =>
        new(
            Id: pluginId,
            Version: "1.0.0",
            RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
            SourcePackage: new SdkPluginSourcePackageDescriptor(pluginId, ""),
            ResourceDeclarations: [],
            Operations: [],
            Capabilities: [],
            Validators: [],
            TargetLoweringHooks: [],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer($"{pluginId}.Emit", analyze)]);

    private static Dictionary<string, ushort> ParseSymbolFile(string path) =>
        SymbolFileProjection.ParseSymbols(File.ReadAllText(path)).ToDictionary(symbol => symbol.Key, symbol => checked((ushort)symbol.Value.Address), StringComparer.Ordinal);
}
