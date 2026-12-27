namespace RetroSharp.Architecture.Tests;

using RetroSharp.Cli;
using Xunit;

/// <summary>
/// The targets the CLI builds for, taken from <see cref="SupportedTargets"/>, so that a test that covers every target
/// covers a new one without being edited.
/// </summary>
internal static class RegisteredTargets
{
    /// <summary>Every target id, in ordinal order.</summary>
    public static IReadOnlyList<string> SortedIds { get; } = SupportedTargets.Ids.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Every target id, as theory data.</summary>
    public static TheoryData<string> Ids => new(SupportedTargets.Ids);

    public static IReadOnlyList<string> FullPortable2D { get; } = SortedIds.Where(id => id != "md").ToArray();
    public static TheoryData<string> AudioTargets => new(FullPortable2D);

    /// <summary>Asserts that <paramref name="targetIds"/> names every supported target exactly once.</summary>
    public static void AssertEveryTargetHas(IEnumerable<string> targetIds, string what)
    {
        var actual = targetIds.Order(StringComparer.Ordinal).ToArray();
        Assert.True(
            SortedIds.SequenceEqual(actual),
            $"{what} must exist once for every supported target ({string.Join(", ", SortedIds)}) but exists for " +
            $"[{string.Join(", ", actual)}]. A target added to SupportedTargets needs it too.");
    }
}
