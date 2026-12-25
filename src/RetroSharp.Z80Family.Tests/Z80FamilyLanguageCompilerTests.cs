namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using Xunit;

public sealed class Z80FamilyLanguageCompilerTests
{
    private const ushort UserLocalsStart = 0xC000;
    private const int UserLocalsLength = 0xE0;
    private const ushort WordScratch = UserLocalsStart + UserLocalsLength + 2;
    private const string Subroutine = "Step";

    // Expressions, a loop, both arms of an if, an inlined value helper, and a real subroutine call.
    private const string Source = """
                                  u8 Twice(u8 value) => value + value;

                                  void Step(u8 amount) {
                                      u8 next = amount + 1;
                                      next += 2;
                                      next += 3;
                                      next += 4;
                                      next += 5;
                                      next += 6;
                                      next += 7;
                                      next += 8;
                                      next += 9;
                                      next += 10;
                                      next += 11;
                                  }

                                  void Main() {
                                      u8 total = 0;
                                      u8 i = 0;
                                      while (i < 4) {
                                          if (i == 2) {
                                              total = total + Twice(i);
                                          } else {
                                              total = total + 1;
                                          }
                                          Step(total);
                                          i = i + 1;
                                      }
                                      Step(total);
                                  }
                                  """;

    [Fact]
    public void Pure_language_program_compiles_with_the_z80_dialect_and_a_test_port()
    {
        var builder = new FlatBuilder(Z80Dialect.Instance);
        var port = new NoHardwareTargetLowering();
        var core = Compile(builder, port);

        var bytes = builder.Build();

        Assert.Contains(core.UserVariables, variable => variable.Name.EndsWith("total", StringComparison.Ordinal));
        Assert.All(core.UserVariables, variable =>
            Assert.InRange(variable.Address, UserLocalsStart, (ushort)(UserLocalsStart + UserLocalsLength - 1)));
        // Locals are reached with the Z80 forms of LD (nn),A and LD A,(nn), never the SM83 ones.
        Assert.True(ContainsAbsoluteAccess(bytes, 0x32, core.UserVariables), "expected LD (nn),A on a local");
        Assert.True(ContainsAbsoluteAccess(bytes, 0x3A, core.UserVariables), "expected LD A,(nn) on a local");
        Assert.False(ContainsAbsoluteAccess(bytes, 0xEA, core.UserVariables), "SM83 LD (nn),A leaked into Z80 code");
        Assert.False(ContainsAbsoluteAccess(bytes, 0xFA, core.UserVariables), "SM83 LD A,(nn) leaked into Z80 code");
        // The subroutine is entered with CALL nn.
        Assert.True(builder.TryLabelAddress(RetroSharp.Sdk.SdkSubroutineBody.Label(Subroutine), out var entry));
        Assert.True(
            ContainsSequence(bytes, [0xCD, (byte)entry, (byte)(entry >> 8)]),
            "expected CALL to the subroutine entry");
    }

    [Fact]
    public void The_same_program_differs_only_in_dialect_encodings()
    {
        var sm83 = new FlatBuilder(Sm83Dialect.Instance);
        var z80 = new FlatBuilder(Z80Dialect.Instance);
        Compile(sm83, new NoHardwareTargetLowering());
        Compile(z80, new NoHardwareTargetLowering());

        var sm83Bytes = sm83.Build();
        var z80Bytes = z80.Build();

        // LD A,(nn) and LD (nn),A are three bytes in both dialects, so the layouts line up.
        Assert.Equal(sm83Bytes.Length, z80Bytes.Length);
        var differences = Enumerable.Range(0, sm83Bytes.Length)
            .Where(index => sm83Bytes[index] != z80Bytes[index])
            .Select(index => (sm83Bytes[index], z80Bytes[index]))
            .Distinct()
            .ToArray();
        Assert.NotEmpty(differences);
        Assert.All(differences, pair => Assert.Contains(pair, new[] { ((byte)0xFA, (byte)0x3A), ((byte)0xEA, (byte)0x32) }));
    }

    // The compiler's own decision for the program, which shares the one function written to be shared.
    private static SharedBodyPlan SharedBodyOf(ProgramFunctions functions)
    {
        var plan = LanguageFrontend.SharedBodies(
            functions,
            new Dictionary<string, string>());
        Assert.Equal([Subroutine], plan.Bodies.Select(body => body.Name));
        return plan;
    }

    private static Z80FamilyLanguageCompiler Compile(FlatBuilder builder, NoHardwareTargetLowering port)
    {
        var program = new RetroSharpParser().Parse(Source).Value;
        var functions = LanguageFrontend.FunctionsByName(program);
        var core = new Z80FamilyLanguageCompiler(
            builder,
            new Z80FamilyLanguageProgram(
                functions,
                program.Enums.ToDictionary(enumeration => enumeration.Name, StringComparer.Ordinal),
                program.Structs.ToDictionary(structure => structure.Name, StringComparer.Ordinal),
                new Dictionary<string, CompilerGeneratedRomTable>(),
                new TargetIntrinsicCatalog("z80-test", "Z80 test", []),
                SharedBodyOf(functions),
                program.Declarations,
                new Dictionary<string, RetroSharp.Sdk.CompilerModel.UserStorageGroup>()),
            new Z80FamilyStorageLayout(
                new RuntimeRamRange("user locals", UserLocalsStart, UserLocalsLength),
                null,
                WordScratch,
                "Z80 test",
                "RAM"),
            port,
            "Z80 test");
        core.EmitMain(functions["Main"].Block);

        // The target owns where the bodies go; a flat test target emits them right after main.
        core.EmitSubroutines();
        return core;
    }

    private static bool ContainsAbsoluteAccess(byte[] bytes, byte opcode, IReadOnlyList<Z80FamilyUserVariable> variables) =>
        Enumerable.Range(0, bytes.Length - 2).Any(index =>
            bytes[index] == opcode
            && variables.Any(variable => bytes[index + 1] == (byte)variable.Address && bytes[index + 2] == variable.Address >> 8));

    // A target with no hardware: it owns no calls, values or tables, and records subroutine bodies.
    private sealed class NoHardwareTargetLowering : IZ80FamilyTargetLowering
    {
        public bool TryEmitCall(FunctionCall call) => false;

        public bool TryEmitValueCall(FunctionCall call) => false;

        public bool TryEmitWordValueCall(FunctionCall call) => false;

        public void ValidateNarrowing(ExpressionSyntax expression, string destinationType)
        {
        }


        public void EnterForBody(ForSyntax loop)
        {
        }

        public void LeaveForBody()
        {
        }

        public void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
        {
        }

        public void LeaveExpandedCall()
        {
        }

        public bool IsBankedTable(string label) => false;
        public void EmitPlacedTableByteRead(string label) => throw new InvalidOperationException();

        public bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit) => false;
    }

    private sealed class FlatBuilder(Z80FamilyDialect dialect) : Z80FamilyBuilder(dialect, new Z80FamilyFlatBankingModel(0x0100))
    {
        protected override string LabelScope => "test ROM";
    }
}
