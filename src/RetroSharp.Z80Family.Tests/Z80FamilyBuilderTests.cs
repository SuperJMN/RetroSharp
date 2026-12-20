namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Core;
using RetroSharp.Z80Family;
using Xunit;

public sealed class Z80FamilyBuilderTests
{
    [Fact]
    public void Divergent_helpers_follow_the_builder_dialect()
    {
        var sm83 = new FlatBuilder(Sm83Dialect.Instance);
        var z80 = new FlatBuilder(Z80Dialect.Instance);
        foreach (var builder in new[] { sm83, z80 })
        {
            builder.LoadA(0xC000);
            builder.StoreAToHlIncrement();
            builder.SwapA();
        }

        Assert.Equal([0xFA, 0x00, 0xC0, 0x22, 0xCB, 0x37], sm83.Build());
        Assert.Equal([0x3A, 0x00, 0xC0, 0x77, 0x23, 0x07, 0x07, 0x07, 0x07], z80.Build());
    }

    [Fact]
    public void Shared_helpers_emit_the_same_bytes_in_both_dialects()
    {
        byte[] Emit(Z80FamilyDialect dialect)
        {
            var builder = new FlatBuilder(dialect);
            builder.LoadAImmediate(0x12);
            builder.LoadHl(0xC100);
            builder.AddHlDe();
            builder.StoreHlA();
            builder.CompareImmediate(3);
            return builder.Build();
        }

        Assert.Equal(Emit(Sm83Dialect.Instance), Emit(Z80Dialect.Instance));
    }

    // A constant load takes XOR A for zero, one byte, and LD A,n for the rest (#3636).
    [Fact]
    public void A_constant_load_of_zero_is_one_xor()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.LoadAConstant(0);
        builder.LoadAConstant(0x40);

        Assert.Equal([0xAF, 0x3E, 0x40], builder.Build());
    }

    // #1285: A already holds what a load would read, so the load is left out.
    [Fact]
    public void A_work_ram_byte_stored_and_read_back_right_away_is_not_loaded_again()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.StoreA(0xC0E3);
        builder.LoadA(0xC0E3);
        builder.Emit(0xEE, 0x80); // XOR $80

        Assert.Equal([0x32, 0xE3, 0xC0, 0xEE, 0x80], builder.Build());
    }

    // #1478: the SM83 high RAM above the OAM DMA routine is RAM too, reached with LDH.
    [Fact]
    public void A_high_ram_byte_stored_and_read_back_right_away_is_not_loaded_again_on_the_sm83_only()
    {
        var sm83 = new FlatBuilder(Sm83Dialect.Instance);
        sm83.StoreA(0xFF8A);
        sm83.LoadA(0xFF8A);
        var z80 = new FlatBuilder(Z80Dialect.Instance);
        z80.StoreA(0xFF8A);
        z80.LoadA(0xFF8A);

        Assert.Equal([0xE0, 0x8A], sm83.Build());
        Assert.Equal([0x32, 0x8A, 0xFF, 0x3A, 0x8A, 0xFF], z80.Build());
    }

    [Fact]
    public void A_store_read_back_after_a_label_another_instruction_or_from_a_register_is_loaded_again()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.StoreA(0xC0E3);
        builder.Label("join");
        builder.LoadA(0xC0E3);
        builder.StoreA(0xC0E3);
        builder.IncrementA();
        builder.LoadA(0xC0E3);
        builder.StoreA(0xFF00); // a hardware register need not read back what was written
        builder.LoadA(0xFF00);

        Assert.Equal(
            [0x32, 0xE3, 0xC0, 0x3A, 0xE3, 0xC0, 0x32, 0xE3, 0xC0, 0x3C, 0x3A, 0xE3, 0xC0, 0x32, 0x00, 0xFF, 0x3A, 0x00, 0xFF],
            builder.Build());
    }

    [Fact]
    public void A_constant_already_in_a_is_not_loaded_again_until_a_label_or_another_instruction()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.LoadAImmediate(0);
        builder.StoreA(0xC073);
        builder.LoadAImmediate(0);
        builder.StoreHlA();
        builder.LoadAImmediate(0);
        builder.StoreA(0xC06E);
        builder.LoadAImmediate(1);
        builder.Label("join");
        builder.LoadAImmediate(1);
        builder.IncrementA();
        builder.LoadAImmediate(2);

        Assert.Equal(
            [0x3E, 0x00, 0x32, 0x73, 0xC0, 0x77, 0x32, 0x6E, 0xC0, 0x3E, 0x01, 0x3E, 0x01, 0x3C, 0x3E, 0x02],
            builder.Build());
    }

    [Fact]
    public void A_ram_byte_stays_in_a_across_non_clobbering_ops_and_reloads_after_writes_or_calls()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.LoadA(0xC089);
        builder.CompareImmediate(6);
        builder.JumpAbsolute(0xD2, "done"); // JP/JR NC does not clobber A on fall-through
        builder.LoadHl(0xC100);
        builder.LoadA(0xC089);              // elided: A still holds ($C089)
        builder.LoadBFromA();
        builder.LoadA(0xC089);              // elided
        builder.StoreHlA();                 // indirect store may alias $C089
        builder.LoadA(0xC089);              // reloaded
        builder.JumpAbsolute(0xCD, "sub");  // CALL may write $C089 and A
        builder.LoadA(0xC089);              // reloaded
        builder.Label("done");
        builder.Label("sub");
        builder.Emit(0xC9);

        // LD A,($C089); CP 6; JR NC,+10; LD HL,$C100; LD B,A; LD (HL),A; LD A,($C089); CALL sub; LD A,($C089); RET
        Assert.Equal(
            [
                0x3A, 0x89, 0xC0,
                0xFE, 0x06,
                0x30, 0x0E,
                0x21, 0x00, 0xC1,
                0x47,
                0x77,
                0x3A, 0x89, 0xC0,
                0xCD, 0x15, 0x01,
                0x3A, 0x89, 0xC0,
                0xC9,
            ],
            builder.Build());
    }

    [Fact]
    public void Xor_a_tracks_zero_in_a_and_a_constant_survives_non_clobbering_ops()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.XorA();
        builder.LoadAImmediate(0);          // elided: XOR A left 0 in A
        builder.CompareImmediate(1);
        builder.LoadHl(0xC200);
        builder.StoreHlA();
        builder.LoadAImmediate(0);          // elided: StoreHlA leaves A untouched
        builder.XorA();                     // never elided: sets flags

        Assert.Equal([0xAF, 0xFE, 0x01, 0x21, 0x00, 0xC2, 0x77, 0xAF], builder.Build());
    }

    [Fact]
    public void Labels_and_fixups_resolve_against_the_builder_origin()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var loop = builder.CreateLabel("loop");
        var done = builder.CreateLabel("done");
        builder.Label(loop);
        builder.DecrementA();
        builder.JumpRelative(0x20, loop);
        builder.LoadHl(done);
        builder.Label(done);
        builder.ExternalLabel("vdp", 0xBEEF);
        builder.EmitLabelLowByte("vdp");
        builder.EmitLabelHighByte("vdp");

        // DEC A; JR NZ,-3; LD HL,$0106; low/high bytes of the external label.
        Assert.Equal([0x3D, 0x20, 0xFD, 0x21, 0x06, 0x01, 0xEF, 0xBE], builder.Build());
        Assert.True(builder.TryLabelAddress(done, out var address));
        Assert.Equal(0x0106, address);
    }

    [Fact]
    public void A_b_counted_loop_branches_back_to_its_label_in_both_dialects()
    {
        byte[] Loop(Z80FamilyDialect dialect)
        {
            var builder = new FlatBuilder(dialect);
            var loop = builder.CreateLabel("loop");
            builder.Label(loop);
            builder.DecrementA();
            builder.DecrementBJumpIfNotZero(loop);
            return builder.Build();
        }

        // DEC A; DJNZ -3 on the Z80; DEC A; DEC B; JR NZ,-4 on the SM83.
        Assert.Equal([0x3D, 0x10, 0xFD], Loop(Z80Dialect.Instance));
        Assert.Equal([0x3D, 0x05, 0x20, 0xFC], Loop(Sm83Dialect.Instance));
    }

    [Fact]
    public void Relative_branches_out_of_range_are_rejected()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var far = builder.CreateLabel("far");
        builder.JumpRelative(0x18, far);
        builder.Emit(new byte[200]);
        builder.Label(far);

        var exception = Assert.Throws<RetroSharp.Core.CompilerDiagnosticException>(() => builder.Build());

        var diagnostic = Assert.Single(exception.Diagnostics);
        Assert.Equal((RetroSharp.Core.DiagnosticCodes.TargetLinkError, true), (diagnostic.Code, diagnostic.Location.IsProgram));
        Assert.Equal($"Relative jump to '{far}' is out of range.", exception.Message);
    }

    // #1477, #3895: a direct jump takes its relative form, a byte shorter, where its target is in reach of it in
    // the placed program, and its absolute form where it is not, in the one build.
    [Fact]
    public void A_direct_jump_is_relative_in_reach_and_absolute_out_of_it()
    {
        var program = new FlatBuilder(Z80Dialect.Instance);
        program.JumpAbsolute(0xCA, "near");
        program.JumpAbsolute("far");
        program.Label("near");
        program.Emit(new byte[200]);
        program.Label("far");
        program.Emit(0xC9);

        var bytes = program.Build();

        // JR Z,+3 to near at $0105; JP far, at $0105 + 200.
        Assert.Equal([0x28, 0x03, 0xC3, 0xCD, 0x01], bytes[..5]);
    }

    // A jump is in reach or not by the forms the jumps between it and its target take: 126 bytes and a jump that
    // reaches its own target are 128 bytes to cross, one more than a relative jump back can, so the outer is absolute.
    [Fact]
    public void A_jump_reaches_its_target_by_the_forms_of_the_jumps_between_them()
    {
        var program = new FlatBuilder(Z80Dialect.Instance);
        program.Label("head");
        program.Emit(new byte[124]);
        program.JumpAbsolute("next");
        program.Label("next");
        program.JumpAbsolute("head");
        program.JumpAbsolute("head");

        var bytes = program.Build();

        // JR next; JR head, from 128 bytes after it; JP head, from 130.
        Assert.Equal([0x18, 0x00, 0x18, 0x80, 0xC3, 0x00, 0x01], bytes[124..]);
    }

    // The code before a fixed address counts each jump at the size its form takes, so the padding up to the address
    // and what is built for an address are the placement's (the Master System's interrupt vectors and fixed data).
    [Fact]
    public void Padding_and_bytes_built_for_their_address_follow_the_forms_the_jumps_before_them_take()
    {
        var program = new FlatBuilder(Z80Dialect.Instance);
        program.JumpAbsolute("vector");
        program.PadTo(0x0108);
        program.Label("vector");
        program.EmitAtAddress(2, address => [(byte)address, (byte)(address >> 8)]);

        var bytes = program.Build();

        Assert.Equal([0x18, 0x06, 0, 0, 0, 0, 0, 0, 0x08, 0x01], bytes);
    }

    [Fact]
    public void Code_that_overruns_the_address_it_pads_up_to_fails_the_build()
    {
        var program = new FlatBuilder(Z80Dialect.Instance);
        program.Emit(new byte[9]);
        program.PadTo(0x0108);

        var exception = Assert.Throws<InternalCompilerError>(() => program.Build());

        Assert.Contains("$0108 overruns it by 1 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementAtHl_and_DecrementAtHl_keep_constant_A_and_element_address_but_invalidate_cached_RAM_A()
    {
        var address = new Z80FamilyElementAddress(0xC000, 0xC100, 4);
        var program = new FlatBuilder(Z80Dialect.Instance);
        program.ElementAddresses.HoldHl(address);
        program.LoadAImmediate(0x42);
        program.StoreA(0xC010);
        program.IncrementAtHl();
        // Constant A survives INC (HL), so LoadAImmediate(0x42) is elided; RAM A is invalidated, so LoadA reloads.
        program.LoadAImmediate(0x42);
        program.LoadA(0xC010);
        program.DecrementAtHl();
        program.LoadA(0xC010);

        Assert.Equal(address, program.ElementAddresses.Hl);
        Assert.Equal(
            [
                0x3E, 0x42,       // LD A,$42
                0x32, 0x10, 0xC0, // LD ($C010),A
                0x34,             // INC (HL)
                0x3A, 0x10, 0xC0, // LD A,($C010) (not elided: INC (HL) invalidated aRamAddress)
                0x35,             // DEC (HL)
                0x3A, 0x10, 0xC0, // LD A,($C010) (not elided: DEC (HL) invalidated aRamAddress)
            ],
            program.Build());
    }

    [Fact]
    public void Unknown_labels_name_the_builder_scope()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.JumpAbsolute("missing");

        var exception = Assert.Throws<InternalCompilerError>(() => builder.Build());

        Assert.Equal("Unknown test ROM label 'missing'.", exception.Message);
    }

    private sealed class FlatBuilder(Z80FamilyDialect dialect)
        : Z80FamilyBuilder(dialect, new Z80FamilyFlatBankingModel(0x0100))
    {
        protected override string LabelScope => "test ROM";
    }
}
