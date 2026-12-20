namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;

// ADR 0004: Z80-family code emits raw opcodes only when the SM83 and the Z80 encode them the same.
// Every opcode whose byte means something else on the other CPU goes through the dialect. The guard
// reads every Emit call (also across lines), decodes its literal bytes as an SM83 instruction stream,
// and checks the opcodes passed to jump helpers and written into the builder's byte list. Byte arrays
// that are data rather than emitted code are not scanned.
public sealed partial class Z80FamilyDialectArchitectureTests
{
    // Shared Z80-family code and Game Boy lowering. Master System lowering is Z80-only code and may
    // use Z80 instructions directly.
    private static readonly string[] GuardedSourceDirectories =
    [
        "src/RetroSharp.GameBoy",
        "src/RetroSharp.Z80Family",
    ];

    private const string DialectSource = "src/RetroSharp.Z80Family/Z80FamilyDialect.cs";

    // Opcodes the two CPUs decode differently: LD (HL±) forms, LDH forms, LD (nn),A / LD A,(nn),
    // LD HL,SP+e, LD (nn),SP, STOP/DJNZ, RETI/EXX, ADD SP,e, and the Z80-only opcodes that are
    // illegal on the SM83 (OUT/IN, IX/IY/ED prefixes, EX (SP),HL, EX DE,HL, and the parity
    // conditional calls).
    private static readonly HashSet<int> DivergentOpcodes =
    [
        0x22, 0x2A, 0x32, 0x3A, 0xE0, 0xF0, 0xE2, 0xF2, 0xEA, 0xFA, 0xF8, 0x08, 0x10, 0xD9, 0xE8,
        0xD3, 0xDB, 0xDD, 0xED, 0xFD, 0xE3, 0xE4, 0xEB, 0xEC, 0xF4, 0xFC,
    ];

    private static readonly HashSet<int> PortableRelativeJumps = [0x18, 0x20, 0x28, 0x30, 0x38];

    // JP and CALL with the conditions both CPUs share; the parity conditions exist only on the Z80.
    private static readonly HashSet<int> PortableAbsoluteJumps = [0xC3, 0xC2, 0xCA, 0xD2, 0xDA, 0xCD, 0xC4, 0xCC, 0xD4, 0xDC];

    [Fact]
    public void Divergent_opcodes_are_emitted_only_by_the_dialect()
    {
        var root = TestRepository.Root();
        var violations = GuardedSourceDirectories
            .Select(directory => Path.Combine(root, directory))
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !Path.GetRelativePath(root, path).Replace('\\', '/').Equals(DialectSource, StringComparison.Ordinal))
            .SelectMany(path => Violations(File.ReadAllText(path)).Select(violation => $"{Path.GetRelativePath(root, path)}: {violation}"))
            .ToArray();

        Assert.Empty(violations);
    }

    [Theory]
    [InlineData("builder.Emit(0x22); // LD (HL+),A")]
    [InlineData("builder.Emit(0xE0, 0x40);")]
    [InlineData("builder.Emit(0xFA, 0x00, 0xC0);")]
    [InlineData("builder.Emit(0xCB, 0x37);")]
    [InlineData("builder.Emit(0x7E, 0x22);")]
    [InlineData("builder.Emit(0x3E, 0x01, 0xE0, 0x40);")]
    [InlineData("builder.Emit(\n    0x1A, // LD A,(DE)\n    0x2A);")]
    [InlineData("builder.Emit((byte)0x2A);")]
    [InlineData("builder.JumpRelative(0x10, label);")]
    [InlineData("builder.JumpAbsolute(0xEA, label);")]
    [InlineData("builder.JumpAbsolute(0xE4, label); // CALL PO on the Z80")]
    [InlineData("Bytes.Add(0xE0);")]
    [InlineData("builder.Emit(0xD9);")]
    public void Guard_flags_divergent_raw_emission(string source)
    {
        Assert.NotEmpty(Violations(source));
    }

    [Theory]
    [InlineData("builder.Emit(0xCB, 0x3F); // SRL A")]
    [InlineData("builder.Emit(0x3E, 0x22); // LD A,$22")]
    [InlineData("builder.Emit(0x21, 0x2A, 0xE0); // LD HL,$E02A")]
    [InlineData("builder.Emit(0x77);")]
    [InlineData("builder.Emit(0xC3, 0x00, 0x00);")]
    [InlineData("builder.JumpRelative(0x20, label);")]
    [InlineData("builder.JumpAbsolute(0xCA, label);")]
    [InlineData("builder.JumpAbsolute(0xCD, label); // CALL")]
    [InlineData("builder.StoreAToHlIncrement();")]
    [InlineData("Bytes.Add(0xF5); // PUSH AF")]
    public void Guard_accepts_portable_raw_emission(string source)
    {
        Assert.Empty(Violations(source));
    }

    // ADR 0004: the library compiles the language model for Z80-family targets; it never depends on a
    // target, the SDK plugins or the CLI.
    [Fact]
    public void Z80_family_library_references_only_the_language_model()
    {
        var project = System.Xml.Linq.XDocument.Load(Path.Combine(
            TestRepository.Root(),
            "src/RetroSharp.Z80Family/RetroSharp.Z80Family.csproj"));
        var references = project.Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/')))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal<string>(
            [
                "RetroSharp.Core",
                "RetroSharp.Language.Frontend",
                "RetroSharp.Parser",
                "RetroSharp.Sdk.CompilerModel",
                "RetroSharp.Sdk.Frontend",
            ],
            references);
    }

    private static IEnumerable<string> Violations(string source)
    {
        foreach (Match call in EmitCall().Matches(source))
        {
            var bytes = LiteralBytes(call.Groups["args"].Value);
            for (var index = 0; index < bytes.Count;)
            {
                var opcode = bytes[index];
                if (DivergentOpcodes.Contains(opcode) || (opcode == 0xCB && index + 1 < bytes.Count && bytes[index + 1] is >= 0x30 and <= 0x37))
                {
                    yield return $"divergent opcode 0x{opcode:X2} in {Condense(call.Value)}";
                }

                index += Sm83Length(opcode);
            }
        }

        foreach (Match jump in JumpCall().Matches(source))
        {
            var opcode = Convert.ToInt32(jump.Groups["opcode"].Value, 16);
            var portable = jump.Groups["kind"].Value == "Relative" ? PortableRelativeJumps : PortableAbsoluteJumps;
            if (!portable.Contains(opcode))
            {
                yield return $"non-portable jump opcode 0x{opcode:X2} in {Condense(jump.Value)}";
            }
        }

        foreach (Match write in ByteWrite().Matches(source))
        {
            var opcode = Convert.ToInt32(write.Groups["opcode"].Value, 16);
            if (DivergentOpcodes.Contains(opcode))
            {
                yield return $"divergent opcode 0x{opcode:X2} in {Condense(write.Value)}";
            }
        }
    }

    // Literal bytes of an Emit argument list, in order, up to the first argument that is not a
    // literal; a non-literal operand ends the decodable stream.
    private static List<int> LiteralBytes(string arguments)
    {
        var bytes = new List<int>();
        foreach (var argument in Regex.Replace(arguments, "//[^\n]*", string.Empty).Split(','))
        {
            var match = HexLiteral().Match(argument);
            if (!match.Success)
            {
                break;
            }

            bytes.Add(Convert.ToInt32(match.Groups["hex"].Value, 16));
        }

        return bytes;
    }

    private static int Sm83Length(int opcode) => opcode switch
    {
        0xCB or 0x10 or 0x18 or 0x20 or 0x28 or 0x30 or 0x38 or 0xE0 or 0xF0 or 0xE8 or 0xF8 => 2,
        0x06 or 0x0E or 0x16 or 0x1E or 0x26 or 0x2E or 0x36 or 0x3E => 2,
        0xC6 or 0xCE or 0xD6 or 0xDE or 0xE6 or 0xEE or 0xF6 or 0xFE => 2,
        0x01 or 0x11 or 0x21 or 0x31 or 0x08 or 0xEA or 0xFA => 3,
        0xC2 or 0xC3 or 0xCA or 0xD2 or 0xDA or 0xC4 or 0xCC or 0xCD or 0xD4 or 0xDC => 3,
        _ => 1,
    };

    private static string Condense(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    [GeneratedRegex(@"\bEmit\(\s*(?<args>[^()]*(?:\([^()]*\)[^()]*)*)\)")]
    private static partial Regex EmitCall();

    [GeneratedRegex(@"^\s*(?:\(\s*byte\s*\)\s*)?0x(?<hex>[0-9A-Fa-f]{1,2})\s*$")]
    private static partial Regex HexLiteral();

    [GeneratedRegex(@"\bJump(?<kind>Relative|Absolute)\(\s*0x(?<opcode>[0-9A-Fa-f]{2})\b")]
    private static partial Regex JumpCall();

    [GeneratedRegex(@"\bBytes\.Add\(\s*0x(?<opcode>[0-9A-Fa-f]{2})\b")]
    private static partial Regex ByteWrite();
}
