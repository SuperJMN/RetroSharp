namespace RetroSharp.Sdk;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// What a plugin reads of a resource file: what the library that prepares the build makes of it, a JSON document its
/// reader gives (<paramref name="read"/>, given the id of the resource that names the file, the file's path as its
/// source names it and the file's resolved path), and the colors of a PNG. An analyzer asks for a resource of its view (<see cref="Resource"/>, <see cref="Colors"/>),
/// so an error in the file also points at the declaration that names it.
/// </summary>
public sealed class SdkPluginResourceReadings(
    SdkPluginProgramViewBuilder view,
    NameBinding binding,
    SdkResourceDeclarationRegistry registry,
    string targetId,
    string? baseDirectory,
    Func<string, string> resourceKind,
    Func<string, string, string, string?, JsonElement> read)
{
    /// <summary>What the library's reader makes of the file a resource of the view loads.</summary>
    public JsonElement Resource(SdkPluginSymbol resource) =>
        Read(resource, (id, path, text) => read(id, path, SdkHostPathResolver.Resolve(path, baseDirectory), text));

    /// <summary>The full path of the file a path of the program names, resolved as a resource's, or null when none is there.</summary>
    public string? ProjectFile(string path)
    {
        var file = SdkHostPathResolver.Resolve(path, baseDirectory);
        return File.Exists(file) ? file : null;
    }

    /// <summary>The opaque colors of the PNG a resource of the view loads, for the build's target.</summary>
    public int Colors(SdkPluginSymbol resource) => Read(resource, (_, path, _) => CountOpaquePngColors(path, targetId, baseDirectory));

    // The file of a resource the view gave, read with the resource's id, its factory found through the bind's symbol for
    // the initializer's call; an error in that file gets a note at the declaration. Every top-level variable is a
    // resource, so one that no factory call initializes, with no initializer, a value or a call of another function, is
    // the author's error at its declaration, the resource binder's (#3532). The bind judges every call wherever it is
    // written, the top level included (#3535), so an initializer whose call it left without a symbol has its error there,
    // which the host gives before an author's error the analyses raise.
    private T Read<T>(SdkPluginSymbol resource, Func<string, string, string?, T> read)
    {
        var declaration = view.VariableOf(resource)
            ?? throw new SdkPluginContractException($"'{resource.Name}' is no top-level variable of its program view, so no resource it reads.");
        var (factory, resourceId) = SdkResourceBinder.BoundFactory(declaration, binding, registry)
            ?? throw SdkResourceBinder.Uninitialized(declaration);
        if (!factory.Forms.Any(form => form.Operands.Any(operand => operand.Role == SdkResourceFactoryOperandRole.AssetPath)))
            throw new SdkPluginContractException($"Resource '{resource.Name}' names no file: its factory {factory.Factory} takes no asset path.");
        var kind = resourceKind(resourceId);
        var path = SdkResourceBinder.AssetPath(declaration, factory, kind, binding);
        var arguments = SdkResourceBinder.FactoryArguments(declaration);
        var form = SdkResourceBinder.ResolveForm(arguments.Count, declaration, factory);
        var text = form.Operands.Any(operand => operand.Role == SdkResourceFactoryOperandRole.Text)
            ? SdkResourceBinder.StringOperand(declaration, factory, SdkResourceFactoryOperandRole.Text, kind, binding)
            : null;
        try
        {
            return read(resourceId, path, text);
        }
        catch (CompilerDiagnosticException error)
        {
            throw new ProgramLocations(default, new Dictionary<string, SourceSpan>(),
                    FilesOf(declaration.Name, declaration.Span, path, baseDirectory).ToLookup(file => file.Path, file => file.Declared, StringComparer.Ordinal))
                .Annotate(error);
        }
    }

    /// <summary>The files a resource that names <paramref name="path"/> reads, the variants for each platform included, each with its declaration.</summary>
    public static IEnumerable<(string Path, DeclaredResourceFile Declared)> FilesOf(string name, SourceSpan declaration, string path, string? baseDirectory) =>
        PlatformAssetPathResolver.FilesRead(SdkHostPathResolver.Resolve(path, baseDirectory))
            .Select(file => (file, new DeclaredResourceFile(name, declaration)));

    /// <summary>The opaque colors of a PNG, by the path a source names it with, the target's variant of it if it has one.</summary>
    private static int CountOpaquePngColors(string path, string targetId, string? baseDirectory)
    {
        var resolved = SdkHostPathResolver.Resolve(path, Path.GetFullPath(baseDirectory ?? Directory.GetCurrentDirectory()));
        resolved = PlatformAssetPathResolver.ResolvePngVariant(resolved, targetId);
        var image = PngImage.Read(resolved);
        var colors = new HashSet<int>();
        for (var i = 0; i < image.RgbaPixels.Length; i += 4)
        {
            if (image.RgbaPixels[i + 3] < 128) continue;
            colors.Add(image.RgbaPixels[i] << 16 | image.RgbaPixels[i + 1] << 8 | image.RgbaPixels[i + 2]);
        }
        return colors.Count;
    }
}
