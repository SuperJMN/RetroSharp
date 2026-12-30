namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// Whole-program hardware sprite placement plan (#4563): one walk of Main, placing each if/else after seeing all of its
// arms so shared bands inside counted loops take the largest arm's size regardless of arm order (#4544), applying
// target pass-stride alignment (#4516) and shared if/else hardware sprite slots.
public sealed class SpritePlacementPlanTests
{
    private const string DrawExtern =
        """
        [intrinsic("RetroSharp.Portable2D.SpriteDraw")]
        extern void draw(u8 sprite, i16 x, i16 y, u8 frame, bool flipX, u8 palette, u8 effect);
        """;

    private static readonly Target2DCapabilities Capabilities = Portable2DChecksTests.FullCapabilities();

    private static readonly TargetIntrinsicCatalog Intrinsics = new(
        "test",
        "Test",
        [
            TargetIntrinsicDescriptor.FromPluginOperation(
                "RetroSharp.Portable2D",
                new SdkPluginOperationDescriptor(
                    Portable2DIds.SpriteDrawOperationId,
                    SdkPluginReturnKind.Void,
                    RuntimeArity: 5,
                    SdkPluginOperationCallKind.Statement,
                    [
                        new(0, SdkPluginOperandRole.AssetRef, "sprite"),
                        new(5, SdkPluginOperandRole.ConstPaletteSlot, "palette"),
                    ],
                    []),
                SdkPluginTargetLoweringDescriptor.LibraryEmitter("test", Portable2DIds.SpriteDrawOperationId, []),
                []),
        ]);

    private static SpritePlacementPlan Plan(
        string body,
        IReadOnlyDictionary<string, int[]> spriteFrames,
        int hardwareSprites = 64,
        int reservedSprites = 0,
        bool namesPassesByFirstSprite = false,
        string declarations = "")
    {
        var handles = spriteFrames.Keys
            .Select(name => new SdkResourceHandle(name, "sprite", "SpriteAsset"))
            .ToArray();
        foreach (var handle in handles)
        {
            body = body.Replace($"draw({handle.Name},", $"draw({handle.Symbol},", StringComparison.Ordinal);
        }

        var source = $"{DrawExtern}\n{declarations}\nvoid Main() {{\n{body}\n}}";
        var parsed = new RetroSharpParser().Parse(new SourceFile("test.rcs", source)).Value;
        var main = parsed.Functions.Single(function => function.Name == "Main");
        var functions = LanguageFrontend.FunctionsByName(parsed);
        var bySymbol = handles.ToDictionary(handle => handle.Symbol, handle => handle.Name, StringComparer.Ordinal);
        var resources = SdkResourceDeclarationRegistry.Default.WithResourceHandles(handles);
        var target = new SpriteDrawTarget("Test", hardwareSprites)
        {
            Reserved = reservedSprites > 0 ? new Sdk2DReservedSprites(reservedSprites, "the HUD") : Sdk2DReservedSprites.None,
        };
        var options = new Sdk2DCollectionOptions(Intrinsics, resources);
        var frameRegions = Portable2DAnalysis.AnalyzeFrameRegions(main.Block, functions, Capabilities, options);
        return SpritePlacementPlan.Create(
            main.Block,
            functions,
            Capabilities,
            SharedBodyPlan.None,
            options,
            target,
            id => new SpriteDrawArt(bySymbol[id], "", _ => spriteFrames[bySymbol[id]]),
            frameRegions,
            namesPassesByFirstSprite);
    }

    private static SpriteDrawPlan[] OrderedPlans(SpritePlacementPlan plan) =>
        plan.Draws.Values.ToArray();

    [Theory]
    [InlineData("Small", "Big", "Small")]
    [InlineData("Big", "Small", "Small")]
    [InlineData("Small", "Small", "Big")]
    public void Counted_loop_if_else_arms_share_one_band_sized_to_the_largest_arm_regardless_of_arm_order(
        string first, string second, string third)
    {
        var body = $$"""
            u8 k = 0;
            for (u8 i = 0; i < 4; i += 1) {
                if (k == 0) { draw({{first}}, 0, 0, 0, false, 0, 0); }
                else if (k == 1) { draw({{second}}, 0, 0, 0, false, 0, 0); }
                else { draw({{third}}, 0, 0, 0, false, 0, 0); }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Small"] = [1], ["Big"] = [4] };

        var plan = Plan(body, frames, namesPassesByFirstSprite: true);

        Assert.Equal(16, plan.MaxEnd);
        Assert.Equal(3, plan.Draws.Count);
        Assert.All(plan.Draws.Values, draw =>
        {
            Assert.Equal(0, draw.FirstSprite);
            Assert.Equal(4, draw.Stride);
            Assert.Equal(4, draw.Bands);
        });
    }

    [Fact]
    public void Nested_if_else_and_sequential_draws_inside_a_counted_loop_share_bands_by_size()
    {
        const string body = """
            u8 a = 0;
            u8 b = 0;
            for (u8 i = 0; i < 4; i += 1) {
                if (a == 0) {
                    draw(Small, 0, 0, 0, false, 0, 0);
                    if (b == 0) {
                        draw(Med, 0, 0, 0, false, 0, 0);
                    } else {
                        draw(Big, 0, 0, 0, false, 0, 0);
                    }
                } else {
                    draw(Big, 0, 0, 0, false, 0, 0);
                    draw(Small, 0, 0, 0, false, 0, 0);
                }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Small"] = [1], ["Med"] = [2], ["Big"] = [4] };

        var plan = Plan(body, frames);
        var draws = OrderedPlans(plan);

        Assert.Equal(20, plan.MaxEnd);
        Assert.Equal(5, draws.Length);
        Assert.All(draws, draw =>
        {
            Assert.Equal(4, draw.Bands);
            Assert.True(draw.Stride >= draw.Pieces);
        });
        Assert.False(Overlaps(draws[0], draws[1]));
        Assert.False(Overlaps(draws[0], draws[2]));
        Assert.False(Overlaps(draws[3], draws[4]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sequential_small_then_big_arm_shares_the_large_band_with_a_big_only_arm(bool pairFirst)
    {
        const string pairArm = """
            draw(Small, 0, 0, 0, false, 0, 0);
            draw(Big, 0, 0, 0, false, 0, 0);
            """;
        const string singleArm = "draw(Big, 0, 0, 0, false, 0, 0);";
        var body = $$"""
            u8 k = 0;
            for (u8 i = 0; i < 10; i += 1) {
                if (k == 0) { {{(pairFirst ? pairArm : singleArm)}} }
                else { {{(pairFirst ? singleArm : pairArm)}} }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Small"] = [1], ["Big"] = [4] };

        var plan = Plan(body, frames, hardwareSprites: 64);
        var draws = OrderedPlans(plan);

        Assert.Equal(50, plan.MaxEnd);
        Assert.Equal(3, draws.Length);
        Assert.All(draws, draw =>
        {
            Assert.Equal(10, draw.Bands);
            Assert.True(draw.Stride >= draw.Pieces);
        });
        var (pairSmall, pairBig) = pairFirst ? (draws[0], draws[1]) : (draws[1], draws[2]);
        Assert.False(Overlaps(pairSmall, pairBig));
    }

    [Fact]
    public void Counted_loop_allocates_bands_in_first_draw_call_site_order()
    {
        const string body = """
            for (u8 i = 0; i < 3; i += 1) {
                draw(Small, 0, 0, 0, false, 0, 0);
                draw(Big, 0, 0, 0, false, 0, 0);
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Small"] = [1], ["Big"] = [4] };

        var plan = Plan(body, frames);
        var draws = OrderedPlans(plan);

        Assert.Equal(15, plan.MaxEnd);
        Assert.Equal(new SpriteDrawPlan(0, 1, 3, 1), draws[0]);
        Assert.Equal(new SpriteDrawPlan(3, 4, 3, 4), draws[1]);
    }

    private static bool Overlaps(SpriteDrawPlan left, SpriteDrawPlan right) =>
        left.FirstSprite < right.End && right.FirstSprite < left.End;

    [Fact]
    public void Zero_piece_draw_inside_a_counted_loop_does_not_consume_a_shared_band_slot()
    {
        const string body = """
            u8 a = 0;
            for (u8 i = 0; i < 4; i += 1) {
                if (a == 0) {
                    draw(Empty, 0, 0, 0, false, 0, 0);
                    draw(Big, 0, 0, 0, false, 0, 0);
                } else {
                    draw(Small, 0, 0, 0, false, 0, 0);
                }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Empty"] = [0], ["Small"] = [1], ["Big"] = [4] };

        var plan = Plan(body, frames);
        var draws = OrderedPlans(plan);

        Assert.Equal(16, plan.MaxEnd);
        Assert.Equal(0, draws[0].Stride);
        Assert.Equal(new SpriteDrawPlan(0, 4, 4, 4), draws[1]);
        Assert.Equal(new SpriteDrawPlan(0, 4, 4, 1), draws[2]);
    }

    [Theory]
    [InlineData(1, 16, 4, 4)]
    [InlineData(4, 4, 1, 16)]
    public void Exclusive_arms_outside_a_loop_share_hardware_sprites_across_different_pass_counts(
        int thenPasses, int thenPieces, int elsePasses, int elsePieces)
    {
        var body = $$"""
            u8 room = 0;
            draw(Hud, 0, 0, 0, false, 0, 0);
            if (room == 0) {
                for (u8 i = 0; i < {{thenPasses}}; i += 1) { draw(ThenArt, 0, 0, 0, false, 0, 0); }
            } else {
                for (u8 j = 0; j < {{elsePasses}}; j += 1) { draw(ElseArt, 0, 0, 0, false, 0, 0); }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Hud"] = [10], ["ThenArt"] = [thenPieces], ["ElseArt"] = [elsePieces] };

        var plan = Plan(body, frames);
        var draws = OrderedPlans(plan);

        Assert.Equal(26, plan.MaxEnd);
        Assert.Equal(new SpriteDrawPlan(0, 10, 1, 10), draws[0]);
        Assert.Equal(new SpriteDrawPlan(10, thenPieces, thenPasses, thenPieces), draws[1]);
        Assert.Equal(new SpriteDrawPlan(10, elsePieces, elsePasses, elsePieces), draws[2]);
    }

    [Fact]
    public void Arms_inside_a_one_pass_loop_reuse_sprites_without_unifying_strides()
    {
        const string body = """
            u8 a = 0;
            for (u8 i = 0; i < 1; i += 1) {
                if (a == 0) { draw(Small, 0, 0, 0, false, 0, 0); }
                else { draw(Big, 0, 0, 0, false, 0, 0); }
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Small"] = [4], ["Big"] = [8] };

        var plan = Plan(body, frames);
        var draws = OrderedPlans(plan);

        Assert.Equal(8, plan.MaxEnd);
        Assert.Equal(new SpriteDrawPlan(0, 4, 1, 4), draws[0]);
        Assert.Equal(new SpriteDrawPlan(0, 8, 1, 8), draws[1]);
    }

    // #4516: a target that names a pass by its first sprite keeps one stride for the passes that start at a sprite.
    [Fact]
    public void Names_passes_by_first_sprite_gives_a_smaller_single_pass_draw_the_existing_stride_and_bumps_a_larger_or_multi_pass_draw()
    {
        const string body = """
            u8 a = 0;
            draw(Lead, 0, 0, 0, false, 0, 0);
            if (a == 0) {
                draw(Hero, 0, 0, 0, false, 0, 0);
            } else if (a == 1) {
                draw(Dot, 0, 0, 0, false, 0, 0);
                draw(Next, 0, 0, 0, false, 0, 0);
            } else {
                draw(Boss, 0, 0, 0, false, 0, 0);
            }
            """;
        var frames = new Dictionary<string, int[]> { ["Lead"] = [8], ["Hero"] = [4], ["Dot"] = [1], ["Next"] = [2], ["Boss"] = [16] };

        var plan = Plan(body, frames, namesPassesByFirstSprite: true);
        var draws = OrderedPlans(plan);

        Assert.Equal(new SpriteDrawPlan(0, 8, 1, 8), draws[0]);
        Assert.Equal(new SpriteDrawPlan(8, 4, 1, 4), draws[1]);
        Assert.Equal(new SpriteDrawPlan(8, 4, 1, 1), draws[2]);
        Assert.Equal(new SpriteDrawPlan(12, 2, 1, 2), draws[3]);
        Assert.Equal(new SpriteDrawPlan(9, 16, 1, 16), draws[4]);
    }

    // A loop whose body writes its counter, by an assignment or by a call that writes it through its receiver (#4662),
    // which the lowering has made a call of its function by then, counts no constant passes: its draw takes no band of
    // each pass.
    [Theory]
    [InlineData("i = 3;")]
    [InlineData("Grow(i);")]
    public void A_counted_loop_whose_body_writes_its_counter_gives_its_draws_no_bands(string write)
    {
        var frames = new Dictionary<string, int[]> { ["Art"] = [2] };

        var plan = Plan(
            $"for (u8 i = 0; i < 4; i += 1) {{ draw(Art, 0, 0, 0, false, 0, 0); {write} }}",
            frames,
            declarations: "void Grow(this u8 value) { value = 3; }");

        Assert.Equal(new SpriteDrawPlan(0, 2, 1, 2), Assert.Single(OrderedPlans(plan)));
    }

    [Fact]
    public void Rejects_constant_frame_past_the_sprites_last_frame()
    {
        var frames = new Dictionary<string, int[]> { ["Art"] = [10] };

        var outOfRange = Assert.Throws<CompilerDiagnosticException>(() => Plan("draw(Art, 0, 0, 1, false, 0, 0);", frames));
        Assert.Equal(DiagnosticCodes.SdkArgumentOutOfRange, outOfRange.Diagnostics[0].Code);
    }

    [Fact]
    public void Rejects_draws_exceeding_target_hardware_sprites()
    {
        var frames = new Dictionary<string, int[]> { ["Art"] = [10] };

        var overflow = Assert.Throws<CompilerDiagnosticException>(() => Plan("for (u8 i = 0; i < 7; i += 1) { draw(Art, 0, 0, 0, false, 0, 0); }", frames, hardwareSprites: 64));
        Assert.Equal(DiagnosticCodes.SdkOperationTarget, overflow.Diagnostics[0].Code);
        Assert.Contains("brings the program's draws to 70 Test hardware sprites, more than the 64 it has", overflow.Message, StringComparison.Ordinal);
    }
}
