namespace RetroSharp.Sdk.Plugins.AI;

using System.Reflection;
using RetroSharp.Sdk.Plugin;

/// <summary>SDK plugin for <c>RetroSharp.AI</c>: declarative AI exposure, actor dispatch, and the post-link game catalog.</summary>
public static class AIPlugin
{
    public const string PluginId = "RetroSharp.AI";
    public const string AnalyzerId = "RetroSharp.AI.Analyze";
    /// <summary>The suffix of the sidecar directory the plugin writes beside each ROM, the game's catalog <c>&lt;rom&gt;.ai-catalog</c>.</summary>
    public const string CatalogSuffix = ".ai-catalog";
    public const string SchemaVersion = "1.0";
    public const byte MailboxMagic = 0xA1;
    public const byte ProtocolVersion = 1;
    public const int HeartbeatTimeoutFrames = 180;
    public const int CmdArgsCapacity = 16;
    public const int EventCapacity = 8;
    public const int EventStride = 3;

    private static readonly SdkPluginDescriptor Descriptor = new(
        Id: PluginId,
        Version: typeof(AIPlugin).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "RetroSharpProductVersion").Value!,
        RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
        SourcePackage: new SdkPluginSourcePackageDescriptor(
            ImportPath: PluginId,
            Source: ""),
        ResourceDeclarations: [],
        Operations: [],
        Capabilities: [],
        Validators: [],
        TargetLoweringHooks: [],
        Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
        ProgramAnalyzers:
        [
            new SdkPluginProgramAnalyzer(AnalyzerId, AIProgramAnalyzer.Analyze),
        ]);

    /// <summary>The plugin's descriptor, which nothing changes: the same one on every call.</summary>
    public static SdkPluginDescriptor Create() => Descriptor;
}
