namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class NesPrgLinkerTests
{
    private const ushort FixedBaseAddress = 0xC000;
    private const ushort FixedTrailerStartAddress = 0xFF80;
    private const string SelectR6HelperLabel = "mmc3_select_r6";
    private const string TestProgramUnitName = "program:test";
    private const int ProgramBankSize = 8 * 1_024;
    private const int VeneerSize = 12;

    // One atom that does not fit after a first bank filled to its last byte, whether or not the link
    // keeps a veneer table in it, so the bank cut falls before it either way.
    private static readonly byte[] SecondBankAtom = Enumerable.Repeat((byte)0xEA, 20).ToArray();

    [Fact]
    public void Fixed_to_program_jump_uses_a_veneer_that_preserves_a_and_flags()
    {
        var builder = CreateBuilder();
        builder.JumpAbsolute("program_entry");
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Label("program_entry");
            builder.Emit(0xEA);
        }

        var fixedPayloadEndAddress = checked((ushort)builder.CurrentAddress);
        var result = Link(builder, fixedPayloadEndAddress, ProgramBank(3));
        var veneerAddress = fixedPayloadEndAddress;
        var veneerOffset = veneerAddress - FixedBaseAddress;

        Assert.Equal(
            [
                0x08,                   // PHP
                0x48,                   // PHA
                0xA9, 0x03,             // LDA #physical-bank
                0x20, 0x00, 0xC0,       // JSR mmc3_select_r6
                0x68,                   // PLA
                0x28,                   // PLP
                0x4C, 0x00, 0x80,       // JMP program_entry
            ],
            result.FixedBytes.AsSpan(veneerOffset, 12).ToArray());
        Assert.Equal([0x4C, Low(veneerAddress), High(veneerAddress)], result.FixedBytes[1..4]);
        Assert.Equal(12, result.FixedVeneerBytes);
    }

    // An owner begins where control enters a routine from outside: a call, or a handler a hardware vector
    // names. A label only branches reach, one whose address a lo/hi data pointer loads, and one inside an
    // explicit owner open nothing.
    [Fact]
    public void Linked_code_is_owned_by_the_routine_a_call_or_a_vector_enters_and_not_by_a_branch_target_or_a_data_pointer()
    {
        var builder = CreateBuilder();
        var generatedEntry = builder.CreateLabel("worldpack_lookup");
        builder.Label("coordinates");
        builder.Emit(0xEA);
        builder.Label("coordinates_loop");
        builder.BranchRelative(0xD0, "coordinates_loop");
        builder.Label(generatedEntry);
        builder.Emit(0xEA);
        builder.Label("pointer_table");
        builder.Emit(0xEA);
        builder.Label("vector_handler");
        builder.Enter("vector_handler");
        builder.Emit(0xEA);
        builder.BeginOwner("loop_a_x");
        builder.Label("user_fn_loop_a_x");
        builder.CallSubroutine("coordinates");
        builder.CallSubroutine(generatedEntry);
        builder.Label("inside_loop_a_x");
        builder.Emit(0xEA);
        builder.CallSubroutine("inside_loop_a_x");
        builder.EmitLabelLowByte("pointer_table");
        builder.BeginOwner(BuildReportOwners.Runtime);

        var result = Link(builder, checked((ushort)builder.CurrentAddress));

        Assert.Equal(
            [(BuildReportOwners.Runtime, 1), ("coordinates", 3), ("worldpack_lookup", 2), ("vector_handler", 1), ("loop_a_x", 11)],
            result.CodeOwners.Select(run => (run.Owner, run.Length)));
    }

    // Nothing the link adds is left without an owner: the jump that ends a bank belongs to the bank's
    // last routine, and the veneer table of each bank to the linker's own owner.
    [Fact]
    public void The_fallthrough_jump_and_the_veneers_have_an_owner()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("program:first", NesPrgResidence.ProgramR6))
        {
            builder.BeginOwner("First");
            builder.Label("branch");
            builder.BranchRelative(0xD0, "second_bank");
            builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 8 - VeneerSize).ToArray());
        }

        using (builder.EnterPlacementUnit("program:second", NesPrgResidence.ProgramR6))
        {
            builder.BeginOwner("Second");
            builder.Label("second_bank");
            builder.Emit(SecondBankAtom);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0), ProgramBank(3));

        Assert.Equal(
            [
                (BuildReportOwners.Runtime, (int?)null, 1),
                (BuildReportOwners.BankVeneers, 0, VeneerSize),
                ("First", 0, ProgramBankSize - VeneerSize),
                (BuildReportOwners.BankVeneers, 3, VeneerSize),
                ("Second", 3, SecondBankAtom.Length),
            ],
            result.CodeOwners.Select(run => (run.Owner, run.Bank, run.Length)));
    }

    // What each function costs is counted as the link places it (#3748): the jump that ends a bank is the copy's
    // whose bank it ends, and the veneers belong to no function.
    [Fact]
    public void The_fallthrough_jump_is_the_copys_and_the_veneers_no_functions()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("program:first", NesPrgResidence.ProgramR6))
        {
            builder.EnterCopy("First");
            builder.Label("branch");
            builder.BranchRelative(0xD0, "second_bank");
            builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 8 - VeneerSize).ToArray());
            builder.LeaveCopy("First");
        }

        using (builder.EnterPlacementUnit("program:second", NesPrgResidence.ProgramR6))
        {
            builder.EnterCopy("Second");
            builder.Label("second_bank");
            builder.Emit(SecondBankAtom);
            builder.LeaveCopy("Second");
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0), ProgramBank(3));

        Assert.Equal(1 + (2 * VeneerSize), result.Functions.RuntimeBytes);
        Assert.Equal(
            [("First", 1, ProgramBankSize - VeneerSize), ("Second", 1, SecondBankAtom.Length)],
            result.Functions.Functions
                .Where(function => function.Function != BuildReportOwners.Main)
                .Select(function => (function.Function, function.Copies, function.OwnBytes)));
    }

    [Fact]
    public void Named_placement_units_keep_stream_order_and_report_residence_and_size()
    {
        var splitBuilder = CreateBuilder();
        using (splitBuilder.EnterPlacementUnit("program:entry", NesPrgResidence.ProgramR6))
        {
            splitBuilder.JumpAbsolute("program_loop");
        }

        using (splitBuilder.EnterPlacementUnit("program:loop", NesPrgResidence.ProgramR6))
        {
            splitBuilder.Label("program_loop");
            splitBuilder.Emit(0xEA);
        }

        var controlBuilder = CreateBuilder();
        using (controlBuilder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            controlBuilder.JumpAbsolute("program_loop");
            controlBuilder.Label("program_loop");
            controlBuilder.Emit(0xEA);
        }

        var split = Link(splitBuilder, checked((ushort)splitBuilder.CurrentAddress), ProgramBank(0));
        var control = Link(controlBuilder, checked((ushort)controlBuilder.CurrentAddress), ProgramBank(0));

        Assert.Equal(control.FixedBytes, split.FixedBytes);
        Assert.Equal(control.ProgramSegments.Single().Bytes, split.ProgramSegments.Single().Bytes);
        Assert.Equal(
            [
                new NesPrgPlacementUnit("program:entry", NesPrgResidence.ProgramR6, 3),
                new NesPrgPlacementUnit("program:loop", NesPrgResidence.ProgramR6, 1),
            ],
            split.PlacementUnits);
    }

    // A veneer a program bank jumps to is in the table at the start of that bank and of its
    // destination: the source bank runs it up to the bank switch, and the destination bank, which
    // holds the same bytes at the same address, runs the rest.
    [Fact]
    public void Cross_bank_branch_and_fallthrough_share_one_veneer_that_both_banks_hold()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("program:first", NesPrgResidence.ProgramR6))
        {
            builder.Label("branch");
            builder.BranchRelative(0xD0, "second_bank"); // BNE
            builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 8 - VeneerSize).ToArray());
        }

        using (builder.EnterPlacementUnit("program:second", NesPrgResidence.ProgramR6))
        {
            builder.Label("second_bank");
            builder.Emit(SecondBankAtom);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0), ProgramBank(3));
        var first = result.ProgramSegments[0];
        var second = result.ProgramSegments[1];
        byte[] veneer =
        [
            0x08,                   // PHP
            0x48,                   // PHA
            0xA9, 0x03,             // LDA #physical-bank
            0x20, 0x00, 0xC0,       // JSR mmc3_select_r6, which returns into the bank it selected
            0x68,                   // PLA
            0x28,                   // PLP
            0x4C, 0x0C, 0x80,       // JMP second_bank
        ];

        Assert.Equal(ProgramBankSize, first.Bytes.Length);
        Assert.Equal(veneer, first.Bytes[..VeneerSize]);
        Assert.Equal([0xF0, 0x03, 0x4C, 0x00, 0x80], first.Bytes[VeneerSize..(VeneerSize + 5)]);
        Assert.Equal([0x4C, 0x00, 0x80], first.Bytes[^3..]);
        Assert.Equal(veneer.Concat(SecondBankAtom), second.Bytes);
        Assert.Equal(0, result.Symbols["branch"].PhysicalBank);
        Assert.Equal(3, result.Symbols["second_bank"].PhysicalBank);
        Assert.Equal((ushort)0x800C, result.Symbols["second_bank"].CpuAddress);
        Assert.Equal(0, result.FixedVeneerBytes);
        Assert.Equal(
            [
                new NesPrgPlacementUnit("program:first", NesPrgResidence.ProgramR6, ProgramBankSize - VeneerSize),
                new NesPrgPlacementUnit("program:second", NesPrgResidence.ProgramR6, SecondBankAtom.Length),
            ],
            result.PlacementUnits);
        Assert.Equal(result.ProgramBytes, result.PlacementUnits.Sum(unit => unit.Size) + (2 * VeneerSize));
    }

    // #3700: the far jumps of a program over several banks grow with the program, and fixed PRG,
    // which the SDK's runtime fills, has no room for them.
    [Fact]
    public void Far_jumps_between_program_banks_link_with_no_fixed_prg_left()
    {
        var builder = CreateBuilder();
        builder.Emit(Enumerable.Repeat((byte)0xEA, FixedTrailerStartAddress - builder.CurrentAddress).ToArray());
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.JumpAbsolute("far_a");
            builder.JumpAbsolute("far_b");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_100).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_100).ToArray());
            builder.Label("far_a");
            builder.Emit(0xEA);
            builder.Label("far_b");
            builder.Emit(0xEA);
        }

        var result = Link(builder, FixedTrailerStartAddress, ProgramBank(0), ProgramBank(3));

        Assert.Equal(0, result.FixedVeneerBytes);
        Assert.Equal(0, result.FixedHeadroomBytes);
        Assert.Equal(2, result.ProgramSegments.Count);
        Assert.Equal(result.ProgramSegments[0].Bytes[..(3 * VeneerSize)], result.ProgramSegments[1].Bytes[..(3 * VeneerSize)]);
        // The table holds the bank-edge fallthrough's veneer, then far_a's and far_b's.
        Assert.Equal(
            [0x4C, 0x0C, 0x80, 0x4C, 0x18, 0x80],
            result.ProgramSegments[0].Bytes[(3 * VeneerSize)..((3 * VeneerSize) + 6)]);
    }

    // The table's size is what a bank gives up, so a bank keeps cells only for the veneers it jumps to
    // and those that land in it: the middle bank holds both crossings, each end bank one.
    [Fact]
    public void A_program_bank_keeps_only_the_veneers_it_jumps_to_or_that_land_in_it()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_000).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_000).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_000).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_000).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_000).ToArray());
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0), ProgramBank(3), ProgramBank(4));

        // The second crossing takes the second cell, since the middle bank already holds the first.
        Assert.Equal(
            [(0, VeneerSize), (3, 2 * VeneerSize), (4, 2 * VeneerSize)],
            result.CodeOwners
                .Where(run => run.Owner == BuildReportOwners.BankVeneers)
                .Select(run => (run.Bank!.Value, run.Length)));
        Assert.Equal([0x4C, 0x00, 0x80], result.ProgramSegments[0].Bytes[^3..]);
        Assert.Equal([0x4C, 0x0C, 0x80], result.ProgramSegments[1].Bytes[^3..]);
        Assert.Equal(result.ProgramSegments[1].Bytes[..VeneerSize], result.ProgramSegments[0].Bytes[..VeneerSize]);
        Assert.Equal(
            result.ProgramSegments[1].Bytes[VeneerSize..(2 * VeneerSize)],
            result.ProgramSegments[2].Bytes[VeneerSize..(2 * VeneerSize)]);
    }

    // The veneer fixed code jumps to stays in fixed PRG, where it is part of the payload.
    [Fact]
    public void A_fixed_veneer_with_no_room_is_a_fixed_prg_overflow()
    {
        var builder = CreateBuilder();
        builder.JumpAbsolute("program_entry");
        builder.Emit(Enumerable.Repeat((byte)0xEA, FixedTrailerStartAddress - builder.CurrentAddress - 11).ToArray());
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Label("program_entry");
            builder.Emit(0xEA);
        }

        var exception = Assert.Throws<NesFixedPrgCapacityException>(
            () => Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(3)));

        RetroSharp.TestSupport.DiagnosticAssert.Program(exception, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(exception.AvailableBytes + 1, exception.PayloadBytes);
    }

    // Routines that only run while the pinned R7 bank is mapped live in the room it leaves after its data: fixed
    // code and banked code reach them with a plain JSR, no veneer, and their branches stay relative.
    [Fact]
    public void Resident_routines_live_in_the_pinned_r7_room_and_fixed_and_banked_code_call_them_directly()
    {
        var builder = CreateBuilder(pinnedR7: true);
        builder.CallSubroutine("resident_routine");
        builder.JumpAbsolute("program_entry");
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Label("program_entry");
            builder.CallSubroutine("resident_routine");
            builder.Emit(0xEA);
        }

        var fixedPayloadEndAddress = checked((ushort)builder.CurrentAddress);
        builder.MeasureResidentRoutines("test routines", () =>
        {
            builder.Label("resident_routine");
            builder.BranchRelative(0xD0, "resident_done");
            builder.Emit(0xEA);
            builder.Label("resident_done");
            builder.Return();
        });

        var result = Link(builder, fixedPayloadEndAddress, PinnedR7Room(0xA100), ProgramBank(3));
        var routine = result.Symbols["resident_routine"];

        Assert.Equal(new NesPrgSymbol(NesPrgResidence.PinnedR7, 1, 0xA100, ProgramBankSize + 0x100), routine);
        var code = Assert.IsType<NesLinkedProgramSegment>(result.PinnedR7Code);
        Assert.Equal((1, ProgramBankSize + 0x100, (ushort)0xA100), (code.PhysicalBank, code.PhysicalOffset, code.CpuAddress));
        Assert.Equal([0xD0, 0x01, 0xEA, 0x60], code.Bytes);
        Assert.Equal([0x20, 0x00, 0xA1], result.FixedBytes[1..4]);
        Assert.Equal([0x20, 0x00, 0xA1], result.ProgramSegments.Single().Bytes[..3]);
        Assert.Equal(12, result.FixedVeneerBytes);
    }

    // A resident unit the room cannot hold goes to fixed PRG after the payload, and keeps going there; a later one that
    // fits still takes the room.
    [Fact]
    public void A_resident_routine_the_pinned_r7_room_cannot_hold_lives_in_fixed_prg_after_the_payload()
    {
        var builder = CreateBuilder(pinnedR7: true);
        builder.CallSubroutine("large_routine");
        builder.CallSubroutine("small_routine");
        var fixedPayloadEndAddress = checked((ushort)builder.CurrentAddress);
        builder.MeasureResidentRoutines("large routines", () =>
        {
            builder.Label("large_routine");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 0x40).ToArray());
            builder.Return();
        });
        builder.MeasureResidentRoutines("small routines", () =>
        {
            builder.Label("small_routine");
            builder.Return();
        });

        var result = Link(builder, fixedPayloadEndAddress, PinnedR7Room(0xBFE0));

        Assert.Equal(new NesPrgSymbol(NesPrgResidence.Fixed, null, fixedPayloadEndAddress, (6 * ProgramBankSize) + fixedPayloadEndAddress - FixedBaseAddress), result.Symbols["large_routine"]);
        Assert.Equal(0x60, result.FixedBytes[fixedPayloadEndAddress - FixedBaseAddress + 0x40]);
        Assert.Equal(new NesPrgSymbol(NesPrgResidence.PinnedR7, 1, 0xBFE0, ProgramBankSize + 0x1FE0), result.Symbols["small_routine"]);
        Assert.Equal(FixedTrailerStartAddress - fixedPayloadEndAddress - 0x41, result.FixedHeadroomBytes);
    }

    [Fact]
    public void Resident_routines_that_neither_the_pinned_r7_room_nor_fixed_prg_can_hold_are_a_fixed_prg_overflow()
    {
        // The routine would run past the end of the address space, not only past the trailer.
        const int RoutineBytes = 0x101;
        var builder = CreateBuilder(pinnedR7: true);
        builder.CallSubroutine("large_routine");
        builder.Emit(Enumerable.Repeat((byte)0xEA, FixedTrailerStartAddress - builder.CurrentAddress - 0x40).ToArray());
        var fixedPayloadEndAddress = checked((ushort)builder.CurrentAddress);
        builder.MeasureResidentRoutines("large routines", () =>
        {
            builder.Label("large_routine");
            builder.Emit(Enumerable.Repeat((byte)0xEA, RoutineBytes - 1).ToArray());
            builder.Return();
        });

        var exception = Assert.Throws<NesFixedPrgCapacityException>(
            () => Link(builder, fixedPayloadEndAddress, PinnedR7Room(0xBFE0)));

        Assert.Equal(exception.AvailableBytes - 0x40 + RoutineBytes, exception.PayloadBytes);
        Assert.Equal([new NesFixedBankRoutines("large routines", RoutineBytes)], exception.ResidentRoutinesInFixed);
    }

    [Fact]
    public void Fixed_placement_unit_stays_linear_and_keeps_a_short_branch_relative()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("fixed:test", NesPrgResidence.Fixed))
        {
            builder.BranchRelative(0xD0, "fixed_target");
            builder.Emit(0xEA);
            builder.Label("fixed_target");
            builder.Emit(0xEA);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress));

        Assert.Equal([0x60, 0xD0, 0x01, 0xEA, 0xEA], result.FixedBytes[..5]);
        Assert.Equal(
            new NesPrgPlacementUnit("fixed:test", NesPrgResidence.Fixed, 4),
            Assert.Single(result.PlacementUnits));
        Assert.Equal(0, result.FixedBranchExpansionBytes);
    }

    [Fact]
    public void Fixed_long_forward_and_backward_branches_relax_in_one_link()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("fixed:test", NesPrgResidence.Fixed))
        {
            builder.Label("fixed_start");
            builder.BranchRelative(0xD0, "fixed_end");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
            builder.BranchRelative(0xF0, "fixed_start");
            builder.Label("fixed_end");
            builder.Emit(0xEA);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress));
        var startAddress = result.Symbols["fixed_start"].CpuAddress;
        var endAddress = result.Symbols["fixed_end"].CpuAddress;

        Assert.Equal([0xF0, 0x03, 0x4C, Low(endAddress), High(endAddress)], result.FixedBytes[1..6]);
        Assert.Equal([0xD0, 0x03, 0x4C, Low(startAddress), High(startAddress)], result.FixedBytes[136..141]);
        Assert.Equal(6, result.FixedBranchExpansionBytes);
    }

    [Fact]
    public void Fixed_relaxation_repeats_until_growth_stabilizes_and_preserves_padding_anchor()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("fixed:test", NesPrgResidence.Fixed))
        {
            builder.Label("cascade_back");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 10).ToArray());
            builder.BranchRelative(0xD0, "cascade_forward");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 123).ToArray());
            builder.BranchRelative(0xF0, "cascade_back");
            builder.Emit(0xEA, 0xEA);
            builder.Label("cascade_forward");
            builder.Emit(0xEA);
        }

        var fixedPayloadEnd = checked((ushort)builder.CurrentAddress);
        builder.PadToAddress(FixedTrailerStartAddress);
        builder.Label("fixed_anchor");
        builder.Emit(0xEA);
        var result = NesPrgLinker.Link(
            builder,
            new NesPrgLinkLayout(
                FixedPhysicalOffset: 6 * ProgramBankSize,
                FixedTrailerStartAddress,
                fixedPayloadEnd,
                [],
                SelectR6HelperLabel));

        Assert.Equal(6, result.FixedBranchExpansionBytes);
        Assert.Equal(FixedTrailerStartAddress, result.Symbols["fixed_anchor"].CpuAddress);
        Assert.Equal(0xEA, result.FixedBytes[FixedTrailerStartAddress - FixedBaseAddress]);
    }

    [Fact]
    public void Linked_fixed_symbols_drive_pinned_pointer_tables_after_relaxation()
    {
        var builder = CreateBuilder();
        builder.BranchRelative(0xD0, "after_long_branch");
        builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
        builder.Label("after_long_branch");
        builder.Label("world_flags_row");
        builder.Emit(0x7E);
        var sourceAddress = builder.AddressOfLabel("world_flags_row");

        var result = Link(builder, checked((ushort)builder.CurrentAddress));
        var linkedAddress = result.Symbols["world_flags_row"].CpuAddress;
        var pinnedBuilder = new PrgBuilder(0xA000);
        pinnedBuilder.DefineExternalLabel("world_flags_row", linkedAddress);
        pinnedBuilder.EmitLabelLowByte("world_flags_row");
        pinnedBuilder.EmitLabelHighByte("world_flags_row");

        Assert.Equal(sourceAddress + 3, linkedAddress);
        Assert.Equal(new byte[] { Low(linkedAddress), High(linkedAddress) }, pinnedBuilder.Build());
    }

    [Fact]
    public void Fixed_anchor_exhaustion_is_reported_as_capacity_instead_of_a_generic_link_failure()
    {
        var builder = CreateBuilder();
        builder.BranchRelative(0xD0, "after_long_branch");
        builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
        builder.Label("after_long_branch");
        builder.PadToAddress(checked((ushort)(builder.CurrentAddress + 1)));
        builder.Emit(0xEA);

        var exception = Assert.Throws<NesFixedPrgCapacityException>(() =>
            NesPrgLinker.Link(
                builder,
                new NesPrgLinkLayout(
                    FixedPhysicalOffset: 6 * ProgramBankSize,
                    FixedTrailerStartAddress,
                    builder.CurrentAddress,
                    [],
                    SelectR6HelperLabel)));

        Assert.True(exception.PayloadBytes > exception.AvailableBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Aligned_data_moves_to_the_next_aligned_address_when_the_link_grows_past_its_own(int room)
    {
        var builder = CreateBuilder();
        builder.BranchRelative(0xD0, "after_long_branch");
        builder.Emit(new byte[0xC0C0 - builder.CurrentAddress - room]);
        builder.Label("after_long_branch");
        builder.PadToAddress(0xC0C0, alignment: 64);
        builder.Label("aligned");
        builder.Emit(0xAA);

        var result = Link(builder, checked((ushort)builder.CurrentAddress));

        Assert.Equal(3, result.FixedBranchExpansionBytes);
        Assert.Equal(0xC100, result.Symbols["aligned"].CpuAddress);
        Assert.Equal(0xAA, result.FixedBytes[0x100]);
    }

    [Fact]
    public void Fixed_headroom_uses_the_post_relaxation_payload_end_when_padding_absorbs_growth()
    {
        var builder = CreateBuilder();
        builder.BranchRelative(0xD0, "after_long_branch");
        builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
        builder.Label("after_long_branch");
        builder.PadToAddress(0xC200);
        builder.Emit(0xEA, 0xEA, 0xEA, 0xEA);
        var fixedPayloadEnd = checked((ushort)builder.CurrentAddress);

        var result = Link(builder, fixedPayloadEnd);

        Assert.Equal(3, result.FixedBranchExpansionBytes);
        Assert.Equal(FixedTrailerStartAddress - fixedPayloadEnd, result.FixedHeadroomBytes);
    }

    [Fact]
    public void Unit_end_label_resolves_to_the_next_unit_after_a_bank_cut()
    {
        var builder = CreateBuilder();
        builder.JumpAbsolute("next_unit");
        using (builder.EnterPlacementUnit("program:first", NesPrgResidence.ProgramR6))
        {
            builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 3 - VeneerSize).ToArray());
            builder.Label("next_unit");
        }

        using (builder.EnterPlacementUnit("program:second", NesPrgResidence.ProgramR6))
        {
            builder.Emit(SecondBankAtom);
        }

        var result = Link(
            builder,
            checked((ushort)builder.CurrentAddress),
            ProgramBank(0),
            ProgramBank(3));

        Assert.Equal(3, result.Symbols["next_unit"].PhysicalBank);
        Assert.Equal((ushort)0x800C, result.Symbols["next_unit"].CpuAddress);
    }

    [Fact]
    public void Local_short_branch_keeps_the_relative_encoding()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.BranchRelative(0xD0, "target");
            builder.Emit(0xEA);
            builder.Label("target");
            builder.Emit(0xEA);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));

        Assert.Equal([0xD0, 0x01, 0xEA, 0xEA], result.ProgramSegments.Single().Bytes);
        Assert.Equal(0, result.FixedVeneerBytes);
    }

    [Fact]
    public void Local_jumps_and_expanded_branches_bypass_a_chain_without_skipping_a_condition_or_retargeting_a_call()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.BranchRelative(0xD0, "relay");
            builder.JumpAbsolute("relay");
            builder.CallSubroutine("relay");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
            builder.Label("relay");
            builder.JumpAbsolute("next");
            builder.Label("next");
            builder.JumpAbsolute("condition");
            builder.Label("condition");
            builder.JumpIf(0xF0, "done");
            builder.Emit(0xEA);
            builder.Label("done");
            builder.Return();
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));
        var condition = result.Symbols["condition"].CpuAddress;
        var bytes = result.ProgramSegments.Single().Bytes.AsSpan(NesPrgLinker.CallVeneerSize);
        Assert.Equal([0xF0, 0x03, 0x4C, Low(condition), High(condition)], bytes[..5].ToArray());
        Assert.Equal([0x4C, Low(condition), High(condition)], bytes[5..8].ToArray());
        Assert.Equal(result.Symbols["relay"].Location, Assert.Single(result.VeneerCallTargets).Value.Target);
        Assert.Equal([0x20, 0x00, 0x80], bytes[8..11].ToArray());
    }

    [Theory]
    [InlineData(126, 121, -128, 127)]
    [InlineData(127, 122, 2, 3)]
    public void Short_branches_bypass_a_jump_only_within_signed_byte_reach(
        int before, int after, int backward, int forward)
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Label("start");
            builder.Emit(Enumerable.Repeat((byte)0xEA, before).ToArray());
            builder.BranchRelative(0xD0, "back");
            builder.BranchRelative(0xF0, "ahead");
            builder.Label("back");
            builder.JumpAbsolute("start");
            builder.Label("ahead");
            builder.JumpAbsolute("end");
            builder.Emit(Enumerable.Repeat((byte)0xEA, after).ToArray());
            builder.Label("end");
            builder.Return();
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));
        var bytes = result.ProgramSegments.Single().Bytes;
        Assert.Equal([0xD0, unchecked((byte)backward), 0xF0, (byte)forward], bytes[before..(before + 4)]);
    }

    [Fact]
    public void A_jump_into_a_cycle_keeps_its_entry_and_both_loop_edges()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.JumpAbsolute("a");
            builder.Label("a");
            builder.JumpAbsolute("b");
            builder.Label("b");
            builder.JumpAbsolute("a");
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));
        Assert.Equal([0x4C, 3, 0x80, 0x4C, 6, 0x80, 0x4C, 3, 0x80], result.ProgramSegments.Single().Bytes);
    }

    [Fact]
    public void A_branch_to_a_bank_switch_cannot_follow_a_local_jump_at_the_same_address_in_another_bank()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.JumpAbsolute("local");
            builder.Label("switch");
            builder.JumpAbsolute("far");
            builder.Label("local");
            builder.BranchRelative(0xD0, "switch");
            builder.Label("far");
            builder.JumpAbsolute("relay");
            builder.Label("relay");
            builder.JumpAbsolute("end");
            builder.Label("end");
            builder.Return();
        }

        // Eight bytes and a fallthrough jump fill the first bank. Both the
        // switch and its destination alias a local JMP in the opposite bank.
        var result = Link(builder, checked((ushort)builder.CurrentAddress), null, 11, ProgramBank(0), ProgramBank(3));
        var bankSwitch = result.Symbols["switch"];
        var relay = result.Symbols["relay"];
        Assert.NotEqual(bankSwitch.PhysicalBank, relay.PhysicalBank);
        Assert.Equal(bankSwitch.CpuAddress, relay.CpuAddress);
        Assert.Equal(result.Symbols["far"].CpuAddress, 0x8000 + VeneerSize);
        var local = result.Symbols["local"].CpuAddress;
        Assert.Equal([0x4C, Low(local), High(local), 0x4C, 0, 0x80, 0xD0, 0xFB],
            result.ProgramSegments[0].Bytes[VeneerSize..(VeneerSize + 8)]);
        var end = result.Symbols["end"].CpuAddress;
        Assert.Equal([0x4C, Low(end), High(end)], result.ProgramSegments[1].Bytes[VeneerSize..(VeneerSize + 3)]);
    }

    [Fact]
    public void Long_forward_branch_relaxes_to_inverse_branch_plus_absolute_jump()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.BranchRelative(0xD0, "target");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
            builder.Label("target");
            builder.Emit(0xEA);
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));
        var targetAddress = result.Symbols["target"].CpuAddress;

        Assert.Equal([0xF0, 0x03, 0x4C, Low(targetAddress), High(targetAddress)], result.ProgramSegments.Single().Bytes[..5]);
        Assert.Equal((ushort)0x8087, targetAddress);
        Assert.Equal(0, result.FixedVeneerBytes);
    }

    [Fact]
    public void Long_back_edge_relaxes_to_inverse_branch_plus_absolute_jump()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Label("loop");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 130).ToArray());
            builder.BranchRelative(0xD0, "loop");
        }

        var result = Link(builder, checked((ushort)builder.CurrentAddress), ProgramBank(0));

        Assert.Equal([0xF0, 0x03, 0x4C, 0x00, 0x80], result.ProgramSegments.Single().Bytes[^5..]);
        Assert.Equal(0, result.FixedVeneerBytes);
    }

    [Fact]
    public void Cross_bank_jsr_emits_a_call_veneer_in_caller_and_target_banks_without_consuming_fixed_prg()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("program:main", NesPrgResidence.ProgramR6))
        {
            builder.Label("caller");
            builder.CallSubroutine("far_callee");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_100).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_100).ToArray());
        }

        using (builder.EnterPlacementUnit("program:shared:far", NesPrgResidence.ProgramR6, NesPrgPlacementPhase.Cold))
        {
            builder.Label("far_callee");
            builder.Return();
        }

        var result = Link(
            builder,
            checked((ushort)builder.CurrentAddress),
            ProgramBank(0),
            ProgramBank(3));

        var caller = result.Symbols["caller"];
        var farCallee = result.Symbols["far_callee"];
        Assert.Equal(0, caller.PhysicalBank);
        Assert.Equal(3, farCallee.PhysicalBank);
        Assert.Equal(0, result.FixedVeneerBytes);

        // The 16-byte far-call veneer is emitted identically in banks 0 and 3.
        var farCalleeLocation = farCallee.Location;
        var bank0Entry = Assert.Single(result.VeneerCallTargets, pair => pair.Key.PhysicalBank == 0 && pair.Value.Target == farCalleeLocation);
        var bank3Entry = Assert.Single(result.VeneerCallTargets, pair => pair.Key.PhysicalBank == 3 && pair.Value.Target == farCalleeLocation);
        Assert.Equal(bank0Entry.Key.CpuAddress, bank3Entry.Key.CpuAddress);
        Assert.Equal(bank0Entry.Value.Entry.CpuAddress, bank3Entry.Value.Entry.CpuAddress);
        var veneerAddress = bank0Entry.Value.Entry.CpuAddress;
        var veneerOffset = veneerAddress - 0x8000;
        var shadow = NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow;
        byte[] expectedVeneer =
        [
            0xAD, Low(shadow), High(shadow),                            // LDA Mmc3R6Shadow
            0x48,                                                       // PHA
            0xA9, 0x03,                                                 // LDA #3
            0x20, 0x00, 0xC0,                                           // JSR mmc3_select_r6
            0x20, Low(farCallee.CpuAddress), High(farCallee.CpuAddress),// JSR far_callee
            0x68,                                                       // PLA
            0x4C, 0x00, 0xC0,                                           // JMP mmc3_select_r6
        ];
        Assert.Equal(expectedVeneer, result.ProgramSegments[0].Bytes[veneerOffset..(veneerOffset + NesPrgLinker.CallVeneerSize)]);
        Assert.Equal(expectedVeneer, result.ProgramSegments[1].Bytes[veneerOffset..(veneerOffset + NesPrgLinker.CallVeneerSize)]);

        var callerOffset = caller.CpuAddress - 0x8000;
        Assert.Equal(
            [0x20, Low(veneerAddress), High(veneerAddress)],
            result.ProgramSegments[0].Bytes[callerOffset..(callerOffset + 3)]);
    }

    [Fact]
    public void Call_veneer_for_a_multi_bank_callee_is_replicated_across_every_bank_the_callee_occupies()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit("program:main", NesPrgResidence.ProgramR6))
        {
            builder.Label("caller");
            builder.CallSubroutine("wide_callee");
        }

        using (builder.EnterPlacementUnit("program:shared:wide", NesPrgResidence.ProgramR6, NesPrgPlacementPhase.Cold))
        {
            builder.Label("wide_callee");
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_500).ToArray());
            builder.Emit(Enumerable.Repeat((byte)0xEA, 4_500).ToArray());
            builder.Return();
        }

        var result = Link(
            builder,
            checked((ushort)builder.CurrentAddress),
            ProgramBank(0),
            ProgramBank(3));

        var caller = result.Symbols["caller"];
        var wideCallee = result.Symbols["wide_callee"];
        Assert.Equal(0, caller.PhysicalBank);
        Assert.Equal(0, wideCallee.PhysicalBank);

        // wide_callee enters in bank 0 and returns in bank 3: call veneer replicated in BOTH banks 0 and 3.
        var bank0Wide = Assert.Single(result.VeneerCallTargets, pair => pair.Key.PhysicalBank == 0 && pair.Value.Target == wideCallee.Location);
        var bank3Wide = Assert.Single(result.VeneerCallTargets, pair => pair.Key.PhysicalBank == 3 && pair.Value.Target == wideCallee.Location);
        Assert.Equal(bank0Wide.Key.CpuAddress, bank3Wide.Key.CpuAddress);
        var wideVeneerAddress = bank0Wide.Value.Entry.CpuAddress;
        var callerOffset = caller.CpuAddress - 0x8000;
        Assert.Equal(
            [0x20, Low(wideVeneerAddress), High(wideVeneerAddress)],
            result.ProgramSegments[0].Bytes[callerOffset..(callerOffset + 3)]);
    }

    [Fact]
    public void Fixed_prg_jsr_into_banked_program_is_rejected_as_an_internal_error()
    {
        var builder = CreateBuilder();
        builder.CallSubroutine("banked_callee");
        using (builder.EnterPlacementUnit("program:shared:callee", NesPrgResidence.ProgramR6, NesPrgPlacementPhase.Cold))
        {
            builder.Label("banked_callee");
            builder.Return();
        }

        var fixedPayloadEndAddress = checked((ushort)builder.CurrentAddress);
        Assert.Throws<RetroSharp.Core.InternalCompilerError>(
            () => Link(builder, fixedPayloadEndAddress, ProgramBank(3)));
    }

    [Fact]
    public void Final_program_bank_can_use_the_complete_8_kib_window()
    {
        var builder = CreateBuilder();
        using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
        {
            builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize).ToArray());
        }

        var result = Link(
            builder,
            checked((ushort)builder.CurrentAddress),
            ProgramBank(0));

        var segment = Assert.Single(result.ProgramSegments);
        Assert.Equal(ProgramBankSize, segment.Bytes.Length);
        Assert.Equal(ProgramBankSize, result.ProgramBytes);
    }

    [Fact]
    public void Program_capacity_failure_reports_the_complete_deterministic_deficit()
    {
        static PrgBuilder OversizedProgram()
        {
            var builder = CreateBuilder();
            using (builder.EnterPlacementUnit(TestProgramUnitName, NesPrgResidence.ProgramR6))
            {
                builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 3).ToArray());
                builder.Emit(Enumerable.Repeat((byte)0xEA, ProgramBankSize - 3).ToArray());
                builder.Emit(0xEA, 0xEA, 0xEA, 0xEA);
            }

            return builder;
        }

        var firstBuilder = OversizedProgram();
        var secondBuilder = OversizedProgram();
        var first = Assert.Throws<NesProgramBankCapacityException>(
            () => Link(firstBuilder, checked((ushort)firstBuilder.CurrentAddress)));
        var second = Assert.Throws<NesProgramBankCapacityException>(
            () => Link(secondBuilder, checked((ushort)secondBuilder.CurrentAddress)));

        RetroSharp.TestSupport.DiagnosticAssert.Program(first, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(3, first.RequiredBanks);
        Assert.Equal(0, first.AvailableBanks);
        Assert.Equal((2 * ProgramBankSize) + 4, first.ProgramBytes);
        Assert.Equal(first.ProgramBytes, second.ProgramBytes);
        Assert.Equal(first.RequiredBanks, second.RequiredBanks);
        Assert.Equal(first.AvailableBanks, second.AvailableBanks);
        Assert.Equal(first.Message, second.Message);
    }

    [Fact]
    public void Fixed_branch_out_of_range_is_a_program_link_error()
    {
        var builder = new PrgBuilder(FixedBaseAddress);
        builder.BranchRelative(0xD0, "far");
        builder.Emit(Enumerable.Repeat((byte)0xEA, 200).ToArray());
        builder.Label("far");

        var error = Assert.Throws<BranchOutOfRangeException>(() => builder.Build());

        RetroSharp.TestSupport.DiagnosticAssert.Program(error, RetroSharp.Core.DiagnosticCodes.TargetLinkError);
        Assert.Equal("far", error.Label);
    }

    private static PrgBuilder CreateBuilder(bool pinnedR7 = false)
    {
        var builder = PrgBuilder.CreateSectioned(FixedBaseAddress, pinnedR7);
        builder.Label(SelectR6HelperLabel);
        builder.Return();
        return builder;
    }

    private static NesPrgLinkResult Link(
        PrgBuilder builder,
        ushort fixedPayloadEndAddress,
        params NesPrgSectionLayout[] programBanks) =>
        Link(builder, fixedPayloadEndAddress, pinnedR7Room: null, programBanks);

    private static NesPrgLinkResult Link(
        PrgBuilder builder,
        ushort fixedPayloadEndAddress,
        NesPinnedR7Room? pinnedR7Room,
        params NesPrgSectionLayout[] programBanks) =>
        Link(builder, fixedPayloadEndAddress, pinnedR7Room, ProgramBankSize, programBanks);

    private static NesPrgLinkResult Link(
        PrgBuilder builder,
        ushort fixedPayloadEndAddress,
        NesPinnedR7Room? pinnedR7Room,
        int bankBytes,
        params NesPrgSectionLayout[] programBanks)
    {
        builder.PadToAddress(FixedTrailerStartAddress);
        return NesPrgLinker.Link(
            builder,
            new NesPrgLinkLayout(
                FixedPhysicalOffset: 6 * ProgramBankSize,
                FixedTrailerStartAddress,
                fixedPayloadEndAddress,
                programBanks,
                SelectR6HelperLabel)
            {
                PinnedR7Room = pinnedR7Room,
                ProgramBankBytes = bankBytes,
            });
    }

    // The pinned R7 bank is physical bank 1, its data ending where the room starts.
    private static NesPinnedR7Room PinnedR7Room(ushort start) => new(start, PhysicalBank: 1, BankPhysicalOffset: ProgramBankSize);

    private static NesPrgSectionLayout ProgramBank(int physicalBank) =>
        new(
            physicalBank,
            physicalBank * ProgramBankSize,
            ProgramBankSize,
            NesPrgSectionKind.PayloadR6);

    private static byte Low(ushort value) => (byte)(value & 0xFF);

    private static byte High(ushort value) => (byte)(value >> 8);
}
