namespace RetroSharp.AI.Host;

/// <summary>
/// Batches contiguous RAM reads within each target memory region and recursively decodes scalars, enums,
/// structs, AoS/SoA arrays (<c>ActorSlots&lt;T, N&gt;</c>), and fixed <c>union</c> values from <see cref="AIManifest"/>.
/// </summary>
public sealed class AIStateReader
{
    private readonly AIManifest manifest;
    private readonly IEmulatorMemoryTransport transport;
    private readonly int maxCoalesceGap;

    public AIStateReader(AIManifest manifest, IEmulatorMemoryTransport transport, int maxCoalesceGap = 16)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(transport);
        if (maxCoalesceGap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCoalesceGap), "Coalesce gap cannot be negative.");
        }

        this.manifest = manifest;
        this.transport = transport;
        this.maxCoalesceGap = maxCoalesceGap;
    }

    public async Task<AIStateSnapshot> ReadAllResourcesAsync(CancellationToken cancellationToken = default)
    {
        var values = await ReadNodesAsync(manifest.Resources.Select(resource => resource.Storage).ToList(), cancellationToken).ConfigureAwait(false);
        var resources = new Dictionary<string, AIValue>(manifest.Resources.Count, StringComparer.Ordinal);
        for (var i = 0; i < values.Count; i++)
        {
            resources[manifest.Resources[i].Name] = values[i];
        }

        return new AIStateSnapshot(resources);
    }

    public async Task<AIValue> ReadResourceAsync(string resourceName, CancellationToken cancellationToken = default)
    {
        var resource = manifest.FindResource(resourceName)
            ?? throw new ArgumentException($"Resource '{resourceName}' is not declared in the manifest.", nameof(resourceName));

        var values = await ReadNodesAsync([resource.Storage], cancellationToken).ConfigureAwait(false);
        return values[0];
    }

    /// <summary>Reads and decodes <paramref name="nodes"/> with one batch of coalesced RAM reads.</summary>
    public async Task<IReadOnlyList<AIValue>> ReadNodesAsync(IReadOnlyList<AIStorageNode> nodes, CancellationToken cancellationToken = default)
    {
        var spans = new List<RamSpan>();
        foreach (var node in nodes)
        {
            CollectSpans(node, arrayIndex: null, spans);
        }

        var memory = await FetchSpansAsync(spans, cancellationToken).ConfigureAwait(false);
        Func<ushort, byte> readByte = memory.ReadByte;
        return nodes.Select(node => DecodeNode(node, arrayIndex: null, readByte)).ToList();
    }

    private void CollectSpans(AIStorageNode node, int? arrayIndex, List<RamSpan> spans)
    {
        switch (node.Kind)
        {
            case AIStorageKind.Scalar:
                if (node.Address is { } && node.Size > 0)
                {
                    var resolvedAddress = AIStorageCodec.ResolveLeafAddress(node, arrayIndex);
                    var regionName = node.Region ?? manifest.FindRegionContaining(resolvedAddress, node.Size)?.Name ?? string.Empty;
                    spans.Add(new RamSpan(regionName, resolvedAddress, resolvedAddress + node.Size));
                }

                break;

            case AIStorageKind.Array:
                if (node.Element is { } element && node.Length is { } length)
                {
                    for (var i = 0; i < length; i++)
                    {
                        CollectSpans(element, i, spans);
                    }
                }

                break;

            case AIStorageKind.Struct:
                foreach (var field in node.Fields)
                {
                    CollectSpans(field.Storage, arrayIndex, spans);
                }

                break;

            case AIStorageKind.Union:
                if (node.Tag is { } tag)
                {
                    CollectSpans(tag, arrayIndex, spans);
                }

                foreach (var unionCase in node.Cases)
                {
                    CollectSpans(unionCase.Storage, arrayIndex, spans);
                }

                break;
        }
    }

    private async Task<FetchedMemory> FetchSpansAsync(List<RamSpan> rawSpans, CancellationToken cancellationToken)
    {
        if (rawSpans.Count == 0)
        {
            return new FetchedMemory([]);
        }

        var merged = MergeSpans(rawSpans, maxCoalesceGap);
        var blocks = new List<FetchedBlock>(merged.Count);
        foreach (var span in merged)
        {
            var data = await transport.ReadRamAsync((ushort)span.Start, span.End - span.Start, cancellationToken).ConfigureAwait(false);
            blocks.Add(new FetchedBlock((ushort)span.Start, data));
        }

        return new FetchedMemory(blocks);
    }

    private static List<RamSpan> MergeSpans(List<RamSpan> rawSpans, int maxGap)
    {
        rawSpans.Sort(static (a, b) =>
        {
            var regionCmp = StringComparer.Ordinal.Compare(a.Region, b.Region);
            return regionCmp != 0 ? regionCmp : a.Start.CompareTo(b.Start);
        });

        var merged = new List<RamSpan>(rawSpans.Count);
        var current = rawSpans[0];
        for (var i = 1; i < rawSpans.Count; i++)
        {
            var next = rawSpans[i];
            if (string.Equals(current.Region, next.Region, StringComparison.Ordinal)
                && next.Start <= current.End + maxGap)
            {
                current = current with { End = Math.Max(current.End, next.End) };
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }

        merged.Add(current);
        return merged;
    }

    private static AIValue DecodeNode(AIStorageNode node, int? arrayIndex, Func<ushort, byte> readByte)
    {
        switch (node.Kind)
        {
            case AIStorageKind.Scalar:
            case AIStorageKind.Constant:
                return AIStorageCodec.ReadScalar(node, readByte, arrayIndex);

            case AIStorageKind.Struct:
            {
                var fields = new Dictionary<string, AIValue>(node.Fields.Count, StringComparer.Ordinal);
                foreach (var field in node.Fields)
                {
                    fields[field.Name] = DecodeNode(field.Storage, arrayIndex, readByte);
                }

                return new AIStructValue(node.Type, fields);
            }

            case AIStorageKind.Array:
            {
                var length = node.Length ?? 0;
                var elements = new List<AIValue>(length);
                if (node.Element is { } element)
                {
                    for (var i = 0; i < length; i++)
                    {
                        elements.Add(DecodeNode(element, i, readByte));
                    }
                }

                return new AIArrayValue(node.Type, elements);
            }

            case AIStorageKind.Union:
            {
                var tagScalar = AIStorageCodec.ReadScalar(node.Tag!, readByte, arrayIndex);
                var tagByte = unchecked((byte)tagScalar.RawValue);
                AIUnionCase? matched = null;
                foreach (var candidate in node.Cases)
                {
                    if (candidate.Tag == tagByte)
                    {
                        matched = candidate;
                        break;
                    }
                }

                if (matched is null)
                {
                    return new AIUnionValue(node.Type, tagByte, ActiveCaseType: null, Payload: null);
                }

                var payload = DecodeNode(matched.Storage, arrayIndex, readByte);
                return new AIUnionValue(node.Type, tagByte, matched.Type, payload);
            }

            default:
                throw new AIManifestException($"Unsupported storage kind '{node.Kind}'.");
        }
    }

    private readonly record struct RamSpan(string Region, int Start, int End);

    private readonly record struct FetchedBlock(ushort Start, byte[] Data);

    private sealed class FetchedMemory(IReadOnlyList<FetchedBlock> blocks)
    {
        public byte ReadByte(ushort address)
        {
            foreach (var block in blocks)
            {
                if (address >= block.Start && address < block.Start + block.Data.Length)
                {
                    return block.Data[address - block.Start];
                }
            }

            throw new AITransportException($"RAM address 0x{address:X4} was not present in fetched state blocks.");
        }
    }
}
