namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class NesRuntimeMemoryLayoutTests
{
    [Fact]
    public void Layout_declares_and_validates_every_reserved_runtime_range()
    {
        Assert.Equal(
            [
                ("user zero-page locals", (ushort)0x0000, 0x00F8),
                ("runtime zero-page scratch", (ushort)0x00F8, 0x0005),
                ("pad read zero-page scratch", (ushort)0x00FD, 0x0002),
                ("rendering hold", (ushort)0x00FF, 0x0001),
                ("scroll split state", (ushort)0x0100, 0x0007),
                ("user stack-page storage", (ushort)0x0107, 0x00B9),
                ("CPU stack", (ushort)0x01C0, 0x0040),
                ("OAM shadow", (ushort)0x0200, 0x0100),
                ("vblank scroll", (ushort)0x0300, 0x0003),
                ("mapper bank shadows", (ushort)0x0303, 0x0002),
                ("frame signal", (ushort)0x0305, 0x0001),
                ("object CHR bank shadow", (ushort)0x0306, 0x0001),
                ("runtime frame step counter", (ushort)0x0307, 0x0001),
                ("Tile transfer state", (ushort)0x0308, 0x0101),
                ("CPU RAM mirror 1", (ushort)0x0800, 0x0800),
                ("CPU RAM mirror 2", (ushort)0x1000, 0x0800),
                ("CPU RAM mirror 3", (ushort)0x1800, 0x0800),
            ],
            NesRuntimeMemoryLayout.ReservedRanges
                .Select(range => (range.Name, range.Start, range.Length)));

        Assert.Equal(256, NesRuntimeMemoryLayout.TransferScratch.SelectedTilesCapacity);
        Assert.Equal(
            NesRuntimeMemoryLayout.TransferScratch.SelectedTilesBase + NesRuntimeMemoryLayout.TransferScratch.SelectedTilesCapacity,
            NesRuntimeMemoryLayout.TransferScratch.Base + NesRuntimeMemoryLayout.TransferScratch.Bytes);

        Assert.Equal(
            ["banking", "battery RAM", "interrupts", "pad", "rendering hold", "runtime", "scroll split", "sprite", "tile transfer", "tilemap writes", "vblank scroll"],
            NesRuntimeMemoryLayout.Map.NamedAddresses
                .Select(address => address.Domain)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));
    }

    // What the libraries' blocks may take: one run from the end of the target's state, past the selected tiles a
    // program's animation writes and the cell write queue after its first ones, to the end of RAM.
    [Theory]
    [InlineData(0, false, "0309+1271")]
    [InlineData(30, false, "0327+1241")]
    [InlineData(0, true, "0327+1241")]
    [InlineData(5, true, "0327+1241")]
    [InlineData(256, false, "0409+1015")]
    public void Free_work_ram_is_one_run_from_the_target_s_state_to_the_end_of_ram(int selectedTiles, bool queuesCellWrites, string expected)
    {
        var free = NesRuntimeMemoryLayout.FreeWorkRam(selectedTiles, queuesCellWrites);

        Assert.Equal(expected, $"{free.Start:X4}+{free.Length}");
    }

    [Fact]
    public void Layout_declares_the_three_hardware_ram_mirrors_as_intentional_aliases()
    {
        Assert.Equal(3, NesRuntimeMemoryLayout.IntentionalRangeAliases.Count);

        foreach (var (alias, index) in NesRuntimeMemoryLayout.IntentionalRangeAliases.Select((alias, index) => (alias, index)))
        {
            Assert.Equal($"CPU RAM mirror {index + 1}", alias.Name);
            Assert.Equal((ushort)0x0000, alias.Canonical.Start);
            Assert.Equal((ushort)(0x0800 + index * 0x0800), alias.Alias.Start);
            Assert.Equal(0x0800, alias.Canonical.Length);
            Assert.Equal(alias.Canonical.Length, alias.Alias.Length);
        }
    }

    [Theory]
    [InlineData(0x00F9, "battery RAM.FromLow", "runtime.TransferLow")]
    [InlineData(0x00FA, "battery RAM.FromHigh", "runtime.TransferHigh")]
    [InlineData(0x00FB, "battery RAM.PlaceLow", "runtime.IndexScratch")]
    [InlineData(0x00FC, "battery RAM.PlaceHigh", "runtime.ExpressionScratch")]
    public void Shared_zero_page_scratch_is_an_explicit_alias(ushort address, params string[] expectedRoles)
    {
        var alias = Assert.Single(NesRuntimeMemoryLayout.IntentionalAddressAliases, alias => alias.Address == address);

        Assert.Equal(expectedRoles, alias.Roles.Order(StringComparer.Ordinal));
    }

    // A streamed column stages the four-screen nametables' 60 rows (#2289): the edge slots grow, and the reserved 616
    // bytes hold every pack but one whose visual and collision ids are both two bytes.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public void Staging_holds_sixty_row_edge_slots_within_the_reserved_bytes(int visualIdBytes, int collisionIdBytes)
    {
        Assert.True(NesWorldPackRuntimeLayout.Create(visualIdBytes, collisionIdBytes).TotalBytes <= NesWorldPackRuntimeLayout.MaximumStagingBytes);
    }

    [Fact]
    public void A_world_with_two_byte_visual_and_collision_ids_is_refused_in_the_developers_terms()
    {
        var error = Assert.Throws<RetroSharp.Sdk.CompilerModel.CapacityExceededException>(() => NesWorldPackRuntimeLayout.Create(2, 2));
        RetroSharp.TestSupport.DiagnosticAssert.Program(error, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);

        Assert.Equal(("WorldPack staging", 664L, 616L), (error.Resource, error.Requested, error.Capacity));
        Assert.Contains("The NES scenes' tables use more than 256 distinct metatiles and more than 256 distinct collision patterns", error.Message, StringComparison.Ordinal);
    }
}
