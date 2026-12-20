namespace RetroSharp.Sdk.CompilerModel;

using System.Runtime.CompilerServices;
using RetroSharp.Core;

/// <summary>What a library's RAM block is called in the reports and the errors, and the power of two its first byte is aligned to.</summary>
public interface IRamBlock
{
    static abstract string Name { get; }

    static virtual int Alignment => 1;
}

/// <summary>
/// A RAM block a library reserves from a target, declared once by a class that derives from this one: each
/// <see cref="RamField"/> property takes its bytes from <paramref name="fields"/> in its initializer, and C# runs a class's
/// initializers in the order of its text, so that order is the block's layout, as a C struct's is.
/// </summary>
public abstract class RamBlock(RamBlockFields fields)
{
    public ushort Start => fields.Start;

    public int Length => fields.Bytes;
}

/// <summary>The fields of the block <paramref name="block"/> names, one after the other, and the place a target gave the block.</summary>
public sealed class RamBlockFields(string block)
{
    private readonly Dictionary<string, (int Next, int End)> bytesOf = new(StringComparer.Ordinal);
    private readonly List<RamBlockSymbol> symbols = [];
    private ushort? start;

    public int Bytes { get; private set; }

    public IReadOnlyList<RamBlockSymbol> Symbols => symbols;

    internal ushort Start => start ?? throw new InternalCompilerError($"RAM block '{block}' was read before a target placed it.");

    public void Place(ushort address) => start = address;

    /// <summary>
    /// The next <paramref name="bytes"/> bytes, published as the symbol <c>symbolOwner.name</c> when it has an owner. A
    /// field the program has no use for takes none, and reading it throws. One <paramref name="over"/> another field of the
    /// block shares that field's bytes from its first, after those that already do.
    /// </summary>
    public RamField Field(int bytes, string? symbolOwner = null, bool used = true, string? over = null, [CallerMemberName] string name = "")
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (!used)
        {
            return new RamField(this, name, null);
        }

        var offset = over is null ? Bytes : bytesOf[over].Next;
        var end = offset + bytes;
        if (over is null)
        {
            Bytes = end;
        }
        else if (end > bytesOf[over].End)
        {
            throw new InternalCompilerError($"RAM block field '{block}.{name}' ends past '{over}', whose bytes it shares.");
        }
        else
        {
            bytesOf[over] = (end, bytesOf[over].End);
        }

        bytesOf.Add(name, (offset, end));
        if (symbolOwner is not null)
        {
            symbols.Add(new RamBlockSymbol($"{symbolOwner}.{name}", offset));
        }

        return new RamField(this, name, offset);
    }

    internal ushort AddressOf(string name, int? offset) =>
        offset is { } bytes
            ? checked((ushort)(Start + bytes))
            : throw new InternalCompilerError($"RAM block field '{block}.{name}' was read without being reserved for this program.");
}

/// <summary>A field of a library's RAM block, which reads as the address of its first byte once a target placed the block.</summary>
public readonly struct RamField
{
    private readonly RamBlockFields block;
    private readonly string name;
    private readonly int? offset;

    internal RamField(RamBlockFields block, string name, int? offset) =>
        (this.block, this.name, this.offset) = (block, name, offset);

    public static implicit operator ushort(RamField field) => field.block.AddressOf(field.name, field.offset);
}

public static class RamBlocks
{
    /// <summary>The block, for code that only runs in a program that reserved it.</summary>
    public static T Required<T>(this T? block)
        where T : RamBlock, IRamBlock =>
        block ?? throw new InternalCompilerError($"RAM block '{T.Name}' was read without being reserved for this program.");
}
