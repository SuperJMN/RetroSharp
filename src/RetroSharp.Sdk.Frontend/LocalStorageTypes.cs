namespace RetroSharp.Sdk;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>
/// How a local of a type is stored, the same on every backend: the built-in scalars and the enums fit a
/// byte or a word, and only i16 and u16 take the word.
/// </summary>
internal static class LocalStorageTypes
{
    public static bool IsByteBackedType(string type) => LanguageFrontend.IsScalarType(type);

    public static bool IsByteBackedLocalType(string type, IReadOnlyDictionary<string, EnumSyntax> enums) =>
        IsByteBackedType(type) || enums.ContainsKey(type);

    public static bool IsWordBackedType(string type) => type is "i16" or "u16";

    public static int StorageSize(string type) => IsWordBackedType(type) ? 2 : 1;
}
