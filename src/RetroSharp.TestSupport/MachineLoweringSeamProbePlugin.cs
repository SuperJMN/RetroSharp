namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// Minimal test-only SDK plugin declaring library-neutral externs (<c>probe_poke(u8)</c>, <c>probe_read()</c>,
/// and <c>probe_read_word()</c>) lowered by each target's <c>MachineExtension</c> seam tests.
/// </summary>
internal static class MachineLoweringSeamProbePlugin
{
    internal const string Import = "Test.MachineProbe";
    internal const string PokeOperationId = "Test.MachineProbe.Poke";
    internal const string ReadOperationId = "Test.MachineProbe.Read";
    internal const string ReadWordOperationId = "Test.MachineProbe.ReadWord";

    internal const string ProgramSource = """
        import RetroSharp.Portable2D;
        import Test.MachineProbe;

        void Touch(u8 v)
        {
            probe_poke(v);
        }

        void Main()
        {
            Video.Init();
            u8 value = probe_read();
            i16 word = probe_read_word();
            u8 wordLo = (u8)word;
            u8 wordHi = (u8)(word >> 8);
            u8 loopSum = 0;
            for (u8 i in 0..2)
            {
                loopSum += 1;
            }
            Touch(0xC3);
            u8 copy = value;
            u8 done = 0;
            Video.WaitVBlank();
            done = 1;
        }
        """;

    internal const string RepeatedArgument = """
        import RetroSharp.Portable2D;
        import Test.MachineProbe;
        void Main()
        {
            Video.Init();
            probe_poke(1);
            probe_poke(probe_read() + 7);
            u8 done = 1;
            while (true) { }
        }
        """;

    internal const string NoWaitProgramSource = """
        import RetroSharp.Portable2D;
        import Test.MachineProbe;

        void Main()
        {
            Video.Init();
            probe_poke(0xC3);
            u8 done = 1;
            while (true)
            {
            }
        }
        """;

    internal static SdkPluginDescriptor Create(params string[] targets) => new(
        Id: Import,
        Version: "1.0.0",
        RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
        SourcePackage: new SdkPluginSourcePackageDescriptor(
            ImportPath: Import,
            Source:
                """
                [intrinsic("Test.MachineProbe.Poke")]
                extern void probe_poke(u8 value);

                [intrinsic("Test.MachineProbe.Read")]
                extern u8 probe_read();

                [intrinsic("Test.MachineProbe.ReadWord")]
                extern i16 probe_read_word();
                """),
        ResourceDeclarations: [],
        Operations:
        [
            new SdkPluginOperationDescriptor(PokeOperationId, SdkPluginReturnKind.Void, 1, SdkPluginOperationCallKind.Statement, [], []),
            new SdkPluginOperationDescriptor(ReadOperationId, SdkPluginReturnKind.U8, 0, SdkPluginOperationCallKind.Value, [], []),
            new SdkPluginOperationDescriptor(ReadWordOperationId, SdkPluginReturnKind.I16, 0, SdkPluginOperationCallKind.Value, [], []),
        ],
        Capabilities: [],
        Validators: [],
        TargetLoweringHooks:
        [
            .. targets.Select(target => new SdkPluginTargetLoweringDescriptor(target, PokeOperationId, _ => { }, [])),
            .. targets.Select(target => SdkPluginTargetLoweringDescriptor.Integer(target, ReadOperationId, _ => { }, [])),
            .. targets.Select(target => SdkPluginTargetLoweringDescriptor.Integer(target, ReadWordOperationId, _ => { }, [])),
        ],
        Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);
}
