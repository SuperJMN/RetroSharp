namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;

/// <summary>
/// A test program as a project with namespaceMode "physical": main.rcs and the files beside it, under the Game namespace.
/// </summary>
internal static class PhysicalSource
{
    public static SdkProjectSources Compose(string directory, string main, params (string Path, string Source)[] others) =>
        SdkProjectSources.InNamespaces(
            [new PhysicalNamespaceSourceFile(Path.Combine(directory, "src", "main.rcs"), main),
                .. others.Select(file => new PhysicalNamespaceSourceFile(Path.Combine(directory, "src", file.Path), file.Source))],
            "Game",
            Path.Combine(directory, "src"));
}
