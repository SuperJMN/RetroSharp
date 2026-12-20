using RetroSharp.Sdk.Portable2D;
using Xunit;

namespace RetroSharp.Sdk.Frontend.Tests;

public sealed class PaletteSlotSharingTests
{
    private static readonly IReadOnlySet<int> NoPins = new HashSet<int>();
    private const int Transparent = 0;

    [Fact]
    public void Compatible_layers_share_a_slot_and_merge_their_used_entries()
    {
        var placement = PaletteSlotSharing.Place(
            4,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2])),
                Request(0, Layer([0, 99, 11, 13], usedEntries: [2, 3])),
            ]);

        Assert.NotNull(placement);
        Assert.Equal([0, 0], placement.BaseSlots);
        var shared = Assert.Single(placement.Palettes);
        Assert.Equal(0, shared.Key);
        Assert.Equal([0, 10, 11, 13], shared.Value.Entries);
        Assert.Equal(0b1110, shared.Value.UsedEntryMask);
    }

    [Fact]
    public void A_conflicting_layer_moves_to_the_lowest_free_slot_after_its_preferred_one()
    {
        var placement = PaletteSlotSharing.Place(
            4,
            NoPins,
            Transparent,
            [
                Request(2, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                Request(2, Layer([0, 20, 11, 12], usedEntries: [1, 2, 3])),
            ]);

        Assert.NotNull(placement);
        Assert.Equal([2, 0], placement.BaseSlots);
        Assert.Equal([0, 2], placement.Palettes.Keys);
    }

    [Fact]
    public void Pinned_slots_are_only_covered_at_the_preferred_base_and_never_written()
    {
        var pinned = new HashSet<int> { 0 };
        var placement = PaletteSlotSharing.Place(
            4,
            pinned,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1])),
                Request(1, Layer([0, 20, 21, 22], usedEntries: [1]), Layer([0, 30, 31, 32], usedEntries: [1])),
            ]);

        Assert.NotNull(placement);
        // The overlay asks for base 1, so it keeps it; the pinned asset keeps slot 0 without writing it.
        Assert.Equal([0, 1], placement.BaseSlots);
        Assert.Equal([1, 2], placement.Palettes.Keys);

        var displaced = PaletteSlotSharing.Place(
            4,
            pinned,
            Transparent,
            [
                Request(1, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                Request(1, Layer([0, 20, 21, 22], usedEntries: [1, 2, 3])),
            ]);

        Assert.NotNull(displaced);
        // Slot 0 is pinned and not the preferred base, so the second request skips it.
        Assert.Equal([1, 2], displaced.BaseSlots);
    }

    [Fact]
    public void Wider_requests_are_placed_first_within_contiguous_bounds()
    {
        var placement = PaletteSlotSharing.Place(
            2,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [2])),
                Request(1, Layer([0, 20, 21, 22], usedEntries: [1]), Layer([0, 30, 31, 32], usedEntries: [1])),
            ]);

        Assert.NotNull(placement);
        // The overlay cannot start at its preferred slot 1 without leaving the two slots, so it takes 0..1.
        Assert.Equal([0, 0], placement.BaseSlots);
        // Slot 0 starts from the overlay's palette because the wider request is placed first.
        Assert.Equal([0, 20, 11, 22], placement.Palettes[0].Entries);
        Assert.Null(PaletteSlotSharing.Place(
            2,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                Request(0, Layer([0, 20, 21, 22], usedEntries: [1]), Layer([0, 30, 31, 32], usedEntries: [1])),
            ]));
    }

    [Fact]
    public void Backtracking_revisits_an_earlier_choice_when_a_later_request_cannot_fit()
    {
        var placement = PaletteSlotSharing.Place(
            2,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 0], usedEntries: [1, 2])),
                Request(0, Layer([0, 20, 21, 0], usedEntries: [1, 2])),
                Request(0, Layer([0, 10, 20, 0], usedEntries: [1, 2])),
                Request(0, Layer([0, 11, 30, 0], usedEntries: [1, 2])),
            ]);

        Assert.NotNull(placement);
        // Sharing slot 0 with the third request leaves the fourth no free entry for 30 in either slot.
        Assert.Equal([0, 1, 1, 0], placement.BaseSlots);
        Assert.Equal([0, 10, 11, 30], placement.Palettes[0].Entries);
        Assert.Equal([0, 20, 21, 10], placement.Palettes[1].Entries);
    }

    [Fact]
    public void A_layer_whose_colors_a_slot_holds_at_other_entries_shares_it_through_an_entry_map()
    {
        var placement = PaletteSlotSharing.Place(
            1,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                Request(0, Layer([0, 10, 12, 0], usedEntries: [1, 2])),
            ]);

        Assert.NotNull(placement);
        Assert.Equal([0, 0], placement.BaseSlots);
        Assert.Equal([0, 10, 11, 12], placement.Palettes[0].Entries);
        Assert.Equal([0, 1, 2, 3], placement.EntryMaps[0][0]);
        // Entry 2 holds 12, which the slot holds at entry 3.
        Assert.Equal([0, 1, 3, 3], placement.EntryMaps[1][0]);
    }

    [Fact]
    public void A_color_the_slot_lacks_keeps_its_entry_when_free_and_otherwise_takes_the_lowest_free_one()
    {
        var placement = PaletteSlotSharing.Place(
            1,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 0, 0, 40], usedEntries: [1, 4])),
                Request(0, Layer([0, 20, 30, 0, 0], usedEntries: [1, 2])),
            ]);

        Assert.NotNull(placement);
        // 30 keeps its free entry 2; 20 cannot keep entry 1, so it takes 3, the lowest free one left.
        Assert.Equal([0, 3, 2, 3, 4], placement.EntryMaps[1][0]);
        Assert.Equal([0, 10, 30, 20, 40], placement.Palettes[0].Entries);
        Assert.Equal(0b11110, placement.Palettes[0].UsedEntryMask);

        Assert.Null(PaletteSlotSharing.Place(
            1,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                // The transparent entry is never free, so the fourth color has nowhere to go.
                Request(0, Layer([0, 20, 10, 0], usedEntries: [1, 2])),
            ]));
    }

    [Fact]
    public void Requests_of_one_source_take_one_entry_map()
    {
        var subset = Layer([0, 10, 12, 0], usedEntries: [1, 2]);
        var placement = PaletteSlotSharing.Place(
            2,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                new PaletteSlotRequest(0, 1, [subset], Source: "bolt"),
                // Alone in slot 1 it would keep its entries, but its pixels already show through the map of slot 0.
                new PaletteSlotRequest(1, 1, [subset], Source: "bolt"),
            ]);

        Assert.NotNull(placement);
        Assert.Equal([0, 0, 1], placement.BaseSlots);
        Assert.Equal([0, 1, 3, 3], placement.EntryMaps[2][0]);
        Assert.Equal(0b1010, placement.Palettes[1].UsedEntryMask);
        Assert.Equal(12, placement.Palettes[1].Entries[3]);
    }

    [Fact]
    public void Requests_that_use_more_entries_are_placed_first()
    {
        var requests = new[]
        {
            Request(0, Layer([0, 10, 0, 0], usedEntries: [1])),
            Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
            Request(0, Layer([0, 20, 21, 22], usedEntries: [1, 2, 3]), Layer([0, 30, 0, 0], usedEntries: [1])),
        };

        Assert.Equal([2, 1, 0], PaletteSlotSharing.PlacementOrder(requests));
    }

    [Fact]
    public void Requests_that_cannot_share_the_slots_return_no_placement()
    {
        Assert.Null(PaletteSlotSharing.Place(
            1,
            NoPins,
            Transparent,
            [
                Request(0, Layer([0, 10, 11, 12], usedEntries: [1, 2, 3])),
                Request(0, Layer([0, 20, 11, 12], usedEntries: [1, 2, 3])),
            ]));
    }

    [Fact]
    public void Requests_with_more_layers_than_slots_or_mismatched_entries_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => PaletteSlotSharing.Place(
            4,
            NoPins,
            Transparent,
            [new PaletteSlotRequest(0, 1, [Layer([0, 10, 11, 12], [1]), Layer([0, 20, 21, 22], [1])])]));
        Assert.Throws<ArgumentException>(() => PaletteSlotSharing.Place(
            4,
            NoPins,
            Transparent,
            [Request(0, Layer([0, 10, 11, 12], [1])), Request(0, Layer([0, 10], [1]))]));
    }

    private static PaletteSlotRequest Request(int preferredBaseSlot, params PaletteSlotLayer?[] layers) =>
        new(preferredBaseSlot, layers.Length, layers);

    [Fact]
    public void Per_scene_placement_reuses_physical_slots_across_scenes_while_keeping_resident_and_shared_assets_fixed()
    {
        // 4 physical slots; resident takes slot 0; shared [A, B] takes slot 1; A adds 2 incompatible enemies (slots 2, 3);
        // B adds 2 OTHER incompatible enemies (slots 2, 3); C adds 3 OTHER incompatible enemies (slots 1, 2, 3)!
        // Total = 9 distinct 3-color palettes > 4 slots, yet every scene fits in 4 slots.
        string[] scenes = ["A", "B", "C"];
        var placement = PaletteSlotSharing.PlacePerScene(
            4,
            NoPins,
            Transparent,
            scenes,
            [
                new(0, 1, [Layer([0, 1, 2, 3], [1, 2, 3])], IsResident: true, ActiveScenes: scenes, Source: "Hero"),
                new(0, 1, [Layer([0, 4, 5, 6], [1, 2, 3])], IsResident: false, ActiveScenes: ["A", "B"], Source: "Bat"),
                new(0, 1, [Layer([0, 10, 11, 12], [1, 2, 3])], IsResident: false, ActiveScenes: ["A"], Source: "SlimeA1"),
                new(0, 1, [Layer([0, 13, 14, 15], [1, 2, 3])], IsResident: false, ActiveScenes: ["A"], Source: "SlimeA2"),
                new(0, 1, [Layer([0, 20, 21, 22], [1, 2, 3])], IsResident: false, ActiveScenes: ["B"], Source: "GolemB1"),
                new(0, 1, [Layer([0, 23, 24, 25], [1, 2, 3])], IsResident: false, ActiveScenes: ["B"], Source: "GolemB2"),
                new(0, 1, [Layer([0, 30, 31, 32], [1, 2, 3])], IsResident: false, ActiveScenes: ["C"], Source: "BossC1"),
                new(0, 1, [Layer([0, 33, 34, 35], [1, 2, 3])], IsResident: false, ActiveScenes: ["C"], Source: "BossC2"),
                new(0, 1, [Layer([0, 36, 37, 38], [1, 2, 3])], IsResident: false, ActiveScenes: ["C"], Source: "BossC3"),
            ]);

        Assert.NotNull(placement);
        Assert.Equal(0, placement.BaseSlots[0]); // Hero fixed in slot 0 across all scenes
        Assert.Equal(1, placement.BaseSlots[1]); // Bat fixed in slot 1 across A and B
        Assert.Equal(new[] { 0, 1, 2, 3 }, placement.PalettesByScene["A"].Keys.ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, placement.PalettesByScene["B"].Keys.ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, placement.PalettesByScene["C"].Keys.ToArray());
        Assert.Equal([0, 10, 11, 12], placement.PalettesByScene["A"][2].Entries);
        Assert.Equal([0, 20, 21, 22], placement.PalettesByScene["B"][2].Entries);
        // C doesn't have Bat, so C can reuse slot 1 for BossC1!
        Assert.Equal([0, 30, 31, 32], placement.PalettesByScene["C"][1].Entries);
    }

    [Fact]
    public void Per_scene_placement_backtracks_phase1_when_single_scene_overlay_needs_contiguous_slots()
    {
        // 3 physical slots. Resident Hero asks for preferred slot 1 (1 slot).
        // Scene A has a 2-slot overlay enemy (needs two contiguous slots: 0-1 or 1-2).
        // Putting Hero in slot 1 blocks any 2-slot contiguous pair in Scene A -> Phase 1 must backtrack Hero to slot 0!
        string[] scenes = ["A", "B"];
        var placement = PaletteSlotSharing.PlacePerScene(
            3,
            NoPins,
            Transparent,
            scenes,
            [
                new(1, 1, [Layer([0, 1, 2, 3], [1, 2, 3])], IsResident: true, ActiveScenes: scenes, Source: "Hero"),
                new(0, 2, [Layer([0, 10, 11, 12], [1, 2, 3]), Layer([0, 20, 21, 22], [1, 2, 3])], IsResident: false, ActiveScenes: ["A"], Source: "OverlayA"),
            ]);

        Assert.NotNull(placement);
        Assert.Equal(0, placement.BaseSlots[0]); // Backtracked out of middle slot 1
        Assert.Equal(1, placement.BaseSlots[1]); // Overlay takes contiguous 1..2
    }

    private static PaletteSlotLayer Layer(int[] entries, int[] usedEntries) =>
        new(entries, usedEntries.Aggregate(0, (mask, entry) => mask | (1 << entry)));
}
