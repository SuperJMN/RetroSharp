namespace RetroSharp.Cli;

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Core;

/// <summary>Inspects an immutable PE image without loading assemblies or instantiating attributes.</summary>
internal static class SdkPluginPreflight
{
    private const string ContractName = "RetroSharp.Sdk.Plugin.Abstractions";
    internal sealed record PrivateImage(byte[] Bytes, SourceSpan Location);
    internal sealed record InspectedPlugin(byte[] EntryImage, IReadOnlyDictionary<string, PrivateImage> PrivateImages);

    internal static InspectedPlugin Inspect(SdkPluginPackage package)
    {
        var assembly = package.Metadata.At("plugin", "assembly");
        try
        {
            var image = RetroSharp.Core.InputFiles.ReadAllBytes(package.AssemblyPath);
            using var pe = new PEReader(new MemoryStream(image, writable: false));
            if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } cor || !cor.Flags.HasFlag(CorFlags.ILOnly))
                throw new BadImageFormatException("Expected an IL-only managed assembly.");
            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly) throw new BadImageFormatException("Expected an assembly, not a module.");

            var privateImages = ReadPrivateClosure(package);
            ValidateContractAndReferences(package, reader, privateImages);
            if (package.RequiredCompilerAbi != SdkPluginDescriptor.StaticCompilerAbi)
                throw package.PluginError("requiredCompilerAbi", $"Requires compiler ABI '{package.RequiredCompilerAbi}'; available '{SdkPluginDescriptor.StaticCompilerAbi}'.");
            ValidateRuntime(package, reader);
            package.ValidateCompilerRange();
            ValidateEntryPoint(package, reader);
            return new InspectedPlugin(image, privateImages);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw package.Error("The plugin assembly is missing. Restore or rebuild the package.", assembly, DiagnosticCodes.SdkFileNotFound, exception);
        }
        catch (Exception exception) when (exception is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw package.Error("Preflight could not read a valid managed assembly. Supply a readable, managed plugin DLL.", assembly, inner: exception);
        }
    }

    private static IReadOnlyDictionary<string, PrivateImage> ReadPrivateClosure(SdkPluginPackage package)
    {
        var images = new Dictionary<string, PrivateImage>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < package.Dependencies.Count; index++)
        {
            var path = package.Dependencies[index];
            var location = package.Metadata.At("plugin", "dependencies", index);
            try
            {
                if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    throw package.Error($"Private dependency '{path}' is not a managed DLL. Remove native assets or package a managed DLL.", location);
                if (!File.Exists(path))
                    throw package.Error($"Declared private dependency '{path}' is missing. Restore the complete managed runtime closure and rebuild the package.", location, DiagnosticCodes.SdkFileNotFound);
                var image = RetroSharp.Core.InputFiles.ReadAllBytes(path);
                using var pe = new PEReader(new MemoryStream(image, writable: false));
                if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } cor || !cor.Flags.HasFlag(CorFlags.ILOnly))
                    throw package.Error($"Private dependency '{path}' is native or mixed-mode. Native assets are unsupported; use an IL-only managed DLL.", location);
                var reader = pe.GetMetadataReader();
                if (!reader.IsAssembly)
                    throw package.Error($"Private dependency '{path}' is not a managed assembly.", location);
                RejectNativeImports(package, reader, location);
                var name = reader.GetString(reader.GetAssemblyDefinition().Name);
                if (name == ContractName)
                    throw package.Error($"Packaged private copy of '{ContractName}' at '{path}' is forbidden. Remove it; the host supplies the contract.", location);
                if (name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                    throw package.Error($"Forbidden compiler dependency '{name}' at '{path}'. Reference only '{ContractName}' from RetroSharp.", location);
                if (!images.TryAdd(name, new PrivateImage(image, location)))
                    throw package.Error($"Duplicate private assembly identity '{name}' in plugin.dependencies. Keep one version per plugin closure.", location);
            }
            catch (Exception exception) when (exception is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw package.Error($"Private dependency '{path}' is not a readable managed DLL. Restore the package.", location, inner: exception);
            }
        }

        var root = Path.GetDirectoryName(package.ManifestPath)!;
        var declared = new HashSet<string>(package.Dependencies.Append(package.AssemblyPath),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(file);
            if (extension is ".so" or ".dylib" || file.Contains("/runtimes/", StringComparison.OrdinalIgnoreCase) &&
                file.Contains("/native/", StringComparison.OrdinalIgnoreCase))
                throw package.Error($"Native asset '{file}' is unsupported. Remove it or use a managed-only dependency.", ResourceFiles.Whole(file));
            if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(Path.GetFileNameWithoutExtension(file), ContractName, StringComparison.OrdinalIgnoreCase))
                throw package.Error($"Packaged private copy of '{ContractName}' at '{file}' is forbidden. Remove it; the host supplies the contract.", ResourceFiles.Whole(file));
            try
            {
                if (AssemblyName.GetAssemblyName(file).Name == ContractName)
                    throw package.Error($"Packaged private copy of '{ContractName}' at '{file}' is forbidden. Remove it; the host supplies the contract.", ResourceFiles.Whole(file));
            }
            catch (BadImageFormatException)
            {
                throw package.Error($"Native or invalid DLL '{file}' is unsupported. Remove it or use an IL-only managed dependency.", ResourceFiles.Whole(file));
            }
            if (!declared.Contains(file))
                throw package.Error($"DLL '{file}' is outside the declared private closure. Add it to plugin.dependencies or remove it.", ResourceFiles.Whole(file));
        }

        return images;
    }

    private static void ValidateContractAndReferences(SdkPluginPackage package, MetadataReader reader,
        IReadOnlyDictionary<string, PrivateImage> privateImages)
    {
        var contract = typeof(ISdkPluginEntryPoint).Assembly.GetName();
        var assembly = package.Metadata.At("plugin", "assembly");
        RejectNativeImports(package, reader, assembly);
        var references = reader.AssemblyReferences.Select(reader.GetAssemblyReference).ToArray();
        var contractReferences = references.Where(reference => reader.GetString(reference.Name) == ContractName).ToArray();
        if (contractReferences.Length != 1)
            throw package.Error($"PE must reference exactly one shared '{ContractName}'; found {contractReferences.Length}.", assembly);
        var required = contractReferences[0];
        if (package.RequiredContractVersion != SdkPluginPackage.HostContractVersion || required.Version != contract.Version ||
            !MatchesIdentity(reader, required, contract))
            throw package.PluginError("requiredContractVersion", $"Exact contract mismatch: PE requires '{ContractName}, Version={required.Version}'; " +
                $"host provides '{contract.FullName}'. The nominal ABI alone does not establish binary compatibility.");

        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var privateImage in privateImages)
        {
            using var pe = new PEReader(new MemoryStream(privateImage.Value.Bytes, writable: false));
            ValidateReferences(package, pe.GetMetadataReader(), privateImages, runtimeDirectory, contract, privateImage.Value.Location);
        }
        ValidateReferences(package, reader, privateImages, runtimeDirectory, contract, assembly);
    }

    private static void ValidateReferences(SdkPluginPackage package, MetadataReader reader,
        IReadOnlyDictionary<string, PrivateImage> privateImages, string runtimeDirectory, AssemblyName contract, SourceSpan location)
    {
        foreach (var reference in reader.AssemblyReferences.Select(reader.GetAssemblyReference))
        {
            var name = reader.GetString(reference.Name);
            if (name == ContractName)
            {
                if (reference.Version != contract.Version || !MatchesIdentity(reader, reference, contract))
                    throw package.Error($"Exact contract mismatch in private closure: '{name}, Version={reference.Version}'; host provides '{contract.FullName}'.", location);
                continue;
            }
            if (name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                throw package.Error($"Forbidden compiler reference '{name}'. Reference only '{ContractName}' from RetroSharp.", location);
            // Runtime directory membership and identity, not a 'System.*' prefix, define the allowlist.
            if (Path.GetFileName(name) != name || name.Contains('\\') || name.Contains(':'))
                throw package.Error($"Unsupported dependency name '{name}'.", location);
            var frameworkPath = Path.Combine(runtimeDirectory, name + ".dll");
            if (File.Exists(frameworkPath))
            {
                if (privateImages.TryGetValue(name, out var packaged))
                    throw package.Error($"Private dependency '{name}' conflicts with the shared framework. Remove the packaged copy.", packaged.Location);
                var available = AssemblyName.GetAssemblyName(frameworkPath);
                if (reference.Version > available.Version || !MatchesIdentity(reader, reference, available))
                    throw package.Error($"Requires framework dependency '{name}, Version={reference.Version}'; available '{available.FullName}'.", location);
                continue;
            }
            if (!privateImages.TryGetValue(name, out var image))
                throw package.Error($"Missing private dependency '{name}, Version={reference.Version}' from plugin.dependencies. Restore and declare its managed DLL; host assemblies are not a fallback.", package.Metadata.At("plugin", "dependencies"));
            using var pe = new PEReader(new MemoryStream(image.Bytes, writable: false));
            var privateReader = pe.GetMetadataReader();
            var definition = privateReader.GetAssemblyDefinition();
            var availablePrivate = new AssemblyName
            {
                Name = privateReader.GetString(definition.Name),
                Version = definition.Version,
                CultureName = definition.Culture.IsNil ? "" : privateReader.GetString(definition.Culture),
            };
            availablePrivate.SetPublicKey(privateReader.GetBlobBytes(definition.PublicKey));
            if (reference.Version != definition.Version || !MatchesIdentity(reader, reference, availablePrivate))
                throw package.Error($"Private dependency identity mismatch for '{name}, Version={reference.Version}'; declared '{availablePrivate.FullName}'. Restore the matching version.", image.Location);
        }
    }

    private static void RejectNativeImports(SdkPluginPackage package, MetadataReader reader, SourceSpan location)
    {
        foreach (var method in reader.MethodDefinitions.Select(reader.GetMethodDefinition))
            if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
                throw package.Error($"Native import '{reader.GetString(method.Name)}' is unsupported. Remove P/Invoke and use managed-only dependencies.", location);
    }

    private static bool MatchesIdentity(MetadataReader reader, AssemblyReference reference, AssemblyName available)
    {
        var referenceName = new AssemblyName
        {
            Name = reader.GetString(reference.Name),
            CultureName = reference.Culture.IsNil ? "" : reader.GetString(reference.Culture),
        };
        var key = reader.GetBlobBytes(reference.PublicKeyOrToken);
        if (reference.Flags.HasFlag(AssemblyFlags.PublicKey)) referenceName.SetPublicKey(key);
        else referenceName.SetPublicKeyToken(key);
        return (referenceName.CultureName ?? "") == (available.CultureName ?? "") &&
            (referenceName.GetPublicKeyToken() ?? []).SequenceEqual(available.GetPublicKeyToken() ?? []);
    }

    private static void ValidateRuntime(SdkPluginPackage package, MetadataReader reader)
    {
        var frameworks = reader.GetAssemblyDefinition().GetCustomAttributes()
            .Select(reader.GetCustomAttribute)
            .Where(attribute => AttributeType(reader, attribute) == typeof(TargetFrameworkAttribute).FullName)
            .ToArray();
        if (frameworks.Length != 1)
            throw package.Error($"PE requires exactly one TargetFrameworkAttribute; found {frameworks.Length}.", package.Metadata.At("plugin", "assembly"));
        var blob = reader.GetBlobReader(frameworks[0].Value);
        if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid target framework attribute.");
        var framework = blob.ReadSerializedString();
        var available = typeof(CliRunner).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName;
        var required = new FrameworkName(framework ?? "");
        var host = new FrameworkName(available);
        var declared = $"net{required.Version.Major}.{required.Version.Minor}";
        if (required.Identifier != ".NETCoreApp" || required.Profile.Length != 0 ||
            required.Version.Major != host.Version.Major || required.Version.Minor != host.Version.Minor ||
            package.TargetFramework != declared)
            throw package.PluginError("targetFramework", $"Runtime mismatch: metadata requires '{package.TargetFramework}', PE requires '{framework}'; " +
                $"available '{available}'. Rebuild for net{host.Version.Major}.{host.Version.Minor}.");
    }

    private static string? AttributeType(MetadataReader reader, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind != HandleKind.MemberReference) return null;
        var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
        if (parent.Kind != HandleKind.TypeReference) return null;
        var type = reader.GetTypeReference((TypeReferenceHandle)parent);
        return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
    }

    private static void ValidateEntryPoint(SdkPluginPackage package, MetadataReader reader)
    {
        var candidates = reader.TypeDefinitions.Where(handle =>
        {
            var type = reader.GetTypeDefinition(handle);
            return IsClass(reader, type) && !type.Attributes.HasFlag(TypeAttributes.Abstract) &&
                VisibleNonGeneric(reader, handle) && ImplementsEntryPoint(reader, handle, []) &&
                type.GetMethods().Select(reader.GetMethodDefinition).Any(method =>
                    reader.GetString(method.Name) == ".ctor" &&
                    (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
                    !method.Attributes.HasFlag(MethodAttributes.Static) && HasNoParameters(reader, method));
        }).Select(handle => FullName(reader, handle)).ToArray();
        if (candidates.Length != 1 || candidates[0] != package.EntryPoint)
            throw package.PluginError("entryPoint", $"Entry point requires exactly one public, concrete {nameof(ISdkPluginEntryPoint)} " +
                $"with a public parameterless constructor named '{package.EntryPoint}'; found {candidates.Length} [{string.Join(", ", candidates)}].");
    }

    private static bool IsClass(MetadataReader reader, TypeDefinition type)
    {
        if (type.Attributes.HasFlag(TypeAttributes.Interface)) return false;
        if (type.BaseType.Kind != HandleKind.TypeReference) return true;

        // Structs and enums also carry Class attributes. Their CLR category is encoded by
        // the core framework base, not by a local type that merely has the same name.
        var baseType = reader.GetTypeReference((TypeReferenceHandle)type.BaseType);
        if (reader.GetString(baseType.Namespace) != "System" ||
            reader.GetString(baseType.Name) is not ("ValueType" or "Enum") ||
            baseType.ResolutionScope.Kind != HandleKind.AssemblyReference) return true;

        // These framework identities were checked against the host before entry-point inspection.
        var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)baseType.ResolutionScope);
        return reader.GetString(assembly.Name) is not
            ("System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "netstandard");
    }

    private static bool VisibleNonGeneric(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        if (type.GetGenericParameters().Count != 0) return false;
        var visibility = type.Attributes & TypeAttributes.VisibilityMask;
        return visibility == TypeAttributes.Public ||
            (visibility == TypeAttributes.NestedPublic && VisibleNonGeneric(reader, type.GetDeclaringType()));
    }

    private static bool ImplementsEntryPoint(MetadataReader reader, EntityHandle handle, HashSet<EntityHandle> visited)
    {
        if (handle.IsNil || !visited.Add(handle)) return false;
        if (handle.Kind == HandleKind.TypeSpecification)
        {
            var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
            if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance ||
                signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle) return false;
            return ImplementsEntryPoint(reader, signature.ReadTypeHandle(), visited);
        }
        if (handle.Kind == HandleKind.TypeReference)
        {
            var type = reader.GetTypeReference((TypeReferenceHandle)handle);
            return reader.GetString(type.Namespace) == typeof(ISdkPluginEntryPoint).Namespace &&
                reader.GetString(type.Name) == nameof(ISdkPluginEntryPoint) &&
                type.ResolutionScope.Kind == HandleKind.AssemblyReference &&
                reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) == ContractName;
        }

        if (handle.Kind != HandleKind.TypeDefinition) return false;
        var definition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
        return definition.GetInterfaceImplementations().Select(reader.GetInterfaceImplementation)
                   .Any(implementation => ImplementsEntryPoint(reader, implementation.Interface, visited)) ||
            ImplementsEntryPoint(reader, definition.BaseType, visited);
    }

    private static bool HasNoParameters(MetadataReader reader, MethodDefinition method)
    {
        var signature = reader.GetBlobReader(method.Signature);
        var header = signature.ReadSignatureHeader();
        if (header.IsGeneric) signature.ReadCompressedInteger();
        return signature.ReadCompressedInteger() == 0 && signature.ReadSignatureTypeCode() == SignatureTypeCode.Void;
    }

    private static string FullName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var parent = type.GetDeclaringType();
        var prefix = parent.IsNil ? reader.GetString(type.Namespace) : FullName(reader, parent);
        return prefix.Length == 0 ? reader.GetString(type.Name) :
            prefix + (parent.IsNil ? "." : "+") + reader.GetString(type.Name);
    }
}
