namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using Xunit;

public sealed class RuntimeMemoryMapTests
{
    private static class Layout
    {
        internal static readonly RuntimeRamRange Locals = new("user locals", 0x0000, 0x10);
        internal static readonly RuntimeRamRange State = new("runtime state", 0x0010, 0x10);
        internal static readonly RuntimeRamRange Storage = new("user storage", 0x0020, 0x10);
        internal static readonly RuntimeRamRange Echo = new("state echo", 0x0040, 0x10);

        // Not a reserved range: it names no symbol.
        internal static readonly RuntimeRamRange Scratch = new("scratch", 0x0030, 0x10);

        internal static class Video
        {
            internal const ushort Mode = 0x0012;
            internal const byte Flags = 0x11;
            internal const int NotAnAddress = 0x0013;
        }

        internal static class Audio
        {
            internal const ushort Volume = 0x0011;
            internal const ushort Tick = 0x0010;
        }
    }

    private static readonly RuntimeMemoryAddressAlias SharedFlags = new("flags", 0x0011, ["video.Flags", "audio.Volume"]);

    internal static RuntimeMemoryMap Map(
        RuntimeRamRange[]? ranges = null,
        RuntimeRamRange? userLocals = null,
        RuntimeMemoryRangeAlias[]? rangeAliases = null,
        RuntimeMemoryAddressAlias[]? addressAliases = null,
        (string, Type)[]? domains = null,
        Action? validateTarget = null,
        RuntimeRamRange? userStorage = null,
        RuntimeRamRange? userFastLocals = null) =>
        new(
            "Test",
            typeof(Layout),
            ranges ?? [Layout.Locals, Layout.State, Layout.Echo],
            userLocals ?? Layout.Locals,
            "test RAM",
            domains ?? [("video", typeof(Layout.Video)), ("audio", typeof(Layout.Audio))],
            [typeof(byte), typeof(ushort)],
            rangeAliases ?? [new("state echo", Layout.State, Layout.Echo)],
            addressAliases ?? [SharedFlags],
            validateTarget,
            userStorage,
            userFastLocals);

    [Fact]
    public void Map_names_ranges_after_their_fields_and_addresses_after_their_domains()
    {
        var map = Map();

        map.Validate();
        Assert.Equal(
            [
                ("audio", "Tick", (ushort)0x0010, "State"),
                ("audio", "Volume", (ushort)0x0011, "State"),
                ("video", "Flags", (ushort)0x0011, "State"),
                ("video", "Mode", (ushort)0x0012, "State"),
            ],
            map.NamedAddresses.Select(address => (address.Domain, address.Name, address.Address, map.RangeId(address.Owner))));
        Assert.Equal(
            [
                ("Locals", (ushort)0x0000),
                ("State", (ushort)0x0010),
                ("Echo", (ushort)0x0040),
                ("audio.Tick", (ushort)0x0010),
                ("audio.Volume", (ushort)0x0011),
                ("video.Flags", (ushort)0x0011),
                ("video.Mode", (ushort)0x0012),
            ],
            map.Symbols());
    }

    public static TheoryData<string, Action> InvalidMaps => new()
    {
        { "Test runtime address video.Mode at 0012 must belong to exactly one reserved range.", () => Map(ranges: [Layout.Locals, Layout.Echo]) },
        { "Test runtime address video.Mode at 0012 must belong to exactly one reserved range.", () => Map(ranges: [Layout.Locals, Layout.State, Layout.Echo, new("double", 0x0012, 1)]) },
        { "Test runtime range 'empty' must have a positive length.", () => Map(ranges: [Layout.Locals, Layout.State, Layout.Echo, new("empty", 0x0060, 0)]).Validate() },
        { "Test runtime range state echo 0040-004F overlaps late 004F-0050.", () => Map(ranges: [Layout.Locals, Layout.State, Layout.Echo, new("late", 0x004F, 2)]).Validate() },
        { "Test user locals must end where target-owned runtime state begins.", () => Map(userLocals: Layout.Locals with { Length = 0x0F }).Validate() },
        { "Test user storage must be a distinct reserved range.", () => Map(userStorage: Layout.Storage).Validate() },
        { "Test user storage must be a distinct reserved range.", () => Map(userStorage: Layout.Locals).Validate() },
        { "Test user fast locals must be a distinct reserved range.", () => Map(userFastLocals: Layout.Storage).Validate() },
        { "Test user fast locals must be a distinct reserved range.", () => Map(userFastLocals: Layout.Locals).Validate() },
        { "Test user fast locals must be a distinct reserved range.", () => Map(ranges: [Layout.Locals, Layout.State, Layout.Storage, Layout.Echo], userStorage: Layout.Storage, userFastLocals: Layout.Storage).Validate() },
        { "Test runtime range alias 'long echo' is not a complete, disjoint mirror held by a reserved range.", () => Map(rangeAliases: [new("long echo", Layout.State with { Length = 8 }, Layout.Echo)]).Validate() },
        { "Test runtime range alias 'self' is not a complete, disjoint mirror held by a reserved range.", () => Map(rangeAliases: [new("self", Layout.State, Layout.State)]).Validate() },
        { "Test runtime range alias 'unreserved' is not a complete, disjoint mirror held by a reserved range.", () => Map(rangeAliases: [new("unreserved", Layout.State, Layout.Scratch)]).Validate() },
        { "Test runtime address 0011 is named audio.Volume, video.Flags: only an address alias that lists every role may share an address.", () => Map(addressAliases: []).Validate() },
        { "Test runtime address 0011 is named audio.Volume, video.Flags: only an address alias that lists every role may share an address.", () => Map(addressAliases: [SharedFlags with { Roles = ["video.Flags"] }]).Validate() },
        { "Test runtime address 0012 is named video.Mode: only an address alias that lists every role may share an address.", () => Map(addressAliases: [SharedFlags, new("mode", 0x0012, ["video.Mode"])]).Validate() },
        { "Test runtime address alias at 0030 names no address.", () => Map(addressAliases: [SharedFlags, new("nothing", 0x0030, ["video.Nothing"])]).Validate() },
        { "Test runtime layout class Audio holds addresses but is not a declared domain.", () => Map(domains: [("video", typeof(Layout.Video))], addressAliases: []).Validate() },
        { "target rule", () => Map(validateTarget: () => throw new InternalCompilerError("target rule")).Validate() },
    };

    [Theory]
    [MemberData(nameof(InvalidMaps))]
    public void A_map_that_breaks_a_layout_rule_is_rejected(string message, Action build)
    {
        var error = Assert.Throws<InternalCompilerError>(build);

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void User_locals_accept_up_to_their_range_and_report_one_byte_more_as_capacity()
    {
        var map = Map();

        Assert.Equal(Layout.Locals with { Length = 0 }, map.ValidateUserLocalBytes(0));
        Assert.Equal(Layout.Locals, map.ValidateUserLocalBytes(0x10));
        Assert.Equal(
            "Test user locals require 0..16 bytes, but -1 were requested.",
            Assert.Throws<InternalCompilerError>(() => map.ValidateUserLocalBytes(-1)).Message);

        var exhausted = Assert.Throws<CapacityExceededException>(() => map.ValidateUserLocalBytes(0x11, "Other"));
        RetroSharp.TestSupport.DiagnosticAssert.Program(exhausted, DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal((0x11L, 0x10L), (exhausted.Requested, exhausted.Capacity));
        Assert.StartsWith("Other user-locals is exhausted", exhausted.Message, StringComparison.Ordinal);
        Assert.Contains("the test RAM reserve", exhausted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_region_map_validates_user_storage_and_accepts_spans_in_either_user_region()
    {
        var map = Map(ranges: [Layout.Locals, Layout.State, Layout.Storage, Layout.Echo], userStorage: Layout.Storage);

        map.Validate();
        Assert.Equal(Layout.Storage, map.UserStorage);
        Assert.True(map.IsUserRange(0x0000, 16));
        Assert.True(map.IsUserRange(0x0020, 16));
        Assert.False(map.IsUserRange(0x000F, 2));
        Assert.False(map.IsUserRange(0x0010, 1));
        Assert.False(map.IsUserRange(0x002F, 2));
        Assert.False(map.IsUserRange(0x0020, 0));
    }
}
