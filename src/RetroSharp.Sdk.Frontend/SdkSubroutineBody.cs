namespace RetroSharp.Sdk;

/// <summary>What every target names alike of a body it emits once (<see cref="RetroSharp.Language.Frontend.SharedBody"/>).</summary>
public static class SdkSubroutineBody
{
    /// <summary>The label of the body named <paramref name="body"/>, on every target.</summary>
    public static string Label(string body) => $"user_fn_{body}";
}
