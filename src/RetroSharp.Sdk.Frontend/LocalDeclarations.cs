namespace RetroSharp.Sdk;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>The stride and field offsets of an array of structs, which indexing it at run time reads.</summary>
public sealed record StructArrayLayout(int Stride, IReadOnlyDictionary<string, int> FieldOffsets);

/// <summary>The backend's storage layout, variable table and zero initialization.</summary>
public interface ILocalDeclarationPort
{
    string TargetName { get; }

    IReadOnlyDictionary<string, StructSyntax> Structs { get; }

    ProgramFunctions Functions { get; }

    CompilerStorageRecorder StorageRecorder { get; }

    IReadOnlyDictionary<string, EnumSyntax> Enums { get; }

    /// <summary>Declares a variable for what <paramref name="origin"/> says using <paramref name="placement"/> and returns its address.</summary>
    int DeclareVariable(string name, string type, StorageOrigin origin, StoragePlacement placement);

    /// <summary>
    /// Binds a field or element of a reserved contiguous block to the address its offset gives, and returns the
    /// address it takes, which a backend that planned its storage beforehand may have placed already.
    /// </summary>
    int BindExplicitVariable(string name, string type, int expectedAddress, StorageOrigin origin);

    /// <summary>Reserves contiguous storage for a whole array or explicit layout using <paramref name="placement"/> and returns its first address.</summary>
    int ReserveStorage(int size, UserStorageRequest request, StoragePlacement placement);

    int VariableAddress(string name);

    /// <summary>The address and type of the variable a scoped name declares; false when none does.</summary>
    bool TryGetVariable(string scopedName, out int address, out string type);

    void EmitZeroToStorage(int address, string type);

    /// <summary>Zeroes each address, given distinct and in ascending order.</summary>
    void EmitZeroBytes(IReadOnlyList<int> addresses);

}

/// <summary>Evaluates source initializers on targets using statement emission.</summary>
public interface ILocalInitializerPort : ILocalDeclarationPort
{
    void EmitExpressionToStorage(ExpressionSyntax expression, int address, string type);

    /// <summary>Whether an element index capture may read <paramref name="index"/> where it lives instead of a copy.</summary>
    bool ReadsIndexInPlace(ExpressionSyntax index);

    /// <summary>Pushes the byte value of a <see cref="TransientCaptures"/> capture on the CPU stack.</summary>
    void EmitTransientPush(ExpressionSyntax value);

    /// <summary>Pops one <see cref="TransientCaptures"/> capture off the CPU stack.</summary>
    void EmitTransientPop();

    /// <summary>Evaluates the byte value of <paramref name="value"/> to A.</summary>
    void EmitExpressionToA(ExpressionSyntax value);

    /// <summary>Keeps the value A holds in a register that <see cref="EmitTransientPop"/> leaves alone.</summary>
    void EmitSaveA();

    /// <summary>Restores A from the register <see cref="EmitSaveA"/> keeps it in.</summary>
    void EmitRestoreA();
}

/// <summary>
/// The one rule that declares a local of every backend: a scalar, an array, a struct or an array of
/// structs, nested to any depth and with an explicit layout or not. It names each field and element,
/// takes its storage, zeroes it and runs its initializer, through the backend's
/// <see cref="ILocalDeclarationPort"/>, under the names its <see cref="LocalScopes"/> give it. It
/// keeps where each field and element lives, for the SDK operations that name them.
/// </summary>
public sealed class LocalDeclarations(ILocalDeclarationPort port, LocalScopes scopes)
{
    private readonly Dictionary<string, StructArrayLayout> structArrays = [];
    private readonly Dictionary<SdkStorageLocation, (int Address, string Type)> sdkStorage = [];

    public IReadOnlyDictionary<string, StructArrayLayout> StructArrays => structArrays;

    internal ProgramFunctions Functions => port.Functions;

    internal IReadOnlyDictionary<string, StructSyntax> Structs => port.Structs;

    /// <summary>
    /// The address and type of the storage each element of an array takes, or each field of one, by the array's
    /// scoped name; none for a name that declares no array. Read from what the declarations recorded, never from names.
    /// </summary>
    public IEnumerable<(int Address, string Type)> ArrayElementStorage(string scopedArrayName) =>
        sdkStorage.Where(storage => ElementOf(storage.Key)?.BaseName == scopedArrayName).Select(storage => storage.Value);

    // The element a recorded location is, or holds as a field at any depth.
    private static SdkStorageLocation.IndexedElement? ElementOf(SdkStorageLocation location) => location switch
    {
        SdkStorageLocation.IndexedElement element => element,
        SdkStorageLocation.Field field => ElementOf(field.Target),
        _ => null,
    };

    public static string IndexedElementName(string baseIdentifier, int index) => $"{baseIdentifier}[{index}]";

    /// <summary>Refuses an explicit cast to a type no byte-backed local has, which the backends do not evaluate.</summary>
    public void RequireByteBackedCast(CastSyntax cast)
    {
        if (!LocalStorageTypes.IsByteBackedLocalType(cast.Type, port.Enums))
        {
            throw Diagnostics.Error(cast.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target only supports explicit casts to byte-backed local types; '{cast.Type}' is not supported yet.");
        }
    }

    public static string IndexedMemberName(string baseIdentifier, int index, string fieldName) =>
        $"{IndexedElementName(baseIdentifier, index)}.{fieldName}";

    /// <summary>
    /// The name the declarations give the storage a value names, read from its nodes: a local (<c>slot</c>), a field
    /// path (<c>pool.slots</c>) or a field of an element at a constant index (<c>pools[1].x</c>). An element's or a
    /// member's base, which is a name path, is named here and nowhere else.
    /// </summary>
    public static string StorageName(ExpressionSyntax value, string? targetName = null) => value switch
    {
        IdentifierSyntax identifier => identifier.Identifier,
        MemberAccessSyntax member => $"{StorageName(member.Target, targetName)}.{member.Member}",
        IndexExpressionSyntax element => ElementName(element.Base, element.Index),
        _ => throw Diagnostics.Error(
            value.Span,
            DiagnosticCodes.SdkArgumentForm,
            $"{(targetName is null ? string.Empty : $"{targetName} ")}member access currently requires an identifier or constant indexed base."),
    };

    /// <summary>The name of the element at a constant <paramref name="index"/> of the array <paramref name="base"/> names.</summary>
    public static string ElementName(ExpressionSyntax @base, ExpressionSyntax index) =>
        IndexedElementName(StorageName(@base), SdkCallReader.ConstRange(index, 0, 255, $"{NamePath.Text(@base)} array index"));

    /// <summary>The address and type of the storage an SDK operation names, in the scope open now.</summary>
    public (int Address, string Type) ResolveSdkStorage(SdkStorageLocation location)
    {
        // A local resolves through the scopes and the backend's variable table, which holds its parameter aliases.
        if (location is SdkStorageLocation.Local local)
        {
            return (port.VariableAddress(local.Name), scopes.VariableStorageType(local.Name));
        }

        if (sdkStorage.TryGetValue(ScopedSdkStorageLocation(location), out var storage))
        {
            return storage;
        }

        throw LocalScopes.NoStorage(location.ToDisplayString());
    }

    /// <summary>
    /// Where the bytes of the storage a value names lie, as runs of adjacent addresses in the order its type declares
    /// them: a variable, a field or an element at a constant index, of <paramref name="type"/>, a scalar or an aggregate
    /// of them to any depth. The compiler places each scalar, so an aggregate need not be one run. A byte two fields
    /// share, as the cases of a union do, comes once, with the first of them.
    /// </summary>
    public IReadOnlyList<(int Address, int Length)> StorageRuns(ExpressionSyntax storage, string type)
    {
        if (!IsPlacedWhenCompiled(storage))
        {
            throw Diagnostics.Error(
                storage.Span,
                DiagnosticCodes.ExternIntrinsicCall,
                "This storage is chosen while the program runs, by an index that is no constant, and the target copies storage whose place it knows when the program is compiled. Copy the element to a local and pass that local, or use a constant index.");
        }

        var bytes = new List<int>();
        AddStorageBytes(StorageName(storage, port.TargetName), type, bytes, []);
        var runs = new List<(int Address, int Length)>();
        foreach (var address in bytes)
        {
            if (runs.Count != 0 && runs[^1].Address + runs[^1].Length == address)
            {
                runs[^1] = (runs[^1].Address, runs[^1].Length + 1);
            }
            else
            {
                runs.Add((address, 1));
            }
        }

        return runs;
    }

    // A variable, a field of one, or an element of one at a constant index, to any depth.
    private static bool IsPlacedWhenCompiled(ExpressionSyntax storage) => storage switch
    {
        IdentifierSyntax => true,
        MemberAccessSyntax member => IsPlacedWhenCompiled(member.Target),
        IndexExpressionSyntax element => IsPlacedWhenCompiled(element.Base) && SdkCallReader.IntegerValue(element.Index) is not null,
        _ => false,
    };

    private void AddStorageBytes(string name, string type, List<int> bytes, HashSet<int> seen)
    {
        if (!port.Structs.TryGetValue(type, out var structure))
        {
            var address = port.VariableAddress(name);
            for (var offset = 0; offset < LocalStorageTypes.StorageSize(type); offset++)
            {
                if (seen.Add(address + offset))
                {
                    bytes.Add(address + offset);
                }
            }

            return;
        }

        foreach (var field in structure.Fields)
        {
            var fieldName = $"{name}.{string.Join('.', field.Path)}";
            if (!field.ArrayLength.HasValue)
            {
                AddStorageBytes(fieldName, field.Type, bytes, seen);
                continue;
            }

            for (var index = 0; index < ArrayLength(field.ArrayLength.Value, fieldName); index++)
            {
                AddStorageBytes(IndexedElementName(fieldName, index), field.Type, bytes, seen);
            }
        }
    }

    private SdkStorageLocation ScopedSdkStorageLocation(SdkStorageLocation location) => location switch
    {
        SdkStorageLocation.Local local => new SdkStorageLocation.Local(scopes.ScopedVariableName(local.Name)),
        SdkStorageLocation.IndexedElement indexed => indexed with { BaseName = scopes.ScopedVariableName(indexed.BaseName) },
        SdkStorageLocation.Field field => field with { Target = ScopedSdkStorageLocation(field.Target) },
        // A runtime operand uses the first element's binding plus the target's existing stride emission.
        SdkStorageLocation.RuntimeIndexedField runtime => new SdkStorageLocation.Field(
            new SdkStorageLocation.IndexedElement(scopes.ScopedVariableName(runtime.BaseName), 0), runtime.FieldName),
        _ => throw new InternalCompilerError($"Unsupported SDK storage location '{location.GetType().Name}'."),
    };

    /// <summary>
    /// Declares the index capture of a method call on a runtime-indexed element (#1272). Inside a
    /// scope, a capture of an index that the rest of <paramref name="scope"/> cannot write, that no
    /// helper body can name and that the backend reads in place takes that index's name instead of
    /// storage of its own.
    /// </summary>
    public void EmitElementIndexCapture(ILocalInitializerPort emitter, DeclarationSyntax capture, IReadOnlyList<StatementSyntax> scope)
    {
        if (scopes.IsInsideScope
            && LanguageFrontend.InPlaceElementIndex(capture, scope, port.Functions) is { } path
            && emitter.ReadsIndexInPlace(capture.Initialization.Value))
        {
            scopes.MapScopedVariableName(capture.Name, scopes.ScopedVariableName(path));
            return;
        }

        Emit(emitter, capture);
    }

    public void Emit(ILocalInitializerPort emitter, DeclarationSyntax declaration)
    {
        if (!declaration.ArrayLength.HasValue && LocalStorageTypes.IsByteBackedLocalType(declaration.Type, port.Enums))
        {
            InitializeScalar(emitter, declaration, ReserveScalar(declaration));
            return;
        }

        ReserveAggregate(declaration, emitter);
    }

    // Typed functions carry their initializer stores as instructions of their own.
    internal void ReserveAggregate(DeclarationSyntax declaration, ILocalInitializerPort? emitter = null)
    {
        if (declaration.CompilerStorage?.Variable is { } authored)
        {
            scopes.NameAuthored(declaration.Name, authored.Name);
        }

        var origin = Origin(declaration);
        var isLibraryState = declaration.Span.Document is { IsLibrary: true };
        if (declaration.ArrayLength.HasValue)
        {
            EmitArrayDeclaration(emitter, declaration, origin, isLibraryState);
            return;
        }

        if (port.Structs.TryGetValue(declaration.Type, out var structSyntax))
        {
            EmitStructDeclaration(declaration, structSyntax, origin, isLibraryState);
            return;
        }

        throw UnstorableType("local", declaration);
    }

    // The one placement rule shared by every target (#1434): scoped locals and compiler/inlined temporaries stay
    // in the first region (taking its fast range first where the target has one, #4505); whole-program arrays, pools and library state prefer the second region (falling back to
    // the first); whole-program game scalars prefer the first region (falling back to the second).
    private StoragePlacement PlacementOf(StorageOrigin origin, bool isArray, bool isLibraryState)
    {
        if (!scopes.IsProgramLifetime || origin is StorageOrigin.InlinedLocal or StorageOrigin.CompilerTemporaryOrigin)
        {
            return StoragePlacement.Temporary;
        }

        if (isArray
            || isLibraryState
            || origin is StorageOrigin.Pool or StorageOrigin.PoolSlots or StorageOrigin.PoolSlot or StorageOrigin.PoolField or StorageOrigin.State)
        {
            return StoragePlacement.Extended;
        }

        return StoragePlacement.Scalar;
    }

    // What the storage a declaration takes is for, as the declaration says, for the storage report (#3474): a local of
    // a function a call expanded in place, named by its function as its author spells it unless the SDK wrote it; one
    // the compiler declared for a construct while it runs; or one of the program's own, a static field included.
    private StorageOrigin Origin(DeclarationSyntax declaration) => declaration switch
    {
        { ExpandedFrom: { } function } => new StorageOrigin.InlinedLocal(
            function.Span.IsAuthored ? port.StorageRecorder.Spell(function.Name) : null),
        { CompilerStorage.WholeProgram: false } => StorageOrigin.CompilerTemporary,
        _ => StorageOrigin.Variable,
    };

    // A built-in type no target stores, such as void or ptr<T>: the declaration comes first and as written, type and
    // name, so the message lands on it and not on the type's first mention elsewhere. A local that holds a variable of
    // the author's, as a static field, is named as that variable. Any other type the program declares, since the bind
    // reports a type that names nothing in scope (#2882).
    internal Exception UnstorableType(string kind, DeclarationSyntax declaration)
    {
        if (!LanguageFrontend.IsBuiltInType(declaration.Type))
        {
            return new InternalCompilerError($"The {kind} '{declaration.Name}' reaches the {port.TargetName} target with the type '{declaration.Type}', which is neither built in nor declared; the bind reports a type that names nothing in scope.");
        }

        var authored = declaration.CompilerStorage?.Variable;
        return Diagnostics.Error(declaration.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target cannot store {authored?.Kind ?? kind} '{declaration.Type} {authored?.Name ?? declaration.Name}': '{declaration.Type}' " +
            "is not u8, i8, u16, i16, bool or a struct, class, union or enum the program declares; use one of those, such as u8 or i16.");
    }

    private void EmitArrayDeclaration(ILocalInitializerPort? emitter, DeclarationSyntax declaration, StorageOrigin origin, bool isLibraryState)
    {
        if (port.Structs.TryGetValue(declaration.Type, out var structSyntax))
        {
            EmitStructArrayDeclaration(emitter, declaration, structSyntax, origin, isLibraryState);
            return;
        }

        if (!LocalStorageTypes.IsByteBackedLocalType(declaration.Type, port.Enums))
        {
            throw UnstorableType("array", declaration);
        }

        var declarationName = DeclareAggregateName(declaration);
        var length = ArrayLength(declaration.ArrayLength.Value, declaration.Name);
        var elementAddresses = EmitScalarArrayElements(declaration.Name, declarationName, declaration.Type, length, origin, isLibraryState);
        RecordAggregateStorage(declaration, declarationName);
        if (emitter is not null && declaration.Initialization.HasValue)
        {
            EmitArrayInitializer(emitter, declaration, declaration.Initialization.Value, elementAddresses);
        }
    }

    private void EmitStructArrayDeclaration(ILocalInitializerPort? emitter, DeclarationSyntax declaration, StructSyntax structSyntax, StorageOrigin origin, bool isLibraryState)
    {
        var declarationName = DeclareAggregateName(declaration);
        var length = ArrayLength(declaration.ArrayLength.Value, declaration.Name);
        var fieldNames = EmitStructArrayElements(declaration.Name, declarationName, structSyntax, length, origin, isLibraryState);
        RecordAggregateStorage(declaration, declarationName);
        if (emitter is not null && declaration.Initialization.HasValue)
        {
            EmitStructArrayInitializer(emitter, declaration, declaration.Initialization.Value, fieldNames);
        }
    }

    // An array of scalars, a local or a field, by its source and scoped names: reserves the whole contiguous
    // span once in one region so elements stay contiguous even when free-list holes exist (#1485), then binds
    // and zeroes each element.
    private List<int> EmitScalarArrayElements(string sourceName, string scopedName, string type, int length, StorageOrigin origin, bool isLibraryState)
    {
        scopes.MapScopedVariableName(sourceName, scopedName);
        var placement = PlacementOf(origin, isArray: true, isLibraryState);
        var elementSize = LocalStorageTypes.StorageSize(type);
        var baseAddress = port.ReserveStorage(length * elementSize, UserStorageRequest.Array(scopedName, length, elementSize, origin), placement);
        var addresses = new List<int>(length);
        for (var index = 0; index < length; index++)
        {
            scopes.MapScopedVariableName(IndexedElementName(sourceName, index), IndexedElementName(scopedName, index));
            var address = port.BindExplicitVariable(IndexedElementName(scopedName, index), type, baseAddress + (index * elementSize), origin.OfElement(index));
            RecordSdkStorage(new SdkStorageLocation.IndexedElement(scopedName, index), address, type);
            addresses.Add(address);
            port.EmitZeroToStorage(address, type);
        }

        return addresses;
    }

    // An array of structs, a local or a field, by its source and scoped names: reserves the whole contiguous
    // span once in one region so every element sits at base + index * stride, then binds and zeroes each field.
    private IReadOnlyList<string> EmitStructArrayElements(
        string sourceName,
        string scopedName,
        StructSyntax elementStruct,
        int length,
        StorageOrigin origin,
        bool isLibraryState)
    {
        var layout = ElementLayout(elementStruct);
        // The language frontend has checked that the array fits the one-byte offset an element is reached through.
        var stride = layout.Stride;
        var placement = PlacementOf(origin, isArray: true, isLibraryState);
        structArrays.Add(scopedName, new StructArrayLayout(stride, layout.Offsets));
        scopes.MapScopedVariableName(sourceName, scopedName);
        var baseAddress = port.ReserveStorage(length * stride, UserStorageRequest.Array(scopedName, length, stride, origin), placement);
        if (elementStruct.ExplicitSize.HasValue)
        {
            var physicalBytes = new HashSet<int>();
            for (var index = 0; index < length; index++)
            {
                foreach (var field in elementStruct.Fields)
                {
                    var address = BindExplicitField(
                        IndexedMemberName(sourceName, index, field.Name),
                        IndexedMemberName(scopedName, index, field.Name),
                        field,
                        baseAddress + index * stride + layout.Offsets[field.Name],
                        physicalBytes,
                        origin.OfElement(index).OfField(field.Name, field.ArrayLength.HasValue));
                    RecordSdkStorage(
                        SdkStorageLocation.FieldPath(new SdkStorageLocation.IndexedElement(scopedName, index), field.Path),
                        address,
                        field.Type);
                }
            }

            EmitZeroBytes(physicalBytes);
            return elementStruct.Fields.Select(field => field.Name).ToList();
        }

        for (var index = 0; index < length; index++)
        {
            foreach (var field in layout.Fields)
            {
                var memberScopedName = IndexedMemberName(scopedName, index, field.Path);
                scopes.MapScopedVariableName(IndexedMemberName(sourceName, index, field.Path), memberScopedName);
                var address = port.BindExplicitVariable(
                    memberScopedName,
                    field.Type,
                    baseAddress + index * stride + field.Offset,
                    origin.OfElement(index).OfField(field.Path, isArray: false));
                RecordSdkStorage(
                    SdkStorageLocation.FieldPath(new SdkStorageLocation.IndexedElement(scopedName, index), field.Names),
                    address,
                    field.Type);
                port.EmitZeroToStorage(address, field.Type);
            }
        }

        return layout.Fields.Select(field => field.Path).ToList();
    }

    private void EmitStructArrayInitializer(
        ILocalInitializerPort emitter,
        DeclarationSyntax declaration,
        ExpressionSyntax initialization,
        IReadOnlyList<string> fieldNames)
    {
        if (initialization is not ArrayInitializerSyntax arrayInitializer)
        {
            throw new InternalCompilerError($"The struct array '{declaration.Name}' is initialized with one value, which the bind rules out (ValuePositions).");
        }

        // The language frontend has checked the initializer's length and fields.
        for (var index = 0; index < arrayInitializer.Elements.Count; index++)
        {
            if (arrayInitializer.Elements[index] is not StructInitializerSyntax structInitializer)
            {
                throw Diagnostics.Error(arrayInitializer.Elements[index].Span, DiagnosticCodes.InvalidLocalInitializer, $"Element {index} of the struct array '{scopes.Spell(declaration.Name)}' must be a struct initializer; write '{declaration.Type} {{ ... }}'.");
            }

            var initializedFields = structInitializer.Fields.ToDictionary(field => field.Name, field => field.Expression, StringComparer.Ordinal);
            foreach (var fieldName in fieldNames)
            {
                if (!initializedFields.TryGetValue(fieldName, out var expression))
                {
                    continue;
                }

                var storageName = IndexedMemberName(declaration.Name, index, fieldName);
                emitter.EmitExpressionToStorage(expression, port.VariableAddress(storageName), scopes.VariableStorageType(storageName));
            }
        }
    }

    private void EmitArrayInitializer(ILocalInitializerPort emitter, DeclarationSyntax declaration, ExpressionSyntax initialization, IReadOnlyList<int> elementAddresses)
    {
        if (initialization is not ArrayInitializerSyntax arrayInitializer)
        {
            throw new InternalCompilerError($"The array '{declaration.Name}' is initialized with one value, which the bind rules out (ValuePositions).");
        }

        // The language frontend has checked the initializer's length.
        for (var index = 0; index < arrayInitializer.Elements.Count; index++)
        {
            emitter.EmitExpressionToStorage(arrayInitializer.Elements[index], elementAddresses[index], declaration.Type);
        }
    }

    internal int ReserveScalar(DeclarationSyntax declaration)
    {
        if (declaration.CompilerStorage?.Variable is { } authored)
        {
            scopes.NameAuthored(declaration.Name, authored.Name);
        }
        return ReserveScalar(declaration, Origin(declaration), declaration.Span.Document is { IsLibrary: true });
    }

    private int ReserveScalar(DeclarationSyntax declaration, StorageOrigin origin, bool isLibraryState)
    {
        var scopedName = scopes.DeclareScopedVariableName(declaration.Name);
        var address = port.DeclareVariable(scopedName, declaration.Type, origin, PlacementOf(origin, isArray: false, isLibraryState));
        if (declaration.CompilerStorage is { } compilerStorage)
        {
            RecordCompilerStorage(compilerStorage, LocalStorageTypes.StorageSize(declaration.Type), address);
        }

        scopes.TrackImmutable(declaration);
        return address;
    }

    private void InitializeScalar(ILocalInitializerPort emitter, DeclarationSyntax declaration, int address)
    {
        if (declaration.Initialization.HasValue)
        {
            emitter.EmitExpressionToStorage(declaration.Initialization.Value, address, declaration.Type);
            return;
        }

        // A local every read of which follows its assignment needs no value of its own.
        if (declaration.CompilerStorage is { AssignedBeforeRead: true })
        {
            return;
        }

        port.EmitZeroToStorage(address, declaration.Type);
    }

    private void EmitStructDeclaration(DeclarationSyntax declaration, StructSyntax structSyntax, StorageOrigin origin, bool isLibraryState)
    {
        // The language frontend has split a struct initializer off into the stores after the declaration.
        if (declaration.Initialization.HasValue)
        {
            throw Diagnostics.Error(declaration.Initialization.Value.Span, DiagnosticCodes.InvalidLocalInitializer, $"The local struct '{scopes.Spell(declaration.Name)}' takes a struct initializer, not a value; to copy another struct, declare '{scopes.Spell(declaration.Name)}' and assign it afterwards.");
        }

        var declarationName = DeclareAggregateName(declaration);
        var structOrigin = origin.OfAggregate(declarationName, GroupOf(structSyntax));

        if (structSyntax.ExplicitSize.HasValue)
        {
            EmitExplicitStructFields(declaration.Name, declarationName, structSyntax, [], structOrigin, isLibraryState);
        }
        else
        {
            EmitStructFields(declaration.Name, declarationName, structSyntax, [], structOrigin, isLibraryState);
        }

        RecordAggregateStorage(declaration, declarationName);
    }

    // A struct or an array the compiler declared, such as a value converted to a union for a call or a static field,
    // is one slot: the bytes its type lays out, measured as an array element's stride is (StructElementLayout), from
    // the first of them. One of an empty struct takes no byte, so it has no slot to list.
    private void RecordAggregateStorage(DeclarationSyntax declaration, string declarationName)
    {
        if (declaration.CompilerStorage is { } origin
            && FirstByte(declarationName, declaration.Type, declaration.ArrayLength) is { } address)
        {
            var bytes = StructElementLayout.BytesOf(
                declaration.Type,
                declaration.ArrayLength,
                port.Structs,
                StructElementLayout.NoUnions,
                type => LocalStorageTypes.StorageSize(type),
                length => ArrayLength(length, declaration.Name))
                ?? throw new InternalCompilerError($"Compiler storage '{declaration.Name}' has a type the frontend did not lay out.");
            RecordCompilerStorage(origin, bytes, address);
        }
    }

    // The address of a variable's first byte, by its scoped name: its first element's, or its first field that takes a
    // byte less that field's offset, down to a scalar. Null for a variable that takes no byte.
    private int? FirstByte(string scopedName, string type, Maybe<ExpressionSyntax> arrayLength)
    {
        if (arrayLength.HasValue)
        {
            return FirstByte(IndexedElementName(scopedName, 0), type, Maybe<ExpressionSyntax>.None);
        }

        if (port.Structs.TryGetValue(type, out var structSyntax))
        {
            return structSyntax.Fields
                .Select(field => FirstByte($"{scopedName}.{field.Name}", field.Type, field.ArrayLength) - (field.StorageOffset ?? 0))
                .FirstOrDefault(address => address.HasValue);
        }

        return port.TryGetVariable(scopedName, out var address, out _)
            ? address
            : throw new InternalCompilerError($"Variable '{scopedName}' has no storage.");
    }

    private void RecordCompilerStorage(CompilerStorageOrigin origin, int bytes, int address) =>
        port.StorageRecorder.Record(bytes, address, origin.Construct, origin.Reason, origin.Span, origin.ExpandedHelper);

    // The fields of a struct whose storage is for what origin says.
    private void EmitStructFields(
        string rootSourceName,
        string rootScopedName,
        StructSyntax structSyntax,
        IReadOnlyList<string> prefix,
        StorageOrigin origin,
        bool isLibraryState)
    {
        foreach (var field in structSyntax.Fields)
        {
            IReadOnlyList<string> names = [.. prefix, .. field.Path];
            var fieldPath = string.Join('.', names);
            var sourceName = $"{rootSourceName}.{fieldPath}";
            var scopedName = $"{rootScopedName}.{fieldPath}";
            var fieldOrigin = origin.OfField(field.Name, field.ArrayLength.HasValue);

            if (field.ArrayLength.HasValue)
            {
                var length = ArrayLength(field.ArrayLength.Value, sourceName);
                if (port.Structs.TryGetValue(field.Type, out var elementStruct))
                {
                    EmitStructArrayElements(sourceName, scopedName, elementStruct, length, fieldOrigin, isLibraryState);
                }
                else
                {
                    if (!LocalStorageTypes.IsByteBackedLocalType(field.Type, port.Enums))
                    {
                        throw Diagnostics.Error(field.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target only supports scalar fixed-size arrays; '{field.Type}' is not supported yet.");
                    }

                    EmitScalarArrayElements(sourceName, scopedName, field.Type, length, fieldOrigin, isLibraryState);
                }
            }
            else if (port.Structs.TryGetValue(field.Type, out var nested))
            {
                var nestedOrigin = fieldOrigin.OfAggregate(scopedName, GroupOf(nested));
                if (nested.ExplicitSize.HasValue)
                {
                    EmitExplicitStructFields(rootSourceName, rootScopedName, nested, names, nestedOrigin, isLibraryState);
                }
                else
                {
                    EmitStructFields(rootSourceName, rootScopedName, nested, names, nestedOrigin, isLibraryState);
                }
            }
            else
            {
                if (!LocalStorageTypes.IsByteBackedLocalType(field.Type, port.Enums))
                {
                    throw Diagnostics.Error(field.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target does not support struct field type '{field.Type}' yet.");
                }

                scopes.MapScopedVariableName(sourceName, scopedName);
                var address = port.DeclareVariable(scopedName, field.Type, fieldOrigin, PlacementOf(fieldOrigin, isArray: false, isLibraryState));
                RecordSdkStorage(
                    SdkStorageLocation.FieldPath(new SdkStorageLocation.Local(rootScopedName), names),
                    address,
                    field.Type);
                port.EmitZeroToStorage(address, field.Type);
            }
        }
    }

    // A struct with an explicit layout (such as a fixed union), a local or a field of one at the names
    // prefix gives (none for the local): one reservation the size of the struct, which its fields share at
    // their declared offsets and which starts at zero, each byte once.
    private void EmitExplicitStructFields(
        string rootSourceName,
        string rootScopedName,
        StructSyntax structSyntax,
        IReadOnlyList<string> prefix,
        StorageOrigin origin,
        bool isLibraryState)
    {
        var layout = ElementLayout(structSyntax);
        var structScopedName = string.Join('.', prefix.Prepend(rootScopedName));
        var baseAddress = port.ReserveStorage(
            layout.Stride,
            UserStorageRequest.Variable(structScopedName, layout.Stride, origin),
            PlacementOf(origin, isArray: false, isLibraryState));
        var physicalBytes = new HashSet<int>();
        foreach (var field in structSyntax.Fields)
        {
            IReadOnlyList<string> names = [.. prefix, .. field.Path];
            var fieldPath = string.Join('.', names);
            var address = BindExplicitField(
                $"{rootSourceName}.{fieldPath}",
                $"{rootScopedName}.{fieldPath}",
                field,
                baseAddress + layout.Offsets[field.Name],
                physicalBytes,
                origin.OfField(field.Name, field.ArrayLength.HasValue));
            RecordSdkStorage(
                SdkStorageLocation.FieldPath(new SdkStorageLocation.Local(rootScopedName), names),
                address,
                field.Type);
        }

        EmitZeroBytes(physicalBytes);
    }

    // An array, a struct or an array of structs takes its name once in its scope, as any variable does.
    private string DeclareAggregateName(DeclarationSyntax declaration)
    {
        var declarationName = scopes.DeclareScopedVariableName(declaration.Name);
        if (!scopes.MarkDeclared(declarationName))
        {
            throw new InternalCompilerError($"The variable '{declaration.Name}' is declared twice in one scope, which the bind rules out (#3083).");
        }

        scopes.TrackImmutable(declaration);
        return declarationName;
    }

    // The array is named as its author spells it, a local named apart (DeclarationKind.Local) included.
    internal int ArrayLength(ExpressionSyntax length, string name) =>
        SdkCallReader.ConstRange(length, 1, 255, $"{scopes.Spell(name)} array length");

    // One layout for every back end (StructElementLayout): an aggregate field of the element is flattened
    // into its scalar fields, by dotted path, at the offsets they follow on from.
    internal StructElementLayout ElementLayout(StructSyntax structSyntax)
    {
        var layout = StructElementLayout.Of(structSyntax, port.Structs, LocalStorageTypes.StorageSize);
        foreach (var field in layout.Fields)
        {
            if (!LocalStorageTypes.IsByteBackedLocalType(field.Type, port.Enums))
            {
                throw Diagnostics.Error(structSyntax.Span, DiagnosticCodes.TargetConstructUnsupported, $"{port.TargetName} target struct array field type '{field.Type}' is not scalar.");
            }
        }

        return layout;
    }

    // The group of the storage report an aggregate of the struct is in, as its library declares it, so the report reads no
    // name of the SDK; null for one in neither.
    private UserStorageGroup? GroupOf(StructSyntax structSyntax) => scopes.StorageGroupOf(structSyntax.Name);

    private int BindExplicitField(
        string sourceName,
        string scopedName,
        StructFieldSyntax field,
        int expectedAddress,
        ISet<int> physicalBytes,
        StorageOrigin origin)
    {
        scopes.MapScopedVariableName(sourceName, scopedName);
        var address = port.BindExplicitVariable(scopedName, field.Type, expectedAddress, origin);
        for (var byteIndex = 0; byteIndex < LocalStorageTypes.StorageSize(field.Type); byteIndex++)
        {
            physicalBytes.Add(address + byteIndex);
        }

        return address;
    }

    private void RecordSdkStorage(SdkStorageLocation location, int address, string type) =>
        sdkStorage.Add(location, (address, type));

    private void EmitZeroBytes(IEnumerable<int> addresses)
    {
        var distinct = addresses.Distinct().Order().ToList();
        if (distinct.Count > 0)
        {
            port.EmitZeroBytes(distinct);
        }
    }
}
