using RetroSharp.Core;
namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using Xunit;

public sealed class WindowedBankingModelTests
{
    private const int FixedPayload = 0x40;
    private const int BankSize = 0x40;

    [Fact]
    public void Continuation_stubs_enter_the_next_bank_and_labels_map_into_the_window()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(new byte[FixedPayload - builder.Length]);
        // Fill one bank's payload: the bank minus its six-byte continuation stub.
        foreach (var _ in Enumerable.Range(0, BankSize - 6))
        {
            builder.Emit(0x00);
        }

        builder.Label("after");
        builder.Emit(0x00);

        var rom = builder.Build();

        // The first switchable bank (2) ends with PUSH AF; LD A,3; JP continuation at its last six bytes.
        var stub = FixedPayload + BankSize - 6;
        Assert.Equal([0xF5, 0x3E, 0x03, 0xC3, 0x00, 0x10], rom[stub..(stub + 6)]);
        Assert.True(builder.TryLabelAddress("after", out var address));
        Assert.Equal(0x8000, address);
    }

    [Fact]
    public void An_owner_that_begins_where_a_bank_fills_starts_after_the_continuation_stub()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.BeginOwner("First");
        foreach (var _ in Enumerable.Range(0, BankSize - 6))
        {
            builder.Emit(0x00);
        }

        builder.BeginOwner("Second");
        builder.Emit(0x00);

        builder.Build();

        // The stub closes the first bank and belongs to the owner before it, as the code it follows.
        var first = Assert.Single(builder.OwnerRuns(), run => run.Owner == "First");
        Assert.Equal(FixedPayload, first.Start);
        Assert.Equal(BankSize, first.Length);
        Assert.Equal(FixedPayload + BankSize, Assert.Single(builder.OwnerRuns(), run => run.Owner == "Second").Start);
    }

    // An owner begins where control enters a routine from outside: a call, or a jump the builder makes
    // into another bank. A label only branches reach, a table whose address is loaded, and one inside an
    // explicit owner open nothing, so an inline table does not take the rest of its routine.
    [Fact]
    public void An_owner_begins_at_a_routine_entered_from_outside_and_not_at_a_branch_target_or_a_loaded_table()
    {
        var builder = new TestBuilder();
        var generatedEntry = builder.CreateLabel("tile_animation_miss");
        builder.Emit(0x00);
        builder.Label("sprite_draw");
        builder.Emit(0x00);
        builder.Label("sprite_draw_next");
        builder.JumpAbsolute(0xC3, "sprite_draw_next");
        builder.Label("inline_table");
        builder.Emit(0x00);
        builder.Label("sprite_draw_after_table");
        builder.Emit(0x00);
        builder.Label(generatedEntry);
        builder.Emit(0x00);
        builder.BeginOwner("loop_a_x");
        builder.Label("user_fn_loop_a_x");
        builder.Emit(0x00);
        builder.Label("helper_called_from_main");
        builder.Emit(0x00);
        builder.BeginOwner(BuildReportOwners.Main);
        builder.JumpAbsolute(0xCD, "sprite_draw");
        builder.JumpAbsolute(0xCD, generatedEntry);
        builder.JumpAbsolute(0xCD, "helper_called_from_main");
        builder.LoadHl("inline_table");
        builder.LoadDe("inline_table");
        builder.BeginOwner(BuildReportOwners.Runtime);

        var runs = builder.OwnerRuns();

        Assert.Equal(
            ["the runtime", "sprite_draw", "tile_animation_miss", "loop_a_x", "Main"],
            runs.Select(run => run.Owner));
        Assert.Equal(1, runs[0].Length);
        // The routine runs on through its inline table to the next entered label.
        var routine = runs.Single(run => run.Owner == "sprite_draw");
        Assert.Equal(builder.LabelOffset(generatedEntry), routine.Start + routine.Length);
    }

    // The jump the banking model puts at the end of a bank enters the continuation helper, so the helper
    // owns its bytes whatever precedes it, such as a data table.
    [Fact]
    public void The_continuation_helper_the_banking_model_jumps_to_owns_its_bytes()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label("table");
        builder.Emit(0x00);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.BeginOwner("First");
        foreach (var _ in Enumerable.Range(0, BankSize - 6))
        {
            builder.Emit(0x00);
        }

        builder.BeginOwner("Second");
        builder.Emit(0x00);

        builder.Build();

        var runs = builder.OwnerRuns();
        Assert.Equal(["the runtime", TestMapper.ContinuationLabel, "First", "Second"], runs.Select(run => run.Owner));
        Assert.Equal(1, runs[0].Length);
    }

    [Fact]
    public void An_owner_running_across_a_bank_boundary_is_reported_as_one_range_per_bank()
    {
        // Offsets 0..9 are the end of bank 2 and 10..19 the start of bank 3.
        (int? Bank, ushort Address)? Locate(int offset) =>
            offset < 10 ? (2, (ushort)(0x8000 - 10 + offset)) : (3, (ushort)(0x8000 + offset - 10));

        var ranges = Z80FamilyOwnerRun.Place([new Z80FamilyOwnerRun("Walk", 0, 20)], Locate).ToList();

        Assert.Equal(
            [new BuildReportCodeOwner("Walk", 2, 0x7FF6, 10), new BuildReportCodeOwner("Walk", 3, 0x8000, 10)],
            ranges);
    }

    [Fact]
    public void Bank_fixups_load_the_bank_of_a_label()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Mapper.LoadAImmediateBankOf("data");
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Emit(new byte[BankSize - 6]);
        builder.Emit(new byte[4]);
        builder.Label("data");
        builder.Emit(0xAA);

        var rom = builder.Build();

        Assert.Equal([0x3E, 0x03], rom[..2]);
    }

    // #3895, #3841: a jump whose target lands in another bank is a JP to a veneer of its own bank, which holds the far
    // transfer once for all that bank's jumps to that target, after the bank's continuation stub; a jump from the
    // target's own bank is direct, with no room for a transfer.
    [Fact]
    public void Jumps_to_another_bank_share_one_veneer_of_their_bank_and_a_jump_inside_the_target_s_bank_is_direct()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload]);
                // Bank 2 holds 58 bytes before its stub: the two jumps, 41 bytes and the veneer.
                program.JumpAbsolute("far");
                program.JumpAbsolute(0xCA, "far");
                program.Emit(new byte[41]);
                program.Emit(new byte[19]);
                program.Label("far");
                program.Emit(0xC9);
                program.JumpAbsolute("far");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        Assert.True(builder.TryLabelAddress("far", out var farAddress));
        Assert.Equal(0x8013, farAddress);
        // JP veneer; JP Z,veneer: the veneer is 53 bytes into the bank, after the code and the stub.
        Assert.Equal([0xC3, 0x35, 0x80, 0xCA, 0x35, 0x80], rom[FixedPayload..(FixedPayload + 6)]);
        var stub = FixedPayload + 47;
        Assert.Equal([0xF5, 0x3E, 0x03, 0xC3, 0x00, 0x10], rom[stub..(stub + 6)]);
        // PUSH AF; PUSH AF; PUSH HL; LD HL,far; LD A,3; JP far_jump, and nothing after it in the bank.
        Assert.Equal([0xF5, 0xF5, 0xE5, 0x21, 0x13, 0x80, 0x3E, 0x03, 0xC3, 0x00, 0x10], rom[(stub + 6)..(stub + 17)]);
        // The veneer enters the far-jump helper, which owns its bytes.
        Assert.Equal(TestMapper.FarJumpLabel, builder.OwnerRuns()[0].Owner);
        // JR far, then the RET right after it.
        var near = FixedPayload + BankSize + 19 + 1;
        Assert.Equal([0x18, 0xFD, 0xC9], rom[near..(near + 3)]);
    }

    // The last bank of code ends with no stub: its veneers follow the code, before the data.
    [Fact]
    public void The_veneers_of_the_last_code_bank_follow_its_code_before_the_data()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload]);
                program.Label("back");
                program.Emit(new byte[58]);
                program.JumpAbsolute("back");
                program.Mapper.DisableBankContinuationStubs();
                program.Label("data");
                program.Emit(0xDD);
                return program;
            },
            out var rom);

        // Bank 3: JP veneer; the veneer into bank 2; the data.
        var bank = FixedPayload + BankSize;
        Assert.Equal([0xC3, 0x03, 0x80], rom[bank..(bank + 3)]);
        Assert.Equal([0xF5, 0xF5, 0xE5, 0x21, 0x00, 0x80, 0x3E, 0x02, 0xC3, 0x00, 0x10, 0xDD], rom[(bank + 3)..]);
        Assert.Equal(bank + 14, builder.LabelOffset("data"));
    }

    // #3045, #3890: jump forms come from the placed program alone. One instruction more between the jump and the span
    // declared in one bank and that span no longer fits the jump's bank: it starts the next, and the jump over it
    // crosses. Without that instruction the span stays, the jump is relative, and no veneer nor room for one is left.
    [Theory]
    [InlineData(16, new byte[] { 0xCA, 0x19, 0x80 }, FixedPayload + BankSize + 41)]
    [InlineData(15, new byte[] { 0x28, 0x37, 0x00 }, FixedPayload + 58)]
    public void A_jump_takes_the_form_its_place_in_the_final_layout_needs(int between, byte[] jump, int length)
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload]);
                program.JumpAbsolute(0xCA, "skip");
                foreach (var _ in Enumerable.Range(0, between))
                {
                    program.Emit(0x00);
                }

                program.InOneBank("the region", () =>
                {
                    foreach (var _ in Enumerable.Range(0, 30))
                    {
                        program.Emit(0x00);
                    }
                });
                foreach (var _ in Enumerable.Range(0, 10))
                {
                    program.Emit(0x00);
                }

                program.Label("skip");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        Assert.Equal(jump, rom[FixedPayload..(FixedPayload + 3)]);
        Assert.Equal(length, rom.Length);
    }

    // #3895: whatever the program, each of its jumps reaches its label in the placed program in the form its place
    // needs: relative where the label is in reach in its bank or the fixed region, absolute only where it is not,
    // and through a veneer of its own bank, which names the label and its bank, only where the label is in
    // another switchable bank. The programs are random main-flow code that starts in the fixed region: bytes,
    // labels and jumps to any label, before or after.
    [Fact]
    public void Every_jump_of_a_program_reaches_its_label_in_the_form_its_place_needs()
    {
        var forms = Enumerable.Range(0, 48).SelectMany(JumpFormsOfARandomProgram).ToList();

        Assert.True(
            new[] { "absolute", "relative", "veneer" }.All(form => forms.Any(jump => jump.Expected == form)),
            "The random programs no longer need every form of a jump.");
        Assert.All(forms, jump => Assert.Equal(jump.Expected, jump.Actual));
    }

    // The form each jump of the random program of a seed needs, and the one it has.
    private static List<(string Expected, string Actual)> JumpFormsOfARandomProgram(int seed)
    {
        const int labels = 24;
        var random = new Random(seed);
        var jumps = new List<(string Site, string Label)>();
        var program = new TestBuilder();
        program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        program.Label(TestMapper.ContinuationLabel);
        program.Label(TestMapper.FarJumpLabel);
        program.Emit(0x00, 0x00);
        program.Mapper.EnableFixedBankContinuationStub();
        program.Mapper.EnableProgramMainJumpFixups();
        var placed = 0;
        while (placed < labels)
        {
            var step = random.Next(10);
            if (step < 6)
            {
                program.Emit(new byte[1 + random.Next(3)]);
            }
            else if (step < 8)
            {
                jumps.Add(($"site{jumps.Count}", $"label{random.Next(labels)}"));
                program.Label(jumps[^1].Site);
                program.JumpAbsolute(random.Next(2) == 0 ? (byte)0xC3 : (byte)0xCA, jumps[^1].Label);
            }
            else if (random.Next(4) == 0)
            {
                program.Label($"label{placed++}");
            }
        }

        program.Emit(0xC9);
        var rom = program.Build();
        return [.. jumps.Select(jump => (ExpectedForm(program, jump.Site, jump.Label), FormIn(rom, program, jump.Site, jump.Label)))];
    }

    private static int BankOf(int offset) => offset < FixedPayload ? 0 : 2 + ((offset - FixedPayload) / BankSize);

    private static int AddressOf(int offset) => offset < FixedPayload ? 0x1000 + offset : 0x8000 + ((offset - FixedPayload) % BankSize);

    // The form a jump placed at a site needs to reach a label.
    private static string ExpectedForm(TestBuilder program, string site, string label)
    {
        var (from, to) = (program.LabelOffset(site), program.LabelOffset(label));
        var distance = AddressOf(to) - AddressOf(from + 2);
        return BankOf(to) != 0 && BankOf(to) != BankOf(from) ? "veneer" : distance is >= -128 and <= 127 ? "relative" : "absolute";
    }

    // The form the jump at a site has in the ROM, when it reaches the label in that form; else what it does.
    private static string FormIn(byte[] rom, TestBuilder program, string site, string label)
    {
        var (from, to) = (program.LabelOffset(site), program.LabelOffset(label));
        var word = rom[from + 1] | (rom[from + 2] << 8);
        var bankStart = from < FixedPayload ? 0 : from - ((from - FixedPayload) % BankSize);
        var veneer = bankStart + word - AddressOf(bankStart);
        byte[] transfer = [0xF5, 0xF5, 0xE5, 0x21, (byte)AddressOf(to), (byte)(AddressOf(to) >> 8), 0x3E, (byte)BankOf(to), 0xC3, 0x00, 0x10];
        return rom[from] switch
        {
            0x18 or 0x28 when AddressOf(from + 2) + (sbyte)rom[from + 1] == AddressOf(to) => "relative",
            0xC3 or 0xCA when word == AddressOf(to) && (BankOf(to) == 0 || BankOf(to) == BankOf(from)) => "absolute",
            0xC3 or 0xCA when BankOf(veneer) == BankOf(from) && rom.Skip(veneer).Take(transfer.Length).SequenceEqual(transfer) => "veneer",
            _ => $"opcode {rom[from]:X2} to {word:X4} from bank {BankOf(from)}",
        };
    }

    [Fact]
    public void A_loop_whose_jump_back_crosses_banks_moves_into_the_next_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Bank 2 holds 58 bytes of payload: the loop starts 40 bytes in and is 31 long.
                program.Emit(new byte[40]);
                program.Label("loop");
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.JumpAbsolute("loop");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // The loop starts bank 3, so its jump back is a plain JR inside the bank.
        Assert.True(builder.TryLabelAddress("loop", out var loop));
        Assert.Equal(0x8000, loop);
        var jump = FixedPayload + BankSize + 20;
        Assert.Equal([0x18, 0xEA, 0xC9], rom[jump..(jump + 3)]);
    }

    // A loop fits a bank by the forms its jumps take there: this one is 63 bytes with every jump absolute, over the
    // 58 a bank holds, and 52 as placed, so it moves whole into the next bank as a shorter one does.
    [Fact]
    public void A_loop_that_fits_a_bank_only_with_its_jumps_relative_moves_into_the_next_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Emit(new byte[40]);
                program.Label("loop");
                foreach (var step in Enumerable.Range(0, 10))
                {
                    program.JumpAbsolute(0xCA, $"step{step}");
                    program.Emit(0x00, 0x00, 0x00);
                    program.Label($"step{step}");
                }

                program.JumpAbsolute("loop");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        Assert.True(builder.TryLabelAddress("loop", out var loop));
        Assert.Equal(0x8000, loop);
        // JR loop closes it, 52 bytes on.
        var jump = FixedPayload + BankSize + 50;
        Assert.Equal([0x18, 0xCC, 0xC9], rom[jump..(jump + 3)]);
    }

    // #4807: a forward branch that fits one bank and starts within the bank's last bytes moves whole into the next
    // bank instead of being parted across the bank cut through a veneer.
    [Fact]
    public void A_forward_branch_near_a_bank_end_moves_into_the_next_bank_without_a_far_transfer()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Bank 2 holds 58 bytes of payload: 40 bytes precede a 24-byte branch, so LargestEnd would fit the
                // jump plus its veneer in bank 2 and part the branch, whereas cutting at 40 moves it whole to bank 3.
                program.Emit(new byte[40]);
                program.Label("branch");
                program.JumpAbsolute(0xCA, "after_branch");
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.Label("after_branch");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // The branch starts bank 3, so it stays a direct JR Z with no veneer in bank 2, leaving 18 bytes of padding.
        Assert.True(builder.TryLabelAddress("branch", out var branch));
        Assert.Equal(0x8000, branch);
        var offset = FixedPayload + BankSize;
        Assert.Equal([0x28, 20], rom[offset..(offset + 2)]);
        Assert.Equal(0xF5, rom[FixedPayload + 40]);
        var cut = Assert.Single(builder.Banking.BankCuts());
        Assert.Equal(18, cut.PaddingBytes);
    }

    // #4807: when an inner loop forces a bank cut before it, an enclosing branch that jumps over the loop moves
    // with it into the next bank rather than staying behind and taking a far transfer on every pass.
    [Fact]
    public void A_branch_guarding_a_loop_moves_with_the_loop_into_the_next_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Emit(new byte[36]);
                program.Label("guard");
                program.JumpAbsolute(0xCA, "after_loop");
                program.Emit(0x00, 0x00);
                program.Label("loop");
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.JumpAbsolute("loop");
                program.Label("after_loop");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // Both the guard and the loop move to bank 3 together, so the guard is a direct JR Z.
        Assert.True(builder.TryLabelAddress("guard", out var guard));
        Assert.Equal(0x8000, guard);
        var offset = FixedPayload + BankSize;
        Assert.Equal(0x28, rom[offset]);
    }

    // #4807: inside a loop larger than one bank (such as Main's frame loop), the cut still builds and chooses the
    // place in the bank's last bytes spanned by the fewest avoidable jumps instead of cutting inside a branch.
    [Fact]
    public void Inside_a_loop_larger_than_a_bank_the_cut_avoids_inner_branches_and_still_builds()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Label("frame_loop");
                program.Emit(new byte[44]);
                program.Label("branch");
                program.JumpAbsolute(0xCA, "branch_end");
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.Label("branch_end");
                program.Emit(new byte[20]);
                program.JumpAbsolute("frame_loop");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // The outer loop spans two banks, while the inner branch moves whole into bank 3 with no far transfer.
        Assert.True(builder.TryLabelAddress("branch", out var branch));
        Assert.Equal(0x8000, branch);
        var offset = FixedPayload + BankSize;
        Assert.Equal([0x28, 20], rom[offset..(offset + 2)]);
    }

    // #4807: a loop larger than one bank that begins within the bank's last bytes moves its head to the start of the
    // next bank so it does not pay an extra continuation from the bank before it.
    [Fact]
    public void A_multi_bank_loop_starting_near_a_bank_end_starts_the_next_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Emit(new byte[48]);
                program.Label("big_loop");
                foreach (var _ in Enumerable.Range(0, 70))
                {
                    program.Emit(0x00);
                }

                program.JumpAbsolute("big_loop");
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelAddress("big_loop", out var loop));
        Assert.Equal(0x8000, loop);
    }

    // #4807: a backward jump whose target is in an earlier bank (such as a `continue` to an outer frame loop) pays
    // the same crossing on either side of a cut in this bank, so it does not prevent moving an enclosing branch into
    // the next bank.
    [Fact]
    public void A_backward_jump_to_an_earlier_bank_does_not_prevent_moving_an_inner_branch_into_the_next_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Bank 2 starts the outer loop; its body overflows into bank 3.
                program.Label("outer_loop");
                program.Emit(new byte[58]);
                // Bank 3: 30 bytes precede an `if` branch containing a `continue` back to outer_loop in bank 2;
                // both jumps plus their two veneers (30 + 3 + 3 + 22 = 58) fit bank 3 at maxTo, so only ignoring
                // earlier-bank backward jumps lets BestEnd move inner_branch (6 bytes earlier) into bank 4.
                program.Emit(new byte[30]);
                program.Label("inner_branch");
                program.JumpAbsolute(0xCA, "after_inner");
                program.JumpAbsolute(0xC2, "outer_loop");
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.Label("after_inner");
                program.JumpAbsolute("outer_loop");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // inner_branch starts bank 4, so it stays a direct JR Z instead of being blocked by the jump to bank 2.
        Assert.True(builder.TryLabelAddress("inner_branch", out var branch));
        Assert.Equal(0x8000, branch);
        var offset = FixedPayload + (BankSize * 2);
        Assert.Equal(0x28, rom[offset]);
    }

    // #4807: a loop larger than one bank that begins near the end of the fixed region stays in the fixed region,
    // where jumps back to it remain direct and legal without a far transfer.
    [Fact]
    public void A_multi_bank_loop_starting_in_the_fixed_region_stays_in_the_fixed_region()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(0x00, 0x00);
                program.Mapper.EnableFixedBankContinuationStub();
                program.Emit(new byte[FixedPayload - 6 - 12 - program.Length]);
                program.Label("frame_loop");
                foreach (var _ in Enumerable.Range(0, BankSize + 10))
                {
                    program.Emit(0x00);
                }

                program.JumpAbsolute("frame_loop");
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelOffset("frame_loop", out var loopOffset));
        Assert.True(loopOffset < FixedPayload, "A multi-bank loop starting in the fixed region must stay in bank 0.");
    }

    // #4807: a forward jump whose target is more than one bank away cannot become direct by moving the cut before it,
    // so it does not pull the cut earlier and waste bank space.
    [Fact]
    public void A_forward_jump_larger_than_one_bank_does_not_pull_a_bank_cut_back()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Bank 2 holds 58 bytes: 40 bytes precede a jump whose target is 70 bytes away (> 58-byte payload).
                // With the 11-byte veneer, 40 + 3 + 4 = 47 bytes of code fit before the stub.
                program.Emit(new byte[40]);
                program.Label("early_return");
                program.JumpAbsolute(0xCA, "far_exit");
                foreach (var _ in Enumerable.Range(0, 70))
                {
                    program.Emit(0x00);
                }

                program.Label("far_exit");
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelOffset("early_return", out var earlyReturn));
        Assert.Equal(FixedPayload + 40, earlyReturn);
    }

    // #4807: each bank cut reports its banks, address, the function it falls in (innermost copy holding both sides,
    // or the code owner outside copies), and how many jumps cross it (total and backward). A single-bank program has none.
    [Fact]
    public void BankCuts_reports_each_cut_s_banks_address_function_and_crossing_jumps()
    {
        var single = new TestBuilder();
        single.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        single.Label(TestMapper.ContinuationLabel);
        single.Emit(0xC9);
        single.Build();
        Assert.Empty(single.Banking.BankCuts());

        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.BeginOwner(BuildReportOwners.Main);
                program.EnterCopy("Update");
                program.Label("frame_loop");
                // Bank 2 holds an early exit spanning > 1 bank plus sibling copies First and Second; the cut falls
                // between First and Second (inside Update), crossed by frame_loop (backward) and early_exit (forward).
                program.JumpAbsolute(0xCA, "update_end");
                program.EnterCopy("First");
                program.Emit(new byte[44]);
                program.LeaveCopy("First");
                program.EnterCopy("Second");
                foreach (var _ in Enumerable.Range(0, 70))
                {
                    program.Emit(0x00);
                }

                program.LeaveCopy("Second");
                program.Label("update_end");
                program.JumpAbsolute("frame_loop");
                program.LeaveCopy("Update");
                program.Emit(0xC9);
                return program;
            },
            out _);

        var cuts = builder.Banking.BankCuts();
        Assert.True(cuts.Count >= 2, $"Expected at least two bank cuts, got {cuts.Count}.");
        // Cut 0: bank 2 -> bank 3, between First and Second -> parent copy "Update".
        Assert.Equal(2, cuts[0].FromBank);
        Assert.Equal(3, cuts[0].ToBank);
        Assert.Equal((ushort)(0x8000 + 47), cuts[0].Address);
        Assert.Equal("Update", cuts[0].Function);
        Assert.Equal(2, cuts[0].CrossingJumps);
        Assert.Equal(1, cuts[0].CrossingBackwardJumps);
        Assert.Equal(0, cuts[0].PaddingBytes);
        // Cut 1: bank 3 -> bank 4, inside Second.
        Assert.Equal(3, cuts[1].FromBank);
        Assert.Equal(4, cuts[1].ToBank);
        Assert.Equal("Second", cuts[1].Function);
        Assert.Equal(2, cuts[1].CrossingJumps);
        Assert.Equal(1, cuts[1].CrossingBackwardJumps);
        Assert.Equal(0, cuts[1].PaddingBytes);
    }

    // #4807: when an earlier candidate cut inside the window has fewer avoidable crossings but would overflow the bank
    // with additional veneers, the placement skips it and restores the layout for the winning cut.
    [Fact]
    public void A_candidate_cut_that_would_overflow_the_bank_with_veneers_is_skipped()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Three jumps to distinct targets (t1..t3) are relative when bank 2 ends after t3, leaving exact room
                // for four jumps to one shared target ("far", 1 veneer = 11 bytes): 6 + 26 + 12 + 3 + 11 = 58 bytes.
                // Cutting before jf1 reduces avoidable crossings (4 -> 3) within the 16-byte window, so BestEnd tries
                // it, but j1..j3 then need three veneers (+33 bytes = 68 > 58), rejecting that cut and restoring maxTo.
                program.Label("j1");
                program.JumpAbsolute(0xCA, "t1");
                program.Label("j2");
                program.JumpAbsolute(0xCA, "t2");
                program.Label("j3");
                program.JumpAbsolute(0xCA, "t3");
                program.Emit(new byte[26]);
                program.Label("jf1");
                program.JumpAbsolute(0xCA, "far");
                program.JumpAbsolute(0xC2, "far");
                program.JumpAbsolute(0xDA, "far");
                program.JumpAbsolute(0xD2, "far");
                program.Label("t1");
                program.Emit(0x00);
                program.Label("t2");
                program.Emit(0x00);
                program.Label("t3");
                program.Emit(0x00);
                foreach (var _ in Enumerable.Range(0, 20))
                {
                    program.Emit(0x00);
                }

                program.Label("far");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        // Bank 2 keeps maxTo (after t3 at offset 47): j1 is JR Z,+42 to t1, jf1 is JP Z to the veneer at $8035,
        // and the continuation stub starts right after t3 at offset 47.
        Assert.Equal([0x28, 42], rom[FixedPayload..(FixedPayload + 2)]);
        Assert.Equal([0xCA, 0x35, 0x80], rom[(FixedPayload + 32)..(FixedPayload + 35)]);
        Assert.Equal([0xF5, 0x3E, 0x03, 0xC3, 0x00, 0x10], rom[(FixedPayload + 47)..(FixedPayload + 53)]);
        Assert.True(builder.TryLabelOffset("t1", out var t1));
        Assert.True(builder.TryLabelOffset("far", out var far));
        Assert.Equal(FixedPayload + 44, t1);
        Assert.Equal(FixedPayload + BankSize + 20, far);
    }

    // #1823: code declared to lie in one bank, such as a region bounded to the vertical blank, pays no continuation:
    // one that two banks would hold starts the next bank instead.
    [Fact]
    public void Code_declared_in_one_bank_that_would_cross_a_bank_starts_the_next_one()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Label(TestMapper.ContinuationLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                // Bank 2 holds 58 bytes of payload: the region starts 40 bytes in and is 21 long.
                program.Emit(new byte[40]);
                program.InOneBank("the region", () =>
                {
                    program.Label("region");
                    foreach (var _ in Enumerable.Range(0, 21))
                    {
                        program.Emit(0x00);
                    }
                });
                program.Label("after");
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelOffset("region", out var region));
        Assert.True(builder.TryLabelOffset("after", out var after));
        Assert.Equal(FixedPayload + BankSize, region);
        Assert.Equal(region + 21, after);
    }

    // Code declared in one bank that emits nothing declares nothing: the code around it stays whole all the same.
    [Fact]
    public void Code_declared_in_one_bank_stays_whole_around_a_declaration_that_emits_nothing()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Label(TestMapper.ContinuationLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Emit(new byte[40]);
                program.InOneBank("outer", () =>
                {
                    program.Label("outer");
                    foreach (var half in Enumerable.Range(0, 2))
                    {
                        foreach (var _ in Enumerable.Range(0, 10))
                        {
                            program.Emit(0x00);
                        }

                        program.InOneBank("empty", () => { });
                    }
                });
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelAddress("outer", out var outer));
        Assert.Equal(0x8000, outer);
    }

    // The veneers that follow the banked routines in the last bank of code are not the last routine's bytes.
    [Fact]
    public void The_veneers_after_the_banked_routines_are_not_the_last_routine_s_bytes()
    {
        var program = new TestBuilder(farCalls: true);
        program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        program.Mapper.EnableProgramMainJumpFixups();
        program.Label(TestMapper.ContinuationLabel);
        program.Label(TestMapper.FarJumpLabel);
        program.Label(TestMapper.FarCallHelper);
        program.BankedRoutine(() =>
        {
            program.Label("routine");
            program.Emit(0x00, 0x00, 0x00, 0x00);
            program.Emit(0xC9);
        });
        program.Emit(new byte[FixedPayload - program.Length]);
        program.Label("back");
        program.Emit(new byte[58]);
        program.CallBanked("routine");
        program.JumpAbsolute("back");
        program.Mapper.DisableProgramMainJumpFixups();
        program.Mapper.EmitBankedRoutines();
        program.Mapper.DisableBankContinuationStubs();

        var rom = program.Build();

        // Bank 3: the far call, JP veneer, the routine, and the veneer into bank 2.
        Assert.Equal(FixedPayload + BankSize + 6 + 3 + 5 + 11, rom.Length);
        Assert.Equal(5, Assert.Single(program.OwnerRuns(), run => run.Owner == "routine").Length);
    }

    // A jump from code declared in one bank to another bank goes through no far transfer, whose cost the code's
    // bound would not count: the jump and its target go to one bank.
    [Fact]
    public void A_jump_out_of_code_declared_in_one_bank_goes_through_no_far_transfer_and_keeps_its_target_in_its_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Mapper.EnableProgramMainJumpFixups();
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarJumpLabel);
                program.Emit(new byte[FixedPayload - program.Length]);
                program.Emit(new byte[10]);
                program.InOneBank("the region", () =>
                {
                    program.Label("jump");
                    program.JumpAbsolute("after");
                });
                program.Emit(new byte[50]);
                program.Label("after");
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelOffset("jump", out var jump));
        Assert.True(builder.TryLabelOffset("after", out var after));
        Assert.Equal((jump - FixedPayload) / BankSize, (after - FixedPayload) / BankSize);
    }

    // Code whose bound counts no continuation is emitted where no bank may end under it: in the fixed region before
    // the program start, or declared in one bank.
    [Fact]
    public void Requiring_one_bank_fails_only_where_a_bank_may_end_outside_code_declared_in_one()
    {
        var program = new TestBuilder();
        program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        program.RequireOneBank("the fixed region's routine");
        program.Mapper.EnableFixedBankContinuationStub();
        program.InOneBank("the region", () => program.RequireOneBank("the region's guard"));

        var exception = Assert.Throws<InternalCompilerError>(() => program.RequireOneBank("the program's guard"));

        Assert.Contains("the program's guard", exception.Message, StringComparison.Ordinal);
    }

    // #1718: code at the end of the fixed region runs with whichever bank the flow came from
    // mapped, so a relative jump from it into the first switchable bank must move there with it.
    [Fact]
    public void A_relative_jump_at_the_end_of_the_fixed_region_moves_into_the_bank_of_its_target()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Label(TestMapper.ContinuationLabel);
                program.Emit(0x00, 0x00);
                program.Mapper.EnableFixedBankContinuationStub();
                program.Emit(new byte[FixedPayload - 6 - 4 - program.Length]);
                program.Label("branch");
                program.JumpRelative(0x28, "else");     // JR Z,else just before the stub
                program.Emit(0x00);
                program.Emit(0x00);
                program.Emit(0x00, 0x00);
                program.Label("else");
                program.Emit(0xC9);
                return program;
            },
            out var rom);

        Assert.True(builder.TryLabelAddress("branch", out var branch));
        Assert.True(builder.TryLabelAddress("else", out var target));
        Assert.Equal(0x8000, branch);
        Assert.InRange(target, branch, 0x8000 + BankSize - 1);
        // The stub takes the jump's place at once, so the flow runs no padding before it.
        Assert.Equal(0xF5, rom[FixedPayload - 6 - 4]);
    }

    // A loop that runs from the end of the fixed region on into the first switchable bank runs the
    // fixed region's continuation on every pass, about 150 cycles on the Game Boy: enough to push a
    // camera commit's copy loop out of its vertical blank (#1816). Whatever jump closes it, it moves
    // into that bank, and the flow crosses once, on its way in.
    [Fact]
    public void A_loop_closed_by_a_jump_from_the_end_of_the_fixed_region_moves_into_the_first_switchable_bank() =>
        AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(
            program => program.JumpAbsolute(0xC2, "loop")); // JP NZ,loop

    [Fact]
    public void A_loop_closed_by_a_relative_jump_from_the_end_of_the_fixed_region_moves_into_the_first_switchable_bank() =>
        AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(
            program => program.JumpRelative(0x20, "loop")); // JR NZ,loop

    // Two jumps back to one head, such as a `continue` and the loop's closing jump, close one loop.
    [Fact]
    public void A_loop_closed_by_two_jumps_from_the_end_of_the_fixed_region_moves_into_the_first_switchable_bank() =>
        AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(
            program =>
            {
                program.JumpAbsolute(0xCA, "loop"); // JP Z,loop
                program.JumpAbsolute(0xC2, "loop"); // JP NZ,loop
            });

    [Fact]
    public void A_loop_closed_by_two_relative_jumps_from_the_end_of_the_fixed_region_moves_into_the_first_switchable_bank() =>
        AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(
            program =>
            {
                program.JumpRelative(0x28, "loop"); // JR Z,loop
                program.JumpRelative(0x20, "loop"); // JR NZ,loop
            });

    [Fact]
    public void A_loop_closed_by_a_jump_that_may_cross_banks_from_the_end_of_the_fixed_region_moves_into_the_first_switchable_bank() =>
        AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(
            program =>
            {
                program.Mapper.EnableProgramMainJumpFixups();
                program.JumpAbsolute(0xC2, "loop");
            });

    // The window follows the fixed region, as on the Game Boy, so a relative jump may cross the seam.
    private static void AssertLoopAtTheEndOfTheFixedRegionMovesIntoTheFirstSwitchableBank(Action<TestBuilder> closeLoop)
    {
        const int window = 0x1000 + FixedPayload;
        var builder = Built(
            () =>
            {
                var program = new TestBuilder(window);
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Label(TestMapper.ContinuationLabel);
                program.Emit(0x00, 0x00);
                program.Mapper.EnableFixedBankContinuationStub();
                // The loop starts eight bytes before the fixed region's stub and runs past it.
                program.Emit(new byte[FixedPayload - 6 - 8 - program.Length]);
                program.Label("loop");
                foreach (var _ in Enumerable.Range(0, 12))
                {
                    program.Emit(0x00);
                }

                closeLoop(program);
                program.Emit(0xC9);
                return program;
            },
            out _);

        Assert.True(builder.TryLabelAddress("loop", out var loop));
        Assert.Equal(window, loop);
    }

    [Fact]
    public void A_jump_from_the_fixed_region_before_the_program_start_into_a_switchable_bank_fails()
    {
        var exception = Assert.Throws<Z80FamilyCrossBankControlFlowException>(() => Built(
            () =>
            {
                var program = new TestBuilder();
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.Label(TestMapper.ContinuationLabel);
                program.Emit(new byte[FixedPayload - 4]);
                program.JumpRelative(0x18, "far");      // JR far
                program.Emit(new byte[FixedPayload + 2 - program.Length]);
                program.Label("far");
                program.Emit(0xC9);
                return program;
            },
            out _));

        var diagnostic = Assert.Single(exception.Diagnostics);
        Assert.Equal((RetroSharp.Core.DiagnosticCodes.TargetLinkError, true), (diagnostic.Code, diagnostic.Location.IsProgram));
        Assert.Contains("from the fixed bank", exception.Message, StringComparison.Ordinal);
        Assert.Contains("before the program start", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ending_the_fixed_region_early_continues_from_the_first_switchable_bank()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(0x00, 0x00, 0x00, 0x00);
        builder.Label("main");
        builder.Mapper.EndFixedRegionHere();
        builder.Label("first");
        builder.Emit(0xAA);

        var rom = builder.Build();

        // The stub follows the helpers at once, the fixed region ends after it, and the label at
        // the stub keeps it, so a jump there takes the continuation into bank 2.
        Assert.Equal(10, builder.Mapper.FixedPayloadLimit);
        Assert.Equal([0xF5, 0x3E, 0x02, 0xC3, 0x00, 0x10], rom[4..10]);
        Assert.True(builder.TryLabelAddress("main", out var main));
        Assert.Equal(0x1004, main);
        Assert.True(builder.TryLabelAddress("first", out var first));
        Assert.Equal(0x8000, first);
        Assert.Equal(0xAA, rom[10]);
    }

    // A far jump before the fixed region's own stub has its veneer after that stub, where the fixed region then ends.
    [Fact]
    public void A_fixed_region_ended_early_holds_the_veneers_of_its_far_jumps_after_its_stub()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Mapper.EnableProgramMainJumpFixups();
        builder.Label(TestMapper.ContinuationLabel);
        builder.Label(TestMapper.FarJumpLabel);
        builder.Emit(0x00, 0x00, 0x00, 0x00);
        builder.JumpAbsolute("later");
        builder.Mapper.EndFixedRegionHere();
        builder.Emit(new byte[10]);
        builder.Label("later");
        builder.Emit(0xC9);

        var rom = builder.Build();

        // JP veneer; the stub; PUSH AF; PUSH AF; PUSH HL; LD HL,later; LD A,2; JP far_jump; bank 2.
        Assert.Equal(
            [0xC3, 0x0D, 0x10, 0xF5, 0x3E, 0x02, 0xC3, 0x00, 0x10, 0xF5, 0xF5, 0xE5, 0x21, 0x0A, 0x80, 0x3E, 0x02, 0xC3, 0x00, 0x10],
            rom[4..24]);
        Assert.Equal(24, builder.Mapper.FixedPayloadLimit);
        Assert.Equal(24 + 10, builder.LabelOffset("later"));
    }

    [Fact]
    public void Ending_the_fixed_region_early_keeps_the_bank_size_for_the_banks_after_it()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Mapper.EndFixedRegionHere();
        builder.Emit(new byte[BankSize - 6]);
        builder.Label("second");
        builder.Emit(0xBB);

        var rom = builder.Build();

        // Bank 2 ends with the stub into bank 3, whose first byte is the label.
        var stub = 6 + BankSize - 6;
        Assert.Equal([0xF5, 0x3E, 0x03, 0xC3, 0x00, 0x10], rom[stub..(stub + 6)]);
        Assert.True(builder.TryLabelAddress("second", out var second));
        Assert.Equal(0x8000, second);
        Assert.Equal(0xBB, rom[6 + BankSize]);
    }

    [Fact]
    public void With_small_banks_the_data_after_the_code_starts_a_whole_bank_of_its_own()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, 0x10, inlineDataBankSize: BankSize);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Emit(new byte[4]);
        builder.Mapper.LoadAImmediateBankOf("data");
        builder.Mapper.DisableBankContinuationStubs();
        builder.Label("data");
        builder.Emit(new byte[0x30]);

        var rom = builder.Build();

        // The code ends in bank 2 (small); the data starts bank 3 and runs on past a small bank.
        Assert.True(builder.TryLabelAddress("data", out var data));
        Assert.Equal(0x8000, data);
        Assert.Equal(builder.Mapper.InlineDataStart, builder.LabelOffset("data"));
        Assert.Equal([0x3E, 0x03], rom[(FixedPayload + 4)..(FixedPayload + 6)]);
    }

    [Fact]
    public void An_emission_longer_than_a_bank_fails_instead_of_splitting()
    {
        var builder = new TestBuilder();
        builder.Mapper.EnableBankedAddressing(FixedPayload, 0x10);
        builder.Label(TestMapper.ContinuationLabel);
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Emit(new byte[0x0B]);

        var exception = Assert.Throws<InternalCompilerError>(() => builder.Build());

        Assert.Contains("would be split across banks", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Z80FamilyWindowedBankingModel.BankContinuationStubLength, false)]
    [InlineData(Z80FamilyWindowedBankingModel.BankContinuationStubLength + 1, true)]
    public void A_small_bank_holds_at_least_one_byte_past_its_continuation_stub(int bytes, bool accepted)
    {
        var capacity = new Z80FamilyProgramCapacity { SwitchableBankProgramBytes = bytes };

        if (accepted)
        {
            Assert.Equal(bytes, capacity.SwitchableBankBytes(0x4000));
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => capacity.SwitchableBankBytes(0x4000));
        }
    }

    // A Sega-mapper-like layout: fixed banks 0 and 1, the first switchable bank (2) in a window at
    // $8000, selected by writing $FFFF.
    [Fact]
    public void Continuation_helper_records_and_selects_the_bank_then_resumes_at_the_window()
    {
        var builder = new TestBuilder();

        builder.Mapper.EmitContinuationHelper();

        // LD ($C000),A; LD ($FFFF),A; POP AF; JP $8000 in the Z80 dialect.
        Assert.Equal([0x32, 0x00, 0xC0, 0x32, 0xFF, 0xFF, 0xF1, 0xC3, 0x00, 0x80], builder.Build());
    }

    // Without a far-call helper a routine that may leave the fixed region is emitted where the program emits it and
    // called and jumped to as any other, so a target whose routines are always visible keeps its bytes.
    [Fact]
    public void Without_a_far_call_helper_a_banked_routine_stays_in_place_and_is_called_directly()
    {
        var builder = new TestBuilder();
        builder.CallBanked("routine");
        builder.JumpBanked("routine", 0xCA);
        builder.BankedRoutine(() =>
        {
            builder.Label("routine");
            builder.Emit(0xC9);
        });
        builder.Emit(0x00);

        // CALL routine; JR Z,routine; routine: RET; NOP
        Assert.Equal([0xCD, 0x05, 0x10, 0x28, 0x00, 0xC9, 0x00], builder.Build());
    }

    // With one, the routines go after the code that follows them, together in one switchable bank, and the program
    // enters them through the helper, which reads the target and bank after its call and maps their bank: here the
    // first routine, which fits the end of bank 3 and which no other calls, goes with the others into bank 4.
    [Fact]
    public void With_a_far_call_helper_banked_routines_go_to_one_bank_that_calls_from_outside_enter_through_the_helper()
    {
        var builder = Built(FarCallProgram(program => program.CallBanked("first")), out var rom);

        Assert.True(builder.TryLabelAddress("first", out var first));
        Assert.True(builder.TryLabelAddress("second", out var second));
        Assert.True(builder.TryLabelAddress(TestMapper.FarCallHelper, out var helper));
        Assert.Equal(0x8000, first);
        Assert.Equal(0x8000 + 0x10, second);
        // CALL helper; DW first; DB bank, at the program's start.
        Assert.Equal([0xCD, (byte)helper, (byte)(helper >> 8), 0x00, 0x80, 0x04], rom[..6]);
        // Inside the routines a call is a plain call.
        var thirdOffset = FixedPayload + (BankSize * 2) + 0x20;
        Assert.Equal([0xCD, 0x10, 0x80], rom[thirdOffset..(thirdOffset + 3)]);
        // What the program emits after the routines, its data, belongs to none of them in the build report.
        Assert.Equal(BuildReportOwners.Runtime, builder.OwnerRuns()[^1].Owner);
        Assert.Equal(1, builder.OwnerRuns()[^1].Length);
    }

    // Routines that the placement leaves in the fixed region, a program's code ending before it does, are always
    // visible: the far call names the first switchable bank, which is one a mapper can select, while they run.
    [Fact]
    public void Banked_routines_left_in_the_fixed_region_run_with_the_first_switchable_bank_mapped()
    {
        var builder = new TestBuilder(farCalls: true);
        builder.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        builder.CallBanked("routine");
        builder.Label(TestMapper.FarCallHelper);
        builder.Emit(0xC9);
        builder.BankedRoutine(() =>
        {
            builder.Label("routine");
            builder.Emit(0xC9);
        });
        builder.Mapper.EmitBankedRoutines();

        // CALL helper; DW routine; DB 2; helper: RET; routine: RET
        Assert.Equal([0xCD, 0x06, 0x10, 0x07, 0x10, 0x02, 0xC9, 0xC9], builder.Build());
    }

    // Separate named groups each keep their own bank and each far call carries the bank of the group it enters.
    [Fact]
    public void Named_banked_routine_groups_can_occupy_different_banks_and_each_far_call_carries_its_own_bank()
    {
        var builder = Built(
            () =>
            {
                var program = new TestBuilder(farCalls: true);
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.CallBanked("alpha");
                program.CallBanked("beta");
                program.Emit(0xC9);
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarCallHelper);
                program.BankedRoutine(() =>
                {
                    program.Label("alpha");
                    program.Emit(new byte[0x24]);
                    program.Emit(0xC9);
                }, group: "alpha routines");
                program.BankedRoutine(() =>
                {
                    program.Label("beta");
                    program.Emit(new byte[0x24]);
                    program.Emit(0xC9);
                }, group: "beta routines");
                while (program.Length < FixedPayload)
                {
                    program.Emit(0x00);
                }

                program.Mapper.EmitBankedRoutines();
                return program;
            },
            out var rom);

        Assert.True(builder.TryLabelAddress("alpha", out var alpha));
        Assert.True(builder.TryLabelAddress("beta", out var beta));
        Assert.True(builder.TryLabelAddress(TestMapper.FarCallHelper, out var helper));
        Assert.Equal(0x8000, alpha);
        Assert.Equal(0x8000, beta);
        // Bank 2 holds alpha; bank 3 holds beta (each is $25 bytes, so both cannot fit one $3A-byte payload).
        Assert.Equal([0xCD, (byte)helper, (byte)(helper >> 8), 0x00, 0x80, 0x02], rom[..6]);
        Assert.Equal([0xCD, (byte)helper, (byte)(helper >> 8), 0x00, 0x80, 0x03], rom[6..12]);
        // Dead bank padding before beta belongs to the runtime, not to alpha.
        var alphaRun = Assert.Single(builder.OwnerRuns(), run => run.Owner == "alpha");
        Assert.Equal(0x25, alphaRun.Length);
        var betaRun = Assert.Single(builder.OwnerRuns(), run => run.Owner == "beta");
        Assert.Equal(FixedPayload + BankSize, betaRun.Start);
        Assert.Equal(0x25, betaRun.Length);
    }

    // Even when two named groups happen to fit one bank, a plain reference between them fails: another build may split them.
    [Fact]
    public void A_direct_reference_between_two_banked_routine_groups_fails_the_build()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => Built(
            () =>
            {
                var program = new TestBuilder(farCalls: true);
                program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
                program.CallBanked("alpha");
                program.Label(TestMapper.ContinuationLabel);
                program.Label(TestMapper.FarCallHelper);
                program.BankedRoutine(() =>
                {
                    program.Label("alpha");
                    program.JumpAbsoluteIntoSelectedBank(0xCD, "beta");
                    program.Emit(0xC9);
                }, group: "alpha routines");
                program.BankedRoutine(() =>
                {
                    program.Label("beta");
                    program.Emit(0xC9);
                }, group: "beta routines");
                while (program.Length < FixedPayload)
                {
                    program.Emit(0x00);
                }

                program.Mapper.EmitBankedRoutines();
                return program;
            },
            out _));

        Assert.Contains("'beta'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("beta routines", exception.Message, StringComparison.Ordinal);
    }

    // A conditional jump into the routines is the opposite jump around a far call and a RET.
    [Fact]
    public void A_conditional_jump_into_banked_routines_is_a_far_call_and_a_return_the_opposite_jump_skips()
    {
        Built(FarCallProgram(program => program.JumpBanked("first", 0xCA)), out var rom);

        // JR NZ,+7; CALL helper; DW first; DB bank; RET
        Assert.Equal([0x20, 0x07, 0xCD], rom[..3]);
        Assert.Equal([0x00, 0x80, 0x04, 0xC9], rom[5..9]);
    }

    // The program takes no address inside the routines but a far call's target: a plain call, a jump or a data address
    // would reach them with whatever bank the caller runs in.
    [Theory]
    [InlineData("call")]
    [InlineData("relative jump")]
    [InlineData("address")]
    [InlineData("address byte")]
    public void Any_other_address_of_a_banked_routine_taken_from_outside_them_fails_the_build(string reference)
    {
        var exception = Assert.Throws<InternalCompilerError>(() => Built(
            FarCallProgram(program =>
            {
                switch (reference)
                {
                    case "call": program.JumpAbsoluteIntoSelectedBank(0xCD, "second"); break;
                    case "relative jump": program.JumpRelative(0x18, "second"); break;
                    case "address": program.LoadHl("second"); break;
                    default: program.EmitLabelLowByte("second"); break;
                }
            }),
            out _));

        Assert.Contains("'second'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pointer")]
    [InlineData("wrong group")]
    [InlineData("jump")]
    [InlineData("call")]
    [InlineData("far call")]
    public void Banked_data_rejects_undeclared_pointers_and_control_flow(string reference)
    {
        var program = new TestBuilder(farCalls: true);
        program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        program.Label(TestMapper.ContinuationLabel);
        program.Label(TestMapper.FarCallHelper);
        var other = program.Mapper.CreateData("other", "Shrink the table.")!;
        other.Emit(() => program.Emit(0));
        switch (reference)
        {
            case "pointer": program.LoadDe("table"); break;
            case "wrong group": other.EmitAddress("table"); break;
            case "jump": program.JumpAbsolute("table"); break;
            case "call": program.JumpAbsolute(0xCD, "table"); break;
            case "far call": program.CallBanked("table"); break;
        }

        program.Mapper.EnableFixedBankContinuationStub();
        program.Mapper.CreateData("tables", "Shrink the table.")!.Emit(() =>
        {
            program.Label("table");
            program.Emit(1);
        });
        program.Mapper.EmitBankedRoutines();

        Assert.False(program.Mapper.HasBankedRoutines);
        var error = Assert.Throws<InternalCompilerError>(() => program.Build());
        Assert.Contains("'table'", error.Message);
    }

    // A far call enters only the routines whose bank the helper maps.
    [Fact]
    public void A_far_call_to_a_routine_outside_the_banked_routines_fails_the_build()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => Built(
            FarCallProgram(program => program.CallBanked(TestMapper.ContinuationLabel)),
            out _));

        Assert.Contains($"'{TestMapper.ContinuationLabel}'", exception.Message, StringComparison.Ordinal);
    }

    // A program in the fixed region that begins with `enter`, with the far-call helper and three banked routines, two
    // of $10 bytes and a third that calls the second, asked for before code that fills the fixed region and all but
    // $10 bytes of the first two switchable banks' payload, so that the routines, emitted after it, would start in
    // bank 3 and go on in bank 4.
    private static Func<TestBuilder> FarCallProgram(Action<TestBuilder> enter) => () =>
    {
        var program = new TestBuilder(farCalls: true);
        program.Mapper.EnableBankedAddressing(FixedPayload, BankSize);
        enter(program);
        program.Emit(0xC9);
        program.Label(TestMapper.ContinuationLabel);
        program.Label(TestMapper.FarCallHelper);
        program.BankedRoutine(() =>
        {
            program.Label("first");
            program.Emit(new byte[0x0F]);
            program.Emit(0xC9);
        });
        program.BankedRoutine(() =>
        {
            program.Label("second");
            program.Emit(new byte[0x0F]);
            program.Emit(0xC9);
        });
        program.BankedRoutine(() =>
        {
            program.Label("third");
            program.JumpAbsolute(0xCD, "second");
            program.Emit(0xC9);
        });
        while (program.Length < FixedPayload + (BankSize * 2) - 6 - 0x10)
        {
            program.Emit(0x00);
        }

        program.Mapper.EmitBankedRoutines();
        program.Emit(0x00);
        return program;
    };

    // The program an emission makes, built.
    private static TestBuilder Built(Func<TestBuilder> emit, out byte[] rom)
    {
        var builder = emit();
        rom = builder.Build();
        return builder;
    }

    private sealed class TestMapper(int windowAddress, bool farCalls)
        : Z80FamilyWindowedBankingModel("test", 0x1000, windowAddress, ContinuationLabel, FarJumpLabel, firstSwitchableBank: 2)
    {
        public const string ContinuationLabel = "continue";
        public const string FarJumpLabel = "far_jump";
        public const string FarCallHelper = "far_call";

        protected override string? FarCallLabel => farCalls ? FarCallHelper : null;

        protected override void EmitSelectBankFromA() => Builder.StoreA(0xFFFF);

        protected override void EmitRecordFlowBankFromA() => Builder.StoreA(0xC000);

        protected override void EmitLoadFlowBankToA() => Builder.LoadA(0xC000);

        protected override CapacityExceededException FixedRegionFull(int usedBytes, int capacityBytes, Func<int, int> placedOffset) => CapacityExceededException.UserLocals("test", "fixed region", usedBytes, capacityBytes);
    }

    private sealed class TestBuilder(int windowAddress = 0x8000, bool farCalls = false)
        : Z80FamilyBuilder(Z80Dialect.Instance, new TestMapper(windowAddress, farCalls))
    {
        public TestMapper Mapper => (TestMapper)Banking;

        protected override string LabelScope => "test ROM";
    }
}
