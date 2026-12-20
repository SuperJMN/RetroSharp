namespace RetroSharp.AI.Host.Tests;

using System.Buffers.Binary;

/// <summary>Recorded write operation captured by <see cref="InMemoryEmulatorTransport"/>.</summary>
public sealed record MemoryWriteRecord(ushort Address, byte[] Data);

/// <summary>
/// Deterministic 64 KiB in-memory RAM transport for fast unit and integration testing without launching an emulator; as a
/// console's connection, it gives every game this RAM, by bus addresses.
/// </summary>
public sealed class InMemoryEmulatorTransport : IEmulatorMemoryTransport, IEmulatorConnection
{
    private readonly byte[] memory = new byte[65536];
    private readonly List<MemoryWriteRecord> writes = [];
    private readonly object sync = new();
    private int readCallCount;

    public string PingVersion { get; set; } = "in-memory-1.0";

    // The bus reads that fail next, as a console that does not answer in time fails them.
    public int FailingBusReads { get; set; }

    public IReadOnlyList<MemoryWriteRecord> Writes
    {
        get
        {
            lock (sync)
            {
                return [.. writes];
            }
        }
    }

    public int ReadCallCount
    {
        get
        {
            lock (sync)
            {
                return readCallCount;
            }
        }
    }

    public void ClearWrites()
    {
        lock (sync)
        {
            writes.Clear();
        }
    }

    public void ResetReadCount()
    {
        lock (sync)
        {
            readCallCount = 0;
        }
    }

    public byte ReadByte(ushort address)
    {
        lock (sync)
        {
            return memory[address];
        }
    }

    public void WriteByte(ushort address, byte value)
    {
        lock (sync)
        {
            memory[address] = value;
        }
    }

    public ushort ReadUInt16(ushort address)
    {
        lock (sync)
        {
            if (address + 2 > memory.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(address), "16-bit read exceeds 64 KiB address space.");
            }

            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(address, 2));
        }
    }

    public void WriteUInt16(ushort address, ushort value)
    {
        lock (sync)
        {
            if (address + 2 > memory.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(address), "16-bit write exceeds 64 KiB address space.");
            }

            BinaryPrimitives.WriteUInt16LittleEndian(memory.AsSpan(address, 2), value);
        }
    }

    public byte[] ReadBytes(ushort address, int length)
    {
        ValidateRange(address, length);
        lock (sync)
        {
            return memory.AsSpan(address, length).ToArray();
        }
    }

    public void WriteBytes(ushort address, ReadOnlySpan<byte> data)
    {
        ValidateRange(address, data.Length);
        lock (sync)
        {
            data.CopyTo(memory.AsSpan(address, data.Length));
        }
    }

    public byte[] SaveSnapshot()
    {
        lock (sync)
        {
            return memory.ToArray();
        }
    }

    public void RestoreSnapshot(ReadOnlySpan<byte> snapshot)
    {
        if (snapshot.Length != memory.Length)
        {
            throw new ArgumentException($"Snapshot must be exactly {memory.Length} bytes.", nameof(snapshot));
        }

        lock (sync)
        {
            snapshot.CopyTo(memory);
        }
    }

    public Task<string> PingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(PingVersion);
    }

    public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRange(cpuAddress, length);
        lock (sync)
        {
            readCallCount++;
            return Task.FromResult(memory.AsSpan(cpuAddress, length).ToArray());
        }
    }

    public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRange(cpuAddress, data.Length);
        lock (sync)
        {
            var copy = data.ToArray();
            copy.CopyTo(memory, cpuAddress);
            writes.Add(new MemoryWriteRecord(cpuAddress, copy));
        }

        return Task.CompletedTask;
    }

    /// <summary>The ranges of its 64 KiB, as a console that maps its whole bus gives them.</summary>
    public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailingBusReads > 0)
        {
            FailingBusReads--;
            throw new TimeoutException("The console did not answer the bus read.");
        }

        return Task.FromResult(AIBusRead.Given([.. ranges.Select(range => ReadBytes(range.Start, range.Length))]));
    }

    public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest) => [new("bus", this)];

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static void ValidateRange(ushort address, int length)
    {
        if (length < 0 || address + length > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(length), $"RAM range [0x{address:X4}, +{length}) exceeds 16-bit address space.");
        }
    }
}
