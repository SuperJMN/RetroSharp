namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>A sprite-budget program on one target: it builds, or its build fails with a message that contains <see cref="Rejection"/>.</summary>
internal sealed record SpriteBudgetOutcome(string? Rejection)
{
    public static SpriteBudgetOutcome Builds { get; } = new((string?)null);

    public static SpriteBudgetOutcome Rejects(string message) => new(message);
}

/// <summary>
/// A sprite-budget program and its outcome on each target, the same unless a target's limits differ. The Game Gear
/// shares the Master System's outcome unless the case gives its own, for a message that names the target.
/// </summary>
internal sealed record SpriteBudgetConformanceCase(
    string Name,
    string Source,
    SpriteBudgetOutcome GameBoy,
    SpriteBudgetOutcome Nes,
    SpriteBudgetOutcome MasterSystem,
    SpriteBudgetOutcome? GameGear = null)
{
    public SpriteBudgetConformanceCase(string name, string source, SpriteBudgetOutcome everywhere)
        : this(name, source, everywhere, everywhere, everywhere)
    {
    }

    public SpriteBudgetOutcome For(string target) => target switch
    {
        "Game Boy" => GameBoy,
        "NES" => Nes,
        "Master System" => MasterSystem,
        "Game Gear" => GameGear ?? MasterSystem,
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "No outcome for this target."),
    };

    public override string ToString() => Name;
}

/// <summary>
/// The sprite budget counts alike on every target (#1393): the Game Boy, NES and Master System test
/// projects each build every case, so a target that counts a draw or an actor differently fails here.
/// The rule lives in <c>SdkSpriteBudget</c>. The art is one frame of eight 8-pixel cells in five
/// opaque colors: the NES draws its fourth and fifth colors with an overlay piece, which the budget
/// counts in the frame but not on a line (<see cref="Art"/>); the Game Boy and the Master System
/// have no overlay. A column differs only where a target's sprite limits do. A draw in loops whose
/// passes would share its sprites, so that only the last pass shows, is rejected alike too (#1316). The hardware
/// sprites each draw keeps, and the refusals of a frame past the last and of draws that keep more sprites than the
/// target has, are one plan's too (<c>SpriteDrawPlan</c>, #1646), whose second art, <see cref="FramesArt"/>, has a
/// small frame and a wide one: a draw of a constant frame keeps that frame's sprites, one of a run-time frame the
/// widest frame's, in the frame and on its line. So is the range of a piece's offset from the sprite's origin, in
/// either form of <c>Sprite.Asset</c> (#1775): two tall one-color columns, <see cref="ColumnArtFile"/> and
/// <see cref="TowerArtFile"/>, whose pieces lie at the same offsets on every target, 8x8 or 8x16, and
/// <see cref="TallArtFile"/>, whose flips the program's draws share. That range holds over the sprites the program
/// draws, in every orientation any of its draws shows.
/// </summary>
internal static class SpriteBudgetConformanceCases
{
    public const string ArtFile = "overlay.png";

    private const string BoxedArtFile = "overlay.aseprite";

    public const string FramesArtFile = "frames.aseprite";

    /// <summary>An 8x160 column: its last piece lies 152 pixels below the top on the NES and the Master System, 144 on the Game Boy.</summary>
    public const string ColumnArtFile = "column.aseprite";

    /// <summary>An 8x272 column: a piece lies 256 pixels below the top on every target.</summary>
    public const string TowerArtFile = "tower.png";

    private const string BoxedTowerArtFile = "tower.aseprite";

    /// <summary>A 16x200 frame whose pixels fill only its top 16 rows: a flip on Y takes them 184 pixels down.</summary>
    public const string TallArtFile = "tall.aseprite";

    /// <summary>A 72x8 frame of nine 8-pixel cells: fits Game Boy's 10-sprite line, exceeds NES/SMS/GG's 8.</summary>
    public const string WideArtFile = "wide.png";

    /// <summary>An 88x8 frame of eleven 8-pixel cells: exceeds every target's scanline sprite limit.</summary>
    public const string TooWideArtFile = "too-wide.png";

    /// <summary>Two 88x8 frames in one color: the first one 8-pixel cell, the second eleven.</summary>
    public const string WideFramesArtFile = "wide-frames.aseprite";

    /// <summary>The art: 64x8 pixels, the last cell holding the colors the NES draws as an overlay.</summary>
    public static IReadOnlyList<string> Art { get; } = Enumerable
        .Repeat(new string('1', 40) + "22222222" + "33333333" + "14445555", 8)
        .ToArray();

    /// <summary>Two 64x8 frames in one color: the first one 8-pixel cell, the second eight.</summary>
    public static IReadOnlyList<string> FramesArt { get; } = Enumerable
        .Repeat("1" + new string('0', 63) + new string('1', 64), 8)
        .ToArray();

    private static readonly (byte R, byte G, byte B, byte A)[] Palette =
    [
        (0, 0, 0, 0),
        (255, 255, 255, 255),
        (190, 190, 190, 255),
        (120, 120, 120, 255),
        (60, 60, 60, 255),
        (20, 20, 20, 255),
    ];

    private const string PlainForm = """Sprite.Asset("overlay.png")""";

    // The explicit layout, which a box gives: an 8x8 one at the frame's top-left corner.
    private const string LayoutForm = """Sprite.Asset("overlay.aseprite")""";

    // The second art in the layout form, which composes each frame of its own cells on every target.
    private const string FramesLayoutForm = """Sprite.Asset("frames.aseprite")""";

    // The column in the layout form with an 8x16 box at its top: a flip on Y mirrors its pieces around that
    // box, up to 144 pixels above the origin.
    private const string ColumnLayoutForm = """Sprite.Asset("column.aseprite", 1)""";

    // The tower in the layout form.
    private const string TowerLayoutForm = """Sprite.Asset("tower.aseprite", 1)""";

    // The second art as Art, which the program draws, and the tower as Tower, which it never draws.
    private const string FramesAndUndrawnTower = FramesLayoutForm + ";\nSpriteAsset Tower = " + TowerLayoutForm;

    // The tall art in the layout form with a box 12 pixels wide: a flip on X puts a piece left of the origin.
    private const string TallLayoutForm = """Sprite.Asset("tall.aseprite", 1)""";

    private const string WidePlainForm = """Sprite.Asset("wide.png")""";

    private const string TooWidePlainForm = """Sprite.Asset("too-wide.png")""";

    private const string WideFramesLayoutForm = """Sprite.Asset("wide-frames.aseprite")""";

    private static string SingleDrawTooWide(string target, int limit, string sprite, int count, string? actor = null) =>
        $"Target '{target}' supports {limit} hardware sprites per scanline, but "
        + (actor is null ? $"sprite '{sprite}'" : $"actor '{actor}' sprite '{sprite}'")
        + $" uses {count} hardware sprites on its busiest scanline.";

    private static string UnionActorPool() => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Small = {{FramesLayoutForm}};
        SpriteAsset Wide = {{TooWidePlainForm}};

        void DrawWide(i16 sx, i16 sy) { Sprite.Draw(Wide, sx, sy, 0); }

        struct Tiny : IActor
        {
            bool on; i16 x; i16 y;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 sx, i16 sy) { Sprite.Draw(Small, sx, sy, 0); }
        }

        struct Giant : IActor
        {
            bool on; i16 x; i16 y;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 sx, i16 sy) { DrawWide(sx, sy); }
        }

        union Foe(Tiny, Giant) : IActor;

        void Main()
        {
            Video.Init();
            ActorSlots<Foe, 2> pool;
            while (true)
            {
                Video.WaitVBlank();
                pool.Draw(0, 0);
            }
        }
        """;

    private static string PieceTooFarFromTheOrigin(int offset, string range) =>
        $"Sprite asset 'Art' places a piece {offset} pixels from its origin, outside {range}: a frame keeps each piece's offset in a byte, "
        + "signed once a piece lies above or left of the origin, as a flipped draw can put it. Make the art smaller or split it into several sprites.";

    private static string Program(string asset, string body) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Art = {{asset}};

        void Main()
        {
            Video.Init();
            {{body}}
        }
        """;

    private static string Drawing(string asset, string draws) => Program(asset, $$"""
        while (true)
        {
            Video.WaitVBlank();
            {{draws}}
        }
        """);

    // An ActorSlots pool of actors that draw the art as actorDraw says, drawn each frame as frameDraw says.
    private static string ActorPool(string asset, int capacity, string actorDraw, string frameDraw) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Art = {{asset}};

        struct Blob : IActor
        {
            bool on; i16 x;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => 40;
            void Draw(i16 sx, i16 sy) { {{actorDraw}} }
        }

        void Main()
        {
            Video.Init();
            ActorSlots<Blob, {{capacity}}> pool;
            while (true)
            {
                Video.WaitVBlank();
                {{frameDraw}}
            }
        }
        """;

    // Rows drawn by a counted loop inside a loop whose passes call a helper that returns before
    // its wait on the first pass. Called once, the helper is inlined on every target; called
    // again after the loop, the Game Boy emits it once as a subroutine.
    private static string RowsPausedByAHelperThatReturnsEarly(bool calledAgain) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Art = {{PlainForm}};

        void Pause(u8 t)
        {
            if (t == 0) { return; }
            Video.WaitVBlank();
        }

        void Main()
        {
            Video.Init();
            while (true)
            {
                for (u8 t in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, t * 40 + c * 20, 0); } Pause(t); }
                {{(calledAgain ? "Pause(1);" : "Video.WaitVBlank();")}}
            }
        }
        """;

    private const string OneDraw = "Sprite.Draw(Art, sx, sy, 0);";

    private const string PoolDrawnFromALoop = "for (u8 layer in 0..2) { pool.Draw(0, layer * 40); }";

    private const string OnlyTheLastPassOfNestedLoopsShows =
        "Sprite 'Art' is drawn inside two `for` loops that run in the same frame, so the inner loop reuses its hardware sprites on every pass of the outer loop and only the last pass would show.";

    private const string NestingThroughACall =
        "The nesting can come through a called function: a loop inside an actor's Draw that pool.Draw calls, or pool.Draw called from a loop.";

    private const string OnlyTheLastPassOfARunTimeLoopShows =
        "Sprite 'Art' is drawn inside a `for` loop that cannot give each pass sprites of its own (a run-time bound, a step other than 1, a counter that is not u8 or that the body writes), so every pass reuses the same hardware sprites and only the last pass would show.";

    // Eight draws of the art, each on rows of its own: 64 sprites, 72 with the NES overlay.
    private static string EightDrawsOnTheirOwnRows(string asset) =>
        Drawing(asset, string.Join("\n", Enumerable.Range(0, 8).Select(index => $"Sprite.Draw(Art, 24, {index * 20}, 0);")));

    // A constant frame just past the last, the same refusal on every target whatever the asset's form.
    private const string FrameOneOfOne = "'Sprite.Draw' argument 4 asks for frame 1 of sprite 'Art', which has 1 frame";

    // Ten draws of the art over five frames, two in each: no frame passes its limits, but each draw keeps its own
    // hardware sprites, 80 of them, 90 with the NES overlay.
    private static string TenDrawsOverFiveFrames { get; } = Drawing(PlainForm, string.Join("\n", Enumerable.Range(0, 5).Select(_ =>
        "Sprite.Draw(Art, 24, 20, 0); Sprite.Draw(Art, 24, 60, 0); Video.WaitVBlank();")));

    private static string TooManyHardwareSprites(int total, string target, int limit) =>
        $"Sprite.Draw of sprite 'Art' brings the program's draws to {total} {target} hardware sprites, more than the {limit} it has: "
        + "each draw in the program keeps its own, as many as the widest frame it may show takes. Draw fewer or smaller sprites, "
        + "or draw a constant frame of a sprite whose frames differ in size.";

    public static IReadOnlyList<SpriteBudgetConformanceCase> All { get; } =
    [
        new(
            "a draw of a full line leaves the overlay off the line's sprites",
            Drawing(PlainForm, "Sprite.Draw(Art, 24, 40, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw of a full line in the layout form leaves the overlay off the line's sprites",
            Drawing(LayoutForm, "Sprite.Draw(Art, 24, 40, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "two draws on one line take more sprites than a line has",
            Drawing(PlainForm, "Sprite.Draw(Art, 0, 40, 0); Sprite.Draw(Art, 80, 40, 0);"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 10 hardware sprites per scanline, but 16 are required on scanline 40"),
            Nes: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40")),
        new(
            "the arms of an if take the larger arm's sprites on a line, not their sum",
            Drawing(PlainForm, "u8 c = 0; c += 1; if (c > 1) { Sprite.Draw(Art, 0, 40, 0); } else { Sprite.Draw(Art, 80, 40, 0); }"),
            SpriteBudgetOutcome.Builds),
        new(
            "each arm of an if counts its own sprites on a line",
            Drawing(PlainForm, "u8 c = 0; c += 1; if (c > 1) { Sprite.Draw(Art, 0, 40, 0); Sprite.Draw(Art, 80, 40, 0); } else { Sprite.Draw(Art, 80, 40, 0); }"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 10 hardware sprites per scanline, but 16 are required on scanline 40"),
            Nes: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40")),
        new(
            "each arm of an if counts its own sprites on a line, the else arm too",
            Drawing(PlainForm, "u8 c = 0; c += 1; if (c > 1) { Sprite.Draw(Art, 80, 40, 0); } else { Sprite.Draw(Art, 0, 40, 0); Sprite.Draw(Art, 80, 40, 0); }"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 10 hardware sprites per scanline, but 16 are required on scanline 40"),
            Nes: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40")),
        new(
            "the overlay takes sprites of its own in the frame",
            EightDrawsOnTheirOwnRows(PlainForm),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 40 hardware sprites per frame, but 64 are required"),
            Nes: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 72 are required"),
            MasterSystem: SpriteBudgetOutcome.Builds),
        new(
            "the overlay takes sprites of its own in the frame in the layout form",
            EightDrawsOnTheirOwnRows(LayoutForm),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 40 hardware sprites per frame, but 64 are required"),
            Nes: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 72 are required"),
            MasterSystem: SpriteBudgetOutcome.Builds),
        new(
            "a constant frame past the last one is rejected",
            Drawing(PlainForm, "Sprite.Draw(Art, 24, 40, 1);"),
            SpriteBudgetOutcome.Rejects(FrameOneOfOne)),
        new(
            "a constant frame past the last one in the layout form is rejected",
            Drawing(LayoutForm, "Sprite.Draw(Art, 24, 40, 1);"),
            SpriteBudgetOutcome.Rejects(FrameOneOfOne)),
        new(
            "draws that keep more hardware sprites than the target has are rejected",
            TenDrawsOverFiveFrames,
            GameBoy: SpriteBudgetOutcome.Rejects(TooManyHardwareSprites(48, "Game Boy", 40)),
            Nes: SpriteBudgetOutcome.Rejects(TooManyHardwareSprites(72, "NES", 64)),
            MasterSystem: SpriteBudgetOutcome.Rejects(TooManyHardwareSprites(72, "Master System", 64)),
            GameGear: SpriteBudgetOutcome.Rejects(TooManyHardwareSprites(72, "Game Gear", 64))),
        new(
            "a draw of a constant frame keeps only that frame's hardware sprites",
            Drawing(FramesLayoutForm, string.Join("\n", Enumerable.Range(0, 9).Select(index => $"Sprite.Draw(Art, 24, {index * 16}, 0);"))),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw of a run-time frame takes the sprites of the widest frame in the frame",
            Drawing(FramesLayoutForm, "u8 frame = 0;\n" + string.Join("\n", Enumerable.Range(0, 9).Select(index => $"Sprite.Draw(Art, 24, {index * 16}, frame);"))),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 40 hardware sprites per frame, but 72 are required"),
            Nes: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 72 are required"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 72 are required")),
        new(
            "a draw of a run-time frame takes the sprites of the widest frame on its line",
            Drawing(FramesLayoutForm, "u8 frame = 0; Sprite.Draw(Art, 0, 40, frame); Sprite.Draw(Art, 80, 40, frame);"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 10 hardware sprites per scanline, but 16 are required on scanline 40"),
            Nes: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40")),
        new(
            "pieces more than 127 pixels below the origin build in the layout form",
            Drawing(ColumnLayoutForm, "Sprite.Draw(Art, 24, 8, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "a piece 256 pixels below the origin is rejected",
            Drawing("""Sprite.Asset("tower.png")""", "Sprite.Draw(Art, 24, 8, 0);"),
            SpriteBudgetOutcome.Rejects(PieceTooFarFromTheOrigin(256, "0..255"))),
        new(
            "a piece 256 pixels below the origin is rejected in the layout form",
            Drawing(TowerLayoutForm, "Sprite.Draw(Art, 24, 8, 0);"),
            SpriteBudgetOutcome.Rejects(PieceTooFarFromTheOrigin(256, "0..255"))),
        new(
            "an asset the program never draws builds, a piece 256 pixels below its origin included",
            Drawing(FramesAndUndrawnTower, "Sprite.Draw(Art, 24, 8, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw's flip limits the offsets another draw of the sprite shows to a signed byte",
            Drawing(TallLayoutForm, "bool flip = true; Sprite.DrawTransformed(Art, 24, 8, 0, flip, false); Sprite.DrawTransformed(Art, 64, 8, 0, false, true);"),
            SpriteBudgetOutcome.Rejects(PieceTooFarFromTheOrigin(184, "-128..127"))),
        new(
            "a flip that puts pieces above the origin limits every offset to a signed byte in the layout form",
            Drawing(ColumnLayoutForm, "bool flip = true; Sprite.DrawTransformed(Art, 24, 8, 0, false, flip);"),
            SpriteBudgetOutcome.Rejects(PieceTooFarFromTheOrigin(128, "-128..127"))),
        new(
            "a draw in a single counted loop shows every pass",
            Drawing(PlainForm, "for (u8 p in 0..4) { Sprite.Draw(Art, 24, p * 20, 0); }"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw in a counted loop takes the sprites of every pass in the frame",
            Drawing(PlainForm, "for (u8 p in 0..9) { Sprite.Draw(Art, 24, p * 16, 0); }"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 40 hardware sprites per frame, but 72 are required"),
            Nes: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 81 are required"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 64 hardware sprites per frame, but 72 are required")),
        new(
            "a draw in a counted loop that skips passes with an if shows every pass it runs",
            Drawing(PlainForm, "u8 count = 2; for (u8 p in 0..4) { if (p < count) { Sprite.Draw(Art, 24, p * 20, 0); } }"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw in nested counted loops would show only its last pass",
            Drawing(PlainForm, "for (u8 r in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, r * 40 + c * 20, 0); } }"),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfNestedLoopsShows)),
        new(
            "an actor pool drawn from a loop would show only its last pass",
            ActorPool(PlainForm, 2, OneDraw, PoolDrawnFromALoop),
            SpriteBudgetOutcome.Rejects(NestingThroughACall)),
        new(
            "a loop inside an actor's Draw would show only its last pass",
            ActorPool(PlainForm, 2, "for (u8 s in 0..2) { Sprite.Draw(Art, sx, sy + s * 20, 0); }", "pool.Draw(0, 0);"),
            SpriteBudgetOutcome.Rejects(NestingThroughACall)),
        new(
            "a pool of one actor drawn from a loop takes the loop's bands",
            ActorPool(PlainForm, 1, OneDraw, PoolDrawnFromALoop),
            SpriteBudgetOutcome.Builds),
        new(
            "a loop of one pass inside a counted loop leaves the draw to the outer loop's bands",
            Drawing(PlainForm, "for (u8 r in 0..2) { for (u8 k in 0..1) { Sprite.Draw(Art, 24, r * 40 + k * 20, 0); } }"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw in a loop that never runs inside a counted loop is never drawn",
            Drawing(PlainForm, "for (u8 r in 0..2) { for (u8 k in 0..0) { Sprite.Draw(Art, 24, r * 40, 0); } Sprite.Draw(Art, 24, r * 40 + 20, 0); }"),
            SpriteBudgetOutcome.Builds),
        new(
            "a counted loop inside a loop that waits for a frame only on some passes would show only its last pass",
            Drawing(PlainForm, "for (u8 t in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, t * 40 + c * 20, 0); } if (t == 1) { Video.WaitVBlank(); } }"),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfNestedLoopsShows)),
        new(
            "a counted loop inside a loop whose helper can return before its wait would show only its last pass",
            RowsPausedByAHelperThatReturnsEarly(calledAgain: false),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfNestedLoopsShows)),
        new(
            "a counted loop inside a loop whose shared helper can return before its wait would show only its last pass",
            RowsPausedByAHelperThatReturnsEarly(calledAgain: true),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfNestedLoopsShows)),
        new(
            "a counted loop inside a loop whose passes can continue before the wait would show only its last pass",
            Drawing(PlainForm, "for (u8 t in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, t * 40 + c * 20, 0); } if (t == 0) { continue; } Video.WaitVBlank(); }"),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfNestedLoopsShows)),
        new(
            "a pass that continues before the wait shows its draws beside the next pass's",
            Program(PlainForm, "u8 again = 0; while (true) { if (again == 0) { Sprite.Draw(Art, 0, 40, 0); again = 1; continue; } Sprite.Draw(Art, 80, 40, 0); again = 0; Video.WaitVBlank(); }"),
            GameBoy: SpriteBudgetOutcome.Rejects("supports 10 hardware sprites per scanline, but 16 are required on scanline 40"),
            Nes: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40"),
            MasterSystem: SpriteBudgetOutcome.Rejects("supports 8 hardware sprites per scanline, but 16 are required on scanline 40")),
        new(
            "a draw in a loop with a run-time bound would show only its last pass",
            Drawing(PlainForm, "u8 count = 2; for (u8 p = 0; p < count; p++) { Sprite.Draw(Art, 24, p * 20, 0); }"),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfARunTimeLoopShows)),
        new(
            "a draw in a counted loop inside a loop that waits for a frame takes the inner loop's bands",
            Drawing(PlainForm, "for (u8 t in 0..60) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, t + c * 20, 0); } Video.WaitVBlank(); }"),
            SpriteBudgetOutcome.Builds),
        new(
            "a draw in a loop with a run-time bound inside a loop that waits for a frame would show only its last pass",
            Drawing(PlainForm, "u8 count = 2; for (u8 t in 0..60) { for (u8 c = 0; c < count; c++) { Sprite.Draw(Art, 24, t + c * 20, 0); } Video.WaitVBlank(); }"),
            SpriteBudgetOutcome.Rejects(OnlyTheLastPassOfARunTimeLoopShows)),
        new(
            "a draw in nested loops that wait for a frame on every pass shows each pass in its own frame",
            Drawing(PlainForm, "for (u8 r in 0..2) { for (u8 c in 0..2) { Sprite.Draw(Art, 24, r * 40 + c * 20, 0); Video.WaitVBlank(); } }"),
            SpriteBudgetOutcome.Builds),
        new(
            "an actor drawing a sprite wider than 8 hardware sprites on a line is rejected on 8-sprite targets",
            ActorPool(WidePlainForm, 1, OneDraw, "pool.Draw(0, 0);"),
            GameBoy: SpriteBudgetOutcome.Builds,
            Nes: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("nes", 8, "Art", 9, "Blob")),
            MasterSystem: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("sms", 8, "Art", 9, "Blob")),
            GameGear: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gg", 8, "Art", 9, "Blob"))),
        new(
            "an actor drawing a sprite wider than every target's scanline limit is rejected",
            ActorPool(TooWidePlainForm, 1, OneDraw, "pool.Draw(0, 0);"),
            GameBoy: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gb", 10, "Art", 11, "Blob")),
            Nes: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("nes", 8, "Art", 11, "Blob")),
            MasterSystem: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("sms", 8, "Art", 11, "Blob")),
            GameGear: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gg", 8, "Art", 11, "Blob"))),
        new(
            "an actor's busiest line leaves the NES overlay off and multiple instances fit",
            ActorPool(PlainForm, 3, OneDraw, "pool.Draw(0, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "a union actor's Draw names the concrete case actor that exceeds the scanline limit",
            UnionActorPool(),
            GameBoy: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gb", 10, "Wide", 11, "Giant")),
            Nes: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("nes", 8, "Wide", 11, "Giant")),
            MasterSystem: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("sms", 8, "Wide", 11, "Giant")),
            GameGear: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gg", 8, "Wide", 11, "Giant"))),
        new(
            "a wider single draw at a run-time Y that exceeds the scanline limit is rejected after a narrower draw",
            Drawing(TooWidePlainForm + ";\nSpriteAsset Small = " + FramesLayoutForm, "Sprite.Draw(Small, 0, 16, 0); u8 y = 40; Sprite.Draw(Art, 0, y, 0);"),
            GameBoy: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gb", 10, "Art", 11)),
            Nes: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("nes", 8, "Art", 11)),
            MasterSystem: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("sms", 8, "Art", 11)),
            GameGear: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gg", 8, "Art", 11))),
        new(
            "a too-wide sprite drawn at a constant Y below the screen builds",
            Drawing(TooWidePlainForm, "Sprite.Draw(Art, 0, 240, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "an actor drawing a constant narrow frame of a wider multi-frame sprite builds",
            ActorPool(WideFramesLayoutForm, 1, OneDraw, "pool.Draw(0, 0);"),
            SpriteBudgetOutcome.Builds),
        new(
            "an actor drawing a run-time frame of a multi-frame sprite checks its widest frame",
            ActorPool(WideFramesLayoutForm, 1, "u8 frame = 0; Sprite.Draw(Art, sx, sy, frame);", "pool.Draw(0, 0);"),
            GameBoy: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gb", 10, "Art", 11, "Blob")),
            Nes: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("nes", 8, "Art", 11, "Blob")),
            MasterSystem: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("sms", 8, "Art", 11, "Blob")),
            GameGear: SpriteBudgetOutcome.Rejects(SingleDrawTooWide("gg", 8, "Art", 11, "Blob"))),
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var conformanceCase in All)
            {
                names.Add(conformanceCase.Name);
            }

            return names;
        }
    }

    public static SpriteBudgetConformanceCase Named(string name) => All.Single(conformanceCase => conformanceCase.Name == name);

    /// <summary>Builds the case's program on a target, with the art in its directory, and checks the outcome.</summary>
    public static void Assert(SpriteBudgetConformanceCase conformanceCase, string target, Action<string, string> build)
    {
        var directory = WriteArt();
        var outcome = conformanceCase.For(target);
        if (outcome.Rejection is { } rejection)
        {
            var error = Xunit.Assert.ThrowsAny<InvalidOperationException>(() => build(conformanceCase.Source, directory));
            Xunit.Assert.True(
                error.Message.Contains(rejection, StringComparison.Ordinal),
                $"{target} rejected '{conformanceCase.Name}' with '{error.Message}', expected a message containing '{rejection}'.");
            return;
        }

        build(conformanceCase.Source, directory);
    }

    /// <summary>A new directory holding every art file of the cases.</summary>
    public static string WriteArt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.SpriteBudgetConformance", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestSprite.Write(Path.Combine(directory, ArtFile), 64, 8, 1, (x, y) => Palette[Art[y][x] - '0']);
        TestSprite.Write(Path.Combine(directory, BoxedArtFile), 64, 8, 1, (x, y) => Palette[Art[y][x] - '0'], box: (0, 0, 8, 8));
        TestSprite.Write(Path.Combine(directory, FramesArtFile), 64, 8, 2, (x, y) => Palette[FramesArt[y][x] - '0'], box: (0, 0, 64, 8));
        TestSprite.Write(Path.Combine(directory, ColumnArtFile), 8, 160, 1, (_, _) => Palette[1], box: (0, 0, 8, 16));
        TestSprite.Write(Path.Combine(directory, TowerArtFile), 8, 272, 1, (_, _) => Palette[1]);
        TestSprite.Write(Path.Combine(directory, BoxedTowerArtFile), 8, 272, 1, (_, _) => Palette[1], box: (0, 0, 8, 272));
        TestSprite.Write(Path.Combine(directory, TallArtFile), 16, 200, 1, (_, y) => y < 16 ? Palette[1] : Palette[0], box: (0, 0, 12, 200));
        TestSprite.Write(Path.Combine(directory, WideArtFile), 72, 8, 1, (_, _) => Palette[1]);
        TestSprite.Write(Path.Combine(directory, TooWideArtFile), 88, 8, 1, (_, _) => Palette[1]);
        TestSprite.Write(Path.Combine(directory, WideFramesArtFile), 88, 8, 2, (x, _) => x == 0 || x >= 88 ? Palette[1] : Palette[0], box: (0, 0, 88, 8));
        return directory;
    }
}
