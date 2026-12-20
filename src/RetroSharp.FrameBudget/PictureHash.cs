namespace RetroSharp.FrameBudget;

/// <summary>A 64-bit FNV-1a hash of what the player sees: video memory, sprites and scroll.</summary>
internal struct PictureHash
{
    private ulong value = 14695981039346656037;

    public PictureHash()
    {
    }

    internal readonly ulong Value => value;

    internal void Add(byte data)
    {
        value ^= data;
        value *= 1099511628211;
    }

    internal void Add(ReadOnlySpan<byte> data)
    {
        foreach (var item in data)
        {
            Add(item);
        }
    }
}
