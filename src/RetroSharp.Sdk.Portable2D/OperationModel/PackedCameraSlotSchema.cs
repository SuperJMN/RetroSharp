using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>A logical field of a packed-camera prepare/commit slot.</summary>
public enum PackedCameraSlotField
{
    /// <summary>The slot lifecycle state (<see cref="PackedCameraStateProtocol"/>).</summary>
    State,

    /// <summary>Column or row (<see cref="PackedCameraStateProtocol"/>).</summary>
    Axis,

    /// <summary>The direction the camera moved to expose the edge.</summary>
    Direction,

    /// <summary>Low byte of the world column or row the edge streams.</summary>
    WorldEdgeLow,

    /// <summary>High byte of the world column or row the edge streams.</summary>
    WorldEdgeHigh,

    /// <summary>The background-buffer column or row the edge is written to.</summary>
    Target,

    /// <summary>The first buffer cell along the edge.</summary>
    TargetStart,

    /// <summary>Low byte of the first world cell along the edge.</summary>
    OrthogonalLow,

    /// <summary>High byte of the first world cell along the edge.</summary>
    OrthogonalHigh,

    /// <summary>Number of tiles the prepared edge carries.</summary>
    PayloadLength,
}

/// <summary>Which descriptor fields a target compares before a resident slot may commit.</summary>
public enum PackedCameraSlotValidation
{
    /// <summary>
    /// Only <see cref="PackedCameraSlotSchema.IdentityFields"/>: the edge is identified by axis,
    /// direction, world edge and buffer target, and its geometry is trusted.
    /// </summary>
    Identity,

    /// <summary>Every field in <see cref="PackedCameraSlotSchema.DescriptorFields"/>.</summary>
    Descriptor,
}

/// <summary>How a prepared edge walks the orthogonal axis of the world.</summary>
public enum PackedCameraEdgeIteration
{
    /// <summary>
    /// Requests are sized to stay inside the world; a coordinate past its extent is a bounds error.
    /// </summary>
    InsideWorld,

    /// <summary>
    /// The edge copies a fixed-length run of the buffer plane and the orthogonal iterator wraps at
    /// the world's extent. Wrapped cells land only in buffer cells that a world-clamped camera never
    /// shows.
    /// </summary>
    WrapAtWorldExtent,
}

/// <summary>
/// The target-neutral schema of a packed-camera slot: the fields every target writes when it
/// prepares an edge and the subset that identifies the edge. Targets supply the physical offsets
/// through <see cref="PackedCameraSlotMap"/>.
/// </summary>
public static class PackedCameraSlotSchema
{
    /// <summary>Fields written when an edge is prepared, in canonical order.</summary>
    public static IReadOnlyList<PackedCameraSlotField> DescriptorFields { get; } =
    [
        PackedCameraSlotField.Axis,
        PackedCameraSlotField.Direction,
        PackedCameraSlotField.WorldEdgeLow,
        PackedCameraSlotField.WorldEdgeHigh,
        PackedCameraSlotField.Target,
        PackedCameraSlotField.TargetStart,
        PackedCameraSlotField.OrthogonalLow,
        PackedCameraSlotField.OrthogonalHigh,
        PackedCameraSlotField.PayloadLength,
    ];

    /// <summary>Descriptor fields that identify which edge a slot holds.</summary>
    public static IReadOnlyList<PackedCameraSlotField> IdentityFields { get; } =
    [
        PackedCameraSlotField.Axis,
        PackedCameraSlotField.Direction,
        PackedCameraSlotField.WorldEdgeLow,
        PackedCameraSlotField.WorldEdgeHigh,
        PackedCameraSlotField.Target,
    ];

    /// <summary>The fields a commit compares under the given validation.</summary>
    public static IReadOnlyList<PackedCameraSlotField> FieldsFor(PackedCameraSlotValidation validation) =>
        validation switch
        {
            PackedCameraSlotValidation.Identity => IdentityFields,
            PackedCameraSlotValidation.Descriptor => DescriptorFields,
            _ => throw new ArgumentOutOfRangeException(nameof(validation), validation, null),
        };
}

/// <summary>
/// A target's physical map of the packed-camera slot schema. Every schema field, including the
/// state, has a distinct byte offset inside the slot; targets may keep private bytes in the
/// remaining offsets.
/// </summary>
public sealed class PackedCameraSlotMap
{
    private readonly IReadOnlyDictionary<PackedCameraSlotField, int> offsets;

    private PackedCameraSlotMap(
        string targetName,
        int slotBytes,
        IReadOnlyDictionary<PackedCameraSlotField, int> offsets,
        PackedCameraSlotValidation validation,
        PackedCameraEdgeIteration edgeIteration)
    {
        TargetName = targetName;
        SlotBytes = slotBytes;
        this.offsets = offsets;
        Validation = validation;
        EdgeIteration = edgeIteration;
    }

    /// <summary>The target name used in diagnostics.</summary>
    public string TargetName { get; }

    /// <summary>The size of one slot, including target-private bytes.</summary>
    public int SlotBytes { get; }

    /// <summary>Which fields the target compares before a resident slot may commit.</summary>
    public PackedCameraSlotValidation Validation { get; }

    /// <summary>How the target's prepared edges walk the orthogonal axis.</summary>
    public PackedCameraEdgeIteration EdgeIteration { get; }

    /// <summary>The fields this target compares before a resident slot may commit, in slot order.</summary>
    public IReadOnlyList<PackedCameraSlotField> ValidatedFields => InSlotOrder(PackedCameraSlotSchema.FieldsFor(Validation));

    /// <summary>
    /// Builds a map after checking that every field has a distinct offset inside the slot.
    /// </summary>
    public static PackedCameraSlotMap Create(
        string targetName,
        int slotBytes,
        IReadOnlyDictionary<PackedCameraSlotField, int> offsets,
        PackedCameraSlotValidation validation,
        PackedCameraEdgeIteration edgeIteration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetName);
        ArgumentNullException.ThrowIfNull(offsets);
        if (slotBytes <= 0)
        {
            throw new InternalCompilerError($"{targetName} packed-camera slots need a positive size, got {slotBytes}.");
        }

        foreach (var field in Enum.GetValues<PackedCameraSlotField>())
        {
            if (!offsets.TryGetValue(field, out var offset))
            {
                throw new InternalCompilerError($"{targetName} packed-camera slot map has no offset for field {field}.");
            }

            if (offset < 0 || offset >= slotBytes)
            {
                throw new InternalCompilerError(
                    $"{targetName} packed-camera slot field {field} at offset {offset} lies outside the {slotBytes}-byte slot.");
            }
        }

        var shared = offsets.GroupBy(pair => pair.Value).FirstOrDefault(group => group.Count() > 1);
        if (shared is not null)
        {
            throw new InternalCompilerError(
                $"{targetName} packed-camera slot fields {string.Join(", ", shared.Select(pair => pair.Key))} share offset {shared.Key}.");
        }

        return new PackedCameraSlotMap(
            targetName,
            slotBytes,
            offsets.ToDictionary(pair => pair.Key, pair => pair.Value),
            validation,
            edgeIteration);
    }

    /// <summary>The byte offset of a field inside the slot.</summary>
    public int OffsetOf(PackedCameraSlotField field) => offsets[field];

    /// <summary>Orders fields by their offset in this target's slot.</summary>
    public IReadOnlyList<PackedCameraSlotField> InSlotOrder(IEnumerable<PackedCameraSlotField> fields) =>
        fields.OrderBy(OffsetOf).ToArray();

    /// <summary>
    /// Fails when an emitter implements a different edge iteration than this map declares, so the
    /// declared policy cannot drift from the emitted runtime.
    /// </summary>
    public void RequireEdgeIteration(PackedCameraEdgeIteration implemented, string emitter)
    {
        if (EdgeIteration != implemented)
        {
            throw new InternalCompilerError(
                $"{TargetName} {emitter} implements packed-camera edge iteration {implemented}, but the slot map declares {EdgeIteration}.");
        }
    }

    /// <summary>True when the fields occupy consecutive offsets in the given order.</summary>
    public bool AreContiguous(IReadOnlyList<PackedCameraSlotField> fields) =>
        fields.Select((field, index) => OffsetOf(field) - index).Distinct().Count() <= 1;
}
