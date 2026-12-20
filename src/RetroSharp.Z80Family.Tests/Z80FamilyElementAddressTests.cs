namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using Xunit;

// #1166, #1272: on the Z80 and the SM83 the language core follows which array element address HL holds and moves HL to
// the next access through the same index instead of computing the address again; since #1374 also
// across a push and pop, past the end of an inline call and at a while head. These tests pin the
// builder's tracking and where the core reuses or recomputes an address; the Master System tests
// run the same shapes and check their values.
public sealed class Z80FamilyElementAddressTests
{
    private const ushort UserLocalsStart = 0xC000;
    private const int UserLocalsLength = 0xE0;
    private const ushort WordScratch = UserLocalsStart + UserLocalsLength + 2;

    private static readonly Z80FamilyElementAddress Walker = new(0xC010, 0xC000, 3);
    private static readonly Z80FamilyElementAddress OtherWalker = new(0xC011, 0xC000, 3);

    [Fact]
    public void A_label_keeps_an_address_only_when_every_path_to_it_holds_it()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;
        var join = builder.CreateLabel("join");
        var other = builder.CreateLabel("other");

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, join);
        builder.Label(join);
        Assert.Equal(Walker, addresses.Hl);

        builder.JumpAbsolute(0xCA, other);
        addresses.HoldHl(OtherWalker);
        builder.Label(other);
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void Code_after_an_unconditional_jump_takes_only_what_the_jumps_bring()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;
        var arm = builder.CreateLabel("arm");
        var end = builder.CreateLabel("end");

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, arm);
        addresses.HoldHl(OtherWalker);
        builder.JumpAbsolute(end);
        builder.Label(arm);
        Assert.Equal(Walker, addresses.Hl);
        builder.Label(end);
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void A_label_no_jump_has_reached_keeps_nothing_and_a_contradicting_back_edge_is_an_internal_error()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;
        var loop = builder.CreateLabel("loop");
        var join = builder.CreateLabel("join");

        // A loop head: its back edge comes later.
        addresses.HoldHl(Walker);
        builder.Label(loop);
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, join);
        builder.Label(join);
        Assert.Equal(Walker, addresses.Hl);
        addresses.HoldHl(OtherWalker);

        // The code after the label already reuses the walker, so this cannot be repaired.
        Assert.Throws<InternalCompilerError>(() => builder.JumpRelative(0x20, join));
    }

    [Fact]
    public void A_call_a_store_to_the_index_and_unknown_bytes_forget_the_address()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCD, "routine"); // CALL
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.StoreA(0xC011);
        Assert.Equal(Walker, addresses.Hl);
        builder.StoreA(Walker.IndexAddress);
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.ExternalLabel("index", Walker.IndexAddress);
        builder.StoreA("index");
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.StoreA("placed_later");
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.Emit(0x00); // the builder does not read raw bytes
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void Helpers_that_leave_hl_alone_keep_it_whatever_their_operands()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;

        // 221 is the IX prefix byte; as an operand it is only data.
        addresses.HoldHl(Walker);
        builder.LoadAImmediate(221);
        builder.AddAImmediate(221);
        builder.LoadA(0xC0DD);
        builder.StoreA(0xC0DD);
        builder.LoadAFromHl();
        builder.CompareImmediate(3);
        builder.StoreHlA();
        builder.PushHl();
        Assert.Equal(Walker, addresses.Hl);

        builder.IncrementHl();
        Assert.Equal(Walker with { FieldBase = 0xC001 }, addresses.Hl);
        builder.DecrementHl();
        builder.DecrementHl();
        Assert.Equal(Walker with { FieldBase = 0xBFFF }, addresses.Hl);

        builder.PopHl();
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void The_sm83_builder_tracks_element_addresses_too()
    {
        var builder = new FlatBuilder(Sm83Dialect.Instance);

        builder.ElementAddresses.HoldHl(Walker);
        builder.IncrementHl();

        Assert.Equal(Walker with { FieldBase = 0xC001 }, builder.ElementAddresses.Hl);
        builder.PopHl();
        Assert.Null(builder.ElementAddresses.Hl);
    }

    [Fact]
    public void Accesses_through_one_index_compute_the_address_once_on_the_sm83()
    {
        var compiled = CompileMain("u8 sum = walkers[i].y + walkers[i].z;", Sm83Dialect.Instance);
        var index = compiled.Variables.Single(candidate => candidate.Name == "i").Address;

        Assert.Equal(1, compiled.Count([0xFA, (byte)index, (byte)(index >> 8)])); // LD A,(i)
        Assert.Equal(1, compiled.Count([0x23, 0x7E])); // INC HL to the next field; LD A,(HL)
    }

    [Fact]
    public void Accesses_through_one_index_in_a_statement_compute_the_address_once()
    {
        var compiled = CompileMain("u8 sum = walkers[i].y + walkers[i].z;");

        Assert.Equal(1, compiled.Count(LoadOf(compiled, "i")));
        Assert.Equal(1, compiled.Count([0x23, 0x7E])); // INC HL to the next field; LD A,(HL)
    }

    [Fact]
    public void Stores_in_consecutive_statements_compute_the_address_once()
    {
        var compiled = CompileMain("walkers[i].y = 5; walkers[i].z = 221; walkers[i].x = 7;");

        Assert.Equal(1, compiled.Count(LoadOf(compiled, "i")));
        // INC HL to the next field, then its store; a variable's address can hold the same byte.
        Assert.Equal(1, compiled.Count([0x23, 0x3E, 221, 0x77]));
        Assert.Equal(1, compiled.Count([0x2B, 0x2B])); // DEC HL; DEC HL back to the first field
    }

    [Fact]
    public void A_far_field_is_reached_with_one_addition()
    {
        var compiled = CompileMain("u8 sum = wides[i].a + wides[i].h;");

        Assert.Equal(1, compiled.Count(LoadOf(compiled, "i")));
        Assert.Equal(1, compiled.Count([0x11, 0x07, 0x00, 0x19])); // LD DE,7; ADD HL,DE
    }

    [Fact]
    public void A_16_bit_field_read_leaves_hl_on_the_element_for_the_next_access()
    {
        var compiled = CompileMain("i16 wide = movers[i].x; u8 near = movers[i].y;");

        // LD A,(HL); INC HL; LD A,(HL) for the word, then HL already holds the next field.
        Assert.Equal(1, compiled.Count(LoadOf(compiled, "i")));
    }

    [Fact]
    public void A_lone_access_is_computed_as_before()
    {
        var z80 = CompileMain("u8 only = walkers[i].y; if (only == 3) { only = 4; }");
        var sm83 = CompileMain("u8 only = walkers[i].y; if (only == 3) { only = 4; }", Sm83Dialect.Instance);

        Assert.Equal(sm83.Bytes.Length, z80.Bytes.Length);
        Assert.All(
            Enumerable.Range(0, z80.Bytes.Length).Where(index => z80.Bytes[index] != sm83.Bytes[index]),
            index => Assert.Contains((sm83.Bytes[index], z80.Bytes[index]), new[] { ((byte)0xFA, (byte)0x3A), ((byte)0xEA, (byte)0x32) }));
    }

    [Fact]
    public void A_condition_that_stops_early_reuses_the_address_on_the_path_that_goes_on()
    {
        var compiled = CompileMain("u8 hit = 0; if (walkers[i].y == 1 && walkers[i].z == 2) { hit = 1; }");

        Assert.Equal(1, compiled.Count(LoadOf(compiled, "i")));
    }

    [Fact]
    public void A_store_to_the_index_between_accesses_computes_the_address_again()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; i = 2; u8 second = walkers[i].z;");

        // The second computation reads i from A, which the store just wrote, so the address
        // additions are what is counted: LD E,A; LD D,0; ADD HL,DE.
        Assert.Equal(2, compiled.Count([0x5F, 0x16, 0x00, 0x19]));
    }

    [Fact]
    public void A_call_between_accesses_computes_the_address_again()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; Step(first); u8 second = walkers[i].z;");

        Assert.Equal(2, compiled.Count(LoadOf(compiled, "i")));
    }

    [Fact]
    public void A_loop_head_computes_the_address_again()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; u8 n = 0; while (n < 2) { first = walkers[i].z; n = n + 1; }");

        Assert.Equal(2, compiled.Count(LoadOf(compiled, "i")));
    }

    [Fact]
    public void A_join_keeps_the_address_only_if_both_arms_keep_it()
    {
        var kept = CompileMain("u8 first = walkers[i].y; if (first == 3) { first = 1; } else { first = 2; } u8 second = walkers[i].z;");
        var lost = CompileMain("u8 first = 0; if (j == 3) { first = walkers[i].y; } u8 second = walkers[i].z;");

        Assert.Equal(1, kept.Count(LoadOf(kept, "i")));
        Assert.Equal(2, lost.Count(LoadOf(lost, "i")));
    }

    // #1284: arms that leave HL on different fields of one element meet on the same address.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arms_on_nearby_fields_of_one_element_meet_on_one_address(bool sm83)
    {
        var compiled = CompileMain(
            "u8 hit = 0; if (walkers[i].y != 0 || walkers[i].z == 0) { hit = 1; } u8 after = walkers[i].x;",
            sm83 ? Sm83Dialect.Instance : Z80Dialect.Instance);
        var load = LoadOf(compiled, "i");
        load[0] = sm83 ? (byte)0xFA : load[0]; // LD A,(nn) on the SM83

        Assert.Equal(1, compiled.Count(load));
    }

    [Fact]
    public void A_path_holding_a_nearby_field_moves_hl_before_it_meets_the_others()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;
        var join = builder.CreateLabel("join");

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, join);
        builder.IncrementHl();
        builder.JumpAbsolute(0xC2, join);
        Assert.Equal(Walker, addresses.Hl);
        builder.IncrementHl();
        builder.IncrementHl();
        builder.Label(join);

        Assert.Equal(Walker, addresses.Hl);
        // INC HL; DEC HL before the second jump; then INC HL; INC HL; DEC HL; DEC HL before the label.
        Assert.Equal([0x28, 8, 0x23, 0x2B, 0x20, 4, 0x23, 0x23, 0x2B, 0x2B], builder.Build());
    }

    [Fact]
    public void A_path_holding_a_far_field_or_another_index_does_not_meet_the_others()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;
        var far = builder.CreateLabel("far");
        var other = builder.CreateLabel("other");

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, far);
        addresses.HoldHl(Walker with { FieldBase = 0xC004 });
        builder.Label(far);
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, other);
        addresses.HoldHl(OtherWalker with { FieldBase = 0xC001 });
        builder.Label(other);
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void An_index_held_in_an_array_element_is_never_followed()
    {
        var compiled = CompileMain("u8 first = walkers[slots[0]].y + walkers[slots[0]].z;");

        Assert.Equal(2, compiled.Count(LoadOf(compiled, "slots[0]")));
    }

    // #1374: an address saved on the stack around a computation comes back with the pop, unless
    // something in between may have written its index.
    [Fact]
    public void An_address_saved_on_the_stack_comes_back_unless_the_index_may_have_changed()
    {
        Assert.Equal(Walker, AfterSaveAndRestore(builder =>
        {
            builder.LoadHl(0x1234);
            builder.StoreA(OtherWalker.IndexAddress);
            builder.ElementAddresses.HoldHl(OtherWalker);
            builder.StoreHlA(); // into an element, never an index
        }));
        Assert.Null(AfterSaveAndRestore(builder => builder.StoreA(Walker.IndexAddress)));
        Assert.Null(AfterSaveAndRestore(builder => builder.JumpAbsolute(0xCD, "routine"))); // CALL
        Assert.Null(AfterSaveAndRestore(builder => builder.Emit(0x00)));
        Assert.Null(AfterSaveAndRestore(builder => builder.StoreA("placed_later")));
        Assert.Null(AfterSaveAndRestore(builder =>
        {
            builder.LoadHl(Walker.IndexAddress);
            builder.StoreHlA(); // through an HL the builder does not follow
        }));
    }

    private static Z80FamilyElementAddress? AfterSaveAndRestore(Action<FlatBuilder> between)
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        builder.ElementAddresses.HoldHl(Walker);
        builder.PushHl();
        builder.ElementAddresses.SaveHl();
        between(builder);
        builder.PopHl();
        Assert.Null(builder.ElementAddresses.Hl);
        builder.ElementAddresses.RestoreHl();
        return builder.ElementAddresses.Hl;
    }

    [Fact]
    public void A_right_side_that_needs_hl_leaves_the_target_address_for_the_next_access()
    {
        var kept = CompileMain("walkers[i].y += walkers[j].z; u8 after = walkers[i].x;");

        Assert.Equal(2, AddressComputations(kept)); // walkers[i], walkers[j]
    }

    [Fact]
    public void A_forward_only_label_keeps_what_falls_into_it_and_any_other_label_keeps_nothing()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;

        addresses.HoldHl(Walker);
        builder.ForwardLabel("return");
        Assert.Equal(Walker, addresses.Hl);
        builder.Label("plain");
        Assert.Null(addresses.Hl);

        addresses.HoldHl(Walker);
        builder.JumpAbsolute(0xCA, "joined");
        addresses.HoldHl(OtherWalker);
        builder.ForwardLabel("joined");
        Assert.Null(addresses.Hl);
    }

    [Fact]
    public void An_inline_call_with_no_return_statement_keeps_the_address()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; Touch(ref j); u8 second = walkers[i].z;");

        Assert.Equal(1, AddressComputations(compiled));
    }

    [Fact]
    public void A_loop_head_assumes_the_entry_address_until_the_core_withdraws_it()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var addresses = builder.ElementAddresses;

        Assert.Null(builder.LoopHead("empty_head"));

        addresses.HoldHl(Walker);
        var head = builder.LoopHead("head");
        Assert.NotNull(head);
        Assert.Equal(Walker, addresses.Hl);
        builder.JumpAbsolute(0xCA, "end");
        addresses.Withdraw(head);
        builder.Emit(0x00);
        builder.JumpAbsolute("head"); // nothing rested on the head, so a jump back may hold anything
        builder.Label("end");
        Assert.Null(addresses.Hl); // the exit from the head rested on the withdrawn address

        addresses.HoldHl(Walker);
        var reused = builder.LoopHead("reused_head")!;
        addresses.OnReuse();
        Assert.True(reused.Used);
        Assert.Throws<InternalCompilerError>(() => addresses.Withdraw(reused));
        builder.Emit(0x00);
        Assert.Throws<InternalCompilerError>(() => builder.JumpAbsolute("reused_head"));
    }

    [Fact]
    public void A_loop_condition_that_reads_the_entry_element_reuses_its_address()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; while (walkers[i].z < 9) { walkers[i].z += 1; }");

        Assert.Equal(1, AddressComputations(compiled));
    }

    // A jump back that holds another element, or nothing, computes the head's address before it.
    [Theory]
    [InlineData("walkers[j].x = 1;", 3)]
    [InlineData("Step(1);", 2)]
    [InlineData("i = 0;", 2)]
    public void A_jump_back_that_lost_the_address_computes_it_again_before_the_jump(string lose, int computations)
    {
        var compiled = CompileMain($"u8 first = walkers[i].y; while (walkers[i].z < 9) {{ walkers[i].z += 1; {lose} }}");

        Assert.Equal(computations, AddressComputations(compiled));
    }

    [Fact]
    public void A_continue_holds_the_head_address_before_it_jumps_back()
    {
        var compiled = CompileMain("u8 first = walkers[i].y; while (walkers[i].z < 9) { walkers[i].z += 1; if (j == 2) { Step(1); continue; } walkers[i].x = 1; }");

        // The entry, and the continue after the call; the jump back at the end holds the address.
        Assert.Equal(2, AddressComputations(compiled));
    }

    // #1374: a word field combined with a byte field keeps the widened byte in B and C.
    [Theory]
    [InlineData("riders[i].x += riders[i].step;")]
    [InlineData("riders[i].x -= riders[j].step;")]
    [InlineData("riders[i].x += j;")]
    [InlineData("riders[i].x = riders[j].step;")]
    public void A_byte_combined_into_a_word_element_needs_no_word_scratch(string statement)
    {
        var compiled = CompileMain($"Rider riders[2]; {statement}");

        Assert.Equal(0, compiled.Count([0x32, WordScratch & 0xFF, WordScratch >> 8])); // LD (scratch),A
        Assert.Equal(0, compiled.Count([0x3A, WordScratch & 0xFF, WordScratch >> 8])); // LD A,(scratch)
    }

    private static int AddressComputations(Compiled compiled) => compiled.Count([0x5F, 0x16, 0x00, 0x19]); // LD E,A; LD D,0; ADD HL,DE

    private static byte[] LoadOf(Compiled compiled, string variable)
    {
        var address = compiled.Variables.Single(candidate => candidate.Name == variable).Address;
        return [0x3A, (byte)address, (byte)(address >> 8)];
    }

    private static Compiled CompileMain(string statements, Z80FamilyDialect? dialect = null)
    {
        var source = $$"""
                       struct Walker
                       {
                           u8 x;
                           u8 y;
                           u8 z;
                       }

                       struct Wide
                       {
                           u8 a;
                           u8 b;
                           u8 c;
                           u8 d;
                           u8 e;
                           u8 f;
                           u8 g;
                           u8 h;
                       }

                       struct Mover
                       {
                           i16 x;
                           u8 y;
                       }

                       struct Rider
                       {
                           i16 x;
                           u8 y;
                           i8 step;
                       }

                       void Step(u8 amount) {
                           u8 next = amount + 1;
                           next += 2;
                           next += 3;
                           next += 4;
                           next += 5;
                           next += 6;
                           next += 7;
                           next += 8;
                           next += 9;
                           next += 10;
                           next += 11;
                       }

                       void Touch(ref u8 value) {
                           value = value + 1;
                       }


                       void Main() {
                           Walker walkers[3];
                           Wide wides[2];
                           Mover movers[2];
                           u8 slots[2];
                           u8 i = 1;
                           u8 j = 2;
                           Step(0);
                           {{statements}}
                       }
                       """;
        var builder = new FlatBuilder(dialect ?? Z80Dialect.Instance);
        var program = new RetroSharpParser().Parse(source).Value;
        var functions = LanguageFrontend.FunctionsByName(program);
        // The compiler's own decision: Step is written to share its body once the statements call it a second time.
        var sharedBodies = LanguageFrontend.SharedBodies(
            functions,
            new Dictionary<string, string>());
        Assert.Equal(statements.Contains("Step(", StringComparison.Ordinal), sharedBodies.Bodies.Any(body => body.Name == "Step"));
        var core = new Z80FamilyLanguageCompiler(
            builder,
            new Z80FamilyLanguageProgram(
                functions,
                program.Enums.ToDictionary(enumeration => enumeration.Name, StringComparer.Ordinal),
                program.Structs.ToDictionary(structure => structure.Name, StringComparer.Ordinal),
                new Dictionary<string, CompilerGeneratedRomTable>(),
                new TargetIntrinsicCatalog("z80-test", "Z80 test", []),
                sharedBodies,
                program.Declarations,
                new Dictionary<string, RetroSharp.Sdk.CompilerModel.UserStorageGroup>()),
            new Z80FamilyStorageLayout(
                new RuntimeRamRange("user locals", UserLocalsStart, UserLocalsLength),
                null,
                WordScratch,
                "Z80 test",
                "RAM"),
            new NoHardwareTargetLowering(),
            "Z80 test");
        core.EmitBlockWithReturnTarget(functions["Main"].Block, "main_return");
        builder.Emit(0xC9); // RET: the subroutine's body is not part of these shapes
        builder.Label("user_fn_Step");
        builder.Emit(0xC9);
        return new Compiled(builder.Build(), core.UserVariables);
    }

    private sealed record Compiled(byte[] Bytes, IReadOnlyList<Z80FamilyUserVariable> Variables)
    {
        public int Count(byte[] sequence) =>
            Enumerable.Range(0, Bytes.Length - sequence.Length + 1)
                .Count(index => sequence.Select((value, offset) => Bytes[index + offset] == value).All(match => match));
    }

    // A target with no hardware: it owns no calls, values or tables.
    private sealed class NoHardwareTargetLowering : IZ80FamilyTargetLowering
    {
        public bool TryEmitCall(FunctionCall call) => false;

        public bool TryEmitValueCall(FunctionCall call) => false;

        public bool TryEmitWordValueCall(FunctionCall call) => false;

        public void ValidateNarrowing(ExpressionSyntax expression, string destinationType)
        {
        }

        public void EnterForBody(ForSyntax loop)
        {
        }

        public void LeaveForBody()
        {
        }

        public void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
        {
        }

        public void LeaveExpandedCall()
        {
        }

        public bool TryEmitPlacedTableByteRead(string label) => false;

        public bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action<BlockSyntax> emit) => false;
    }

    private sealed class FlatBuilder(Z80FamilyDialect dialect) : Z80FamilyBuilder(dialect, new Z80FamilyFlatBankingModel(0x0100))
    {
        protected override string LabelScope => "test ROM";
    }
}
