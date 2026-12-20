using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The fields a struct initializer may set, which a declaration (<c>T x = { a: 1 };</c>) and an assignment
/// (<c>x = T { a: 1 };</c>) share: each field once, by a name the struct declares, and a scalar one.
/// </summary>
internal sealed class StructInitializerRules(IReadOnlyDictionary<string, StructSyntax> structs)
{
    /// <summary>
    /// What is wrong with the fields of an initializer of the struct, each as an error whose message starts with the
    /// subject, placed at the value of the field it names. <paramref name="later"/> says when a field the initializer
    /// cannot set is assigned instead.
    /// </summary>
    public IEnumerable<Diagnostic> Errors(StructSyntax structure, StructInitializerSyntax initializer, string subject, string later)
    {
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in initializer.Fields)
        {
            var place = field.Expression.Span;
            var (owner, declared) = FieldAt(structure, field.Path);
            if (!supplied.Add(field.Name))
            {
                yield return Diagnostics.At(place, DiagnosticCodes.InvalidStructInitializer, $"{subject} supplies field '{field.Name}' more than once; give each field one value.");
            }
            else if (declared is null)
            {
                yield return Diagnostics.At(place, DiagnosticCodes.InvalidStructInitializer, $"{subject} has no field named '{field.Name}'; {InitializableFields(structure, later)}.");
            }
            else if (declared.ArrayLength.HasValue)
            {
                yield return Diagnostics.At(place, DiagnosticCodes.InvalidStructInitializer, $"{subject} sets the array field '{field.Name}', which an initializer cannot set; assign its elements {later}.");
            }
            else if (IsAggregate(owner, declared))
            {
                yield return Diagnostics.At(place, DiagnosticCodes.InvalidStructInitializer, $"{subject} gives the aggregate field '{field.Name}' a whole value, which an initializer cannot set yet; assign its fields {later}.");
            }
        }
    }

    // The field a path of names reaches, with the struct that declares it, or none. A compiler-generated initializer
    // reaches a field of a nested struct by several names, such as [motion, x], and a member of a union's layout
    // spread into an aggregate by the union field's name and its own (StructFieldSyntax.Path).
    private (StructSyntax Owner, StructFieldSyntax? Field) FieldAt(StructSyntax owner, IReadOnlyList<string> path)
    {
        if (owner.Fields.FirstOrDefault(candidate => candidate.Path.SequenceEqual(path)) is { } whole)
        {
            return (owner, whole);
        }

        var head = path.Count < 2 ? null : owner.Fields.FirstOrDefault(candidate => candidate.Path is [var name] && name == path[0]);
        return head is not null && !head.ArrayLength.HasValue && structs.TryGetValue(head.Type, out var nested)
            ? FieldAt(nested, path.Skip(1).ToList())
            : (owner, null);
    }

    // The fields as the source declares them. An initializer sets a scalar or union field by its name; an aggregate
    // or array field is assigned separately. A lowered union spreads a union field over members of its layout that
    // name it, and declares its own members, which no program names.
    private string InitializableFields(StructSyntax structure, string laterText)
    {
        var settable = new List<string>();
        var later = new List<string>();
        foreach (var field in structure.Fields)
        {
            var name = field.Union?.SpreadFrom ?? field.Name;
            if (field.Union is { SpreadFrom: null }
                || settable.Contains(name)
                || later.Contains(name))
            {
                continue;
            }

            (field.ArrayLength.HasValue || IsAggregate(structure, field) ? later : settable).Add(name);
        }

        var text = settable.Count == 0
            ? "the initializer can set none of the fields"
            : $"the initializer can set {Names(settable)}";
        return later.Count == 0 ? text : $"{text}, and {Names(later)} {(later.Count == 1 ? "is" : "are")} assigned {laterText}";
    }

    // A struct with an explicit layout holds a nested aggregate as the bytes of one value.
    private bool IsAggregate(StructSyntax structure, StructFieldSyntax field) =>
        structure.ExplicitSize is null && structs.ContainsKey(field.Type);

    private static string Names(IReadOnlyList<string> names) =>
        names.Count == 1
            ? $"'{names[0]}'"
            : $"{string.Join(", ", names.Take(names.Count - 1).Select(name => $"'{name}'"))} and '{names[^1]}'";
}
