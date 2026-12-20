namespace RetroSharp.Architecture.Tests;

/// <summary>
/// Counts that may only go down, each held by a line of a baseline file: a count above its line fails with what to do
/// instead, and one below it fails until the change writes the drop into the file, so a known case never spreads.
/// </summary>
internal static class Ratchet
{
    /// <summary>
    /// What differs between the baseline's counts and the actual ones, one sentence per key, in the order of
    /// <paramref name="describe"/>; a key missing from either side counts 0 there.
    /// </summary>
    public static string[] Drift<TKey>(IReadOnlyDictionary<TKey, int> expected, IReadOnlyDictionary<TKey, int> actual, string baseline,
        Func<TKey, string> describe, Func<TKey, string> fix) where TKey : notnull =>
        expected.Keys.Union(actual.Keys).OrderBy(describe, StringComparer.Ordinal)
            .Select(key => (Key: key, Was: expected.GetValueOrDefault(key), Is: actual.GetValueOrDefault(key)))
            .Where(item => item.Was != item.Is)
            .Select(item => item.Is > item.Was
                ? $"{describe(item.Key)}: {item.Is}, {baseline} {item.Was}; {fix(item.Key)}."
                : item.Is == 0
                    ? $"{describe(item.Key)}: none left, {baseline} {item.Was}; remove its line."
                    : $"{describe(item.Key)}: {item.Is}, {baseline} {item.Was}; lower its line to {item.Is}.")
            .ToArray();
}
