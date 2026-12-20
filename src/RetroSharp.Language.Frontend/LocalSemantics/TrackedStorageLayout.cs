using CSharpFunctionalExtensions;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>The authored storage shape of a <see cref="TrackedStorageLayout"/> node.</summary>
public enum TrackedStorageKind
{
    Scalar,
    Struct,
    Array,
    Union,
}

/// <summary>
/// Source-level storage layout tree recorded by the language frontend for a tracked static storage root before
/// fixed-union erasure. Reuses <see cref="FixedUnionLowerer"/>'s lowered case layouts,
/// <see cref="StructElementLayout.BytesOf"/>, and <see cref="NameBinding.EnumStorageOf"/> so no downstream layer
/// duplicates layout, enum storage width, or internal naming rules.
/// </summary>
public sealed record TrackedStorageLayout(
    TrackedStorageKind Kind,
    string TypeName,
    int Size,
    string? SymbolBase = null,
    string? MemberPath = null,
    int? ArrayLength = null,
    TrackedStorageLayout? Element = null,
    IReadOnlyList<(string Name, TrackedStorageLayout Layout)>? Fields = null,
    TrackedStorageLayout? Tag = null,
    IReadOnlyList<(int Tag, string TypeName, TrackedStorageLayout Layout)>? Cases = null,
    string? WireType = null,
    IReadOnlyList<(int Value, string Name)>? EnumMembers = null);

/// <summary>
/// Records <see cref="TrackedStorageLayout"/> trees only for the explicitly tracked static storage roots,
/// reading sizes from <see cref="StructElementLayout.BytesOf"/>, authored enum types from the pre-alias program,
/// storage scalar widths from <see cref="NameBinding.EnumStorageOf"/>, and union case physical names from
/// <see cref="FixedUnionLowerer"/>'s own layouts.
/// </summary>
internal static class TrackedStorageLayoutRecorder
{
    private static readonly IReadOnlyDictionary<string, TrackedStorageLayout> Empty =
        new Dictionary<string, TrackedStorageLayout>(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, TrackedStorageLayout> Record(
        ProgramSyntax program,
        ProgramSyntax preAlias,
        NameBinding binding,
        IReadOnlyDictionary<string, FixedUnionLowerer.UnionLayout> unionLayouts,
        IReadOnlySet<string>? trackedRoots)
    {
        if (trackedRoots is null || trackedRoots.Count == 0)
        {
            return Empty;
        }

        var structs = program.Structs.ToDictionary(structure => structure.Name, StringComparer.Ordinal);
        var preAliasStructs = preAlias.Structs.ToDictionary(structure => structure.Name, StringComparer.Ordinal);
        var unions = program.Unions.ToDictionary(union => union.Name, StringComparer.Ordinal);
        var preAliasUnions = preAlias.Unions.ToDictionary(union => union.Name, StringComparer.Ordinal);
        var preAliasTopLevel = preAlias.TopLevelDeclarations.ToDictionary(decl => decl.Name, StringComparer.Ordinal);
        var enumsByName = BuildEnumMemberTable(binding);
        var spellings = StaticMethodSpellings.Build(program);
        var recorded = new Dictionary<string, TrackedStorageLayout>(StringComparer.Ordinal);

        foreach (var declaration in program.TopLevelDeclarations)
        {
            if (!trackedRoots.Contains(declaration.Name) || recorded.ContainsKey(declaration.Name))
            {
                continue;
            }

            var authoredType = preAliasTopLevel.TryGetValue(declaration.Name, out var preDecl) ? preDecl.Type : declaration.Type;
            if (Build(declaration.Type, authoredType, declaration.ArrayLength, declaration.Name, memberPath: null, insideArray: false) is { } layout)
            {
                recorded.Add(declaration.Name, layout);
            }
        }

        return recorded;

        int? ArrayLength(ExpressionSyntax length) =>
            LanguageFrontend.ConstantValue(length, binding) is int count && count > 0 ? count : null;

        int? Measure(string type, Maybe<ExpressionSyntax> arrayLength) =>
            StructElementLayout.BytesOf(type, arrayLength, structs, unions, type => FixedUnionLowerer.StorageSize(type, binding), ArrayLength);

        (string TypeName, string WireType, IReadOnlyList<(int Value, string Name)>? EnumMembers) ScalarMetadata(string physicalType, string authoredType)
        {
            if (enumsByName.TryGetValue(authoredType, out var enumMembers) && binding.EnumStorageOf(authoredType) is { } storage)
            {
                return (spellings.TypeName(authoredType), storage, enumMembers);
            }

            if (enumsByName.TryGetValue(physicalType, out var physEnumMembers) && binding.EnumStorageOf(physicalType) is { } physStorage)
            {
                return (spellings.TypeName(physicalType), physStorage, physEnumMembers);
            }

            var wire = binding.EnumStorageOf(physicalType) ?? physicalType;
            return (spellings.TypeName(physicalType), wire, null);
        }

        TrackedStorageLayout? Build(
            string type,
            string authoredType,
            Maybe<ExpressionSyntax> arrayLength,
            string symbolBase,
            string? memberPath,
            bool insideArray)
        {
            if (Measure(type, arrayLength) is not { } bytes)
            {
                return null;
            }

            if (arrayLength.HasValue)
            {
                if (ArrayLength(arrayLength.Value) is not { } length)
                {
                    return null;
                }

                var element = Build(type, authoredType, Maybe<ExpressionSyntax>.None, symbolBase, memberPath: null, insideArray: true);
                if (element is null)
                {
                    return null;
                }

                return new TrackedStorageLayout(
                    TrackedStorageKind.Array,
                    $"{element.TypeName}[{length}]",
                    bytes,
                    ArrayLength: length,
                    Element: element);
            }

            if (unionLayouts.TryGetValue(type, out var unionLayout))
            {
                var preAliasCaseTypes = preAliasUnions.TryGetValue(type, out var preAliasUnion)
                    ? preAliasUnion.CaseTypes
                    : null;
                var tagLeaf = Leaf("u8", "u8", null, StructElementLayout.UnionTagBytes, symbolBase, memberPath, insideArray, FixedUnionLowerer.TagFieldName);
                var cases = new List<(int Tag, string TypeName, TrackedStorageLayout Layout)>(unionLayout.Cases.Count);
                for (var caseIndex = 0; caseIndex < unionLayout.Cases.Count; caseIndex++)
                {
                    var caseLayout = unionLayout.Cases[caseIndex];
                    var authoredCaseType = preAliasCaseTypes is not null && caseIndex < preAliasCaseTypes.Count
                        ? preAliasCaseTypes[caseIndex]
                        : caseLayout.Type;
                    TrackedStorageLayout? caseNode;
                    if (!structs.TryGetValue(caseLayout.Type, out var caseStruct))
                    {
                        var scalarField = caseLayout.Fields.Single();
                        var (leafTypeName, wireType, enumMembers) = ScalarMetadata(caseLayout.Type, authoredCaseType);
                        caseNode = Leaf(leafTypeName, wireType, enumMembers, caseLayout.Size, symbolBase, memberPath, insideArray, scalarField.PhysicalName);
                    }
                    else
                    {
                        var preAliasCaseStruct = preAliasStructs.GetValueOrDefault(caseLayout.Type) ?? caseStruct;
                        var physicalByPath = caseLayout.Fields.ToDictionary(
                            field => string.Join('.', field.SourcePath),
                            field => field.PhysicalName,
                            StringComparer.Ordinal);
                        caseNode = ProjectUnionCaseStruct(caseStruct, preAliasCaseStruct, caseLayout.Size, [], physicalByPath, symbolBase, memberPath, insideArray);
                    }

                    if (caseNode is null)
                    {
                        return null;
                    }

                    cases.Add((caseLayout.Tag, spellings.TypeName(authoredCaseType), caseNode));
                }

                return new TrackedStorageLayout(
                    TrackedStorageKind.Union,
                    spellings.TypeName(unionLayout.Name),
                    unionLayout.PhysicalStructure.ExplicitSize ?? bytes,
                    Tag: tagLeaf,
                    Cases: cases);
            }

            if (structs.TryGetValue(type, out var structure))
            {
                var preAliasStruct = preAliasStructs.GetValueOrDefault(type);
                var fields = new List<(string Name, TrackedStorageLayout Layout)>(structure.Fields.Count);
                for (var i = 0; i < structure.Fields.Count; i++)
                {
                    var field = structure.Fields[i];
                    var authoredFieldType = preAliasStruct is not null && i < preAliasStruct.Fields.Count
                        ? preAliasStruct.Fields[i].Type
                        : field.Type;
                    var (childBase, childMember) = ChildPath(symbolBase, memberPath, insideArray, field.Name);
                    var child = Build(field.Type, authoredFieldType, field.ArrayLength, childBase, childMember, insideArray);
                    if (child is null)
                    {
                        return null;
                    }

                    fields.Add((field.Name, child));
                }

                return new TrackedStorageLayout(
                    TrackedStorageKind.Struct,
                    spellings.TypeName(structure.Name),
                    bytes,
                    Fields: fields);
            }

            var (scalarTypeName, scalarWireType, scalarEnumMembers) = ScalarMetadata(type, authoredType);
            return new TrackedStorageLayout(
                TrackedStorageKind.Scalar,
                scalarTypeName,
                bytes,
                SymbolBase: symbolBase,
                MemberPath: memberPath,
                WireType: scalarWireType,
                EnumMembers: scalarEnumMembers);
        }

        TrackedStorageLayout? ProjectUnionCaseStruct(
            StructSyntax structure,
            StructSyntax preAliasStructure,
            int size,
            IReadOnlyList<string> sourcePathPrefix,
            IReadOnlyDictionary<string, string> physicalByPath,
            string symbolBase,
            string? memberPath,
            bool insideArray)
        {
            var fields = new List<(string Name, TrackedStorageLayout Layout)>(structure.Fields.Count);
            for (var i = 0; i < structure.Fields.Count; i++)
            {
                var field = structure.Fields[i];
                var authoredFieldType = i < preAliasStructure.Fields.Count ? preAliasStructure.Fields[i].Type : field.Type;
                IReadOnlyList<string> nextPath = [.. sourcePathPrefix, field.Name];
                TrackedStorageLayout? child;
                if (structs.TryGetValue(field.Type, out var nested))
                {
                    if (Measure(field.Type, Maybe<ExpressionSyntax>.None) is not { } nestedBytes)
                    {
                        return null;
                    }

                    var preAliasNested = preAliasStructs.GetValueOrDefault(field.Type) ?? nested;
                    child = ProjectUnionCaseStruct(nested, preAliasNested, nestedBytes, nextPath, physicalByPath, symbolBase, memberPath, insideArray);
                }
                else if (FixedUnionLowerer.StorageSize(field.Type, binding) is { } scalarSize
                    && physicalByPath.TryGetValue(string.Join('.', nextPath), out var physicalName))
                {
                    var (leafTypeName, wireType, enumMembers) = ScalarMetadata(field.Type, authoredFieldType);
                    child = Leaf(leafTypeName, wireType, enumMembers, scalarSize, symbolBase, memberPath, insideArray, physicalName);
                }
                else
                {
                    return null;
                }

                if (child is null)
                {
                    return null;
                }

                fields.Add((field.Name, child));
            }

            return new TrackedStorageLayout(
                TrackedStorageKind.Struct,
                spellings.TypeName(structure.Name),
                size,
                Fields: fields);
        }

        static (string Base, string? Member) ChildPath(string symbolBase, string? memberPath, bool insideArray, string member) =>
            insideArray
                ? (symbolBase, memberPath is null ? member : $"{memberPath}.{member}")
                : ($"{symbolBase}.{member}", null);

        static TrackedStorageLayout Leaf(
            string typeName,
            string wireType,
            IReadOnlyList<(int Value, string Name)>? enumMembers,
            int size,
            string symbolBase,
            string? memberPath,
            bool insideArray,
            string member)
        {
            var (leafBase, leafMember) = ChildPath(symbolBase, memberPath, insideArray, member);
            return new TrackedStorageLayout(
                TrackedStorageKind.Scalar,
                typeName,
                size,
                SymbolBase: leafBase,
                MemberPath: leafMember,
                WireType: wireType,
                EnumMembers: enumMembers);
        }
    }

    private static Dictionary<string, IReadOnlyList<(int Value, string Name)>> BuildEnumMemberTable(
        NameBinding binding)
    {
        var table = new Dictionary<string, IReadOnlyList<(int Value, string Name)>>(StringComparer.Ordinal);
        foreach (var enumeration in binding.Program.Enums)
        {
            var sorted = new SortedDictionary<int, string>();
            foreach (var member in enumeration.Members)
            {
                if (binding.ValueOf(member) is int value)
                {
                    sorted[value] = member.Name;
                }
            }

            table[enumeration.Name] = sorted.Select(entry => (entry.Key, entry.Value)).ToArray();
        }

        return table;
    }
}
