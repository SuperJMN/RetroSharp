namespace RetroSharp.TestSupport;

using System.Collections.Concurrent;
using System.Security.Cryptography;
using RetroSharp.Core;

/// <summary>
/// The builds several tests of a process ask for, each compiled once (#457). A build is shared between callers that give
/// the same key, which names every input but the files, while each file the build read holds what it held then and each
/// directory it read from, or resolved its assets in, holds the same names: a variant that appears beside an asset
/// changes the build without being read. A build that fails is not kept. <paramref name="capacity"/> bounds the builds
/// kept, the newest ones, for those that take much memory.
/// </summary>
internal sealed class SharedBuilds<T>(int capacity = int.MaxValue)
{
    private readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> kept = new();

    public T Get(string key, string? baseDirectory, Func<T> build)
    {
        var slot = slots.GetOrAdd(key, _ => new Slot());
        lock (slot)
        {
            if (slot.Inputs is { } inputs && inputs.All(input => Stamp(input.Key) == input.Value))
            {
                return slot.Build;
            }

            using var reads = InputFiles.Record();
            slot.Build = build();
            if (slot.Inputs is null)
            {
                kept.Enqueue(key);
                if (kept.Count > capacity && kept.TryDequeue(out var oldest))
                {
                    slots.TryRemove(oldest, out _);
                }
            }

            slot.Inputs = reads.Paths.Concat(reads.Paths.Select(path => Path.GetDirectoryName(path)!)).Append(Path.GetFullPath(baseDirectory ?? "."))
                .Distinct().ToDictionary(path => path, Stamp);
            return slot.Build;
        }
    }

    // Read as the compiler reads, so that a build that takes this one notes its files as its own.
    private static string? Stamp(string path) =>
        Directory.Exists(path) ? string.Join('/', Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
        : File.Exists(path) ? Convert.ToHexString(SHA256.HashData(InputFiles.ReadAllBytes(path)))
        : null;

    private sealed class Slot
    {
        public T Build { get; set; } = default!;

        public Dictionary<string, string?>? Inputs { get; set; }
    }
}
