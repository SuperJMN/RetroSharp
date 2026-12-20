namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

public sealed class MasterSystemRuntimeMemoryLayoutTests
{
    [Fact]
    public void Reserved_ranges_map_system_ram_and_its_mirror()
    {
        Assert.Equal(new RuntimeRamRange("system RAM", 0xC000, 0x2000), MasterSystemRuntimeMemoryLayout.Ram);
        Assert.Equal(
            [
                ("user locals", (ushort)0xC000, 0x0100),
                ("sprite attribute shadow", (ushort)0xC100, 0x00C0),
                ("interrupt state", (ushort)0xC1C0, 0x0002),
                ("pause seen", (ushort)0xC1C2, 0x0001),
                ("runtime scratch state", (ushort)0xC1C3, 0x0002),
                ("program bank state", (ushort)0xC1C5, 0x0001),
                ("vblank scroll shadow", (ushort)0xC1C6, 0x0002),
                ("vblank state", (ushort)0xC1C8, 0x0001),
                ("tilemap write state", (ushort)0xC200, 0x0037),
                ("user storage", (ushort)0xC237, 0x1CC9),
                ("stack", (ushort)0xDF00, 0x00FC),
                ("mapper register mirror", (ushort)0xDFFC, 0x0004),
                ("RAM mirror", (ushort)0xE000, 0x2000),
            ],
            MasterSystemRuntimeMemoryLayout.ReservedRanges.Select(range => (range.Name, range.Start, range.Length)));
    }

    [Fact]
    public void Ram_mirror_is_the_only_alias_and_covers_all_of_system_ram()
    {
        var alias = Assert.Single(MasterSystemRuntimeMemoryLayout.IntentionalAliases);

        Assert.Equal(MasterSystemRuntimeMemoryLayout.Ram, alias.Canonical);
        Assert.Equal(new RuntimeRamRange("RAM mirror", 0xE000, 0x2000), alias.Alias);
    }

    [Fact]
    public void Stack_grows_down_from_the_mapper_register_mirror()
    {
        Assert.Equal(0xDFFC, MasterSystemRuntimeMemoryLayout.InitialStackPointer);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.MapperRegisterMirror.Start, MasterSystemRuntimeMemoryLayout.Stack.EndExclusive);
        Assert.Equal(0xE000, MasterSystemRuntimeMemoryLayout.MapperRegisterMirror.EndExclusive);
    }

    [Fact]
    public void Mapper_register_mirror_names_each_sega_mapper_register()
    {
        Assert.Equal(
            [
                ("RamControl", (ushort)0xDFFC),
                ("Slot0Bank", (ushort)0xDFFD),
                ("Slot1Bank", (ushort)0xDFFE),
                ("Slot2Bank", (ushort)0xDFFF),
            ],
            MasterSystemRuntimeMemoryLayout.Map.NamedAddresses
                .Where(address => address.Domain == "banking")
                .Select(address => (address.Name, address.Address)));
    }

    [Fact]
    public void Sprite_attribute_shadow_is_one_page_aligned_table_for_64_sprites()
    {
        var shadow = MasterSystemRuntimeMemoryLayout.SpriteAttributeShadow;

        Assert.Equal(0, shadow.Start & 0xFF);
        Assert.Equal(MasterSystemRuntimeMemoryLayout.Sprites.HardwareSpriteCount * 3, shadow.Length);
        Assert.Equal(shadow.Start, MasterSystemRuntimeMemoryLayout.Sprites.YTableStart);
        Assert.Equal(shadow.Start + 64, MasterSystemRuntimeMemoryLayout.Sprites.XPatternTableStart);
        Assert.Equal(MasterSystemTarget.Capabilities.SpriteCount, MasterSystemRuntimeMemoryLayout.Sprites.HardwareSpriteCount);
    }

    [Fact]
    public void Named_addresses_report_their_owning_range()
    {
        Assert.Equal(
            [
                ("sprites", "YTableStart", (ushort)0xC100, "sprite attribute shadow"),
                ("sprites", "XPatternTableStart", (ushort)0xC140, "sprite attribute shadow"),
                ("interrupts", "FramePending", (ushort)0xC1C0, "interrupt state"),
                ("interrupts", "PauseCount", (ushort)0xC1C1, "interrupt state"),
                ("interrupts", "PauseSeen", (ushort)0xC1C2, "pause seen"),
                ("runtime", "WordScratchLow", (ushort)0xC1C3, "runtime scratch state"),
                ("runtime", "WordScratchHigh", (ushort)0xC1C4, "runtime scratch state"),
                ("program-bank", "Current", (ushort)0xC1C5, "program bank state"),
                ("vblank-scroll", "Register8", (ushort)0xC1C6, "vblank scroll shadow"),
                ("vblank-scroll", "Register9", (ushort)0xC1C7, "vblank scroll shadow"),
                ("vblank", "Jobs", (ushort)0xC1C8, "vblank state"),
                ("tilemap-writes", "QueueStart", (ushort)0xC200, "tilemap write state"),
                ("tilemap-writes", "Count", (ushort)0xC236, "tilemap write state"),
                ("banking", "RamControl", (ushort)0xDFFC, "mapper register mirror"),
                ("banking", "Slot0Bank", (ushort)0xDFFD, "mapper register mirror"),
                ("banking", "Slot1Bank", (ushort)0xDFFE, "mapper register mirror"),
                ("banking", "Slot2Bank", (ushort)0xDFFF, "mapper register mirror"),
            ],
            MasterSystemRuntimeMemoryLayout.Map.NamedAddresses.Select(address => (address.Domain, address.Name, address.Address, address.Owner.Name)));
    }

    [Theory]
    [InlineData(0xC0FF, 2)]
    [InlineData(0xC100, 1)]
    [InlineData(0xC236, 1)]
    [InlineData(0xDEFF, 2)]
    [InlineData(0xDF00, 1)]
    [InlineData(0xBFFF, 1)]
    [InlineData(0xC000, 0)]
    public void User_variables_outside_user_ranges_are_rejected(int address, int size)
    {
        MasterSystemRuntimeMemoryLayout.ValidateUserVariable("insideLocals", 0xC0DE, 2);
        MasterSystemRuntimeMemoryLayout.ValidateUserVariable("insideStorage", 0xC237, 2);
        MasterSystemRuntimeMemoryLayout.ValidateUserVariable("storageTail", 0xDEFE, 2);

        var exception = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            MasterSystemRuntimeMemoryLayout.ValidateUserVariable("stray", (ushort)address, size));

        Assert.Contains("Master System user variable 'stray'", exception.Message, StringComparison.Ordinal);
    }
}
