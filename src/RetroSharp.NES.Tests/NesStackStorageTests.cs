namespace RetroSharp.NES.Tests;

using System.Text;
using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// NES page-1 user storage ($0107-$01BF) and the build-time static bound of the 64-byte hardware
/// stack ($01C0-$01FF) (#3754): pools too large for page 1 span both regions cleanly without touching
/// the stack, a call chain exceeding 64 bytes fails the build naming the chain and remedy, and the
/// capacity report exposes the stack bound alongside both user RAM regions.
/// </summary>
public sealed class NesStackStorageTests
{
    [Fact]
    public void Pools_spanning_both_user_regions_read_back_every_slot_and_leave_the_sentinel_under_the_stack_intact()
    {
        // PoolA (9 * 11 = 99 bytes + 1 start byte = 100 bytes) + guard[85] (85 bytes) fill all 185 bytes
        // of user-storage ($0107-$01BF), placing guard[84] at $01BF right under the 64-byte stack ($01C0-$01FF).
        // PoolB (12 * 11 = 132 bytes) spills to zero-page user-locals. Total pools = 232 bytes, across both regions.
        const string source = """
            import RetroSharp.Portable2D;

            class Unit : IActor
            {
                i16 x;
                i16 y;
                i16 vx;
                i16 vy;
                u8 frame;
                u8 tag;
                bool live;

                pure bool IsActive() => live;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 screenX, i16 screenY) { }
            }

            u16 Mix(u16 a, u8 b) => (a * 3) / 2 + b + 5;

            void Main()
            {
                Video.Init();

                ActorSlots<Unit, 9> first;
                u8 guard[85];
                ActorSlots<Unit, 12> second;

                for (u8 i in 0..85)
                {
                    guard[i] = 0xA0 + i;
                }

                for (u8 i in 0..9)
                {
                    first.slots[i].x = (i16)i * 19 + 7;
                    first.slots[i].y = (i16)i * 23 + 11;
                    first.slots[i].vx = (i16)i - 4;
                    first.slots[i].vy = (i16)i + 2;
                    first.slots[i].frame = i + 1;
                    first.slots[i].tag = i + 30;
                    first.slots[i].live = true;
                }

                for (u8 i in 0..12)
                {
                    second.slots[i].x = (i16)i * 17 + 13;
                    second.slots[i].y = (i16)i * 29 + 5;
                    second.slots[i].vx = (i16)i + 1;
                    second.slots[i].vy = (i16)i - 3;
                    second.slots[i].frame = i + 2;
                    second.slots[i].tag = i + 60;
                    second.slots[i].live = true;
                }

                u16 work = 0;
                for (u8 frame = 0; frame < 6; frame += 1)
                {
                    Video.WaitVBlank();
                    work += Mix((u16)frame + 10, (u8)(Mix(frame + 3, 2) & 0x0F));
                }

                u8 mismatches = 0;
                u16 checksum = 0;
                for (u8 i in 0..9)
                {
                    if (first.slots[i].x != (i16)i * 19 + 7
                        || first.slots[i].y != (i16)i * 23 + 11
                        || first.slots[i].vx != (i16)i - 4
                        || first.slots[i].vy != (i16)i + 2
                        || first.slots[i].frame != i + 1
                        || first.slots[i].tag != i + 30
                        || !first.slots[i].live)
                    {
                        mismatches += 1;
                    }

                    checksum += first.slots[i].tag;
                }

                for (u8 i in 0..12)
                {
                    if (second.slots[i].x != (i16)i * 17 + 13
                        || second.slots[i].y != (i16)i * 29 + 5
                        || second.slots[i].vx != (i16)i + 1
                        || second.slots[i].vy != (i16)i - 3
                        || second.slots[i].frame != i + 2
                        || second.slots[i].tag != i + 60
                        || !second.slots[i].live)
                    {
                        mismatches += 1;
                    }

                    checksum += second.slots[i].tag;
                }

                for (u8 i in 0..85)
                {
                    if (guard[i] != 0xA0 + i)
                    {
                        mismatches += 1;
                    }
                }

                u8 sentinel = guard[84];
                u8 done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var capacity = NesCapacityReportProjection.Create(build);

        Assert.True(
            build.Report.UserLocalBytes > 0 && build.Report.UserStorageBytes > 0,
            $"Test setup failed: the pools did not span both user RAM regions ({build.Report.UserLocalBytes} + {build.Report.UserStorageBytes} bytes).");
        var varsByName = build.Report.UserVariables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        Assert.True(
            NesRuntimeMemoryLayout.UserStorage.Contains(varsByName["first.slots[0].x"].Address),
            $"Test setup failed: 'first' pool landed at ${varsByName["first.slots[0].x"].Address:X4}, outside user-storage.");
        Assert.True(
            NesRuntimeMemoryLayout.UserLocals.Contains(varsByName["second.slots[0].x"].Address),
            $"Test setup failed: 'second' pool landed at ${varsByName["second.slots[0].x"].Address:X4}, outside user-locals.");
        Assert.Equal((ushort)(NesRuntimeMemoryLayout.StackStart - 1), varsByName["guard[84]"].Address);
        Assert.True(capacity.Stack.MainBytes > 0, $"Expected positive mainline stack bound, got {capacity.Stack.MainBytes}.");
        Assert.True(capacity.Stack.NmiBytes > 0, "Expected NMI stack contribution for a WaitVBlank program.");
        Assert.InRange(capacity.Stack.BoundBytes, 1, NesRuntimeMemoryLayout.Stack.Length);

        var cpu = new NesTestCpu(build.Rom);
        cpu.FillRamAtPowerOn(0x55);
        byte minStackPointer = 0xFF;
        cpu.OnStep = step =>
        {
            if (step.StackPointer < minStackPointer)
            {
                minStackPointer = step.StackPointer;
            }
        };

        var doneAddress = varsByName["done"].Address;
        cpu.RunUntilRamEquals(doneAddress, 1);
        cpu.RunFrames(cpu.PhysicalFrames + 4);

        var lowestStackAddress = 0x0100 + minStackPointer + 1;
        var observedPeakBytes = 0x0200 - lowestStackAddress;
        Assert.True(
            lowestStackAddress >= NesRuntimeMemoryLayout.StackStart,
            $"Stack reached ${lowestStackAddress:X4}, below ${NesRuntimeMemoryLayout.StackStart:X4}.");
        Assert.True(
            observedPeakBytes <= capacity.Stack.BoundBytes,
            $"Observed runtime stack peak ({observedPeakBytes} B) exceeded static bound ({capacity.Stack.BoundBytes} B).");
        Assert.Equal(0, cpu.Ram(varsByName["mismatches"].Address));
        Assert.Equal(0xF4, cpu.Ram(varsByName["sentinel"].Address));
        Assert.Equal(0xF4, cpu.Ram((ushort)(NesRuntimeMemoryLayout.StackStart - 1)));
        var checksumAddr = varsByName["checksum"].Address;
        var checksum = cpu.Ram(checksumAddr) | (cpu.Ram((ushort)(checksumAddr + 1)) << 8);
        // sum(30..38) + sum(60..71) = 306 + 786 = 1092
        Assert.Equal(1092, checksum);
        Assert.True(cpu.NmiCount >= 6, "Expected NMI interrupts to fire during the run.");
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void A_call_chain_whose_bounded_stack_depth_passes_64_bytes_fails_naming_the_chain()
    {
        var overflowSource = BuildCallChainProgram(depth: 33, inlineHelpers: false);

        var exception = Assert.Throws<CapacityExceededException>(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(overflowSource));

        Assert.Equal(CapacityResources.StackName, exception.Resource);
        Assert.Equal(NesRuntimeMemoryLayout.Stack.Length, exception.Capacity);
        Assert.True(exception.Requested > exception.Capacity, $"Expected requested > {exception.Capacity}, got {exception.Requested}.");
        Assert.Contains("NES stack is exhausted", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Main -> Step0 -> Step1 ->", exception.Message, StringComparison.Ordinal);
        Assert.Contains("-> Step31 -> Step32", exception.Message, StringComparison.Ordinal);
        Assert.Contains("inline", exception.Message, StringComparison.Ordinal);

        // The same call chain placed after Video.WaitVBlank() inside the frame loop must still be bounded and rejected.
        var postVBlankSource = BuildCallChainProgram(depth: 33, inlineHelpers: false, afterWaitVBlank: true);
        var postVBlankException = Assert.Throws<CapacityExceededException>(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(postVBlankSource));
        Assert.Equal(CapacityResources.StackName, postVBlankException.Resource);
        Assert.Contains("Main -> Step0 -> Step1 ->", postVBlankException.Message, StringComparison.Ordinal);
        Assert.Contains("-> Step31 -> Step32", postVBlankException.Message, StringComparison.Ordinal);
        Assert.Contains("NMI handler", postVBlankException.Message, StringComparison.Ordinal);

        // Following the remedy (marking the helpers inline) eliminates the JSR chain and builds cleanly.
        var inlinedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            BuildCallChainProgram(depth: 33, inlineHelpers: true));
        Assert.True(inlinedBuild.Report.StackUsage.TotalBytes < NesRuntimeMemoryLayout.Stack.Length);
        var run = NesCodegenRun.Run(inlinedBuild);
        run.AssertValues("done=1");
    }

    [Fact]
    public void Capacity_report_reports_stack_bound_for_main_nmi_irq_and_banked_veneers()
    {
        // Plain mapper-0 program without WaitVBlank: no NMI, no IRQ.
        var plainBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            "void Main() { u8 a = 3; u8 b = 5; u8 c = a + b; }");
        var plainReport = NesCapacityReportProjection.Create(plainBuild);

        Assert.Equal(NesRuntimeMemoryLayout.Stack.Length, plainReport.Stack.CapacityBytes);
        Assert.Equal(0, plainReport.Stack.NmiBytes);
        Assert.Equal(0, plainReport.Stack.IrqBytes);
        Assert.Equal(plainReport.Stack.MainBytes, plainReport.Stack.BoundBytes);
        Assert.Equal(plainReport.Stack.CapacityBytes - plainReport.Stack.BoundBytes, plainReport.Stack.HeadroomBytes);
        Assert.Equal("Main", plainReport.Stack.DeepestCallChain[0]);
        var stackResource = Assert.Single(plainReport.Resources, resource => resource.Name == CapacityResources.StackName);
        Assert.Equal(plainReport.Stack.BoundBytes, stackResource.Used);
        Assert.Equal(plainReport.Stack.CapacityBytes, stackResource.Capacity);
        Assert.Equal(plainReport.Stack.HeadroomBytes, stackResource.Headroom);

        // Serialized JSON includes stack and userStorage.
        using var json = JsonDocument.Parse(NesCapacityReportProjection.Serialize(plainReport));
        Assert.Equal(plainReport.Stack.BoundBytes, json.RootElement.GetProperty("stack").GetProperty("boundBytes").GetInt32());
        Assert.Equal(NesRuntimeMemoryLayout.UserStorage.Length, json.RootElement.GetProperty("userStorage").GetProperty("capacityBytes").GetInt32());

        // Banked R6 program: fixed veneer (PHP + PHA + JSR mmc3_select_r6 + PHA = 5 bytes) is bounded.
        var bankedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(
            "void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }");
        var bankedReport = NesCapacityReportProjection.Create(bankedBuild);
        Assert.True(bankedReport.Stack.MainBytes >= 5, $"Expected banked veneer depth >= 5, got {bankedReport.Stack.MainBytes}.");
        Assert.True(bankedReport.Stack.NmiBytes >= 4, $"Expected NMI depth >= 4, got {bankedReport.Stack.NmiBytes}.");
        Assert.Equal(bankedReport.Stack.MainBytes + bankedReport.Stack.NmiBytes + bankedReport.Stack.IrqBytes, bankedReport.Stack.BoundBytes);
        var bankedStackResource = Assert.Single(bankedReport.Resources, resource => resource.Name == CapacityResources.StackName);
        Assert.Equal(bankedReport.Stack.BoundBytes, bankedStackResource.Used);
        Assert.Equal(bankedReport.Stack.HeadroomBytes, bankedStackResource.Headroom);

        // Scrolling program with HUD split: NMI and MMC3 IRQ both contribute to the bound.
        var font = TestRepository.File("samples/scrolling-hud/assets/fonts/font.png");
        var splitDirectory = CollectiblePrograms.Worlds(
            font,
            8,
            40,
            10,
            ("map.tmj", Enumerable.Repeat(2, 40 * 10).ToArray(), null));
        // The directory is the one Worlds shares by content, with NesScrollSplitTests too: never delete it.
        File.Copy(font, Path.Combine(splitDirectory, "font.png"), overwrite: true);
        const string splitSource = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "0123456789LINES");

            void Main()
            {
                Video.Init();
                Scene.Load("map.tmj");
                Hud.Print(Ui, 1, 0, "LINES");
                u8 x = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    x += 1;
                    Camera.SetPosition(x, 0);
                    Camera.Apply();
                }
            }
            """;
        var splitBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            splitSource,
            baseDirectory: splitDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var splitReport = NesCapacityReportProjection.Create(splitBuild);
        Assert.True(splitReport.Stack.MainBytes > 0, $"Expected mainline depth > 0 past WaitVBlank/Camera.Apply, got {splitReport.Stack.MainBytes}.");
        Assert.True(splitReport.Stack.NmiBytes >= 4, $"Expected NMI depth >= 4, got {splitReport.Stack.NmiBytes}.");
        Assert.Equal(4, splitReport.Stack.IrqBytes);
        Assert.Equal(splitReport.Stack.MainBytes + splitReport.Stack.NmiBytes + splitReport.Stack.IrqBytes, splitReport.Stack.BoundBytes);
    }

    [Fact]
    public void Transients_held_across_a_nested_shared_call_add_to_the_stack_bound()
    {
        const string flatSource = """
            u16 Mix(u16 x, u8 k) => (x * k) / 3 + (x > 20 ? k + 5 : k + 1);
            void Main()
            {
                u16 a0 = 30;
                u16 a1 = 21;
                u16 a2 = 12;
                u8 k0 = 2;
                u8 k1 = 3;
                u8 k2 = 5;
                u8 inner = (u8)(Mix(k1, k0) & 7);
                u16 r1 = Mix(a0, inner);
                u16 r2 = Mix(a1, k1);
                u16 r3 = Mix(a2, k2);
                u16 outVal = r1 + r2 + r3;
                u8 done = 1;
            }
            """;
        const string nestedSource = """
            u16 Mix(u16 x, u8 k) => (x * k) / 3 + (x > 20 ? k + 5 : k + 1);
            void Main()
            {
                u16 a0 = 30;
                u16 a1 = 21;
                u16 a2 = 12;
                u8 k0 = 2;
                u8 k1 = 3;
                u8 k2 = 5;
                u16 r1 = Mix(a0, (u8)(Mix(k1, k0) & 7));
                u16 r2 = Mix(a1, k1);
                u16 r3 = Mix(a2, k2);
                u16 outVal = r1 + r2 + r3;
                u8 done = 1;
            }
            """;

        var flat = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(flatSource);
        var nested = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(nestedSource);

        Assert.Contains(flat.Report.SharedUserBodies, body => body.Function == "Mix");
        Assert.Contains(nested.Report.SharedUserBodies, body => body.Function == "Mix");
        // Keeping u16 `x` (2 bytes) on the stack while computing the nested `Mix(k1, k0)` adds 2 bytes to MainBytes.
        Assert.True(
            nested.Report.StackUsage.MainBytes >= flat.Report.StackUsage.MainBytes + 2,
            $"Expected nested kept-argument call ({nested.Report.StackUsage.MainBytes} B) to exceed flat call ({flat.Report.StackUsage.MainBytes} B) by at least 2 bytes.");
    }

    [Fact]
    public void Cross_bank_shared_call_veneer_adds_exact_stack_overhead_and_keeps_function_names_in_call_chain()
    {
        const string source = """
            class Tally { static u16 total; }
            void Step(u8 value)
            {
                Tally.total += value;
                Tally.total += 1; Tally.total -= 1;
                Tally.total += 2; Tally.total -= 2;
                Tally.total += 3; Tally.total -= 3;
            }
            void Main()
            {
                u8 seed = 5;
                Step(seed);
                seed += 1; seed -= 1;
                seed += 2; seed -= 2;
                seed += 3; seed -= 3;
                seed += 4; seed -= 4;
                Step(seed + 1);
                u8 done = 1;
                while (true) { }
            }
            """;

        var fixedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        var bankedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg with { R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes });

        NesBankCrossing.AssertCodeBanked(bankedBuild);
        var step = Assert.Single(bankedBuild.Report.SharedUserBodies, body => body.Function == "Step");
        Assert.NotEmpty(step.PhysicalBanks);
        // Cross-bank call veneer holds caller's return address (2) + saved R6 bank (1) + JSR mmc3_select_r6 (2) + PHA (1) = 6 B,
        // vs 2 B for a direct JSR to a leaf body.
        Assert.True(
            bankedBuild.Report.StackUsage.MainBytes >= fixedBuild.Report.StackUsage.MainBytes + 4,
            $"Expected banked call veneer depth ({bankedBuild.Report.StackUsage.MainBytes} B) >= fixed ({fixedBuild.Report.StackUsage.MainBytes} B) + 4.");
        Assert.DoesNotContain(bankedBuild.Report.StackUsage.DeepestCallChain, frame => frame.StartsWith("$", StringComparison.Ordinal));
    }

    [Fact]
    public void Stack_analyzer_rejects_an_interrupt_handler_that_enters_a_switchable_r6_bank()
    {
        var layout = NesCartridgeLayout.Create(NesCartridgeProfile.Mmc3Tvrom, useFourScreenNametables: false);
        var builder = PrgBuilder.CreateSectioned(layout.FixedRuntimeCpuBaseAddress, pinnedR7: true);
        builder.Label(NesFixedRuntimeEmitter.Mmc3ResetLabel);
        builder.JumpAbsolute(NesFixedRuntimeEmitter.Mmc3ResetLabel);
        builder.Label(NesFixedRuntimeEmitter.Mmc3SelectR6Label);
        builder.Return();
        builder.Label(NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel);
        builder.JumpAbsolute("banked_handler");
        using (builder.EnterPlacementUnit("program:shared:handler", NesPrgResidence.ProgramR6, NesPrgPlacementPhase.Cold))
        {
            builder.Label("banked_handler");
            builder.Emit(0x40); // RTI
        }

        var fixedPayloadEnd = builder.CurrentAddress;
        builder.PadToAddress(layout.FixedTrailerStartAddress);
        var r6Section = layout.PrgSections.First(section => section.Kind is NesPrgSectionKind.PayloadR6);
        var linked = NesPrgLinker.Link(
            builder,
            new NesPrgLinkLayout(
                layout.FixedRuntimePhysicalOffset,
                layout.FixedTrailerStartAddress,
                fixedPayloadEnd,
                [r6Section],
                NesFixedRuntimeEmitter.Mmc3SelectR6Label));

        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            NesStackDepthAnalyzer.Analyze(linked, layout, usesNmiHandler: true, usesIrqHandler: false, new Dictionary<string, string>(), trackedFlag: null));
        Assert.Contains("switchable R6 bank", error.Message, StringComparison.Ordinal);
    }

    private static string BuildCallChainProgram(int depth, bool inlineHelpers, bool afterWaitVBlank = false)
    {
        var prefix = inlineHelpers ? "inline " : string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("class Acc { static u16 total; static u8 branch; }");
        for (var i = depth - 1; i >= 0; i--)
        {
            sb.AppendLine($"{prefix}void Step{i}()");
            sb.AppendLine("{");
            sb.AppendLine($"    Acc.total += {(i % 7) + 1};");
            sb.AppendLine($"    Acc.total -= {(i % 5) + 1};");
            sb.AppendLine($"    Acc.total += {(i % 11) + 2};");
            sb.AppendLine($"    Acc.total -= {(i % 3) + 1};");
            sb.AppendLine($"    Acc.total += {(i % 13) + 3};");
            if (i + 1 < depth)
            {
                sb.AppendLine($"    Step{i + 1}();");
            }

            sb.AppendLine("}");
        }

        sb.AppendLine("void Main()");
        sb.AppendLine("{");
        if (afterWaitVBlank)
        {
            sb.AppendLine("    Video.Init();");
            sb.AppendLine("    Video.WaitVBlank();");
        }

        sb.AppendLine("    Acc.branch = 0;");
        sb.AppendLine("    Step0();");
        sb.AppendLine("    if (Acc.branch == 1)");
        sb.AppendLine("    {");
        for (var i = 0; i < depth; i++)
        {
            sb.AppendLine($"        Step{i}();");
        }

        sb.AppendLine("    }");
        sb.AppendLine("    u8 done = 1;");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
