namespace RetroSharp.Sdk.Portable2D;

/// <summary>Wording the SDK plans' diagnostics share.</summary>
internal static class DiagnosticText
{
    /// <summary><paramref name="count"/> of <paramref name="noun"/>, singular for one: "1 tile", "4 tiles".</summary>
    internal static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
