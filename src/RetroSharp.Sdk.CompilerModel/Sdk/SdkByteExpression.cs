namespace RetroSharp.Sdk.CompilerModel;

public abstract record SdkStorageLocation
{
    public sealed record Local(string Name) : SdkStorageLocation;

    public sealed record Field(SdkStorageLocation Target, string FieldName) : SdkStorageLocation;

    public sealed record IndexedElement(string BaseName, int Index) : SdkStorageLocation;

    public sealed record RuntimeIndexedField(string BaseName, SdkByteExpression Index, string FieldName) : SdkStorageLocation;

    /// <summary>
    /// The field the <paramref name="names"/> reach from <paramref name="target"/>, one <see cref="Field"/> per name, as
    /// one member access per name reaches it.
    /// </summary>
    public static SdkStorageLocation FieldPath(SdkStorageLocation target, IEnumerable<string> names) =>
        names.Aggregate(target, (owner, name) => new Field(owner, name));

    public RuntimeIndexedField? RuntimeAccess => this switch
    {
        RuntimeIndexedField runtime => runtime,
        Field member => member.Target.RuntimeAccess,
        _ => null,
    };

    public string ToDisplayString() => this switch
    {
        Local local => local.Name,
        Field field => $"{field.Target.ToDisplayString()}.{field.FieldName}",
        IndexedElement indexed => $"{indexed.BaseName}[{indexed.Index}]",
        RuntimeIndexedField runtime => $"{runtime.BaseName}[{IndexDisplay(runtime.Index)}].{runtime.FieldName}",
        _ => GetType().Name,
    };

    private static string IndexDisplay(SdkByteExpression index) => index switch
    {
        SdkByteExpression.Constant constant => constant.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        SdkByteExpression.Variable variable => variable.Location.ToDisplayString(),
        _ => index.GetType().Name,
    };
}

public abstract record SdkByteExpression
{
    public sealed record Constant(int Value) : SdkByteExpression;

    public sealed record Variable(SdkStorageLocation Location) : SdkByteExpression;

    /// <summary>The value of a constant; none for a variable.</summary>
    public int? ConstantValue => this is Constant constant ? constant.Value : null;
}
