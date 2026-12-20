using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

namespace RetroSharp.Sdk.Frontend.Tests;

public sealed class PalettePlanTests
{
    private static readonly PaletteRgb White = Rgb(0xFFFFFF);
    private static readonly PaletteRgb Black = Rgb(0x000000);
    private static readonly PaletteRgb Red = Rgb(0xE04040);
    private static readonly PaletteRgb Green = Rgb(0x40C040);
    private static readonly PaletteRgb Blue = Rgb(0x4040E0);
    private static readonly PaletteRgb Yellow = Rgb(0xF0E020);

    [Fact]
    public void Four_color_profile_packs_compatible_sprites_into_two_palettes()
    {
        var plan = PalettePlan.Create(
            FourColorProfile(),
            [
                Sprite("hero", (Red, 10), (Green, 5), (Blue, 2)),
                Sprite("coin", (Red, 4), (Green, 4)),
                Sprite("ghost", (White, 9), (Black, 3), (Yellow, 1)),
            ]);

        var hero = Assert.Single(plan.AssignmentFor("hero").Palettes);
        var ghost = Assert.Single(plan.AssignmentFor("ghost").Palettes);
        Assert.Empty(plan.Diagnostics);
        Assert.Equal([1, 2], new[] { hero, ghost }.Order());
        Assert.Equal([hero], plan.AssignmentFor("coin").Palettes);
        // Packed palettes list their colors by ascending identity, here the RGB value.
        Assert.Equal([null, Blue, Green, Red], plan.Palettes[hero].Entries);
        Assert.Equal([null, Black, Yellow, White], plan.Palettes[ghost].Entries);
        Assert.Equal(new PaletteEntryRef(hero, 3), plan.AssignmentFor("coin").Colors[Red]);
    }

    [Fact]
    public void Sprite_colors_never_use_the_transparent_entry()
    {
        var plan = PalettePlan.Create(
            FourColorProfile(),
            [Sprite("hero", (White, 1), (Red, 1), (Black, 1))]);

        Assert.Null(plan.Palettes[1].Entries[0]);
        Assert.All(plan.AssignmentFor("hero").Colors.Values, entry => Assert.NotEqual(0, entry.Entry));
    }

    [Fact]
    public void Sprite_may_span_several_palettes_when_allowed()
    {
        var plan = PalettePlan.Create(
            FourColorProfile(),
            [Sprite("boss", 2, (Red, 9), (Green, 8), (Blue, 7), (White, 6), (Black, 5))]);

        var assignment = plan.AssignmentFor("boss");
        Assert.Empty(plan.Diagnostics);
        Assert.Equal([1, 2], assignment.Palettes);
        Assert.Equal(1, assignment.Colors[Red].Palette);
        Assert.Equal(2, assignment.Colors[Black].Palette);
    }

    [Fact]
    public void Colors_beyond_a_set_limit_are_quantized_with_a_warning()
    {
        var nearRed = Rgb(0xC04040);
        var plan = PalettePlan.Create(
            FourColorProfile(),
            [Sprite("hero", (Red, 9), (Green, 8), (Blue, 7), (nearRed, 1))]);

        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PalettePlanDiagnosticKind.SetColorsQuantized, diagnostic.Kind);
        Assert.Equal("hero", diagnostic.SetId);
        Assert.Contains("'hero' uses 4 colors, more than 3", diagnostic.Message, StringComparison.Ordinal);
        var assignment = plan.AssignmentFor("hero");
        Assert.Equal(assignment.Colors[Red], assignment.Colors[nearRed]);
    }

    [Fact]
    public void Sets_that_need_more_palettes_than_exist_are_quantized_with_a_warning()
    {
        var nearRed = Rgb(0xC04040);
        var nearGreen = Rgb(0x40A040);
        var nearBlue = Rgb(0x4040C0);
        var plan = PalettePlan.Create(
            FourColorProfile(),
            [
                Sprite("a", (Red, 9), (Green, 9), (Blue, 9)),
                Sprite("b", (White, 9), (Black, 9), (Yellow, 9)),
                Sprite("c", (nearRed, 1), (nearGreen, 1), (nearBlue, 1)),
            ]);

        var diagnostic = Assert.Single(plan.Diagnostics);
        Assert.Equal(PalettePlanDiagnosticKind.PalettesExceeded, diagnostic.Kind);
        Assert.Contains("Sprite art needs more than 2 palette(s) of up to 3 colors", diagnostic.Message, StringComparison.Ordinal);
        var c = plan.AssignmentFor("c");
        Assert.Equal(plan.AssignmentFor("a").Colors[Red], c.Colors[nearRed]);
        Assert.Equal(plan.AssignmentFor("a").Colors[Blue], c.Colors[nearBlue]);
    }

    [Fact]
    public void Two_sixteen_color_palettes_share_the_sprite_palette_with_the_background()
    {
        var profile = PalettePlanProfile.From(new TargetColorCapabilities(
            ColorsPerPalette: 16,
            BitsPerPixel: 4,
            ColorSpace: TargetColorSpace.Rgb222,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: true,
            MaxPaletteSlotsPerSprite: 4,
            BackgroundPalettes: 2,
            SpritePalettes: 1,
            BackgroundPalettesShareFirstColor: false));
        var spriteColors = Distinct(10, offset: 0);
        var sky = Distinct(16, offset: 10);
        var props = Distinct(5, offset: 26);

        var plan = PalettePlan.Create(
            profile,
            [
                new PaletteColorSet("hero", PaletteKind.Sprite, Counts(spriteColors)),
                new PaletteColorSet("sky", PaletteKind.Background, Counts(sky)),
                new PaletteColorSet("props", PaletteKind.Background, Counts(props)),
            ]);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(2, plan.Palettes.Count);
        Assert.Equal([1], plan.AssignmentFor("hero").Palettes);
        Assert.Equal([0], plan.AssignmentFor("sky").Palettes);
        Assert.Equal([1], plan.AssignmentFor("props").Palettes);
        Assert.Null(plan.Palettes[1].Entries[0]);
        Assert.Equal(15, plan.Palettes[1].Entries.Count(entry => entry is not null));
        Assert.Equal(16, plan.Palettes[0].Entries.Count(entry => entry is not null));
    }

    [Fact]
    public void Packing_tries_each_palette_size_when_capacities_differ()
    {
        // Palette 0 holds 16 colors; palette 1 holds 15 because sprites share it.
        var profile = SharedSixteenColorProfile();
        var plan = PalettePlan.Create(
            profile,
            [
                new PaletteColorSet("a", PaletteKind.Background, Counts(Distinct(15, offset: 0))),
                new PaletteColorSet("b", PaletteKind.Background, Counts(Distinct(15, offset: 15))),
                new PaletteColorSet("c", PaletteKind.Background, Counts(Distinct(2, offset: 29))),
            ]);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(plan.AssignmentFor("b").Palettes, plan.AssignmentFor("c").Palettes);
        Assert.NotEqual(plan.AssignmentFor("a").Palettes, plan.AssignmentFor("b").Palettes);
    }

    [Fact]
    public void Quantization_fills_free_entries_of_palettes_that_already_hold_sprites()
    {
        var plan = PalettePlan.Create(
            SharedSixteenColorProfile(),
            [
                new PaletteColorSet("hero", PaletteKind.Sprite, Counts(Distinct(3, offset: 0))),
                new PaletteColorSet("sky", PaletteKind.Background, Counts(Distinct(16, offset: 3))),
                new PaletteColorSet("hills", PaletteKind.Background, Counts(Distinct(16, offset: 19))),
            ]);

        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.PalettesExceeded);
        Assert.Equal(16, plan.Palettes[0].Entries.Count(entry => entry is not null));
        Assert.Equal(15, plan.Palettes[1].Entries.Count(entry => entry is not null));
    }

    [Fact]
    public void Colors_sharing_an_identity_count_once_by_default()
    {
        var hardware = new TargetColorPalette(
        [
            new(0, Rgb(0x800000)),
            new(1, Red),
            new(2, Green),
        ]);
        var profile = FourColorProfile() with { HardwarePalette = hardware };
        var plan = PalettePlan.Create(
            profile,
            [Sprite("hero", (Rgb(0x800000), 5), (Rgb(0x800010), 4), (Red, 3), (Green, 2), (Rgb(0x38B838), 1))]);

        // Five RGB values collapsing onto three hardware colors fit one three-color palette without quantization.
        Assert.Empty(plan.Diagnostics);
        Assert.Equal(plan.AssignmentFor("hero").Colors[Rgb(0x800000)], plan.AssignmentFor("hero").Colors[Rgb(0x800010)]);
    }

    [Fact]
    public void Exhaustive_packing_stays_bounded_on_many_overlapping_tiles()
    {
        var random = new Random(1053);
        var colors = Distinct(50, offset: 0);
        var sets = Enumerable.Range(0, 60)
            .Select(index => new PaletteColorSet(
                $"tile{index}",
                PaletteKind.Background,
                Counts(Enumerable.Range(0, 4).Select(_ => colors[random.Next(colors.Length)]).Distinct())))
            .ToArray();
        var profile = SharedSixteenColorProfile() with { BackgroundPalettes = 4, SpritePalettes = 1 };

        var plan = PalettePlan.Create(profile, sets);
        var smallColors = Distinct(24, offset: 0);
        var pairs = Enumerable.Range(0, 40)
            .Select(index => new PaletteColorSet(
                $"pair{index}",
                PaletteKind.Background,
                Counts(new[] { smallColors[random.Next(24)], smallColors[random.Next(24)] }.Distinct())))
            .ToArray();
        var smallPlan = PalettePlan.Create(FourColorProfile() with { BackgroundPalettes = 4 }, pairs);

        // The search is bounded by its work, a count of placements, and says when it stops there; a search that stopped
        // counting would run on until the test runner's hang limit names this test.
        Assert.True(plan.Diagnostics.Any(diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.PackingAbandoned),
            "The tiles no longer reach the packing search's budget, so this test no longer exercises it: give it tiles that do.");
        Assert.Equal(sets.Length, plan.Assignments.Count);
        Assert.Equal(pairs.Length, smallPlan.Assignments.Count);
    }

    [Fact]
    public void Transparency_follows_a_nonzero_transparent_index()
    {
        var plan = PalettePlan.Create(
            FourColorProfile() with { TransparentIndex = 3 },
            [Sprite("hero", (White, 3), (Red, 2), (Black, 1))]);

        Assert.Null(plan.Palettes[1].Entries[3]);
        Assert.All(plan.AssignmentFor("hero").Colors.Values, entry => Assert.NotEqual(3, entry.Entry));
    }

    [Fact]
    public void Sprite_spans_are_capped_at_the_sprite_palettes()
    {
        var plan = PalettePlan.Create(
            SharedSixteenColorProfile(),
            [new PaletteColorSet("boss", PaletteKind.Sprite, Counts(Distinct(20, offset: 0)), MaxPalettes: 4)]);

        Assert.Equal([1], plan.AssignmentFor("boss").Palettes);
        Assert.Equal(PalettePlanDiagnosticKind.SetColorsQuantized, Assert.Single(plan.Diagnostics).Kind);
    }

    [Fact]
    public void Background_sets_use_exactly_one_palette()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => PalettePlan.Create(
            FourColorProfile(),
            [new PaletteColorSet("sky", PaletteKind.Background, Counts([Red]), MaxPalettes: 2)]));

        Assert.Equal("Background color set 'sky' uses one palette; it asked for 2.", exception.Message);
    }

    [Fact]
    public void Profiles_that_cannot_be_laid_out_are_rejected()
    {
        Assert.Throws<InternalCompilerError>(() => PalettePlan.Create(
            SharedSixteenColorProfile() with { SpritePalettes = 3 },
            []));
        Assert.Throws<InternalCompilerError>(() => PalettePlan.Create(
            SharedSixteenColorProfile() with { BackgroundPalettesShareFirstColor = true },
            []));
    }

    [Fact]
    public void Background_palettes_that_share_their_first_entry_use_the_most_used_color()
    {
        var profile = new PalettePlanProfile(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 2,
            SpritePalettes: 1,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: true,
            HardwarePalette: TargetColorPalette.Rgb444);

        var plan = PalettePlan.Create(
            profile,
            [
                Background("grass", 3, (Blue, 40), (Green, 20), (Black, 4)),
                Background("brick", 2, (Blue, 40), (Red, 20), (Yellow, 4), (White, 2)),
            ]);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(Blue, plan.Palettes[0].Entries[0]);
        Assert.Equal(Blue, plan.Palettes[1].Entries[0]);
        Assert.Equal(new PaletteEntryRef(plan.AssignmentFor("brick").Palettes[0], 0), plan.AssignmentFor("brick").Colors[Blue]);
        Assert.NotEqual(plan.AssignmentFor("grass").Palettes, plan.AssignmentFor("brick").Palettes);
    }

    [Fact]
    public void A_tile_with_more_colors_than_its_palette_keeps_the_colors_its_neighbours_keep()
    {
        // Emberwick's cave walls: the corner uses its dark tone more than its black outline, and the ledge more than its
        // mid tone, both of which the wall beside them keeps.
        var (floor, mid, dark, light) = (Rgb(0xA89820), Rgb(0x386800), Rgb(0x104000), Rgb(0x689838));
        var plan = PalettePlan.Create(
            SharedFirstColorProfile() with { BackgroundPalettes = 4 },
            [
                Background("floor", 50, (floor, 172), (Rgb(0x807000), 84)),
                Background("wall", 14, (mid, 116), (Black, 70), (light, 38), (dark, 32)),
                Background("corner", (mid, 107), (dark, 52), (light, 50), (Black, 47)),
                Background("ledge", (dark, 110), (mid, 60), (Black, 50), (light, 40)),
            ]);

        Assert.Equal(
            (Black, Shown(plan, "wall", mid)),
            (Shown(plan, "corner", Black), Shown(plan, "ledge", mid)));
    }

    [Fact]
    public void A_derived_shared_color_shows_the_hardware_that_keeps_its_tiles_other_shade_apart()
    {
        // Emberwick's cave floor on the NES's yellows (#4105): both shades are nearest to the mustard, and the light one
        // is nearly as near to the bright yellow.
        var (light, dark) = (Rgb(0xA89820), Rgb(0x807000));
        var plan = PalettePlan.Create(MustardProfile(), [Background("floor", (light, 172), (dark, 84))]);

        Assert.Equal((Rgb(0xF3BF3F), Rgb(0x887000)), (Shown(plan, "floor", light), Shown(plan, "floor", dark)));
    }

    [Fact]
    public void A_derived_shared_color_keeps_its_nearest_when_moving_would_merge_more_of_another_tone()
    {
        // The bright yellow would part the floor's 84 dark pixels from the shared color, but merge the lamp's 100.
        var (light, dark, lamp) = (Rgb(0xA89820), Rgb(0x807000), Rgb(0xF0C040));
        var plan = PalettePlan.Create(
            MustardProfile(),
            [Background("floor", (light, 172), (dark, 84)), Background("lamp", (light, 50), (lamp, 100))]);

        Assert.Equal((Rgb(0x887000), Rgb(0xF3BF3F)), (Shown(plan, "lamp", light), Shown(plan, "lamp", lamp)));
    }

    [Fact]
    public void A_derived_shared_color_moves_onto_a_tone_of_a_tile_that_does_not_use_it()
    {
        // The coin's gold is nearest to the bright yellow too, but the coin shows its own entry, so the move costs it
        // nothing.
        var (light, dark, gold) = (Rgb(0xA89820), Rgb(0x807000), Rgb(0xF0C040));
        var plan = PalettePlan.Create(
            MustardProfile(),
            [Background("floor", (light, 172), (dark, 84)), Background("coin", (gold, 100), (Black, 20))]);

        Assert.Equal((Rgb(0xF3BF3F), Rgb(0x887000)), (Shown(plan, "floor", light), Shown(plan, "floor", dark)));
    }

    [Fact]
    public void A_derived_shared_color_on_one_palette_keeps_its_nearest_when_that_palette_holds_its_alternative()
    {
        // The floor alone would move the shared color to the bright yellow, but the one palette already gives it to the
        // lamp, as the Master System's palette gives Emberwick's floor the olive its walls would take (#4105).
        var (light, dark, lamp) = (Rgb(0xA89820), Rgb(0x807000), Rgb(0xF0C040));
        var plan = PalettePlan.Create(
            MustardProfile() with { BackgroundPalettes = 1 },
            [Background("floor", (light, 172), (dark, 84)), Background("lamp", (lamp, 20))]);

        Assert.Equal((Rgb(0x887000), Rgb(0xF3BF3F)), (Shown(plan, "floor", light), Shown(plan, "lamp", lamp)));
    }

    [Fact]
    public void A_forced_shared_color_shows_its_nearest_hardware()
    {
        var (light, dark) = (Rgb(0xA89820), Rgb(0x807000));
        var plan = PalettePlan.Create(MustardProfile(), [Background("floor", (light, 172), (dark, 84))], forcedSharedBackgroundColor: light);

        Assert.Equal(Rgb(0x887000), Shown(plan, "floor", light));
    }

    [Fact]
    public void A_derived_shared_color_never_takes_an_unshared_identity()
    {
        var (light, dark) = (Rgb(0xA89820), Rgb(0x807000));
        var plan = PalettePlan.Create(MustardProfile(), [Background("floor", (light, 172), (dark, 84))], unsharedIdentities: new HashSet<int> { 1 });

        Assert.Equal(Rgb(0x887000), Shown(plan, "floor", light));
    }

    [Fact]
    public void A_color_the_shared_entry_shows_leaves_its_entry_to_another_color()
    {
        // Colors the Rgb444 hardware shows exactly, but the near one, which shows as the shared color.
        var (shared, near, red, green, blue) = (Rgb(0xAA9922), Rgb(0xAB9A23), Rgb(0xEE4444), Rgb(0x44CC44), Rgb(0x4444EE));
        var plan = PalettePlan.Create(
            SharedFirstColorProfile(),
            [Background("pot", (shared, 50), (near, 40), (red, 30), (green, 20), (blue, 10))]);

        Assert.Equal((shared, blue), (Shown(plan, "pot", near), Shown(plan, "pot", blue)));
    }

    [Fact]
    public void A_tile_with_more_colors_than_its_palette_keeps_its_darkest_and_lightest_colors()
    {
        // Colors the Rgb444 hardware shows exactly.
        var (floor, mid, dark, light) = (Rgb(0xAA9922), Rgb(0x336600), Rgb(0x114400), Rgb(0x669933));
        var plan = PalettePlan.Create(
            SharedFirstColorProfile(),
            [
                Background("floor", 50, (floor, 172), (Rgb(0x807000), 84)),
                Background("corner", (mid, 107), (dark, 52), (Black, 50), (light, 40)),
            ]);

        Assert.Equal((Black, light), (Shown(plan, "corner", Black), Shown(plan, "corner", light)));
    }

    [Fact]
    public void A_tile_with_more_colors_than_any_palette_holds_shows_its_lightest_color_in_the_palette_it_takes()
    {
        // frost-arena's boss eye (#4107): no palette holds its black, white and red ring together, and the one with the
        // red shows the white as the gray backdrop, which is nearer to it than the red is to any color of the other.
        var (backdrop, blue, red, white) = (Rgb(0xBBBBBB), Rgb(0x0077EE), Rgb(0xDD2200), Rgb(0xFFFFFF));
        var plan = PalettePlan.Create(
            SharedFirstColorProfile(),
            [
                Background("sky", 50, (backdrop, 256)),
                Background("face", 10, (red, 150), (blue, 60), (Black, 46)),
                Background("glass", 3, (white, 100), (blue, 90), (Black, 66)),
                Background("eye", 2, (blue, 108), (Black, 76), (white, 48), (red, 24)),
            ]);

        Assert.Equal(white, Shown(plan, "eye", white));
    }

    [Fact]
    public void Colors_with_the_same_identity_share_one_entry()
    {
        var profile = PalettePlanProfile.From(new TargetColorCapabilities(
            ColorsPerPalette: 4,
            BitsPerPixel: 2,
            ColorSpace: TargetColorSpace.Grayscale4,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: false,
            MaxPaletteSlotsPerSprite: 2,
            BackgroundPalettes: 1,
            SpritePalettes: 2,
            BackgroundPalettesShareFirstColor: false));

        var plan = PalettePlan.Create(
            profile,
            [Background("snow", (White, 5), (Rgb(0xF0F0F0), 3), (Black, 1))]);

        var assignment = plan.AssignmentFor("snow");
        Assert.Equal(assignment.Colors[White], assignment.Colors[Rgb(0xF0F0F0)]);
        Assert.Equal(2, plan.Palettes[0].Entries.Count(entry => entry is not null));
    }

    [Fact]
    public void Same_input_in_any_order_produces_the_same_plan()
    {
        PaletteColorSet[] sets =
        [
            Sprite("a", (Red, 9), (Green, 9), (Blue, 9)),
            Sprite("b", (White, 9), (Black, 9), (Yellow, 9)),
            Sprite("c", (Rgb(0xE04848), 1), (Rgb(0x48C048), 1), (Rgb(0x4848E0), 1)),
            Background("ground", (Green, 3), (Black, 1)),
        ];
        var reversed = sets
            .Reverse()
            .Select(set => set with { Colors = set.Colors.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value) })
            .ToArray();

        Assert.Equal(Describe(PalettePlan.Create(FourColorProfile(), sets)), Describe(PalettePlan.Create(FourColorProfile(), reversed)));
    }

    [Fact]
    public void Target_color_palettes_keep_every_neutral_gray_neutral_and_preserve_perceptual_hue()
    {
        for (var gray = 0; gray <= 255; gray++)
        {
            var rgb = new PaletteRgb((byte)gray, (byte)gray, (byte)gray);
            var sms = TargetColorPalette.Rgb222.Nearest(rgb).Color;
            var gg = TargetColorPalette.Rgb444.Nearest(rgb).Color;
            Assert.True(sms.R == sms.G && sms.G == sms.B, $"SMS tinted neutral gray {rgb} into {sms}.");
            Assert.True(gg.R == gg.G && gg.G == gg.B, $"GG tinted neutral gray {rgb} into {gg}.");
        }

        // Exact palette entries map to themselves; perceptual matching keeps dark teal green instead of gray.
        Assert.Equal(0b11_10_00, TargetColorPalette.Rgb222.Identity(Rgb(0xFFAA00)));
        Assert.Equal(0xFA0, TargetColorPalette.Rgb444.Identity(Rgb(0xFFAA00)));
        Assert.Equal(Rgb(0x005555), TargetColorPalette.Rgb222.Nearest(Rgb(0x346856)).Color);
        Assert.Equal(Rgb(0x55AA55), TargetColorPalette.Rgb222.Nearest(Rgb(0x88C070)).Color);
        Assert.Equal(Rgb(0x000000), TargetColorPalette.Rgb222.Nearest(Rgb(0x101018)).Color);
        Assert.NotEqual(TargetColorPalette.Rgb444.Identity(Rgb(0x2B2B2B)), TargetColorPalette.Rgb444.Identity(Rgb(0x555555)));
    }

    [Fact]
    public void Grayscale_palette_orders_every_gray_monotonically_from_light_to_dark()
    {
        var previous = 0;
        for (var gray = 255; gray >= 0; gray--)
        {
            var shade = TargetColorPalette.Grayscale4.Identity(new PaletteRgb((byte)gray, (byte)gray, (byte)gray));
            Assert.True(shade >= previous && shade <= 3, $"Gray {gray} jumped from shade {previous} to {shade}.");
            previous = shade;
        }

        Assert.Equal(0, TargetColorPalette.Grayscale4.Identity(White));
        Assert.Equal(3, TargetColorPalette.Grayscale4.Identity(Black));
        Assert.Equal(3, TargetColorPalette.Grayscale4.Identity(Rgb(0x282828)));
    }

    [Fact]
    public void Identity_layout_puts_each_color_at_its_identity_entry()
    {
        var profile = FourColorProfile() with
        {
            HardwarePalette = TargetColorPalette.Grayscale4,
            BackgroundLayout = PaletteEntryLayout.Identity,
        };

        var plan = PalettePlan.Create(profile, [Background("checker", (White, 3), (Black, 3))]);

        var assignment = plan.AssignmentFor("checker");
        Assert.Equal(new PaletteEntryRef(0, 0), assignment.Colors[White]);
        Assert.Equal(new PaletteEntryRef(0, 3), assignment.Colors[Black]);
        Assert.Equal([White, null, null, Black], plan.Palettes[0].Entries);
    }

    [Fact]
    public void Relative_ramp_gives_the_lightest_the_first_entry_and_the_darkest_the_last()
    {
        var profile = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };

        var plan = PalettePlan.Create(
            profile,
            [
                Sprite("three", (Yellow, 1), (Red, 1), (Blue, 1)),
                Sprite("four", (White, 1), (Yellow, 1), (Red, 1), (Black, 1)),
            ]);

        var three = plan.AssignmentFor("three");
        Assert.Equal(1, three.Colors[Yellow].Entry);
        Assert.Equal(2, three.Colors[Red].Entry);
        Assert.Equal(3, three.Colors[Blue].Entry);
        var four = plan.AssignmentFor("four");
        Assert.Equal(1, four.Colors[White].Entry);
        Assert.Equal(2, four.Colors[Yellow].Entry);
        Assert.Equal(2, four.Colors[Red].Entry);
        Assert.Equal(3, four.Colors[Black].Entry);
    }

    [Fact]
    public void Relative_ramp_spreads_middle_colors_over_larger_palettes()
    {
        var profile = FourColorProfile() with { ColorsPerPalette = 8, SpriteLayout = PaletteEntryLayout.RelativeRamp };
        var grays = Enumerable.Range(0, 7).Select(level => new PaletteRgb((byte)(level * 40), (byte)(level * 40), (byte)(level * 40))).ToArray();

        var plan = PalettePlan.Create(profile, [new PaletteColorSet("ramp", PaletteKind.Sprite, Counts(grays))]);

        Assert.Equal(
            [7, 6, 5, 4, 3, 2, 1],
            grays.Select(gray => plan.AssignmentFor("ramp").Colors[gray].Entry));
    }

    [Fact]
    public void Relative_ramp_orders_two_close_colors_by_perceptual_lightness()
    {
        // Under Rec. 601 both colors tie at luminance 128; under CIELAB L*, #808080 is slightly lighter than #7A7F95.
        var profile = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };
        var blueGray = Rgb(0x7A7F95);
        var gray = Rgb(0x808080);

        var plan = PalettePlan.Create(profile, [Sprite("pair", (gray, 1), (blueGray, 1))]);

        var assignment = plan.AssignmentFor("pair");
        Assert.Equal(1, assignment.Colors[gray].Entry);
        Assert.Equal(3, assignment.Colors[blueGray].Entry);
        Assert.Equal([null, gray, null, blueGray], assignment.OwnPalettes[0].Entries);
    }

    [Fact]
    public void Relative_ramp_places_a_single_color_by_the_profile_rule()
    {
        var banded = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };
        var custom = banded with { SingleColorRampEntry = (_, _) => 2 };

        Assert.Equal(1, PalettePlan.Create(banded, [Sprite("dot", (White, 1))]).AssignmentFor("dot").Colors[White].Entry);
        Assert.Equal(3, PalettePlan.Create(banded, [Sprite("dot", (Black, 1))]).AssignmentFor("dot").Colors[Black].Entry);
        Assert.Equal(3, PalettePlan.Create(custom, [Sprite("dot", (White, 1))]).AssignmentFor("dot").Colors[White].Entry);
    }

    [Fact]
    public void Relative_ramp_over_several_palettes_splits_the_most_used_colors_into_chunks()
    {
        var profile = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };

        var plan = PalettePlan.Create(
            profile,
            [Sprite("boss", 2, (Red, 9), (Green, 8), (Blue, 7), (White, 6), (Black, 5))]);

        var boss = plan.AssignmentFor("boss");
        Assert.Equal([1, 2], boss.Palettes);
        // Base chunk: red, green, blue by luminance; overlay chunk: white then black.
        Assert.Equal(new PaletteEntryRef(1, 1), boss.Colors[Green]);
        Assert.Equal(new PaletteEntryRef(1, 2), boss.Colors[Red]);
        Assert.Equal(new PaletteEntryRef(1, 3), boss.Colors[Blue]);
        Assert.Equal(new PaletteEntryRef(2, 1), boss.Colors[White]);
        Assert.Equal(new PaletteEntryRef(2, 2), boss.Colors[Black]);
        Assert.Equal([null, Green, Red, Blue], boss.OwnPalettes[0].Entries);
        Assert.Equal([null, White, Black, null], boss.OwnPalettes[1].Entries);
        Assert.Empty(plan.Diagnostics);
    }

    [Fact]
    public void Relative_ramp_chunks_beyond_the_palette_limit_are_quantized_with_a_diagnostic()
    {
        var profile = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };

        var plan = PalettePlan.Create(
            profile,
            [Sprite("boss", 2, (Red, 9), (Green, 8), (Blue, 7), (White, 6), (Black, 5), (Yellow, 4), (Rgb(0xE04848), 1))]);

        Assert.Equal(PalettePlanDiagnosticKind.SetColorsQuantized, Assert.Single(plan.Diagnostics).Kind);
        Assert.Equal(plan.AssignmentFor("boss").Colors[Red], plan.AssignmentFor("boss").Colors[Rgb(0xE04848)]);
    }

    [Fact]
    public void Single_palette_ramp_represents_its_inner_entry_with_the_most_saturated_color()
    {
        var profile = FourColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp };
        var gray = Rgb(0x808080);

        var plan = PalettePlan.Create(profile, [Sprite("hero", 1, (White, 9), (gray, 8), (Red, 1), (Black, 4))]);

        var hero = plan.AssignmentFor("hero");
        Assert.Equal(2, hero.Colors[gray].Entry);
        Assert.Equal(2, hero.Colors[Red].Entry);
        Assert.Equal([null, White, Red, Black], hero.OwnPalettes[0].Entries);
    }

    [Theory]
    [InlineData(0xC0C0C0, 0)]
    [InlineData(0xBFBFBF, 1)]
    [InlineData(0x606060, 1)]
    [InlineData(0x5F5F5F, 2)]
    public void Threshold_ramp_counts_the_luminance_thresholds_a_color_is_below(int rgb, int ordinal)
    {
        Assert.Equal(ordinal, PaletteSingleColorRamp.Thresholds(192, 96)(Rgb(rgb), 3));
    }

    [Fact]
    public void Shared_palettes_require_the_packed_layout()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => PalettePlan.Create(
            SharedSixteenColorProfile() with { SpriteLayout = PaletteEntryLayout.RelativeRamp },
            []));

        Assert.Equal("Palettes shared by sprites and background need the packed layout.", exception.Message);
    }

    [Fact]
    public void A_forced_shared_color_claims_its_identity_but_a_derived_one_only_its_rgb()
    {
        var hardware = new TargetColorPalette(
        [
            new(0, Rgb(0xF00000)),
            new(1, Red),
            new(2, Green),
            new(3, Blue),
        ]);
        var profile = SharedFirstColorProfile() with { HardwarePalette = hardware, CountDistinctRgbColors = true };
        var near = Rgb(0xF00010);
        PaletteColorSet[] sets = [Background("tile", (Rgb(0xF00000), 9), (near, 3), (Red, 2), (Green, 2), (Blue, 2))];

        var derived = PalettePlan.Create(profile, sets);
        var forced = PalettePlan.Create(profile, sets, forcedSharedBackgroundColor: Rgb(0xF00000));

        // Derived: the near color is a color of its own, so the tile uses four besides the shared one.
        Assert.Equal(Rgb(0xF00000), derived.SharedBackgroundColor);
        Assert.Equal("tile", Assert.Single(derived.Diagnostics).SetId);
        // Forced: the near color is the shared color, so three remain and nothing is quantized.
        Assert.Empty(forced.Diagnostics);
        Assert.Equal(new PaletteEntryRef(0, 0), forced.AssignmentFor("tile").Colors[near]);
        Assert.Equal(new PaletteEntryRef(0, 0), derived.AssignmentFor("tile").Colors[near]);
    }

    [Fact]
    public void Packed_entries_use_the_lowest_rgb_of_each_identity()
    {
        var hardware = new TargetColorPalette(
        [
            new(0, White),
            new(1, Rgb(0x808080)),
        ]);
        var profile = SharedFirstColorProfile() with { HardwarePalette = hardware };
        var plan = PalettePlan.Create(
            profile,
            [
                Background("a", (White, 20), (Rgb(0x808084), 5)),
                Background("b", (White, 20), (Rgb(0x80807C), 1)),
            ]);

        Assert.Equal(Rgb(0x80807C), plan.Palettes[0].Entries[1]);
    }

    // A set kept in palette 1 (#3478), such as a HUD font's, takes its first entries, most used first, before the tiles,
    // which alone fill both palettes: the tiles merge their least used shades into the entry left, and the kept set, however
    // many pixels it has, leaves the shared color to the tiles.
    [Fact]
    public void A_kept_set_keeps_its_colors_first_and_the_others_merge_their_cheapest_shades()
    {
        var (gray, lightGray, nearGray) = (Rgb(0x808080), Rgb(0xA0A0A0), Rgb(0x888888));
        var plan = PalettePlan.Create(
            SharedFirstColorProfile(),
            [
                Background("warm", (Blue, 50), (Red, 10), (Green, 9), (Yellow, 8)),
                Background("grays", (Blue, 50), (gray, 5), (lightGray, 4), (nearGray, 1)),
                Background("font", (White, 1000), (Black, 300)) with { Palette = 1 },
            ]);

        Assert.Equal(Blue, plan.SharedBackgroundColor);
        Assert.Equal([Blue, White, Black, gray], plan.Palettes[1].Entries);
        Assert.Equal([1], plan.AssignmentFor("font").Palettes);
        Assert.Equal([Red, Green, Yellow], plan.Palettes[0].Entries.Skip(1));
        var grays = plan.AssignmentFor("grays");
        Assert.Equal([new PaletteEntryRef(1, 3)], new[] { gray, lightGray, nearGray }.Select(grays.EntryFor).Distinct());
    }

    [Fact]
    public void Quantization_stops_when_no_palette_reduces_the_error()
    {
        var profile = SharedFirstColorProfile() with { BackgroundPalettes = 1 };
        var plan = PalettePlan.Create(
            profile,
            [
                Background("plain", (White, 40)),
                Background("busy", (White, 10), (Red, 4), (Green, 4), (Blue, 4), (Yellow, 1)),
            ]);

        Assert.Equal(PalettePlanDiagnosticKind.SetColorsQuantized, Assert.Single(plan.Diagnostics).Kind);
        Assert.Equal([White, Blue, Green, Red], plan.Palettes[0].Entries);
    }

    [Fact]
    public void Entry_for_an_unlisted_color_prefers_its_identity_then_the_nearest_entry()
    {
        var profile = SharedFirstColorProfile() with { HardwarePalette = TargetColorPalette.Rgb222 };
        var midGray = Rgb(0x555555);
        var plan = PalettePlan.Create(profile, [Background("tile", (White, 9), (midGray, 3), (Black, 2))]);
        var assignment = plan.AssignmentFor("tile");

        // #585858 shares #555555's RGB222 identity; #101010 shares Black's; #202020 is nearest to Black.
        Assert.Equal(assignment.Colors[midGray], assignment.EntryFor(Rgb(0x585858)));
        Assert.Equal(assignment.Colors[Black], assignment.EntryFor(Rgb(0x101010)));
        Assert.Equal(assignment.Colors[Black], assignment.EntryFor(Rgb(0x202020)));
    }

    [Fact]
    public void Duplicate_set_ids_are_rejected()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => PalettePlan.Create(
            FourColorProfile(),
            [Sprite("hero", (Red, 1)), Sprite("hero", (Blue, 1))]));

        Assert.Equal("Palette plan received color set 'hero' more than once.", exception.Message);
    }

    [Fact]
    public void Packed_palette_preserves_distinct_ramp_tones_when_entries_are_free()
    {
        var darkGreen = Rgb(0x3C8C3C);
        var lightGreen = Rgb(0x91BE84);
        var plan = PalettePlan.Create(
            SharedSixteenColorProfile(),
            [Background("tiles", (Rgb(0x305088), 40), (darkGreen, 30), (lightGreen, 20), (Rgb(0xF0F0D0), 10))]);

        var assignment = plan.AssignmentFor("tiles");
        var darkRef = assignment.Colors[darkGreen];
        var lightRef = assignment.Colors[lightGreen];
        Assert.NotEqual(darkRef, lightRef);
        var darkHw = plan.Palettes[darkRef.Palette].HardwareColors[darkRef.Entry]!.Value.Color;
        var lightHw = plan.Palettes[lightRef.Palette].HardwareColors[lightRef.Entry]!.Value.Color;
        Assert.Equal(Rgb(0x00AA55), darkHw);
        Assert.Equal(Rgb(0x55AA55), lightHw);
    }

    [Fact]
    public void Relative_ramp_separates_colliding_hardware_colors_preserving_lightness_order()
    {
        // Both #605048 and #A89070 naturally map to #757575 in this small palette; relative ramp gives
        // them distinct entries, so hardware colors separate preserving lightness order.
        var hardware = new TargetColorPalette(
        [
            new(0, Rgb(0x000000)),
            new(1, Rgb(0x432F00)),
            new(2, Rgb(0x757575)),
            new(3, Rgb(0xBCBCBC)),
            new(4, Rgb(0xFFFFFF)),
        ]);
        var profile = PalettePlanProfile.From(
            new TargetColorCapabilities(4, 2, TargetColorSpace.Indexed64, 0, false, 2, 1, 2, false),
            hardware) with
        {
            SpriteLayout = PaletteEntryLayout.RelativeRamp,
        };
        var darkRock = Rgb(0x605048);
        var lightRock = Rgb(0xA89070);
        Assert.Equal(hardware.Nearest(darkRock).Id, hardware.Nearest(lightRock).Id);

        var plan = PalettePlan.Create(profile, [Sprite("rock", (Rgb(0xE8E0C8), 10), (lightRock, 10), (darkRock, 10))]);

        var assignment = plan.AssignmentFor("rock");
        var own = assignment.OwnPalettes[0].HardwareColors;
        var lightHw = own[assignment.Colors[lightRock].Entry]!.Value;
        var darkHw = own[assignment.Colors[darkRock].Entry]!.Value;
        Assert.True(darkHw.Id < lightHw.Id, $"Expected darker hardware id before lighter, got {darkHw.Id} and {lightHw.Id}.");
    }

    [Fact]
    public void Packed_palette_keeps_imperceptible_noise_merged_instead_of_jumping_to_false_hues()
    {
        // #000000 and #070000 are sub-JND capture noise (dE00 = 2.66); the nearest lighter SMS color is
        // #550000 (extra dE00 > 15), so ramp preservation keeps them merged onto black.
        var plan = PalettePlan.Create(
            SharedSixteenColorProfile(),
            [Background("noise", (Black, 50), (Rgb(0x070000), 5), (White, 20))]);

        var assignment = plan.AssignmentFor("noise");
        Assert.Equal(assignment.Colors[Black], assignment.Colors[Rgb(0x070000)]);
    }

    [Fact]
    public void Kept_set_shares_hardware_color_with_scene_instead_of_splitting_scene_into_extra_palettes()
    {
        // A HUD font pinned to palette 0 with #000000 shares hardware black ($0F) with the scene's
        // near-black outline (#081820) rather than forcing the scene's tiles into a second palette.
        var hardware = new TargetColorPalette(
        [
            new(0x0F, Rgb(0x000000)),
            new(0x0C, Rgb(0x1B3F5F)),
            new(0x1C, Rgb(0x00838B)),
            new(0x2A, Rgb(0x4FDF4B)),
            new(0x3A, Rgb(0xABF3BF)),
        ]);
        var profile = PalettePlanProfile.From(
            new TargetColorCapabilities(4, 2, TargetColorSpace.Indexed64, 0, false, 2, 4, 4, true),
            hardware) with
        {
            CountDistinctRgbColors = true,
        };
        var plan = PalettePlan.Create(
            profile,
            [
                Background("tileA", (Rgb(0xE0F8D0), 40), (Rgb(0x081820), 10), (Rgb(0x346856), 10), (Rgb(0x88C070), 4)),
                Background("tileB", (Rgb(0xE0F8D0), 40), (Rgb(0x346856), 14), (Rgb(0x88C070), 10)),
                Background("hud", (Black, 20)) with { Palette = 0 },
            ]);

        Assert.Equal([0], plan.AssignmentFor("tileA").Palettes);
        Assert.Equal([0], plan.AssignmentFor("tileB").Palettes);
        Assert.Empty(plan.Diagnostics);
    }

    // Emberwick's tree crown on the Master System (#4156): both rings are nearest to #005500, and keeping them apart
    // takes the lighter ring 12.8 further from the art than its nearest, more than their contrast (5.5), less than three
    // times it.
    [Fact]
    public void Muted_ramp_tones_keep_apart_in_a_lighter_shade_of_their_hue()
    {
        var (darkRing, lightRing, grass) = (Rgb(0x285830), Rgb(0x286840), Rgb(0x489848));

        var plan = PalettePlan.Create(Rgb222Profile(colors: 4), [Background("crown", (darkRing, 110), (lightRing, 80), (grass, 40))]);

        Assert.Equal((Rgb(0x005500), Rgb(0x00AA55)), (Shown(plan, "crown", darkRing), Shown(plan, "crown", lightRing)));
    }

    // Emberwick's path (#4156): its two browns are nearest to #555500, and the palette is full, so the lighter takes the
    // shade another tile already shows.
    [Fact]
    public void A_ramp_tone_takes_the_entry_of_a_shade_another_tile_shows()
    {
        var (speck, path, sign) = (Rgb(0x786038), Rgb(0x887848), Rgb(0xA08860));

        var plan = PalettePlan.Create(Rgb222Profile(colors: 2), [Background("path", (path, 228), (speck, 28)), Background("sign", (sign, 78))]);

        Assert.Equal((Rgb(0x555500), Rgb(0xAAAA55)), (Shown(plan, "path", speck), Shown(plan, "path", path)));
    }

    // With every entry taken, the lighter brown's shade takes the entry of a lone gold that shows as the sign's color
    // at least cost (#4156).
    [Fact]
    public void A_ramp_tone_frees_the_entry_whose_color_moves_at_least_cost()
    {
        var (dark, light, gold, sign) = (Rgb(0x605030), Rgb(0x887040), Rgb(0xD8B028), Rgb(0xA89060));

        var plan = PalettePlan.Create(
            Rgb222Profile(colors: 3),
            [Background("path", (dark, 25), (light, 14)), Background("chest", (gold, 58)), Background("sign", (sign, 30))]);

        Assert.Equal(
            (Rgb(0x555500), Rgb(0xAA5500), Rgb(0xAAAA55)),
            (Shown(plan, "path", dark), Shown(plan, "path", light), Shown(plan, "chest", gold)));
    }

    // runner's sky and its pale blue are nearest to one cyan; the blue takes no cyan, 36 degrees from its hue, so the
    // sky takes the other (#4156).
    [Fact]
    public void A_tone_keeps_its_hue_family_and_the_other_tone_moves()
    {
        var (sky, blue) = (Rgb(0x9CFCF0), Rgb(0xA8E4FC));

        var plan = PalettePlan.Create(Rgb222Profile(colors: 4), [Background("bolt", (sky, 400), (blue, 368))]);

        Assert.Equal((Rgb(0x55FFFF), Rgb(0xAAFFFF)), (Shown(plan, "bolt", sky), Shown(plan, "bolt", blue)));
    }

    // One entry: the rings merge, and the plan names them; capture noise is no tone.
    [Fact]
    public void Merges_name_the_tones_one_hardware_color_shows()
    {
        var (darkRing, lightRing, noise) = (Rgb(0x285830), Rgb(0x286840), Rgb(0x070000));
        var sets = new[] { Background("crown", (darkRing, 110), (lightRing, 80)), Background("night", (Black, 50), (noise, 5)) };

        var plan = PalettePlan.Create(Rgb222Profile(colors: 2), sets);

        var merge = Assert.Single(plan.Merges(sets));
        Assert.Equal($"{Rgb(0x005500)}: {darkRing} {lightRing}", $"{merge.Shown}: {string.Join(" ", merge.Colors)}");
    }

    // The rings in two tiles side by side merge as in one (#4160): the contact names them.
    [Fact]
    public void Merges_name_the_tones_of_two_sets_that_touch()
    {
        var (darkRing, lightRing) = (Rgb(0x285830), Rgb(0x286840));
        var sets = new[] { Background("left", (darkRing, 110)), Background("right", (lightRing, 80)), Background("night", (Black, 50)) };

        var plan = PalettePlan.Create(Rgb222Profile(colors: 2), sets, contacts: [new PaletteContact(darkRing, lightRing)]);

        var merge = Assert.Single(plan.Merges(sets));
        Assert.Equal($"{Rgb(0x005500)}: {darkRing} {lightRing}", $"{merge.Shown}: {string.Join(" ", merge.Colors)}");
    }

    [Fact]
    public void Merges_leave_out_a_contact_with_a_color_only_a_quantized_set_shows()
    {
        var (darkRing, lightRing) = (Rgb(0x285830), Rgb(0x286840));
        var sets = new[] { Background("left", (darkRing, 110)), Background("right", (darkRing, 110), (Rgb(0xE0E0E0), 30), (Rgb(0xAA0000), 30), (Rgb(0x0000AA), 20), (lightRing, 5)) };

        var plan = PalettePlan.Create(Rgb222Profile(colors: 3), sets, contacts: [new PaletteContact(darkRing, lightRing)]);

        var quantized = Assert.Single(plan.Diagnostics);
        Assert.Equal(("right", PalettePlanDiagnosticKind.SetColorsQuantized), (quantized.SetId, quantized.Kind));
        Assert.Empty(plan.Merges(sets));
    }

    [Fact]
    public void Merges_leave_out_a_set_the_plan_quantized()
    {
        var sets = new[] { Background("crown", (Rgb(0x285830), 110), (Rgb(0x286840), 80), (Rgb(0xE0E0E0), 30), (Rgb(0xAA0000), 30)) };

        var plan = PalettePlan.Create(Rgb222Profile(colors: 2), sets);

        Assert.Equal(PalettePlanDiagnosticKind.SetColorsQuantized, Assert.Single(plan.Diagnostics).Kind);
        Assert.Empty(plan.Merges(sets));
    }

    [Fact]
    public void Ramp_separation_skips_closer_hardware_color_that_would_invert_lightness_order()
    {
        // Both darker (#747474) and lighter (#888888) map nearest to hardware color 1 (#757575).
        // Hardware color 0 (#727272) is closer to #888888 than hardware color 2 (#A2A2A2),
        // but taking #727272 would invert lightness order relative to the darker pinned color, so #888888 must take #A2A2A2.
        var hardware = new TargetColorPalette(
        [
            new(0, Rgb(0x727272)),
            new(1, Rgb(0x757575)),
            new(2, Rgb(0xA2A2A2)),
        ]);
        var profile = PalettePlanProfile.From(
            new TargetColorCapabilities(4, 2, TargetColorSpace.Indexed64, 0, false, 2, 1, 0, true),
            hardware);
        var darker = Rgb(0x747474);
        var lighter = Rgb(0x888888);
        Assert.Equal(1, hardware.Nearest(darker).Id);
        Assert.Equal(1, hardware.Nearest(lighter).Id);
        Assert.True(
            PaletteColorMetric.DistanceSquared(lighter, Rgb(0x727272)) <
            PaletteColorMetric.DistanceSquared(lighter, Rgb(0xA2A2A2)));

        var plan = PalettePlan.Create(
            profile,
            [Background("ramp", (darker, 20), (lighter, 20))],
            forcedSharedBackgroundColor: darker);

        var lightRef = plan.AssignmentFor("ramp").Colors[lighter];
        Assert.Equal(2, plan.Palettes[lightRef.Palette].HardwareColors![lightRef.Entry]!.Value.Id);
    }

    [Fact]
    public void Identity_layout_separates_touching_tones_when_shades_are_free()
    {
        var profile = PalettePlanProfile.From(new TargetColorCapabilities(
            ColorsPerPalette: 4,
            BitsPerPixel: 2,
            ColorSpace: TargetColorSpace.Grayscale4,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: false,
            MaxPaletteSlotsPerSprite: 2,
            BackgroundPalettes: 1,
            SpritePalettes: 2,
            BackgroundPalettesShareFirstColor: false)) with
        {
            BackgroundLayout = PaletteEntryLayout.Identity,
        };
        var darkBlue = Rgb(0x305088);
        var midBlue = Rgb(0x4270AE);
        var lightGreen = Rgb(0x91BE84);

        var plan = PalettePlan.Create(
            profile,
            [Background("tiles", (darkBlue, 32), (midBlue, 32), (lightGreen, 64))],
            contacts: [new PaletteContact(darkBlue, midBlue), new PaletteContact(midBlue, lightGreen)]);

        var assignment = plan.AssignmentFor("tiles");
        Assert.True(
            assignment.Colors[darkBlue].Entry > assignment.Colors[midBlue].Entry,
            $"Expected darker tone to take a darker shade than lighter tone, got {assignment.Colors[darkBlue].Entry} and {assignment.Colors[midBlue].Entry}.");
        Assert.True(assignment.Colors[midBlue].Entry > assignment.Colors[lightGreen].Entry);
    }

    // Two touching light grays, both nearest the light shade, 6.9 apart: the lighter takes white, 12.3 further from it,
    // more than their contrast but less than three times it, the identity layout's share of the rule (#4156).
    [Fact]
    public void Identity_layout_keeps_touching_tones_apart_at_up_to_three_times_their_contrast()
    {
        var profile = FourColorProfile() with
        {
            HardwarePalette = TargetColorPalette.Grayscale4,
            BackgroundLayout = PaletteEntryLayout.Identity,
        };
        var (shade, light) = (Rgb(0xA0A0A0), Rgb(0xB8B8B8));

        var plan = PalettePlan.Create(profile, [Background("stone", (shade, 32), (light, 32))], contacts: [new PaletteContact(shade, light)]);

        Assert.Equal((1, 0), (plan.AssignmentFor("stone").Colors[shade].Entry, plan.AssignmentFor("stone").Colors[light].Entry));
    }

    [Fact]
    public void Identity_layout_of_grays_lets_touching_tones_of_one_lightness_share_a_shade()
    {
        var profile = FourColorProfile() with
        {
            HardwarePalette = TargetColorPalette.Grayscale4,
            BackgroundLayout = PaletteEntryLayout.Identity,
        };
        // A cyan sky and a sand cloud, both nearest white: 26.6 apart in ΔE00, nearly all of it hue, which grays cannot
        // show, while the sky would take light gray at 4.8 more.
        var (sky, block) = (Rgb(0x9CFCF0), Rgb(0xFCECD8));

        var plan = PalettePlan.Create(profile, [Background("stage", (sky, 32), (block, 32))], contacts: [new PaletteContact(sky, block)]);

        Assert.Equal((0, 0), (plan.AssignmentFor("stage").Colors[sky].Entry, plan.AssignmentFor("stage").Colors[block].Entry));
    }

    [Fact]
    public void Identity_layout_leaves_tones_that_never_touch_on_their_nearest_shade()
    {
        var profile = FourColorProfile() with
        {
            HardwarePalette = TargetColorPalette.Grayscale4,
            BackgroundLayout = PaletteEntryLayout.Identity,
        };
        var darkBlue = Rgb(0x305088);
        var midBlue = Rgb(0x4270AE);

        var plan = PalettePlan.Create(
            profile,
            [Background("deep", (darkBlue, 32), (White, 32)), Background("shallow", (midBlue, 32), (White, 32))],
            contacts: [new PaletteContact(darkBlue, White), new PaletteContact(midBlue, White)]);

        Assert.Equal(2, plan.AssignmentFor("deep").Colors[darkBlue].Entry);
        Assert.Equal(2, plan.AssignmentFor("shallow").Colors[midBlue].Entry);
    }

    [Fact]
    public void Post_pack_ramp_expansion_pins_existing_entry_anchor_so_colliding_pair_separates()
    {
        // Set "a" fills all 4 natural entries of its palette so pre-pack ramp separation backs off
        // and natural packing + post-pack ExpandSlotRamps runs. In palette 1, #4B553A and #534B20
        // share one natural RGB222 color (#555555); pinning the anchor keeps both tones distinct.
        var profile = new PalettePlanProfile(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 2,
            SpritePalettes: 0,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: false,
            HardwarePalette: TargetColorPalette.Rgb222);
        var oliveA = Rgb(0x4B553A);
        var oliveB = Rgb(0x534B20);
        Assert.Equal(TargetColorPalette.Rgb222.Identity(oliveA), TargetColorPalette.Rgb222.Identity(oliveB));

        var plan = PalettePlan.Create(
            profile,
            [
                Background("a", (Rgb(0x605048), 20), (Rgb(0x705C50), 20), (Rgb(0xFF0000), 20), (Rgb(0x0000FF), 20), (Rgb(0x00FF00), 20)),
                Background("b", (oliveA, 20), (oliveB, 20)),
            ]);

        var b = plan.AssignmentFor("b");
        var refA = b.Colors[oliveA];
        var refB = b.Colors[oliveB];
        Assert.NotEqual(refA, refB);
        var hwA = plan.Palettes[refA.Palette].HardwareColors[refA.Entry]!.Value;
        var hwB = plan.Palettes[refB.Palette].HardwareColors[refB.Entry]!.Value;
        Assert.NotEqual(hwA.Id, hwB.Id);
    }

    [Fact]
    public void Unrelated_sprites_do_not_separate_each_others_colors()
    {
        // Two single-color sprites whose colors share the same nearest RGB222 color (#555555) are
        // independent resources; neither has an internal ramp, so both keep #555555.
        var darkGray = Rgb(0x404040);
        var midGray = Rgb(0x747474);
        var plan = PalettePlan.Create(
            SharedSixteenColorProfile(),
            [
                Sprite("hero", (darkGray, 20)),
                Sprite("enemy", (midGray, 20)),
            ]);

        var heroRef = plan.AssignmentFor("hero").Colors[darkGray];
        var enemyRef = plan.AssignmentFor("enemy").Colors[midGray];
        Assert.Equal(Rgb(0x555555), plan.Palettes[heroRef.Palette].HardwareColors[heroRef.Entry]!.Value.Color);
        Assert.Equal(Rgb(0x555555), plan.Palettes[enemyRef.Palette].HardwareColors[enemyRef.Entry]!.Value.Color);
    }

    [Fact]
    public void Quantization_completes_prefilled_kept_palette_before_duplicating_its_color_in_an_empty_slot()
    {
        // When quantization runs with a kept HUD color in palette 0, palette 0 completes with the
        // dominant tile's colors (sharing black at entry 1) rather than duplicating black into slot 1.
        var hardware = new TargetColorPalette(
        [
            new(0, Rgb(0xE0F8D0)),
            new(1, Rgb(0x000000)),
            new(2, Rgb(0x00838B)),
            new(3, Rgb(0x4FDF4B)),
            new(4, Rgb(0x4060D8)),
            new(5, Rgb(0xD83838)),
            new(6, Rgb(0xE8E0C8)),
            new(7, Rgb(0xF8C848)),
        ]);
        var profile = new PalettePlanProfile(4, 0, 2, 0, false, true, hardware);
        var grass = Rgb(0xE0F8D0);
        var black = Rgb(0x101018);
        var darkGreen = Rgb(0x346856);
        var midGreen = Rgb(0x88C070);
        var plan = PalettePlan.Create(
            profile,
            [
                Background("hud", (black, 20)) with { Palette = 0 },
                Background("grass", 50, (grass, 40), (midGreen, 20)),
                Background("tree", 20, (grass, 20), (black, 10), (darkGreen, 15), (midGreen, 15)),
                Background("water", 10, (grass, 20), (Rgb(0x4060D8), 20), (Rgb(0xE8E0C8), 10), (Rgb(0xF8C848), 10)),
                Background("roof", 5, (grass, 20), (Rgb(0xD83838), 20), (Rgb(0xE8E0C8), 10), (Rgb(0xF8C848), 10)),
            ]);

        Assert.Contains(plan.Diagnostics, diagnostic => diagnostic.Kind == PalettePlanDiagnosticKind.PalettesExceeded);
        Assert.Equal([0], plan.AssignmentFor("grass").Palettes);
        Assert.Equal([0], plan.AssignmentFor("tree").Palettes);
        Assert.Equal(1, plan.Palettes[0].HardwareColors[1]!.Value.Id);
    }

    [Fact]
    public void Pre_pack_ramp_separation_aligns_kept_set_color_entries_across_palettes()
    {
        // When pre-pack ramp separation succeeds (separating #605048/$00 and #A89070/$10 in tileA),
        // palette 1 (holding tileB's red $06 and black $0F) still places black at entry 1 to match
        // the HUD kept in palette 0 instead of sorting $06 ahead of $0F.
        var hardware = new TargetColorPalette(
        [
            new(0x00, Rgb(0x757575)),
            new(0x06, Rgb(0xA81000)),
            new(0x0F, Rgb(0x000000)),
            new(0x10, Rgb(0xBCBCBC)),
            new(0x20, Rgb(0xFFFFFF)),
        ]);
        var profile = new PalettePlanProfile(4, 0, 4, 0, false, true, hardware)
        {
            CountDistinctRgbColors = true,
        };
        var plan = PalettePlan.Create(
            profile,
            [
                Background("hud", (Black, 20)) with { Palette = 0 },
                Background("tileA", (White, 40), (Rgb(0x605048), 15), (Rgb(0xA89070), 15), (Black, 10)),
                Background("tileB", (White, 40), (Rgb(0xA00000), 15), (Black, 10)),
            ]);

        Assert.Empty(plan.Diagnostics);
        Assert.Equal(0x0F, plan.Palettes[0].HardwareColors[1]!.Value.Id);
        var tileBPalette = plan.AssignmentFor("tileB").Palettes[0];
        Assert.NotEqual(0, tileBPalette);
        Assert.Equal(0x0F, plan.Palettes[tileBPalette].HardwareColors[1]!.Value.Id);
    }

    [Fact]
    public void Single_palette_quantization_picks_individual_colors_over_redundant_shades_of_one_tile()
    {
        // A 4-entry palette (entry 0 shared + 3 free): tileA carries four near-identical greens (only one is
        // needed), while tileB and tileC each carry a distant color. Picking whole tiles fills all 3 free entries
        // with tileA's near-duplicate greens and drops both distant colors; picking one color at a time keeps
        // one green plus both distant colors.
        var profile = new PalettePlanProfile(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 1,
            SpritePalettes: 0,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: true,
            HardwarePalette: TargetColorPalette.Rgb444);
        var green1 = Rgb(0x227722);
        var green2 = Rgb(0x228822);
        var green3 = Rgb(0x337722);
        var red = Rgb(0xDD2222);
        var blue = Rgb(0x2244EE);

        var plan = PalettePlan.Create(
            profile,
            [
                Background("ground", (Black, 200)),
                Background("tileA", (Black, 10), (green1, 60), (green2, 60), (green3, 60)),
                Background("tileB", (Black, 10), (red, 40)),
                Background("tileC", (Black, 10), (blue, 40)),
            ]);

        var kept = plan.Palettes[0].HardwareColors.OfType<TargetHardwareColor>().Select(hw => hw.Color).ToHashSet();
        Assert.Contains(red, kept);
        Assert.Contains(blue, kept);
        Assert.Contains(kept, color => color == green1 || color == green2 || color == green3);
    }

    [Fact]
    public void Quantization_refines_palette_by_swapping_out_a_redundant_greedy_pick_without_moving_pinned_entries()
    {
        // A 4-entry palette (entry 0 shared + 1 pinned HUD color + 2 free): mid sits halfway between low and high,
        // so greedy's first pick chooses mid (saving error on both low and high at once), and its second pick
        // chooses high, leaving {mid, high}; 1-swap replaces mid with low, yielding {low, high} while keeping
        // the pinned HUD entry intact.
        var profile = new PalettePlanProfile(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 1,
            SpritePalettes: 0,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: true,
            HardwarePalette: TargetColorPalette.Rgb444);
        var pinned = Rgb(0x222299);
        var low = Rgb(0xAAEEAA);
        var mid = Rgb(0xDDDDAA);
        var high = Rgb(0xEEAAAA);

        var plan = PalettePlan.Create(
            profile,
            [
                Background("hud", (pinned, 10)) with { Palette = 0 },
                Background("ground", (Black, 200)),
                Background("a", (low, 50)),
                Background("b", (mid, 1)),
                Background("c", (high, 50)),
            ]);

        var kept = plan.Palettes[0].HardwareColors.OfType<TargetHardwareColor>().Select(hw => hw.Color).ToHashSet();
        Assert.Equal(pinned, plan.Palettes[0].HardwareColors[1]?.Color);
        Assert.Contains(low, kept);
        Assert.Contains(high, kept);
        Assert.DoesNotContain(mid, kept);
    }

    private static PalettePlanProfile SharedFirstColorProfile() =>
        new(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 2,
            SpritePalettes: 1,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: true,
            HardwarePalette: TargetColorPalette.Rgb444);

    // One Master System palette of the given entries, none shared.
    private static PalettePlanProfile Rgb222Profile(int colors) =>
        new(
            ColorsPerPalette: colors,
            TransparentIndex: 0,
            BackgroundPalettes: 1,
            SpritePalettes: 0,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: false,
            HardwarePalette: TargetColorPalette.Rgb222);

    // The NES's yellows and black.
    private static PalettePlanProfile MustardProfile() =>
        SharedFirstColorProfile() with
        {
            HardwarePalette = new TargetColorPalette([new(0, Rgb(0x887000)), new(1, Rgb(0xF3BF3F)), new(2, Rgb(0x432F00)), new(3, Black)]),
            CountDistinctRgbColors = true,
        };

    private static PalettePlanProfile SharedSixteenColorProfile() =>
        PalettePlanProfile.From(new TargetColorCapabilities(
            ColorsPerPalette: 16,
            BitsPerPixel: 4,
            ColorSpace: TargetColorSpace.Rgb222,
            SpriteTransparentIndex: 0,
            SpritesShareBackgroundPalettes: true,
            MaxPaletteSlotsPerSprite: 4,
            BackgroundPalettes: 2,
            SpritePalettes: 1,
            BackgroundPalettesShareFirstColor: false));

    private static PalettePlanProfile FourColorProfile() =>
        new(
            ColorsPerPalette: 4,
            TransparentIndex: 0,
            BackgroundPalettes: 1,
            SpritePalettes: 2,
            SpritesShareBackgroundPalettes: false,
            BackgroundPalettesShareFirstColor: false,
            HardwarePalette: TargetColorPalette.Rgb444);

    private static PaletteColorSet Sprite(string id, params (PaletteRgb Color, int Count)[] colors) =>
        new(id, PaletteKind.Sprite, colors.ToDictionary(item => item.Color, item => item.Count));

    private static PaletteColorSet Sprite(string id, int maxPalettes, params (PaletteRgb Color, int Count)[] colors) =>
        new(id, PaletteKind.Sprite, colors.ToDictionary(item => item.Color, item => item.Count), MaxPalettes: maxPalettes);

    private static PaletteColorSet Background(string id, params (PaletteRgb Color, int Count)[] colors) =>
        new(id, PaletteKind.Background, colors.ToDictionary(item => item.Color, item => item.Count));

    private static PaletteColorSet Background(string id, int weight, params (PaletteRgb Color, int Count)[] colors) =>
        new(id, PaletteKind.Background, colors.ToDictionary(item => item.Color, item => item.Count), weight);

    // The hardware color a set's color shows.
    private static PaletteRgb? Shown(PalettePlan plan, string setId, PaletteRgb color)
    {
        var entry = plan.AssignmentFor(setId).Colors[color];
        return plan.Palettes[entry.Palette].HardwareColors[entry.Entry]?.Color;
    }

    private static PaletteRgb Rgb(int hex) => new((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    // Distinct Rgb222 colors: every channel is one of the four exact two-bit levels.
    private static PaletteRgb[] Distinct(int count, int offset) =>
        Enumerable.Range(offset, count)
            .Select(index => new PaletteRgb((byte)((index >> 4 & 3) * 85), (byte)((index >> 2 & 3) * 85), (byte)((index & 3) * 85)))
            .ToArray();

    private static Dictionary<PaletteRgb, int> Counts(IEnumerable<PaletteRgb> colors) =>
        colors.Select((color, index) => (color, index)).ToDictionary(item => item.color, item => 100 - item.index);

    private static string Describe(PalettePlan plan) =>
        string.Join(";", plan.Palettes.Select(palette => $"{palette.Index}:{string.Join(",", palette.Entries.Select(entry => entry?.ToString() ?? "-"))}"))
        + "|" + string.Join(";", plan.Assignments.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
            $"{pair.Key}:{string.Join(",", pair.Value.Palettes)}:{string.Join(",", pair.Value.Colors.OrderBy(color => color.Key.Key).Select(color => $"{color.Key}={color.Value.Palette}/{color.Value.Entry}"))}"))
        + "|" + string.Join(";", plan.Diagnostics.Select(diagnostic => diagnostic.Message));
}
