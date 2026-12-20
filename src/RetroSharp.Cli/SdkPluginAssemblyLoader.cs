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
    internal static SdkPluginDescriptor LoadDescriptor(string suppliedPath)
    {
        var assemblyPath = ResolveAssemblyPath(suppliedPath);
        EnsureReadable(suppliedPath, assemblyPath);
        var manifestPath = SdkPluginPackage.FindManifest(assemblyPath);
        if (manifestPath is null)
        {
            throw new InvalidOperationException($"SDK plugin path '{suppliedPath}' requires declarative metadata. " +
                $"Supply retrosharp-package.json beside the DLL or select the package manifest explicitly. " +
                $"Declare the required contract version (host provides '{SdkPluginPackage.HostContractVersion}') and rebuild a compatible package.");
        }

        var package = SdkPluginPackage.Read(manifestPath,
            assemblyPath == manifestPath ? null : assemblyPath);
        var inspected = SdkPluginPreflight.Inspect(package);
        try
        {
            // Load the inspected bytes, not a second read of a replaceable path.
            var context = new SdkPluginLoadContext(package, inspected.PrivateImages);
            using var stream = new MemoryStream(inspected.EntryImage, writable: false);
            var packagedAssembly = context.LoadFromStream(stream);
            var packagedType = FindEntryPointType(suppliedPath, packagedAssembly);
            var packagedEntryPoint = CreateEntryPoint(suppliedPath, packagedType);
            var packagedDescriptor = CreateDescriptor(suppliedPath, packagedType, packagedEntryPoint);
            package.ValidateDescriptor(packagedDescriptor);
            return packagedDescriptor;
        }
        catch (Exception exception) when (exception is not InternalCompilerError)
        {
            throw package.Error($"Loading or descriptor validation failed after successful preflight: {exception.Message} " +
                "Check the declared private closure and rebuild the package.", exception);
        }
    }

    // Only the host-composed bundle uses this route. External registrations always require metadata.
    internal static SdkPluginDescriptor LoadBundledDescriptor()
    {
        var suppliedPath = SdkRegistryResolver.HostPortable2DPluginPath();
        var assemblyPath = ResolveAssemblyPath(suppliedPath);
        var assembly = LoadAssembly(suppliedPath, assemblyPath);
        var entryPointType = FindEntryPointType(suppliedPath, assembly);
        var entryPoint = CreateEntryPoint(suppliedPath, entryPointType);
        var descriptor = CreateDescriptor(suppliedPath, entryPointType, entryPoint);
        ValidateCompilerAbi(suppliedPath, descriptor);
        return descriptor;
    }

    private static string ResolveAssemblyPath(string suppliedPath)
    {
        string assemblyPath;
        try
        {
            assemblyPath = Path.GetFullPath(suppliedPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            throw new InvalidOperationException($"SDK plugin path '{suppliedPath}' is invalid.");
        }

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(assemblyPath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException($"SDK plugin path '{suppliedPath}' does not exist.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException($"SDK plugin path '{suppliedPath}' could not be read.");
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            throw new InvalidOperationException(
                $"SDK plugin path '{suppliedPath}' is a directory; expected a managed assembly file.");
        }

        return assemblyPath;
    }

    private static void EnsureReadable(string suppliedPath, string assemblyPath)
    {
        try
        {
            using var stream = RetroSharp.Core.InputFiles.OpenRead(assemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"SDK plugin path '{suppliedPath}' could not be read.");
        }
    }

    private static Assembly LoadAssembly(string suppliedPath, string assemblyPath)
    {
        try
        {
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
        }
        catch (BadImageFormatException)
        {
            throw new InvalidOperationException(
                $"SDK plugin path '{suppliedPath}' is not a valid managed assembly.");
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"SDK plugin path '{suppliedPath}' could not be loaded as a managed assembly.", exception);
        }
    }

    private static Type FindEntryPointType(string suppliedPath, Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"SDK plugin path '{suppliedPath}' could not be inspected for SDK plugin entry points.", exception);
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
            throw new InvalidOperationException(
                $"SDK plugin path '{suppliedPath}' must contain exactly one public, concrete " +
                $"{nameof(ISdkPluginEntryPoint)} type with a public parameterless constructor; found {entryPoints.Length}.");
        }

        return entryPoints[0];
    }

    private static ISdkPluginEntryPoint CreateEntryPoint(string suppliedPath, Type entryPointType)
    {
        try
        {
            return (ISdkPluginEntryPoint)Activator.CreateInstance(entryPointType)!;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"SDK plugin entry point '{entryPointType.FullName}' from path '{suppliedPath}' could not be constructed.", exception);
        }
    }

    private static SdkPluginDescriptor CreateDescriptor(
        string suppliedPath,
        Type entryPointType,
        ISdkPluginEntryPoint entryPoint)
    {
        SdkPluginDescriptor? descriptor;
        try
        {
            descriptor = SdkPluginHooks.Contract(
                $"SDK plugin entry point '{entryPointType.FullName}' from path '{suppliedPath}'", entryPoint.CreateDescriptor);
        }
        catch (Exception exception) when (exception is not InternalCompilerError)
        {
            throw new InvalidOperationException(
                $"SDK plugin entry point '{entryPointType.FullName}' from path '{suppliedPath}' failed to create a descriptor.", exception);
        }

        return descriptor
            ?? throw new InvalidOperationException(
                $"SDK plugin entry point '{entryPointType.FullName}' from path '{suppliedPath}' returned no descriptor.");
    }

    private static void ValidateCompilerAbi(string suppliedPath, SdkPluginDescriptor descriptor)
    {
        if (!string.Equals(
                descriptor.RequiredCompilerAbi,
                SdkPluginDescriptor.StaticCompilerAbi,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"SDK plugin '{descriptor.Id}' loaded from path '{suppliedPath}' requires compiler ABI " +
                $"'{descriptor.RequiredCompilerAbi}', but this compiler supports '{SdkPluginDescriptor.StaticCompilerAbi}'. " +
                "Reinstall a compatible compiler bundle.");
        }
    }

    private sealed class SdkPluginLoadContext(
        SdkPluginPackage package, IReadOnlyDictionary<string, byte[]> privateImages)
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
                using var stream = new MemoryStream(image, writable: false);
                return LoadFromStream(stream);
            }
            throw package.Error($"Private dependency '{assemblyName.FullName}' is outside the declared closure. Restore and declare its managed DLL; host assemblies are not a fallback.");
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
            throw package.Error($"Native dependency '{unmanagedDllName}' is unsupported. Use a managed-only plugin dependency.");
    }
}
