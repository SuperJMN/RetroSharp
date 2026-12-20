namespace RetroSharp.AI.Host;

using System.Buffers.Binary;
using System.Globalization;

/// <summary>
/// The game bundles (<see cref="AIGameBundle"/>) a host serves, each a subdirectory of the catalog's directory, told apart by
/// the <c>buildId</c> of the mailbox header their ROMs write (<see cref="AIMailboxHeader"/>): <c>magic</c> and
/// <c>protocolVersion</c> are one for every manifest the host reads. Nothing a console reports tells apart two bundles with
/// one <c>buildId</c>, such as the builds of one game for several targets, so a catalog refuses them. The consoles that
/// share a catalog see each change of it (<see cref="Put"/>, <see cref="Remove"/>) on their next request.
/// </summary>
public sealed class AIGameCatalog
{
    private readonly object sync = new();
    private IReadOnlyList<AIGameBundle> bundles;

    public AIGameCatalog(IReadOnlyList<AIGameBundle> bundles)
    {
        ArgumentNullException.ThrowIfNull(bundles);
        this.bundles = Checked([.. bundles]);
    }

    /// <summary>The bundles the catalog holds now, by <see cref="AIGameBundle.Name"/> one of each.</summary>
    public IReadOnlyList<AIGameBundle> Bundles => Volatile.Read(ref bundles);

    /// <summary>Whether the catalog holds <paramref name="bundle"/> itself, not another build of its game.</summary>
    public bool Holds(AIGameBundle bundle) => Bundles.Any(held => ReferenceEquals(held, bundle));

    /// <summary>
    /// Throws, saying why, unless the catalog can hold <paramref name="bundle"/> in place of its game of the same
    /// <see cref="AIGameBundle.Name"/>: no other game of it may share its <c>buildId</c>.
    /// </summary>
    public void RequireRoomFor(AIGameBundle bundle) => _ = Replacing(Bundles, bundle);

    /// <summary>
    /// Holds <paramref name="bundle"/> in place of the catalog's game of the same <see cref="AIGameBundle.Name"/>, if any,
    /// or throws as <see cref="RequireRoomFor"/> does and changes nothing.
    /// </summary>
    public void Put(AIGameBundle bundle)
    {
        lock (sync)
        {
            Volatile.Write(ref bundles, Replacing(bundles, bundle));
        }
    }

    /// <summary>Stops holding the game named <paramref name="name"/>; false when the catalog holds none.</summary>
    public bool Remove(string name)
    {
        lock (sync)
        {
            var kept = bundles.Where(bundle => bundle.Name != name).ToList();
            if (kept.Count == bundles.Count)
            {
                return false;
            }

            Volatile.Write(ref bundles, kept);
            return true;
        }
    }

    private static List<AIGameBundle> Replacing(IReadOnlyList<AIGameBundle> bundles, AIGameBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return Checked([.. bundles.Where(held => held.Name != bundle.Name), bundle]);
    }

    private static List<AIGameBundle> Checked(List<AIGameBundle> bundles)
    {
        foreach (var same in bundles.GroupBy(bundle => bundle.Manifest.Protocol.BuildId).Where(group => group.Count() > 1))
        {
            var (first, second) = (same.First(), same.Skip(1).First());
            throw new AIConfigurationException(
                $"The game bundles '{first.Root}' and '{second.Root}' share the buildId 0x{same.Key:X4}, so the host cannot tell their ROMs apart: a catalog holds one build of a game. Keep one of them.");
        }

        return bundles;
    }

    /// <summary>Reads each subdirectory of <paramref name="directory"/> as a game bundle (<see cref="AIGameBundle.Load"/>).</summary>
    public static AIGameCatalog Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            throw new AIConfigurationException($"Game catalog '{root}' does not exist.");
        }

        var bundles = Directory.GetDirectories(root).Order(StringComparer.Ordinal).Select(AIGameBundle.Load).ToList();
        if (bundles.Count == 0)
        {
            throw new AIConfigurationException(
                $"Game catalog '{root}' holds no game bundle: the build of a game writes one in the catalog <rom>.ai-catalog beside the ROM.");
        }

        return new AIGameCatalog(bundles);
    }

    /// <summary>
    /// Throws unless <paramref name="role"/>, when given, is an actor of a game of the catalog, as
    /// <see cref="AIToolCatalog"/> resolves it: a host's client plays it in each game that has it.
    /// </summary>
    public void RequireRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return;
        }

        var held = Bundles;
        if (held.Count == 0)
        {
            throw new AIConfigurationException($"No game of the catalog has the role '{role}': the catalog holds no game.");
        }

        AIConfigurationException? refused = null;
        foreach (var bundle in held)
        {
            try
            {
                _ = new AIToolCatalog(bundle.Manifest, role);
                return;
            }
            catch (AIConfigurationException ex)
            {
                refused ??= ex;
            }
        }

        throw new AIConfigurationException($"No game of the catalog has the role '{role}': {refused!.Message}", refused);
    }

    /// <summary>
    /// Reads, for each bundle, the mailbox its manifest lays out in each way <paramref name="connection"/> may address it, up
    /// to the first that holds the bundle's header: the console runs the one bundle whose header it read.
    /// </summary>
    public async Task<AIRecognition> RecognizeAsync(IEmulatorConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var reads = new List<AIHeaderRead>();
        foreach (var bundle in Bundles)
        {
            var protocol = bundle.Manifest.Protocol;
            foreach (var memory in connection.Memories(bundle.Manifest))
            {
                AIHeaderRead read;
                try
                {
                    read = new AIHeaderRead(bundle, memory, await AIMailboxHeader.ReadAsync(protocol, memory.Transport, cancellationToken).ConfigureAwait(false), Error: null);
                }
                catch (AITransportException ex)
                {
                    read = new AIHeaderRead(bundle, memory, Header: null, ex.Message);
                }

                reads.Add(read);
                if (read.Matches)
                {
                    break;
                }
            }
        }

        return new AIRecognition(reads);
    }
}

/// <summary>The header of a ROM's mailbox: what tells the host which game it runs.</summary>
public sealed record AIMailboxHeader(byte Magic, byte ProtocolVersion, ushort BuildId)
{
    /// <summary>The header in <paramref name="mailbox"/>, the bytes of the mailbox <paramref name="protocol"/> lays out.</summary>
    public static AIMailboxHeader Read(AIProtocolManifest protocol, ReadOnlySpan<byte> mailbox)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        return Read(protocol, mailbox, protocol.MailboxAddress, protocol.MailboxSize);
    }

    /// <summary>The header of the mailbox <paramref name="protocol"/> lays out, read alone from <paramref name="memory"/>.</summary>
    public static async Task<AIMailboxHeader> ReadAsync(
        AIProtocolManifest protocol,
        IEmulatorMemoryTransport memory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(memory);
        var fields = protocol.Fields;
        var start = Math.Min(fields.Magic, Math.Min(fields.ProtocolVersion, fields.BuildId));
        var length = Math.Max(fields.Magic + 1, Math.Max(fields.ProtocolVersion + 1, fields.BuildId + 2)) - start;
        var bytes = await memory.ReadRamAsync((ushort)start, length, cancellationToken).ConfigureAwait(false);
        return Read(protocol, bytes, start, length);
    }

    // The header in bytes read from start, expected to be length long.
    private static AIMailboxHeader Read(AIProtocolManifest protocol, ReadOnlySpan<byte> bytes, int start, int length)
    {
        if (bytes.Length < length)
        {
            throw new AITransportException($"Mailbox read returned {bytes.Length} byte(s), expected {length}.");
        }

        var fields = protocol.Fields;
        return new AIMailboxHeader(
            bytes[fields.Magic - start],
            bytes[fields.ProtocolVersion - start],
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(fields.BuildId - start, 2)));
    }

    public bool Matches(AIProtocolManifest protocol) => Mismatch(protocol) is null;

    /// <summary>The first field of this header that is not the one <paramref name="protocol"/> expects, or null when none is.</summary>
    public AIProtocolException? Mismatch(AIProtocolManifest protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        if (Magic != protocol.Magic)
        {
            return new AIProtocolException(
                AIProtocolMismatchKind.MagicMismatch,
                $"ROM mailbox magic mismatch: expected 0x{protocol.Magic:X2}, read 0x{Magic:X2}.");
        }

        if (ProtocolVersion != protocol.ProtocolVersion)
        {
            return new AIProtocolException(
                AIProtocolMismatchKind.ProtocolVersionMismatch,
                $"ROM mailbox protocolVersion mismatch: expected {protocol.ProtocolVersion}, read {ProtocolVersion}.");
        }

        if (BuildId != protocol.BuildId)
        {
            return new AIProtocolException(
                AIProtocolMismatchKind.BuildIdMismatch,
                $"ROM mailbox buildId mismatch: manifest expects 0x{protocol.BuildId:X4}, live ROM reports 0x{BuildId:X4}.");
        }

        return null;
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{{magic=0x{Magic:X2}, version={ProtocolVersion}, buildId=0x{BuildId:X4}}}");
}

/// <summary>
/// A read of a bundle's mailbox header on a console, through <paramref name="Memory"/>: the <paramref name="Header"/> read,
/// or the transport's <paramref name="Error"/>.
/// </summary>
public sealed record AIHeaderRead(AIGameBundle Bundle, AIGameMemory Memory, AIMailboxHeader? Header, string? Error)
{
    public bool Matches => Header?.Matches(Bundle.Manifest.Protocol) == true;

    public override string ToString()
    {
        var protocol = Bundle.Manifest.Protocol;
        var read = Header is { } header ? $"read {header}" : $"could not read it ({Error})";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"'{Bundle.Name}' expects {new AIMailboxHeader(protocol.Magic, protocol.ProtocolVersion, protocol.BuildId)} at 0x{protocol.MailboxAddress:X4} ({Memory.Addressing} addressing): {read}");
    }
}

/// <summary>
/// What <see cref="AIGameCatalog.RecognizeAsync"/> read: <see cref="Match"/>, the read of the one bundle whose header the
/// console holds, or none, when the console runs a game of no bundle, none yet, or cannot be read.
/// </summary>
public sealed record AIRecognition(IReadOnlyList<AIHeaderRead> Reads)
{
    public AIHeaderRead? Match => Reads.Where(read => read.Matches).ToList() is [var one] ? one : null;

    public override string ToString() => Reads.Count(read => read.Matches) switch
    {
        0 when Reads.Count == 0 => "No game of the catalog runs on the console: the catalog holds no game.",
        0 => $"No game of the catalog runs on the console: {string.Join("; ", Reads)}.",
        1 => $"The console runs '{Match!.Bundle.Name}'.",
        _ => $"The console holds the header of several games of the catalog: {string.Join("; ", Reads.Where(read => read.Matches))}.",
    };
}
