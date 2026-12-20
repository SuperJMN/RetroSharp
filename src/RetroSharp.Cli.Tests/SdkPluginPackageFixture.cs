namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using System.Reflection;
using RetroSharp.Sdk.Plugin;

internal static class SdkPluginPackageFixture
{
    private static readonly Lazy<string> Portable2DPackage = new(() => Stage(AppContext.BaseDirectory,
        typeof(RetroSharp.Sdk.Plugins.Portable2D.Portable2DPlugin).Assembly.Location,
        "RetroSharp.Portable2D", "1.0.0", "RetroSharp.Sdk.Plugins.Portable2D.Portable2DPluginEntryPoint"));

    internal static string Portable2DPath => Portable2DPackage.Value;

    /// <summary>
    /// Stages a local sdk-plugin package manifest in <paramref name="workspace"/> for an in-repo plugin project
    /// whose assembly is already present in <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    internal static string StageFromProject(string workspace, string pluginProjectRelativePath)
    {
        var projectPath = TestRepository.File(pluginProjectRelativePath);
        var projectDir = Path.GetDirectoryName(projectPath)!;
        var descriptorPath = Path.Combine(projectDir, "retrosharp-package.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(descriptorPath));
        var root = doc.RootElement;
        var id = root.GetProperty("packageId").GetString()!;
        var version = root.GetProperty("version").GetString()!;
        var entryPoint = root.GetProperty("plugin").GetProperty("entryPoint").GetString()!;
        var assemblyName = Path.GetFileNameWithoutExtension(projectPath) + ".dll";
        var assemblyPath = Path.Combine(AppContext.BaseDirectory, assemblyName);
        if (!File.Exists(assemblyPath))
        {
            throw new FileNotFoundException($"Plugin assembly '{assemblyName}' was not found in '{AppContext.BaseDirectory}'.", assemblyPath);
        }

        return Stage(workspace, assemblyPath, id, version, entryPoint);
    }

    internal static string Stage(string workspace, string assemblyPath, string id, string version, string entryPoint)
    {
        var root = Path.Combine(workspace, "packages", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var copy = Path.Combine(root, Path.GetFileName(assemblyPath));
        File.Copy(assemblyPath, copy);
        File.WriteAllText(Path.Combine(root, "retrosharp-package.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            packageId = id,
            version,
            kind = "sdk-plugin",
            libraryManifest = "retrosharp/retrosharp-library.json",
            plugin = new
            {
                assembly = Path.GetFileName(copy),
                requiredContractVersion = typeof(ISdkPluginEntryPoint).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0],
                requiredCompilerAbi = SdkPluginDescriptor.StaticCompilerAbi,
                targetFramework = "net10.0",
                entryPoint,
                dependencies = Array.Empty<string>(),
            },
        }));
        return copy;
    }
}
