namespace RetroSharp.Cli;

using System.Reflection;
using System.Runtime.Loader;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// Loads one explicitly named, trusted SDK plugin into a process-lifetime private load context.
/// </summary>
internal static class SdkPluginAssemblyLoader
{
    internal static SdkPluginDescriptor LoadDescriptor(string suppliedPath) =>
        LoadDescriptor(suppliedPath, SdkPluginPackage.Open(suppliedPath));

    internal static SdkPluginDescriptor LoadDescriptor(string suppliedPath, SdkPluginPackage package)
    {
        var inspected = SdkPluginPreflight.Inspect(package);
        // Load the inspected bytes, not a second read of a replaceable path.
        var context = new SdkPluginLoadContext(package, inspected.PrivateImages);
        using var stream = new MemoryStream(inspected.EntryImage, writable: false);
        var descriptor = Load(suppliedPath, package, () => context.LoadFromStream(stream));
        package.ValidateDescriptor(descriptor);
        return descriptor;
    }

    // Only the host-composed bundle uses this route. External registrations always require metadata.
    internal static SdkPluginDescriptor LoadBundledDescriptor()
    {
        var path = SdkRegistryResolver.HostPortable2DPluginPath();
        if (!File.Exists(path))
            throw ResourceFiles.Error(path, DiagnosticCodes.SdkFileNotFound,
                $"The CLI bundled Portable2D SDK plugin was not found at '{path}'. " +
                "Reinstall the RetroSharp CLI, or use --no-default-libraries to opt out of Portable2D.");

        var descriptor = Load(path, null, () => AssemblyLoadContext.Default.LoadFromAssemblyPath(path));
        if (descriptor.RequiredCompilerAbi != SdkPluginDescriptor.StaticCompilerAbi)
            throw ResourceFiles.Error(path, DiagnosticCodes.SdkPackageContentRejected,
                $"SDK plugin '{descriptor.Id}' loaded from path '{path}' requires compiler ABI " +
                $"'{descriptor.RequiredCompilerAbi}', but this compiler supports '{SdkPluginDescriptor.StaticCompilerAbi}'. " +
                "Reinstall a compatible compiler bundle.");
        return descriptor;
    }

    private static SdkPluginDescriptor Load(string suppliedPath, SdkPluginPackage? package, Func<Assembly> load)
    {
        CompilerDiagnosticException Failure(string reason, string field, Exception? inner = null) =>
            package is null
                ? Diagnostics.Error(ResourceFiles.Whole(suppliedPath), DiagnosticCodes.SdkPackageContentRejected,
                    $"{reason} Reinstall the RetroSharp CLI.", inner)
                : package.Error(reason, package.Metadata.At("plugin", field), inner: inner);

        Type[] types;
        try
        {
            types = load().GetTypes();
        }
        catch (Exception exception) when (exception is not (InternalCompilerError or CompilerDiagnosticException))
        {
            throw Failure($"SDK plugin path '{suppliedPath}' could not be loaded or inspected for entry points.", "assembly", exception);
        }

        var entryPoints = types
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                type.IsVisible &&
                !type.ContainsGenericParameters &&
                typeof(ISdkPluginEntryPoint).IsAssignableFrom(type) &&
                type.GetConstructor(Type.EmptyTypes) is not null)
            .ToArray();
        if (entryPoints.Length != 1)
        {
            throw Failure($"SDK plugin path '{suppliedPath}' must contain exactly one public, concrete " +
                $"{nameof(ISdkPluginEntryPoint)} type with a public parameterless constructor; found {entryPoints.Length}.", "entryPoint");
        }

        var type = entryPoints[0];
        var who = $"SDK plugin '{package?.PackageId ?? RetroSharp.Sdk.Bundle.BundledSdk.PluginId}' entry point '{type.FullName}' from path '{suppliedPath}'";
        ISdkPluginEntryPoint entryPoint;
        try
        {
            entryPoint = (ISdkPluginEntryPoint)Activator.CreateInstance(type)!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is SdkPluginContractException contract)
        {
            throw new InternalCompilerError($"{who} broke the plugin API's contract: {contract.Message}");
        }
        catch (Exception exception) when (exception is not (InternalCompilerError or CompilerDiagnosticException))
        {
            throw Failure($"{who} could not be constructed.", "entryPoint", exception);
        }

        try
        {
            return SdkPluginHooks.Contract(who, entryPoint.CreateDescriptor)
                ?? throw new InternalCompilerError($"{who} returned no descriptor.");
        }
        catch (Exception exception) when (exception is not (InternalCompilerError or CompilerDiagnosticException))
        {
            throw Failure($"{who} failed to create a descriptor.", "entryPoint", exception);
        }
    }

    private sealed class SdkPluginLoadContext(
        SdkPluginPackage package, IReadOnlyDictionary<string, SdkPluginPreflight.PrivateImage> privateImages)
        : AssemblyLoadContext($"RetroSharp SDK plugin {package.PackageId} {Guid.NewGuid():N}", isCollectible: false)
    {
        private readonly string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

        protected override Assembly Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name!;
            if (name == typeof(ISdkPluginEntryPoint).Assembly.GetName().Name)
                return typeof(ISdkPluginEntryPoint).Assembly;
            if (File.Exists(Path.Combine(runtimeDirectory, name + ".dll")))
                return Default.LoadFromAssemblyName(assemblyName);
            if (privateImages.TryGetValue(name, out var image))
            {
                using var stream = new MemoryStream(image.Bytes, writable: false);
                return LoadFromStream(stream);
            }
            throw package.Error($"Private dependency '{assemblyName.FullName}' is outside the declared closure. Restore and declare its managed DLL; host assemblies are not a fallback.", package.Metadata.At("plugin", "dependencies"));
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
            throw package.Error($"Native dependency '{unmanagedDllName}' is unsupported. Use a managed-only plugin dependency.", package.Metadata.At("plugin", "assembly"));
    }
}
