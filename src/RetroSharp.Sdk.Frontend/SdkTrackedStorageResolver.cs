namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Resolves tracked static storage layouts recorded by <see cref="LanguageFrontend"/> against a target's RAM
/// regions and linked symbol table, producing <see cref="SdkPluginLinkedStorage"/> trees for post-link sidecars.
/// </summary>
public static class SdkTrackedStorageResolver
{
    /// <summary>
    /// Renders every declared post-link plugin sidecar against a target's memory regions, symbol table, and
    /// tracked-storage bindings and the RAM its libraries publish (SdkPluginLinkedOutput.LibraryStorage), wrapping each renderer in <see cref="SdkPluginHooks.Contract{T}"/>.
    /// </summary>
    public static IReadOnlyList<(string Suffix, SdkPluginSidecar Content)> RenderSidecars(
        string targetId,
        string romFileName,
        IReadOnlyList<SdkPluginMemoryRegion> regions,
        Func<IReadOnlyDictionary<string, ushort>> buildSymbols,
        SdkTrackedStorageBindings trackedStorage,
        IReadOnlyList<SdkDeclaredSidecar> sidecars,
        IReadOnlyDictionary<string, SdkPluginLinkedStorage> libraryStorage)
    {
        if (sidecars.Count == 0)
        {
            return [];
        }

        var symbols = buildSymbols();
        var resolve = trackedStorage.Bind(regions, symbols);
        var targets = new SdkPluginLinkedOutput(targetId, romFileName, regions, symbols, resolve, libraryStorage);

        // The analyzers' publications, each described from what the targets publish, beside it.
        var published = new Dictionary<string, SdkPluginLinkedStorage>(libraryStorage, StringComparer.Ordinal);
        foreach (var (publication, place) in trackedStorage.Publications)
        {
            published.Add(publication.Name, SdkPluginHooks.Contract(publication.Owner, () => published.ContainsKey(publication.Name)
                ? throw new SdkPluginContractException($"It publishes the storage '{publication.Name}', which the target publishes.")
                : publication.Describe(targets, resolve(place)!)
                    ?? throw new SdkPluginContractException($"It described the storage '{publication.Name}' as null.")));
        }

        var linkedOutput = new SdkPluginLinkedOutput(targetId, romFileName, regions, symbols, resolve, published);
        var rendered = new List<(string Suffix, SdkPluginSidecar Content)>(sidecars.Count);
        foreach (var sidecar in sidecars)
        {
            var content = SdkPluginHooks.Contract(
                sidecar.Owner,
                () => sidecar.Render(linkedOutput)
                    ?? throw new SdkPluginContractException($"It returned null for sidecar '{sidecar.Suffix}'."));
            rendered.Add((sidecar.Suffix, content));
        }

        return rendered;
    }

    /// <summary>
    /// Binds the places the analyzers track (<paramref name="requests"/>) and those they publish
    /// (<paramref name="publications"/>) to the layouts the frontend recorded for their roots.
    /// </summary>
    public static SdkTrackedStorageBindings Bind(
        IReadOnlyList<SdkTrackedStorageRequest> requests,
        IReadOnlyList<SdkPublishedStorageRequest> publications,
        IReadOnlyDictionary<string, TrackedStorageLayout> layouts)
    {
        requests = [.. requests, .. publications.Select(publication => publication.Storage)];
        if (requests.Count == 0)
        {
            return SdkTrackedStorageBindings.Empty;
        }

        var requestsByHandle = requests.ToDictionary(
            request => request.Handle,
            ReferenceEqualityComparer.Instance as IEqualityComparer<SdkPluginTrackedStorage>);

        return new SdkTrackedStorageBindings((regions, symbols) =>
        {
            var resolvedRoots = new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);
            var byHandle = new Dictionary<SdkPluginTrackedStorage, SdkPluginLinkedStorage>(ReferenceEqualityComparer.Instance);

            return handle =>
            {
                if (byHandle.TryGetValue(handle, out var cached))
                {
                    return cached;
                }

                if (!requestsByHandle.TryGetValue(handle, out var request))
                {
                    return null;
                }

                if (!resolvedRoots.TryGetValue(request.RootName, out var rootStorage))
                {
                    if (!layouts.TryGetValue(request.RootName, out var rootLayout))
                    {
                        throw new InternalCompilerError($"Tracked storage root '{request.RootName}' had no recorded layout.");
                    }

                    rootStorage = ResolveNode(rootLayout, arrayLength: null, singleElementStride: null, regions, symbols);
                    resolvedRoots.Add(request.RootName, rootStorage);
                }

                var current = rootStorage;
                foreach (var fieldName in request.FieldNames)
                {
                    current = current.Field(fieldName)
                        ?? throw new InternalCompilerError($"Tracked storage field '{fieldName}' was missing from validated root '{request.RootName}'.");
                }

                byHandle[handle] = current;
                return current;
            };
        })
        {
            Publications = [.. publications.Select(publication => (publication.Publication, publication.Storage.Handle))],
        };
    }

    private static SdkPluginLinkedStorage ResolveNode(
        TrackedStorageLayout layout,
        int? arrayLength,
        int? singleElementStride,
        IReadOnlyList<SdkPluginMemoryRegion> regions,
        IReadOnlyDictionary<string, ushort> symbols)
    {
        switch (layout.Kind)
        {
            case TrackedStorageKind.Scalar:
                if (arrayLength is { } length)
                {
                    var address0 = LookupSymbol(symbols, ElementSymbol(layout, 0));
                    int stride;
                    if (length > 1)
                    {
                        var address1 = LookupSymbol(symbols, ElementSymbol(layout, 1));
                        stride = address1 - address0;
                        for (var index = 2; index < length; index++)
                        {
                            var expected = address0 + (index * stride);
                            var symbolName = ElementSymbol(layout, index);
                            var actual = LookupSymbol(symbols, symbolName);
                            if (actual != expected)
                            {
                                throw new InternalCompilerError(
                                    $"Tracked array leaf '{symbolName}' has non-linear address ${actual:X4} (expected ${expected:X4}).");
                            }
                        }
                    }
                    else
                    {
                        stride = singleElementStride ?? layout.Size;
                    }

                    var enumMembers = layout.EnumMembers?.Select(entry => new SdkPluginLinkedEnumMember(entry.Value, entry.Name)).ToArray();
                    return new SdkPluginLinkedStorage(
                        SdkPluginLinkedStorageKind.Scalar,
                        layout.TypeName,
                        FindRegion(regions, address0),
                        address0,
                        layout.Size,
                        length: length,
                        stride: stride,
                        wireType: layout.WireType,
                        enumMembers: enumMembers);
                }

                var scalarAddress = LookupSymbol(symbols, layout.SymbolBase!);
                var scalarEnumMembers = layout.EnumMembers?.Select(entry => new SdkPluginLinkedEnumMember(entry.Value, entry.Name)).ToArray();
                return new SdkPluginLinkedStorage(
                    SdkPluginLinkedStorageKind.Scalar,
                    layout.TypeName,
                    FindRegion(regions, scalarAddress),
                    scalarAddress,
                    layout.Size,
                    wireType: layout.WireType,
                    enumMembers: scalarEnumMembers);

            case TrackedStorageKind.Array:
                var count = layout.ArrayLength!.Value;
                var elementLayout = layout.Element!;
                var element = ResolveNode(elementLayout, arrayLength: count, singleElementStride: elementLayout.Size, regions, symbols);
                var uniformStride = UniformStride(element);
                ushort? arrayAddress = element.Address is { } elementAddress && uniformStride == element.Size
                    ? elementAddress
                    : null;
                return new SdkPluginLinkedStorage(
                    SdkPluginLinkedStorageKind.Array,
                    layout.TypeName,
                    element.Region,
                    arrayAddress,
                    layout.Size,
                    length: count,
                    stride: uniformStride,
                    element: element);

            case TrackedStorageKind.Union:
                var tag = ResolveNode(layout.Tag!, arrayLength, singleElementStride, regions, symbols);
                var cases = layout.Cases!
                    .Select(entry => new SdkPluginLinkedUnionCase(
                        entry.Tag,
                        entry.TypeName,
                        ResolveNode(entry.Layout, arrayLength, singleElementStride, regions, symbols)))
                    .ToArray();
                return new SdkPluginLinkedStorage(
                    SdkPluginLinkedStorageKind.Union,
                    layout.TypeName,
                    tag.Region,
                    tag.Address,
                    layout.Size,
                    length: arrayLength,
                    stride: tag.Stride,
                    tag: tag,
                    cases: cases);

            case TrackedStorageKind.Struct:
                var fields = layout.Fields!
                    .Select(entry => new SdkPluginLinkedField(
                        entry.Name,
                        ResolveNode(entry.Layout, arrayLength, singleElementStride, regions, symbols)))
                    .ToArray();
                var structRegion = CommonRegion(fields.Select(field => field.Storage));
                var structAddress = ContiguousAddress(fields, layout.Size);
                var structStride = arrayLength is null ? null : UniformStride(fields.Select(field => field.Storage));
                return new SdkPluginLinkedStorage(
                    SdkPluginLinkedStorageKind.Struct,
                    layout.TypeName,
                    structRegion,
                    structAddress,
                    layout.Size,
                    length: arrayLength,
                    stride: structStride,
                    fields: fields);

            default:
                throw new InternalCompilerError($"Unsupported tracked storage kind '{layout.Kind}'.");
        }
    }

    private static string ElementSymbol(TrackedStorageLayout leaf, int index) =>
        leaf.MemberPath is null
            ? LocalDeclarations.IndexedElementName(leaf.SymbolBase!, index)
            : LocalDeclarations.IndexedMemberName(leaf.SymbolBase!, index, leaf.MemberPath);

    private static ushort LookupSymbol(IReadOnlyDictionary<string, ushort> symbols, string name) =>
        symbols.TryGetValue(name, out var address)
            ? address
            : throw new InternalCompilerError($"Tracked storage symbol '{name}' was missing from the target's linked symbol table.");

    private static SdkPluginMemoryRegion FindRegion(IReadOnlyList<SdkPluginMemoryRegion> regions, ushort address) =>
        regions.FirstOrDefault(region => region.Contains(address))
            ?? throw new InternalCompilerError($"Tracked storage address ${address:X4} lies outside every declared target RAM region.");

    private static SdkPluginMemoryRegion? CommonRegion(IEnumerable<SdkPluginLinkedStorage> children)
    {
        SdkPluginMemoryRegion? region = null;
        foreach (var child in children)
        {
            if (child.Size == 0)
            {
                continue;
            }

            if (child.Region is null)
            {
                return null;
            }

            if (region is null)
            {
                region = child.Region;
            }
            else if (region != child.Region)
            {
                return null;
            }
        }

        return region;
    }

    private static ushort? ContiguousAddress(IReadOnlyList<SdkPluginLinkedField> fields, int expectedSize)
    {
        if (expectedSize == 0)
        {
            return null;
        }

        var spans = new List<(ushort Address, int Size)>(fields.Count);
        foreach (var field in fields)
        {
            if (field.Storage.Size == 0)
            {
                continue;
            }

            if (field.Storage.Address is not { } address)
            {
                return null;
            }

            spans.Add((address, field.Storage.Size));
        }

        if (spans.Count == 0)
        {
            return null;
        }

        spans.Sort(static (left, right) => left.Address.CompareTo(right.Address));
        var start = spans[0].Address;
        var cursor = (int)start;
        foreach (var (address, size) in spans)
        {
            if (address != cursor)
            {
                return null;
            }

            cursor += size;
        }

        return cursor - start == expectedSize ? start : null;
    }

    private static int? UniformStride(SdkPluginLinkedStorage node) => UniformStride([node]);

    private static int? UniformStride(IEnumerable<SdkPluginLinkedStorage> nodes)
    {
        int? stride = null;
        foreach (var leafStride in LeafStrides(nodes))
        {
            if (leafStride is not { } value)
            {
                return null;
            }

            if (stride is null)
            {
                stride = value;
            }
            else if (stride != value)
            {
                return null;
            }
        }

        return stride;
    }

    private static IEnumerable<int?> LeafStrides(IEnumerable<SdkPluginLinkedStorage> nodes)
    {
        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case SdkPluginLinkedStorageKind.Scalar:
                    yield return node.Stride;
                    break;
                case SdkPluginLinkedStorageKind.Union:
                    if (node.Tag is not null)
                    {
                        yield return node.Tag.Stride;
                    }

                    foreach (var entry in LeafStrides(node.Cases.Select(c => c.Storage)))
                    {
                        yield return entry;
                    }

                    break;
                case SdkPluginLinkedStorageKind.Struct:
                    foreach (var entry in LeafStrides(node.Fields.Select(f => f.Storage)))
                    {
                        yield return entry;
                    }

                    break;
                case SdkPluginLinkedStorageKind.Array:
                    if (node.Element is not null)
                    {
                        foreach (var entry in LeafStrides([node.Element]))
                        {
                            yield return entry;
                        }
                    }

                    break;
            }
        }
    }
}
