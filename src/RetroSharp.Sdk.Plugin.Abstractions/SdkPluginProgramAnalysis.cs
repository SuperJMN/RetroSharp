namespace RetroSharp.Sdk.Plugin;

using System.Collections.ObjectModel;
using System.Text.Json;

/// <summary>A contiguous RAM region of the target's 16-bit CPU address space.</summary>
public sealed record SdkPluginMemoryRegion
{
    public SdkPluginMemoryRegion(string name, ushort busStart, int size)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Region name cannot be empty.", nameof(name));
        }

        if (size <= 0 || busStart + size > 0x10000)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Region size must be positive and fit in the 16-bit CPU address space.");
        }

        Name = name;
        BusStart = busStart;
        Size = size;
    }

    /// <summary>The target's name for this RAM region (for example <c>WRAM</c> or <c>RAM</c>).</summary>
    public string Name { get; }

    /// <summary>The 16-bit CPU bus address where this RAM region begins.</summary>
    public ushort BusStart { get; }

    /// <summary>The size of this RAM region in bytes.</summary>
    public int Size { get; }

    /// <summary>Whether <paramref name="address"/> lies within this region's CPU bus range.</summary>
    public bool Contains(ushort address) => address >= BusStart && address < BusStart + Size;
}

/// <summary>
/// An opaque handle returned by <see cref="SdkPluginProgramAnalysis.TrackStorage"/> identifying a tracked
/// static/global storage place, passed to <see cref="SdkPluginLinkedOutput.Resolve"/> once the target has
/// assigned final RAM addresses.
/// </summary>
public sealed class SdkPluginTrackedStorage
{
    public SdkPluginTrackedStorage(SdkPluginFieldPath place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Place = place;
    }

    /// <summary>The authored field path that was registered for tracking.</summary>
    public SdkPluginFieldPath Place { get; }
}

/// <summary>The storage shape of an <see cref="SdkPluginLinkedStorage"/> node.</summary>
public enum SdkPluginLinkedStorageKind
{
    Scalar,
    Struct,
    Array,
    Union,

    /// <summary>
    /// A value the build fixes, kept in no RAM, as DWARF's <c>DW_AT_const_value</c> describes a variable a debugger reads
    /// without memory: its <see cref="SdkPluginLinkedStorage.Value"/>, with enum members that name it, if any.
    /// </summary>
    Constant,
}

/// <summary>One named field of a struct/class <see cref="SdkPluginLinkedStorage"/> node.</summary>
public sealed record SdkPluginLinkedField(string Name, SdkPluginLinkedStorage Storage);

/// <summary>One named enum member of a scalar enum <see cref="SdkPluginLinkedStorage"/> node.</summary>
public sealed record SdkPluginLinkedEnumMember(int Value, string Name);

/// <summary>One tagged case of a fixed union <see cref="SdkPluginLinkedStorage"/> node.</summary>
public sealed record SdkPluginLinkedUnionCase(int Tag, string TypeName, SdkPluginLinkedStorage Storage);

/// <summary>
/// A uniform post-link storage layout node resolved from <see cref="SdkPluginLinkedOutput.Resolve"/>.
/// Carries type, target RAM region, CPU bus address and byte size, plus struct fields, per-leaf array
/// address/stride/length (independent of AoS/SoA layout), or fixed union tag and per-case layouts.
/// </summary>
public sealed class SdkPluginLinkedStorage
{
    public SdkPluginLinkedStorage(
        SdkPluginLinkedStorageKind kind,
        string typeName,
        SdkPluginMemoryRegion? region,
        ushort? address,
        int size,
        int? length = null,
        int? stride = null,
        SdkPluginLinkedStorage? element = null,
        IReadOnlyList<SdkPluginLinkedField>? fields = null,
        SdkPluginLinkedStorage? tag = null,
        IReadOnlyList<SdkPluginLinkedUnionCase>? cases = null,
        string? wireType = null,
        IReadOnlyList<SdkPluginLinkedEnumMember>? enumMembers = null)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            throw new ArgumentException("Type name cannot be empty.", nameof(typeName));
        }

        if (size < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Storage size cannot be negative.");
        }

        Kind = kind;
        TypeName = typeName;
        Region = region;
        Address = address;
        Size = size;
        Length = length;
        Stride = stride;
        Element = element;
        Fields = fields is null ? [] : [.. fields];
        Tag = tag;
        Cases = cases is null ? [] : [.. cases];
        WireType = wireType;
        EnumMembers = enumMembers is null ? [] : [.. enumMembers];
    }

    /// <summary>
    /// A <see cref="SdkPluginLinkedStorageKind.Constant"/> node: <paramref name="value"/>, of the authored type
    /// <paramref name="typeName"/>, with the enum <paramref name="members"/> that name its values, if any.
    /// </summary>
    public static SdkPluginLinkedStorage Constant(string typeName, int value, IReadOnlyList<SdkPluginLinkedEnumMember>? members = null) =>
        new(SdkPluginLinkedStorageKind.Constant, typeName, region: null, address: null, size: 0, enumMembers: members) { Value = value };

    /// <summary>
    /// A <see cref="SdkPluginLinkedStorageKind.Scalar"/> node whose type is its wire type <paramref name="wireType"/>
    /// (<c>u8</c>, <c>i8</c>, <c>bool</c>, <c>u16</c> or <c>i16</c>), which gives its size, at <paramref name="address"/>
    /// on the CPU bus, in <paramref name="region"/> or in none a host writes, with the enum <paramref name="members"/>
    /// that name its values, if any.
    /// </summary>
    public static SdkPluginLinkedStorage Scalar(string wireType, SdkPluginMemoryRegion? region, int address, IReadOnlyList<SdkPluginLinkedEnumMember>? members = null) => new(
        SdkPluginLinkedStorageKind.Scalar,
        wireType,
        region,
        checked((ushort)address),
        wireType switch
        {
            "u8" or "i8" or "bool" => 1,
            "u16" or "i16" => 2,
            _ => throw new ArgumentException($"'{wireType}' is no wire scalar type.", nameof(wireType)),
        },
        wireType: wireType,
        enumMembers: members);

    /// <summary>
    /// A <see cref="SdkPluginLinkedStorageKind.Struct"/> node of <paramref name="fields"/> that lie at addresses of their
    /// own, or are constants: it has no region, address or size of its own.
    /// </summary>
    public static SdkPluginLinkedStorage Struct(string typeName, IReadOnlyList<SdkPluginLinkedField> fields) =>
        new(SdkPluginLinkedStorageKind.Struct, typeName, region: null, address: null, size: 0, fields: fields);

    /// <summary>Whether this node is a scalar, struct/class, fixed-size array, fixed union, or constant.</summary>
    public SdkPluginLinkedStorageKind Kind { get; }

    /// <summary>The value of a <see cref="SdkPluginLinkedStorageKind.Constant"/> node; null for any other node.</summary>
    public int? Value { get; private init; }

    /// <summary>The authored type name (for example <c>u8</c>, <c>i16</c>, <c>HeroStats</c>, <c>Foe[4]</c>).</summary>
    public string TypeName { get; }

    /// <summary>The target RAM region containing this storage, or null when empty or spanning multiple regions.</summary>
    public SdkPluginMemoryRegion? Region { get; }

    /// <summary>
    /// The 16-bit CPU bus address of this storage, or null when an aggregate is empty or spans non-contiguous
    /// RAM addresses. Inside an array, each leaf carries element 0's address alongside <see cref="Stride"/> and
    /// <see cref="Length"/>.
    /// </summary>
    public ushort? Address { get; }

    /// <summary>The byte size of this value or aggregate.</summary>
    public int Size { get; }

    /// <summary>Element count on an array node and on leaves/tags inside an array; null outside arrays.</summary>
    public int? Length { get; }

    /// <summary>
    /// Byte distance between consecutive elements for a leaf or union tag inside an array (and on an array node
    /// when every leaf shares one stride); null outside arrays or when leaves have distinct strides.
    /// </summary>
    public int? Stride { get; }

    /// <summary>The element layout of an array node; null for non-array nodes.</summary>
    public SdkPluginLinkedStorage? Element { get; }

    /// <summary>The fields of a struct/class node in declaration order; empty for non-struct nodes.</summary>
    public IReadOnlyList<SdkPluginLinkedField> Fields { get; }

    /// <summary>The <c>u8</c> tag storage of a fixed union node; null for non-union nodes.</summary>
    public SdkPluginLinkedStorage? Tag { get; }

    /// <summary>The cases of a fixed union node in tag order; empty for non-union nodes.</summary>
    public IReadOnlyList<SdkPluginLinkedUnionCase> Cases { get; }

    /// <summary>
    /// The underlying wire scalar type (<c>u8</c>, <c>i8</c>, <c>u16</c>, <c>i16</c>, or <c>bool</c>) for a scalar node
    /// (for an enum, the compiler's storage integer type); null for aggregate nodes.
    /// </summary>
    public string? WireType { get; }

    /// <summary>The declared enum members in numeric value order for an enum scalar node; empty for non-enum nodes.</summary>
    public IReadOnlyList<SdkPluginLinkedEnumMember> EnumMembers { get; }

    /// <summary>Returns the named field of a struct node, or null when absent.</summary>
    public SdkPluginLinkedStorage? Field(string name) =>
        Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal))?.Storage;
}

/// <summary>
/// Read-only post-link facts of a compiled ROM handed to a plugin sidecar renderer once the target has assigned final
/// RAM addresses (<see cref="SdkPluginProgramAnalysis.DeclareSidecar"/>).
/// </summary>
public sealed class SdkPluginLinkedOutput
{
    private readonly Func<SdkPluginTrackedStorage, SdkPluginLinkedStorage?>? resolve;

    public SdkPluginLinkedOutput(
        string targetId,
        string romFileName,
        IReadOnlyList<SdkPluginMemoryRegion> regions,
        IReadOnlyDictionary<string, ushort> symbols,
        Func<SdkPluginTrackedStorage, SdkPluginLinkedStorage?>? resolve = null,
        IReadOnlyDictionary<string, SdkPluginLinkedStorage>? libraryStorage = null)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            throw new ArgumentException("Target id cannot be empty.", nameof(targetId));
        }

        if (string.IsNullOrWhiteSpace(romFileName))
        {
            throw new ArgumentException("ROM file name cannot be empty.", nameof(romFileName));
        }

        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(symbols);

        TargetId = targetId;
        RomFileName = romFileName;
        Regions = [.. regions];
        Symbols = new ReadOnlyDictionary<string, ushort>(new Dictionary<string, ushort>(symbols, StringComparer.Ordinal));
        this.resolve = resolve;
        LibraryStorage = new ReadOnlyDictionary<string, SdkPluginLinkedStorage>(
            new Dictionary<string, SdkPluginLinkedStorage>(libraryStorage ?? new Dictionary<string, SdkPluginLinkedStorage>(), StringComparer.Ordinal));
    }

    /// <summary>
    /// The RAM a library's lowering keeps for itself in this ROM and publishes for tools, by the name the library gives
    /// it, as a debugger reads a runtime's documented state: each a <see cref="SdkPluginLinkedStorage"/> tree whose enum
    /// members name the values the library gives meaning to. A library documents the names it publishes and when; one
    /// that keeps nothing for this program publishes none.
    /// </summary>
    public IReadOnlyDictionary<string, SdkPluginLinkedStorage> LibraryStorage { get; }

    /// <summary>The canonical target id the ROM was built for.</summary>
    public string TargetId { get; }

    /// <summary>The final file name of the emitted ROM (for example <c>game.gb</c>).</summary>
    public string RomFileName { get; }

    /// <summary>The target's RAM regions in the 16-bit CPU address space.</summary>
    public IReadOnlyList<SdkPluginMemoryRegion> Regions { get; }

    /// <summary>Resolved runtime and user-variable symbols mapped to their linked 16-bit CPU bus addresses.</summary>
    public IReadOnlyDictionary<string, ushort> Symbols { get; }

    /// <summary>
    /// Resolves a storage handle previously returned by <see cref="SdkPluginProgramAnalysis.TrackStorage"/>
    /// into its structured post-link layout tree. Throws <see cref="SdkPluginContractException"/> if the handle
    /// was not created by this build's analysis.
    /// </summary>
    public SdkPluginLinkedStorage Resolve(SdkPluginTrackedStorage tracked)
    {
        ArgumentNullException.ThrowIfNull(tracked);
        return resolve?.Invoke(tracked)
            ?? throw new SdkPluginContractException("The tracked storage handle was not created by this build's program analysis.");
    }
}

/// <summary>
/// A plugin's analysis of the program as its author wrote it (<see cref="SdkPluginProgramView"/>), as Roslyn's analyzers
/// read the semantic model: it runs once the language has bound the program, with a value for each of the target's
/// constants, reports errors and warnings at elements of the view, declares the facts the build needs of the program,
/// the values of constants (<see cref="SdkPluginProgramAnalysis.DeclareConstant"/>) and those its own library reads back
/// (<see cref="SdkPluginProgramAnalysis.DeclareFact"/>), and
/// may add documents to it, as Roslyn's generators add source (<see cref="SdkPluginProgramAnalysis.AddSource"/>).
/// </summary>
public sealed record SdkPluginProgramAnalyzer(string Id, Action<SdkPluginProgramAnalysis> Analyze);

/// <summary>What an analyzer reads of the program and of its resources, where it reports what it finds, and what it adds.</summary>
public sealed class SdkPluginProgramAnalysis(
    Func<SdkPluginProgramView> view,
    Action<SdkPluginSourceSpan, string> report,
    Action<SdkPluginSourceSpan, string> warn,
    Action<string, int, SdkPluginSourceSpan, IReadOnlyList<SdkPluginSymbol>> declareFact,
    Func<string, string, int> targetConstant,
    Action<string, string, int, SdkPluginSourceSpan> declareConstant,
    Action<string, string> addSource,
    Func<SdkPluginSymbol, JsonElement> readResource,
    Func<SdkPluginSymbol, int> countOpaquePngColors,
    Action<string, byte[]> declareRomTable,
    Action<string, byte[]> declareBankedData,
    Action<string, SdkPluginSymbol> declareImportedRomTable,
    Func<SdkPluginFieldPath, SdkPluginTrackedStorage> trackStorage,
    Action<string, Func<SdkPluginLinkedOutput, SdkPluginSidecar>> declareSidecar,
    Action<string, string, Func<SdkPluginLinkedOutput, SdkPluginLinkedStorage, SdkPluginLinkedStorage>> publishStorage,
    Func<string, string?> projectFile)
{

    private readonly Lazy<SdkPluginProgramView> view = new(view);

    /// <summary>The program as its author wrote it, for the build's target, built the first time an analyzer reads it.</summary>
    public SdkPluginProgramView View => view.Value;

    /// <summary>
    /// Reports an error about the author's program at an element of <see cref="View"/>: the host reports every one the
    /// analyzers report, together, each where its element is written, once they have run. A span the view did not give
    /// is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void Report(SdkPluginSourceSpan at, string message) => report(at, message);

    /// <summary>
    /// Reports a warning about the author's program at an element of <see cref="View"/>, such as a construct whose cost is
    /// significant and the cheaper form to write instead: the build goes on and reports it with its warnings, where the
    /// element is written. A span the view did not give is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void Warn(SdkPluginSourceSpan at, string message) => warn(at, message);

    /// <summary>
    /// Declares a fact of the program for the plugin's own library to read back in its compile-time assembly: its
    /// <paramref name="name"/>, which the library gives it under the plugin's id (<c>{plugin id}.{name}</c>, as every
    /// descriptor id), a <paramref name="value"/>, which a fact that is only a place leaves 0, and the element of
    /// <see cref="View"/> it is at, <paramref name="at"/>, where the library reports what it finds of it. The host keeps
    /// the facts of the run the build keeps, in the order the analyzers declared them, and reads none: what a name means,
    /// and how often a build may declare it, its library decides. A name outside the plugin's id, or a span the view did
    /// not give, is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void DeclareFact(string name, int value, SdkPluginSourceSpan at) => declareFact(name, value, at, []);

    /// <summary>
    /// Declares a fact carrying view <paramref name="symbols"/> resolved by the host to their lowered names, for
    /// structured cross-stage data without text encoding (#4569).
    /// </summary>
    public void DeclareFact(string name, int value, SdkPluginSourceSpan at, IReadOnlyList<SdkPluginSymbol> symbols) =>
        declareFact(name, value, at, symbols ?? throw new ArgumentNullException(nameof(symbols)));

    /// <summary>
    /// The value the build's target gives one of its constants, by its <paramref name="owner"/> (<c>Viewport</c> for
    /// <c>Viewport.Height</c>, empty for none) and <paramref name="name"/>, before any analysis declares one: the
    /// screen's height for <c>Viewport.Height</c>. A constant the target does not give is a
    /// <see cref="SdkPluginContractException"/>.
    /// </summary>
    public int TargetConstant(string owner, string name) => targetConstant(owner, name);

    /// <summary>
    /// Declares the <paramref name="value"/> of one of the target's constants, named as <see cref="TargetConstant"/> names
    /// it, which this program's analysis decides, and the element of <see cref="View"/> that decides it,
    /// <paramref name="at"/> (#3370). The program is bound with the target's values first; when its analyzers declare
    /// other values, the host binds it and runs them again with those, until a run declares the values it was bound with,
    /// which the build keeps. A constant whose value never holds is an error at its last declaration. A run declares a
    /// constant at most once; one it does not declare keeps the target's value. Only the constants a program's analyses
    /// decide may be declared: <c>Viewport.Height</c>, the playfield's, <c>__rs_sprite_palette_effects</c>, whether
    /// the program's Flash and Glow show in a free sprite palette, and <c>__rs_screen_effects</c>, whether it plays a
    /// screen effect; any other is a <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void DeclareConstant(string owner, string name, int value, SdkPluginSourceSpan at) => declareConstant(owner, name, value, at);

    /// <summary>
    /// What the library that reads the file a top-level resource of <see cref="View"/> loads makes of it
    /// (<c>SceneAsset Room = Scene.Load("room.tmj")</c>, or the declaration the compiler writes for a
    /// <c>Scene.Load("room.tmj");</c> statement), with the reader that loads the file for the build, given the
    /// resource's id: a JSON document of the library's own shape, which its analyzer deserializes, so the host carries no
    /// type of the library's format. Unlike a Roslyn analyzer, which parses an additional file's text
    /// (<c>AdditionalText</c>) itself, the analyzer gets the reading of the library's own reader, the one the build uses.
    /// An error in the file is reported in it, with a note at the resource's declaration. A symbol that is no resource of
    /// the view, a resource that names no file, or one whose file the library's reader does not read, is a
    /// <see cref="SdkPluginContractException"/>.
    /// </summary>
    public JsonElement ReadResource(SdkPluginSymbol resource) => readResource(resource);

    /// <summary>
    /// The opaque colors of the PNG a resource of <see cref="View"/> loads, for the build's target (its variant of the
    /// file, if it has one), as <see cref="ReadResource"/> reads a file.
    /// </summary>
    public int CountOpaquePngColors(SdkPluginSymbol resource) => countOpaquePngColors(resource);

    /// <summary>
    /// Declares an immutable byte table and its lookup <c>u8 name(u8 index)</c>, which a document the analyzer adds
    /// calls and author code cannot name: each target places the bytes in ROM, as any generated table, and the call
    /// reads <c>data[index]</c>. A name is an identifier that is not a keyword and is declared once in a build; a table
    /// holds 1..256 bytes.
    /// </summary>
    public void DeclareRomTable(string name, byte[] data) => declareRomTable(name, data);

    /// <summary>
    /// Declares an immutable banked ROM data table (1..65,536 bytes) read from library or generated source through the
    /// <c>bank_read(name, offset)</c> hardware intrinsic without creating a <c>u8</c>-indexed lookup function: each target
    /// places the bytes in switchable ROM banks when banked (or inline when unbanked), and <c>bank_read</c> restores the
    /// caller's flow bank on return. A name is an identifier that is not a keyword and is declared once in a build.
    /// </summary>
    public void DeclareBankedData(string name, byte[] data) => declareBankedData(name, data);

    /// <summary>
    /// Declares a banked ROM data table read through <c>bank_read(name, offset)</c>, as <see cref="DeclareBankedData"/>,
    /// whose bytes only the target's import of a top-level resource of <see cref="View"/> knows, such as the numbers of
    /// the tiles it placed: the machine extension of the plugin's library, the one whose id is the plugin's, writes them
    /// at lowering from what the target imported for <paramref name="resource"/>, before the target resolves
    /// <c>bank_read</c>, as a linker defines a C <c>extern</c> table. A reachable read of a table that no extension of
    /// the build's target fills is an error at the read naming the table and the resource. A name is an identifier that
    /// is not a keyword and is declared once in a build; a symbol that is no top-level variable of the view is a
    /// <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void DeclareImportedRomTable(string name, SdkPluginSymbol resource) => declareImportedRomTable(name, resource);

    /// <summary>
    /// Adds a document to the program, <c>&lt;generated {analyzer id}/{name}&gt;</c>, a file of the library of the
    /// plugin's source package, which the program must import. It implements extension points of that library, functions
    /// marked <c>[extension]</c> in its root namespace: a function of a point's name has its signature, and its body replaces the
    /// point's default. For a generic point, a function of its name with no type parameters, concrete types in place of
    /// the point's type parameters and the rest of its signature specializes it for those types, as C++'s explicit
    /// specialization: a call that closes the point to them runs its body, any other the default. It may declare its own
    /// helpers, types, constants and const arrays, which code outside the
    /// generated documents never names: a name of the program that would bind to one of them is an error. It has no
    /// <c>import</c> or <c>using</c>, and no top-level variable but a const array. It
    /// writes literals, the names of its library and the names of the view: a declaration of the program, the author's or
    /// a library's, by its <see cref="SdkPluginSymbol.GlobalName"/> (<c>global::Game.Player</c>), and a type by its
    /// <see cref="SdkPluginTypeReference.GlobalName"/>, which name it from any file whatever the library's namespaces;
    /// never the author's text. The analyzers do not see it: the host
    /// binds the program again with every document added, and an error in a document is reported in it. An analyzer adds
    /// a name once.
    /// </summary>
    public void AddSource(string name, string text) => addSource(name, text);

    /// <summary>
    /// Tracks a static/global storage root (or a non-indexed field path rooted at one) so the frontend preserves
    /// its storage across dead-static-field pruning and records its source layout for post-link resolution via
    /// <see cref="SdkPluginLinkedOutput.Resolve"/>. Rejects locals, parameters, indexed sub-paths, non-static
    /// fields, compile-time resources/constants, and unknown symbols with <see cref="SdkPluginContractException"/>.
    /// </summary>
    public SdkPluginTrackedStorage TrackStorage(SdkPluginFieldPath place)
    {
        if (place is null || place.Root is null || place.Fields is null)
        {
            throw new SdkPluginContractException("Tracked storage place cannot be null.");
        }

        return trackStorage(place);
    }

    /// <summary>
    /// Declares a post-link sidecar rendered once the target has assigned final RAM addresses: the host writes
    /// <c>&lt;rom-file-name&gt;&lt;suffix&gt;</c> beside the emitted ROM, a file of text or a directory of files, as
    /// <see cref="SdkPluginSidecar"/> says. <paramref name="suffix"/> must start with
    /// <c>'.'</c>, be a safe filename suffix with no path separators, traversal segments, trailing dot, or illegal
    /// characters, and be unique per build; violations throw <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void DeclareSidecar(string suffix, Func<SdkPluginLinkedOutput, SdkPluginSidecar> render)
    {
        ValidateSidecar(suffix, render);
        declareSidecar(suffix, render);
    }

    /// <summary>
    /// Publishes RAM that a document this analyzer adds keeps, for tools, as a library documents its runtime's state
    /// (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>): <paramref name="place"/> is the qualified name of a static
    /// field such a document declares (<c>RetroSharp.Portable2D.__rs_scene_Memory.kept</c>), which the host resolves once
    /// it binds the program with the documents, as <see cref="TrackStorage"/> resolves a place of <see cref="View"/>,
    /// and keeps from pruning. Once the target has assigned final RAM addresses, <paramref name="describe"/> gets the
    /// linked output with what the targets publish and the field's resolved layout, and returns the tree published
    /// under <paramref name="name"/>, which may add the meaning the field's bytes have
    /// (<see cref="SdkPluginLinkedStorage.Constant"/> nodes, enum members). A place that names no static field of the
    /// analyzer's own documents, a name published twice or one a target publishes, is a
    /// <see cref="SdkPluginContractException"/>.
    /// </summary>
    public void PublishStorage(string name, string place, Func<SdkPluginLinkedOutput, SdkPluginLinkedStorage, SdkPluginLinkedStorage> describe)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(place) || describe is null)
        {
            throw new SdkPluginContractException("Published storage needs a name, a place and a describe function.");
        }

        publishStorage(name, place, describe);
    }

    /// <summary>
    /// The full path of the file the program names by <paramref name="path"/>, resolved as the build resolves the path of
    /// a resource's file (relative to the project's directory), or null when no file is there: what a sidecar copies
    /// (<see cref="SdkPluginSidecarFile.CopyOf"/>) of a file the program names.
    /// </summary>
    public string? ProjectFile(string path) =>
        string.IsNullOrWhiteSpace(path) ? throw new SdkPluginContractException("A project file's path cannot be empty.") : projectFile(path);

    private static void ValidateSidecar(string suffix, Func<SdkPluginLinkedOutput, SdkPluginSidecar> render)
    {
        if (render is null)
        {
            throw new SdkPluginContractException("Sidecar renderer cannot be null.");
        }

        if (string.IsNullOrWhiteSpace(suffix))
        {
            throw new SdkPluginContractException("Sidecar suffix cannot be empty.");
        }

        if (!string.Equals(suffix, suffix.Trim(), StringComparison.Ordinal))
        {
            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' cannot have leading or trailing whitespace.");
        }

        if (!suffix.StartsWith('.'))
        {
            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' must start with '.'.");
        }

        if (suffix.Contains("..", StringComparison.Ordinal))
        {
            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' cannot contain path traversal ('..').");
        }

        if (suffix.EndsWith('.'))
        {
            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' cannot end with '.'.");
        }

        if (suffix.IndexOfAny(SdkPluginFileNames.InvalidCharacters) >= 0 || suffix.Any(char.IsControl))
        {
            throw new SdkPluginContractException($"Sidecar suffix '{suffix}' contains characters not allowed in a file name.");
        }
    }
}
