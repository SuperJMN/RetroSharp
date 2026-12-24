namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using Xunit;

// Builder state used by the SDK when reading successive fields of a runtime element.
public sealed class Z80FamilyElementAddressTests
{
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

    private sealed class FlatBuilder(Z80FamilyDialect dialect) : Z80FamilyBuilder(dialect, new Z80FamilyFlatBankingModel(0x0100))
    {
        protected override string LabelScope => "test ROM";
    }
}
