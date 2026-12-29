namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using Xunit;

/// <summary>
/// Cross-target observable behavior of the <c>bank_read(string table, u16 offset) -&gt; u8</c> hardware work and
/// <see cref="SdkPluginProgramAnalysis.DeclareBankedData"/> (#3346, #4821): 16-bit offsets, byte/word/condition
/// contexts, helper propagation, shared bodies, multi-bank tables (&gt; 16 KiB on GB/SMS/GG and &gt; 8 KiB on NES),
/// and compile-time diagnostics, those of a table named from a declaration
/// (<see cref="SdkPluginProgramAnalysis.DeclareImportedRomTable"/>, #4941) among them. Each target project derives a sealed class naming its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class BankReadTests
{
    private const string DataPluginId = "RetroSharp.Test.BankData";

    internal abstract ITargetUnderTest Target { get; }

    internal static byte PatternByte(int index) => (byte)((index * 37 + (index >> 8) * 13 + 7) & 0xFF);

    internal static byte[] PatternBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = PatternByte(i);
        }

        return data;
    }

    internal static SdkPluginRegistry PluginWith(Action<SdkPluginProgramAnalysis> analyze, string librarySource = "")
    {
        var descriptor = new SdkPluginDescriptor(
            DataPluginId,
            "1",
            SdkPluginDescriptor.StaticCompilerAbi,
            new SdkPluginSourcePackageDescriptor(DataPluginId, librarySource),
            [],
            [],
            [],
            [],
            [],
            SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer(DataPluginId + ".Data", analyze)]);
        return SdkPluginRegistry.Empty.Register(descriptor);
    }

    [Fact]
    public void Reads_bytes_from_banked_data_across_u16_offsets_and_contexts_without_portable2d()
    {
        var payload = PatternBytes(512);
        var romTable = PatternBytes(16);
        var plugins = PluginWith(analysis =>
        {
            analysis.DeclareBankedData("payload", payload);
            analysis.DeclareBankedData("unused_banked", PatternBytes(64));
            analysis.DeclareRomTable("small_rom", romTable);
        });

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            const string PayloadName = "payload";

            u8 ReadViaHelper(string name, u16 at)
            {
                return read_bank(name, at);
            }

            void Main()
            {
                u8 b0 = read_bank("payload", 0);
                u8 b300 = read_bank("payload", 300);
                u8 b400 = read_bank(PayloadName, 400);
                u8 b511 = ReadViaHelper("payload", 511);
                u8 idx8 = 200;
                u8 b200 = read_bank("payload", idx8);
                u8 bSmall = read_bank("small_rom", 9);

                u16 sum = 0;
                u16 i = 250;
                while (i < 266)
                {
                    sum += read_bank("payload", i);
                    i += 1;
                }

                u16 widened = (u16)read_bank("payload", 511) + 256;
                u8 combo = (u8)(read_bank("payload", 10) + read_bank("payload", 300));
                u8 nested = read_bank("payload", read_bank("payload", 0));
                u8 cond = 0;
                if (read_bank("payload", 123) == 206)
                {
                    cond = 1;
                }

                if (false)
                {
                    u8 dead = read_bank("nonexistent_dead", 0);
                }

                u8 done = 1;
            }
            """;

        var expectedSum = 0;
        for (var i = 250; i < 266; i++)
        {
            expectedSum += payload[i];
        }

        Assert.Equal(206, payload[123]);

        var build = Target.Build(source, plugins: plugins);
        var run = Target.RunToDone(build);

        Assert.Equal(payload[0], run.Byte("b0"));
        Assert.Equal(payload[300], run.Byte("b300"));
        Assert.Equal(payload[400], run.Byte("b400"));
        Assert.Equal(payload[511], run.Byte("b511"));
        Assert.Equal(payload[200], run.Byte("b200"));
        Assert.Equal(romTable[9], run.Byte("bSmall"));
        Assert.Equal(expectedSum, run.Word("sum"));
        Assert.Equal(payload[511] + 256, run.Word("widened"));
        Assert.Equal((byte)(payload[10] + payload[300]), run.Byte("combo"));
        Assert.Equal(payload[payload[0]], run.Byte("nested"));
        Assert.Equal(1, run.Byte("cond"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Reads_multi_bank_data_across_8kib_and_16kib_bank_boundaries()
    {
        // 34,000 bytes spans 5 MMC3 R6 banks on NES (8 KiB each) and 3 switchable banks on GB/SMS/GG (16 KiB each),
        // exercising offsets above 32 KiB (bit 15 set) as well as both 8 KiB and 16 KiB bank boundaries.
        var big = PatternBytes(34_000);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("big_data", big));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 c0 = read_bank("big_data", 0);
                u8 c8191 = read_bank("big_data", 8191);
                u8 c8192 = read_bank("big_data", 8192);
                u8 c16383 = read_bank("big_data", 16383);
                u8 c16384 = read_bank("big_data", 16384);
                u8 c32767 = read_bank("big_data", 32767);
                u8 c32768 = read_bank("big_data", 32768);
                u8 cLast = read_bank("big_data", 33999);

                u16 sum8k = 0;
                u16 i = 8190;
                while (i < 8196)
                {
                    sum8k += read_bank("big_data", i);
                    i += 1;
                }

                u16 sum16k = 0;
                u16 j = 16381;
                while (j < 16387)
                {
                    sum16k += read_bank("big_data", j);
                    j += 1;
                }

                u16 sum32k = 0;
                u16 k = 32765;
                while (k < 32771)
                {
                    sum32k += read_bank("big_data", k);
                    k += 1;
                }

                u8 done = 1;
            }
            """;

        var expected8k = 0;
        for (var i = 8190; i < 8196; i++) expected8k += big[i];
        var expected16k = 0;
        for (var j = 16381; j < 16387; j++) expected16k += big[j];
        var expected32k = 0;
        for (var k = 32765; k < 32771; k++) expected32k += big[k];

        var build = Target.Build(source, plugins: plugins);
        var run = Target.RunToDone(build);

        Assert.Equal(big[0], run.Byte("c0"));
        Assert.Equal(big[8191], run.Byte("c8191"));
        Assert.Equal(big[8192], run.Byte("c8192"));
        Assert.Equal(big[16383], run.Byte("c16383"));
        Assert.Equal(big[16384], run.Byte("c16384"));
        Assert.Equal(big[32767], run.Byte("c32767"));
        Assert.Equal(big[32768], run.Byte("c32768"));
        Assert.Equal(big[33999], run.Byte("cLast"));
        Assert.Equal(expected8k, run.Word("sum8k"));
        Assert.Equal(expected16k, run.Word("sum16k"));
        Assert.Equal(expected32k, run.Word("sum32k"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Reads_max_64kib_banked_data_and_avoids_derived_label_collisions()
    {
        // Full 64 KiB boundary (65,536 bytes): 4 switchable 16 KiB banks on GB/SMS/GG (including chunk 3 >= $C000)
        // and 8 switchable 8 KiB MMC3 R6 banks on NES (exercising board promotion), coexisting with tables whose
        // names match the old unsuffixed collision targets (#4821).
        var big = PatternBytes(65_536);
        var chunk0 = PatternBytes(16);
        var bankChunks = PatternBytes(16);
        var r6Read = PatternBytes(16);
        var r6Banks = PatternBytes(16);
        chunk0[3] = 0xA1;
        bankChunks[4] = 0xB2;
        r6Read[5] = 0xC3;
        r6Banks[6] = 0xD4;
        var plugins = PluginWith(analysis =>
        {
            analysis.DeclareBankedData("big", big);
            analysis.DeclareBankedData("big_chunk0", chunk0);
            analysis.DeclareBankedData("big_bank_chunks", bankChunks);
            analysis.DeclareBankedData("big_r6_read", r6Read);
            analysis.DeclareBankedData("big_r6_banks", r6Banks);
        });

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 b0 = read_bank("big", 0);
                u8 b16k = read_bank("big", 16384);
                u8 b32k = read_bank("big", 32768);
                u8 b49151 = read_bank("big", 49151);
                u8 b49152 = read_bank("big", 49152);
                u8 bMax = read_bank("big", 65535);
                u8 s0 = read_bank("big_chunk0", 3);
                u8 s1 = read_bank("big_bank_chunks", 4);
                u8 s2 = read_bank("big_r6_read", 5);
                u8 s3 = read_bank("big_r6_banks", 6);
                u8 done = 1;
            }
            """;

        var build = Target.Build(source, plugins: plugins);
        var run = Target.RunToDone(build);

        Assert.Equal(big[0], run.Byte("b0"));
        Assert.Equal(big[16384], run.Byte("b16k"));
        Assert.Equal(big[32768], run.Byte("b32k"));
        Assert.Equal(big[49151], run.Byte("b49151"));
        Assert.Equal(big[49152], run.Byte("b49152"));
        Assert.Equal(big[65535], run.Byte("bMax"));
        Assert.Equal(0xA1, run.Byte("s0"));
        Assert.Equal(0xB2, run.Byte("s1"));
        Assert.Equal(0xC3, run.Byte("s2"));
        Assert.Equal(0xD4, run.Byte("s3"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Reads_from_shared_body_preserve_arguments_and_return_value()
    {
        var payload = PatternBytes(600);
        var plugins = PluginWith(analysis => analysis.DeclareBankedData("payload", payload));

        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            u8 ReadSum(u16 a, u16 b)
            {
                u8 x = read_bank("payload", a);
                u8 y = read_bank("payload", b);
                u8 z = read_bank("payload", a + 1);
                return (u8)(x + y + z);
            }

            void Main()
            {
                u8 r0 = ReadSum(10, 300);
                u8 r1 = ReadSum(120, 450);
                u8 r2 = ReadSum(255, 598);
                u8 r3 = ReadSum(0, 599);
                u8 done = 1;
            }
            """;

        var build = Target.Build(source, plugins: plugins);
        var run = Target.RunToDone(build);

        Assert.Equal((byte)(payload[10] + payload[300] + payload[11]), run.Byte("r0"));
        Assert.Equal((byte)(payload[120] + payload[450] + payload[121]), run.Byte("r1"));
        Assert.Equal((byte)(payload[255] + payload[598] + payload[256]), run.Byte("r2"));
        Assert.Equal((byte)(payload[0] + payload[599] + payload[1]), run.Byte("r3"));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Rejects_unknown_table_name_with_diagnostic()
    {
        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            void Main()
            {
                u8 b = read_bank("missing_table", 0);
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => Target.Build(source), DiagnosticCodes.ExternIntrinsicCall, "\"missing_table\"");

        Assert.Equal("read_bank argument 1 names ROM data table 'missing_table', which is not declared in this build. Use the name of a declared table.", error.Message);
    }

    [Fact]
    public void Rejects_non_string_first_parameter_on_bank_read_extern()
    {
        const string source = """
            [intrinsic("bank_read")]
            pure extern u8 read_bank(u8 table, u16 offset);

            void Main()
            {
                u8 b = read_bank(0, 0);
            }
            """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => Target.Build(source));
        Assert.Contains(error.Diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCodes.ExternIntrinsicDeclaration
            && diagnostic.Message.Contains("string", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("empty", "1..65536")]
    [InlineData("too-big", "1..65536")]
    [InlineData("keyword", "identifier that is not a keyword")]
    public void DeclareBankedData_rejects_invalid_name_or_size(string kind, string expectedReason)
    {
        var plugins = PluginWith(analysis =>
        {
            switch (kind)
            {
                case "empty":
                    analysis.DeclareBankedData("bad_empty", []);
                    break;
                case "too-big":
                    analysis.DeclareBankedData("bad_big", new byte[65_537]);
                    break;
                default:
                    analysis.DeclareBankedData("if", [1]);
                    break;
            }
        });

        var error = Assert.Throws<InternalCompilerError>(() => Target.Build("void Main() { }", plugins: plugins));
        Assert.Contains("broke the plugin API's contract", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedReason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_reachable_read_of_a_table_named_from_a_declaration_that_no_machine_extension_fills()
    {
        var plugins = PluginWith(analysis => analysis.DeclareImportedRomTable("one_tiles", Global(analysis, "One")));

        var error = DiagnosticAssert.ThrowsAt(
            () => Target.Build(ImportingOne("u8 b = read_bank(\"one_tiles\", 0);"), OneWorld(), plugins: plugins),
            DiagnosticCodes.ExternIntrinsicCall, "\"one_tiles\"");

        Assert.Contains("read_bank argument 1 names ROM data table 'one_tiles'", error.Message);
        Assert.Contains("'One'", error.Message);
        Assert.Contains("No machine extension fills this table on", error.Message);
    }

    [Fact]
    public void Builds_an_unreachable_read_of_a_table_named_from_a_declaration_that_no_machine_extension_fills()
    {
        var plugins = PluginWith(analysis => analysis.DeclareImportedRomTable("one_tiles", Global(analysis, "One")));

        var build = Target.Build(ImportingOne("") + "void Never() { u8 c = read_bank(\"one_tiles\", 0); }", OneWorld(), plugins: plugins);

        Assert.NotEmpty(build.Rom);
    }

    [Fact]
    public void Rejects_a_table_named_from_a_declaration_whose_name_another_table_takes()
    {
        var plugins = PluginWith(analysis =>
        {
            analysis.DeclareBankedData("one_tiles", [1, 2, 3]);
            analysis.DeclareImportedRomTable("one_tiles", Global(analysis, "One"));
        });

        var error = Assert.Throws<InternalCompilerError>(() => Target.Build(ImportingOne(""), OneWorld(), plugins: plugins));

        Assert.Contains("'one_tiles' is declared twice", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("if", "identifier that is not a keyword")]
    [InlineData("main_tiles", "which is no top-level variable of its program view")]
    public void DeclareImportedRomTable_rejects_an_invalid_name_or_a_symbol_that_is_no_top_level_variable(string name, string expectedReason)
    {
        var plugins = PluginWith(analysis => analysis.DeclareImportedRomTable(name, analysis.View.Declarations.Single(symbol => symbol.Name == "Main")));

        var error = Assert.Throws<InternalCompilerError>(() => Target.Build("void Main() { }", plugins: plugins));

        Assert.Contains("broke the plugin API's contract", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedReason, error.Message, StringComparison.Ordinal);
    }

    private static SdkPluginSymbol Global(SdkPluginProgramAnalysis analysis, string name) =>
        analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global } && symbol.Name == name);

    // A directory with the map one.tmj, which ImportingOne's program declares as One.
    private static string OneWorld() =>
        CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", [.. Enumerable.Range(0, 20 * 18).Select(cell => 1 + cell % 3)], []));

    private static string ImportingOne(string body) =>
        $$"""
            import RetroSharp.Portable2D;

            [intrinsic("bank_read")]
            pure extern u8 read_bank(string table, u16 offset);

            SceneAsset One = Scene.Load("one.tmj");

            void Main()
            {
                {{body}}
                u8 done = 1;
            }

            """;
}
