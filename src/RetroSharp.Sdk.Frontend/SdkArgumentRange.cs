namespace RetroSharp.Sdk;

using RetroSharp.Core;

/// <summary>The range check of a value in the author's call, parser-free so the targets' materializers use it too.</summary>
public static class SdkArgumentRange
{
    /// <summary>
    /// The value when it is in range, otherwise an error at <paramref name="at"/>; a target check names the
    /// <paramref name="target"/> and, when given, says what the value is there (<paramref name="meaning"/>), as
    /// <c>must be a shade from 0 to 3 on Game Boy</c>.
    /// </summary>
    public static int Checked(int value, int min, int max, string context, SourceSpan at, string? target = null, string? meaning = null)
    {
        if (value < min || value > max)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkArgumentOutOfRange, $"{context} must be {meaning ?? $"between {min} and {max}"}{(target is null ? string.Empty : $" on {target}")}.");
        }

        return value;
    }
}
