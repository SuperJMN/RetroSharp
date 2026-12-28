namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class BatteryRamWorkTests
{
    private static readonly TargetIntrinsicCatalog BatteryRamCatalog = new(
        "test",
        "test",
        TargetIntrinsicCatalog.BatteryRam);

    [Fact]
    public void SubstituteSize_replaces_battery_ram_bytes_folds_wrappers_and_preserves_unrelated_functions()
    {
        const string source = """
            [intrinsic("battery_ram_bytes")]
            pure extern i16 ram_bytes();

            inline u16 Half() => (u16)(ram_bytes() >> 1);

            u16 At(u16 offset) => Half() + offset;

            u16 Offset() => At(6);

            u8 Pick() => ram_bytes() == 2048 ? 1 : 2;

            u8 Unrelated(u8 x) => x + 1;

            void Main()
            {
                u16 a = Offset();
                u8 b = Pick();
                u8 c = Unrelated(b);
            }
            """;

        var lowered = Lower(source);
        var originalUnrelated = lowered.Functions.Single(f => f.Name == "Unrelated");

        var partitioned = BatteryRamWork.SubstituteSize(lowered, BatteryRamCatalog, 2048);
        var full = BatteryRamWork.SubstituteSize(lowered, BatteryRamCatalog, 8192);

        Assert.Same(originalUnrelated, partitioned.Functions.Single(f => f.Name == "Unrelated"));
        Assert.Same(originalUnrelated, full.Functions.Single(f => f.Name == "Unrelated"));
        Assert.Equal(1030, ReturnConstantInt(partitioned, "Offset"));
        Assert.Equal(4102, ReturnConstantInt(full, "Offset"));
        Assert.Equal(1, ReturnConstantInt(partitioned, "Pick"));
        Assert.Equal(2, ReturnConstantInt(full, "Pick"));
    }

    [Fact]
    public void SubstituteSize_returns_same_program_when_intrinsic_is_absent()
    {
        const string source = """
            void Main()
            {
                u8 x = 1;
            }
            """;

        var lowered = Lower(source);

        Assert.Same(lowered, BatteryRamWork.SubstituteSize(lowered, BatteryRamCatalog, 2048));
    }

    [Fact]
    public void IsCalledBy_ignores_battery_ram_bytes_when_no_transfer_intrinsic_is_called()
    {
        const string sizeOnly = """
            [intrinsic("battery_ram_bytes")]
            pure extern i16 ram_bytes();

            void Main()
            {
                i16 bytes = ram_bytes();
            }
            """;
        const string withRead = """
            [intrinsic("battery_ram_bytes")]
            pure extern i16 ram_bytes();

            [intrinsic("battery_ram_read")]
            extern u8 ram_read(u16 at);

            void Main()
            {
                u8 value = ram_read((u16)(ram_bytes() >> 1));
            }
            """;

        var sizeOnlyProgram = Lower(sizeOnly);
        var withReadProgram = Lower(withRead);

        Assert.False(BatteryRamWork.IsCalledBy(LanguageFrontend.FunctionsByName(sizeOnlyProgram), BatteryRamCatalog));
        Assert.True(BatteryRamWork.IsCalledBy(LanguageFrontend.FunctionsByName(withReadProgram), BatteryRamCatalog));
    }

    private static ProgramSyntax Lower(string source)
    {
        var parsed = new RetroSharpParser().Parse(new SourceFile("ram.rcs", source)).Value;
        return LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(parsed));
    }

    private static int ReturnConstantInt(ProgramSyntax program, string functionName)
    {
        var function = program.Functions.Single(f => f.Name == functionName);
        var returned = Assert.Single(function.Block.Statements.OfType<ReturnSyntax>());
        var unwrapped = returned.Expression.Value is CastSyntax cast ? cast.Expression : returned.Expression.Value;
        var constant = Assert.IsType<ConstantSyntax>(unwrapped);
        var text = constant.Value?.ToString() ?? string.Empty;
        foreach (var suffix in new[] { "u16", "i16", "u8", "i8" })
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                text = text[..^suffix.Length];
                break;
            }
        }

        return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }
}
