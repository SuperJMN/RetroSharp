using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using Xunit;

namespace RetroSharp.Sdk.Frontend.Tests;

public class PackedCameraSlotSchemaTests
{
    [Fact]
    public void Descriptor_fields_cover_every_field_except_the_state()
    {
        Assert.Equal(
            Enum.GetValues<PackedCameraSlotField>().Where(field => field != PackedCameraSlotField.State),
            PackedCameraSlotSchema.DescriptorFields);
    }

    [Fact]
    public void Identity_fields_name_the_edge_and_its_buffer_target()
    {
        Assert.Equal(
            [
                PackedCameraSlotField.Axis,
                PackedCameraSlotField.Direction,
                PackedCameraSlotField.WorldEdgeLow,
                PackedCameraSlotField.WorldEdgeHigh,
                PackedCameraSlotField.Target,
            ],
            PackedCameraSlotSchema.IdentityFields);
        Assert.All(PackedCameraSlotSchema.IdentityFields, field => Assert.Contains(field, PackedCameraSlotSchema.DescriptorFields));
    }

    [Theory]
    [InlineData(PackedCameraSlotValidation.Identity, 5)]
    [InlineData(PackedCameraSlotValidation.Descriptor, 9)]
    public void Validation_selects_the_identity_or_the_whole_descriptor(PackedCameraSlotValidation validation, int fields)
    {
        Assert.Equal(fields, PackedCameraSlotSchema.FieldsFor(validation).Count);
    }

    [Fact]
    public void Map_orders_fields_by_the_target_offsets()
    {
        var offsets = Offsets();
        offsets[PackedCameraSlotField.TargetStart] = 12;
        var map = Map(offsets, slotBytes: 13, PackedCameraSlotValidation.Descriptor);

        Assert.Equal(12, map.OffsetOf(PackedCameraSlotField.TargetStart));
        Assert.Equal(PackedCameraSlotField.TargetStart, map.InSlotOrder(PackedCameraSlotSchema.DescriptorFields)[^1]);
        Assert.Equal(PackedCameraSlotField.TargetStart, map.ValidatedFields[^1]);
        Assert.Equal(PackedCameraEdgeIteration.InsideWorld, map.EdgeIteration);
    }

    [Fact]
    public void Identity_validation_lists_only_identity_fields_in_slot_order()
    {
        var map = Map(Offsets(), slotBytes: 10, PackedCameraSlotValidation.Identity);

        Assert.Equal(PackedCameraSlotSchema.IdentityFields, map.ValidatedFields);
    }

    [Fact]
    public void Contiguity_follows_consecutive_offsets()
    {
        var map = Map(Offsets(), slotBytes: 10, PackedCameraSlotValidation.Identity);

        Assert.True(map.AreContiguous([PackedCameraSlotField.Axis, PackedCameraSlotField.Direction, PackedCameraSlotField.WorldEdgeLow]));
        Assert.False(map.AreContiguous([PackedCameraSlotField.Axis, PackedCameraSlotField.WorldEdgeLow]));
        Assert.False(map.AreContiguous([PackedCameraSlotField.Direction, PackedCameraSlotField.Axis]));
    }

    [Fact]
    public void Edge_iteration_requirement_rejects_an_emitter_with_another_policy()
    {
        var map = Map(Offsets(), slotBytes: 10, PackedCameraSlotValidation.Identity);

        map.RequireEdgeIteration(PackedCameraEdgeIteration.InsideWorld, "edge preparation");
        var exception = Assert.Throws<InternalCompilerError>(() =>
            map.RequireEdgeIteration(PackedCameraEdgeIteration.WrapAtWorldExtent, "plane copy"));

        Assert.Equal(
            "test plane copy implements packed-camera edge iteration WrapAtWorldExtent, but the slot map declares InsideWorld.",
            exception.Message);
    }

    [Fact]
    public void Map_rejects_a_missing_field()
    {
        var offsets = Offsets();
        offsets.Remove(PackedCameraSlotField.PayloadLength);

        var exception = Assert.Throws<InternalCompilerError>(() => Map(offsets, slotBytes: 10, PackedCameraSlotValidation.Identity));

        Assert.Equal("test packed-camera slot map has no offset for field PayloadLength.", exception.Message);
    }

    [Fact]
    public void Map_rejects_an_offset_outside_the_slot()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => Map(Offsets(), slotBytes: 9, PackedCameraSlotValidation.Identity));

        Assert.Equal("test packed-camera slot field PayloadLength at offset 9 lies outside the 9-byte slot.", exception.Message);
    }

    [Fact]
    public void Map_rejects_fields_sharing_an_offset()
    {
        var offsets = Offsets();
        offsets[PackedCameraSlotField.Target] = offsets[PackedCameraSlotField.Axis];

        var exception = Assert.Throws<InternalCompilerError>(() => Map(offsets, slotBytes: 10, PackedCameraSlotValidation.Identity));

        Assert.Equal("test packed-camera slot fields Axis, Target share offset 1.", exception.Message);
    }

    private static Dictionary<PackedCameraSlotField, int> Offsets() =>
        Enum.GetValues<PackedCameraSlotField>().ToDictionary(field => field, field => (int)field);

    private static PackedCameraSlotMap Map(
        IReadOnlyDictionary<PackedCameraSlotField, int> offsets,
        int slotBytes,
        PackedCameraSlotValidation validation) =>
        PackedCameraSlotMap.Create("test", slotBytes, offsets, validation, PackedCameraEdgeIteration.InsideWorld);
}
