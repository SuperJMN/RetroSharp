namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json;
using RetroSharp.MasterSystem;
using Xunit;

public sealed class MasterSystemRuntimeAbiProjectionTests
{
    private static readonly byte[] Rom = MinimalMasterSystemRom.Build();

    [Fact]
    public void Projection_names_every_range_and_carries_the_constants_and_user_variables()
    {
        using var document = JsonDocument.Parse(MasterSystemRuntimeAbiProjection.Serialize(Rom, [new("playerX", "i16", 0xC000, 2)], [], []));
        var root = document.RootElement;
        Assert.Equal("retrosharp.sms.runtime-abi", root.GetProperty("contract").GetString());
        var variable = Assert.Single(root.GetProperty("userVariables").EnumerateArray());
        Assert.Equal(
            ("playerX", "i16", 0xC000, 2),
            (variable.GetProperty("name").GetString(),
                variable.GetProperty("type").GetString(),
                variable.GetProperty("address").GetInt32(),
                variable.GetProperty("size").GetInt32()));

        Assert.Equal(
            ["UserLocals", "SpriteAttributeShadow", "InterruptState", "PauseSeenState", "RuntimeScratchState", "ProgramBankState", "VBlankScrollState", "VBlankState", "TilemapWriteState", "UserStorage", "Stack", "MapperRegisterMirror", "RamMirror"],
            root.GetProperty("ranges").EnumerateArray().Select(range => range.GetProperty("id").GetString()!));

        var constants = root.GetProperty("constants").EnumerateArray().ToDictionary(
            item => item.GetProperty("name").GetString()!,
            item => item.GetProperty("value").GetInt32(),
            StringComparer.Ordinal);
        Assert.Equal(64, constants["sprites.HardwareSpriteCount"]);
        Assert.Equal(0xC1, constants["sprites.ShadowPage"]);
        Assert.Equal(0xDFFC, constants["stack.InitialStackPointer"]);
    }

    [Fact]
    public void User_variables_outside_user_locals_are_rejected()
    {
        var exception = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            MasterSystemRuntimeAbiProjection.Serialize(Rom, [new MasterSystemRuntimeUserVariable("stray", "u8", 0xC100, 1)], [], []));

        Assert.Contains("Master System user variable 'stray'", exception.Message, StringComparison.Ordinal);
    }
}
