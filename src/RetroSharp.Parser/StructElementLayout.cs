using RetroSharp.Core;

namespace RetroSharp.Parser;

/// <summary>
/// A scalar field of an array element, by the names that reach it from the element (<c>[motion, x]</c>), with its type
/// and byte offset.
/// </summary>
public sealed record StructElementField(IReadOnlyList<string> Names, string Type, int Offset)
{
    /// <summary>The names joined by dots (<c>motion.x</c>), the name the targets give the field's storage.</summary>
    public string Path => string.Join('.', Names);
}

/// <summary>
/// The byte layout of one element of a struct array, shared by every back end so that
/// they place the same field at the same offset. An aggregate field of the element is flattened
/// into its scalar fields, in declaration order, at the offsets they follow on from
/// (<c>Shot { Motion motion; u8 age; }</c> holds <c>motion.x</c>, <c>motion.y</c>, then <c>age</c>):
/// the element is the same bytes as one written with those fields by hand, so a nested field costs
/// what a flat one costs (#1311). An explicit-layout element, the layout an aggregate with a union
/// field takes, keeps each field at its declared offset. A union's case is laid out as an element of
/// its type, and a union takes its tag and its largest case (<see cref="UnionBytesOf"/>). The bytes a
/// variable of any type takes are measured by the same rule (<see cref="BytesOf"/>), so a variable and
/// an element of a type take the same bytes, and the union lowering, the bind and the type rule give a
/// type the same bytes. It reads only the declarations, so it lives beside them, where the back ends
/// can share it without reaching past the language frontend's root seam.
/// </summary>
public sealed class StructElementLayout
{
    private StructElementLayout(int stride, IReadOnlyList<StructElementField> fields)
    {
        Stride = stride;
        Fields = fields;
        Offsets = fields.ToDictionary(field => field.Path, field => field.Offset, StringComparer.Ordinal);
    }

    /// <summary>The bytes from one element to the next.</summary>
    public int Stride { get; }

    /// <summary>The scalar fields, in declaration order with the fields of a nested aggregate in its place.</summary>
    public IReadOnlyList<StructElementField> Fields { get; }

    /// <summary>The byte offset of each scalar field within the element, by its path.</summary>
    public IReadOnlyDictionary<string, int> Offsets { get; }

    /// <summary>
    /// The layout of an element of type <paramref name="element"/>. <paramref name="storageSize"/> is the
    /// bytes of a scalar type on the target. An element with the sequential layout cannot hold an array field,
    /// directly or in a nested aggregate, nor a nested aggregate with an explicit layout (one that holds a union
    /// field); those are refused with the message <see cref="Refusal"/> gives. Its stride, and the offset each field
    /// follows on from, are the bytes <see cref="BytesOf"/> measures.
    /// </summary>
    public static StructElementLayout Of(
        StructSyntax element,
        IReadOnlyDictionary<string, StructSyntax> structures,
        Func<string, int> storageSize)
    {
        if (Refusal(element, structures) is { } refusal)
        {
            throw new CompilerDiagnosticException(refusal);
        }

        var fields = new List<StructElementField>();
        if (element.ExplicitSize.HasValue)
        {
            // Union lowering already refuses an aggregate field beside a union field, so every
            // field here is scalar, at the offset the lowering gave it.
            var offsets = OffsetsOf(element.Fields, field => storageSize(field.Type))!;
            fields.AddRange(element.Fields.Select(field => new StructElementField(field.Path, field.Type, offsets[field.Name])));
        }
        else
        {
            Flatten(element, structures, storageSize, [], 0, fields);
        }

        return new StructElementLayout(Measured(BytesOf(element, field => BytesOf(field.Type, field.ArrayLength, structures, NoUnions, type => storageSize(type), RefusedArrayLength))), fields);
    }

    /// <summary>
    /// The bytes a variable of type <paramref name="type"/> takes, or an array of them when it has an
    /// <paramref name="arrayLength"/>, which <paramref name="length"/> reads: a scalar its <paramref name="storageSize"/>,
    /// an explicit layout its declared size, any other aggregate its fields' one after another, a union of
    /// <paramref name="unions"/> by <see cref="UnionBytesOf"/> over its cases, and an array its element's times its length. It measures an aggregate with an array field too, which <see cref="Of"/> refuses
    /// only as an array element. Null when <paramref name="storageSize"/> or <paramref name="length"/> has no measure
    /// for a part of it, or when an aggregate or a union holds itself by value: a reader that reports nothing, such as the type
    /// rule's scopes, takes it as unknown, and one that has refused those first, as the fold, never meets it.
    /// </summary>
    public static int? BytesOf(
        string type,
        Maybe<ExpressionSyntax> arrayLength,
        IReadOnlyDictionary<string, StructSyntax> structures,
        IReadOnlyDictionary<string, UnionSyntax> unions,
        Func<string, int?> storageSize,
        Func<ExpressionSyntax, int?> length) =>
        BytesOf(type, arrayLength, structures, unions, storageSize, length, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>The unions of a program the union lowering has erased, which a reader of its declarations by name passes.</summary>
    public static readonly IReadOnlyDictionary<string, UnionSyntax> NoUnions = new Dictionary<string, UnionSyntax>(StringComparer.Ordinal);

    // The bytes of a type while the aggregates in measuring are being measured: one met again holds itself.
    private static int? BytesOf(
        string type,
        Maybe<ExpressionSyntax> arrayLength,
        IReadOnlyDictionary<string, StructSyntax> structures,
        IReadOnlyDictionary<string, UnionSyntax> unions,
        Func<string, int?> storageSize,
        Func<ExpressionSyntax, int?> length,
        HashSet<string> measuring)
    {
        if ((arrayLength.HasValue ? length(arrayLength.Value) : 1) is not { } count)
        {
            return null;
        }

        var structure = structures.GetValueOrDefault(type);
        var union = unions.GetValueOrDefault(type);
        if (structure is null && union is null)
        {
            return count * storageSize(type);
        }

        if (!measuring.Add(type))
        {
            return null;
        }

        int? Measure(string part, Maybe<ExpressionSyntax> partLength) => BytesOf(part, partLength, structures, unions, storageSize, length, measuring);
        var bytes = structure is not null
            ? BytesOf(structure, field => Measure(field.Type, field.ArrayLength))
            : UnionBytesOf(union!.CaseTypes.Select(caseType => Measure(caseType, Maybe<ExpressionSyntax>.None)));
        measuring.Remove(type);
        return count * bytes;
    }

    /// <summary>The bytes before a fixed union's payload: its <c>u8</c> tag, which says the case it holds.</summary>
    public const int UnionTagBytes = 1;

    /// <summary>
    /// The bytes a fixed union takes, given the bytes of each of its cases: its tag, then room for its largest case, which
    /// every case shares from <see cref="UnionTagBytes"/> on. The one rule of a union's bytes, which its lowering lays
    /// out and the bind and the type rule's scopes measure with. Null when a case has no measure.
    /// </summary>
    public static int? UnionBytesOf(IEnumerable<int?> caseBytes)
    {
        var largest = 0;
        foreach (var bytes in caseBytes)
        {
            if (bytes is not { } measured)
            {
                return null;
            }

            largest = Math.Max(largest, measured);
        }

        return UnionTagBytes + largest;
    }

    // The bytes of a type a caller has checked it can measure.
    private static int Measured(int? bytes) =>
        bytes ?? throw new InternalCompilerError("A type that was checked before it was laid out has no measure.");

    /// <summary>
    /// The bytes an aggregate takes, each field measured by <paramref name="fieldBytes"/> (its whole array for an array
    /// field): an explicit layout its declared size, any other its fields' one after another (<see cref="FieldBytesOf"/>).
    /// Null when a field has no measure.
    /// </summary>
    public static int? BytesOf(StructSyntax structure, Func<StructFieldSyntax, int?> fieldBytes) =>
        structure.ExplicitSize ?? FieldBytesOf(structure.Fields, fieldBytes);

    /// <summary>
    /// The bytes of an aggregate's fields one after another, each measured by <paramref name="fieldBytes"/>; null when a
    /// field has no measure. The one rule of an aggregate's bytes, which a reader of the declarations by name and the bind,
    /// by their symbols, both measure with: the bind measures a type by it, as the struct its lowering makes of it.
    /// </summary>
    public static int? FieldBytesOf(IEnumerable<StructFieldSyntax> fields, Func<StructFieldSyntax, int?> fieldBytes)
    {
        var total = 0;
        foreach (var field in fields)
        {
            if (fieldBytes(field) is not { } bytes)
            {
                return null;
            }

            total += bytes;
        }

        return total;
    }

    /// <summary>
    /// The byte offset of each field of an aggregate, each field measured by <paramref name="fieldBytes"/>: the offset a
    /// layout gave it, or else where the fields before it without one end. Null when such a field has no measure.
    /// </summary>
    public static IReadOnlyDictionary<string, int>? OffsetsOf(IEnumerable<StructFieldSyntax> fields, Func<StructFieldSyntax, int?> fieldBytes)
    {
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        var offset = 0;
        foreach (var field in fields)
        {
            offsets[field.Name] = field.StorageOffset ?? offset;
            if (field.StorageOffset is not null)
            {
                continue;
            }

            if (fieldBytes(field) is not { } bytes)
            {
                return null;
            }

            offset += bytes;
        }

        return offsets;
    }

    // An element Of lays out holds no array field: Refusal has refused it.
    private static int? RefusedArrayLength(ExpressionSyntax length) =>
        throw new InternalCompilerError("An array element holds no array field.");

    private static void Flatten(
        StructSyntax structure,
        IReadOnlyDictionary<string, StructSyntax> structures,
        Func<string, int> storageSize,
        IReadOnlyList<string> prefix,
        int offset,
        List<StructElementField> fields)
    {
        // No recursion guard here: the language frontend (ConstantFolder) refuses a type that contains itself by value
        // before a back end lays one out.
        foreach (var field in structure.Fields)
        {
            IReadOnlyList<string> path = [.. prefix, .. field.Path];
            if (structures.TryGetValue(field.Type, out var nested))
            {
                Flatten(nested, structures, storageSize, path, offset, fields);
            }
            else
            {
                fields.Add(new StructElementField(path, field.Type, offset));
            }

            offset += Measured(BytesOf(field.Type, field.ArrayLength, structures, NoUnions, type => storageSize(type), RefusedArrayLength));
        }
    }

    /// <summary>The same field is invalid when laying out the element and when clearing it.</summary>
    public static Diagnostic ArrayFieldError(StructFieldSyntax field) =>
        Diagnostics.At(field.NameSpan, DiagnosticCodes.StructElementLayout,
            $"Field '{field.Name}' is an array, which an array element cannot hold. Store its values in a separate array.");

    /// <summary>
    /// Why <see cref="Of"/> refuses an element of type <paramref name="element"/>, naming the first field it cannot
    /// lay out, or null when it lays the element out.
    /// </summary>
    public static Diagnostic? Refusal(StructSyntax element, IReadOnlyDictionary<string, StructSyntax> structures)
    {
        if (element.ExplicitSize.HasValue)
        {
            return null;
        }

        foreach (var field in element.Fields)
        {
            if (field.ArrayLength.HasValue)
            {
                return ArrayFieldError(field);
            }

            if (structures.TryGetValue(field.Type, out var nested))
            {
                if (nested.ExplicitSize.HasValue)
                {
                    return Diagnostics.At(field.NameSpan, DiagnosticCodes.StructElementLayout,
                        $"Field '{field.Name}' holds an aggregate with a union field, which cannot be nested in an array element. Store it in a separate array.");
                }

                if (Refusal(nested, structures) is { } inner)
                {
                    return inner;
                }
            }
        }

        return null;
    }
}
