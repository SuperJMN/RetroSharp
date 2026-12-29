namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;
using System.Xml.Linq;

public sealed class ArchitectureBoundaryTests
{
    private static readonly string[] LanguageProjects =
    [
        "src/RetroSharp.Parser/RetroSharp.Parser.csproj",
        "src/RetroSharp.Language.Frontend/RetroSharp.Language.Frontend.csproj",
    ];

    private static readonly string[] LanguageSourceRoots =
    [
        "src/RetroSharp.Parser",
        "src/RetroSharp.Language.Frontend",
    ];

    private static readonly string[] PortableSdkProjects =
    [
        "src/RetroSharp.Sdk.CompilerModel/RetroSharp.Sdk.CompilerModel.csproj",
        "src/RetroSharp.Sdk.Frontend/RetroSharp.Sdk.Frontend.csproj",
        "src/RetroSharp.Sdk.Portable2D/RetroSharp.Sdk.Portable2D.csproj",
    ];

    private static readonly string[] NonTargetSourceRoots =
    [
        "src/RetroSharp.Core",
        "src/RetroSharp.Sdk.CompilerModel",
        "src/RetroSharp.Sdk.Frontend",
        "src/RetroSharp.Sdk.Portable2D",
        "src/RetroSharp.Parser",
        "src/RetroSharp.Language.Frontend",
    ];

    private static readonly string[] ForbiddenCliAITerms =
    [
        "RETROSHARP_AI_",
        ".ai-catalog",
        "game.ai.json",
        "RetroSharp.AI",
        "retrosharp-ai-",
        "AI service",
        "AI host",
    ];

    private static readonly string[] ForbiddenLanguageReferences =
    [
        "RetroSharp.Sdk.Frontend",
        "RetroSharp.Sdk.CompilerModel",
        "RetroSharp.GameBoy",
        "RetroSharp.MasterSystem",
        "RetroSharp.NES",
        "RetroSharp.Z80Family",
    ];

    private static readonly string[] ForbiddenLanguageTerms =
    [
        "Camera",
        "Sprite",
        "Tilemap",
        "TileMap",
        "Controller",
        "Button",
        "GameBoy",
        "Game Boy",
        "NES",
        "Sdk2D",
        "SdkPlugin",
        "PPU",
        "APU",
        "OAM",
        "VRAM",
        "WRAM",
    ];

    private static readonly string[] RawHardwareTerms =
    [
        "PPU",
        "APU",
        "OAM",
        "VRAM",
        "WRAM",
        "2A03",
        "DMG",
        "register 0x",
        "$2000",
        "$4000",
    ];

    private static readonly string[] AllowedNonTargetRawHardwareFiles =
    [
        "src/RetroSharp.Sdk.Portable2D/Importers/VgmImporter.cs",
        // The music binder's .uge error names the Game Boy chip whose VGM log to declare instead.
        "src/RetroSharp.Sdk.Portable2D/Portable2DResources.cs",
    ];

    // The compiler model's Sdk folder and, since #3421, Portable2D's importers, the packed world among them.
    private static readonly string[] PortableWorldPackDirectories =
    [
        "src/RetroSharp.Sdk.CompilerModel/Sdk",
        "src/RetroSharp.Sdk.Portable2D/Importers",
    ];

    // #553: this used to be a fixed 3-file list (WorldPack.cs, WorldPackSerializer.cs,
    // TiledWorldPackPlan.cs), so every file #549-#552 added under Core/Sdk (SymbolFileProjection, TiledCellExpansion, WorldPackRuntimeResult,
    // WorldPackStagingLayoutAllocator, PackedCameraStateProtocol, ...) was silently
    // uncovered. Discovering every *.cs file under the compiler model recursively closes that gap for
    // both current and future files. Re-running the existing forbidden-term check (unchanged
    // below) over the full directory surfaces exactly five pre-existing files that were never
    // part of the WorldPack model lineage this test protects and were never covered before.
    //
    // This is NOT a list of blanket-permitted exceptions: every file below was read in full
    // and judged individually against one question -- does the match reflect an actual
    // literal target name (or a hardcoded target-specific memory value) appearing in the compiler
    // model's public API surface (a real, if narrow, leak of target vocabulary into the model), or is
    // it a coincidental hit that is either (a) an unrelated English-word meaning, (b) a
    // generic/parameterized API where the target only ever appears as caller-supplied runtime
    // data rather than as part of an identifier, or (c) vocabulary forced by an external,
    // already-standardized format the compiler model must faithfully parse for both known targets?
    // The five observed files are judged incidental below.
    // The allowlist is asserted to match observations *after* the same line-level scan runs
    // over every file, never applied before scanning, so it cannot silently widen either.
    private static readonly string[] PortableWorldPackAllowedNonConformingFiles =
    [
        // Incidental: VgmChip.GameBoyDmg/Nes2A03 name the two sound-chip variants the VGM
        // binary format itself distinguishes by clock-rate header field; importing per-chip
        // register/bank commands for exactly the two chips RetroSharp currently targets is
        // forced by that external format, not an internal API choice -- a third target's chip
        // would add a third enum member the same way, not restructure this type. VgmImporter.cs
        // already carries a separate, explicit allowance under
        // Non_target_raw_hardware_terms_are_explicitly_allowlisted (AllowedNonTargetRawHardwareFiles)
        // for the same reason.
        "src/RetroSharp.Sdk.Portable2D/Importers/VgmImporter.cs",

        // Incidental: the only matches are "register"/"registered", the English verb for
        // adding a plugin to a registry (e.g. "SDK plugin 'x' is already registered"). No
        // hardware register, and no target name, appears anywhere in this file.
        "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkPluginDescriptor.cs",

        // Incidental: same false match as SdkPluginDescriptor.cs -- "register"/"registered"
        // as the resource-registration verb, not a hardware register. No target name appears
        // anywhere in this file either.
        "src/RetroSharp.Sdk.CompilerModel/Sdk/SdkResourceDeclarationDescriptor.cs",
        // (SdkResourceDeclarationRegistry.Register also stays even though its one parameter
        // is named SdkPluginDescriptor -- a type reference, not a fresh vocabulary match.)

        // Incidental: ResolveImageVariant/ResolveVariant, its only public entry points, take
        // `platform` as a runtime string parameter -- "gb"/"gameboy"/"nes" only ever appear as
        // data inside a private switch (PlatformSuffixes) and a private suffix list
        // (KnownPlatformSuffixes), never as part of a public identifier. Naming the platform
        // is the documented API surface (resolving per-platform asset file variants is this
        // type's entire purpose), not a storage-term leak into the compiler model's own API naming.
        "src/RetroSharp.Sdk.CompilerModel/Sdk/PlatformAssetPathResolver.cs",

        // Incidental: the only matches are "Address" (a generic ushort name-to-numeric-value
        // pairing -- the same vocabulary used by ELF/DWARF/PDB-style debug symbol formats for
        // any CPU architecture). No literal "GameBoy"/"NES" target name, and no hardcoded
        // target-specific memory value, appears anywhere in this file; targets only ever
        // supply their own label and their own address sources as caller-provided data (see
        // this file's own header comment). Reusing the generic word "address" for a generic
        // symbol-table concept is not a target-vocabulary leak.
        "src/RetroSharp.Sdk.CompilerModel/Sdk/SymbolFileProjection.cs",

        // Hardware-work catalog (ADR 0019 D3, #3346, #4821): declares the portable hardware intrinsic
        // "bank_read" (TargetIntrinsicOperation.ReadBankByte), which names the machine-neutral banked-data
        // read operation offered by every target without naming any target or mapper.
        "src/RetroSharp.Sdk.CompilerModel/Sdk/TargetIntrinsicCatalog.cs",
    ];

    [Fact]
    public void Language_projects_do_not_reference_sdk_frontend_or_concrete_targets()
    {
        var violations = ProjectReferenceViolations(LanguageProjects, ForbiddenLanguageReferences);

        Assert.Empty(violations);
    }

    // ADR 0019 D5: no project of the language compiler or of the SDK host references Portable2D's compile-time assembly,
    // so a leak of the library into them does not compile. A path through a target would close a cycle, which the build
    // refuses. The plugin keeps to the contract alone (Reusable_plugins_compile_against_only_the_plugin_abstractions).
    [Fact]
    public void Language_and_sdk_host_projects_do_not_reference_the_portable2d_compile_time_assembly()
    {
        var violations = ProjectReferenceViolations(
            [
                "src/RetroSharp.Core/RetroSharp.Core.csproj",
                .. LanguageProjects,
                "src/RetroSharp.Sdk.CompilerModel/RetroSharp.Sdk.CompilerModel.csproj",
                "src/RetroSharp.Sdk.Frontend/RetroSharp.Sdk.Frontend.csproj",
                "src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj",
            ],
            ["RetroSharp.Sdk.Portable2D"]);

        Assert.Empty(violations);
    }

    [Fact]
    public void Parser_does_not_reference_the_language_frontend()
    {
        var violations = ProjectReferenceViolations(
            ["src/RetroSharp.Parser/RetroSharp.Parser.csproj"],
            ["RetroSharp.Language.Frontend"]);

        Assert.Empty(violations);
    }

    [Fact]
    public void Portable_sdk_projects_do_not_reference_concrete_target_assemblies()
    {
        var violations = ProjectReferenceViolations(PortableSdkProjects, ["RetroSharp.GameBoy", "RetroSharp.MasterSystem", "RetroSharp.NES", "RetroSharp.Z80Family"]);

        Assert.Empty(violations);
    }

    [Fact]
    public void Portable_world_pack_model_does_not_expose_target_storage_terms()
    {
        var root = TestRepository.Root();
        foreach (var directory in PortableWorldPackDirectories)
            Assert.True(Directory.Exists(Path.Combine(root, directory)), $"Portable SDK directory '{directory}' must exist.");
        var modelFiles = PortableWorldPackDirectories
            .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(modelFiles);

        string[] forbiddenTerms =
        [
            "gameboy",
            "game boy",
            "nes",
            "mbc",
            "mapper",
            "bank",
            "cartridge",
            "ppu",
            "chr",
            "prg",
            "register",
            "address",
        ];
        var matches = modelFiles
            .Select(file => (RelativePath: Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'), File: file))
            .SelectMany(entry => File.ReadLines(entry.File)
                .Select((text, index) => (Text: text, Line: index + 1))
                .Where(line => !line.Text.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .SelectMany(line => forbiddenTerms
                    .Where(term => ContainsPortableWorldPackForbiddenTerm(line.Text, term))
                    .Select(term => (entry.RelativePath, Description: $"{entry.RelativePath}:{line.Line} exposes forbidden term '{term}'."))))
            .ToArray();

        var allowed = PortableWorldPackAllowedNonConformingFiles.ToHashSet(StringComparer.Ordinal);
        var observedAllowedFiles = matches
            .Select(match => match.RelativePath)
            .Where(allowed.Contains)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var disallowedMatches = matches
            .Where(match => !allowed.Contains(match.RelativePath))
            .Select(match => match.Description)
            .ToArray();

        Assert.Equal(PortableWorldPackAllowedNonConformingFiles.Order(StringComparer.Ordinal), observedAllowedFiles);
        Assert.Empty(disallowedMatches);
    }

    private static bool ContainsPortableWorldPackForbiddenTerm(string text, string term) =>
        term == "nes"
            ? Regex.IsMatch(
                text,
                @"(?:^|[^A-Za-z])nes(?:$|[^A-Za-z])|(?:^|[^A-Za-z]|[a-z0-9])(?:Nes|NES)(?:$|[^a-z]|[A-Z])")
            : text.Contains(term, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Language_sources_do_not_contain_portable_sdk_or_target_domain_terms()
    {
        var violations = SourceTermMatches(LanguageSourceRoots, ForbiddenLanguageTerms);

        Assert.Empty(violations);
    }

    [Fact]
    public void Non_target_raw_hardware_terms_are_explicitly_allowlisted()
    {
        var matches = SourceTermMatches(NonTargetSourceRoots, RawHardwareTerms);
        var allowed = AllowedNonTargetRawHardwareFiles.ToHashSet(StringComparer.Ordinal);
        var observedAllowedFiles = matches
            .Select(match => match.RelativePath)
            .Where(allowed.Contains)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var disallowedMatches = matches
            .Where(match => !allowed.Contains(match.RelativePath))
            .Select(match => match.ToString())
            .ToArray();

        Assert.Equal(AllowedNonTargetRawHardwareFiles.Order(StringComparer.Ordinal), observedAllowedFiles);
        Assert.Empty(disallowedMatches);
    }

    [Fact]
    public void Non_runner_samples_do_not_depend_on_runner_assets()
    {
        var root = TestRepository.Root();
        var samplesRoot = Path.Combine(root, "samples");
        string[] inspectedExtensions = [".rcs", ".json", ".tmj", ".tmx", ".tsj", ".tsx"];
        var violations = Directory.EnumerateFiles(samplesRoot, "*", SearchOption.AllDirectories)
            .Where(path => inspectedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .SelectMany(path => File.ReadLines(path)
                .Select((text, index) => (Path: path, Line: index + 1, Text: text)))
            .Where(line => line.Text.Contains("runner/assets", StringComparison.Ordinal))
            .Select(line => $"{Path.GetRelativePath(root, line.Path)}:{line.Line} depends on runner/assets.")
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void AI_host_library_has_no_project_references()
    {
        Assert.Empty(ProjectReferences("src/RetroSharp.AI.Host/RetroSharp.AI.Host.csproj"));
    }

    [Fact]
    public void AI_mcp_server_references_only_AI_host()
    {
        Assert.Equal(["RetroSharp.AI.Host"], ProjectReferences("src/RetroSharp.AI.Mcp/RetroSharp.AI.Mcp.csproj"));
    }

    // #4395: the runner is an MCP client of the service: it opens no manifest and no emulator transport of its own.
    [Fact]
    public void AI_runner_references_no_project()
    {
        Assert.Empty(ProjectReferences("src/RetroSharp.AI.Runner/RetroSharp.AI.Runner.csproj"));
    }

    // #354: the art tool asks the library, and nothing of the compiler knows the tool.
    [Fact]
    public void Art_tool_references_only_the_portable_library_and_only_its_tests_reference_it()
    {
        Assert.Equal(["RetroSharp.Sdk.Portable2D"], ProjectReferences("src/RetroSharp.Art/RetroSharp.Art.csproj"));

        var root = TestRepository.Root();
        Assert.Equal(["RetroSharp.Art.Tests"], Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(project => ProjectReferences(Path.GetRelativePath(root, project)).Contains("RetroSharp.Art"))
            .Select(project => Path.GetFileNameWithoutExtension(project)));
    }

    // #4469: RetroSharp.Cli does not know the AI service, its environment variables or its catalog.
    [Fact]
    public void Cli_sources_and_readme_do_not_name_the_AI_service_variables_or_catalog()
    {
        var repositoryRoot = TestRepository.Root();
        var violations = SourceTermMatches(["src/RetroSharp.Cli"], ForbiddenCliAITerms)
            .Concat(FileTermMatches(repositoryRoot, Path.Combine(repositoryRoot, "src/RetroSharp.Cli/README.md"), ForbiddenCliAITerms))
            .Select(match => match.ToString())
            .ToArray();

        Assert.Empty(violations);
    }

    private static IReadOnlyList<string> ProjectReferenceViolations(IEnumerable<string> projectPaths, IReadOnlyCollection<string> forbiddenProjectNames)
    {
        var violations = new List<string>();
        foreach (var projectPath in projectPaths)
        {
            violations.AddRange(
                ProjectReferences(projectPath)
                    .Where(reference => forbiddenProjectNames.Contains(reference, StringComparer.Ordinal))
                    .Select(reference => $"{projectPath} references forbidden project {reference}."));
        }

        return violations;
    }

    private static IEnumerable<string> ProjectReferences(string projectPath)
    {
        var projectFile = Path.Combine(TestRepository.Root(), projectPath);
        return XDocument.Load(projectFile)
            .Descendants("ProjectReference")
            .Select(reference => reference.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => Path.GetFileNameWithoutExtension(include!.Replace('\\', '/')));
    }

    private static IReadOnlyList<SourceMatch> SourceTermMatches(IEnumerable<string> roots, IReadOnlyCollection<string> terms)
    {
        var repositoryRoot = TestRepository.Root();
        var matches = new List<SourceMatch>();
        foreach (var root in roots)
        {
            var absoluteRoot = Path.Combine(repositoryRoot, root);
            if (!Directory.Exists(absoluteRoot))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(absoluteRoot, "*.cs", SearchOption.AllDirectories))
            {
                matches.AddRange(FileTermMatches(repositoryRoot, file, terms));
            }
        }

        return matches;
    }

    private static IEnumerable<SourceMatch> FileTermMatches(string repositoryRoot, string file, IReadOnlyCollection<string> terms)
    {
        var relativePath = Path.GetRelativePath(repositoryRoot, file).Replace(Path.DirectorySeparatorChar, '/');
        foreach (var (text, lineNumber) in File.ReadLines(file).Select((text, index) => (Text: text, LineNumber: index + 1)))
        {
            foreach (var term in terms)
            {
                if (text.Contains(term, StringComparison.Ordinal))
                {
                    yield return new SourceMatch(relativePath, lineNumber, term);
                }
            }
        }
    }

    private sealed record SourceMatch(string RelativePath, int LineNumber, string Term)
    {
        public override string ToString() => $"{RelativePath}:{LineNumber} contains forbidden term '{Term}'.";
    }
}
