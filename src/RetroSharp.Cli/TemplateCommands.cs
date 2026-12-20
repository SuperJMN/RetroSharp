namespace RetroSharp.Cli;

using System.Text.Json;

internal static class TemplateCommands
{
    private static readonly string[] Names = ["platformer", "basic", "minimal"];
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".md", ".rcs", ".tmx", ".tsx", ".tiled-project",
    };

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            if (args.Length == 1 && args[0] == "list")
            {
                foreach (var name in Names)
                {
                    var template = ReadTemplate(name);
                    stdout.WriteLine($"{name} - {template.DisplayName}");
                }
                return 0;
            }

            if (args.Length == 2 && args[0] == "show")
            {
                var template = ReadTemplate(args[1]);
                stdout.WriteLine($"{args[1]}: {template.DisplayName}");
                stdout.WriteLine($"Targets: gb, nes; SDK: RetroSharp.Portable2D {ProductVersion.Current}");
                return 0;
            }

            if (args.Length == 6 && args[0] == "create" && args[2] == "--name" && args[4] == "--output")
            {
                Create(args[1], args[3], args[5]);
                stdout.WriteLine($"Created {args[1]} in '{Path.GetFullPath(args[5])}'.");
                return 0;
            }

            throw new ArgumentException("Usage: retrosharp templates list|show <template>|create <template> --name <name> --output <directory>.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    private static (string Directory, string DisplayName, string SourceName) ReadTemplate(string name)
    {
        if (!Names.Contains(name, StringComparer.Ordinal))
            throw new ArgumentException($"Unknown RetroSharp template '{name}'. Run 'retrosharp templates list'.");
        var directory = Path.Combine(AppContext.BaseDirectory, "templates", name);
        var metadata = Path.Combine(directory, ".template.config", "template.json");
        if (!File.Exists(metadata))
            throw new FileNotFoundException($"Installed RetroSharp template '{name}' is missing '{metadata}'. Reinstall the CLI.", metadata);
        var read = JsonSerializer.Deserialize<TemplateMetadata>(RetroSharp.Core.InputFiles.ReadAllText(metadata), MetadataOptions);
        return read is { Name: { } displayName, SourceName: { } sourceName }
            ? (directory, displayName, sourceName)
            : throw new InvalidDataException($"Installed RetroSharp template '{name}' declares no name or sourceName in '{metadata}'. Reinstall the CLI.");
    }

    private static readonly JsonSerializerOptions MetadataOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record TemplateMetadata(string? Name, string? SourceName);

    private static void Create(string templateName, string name, string output)
    {
        var template = ReadTemplate(templateName);
        if (string.IsNullOrWhiteSpace(name) || !char.IsAsciiLetter(name[0]) ||
            name.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-'))
            throw new ArgumentException("Project name must start with an ASCII letter and contain only letters, digits, '-' or '_'.");
        if (string.IsNullOrWhiteSpace(output))
            throw new ArgumentException("--output requires a nonempty destination directory.");
        var destination = Path.GetFullPath(output);
        if (File.Exists(destination))
            throw new IOException($"Destination '{destination}' is a file. Choose an empty or new directory.");
        var created = !Directory.Exists(destination);
        if (created)
        {
            var parent = Path.GetDirectoryName(destination)!;
            if (!Directory.Exists(parent))
                throw new IOException($"Destination parent '{parent}' does not exist.");
        }
        else if (Directory.EnumerateFileSystemEntries(destination).Any())
            throw new IOException($"Destination '{destination}' is not empty. Choose an empty or new directory.");
        Directory.CreateDirectory(destination);
        var stage = Path.Combine(destination, $".retrosharp-template-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var done = false;
        try
        {
            foreach (var source in Directory.EnumerateFiles(template.Directory, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(template.Directory, source);
                if (relative.Split(Path.DirectorySeparatorChar).Contains(".template.config", StringComparer.Ordinal)) continue;
                relative = relative.Replace(template.SourceName, name, StringComparison.Ordinal);
                var target = Path.Combine(stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (TextExtensions.Contains(Path.GetExtension(source)))
                {
                    var content = RetroSharp.Core.InputFiles.ReadAllText(source).Replace(template.SourceName, name, StringComparison.Ordinal);
                    if (string.Equals(relative, "game.retrosharp.json", StringComparison.Ordinal))
                    {
                        const string pin = "\"RetroSharp.Portable2D\": \"0.1.0\"";
                        if (!content.Contains(pin, StringComparison.Ordinal))
                            throw new InvalidDataException($"Installed template '{templateName}' has no SDK version marker.");
                        content = content.Replace(pin, $"\"RetroSharp.Portable2D\": \"{ProductVersion.Current}\"", StringComparison.Ordinal);
                    }
                    File.WriteAllText(target, content);
                }
                else File.Copy(source, target);
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(stage).ToArray())
            {
                var target = Path.Combine(destination, Path.GetFileName(entry));
                if (Directory.Exists(entry)) Directory.Move(entry, target);
                else File.Move(entry, target);
            }
            done = true;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            if (!done && created && Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
    }
}
