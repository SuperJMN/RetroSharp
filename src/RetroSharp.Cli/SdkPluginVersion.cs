namespace RetroSharp.Cli;

using System.Text.RegularExpressions;

/// <summary>Compares declared inclusive compiler bounds; does not resolve package versions.</summary>
internal sealed record SdkPluginVersion(int Major, int Minor, int Patch, string[] Prerelease)
    : IComparable<SdkPluginVersion>
{
    internal static SdkPluginVersion Parse(string value)
    {
        var match = Regex.Match(value,
            @"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
            RegexOptions.CultureInvariant);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor) ||
            !int.TryParse(match.Groups[3].Value, out var patch))
        {
            throw new FormatException($"'{value}' must be a semantic version (major.minor.patch[-prerelease]).");
        }

        var prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        if (prerelease.Any(part => part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit)))
        {
            throw new FormatException($"'{value}' has a numeric prerelease identifier with a leading zero.");
        }

        return new SdkPluginVersion(major, minor, patch, prerelease);
    }

    public int CompareTo(SdkPluginVersion? other)
    {
        if (other is null) return 1;
        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0) return core;
        if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
            return (Prerelease.Length == 0).CompareTo(other.Prerelease.Length == 0);
        for (var i = 0; i < Math.Min(Prerelease.Length, other.Prerelease.Length); i++)
        {
            var left = Prerelease[i];
            var right = other.Prerelease[i];
            var leftNumeric = left.All(char.IsAsciiDigit);
            var rightNumeric = right.All(char.IsAsciiDigit);
            var result = leftNumeric && rightNumeric
                ? left.Length.CompareTo(right.Length)
                : rightNumeric.CompareTo(leftNumeric);
            if (result == 0) result = string.CompareOrdinal(left, right);
            if (result != 0) return result;
        }

        return Prerelease.Length.CompareTo(other.Prerelease.Length);
    }
}
