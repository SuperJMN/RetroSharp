namespace RetroSharp.Z80Family.Tests;

using RetroSharp.Z80Family;
using Xunit;

public sealed class Z80FamilyDialectTests
{
    public static TheoryData<string, byte[], int> Z80Encodings => new()
    {
        { "LoadAAbsolute", [0x3A, 0x34, 0x12], 13 },
        { "StoreAAbsolute", [0x32, 0x34, 0x12], 13 },
        { "LoadAFromHlIncrement", [0x7E, 0x23], 13 },
        { "StoreAToHlIncrement", [0x77, 0x23], 13 },
        { "LoadAFromHlDecrement", [0x7E, 0x2B], 13 },
        { "StoreAToHlDecrement", [0x77, 0x2B], 13 },
        { "SwapA", [0x07, 0x07, 0x07, 0x07], 16 },
        { "LoadHlFromSpOffset", [0x21, 0xFE, 0xFF, 0x39], 21 },
        { "CopyBBytesFromDeToHl", [0x1A, 0x77, 0x23, 0x13, 0x10, 0xFA], 39 },
        { "DecrementBJumpIfNotZero", [0x10, 0xFC], 13 },
        { "LoadHlAbsolute", [0x2A, 0x34, 0x12], 16 },
        { "StoreHlAbsolute", [0x22, 0x34, 0x12], 16 },
        { "LoadDeAbsolute", [0xED, 0x5B, 0x34, 0x12], 20 },
        { "StoreDeAbsolute", [0xED, 0x53, 0x34, 0x12], 20 },
        { "LoadBcAbsolute", [0xED, 0x4B, 0x34, 0x12], 20 },
        { "SubtractDeFromHl", [0xB7, 0xED, 0x52], 19 },
    };

    public static TheoryData<string, byte[], int> Sm83Encodings => new()
    {
        { "LoadAAbsolute", [0xFA, 0x34, 0x12], 4 },
        { "StoreAAbsolute", [0xEA, 0x34, 0x12], 4 },
        { "LoadAHighPage", [0xF0, 0x44], 3 },
        { "StoreAHighPage", [0xE0, 0x40], 3 },
        { "StoreAHighPageC", [0xE2], 2 },
        { "LoadAFromHlIncrement", [0x2A], 2 },
        { "StoreAToHlIncrement", [0x22], 2 },
        { "LoadAFromHlDecrement", [0x3A], 2 },
        { "StoreAToHlDecrement", [0x32], 2 },
        { "SwapA", [0xCB, 0x37], 2 },
        { "LoadHlFromSpOffset", [0xF8, 0xFE], 3 },
        { "CopyBBytesFromDeToHl", [0x1A, 0x22, 0x13, 0x05, 0x20, 0xFA], 10 },
        { "DecrementBJumpIfNotZero", [0x05, 0x20, 0xFC], 4 },
        { "LoadHlAbsolute", [0x21, 0x34, 0x12, 0x2A, 0x66, 0x6F], 8 },
        { "StoreHlAbsolute", [0x7D, 0xEA, 0x34, 0x12, 0x7C, 0xEA, 0x35, 0x12], 10 },
        { "LoadDeAbsolute", [0xFA, 0x34, 0x12, 0x5F, 0xFA, 0x35, 0x12, 0x57], 10 },
        { "StoreDeAbsolute", [0x7B, 0xEA, 0x34, 0x12, 0x7A, 0xEA, 0x35, 0x12], 10 },
        { "LoadBcAbsolute", [0xFA, 0x34, 0x12, 0x4F, 0xFA, 0x35, 0x12, 0x47], 10 },
        { "SubtractDeFromHl", [0x7D, 0x93, 0x6F, 0x7C, 0x9A, 0x67], 6 },
    };

    [Theory]
    [MemberData(nameof(Z80Encodings))]
    public void Z80_dialect_encodes_each_divergent_operation_with_z80_bytes(string operation, byte[] bytes, int tStates)
    {
        var instruction = Encode(Z80Dialect.Instance, operation);

        Assert.Equal(bytes, instruction.Bytes);
        Assert.Equal(tStates, instruction.Cycles);
        Assert.Equal(Z80FamilyCycleUnit.TStates, Z80Dialect.Instance.CycleUnit);
    }

    [Theory]
    [MemberData(nameof(Sm83Encodings))]
    public void Sm83_dialect_keeps_the_game_boy_encodings(string operation, byte[] bytes, int machineCycles)
    {
        var instruction = Encode(Sm83Dialect.Instance, operation);

        Assert.Equal(bytes, instruction.Bytes);
        Assert.Equal(machineCycles, instruction.Cycles);
        Assert.Equal(Z80FamilyCycleUnit.MachineCycles, Sm83Dialect.Instance.CycleUnit);
    }

    [Theory]
    [InlineData("LoadAHighPage")]
    [InlineData("StoreAHighPage")]
    [InlineData("StoreAHighPageC")]
    public void Z80_dialect_rejects_the_sm83_high_page(string operation)
    {
        // $FFFC-$FFFF are the Sega mapper registers, so a high-page store would switch banks.
        var exception = Assert.Throws<NotSupportedException>(() => Encode(Z80Dialect.Instance, operation));

        Assert.Contains("no SM83 high I/O page", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_cover_every_dialect_operation()
    {
        string[] highPage = ["LoadAHighPage", "StoreAHighPage", "StoreAHighPageC"];
        var operations = typeof(Z80FamilyDialect)
            .GetMethods()
            .Where(method => method.IsAbstract && method.ReturnType == typeof(Z80FamilyInstruction))
            .Select(method => method.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(operations.Except(highPage), Z80Encodings.Select(row => (string)row[0]).Order(StringComparer.Ordinal));
        Assert.Equal(operations, Sm83Encodings.Select(row => (string)row[0]).Order(StringComparer.Ordinal));
    }

    private static Z80FamilyInstruction Encode(Z80FamilyDialect dialect, string operation) => operation switch
    {
        "LoadAAbsolute" => dialect.LoadAAbsolute(0x1234),
        "StoreAAbsolute" => dialect.StoreAAbsolute(0x1234),
        "LoadAHighPage" => dialect.LoadAHighPage(0x44),
        "StoreAHighPage" => dialect.StoreAHighPage(0x40),
        "StoreAHighPageC" => dialect.StoreAHighPageC(),
        "LoadAFromHlIncrement" => dialect.LoadAFromHlIncrement(),
        "StoreAToHlIncrement" => dialect.StoreAToHlIncrement(),
        "LoadAFromHlDecrement" => dialect.LoadAFromHlDecrement(),
        "StoreAToHlDecrement" => dialect.StoreAToHlDecrement(),
        "SwapA" => dialect.SwapA(),
        "LoadHlFromSpOffset" => dialect.LoadHlFromSpOffset(-2),
        "CopyBBytesFromDeToHl" => dialect.CopyBBytesFromDeToHl(),
        "DecrementBJumpIfNotZero" => dialect.DecrementBJumpIfNotZero(-4),
        "LoadHlAbsolute" => dialect.LoadHlAbsolute(0x1234),
        "StoreHlAbsolute" => dialect.StoreHlAbsolute(0x1234),
        "LoadDeAbsolute" => dialect.LoadDeAbsolute(0x1234),
        "StoreDeAbsolute" => dialect.StoreDeAbsolute(0x1234),
        "LoadBcAbsolute" => dialect.LoadBcAbsolute(0x1234),
        "SubtractDeFromHl" => dialect.SubtractDeFromHl(),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    [Fact]
    public void Sm83_dialect_uses_high_page_ldh_for_de_in_hram()
    {
        var load = Sm83Dialect.Instance.LoadDeAbsolute(0xFFF5);
        var store = Sm83Dialect.Instance.StoreDeAbsolute(0xFFF5);
        var loadBc = Sm83Dialect.Instance.LoadBcAbsolute(0xFFF5);

        Assert.Equal([0xF0, 0xF5, 0x5F, 0xF0, 0xF6, 0x57], load.Bytes);
        Assert.Equal(8, load.Cycles);
        Assert.Equal([0x7B, 0xE0, 0xF5, 0x7A, 0xE0, 0xF6], store.Bytes);
        Assert.Equal(8, store.Cycles);
        Assert.Equal([0xF0, 0xF5, 0x4F, 0xF0, 0xF6, 0x47], loadBc.Bytes);
        Assert.Equal(8, loadBc.Cycles);
    }
}
