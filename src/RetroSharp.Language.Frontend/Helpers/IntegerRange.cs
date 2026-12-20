namespace RetroSharp.Language.Frontend;

internal static class IntegerRange
{
    // The values a u8, i8, u16 or i16 holds.
    public static bool TryGet(string type, out int min, out int max)
    {
        switch (type)
        {
            case "u8":
                min = byte.MinValue;
                max = byte.MaxValue;
                return true;
            case "i8":
                min = sbyte.MinValue;
                max = sbyte.MaxValue;
                return true;
            case "u16":
                min = ushort.MinValue;
                max = ushort.MaxValue;
                return true;
            case "i16":
                min = short.MinValue;
                max = short.MaxValue;
                return true;
            default:
                min = 0;
                max = 0;
                return false;
        }
    }

    // Whether a u8, i8, u16 or i16 holds every value from min to max.
    public static bool Holds(string type, long min, long max) =>
        TryGet(type, out var low, out var high) && min >= low && max <= high;
}
