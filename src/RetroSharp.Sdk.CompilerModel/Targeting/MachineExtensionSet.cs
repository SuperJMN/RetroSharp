namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

/// <summary>Base contract for a library-neutral target machine-lowering extension.</summary>
public interface IMachineExtension
{
    string Id { get; }

    /// <summary>
    /// Estimated bytes this extension emits inline at each call site of a named intrinsic or plugin operation,
    /// for shared-body sizing (#3486). Empty when every operation lowers to a small call or a few instructions.
    /// </summary>
    IReadOnlyDictionary<string, int> InlineIntrinsicBytes => EmptyInlineIntrinsicBytes;

    private static readonly IReadOnlyDictionary<string, int> EmptyInlineIntrinsicBytes =
        new Dictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>Immutable ordered collection of library-neutral machine extensions with unique IDs.</summary>
public sealed class MachineExtensionSet<TExtension>
    where TExtension : class, IMachineExtension
{
    public static MachineExtensionSet<TExtension> Empty { get; } = new([]);

    public MachineExtensionSet(IEnumerable<TExtension> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        var list = extensions.ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var extension in list)
        {
            ArgumentNullException.ThrowIfNull(extension);
            ArgumentException.ThrowIfNullOrWhiteSpace(extension.Id);
            if (!ids.Add(extension.Id))
            {
                throw new ArgumentException($"Machine extension '{extension.Id}' is registered more than once.", nameof(extensions));
            }
        }

        Extensions = list;
    }

    public IReadOnlyList<TExtension> Extensions { get; }

    public bool IsEmpty => Extensions.Count == 0;

    /// <summary>
    /// Merges the per-intrinsic inline byte estimates declared by every registered extension, taking the largest
    /// estimate when more than one extension reports the same intrinsic name.
    /// </summary>
    public IReadOnlyDictionary<string, int> InlineIntrinsicBytes()
    {
        Dictionary<string, int>? merged = null;
        foreach (var extension in Extensions)
        {
            foreach (var (name, bytes) in extension.InlineIntrinsicBytes)
            {
                merged ??= new Dictionary<string, int>(StringComparer.Ordinal);
                merged[name] = merged.TryGetValue(name, out var existing) ? Math.Max(existing, bytes) : bytes;
            }
        }

        return merged ?? EmptyInlineIntrinsicBytes;
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyInlineIntrinsicBytes =
        new Dictionary<string, int>(StringComparer.Ordinal);

    public MachineExtensionSet<TExtension> With(TExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        return new MachineExtensionSet<TExtension>([.. Extensions, extension]);
    }

    /// <summary>
    /// Queries every registered extension for a single-owner capability and returns the sole non-null answer,
    /// throwing <see cref="InternalCompilerError"/> when more than one extension answers.
    /// </summary>
    public TResult? SelectSingleOrDefault<TResult>(Func<TExtension, TResult?> selector, string capability)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);

        var found = false;
        TResult? selected = default;
        string? ownerId = null;
        foreach (var extension in Extensions)
        {
            var candidate = selector(extension);
            if (candidate is null)
            {
                continue;
            }

            if (found)
            {
                throw new InternalCompilerError(
                    $"More than one machine extension provides {capability}: '{ownerId}' and '{extension.Id}'.");
            }

            found = true;
            selected = candidate;
            ownerId = extension.Id;
        }

        return selected;
    }

    /// <summary>
    /// Collects linked library storage published by each extension and merges <paramref name="extraStorage"/>,
    /// throwing <see cref="InternalCompilerError"/> when any key is published more than once.
    /// </summary>
    public IReadOnlyDictionary<string, SdkPluginLinkedStorage> PublishStorage(
        Func<TExtension, IReadOnlyDictionary<string, SdkPluginLinkedStorage>> publisher,
        IEnumerable<KeyValuePair<string, SdkPluginLinkedStorage>>? extraStorage = null)
    {
        ArgumentNullException.ThrowIfNull(publisher);

        var published = new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);
        foreach (var extension in Extensions)
        {
            foreach (var (name, storage) in publisher(extension))
            {
                if (!published.TryAdd(name, storage))
                {
                    throw new InternalCompilerError($"Duplicate published library storage '{name}'.");
                }
            }
        }

        if (extraStorage is not null)
        {
            foreach (var (name, storage) in extraStorage)
            {
                if (!published.TryAdd(name, storage))
                {
                    throw new InternalCompilerError($"Duplicate published library storage '{name}'.");
                }
            }
        }

        return published;
    }
}
