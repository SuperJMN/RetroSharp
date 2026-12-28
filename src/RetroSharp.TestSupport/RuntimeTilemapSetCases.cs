namespace RetroSharp.TestSupport;

using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;

/// <summary>
/// Tilemap.Set with run-time arguments, which every target runs alike (#1806): the write waits for the next frame
/// boundary, which writes it inside the vertical blank, so a cell set after a frame wait shows from the next one; a
/// loop that sets more cells than the boundary's queue holds waits for a vertical blank to empty it; and a program
/// that never waits for a frame writes each cell in the next vertical blank; a world activation drops the writes
/// still queued for the world it replaces; a call of constants inside an if or a loop is a run-time write too, not setup, which only the
/// top level of Main or Start draws, with constant arguments and before any run-time write (#2374, #2369): the same
/// call shows the same in Start, in Update and in a helper both call, and a constant cell set after a run-time write of
/// the same cell shows the constant one; and in a scene with a tileset, tile n is the tileset's tile n, which shows whether the map
/// draws it or not, at run time or in the setup, and the active scene's tileset's in a program of several (#2368); with a
/// 16x16 tileset, x and y count its tiles and the whole tile shows on the grid, also in a program whose scenes differ
/// in tile size (#2373). A tile Scene.SetTile names shows as its tileset draws it in a scene whose map places it
/// nowhere (#3332). A setup Text.Print, as samples/text-print writes it, shows the font's glyphs in the cells it
/// names, in the font's colors (#3253), and a blank cell for a space the font lacks (#3232); a printed number shows
/// its characters in the cells of its widest form, at run time, also in setup position and on every frame (#3235). A
/// run-time print shows over the scene it is made in, after each activation; one left waiting when an activation
/// begins does not reach the new scene, and one made while it is pending shows once it completes (#3293). A Hud.Print,
/// as samples/hud writes it, shows in the HUD's rows at the bottom of the screen, whole, with what was last printed and
/// the blank background elsewhere, over the scene the program starts with and again over each scene an activation
/// brings (#3236); on the Game Boy, whose HUD is the window, it stays still while the camera scrolls the scene, as
/// samples/scrolling-hud scrolls it, and a run-time write in its rows goes behind it (#1225). No write reaches video
/// memory while the picture is drawn.
/// </summary>
internal static class RuntimeTilemapSetCases
{
    // Built-in tile 1 is solid on every target.
    private const int Solid = 1;

    // The tile the fill case fills with.
    private const int Filled = 2;

    public static IReadOnlyCollection<string> All => (IReadOnlyCollection<string>)Cases.Keys;

    private const string WholeLargestTile = "a run-time tile of a 32x32 tileset shows whole and a row past the grid is dropped";

    /// <summary>Every case; the Game Boy runs them all.</summary>
    public static TheoryData<string> AllNames => NamesWhere(_ => true);

    private static TheoryData<string> NamesWhere(Func<string, bool> keep)
    {
        var data = new TheoryData<string>();
        foreach (var name in All.Where(keep))
        {
            data.Add(name);
        }

        return data;
    }

    // World one all sky, world two all ground, as tall as every target's screen, so that each shows from the screen's
    // top row (#3635).
    private static readonly Lazy<string> ActivationWorlds = new(() => CollectiblePrograms.Worlds(
        "tile-pieces",
        8,
        32,
        30,
        ("one.tmj", Enumerable.Repeat(1, 32 * 30).ToArray(), null),
        ("two.tmj", Enumerable.Repeat(2, 32 * 30).ToArray(), null)));

    // Ten 8x8 tiles of four grays, each its own pattern, side by side.
    private static readonly Lazy<string> NumberedTiles = new(() => NumberedTilesImage(reversed: false));

    // The same ten tiles, right to left.
    private static readonly Lazy<string> ReversedNumberedTiles = new(() => NumberedTilesImage(reversed: true));

    // The issue's map (#2368): 32x30 cells of tile 1, but tile 6 at 0,0 and tile 3 at 1,0; tiles 0, 2, 4, 5 and 7
    // to 9 lie in the tileset only.
    private static readonly Lazy<string> NumberedWorld = new(() => NumberedMap(30));

    // The numbered world, whose tile 8, which its map places nowhere, Scene.SetTile names "eight" (#3332).
    private static readonly Lazy<string> NamedNumberedWorld = new(() => NumberedMap(30, [new { id = 8, properties = new[] { new { name = "name", type = "string", value = "eight" } } }]));

    // The same world, whose tile 8 animates through tiles 8 and 9, a quarter of a second each (#3332).
    private static readonly Lazy<string> AnimatedNamedNumberedWorld = new(() => NumberedMap(30, [new
    {
        id = 8,
        properties = new[] { new { name = "name", type = "string", value = "eight" } },
        animation = new[] { new { tileid = 8, duration = 250 }, new { tileid = 9, duration = 250 } },
    }]));

    // Two scenes as tall as every target's screen, so that each shows from the screen's top row (#3635), each over its
    // own tileset, which the maps draw from different tiles: scene one all tile 1 of the numbered tiles, scene two tile
    // 5 of the reversed ones, but tile 2 at 0,0.
    private static readonly Lazy<string> TwoNumberedWorlds = new(() =>
    {
        var two = Enumerable.Repeat(5 + 1, 32 * 30).ToArray();
        two[0] = 2 + 1;
        return CollectiblePrograms.Worlds(
            ("one.tmj", NumberedTiles.Value, 8, 32, 30, Enumerable.Repeat(1 + 1, 32 * 30).ToArray(), []),
            ("two.tmj", ReversedNumberedTiles.Value, 8, 32, 30, two, []));
    });

    // The numbered world, and the two numbered worlds, beside samples/text-print's font.
    private static readonly Lazy<string> NumberedWorldWithFont = new(() => WithFont(NumberedWorld.Value));

    private static readonly Lazy<string> TwoNumberedWorldsWithFont = new(() => WithFont(TwoNumberedWorlds.Value));

    // Two scenes as tall as every target's screen, so each activation draws its bottom rows: scene one all tile 1 of the
    // numbered tiles, scene two all tile 5 of the reversed ones; beside samples/text-print's font.
    private static readonly Lazy<string> TwoTallWorldsWithFont = new(() => WithFont(CollectiblePrograms.Worlds(
        ("one.tmj", NumberedTiles.Value, 8, 32, 30, Enumerable.Repeat(1 + 1, 32 * 30).ToArray(), []),
        ("two.tmj", ReversedNumberedTiles.Value, 8, 32, 30, Enumerable.Repeat(5 + 1, 32 * 30).ToArray(), []))));

    // TwoTallWorldsWithFont's scenes with their last two rows, 28 and 29, under the HUD's, of a red and white tile, the
    // tileset's 11th, which takes a palette of its own where the target has several.
    private static readonly Lazy<string> TwoTallWorldsColoredBelowWithFont = new(() => WithFont(CollectiblePrograms.Worlds(
        ("one.tmj", NumberedTilesImage(reversed: false, colored: true), 8, 32, 30, ColoredBelow(1), []),
        ("two.tmj", NumberedTilesImage(reversed: true, colored: true), 8, 32, 30, ColoredBelow(5), []))));

    private static int[] ColoredBelow(int tile) =>
        [.. Enumerable.Range(0, 32 * 30).Select(cell => cell / 32 >= 28 ? 10 + 1 : tile + 1)];

    /// <summary>
    /// The directory <paramref name="directory"/> with samples/text-print's font beside its files, as font.png, copied
    /// whole and moved into place, since the directory is shared and a test may read its font meanwhile (#4623).
    /// </summary>
    internal static string WithFont(string directory)
    {
        var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        System.IO.File.Copy(FontImage, written);
        System.IO.File.Move(written, Path.Combine(directory, "font.png"), overwrite: true);
        return directory;
    }

    // Six 16x16 tiles of four grays (#2373), each four subtiles of its own, side by side.
    private static readonly Lazy<string> LargeTiles = new(() => NumberedTilesImage(reversed: false, size: 16, count: 6));

    // A scene of 16x15 cells of 16x16 tile 1, but tile 4 at 0,0: the whole 256x240 screen.
    private static readonly Lazy<string> LargeWorld = new(() =>
    {
        var data = Enumerable.Repeat(1 + 1, 16 * 15).ToArray();
        data[0] = 4 + 1;
        return CollectiblePrograms.Worlds(LargeTiles.Value, 16, 16, 15, ("level.tmj", data, []));
    });

    // Six 32x32 tiles, and a scene of 8x7 of them, all tile 1.
    private static readonly Lazy<string> LargestTiles = new(() => NumberedTilesImage(reversed: false, size: 32, count: 6));

    private static readonly Lazy<string> LargestWorld = new(() =>
        CollectiblePrograms.Worlds(LargestTiles.Value, 32, 8, 7, ("level.tmj", Enumerable.Repeat(1 + 1, 8 * 7).ToArray(), [])));

    /// <summary>The directory of the scene of 32x32 tiles, 8x7 of them, whose map is level.tmj.</summary>
    internal static string LargestTilesDirectory => LargestWorld.Value;

    // samples/text-print's font beside an 8x8 sprite of two colors.
    private static readonly Lazy<string> PrintBesideSprite = new(() =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("retrosharp-text-print-").FullName;
        System.IO.File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        TestPng.Write(Path.Combine(directory, "hero.png"), 8, 8, (x, y) =>
            (x + (2 * y)) % 3 == 0 ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)0, (byte)0));
        return directory;
    });

    // samples/world-strip's corridor beside samples/scrolling-hud's font and face.
    private static readonly Lazy<string> CorridorWithHudFont = new(() =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("retrosharp-repeating-hud-").FullName;
        System.IO.File.Copy(TestRepository.Path("samples/world-strip/assets/backgrounds/corridor.png"), Path.Combine(directory, "corridor.png"));
        System.IO.File.Copy(TestRepository.Path("samples/scrolling-hud/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
        System.IO.File.Copy(TestRepository.Path("samples/scrolling-hud/assets/icons/face.png"), Path.Combine(directory, "face.png"));
        return directory;
    });

    // A font of every character a number shows, and L and V, each glyph black on white: a mark of its own along its top
    // row, the number after its place in the font, in bits, and the diagonals and a bottom bar some of them share.
    private static readonly Lazy<string> NumberFont = new(() =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("retrosharp-text-numbers-").FullName;
        TestPng.Write(Path.Combine(directory, "font.png"), 8 * NumberCharacters.Length, 8, (x, y) =>
        {
            var (glyph, column) = (x / 8, x % 8);
            var black = (y == 0 && ((glyph + 1) >> (column % 6) & 1) == 1)
                || (column == y && glyph % 2 == 0)
                || (column == 7 - y && glyph % 3 == 0)
                || (y == 7 && column <= glyph % 8);
            return black ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
        });
        return directory;
    });

    private const string NumberCharacters = "0123456789ABCDEF-LV ";

    // The same all tile 1, under the setup's cells.
    private static readonly Lazy<string> PlainLargeWorld = new(() => CollectiblePrograms.Worlds(LargeTiles.Value, 16, 16, 15, ("level.tmj", Enumerable.Repeat(1 + 1, 16 * 15).ToArray(), [])));

    // Scene one over 8x8 tiles, scene two over 16x16 ones, both as tall as every target's screen (#3635).
    private static readonly Lazy<string> MixedWorlds = new(() => CollectiblePrograms.Worlds(
        ("one.tmj", NumberedTiles.Value, 8, 32, 30, Enumerable.Repeat(1 + 1, 32 * 30).ToArray(), []),
        ("two.tmj", LargeTiles.Value, 16, 16, 15, Enumerable.Repeat(1 + 1, 16 * 15).ToArray(), [])));

    private static readonly IReadOnlyDictionary<string, (Func<int, string> Source, Func<string?> Directory, Action<TileChangeMachine> Assert)> Cases =
        new Dictionary<string, (Func<int, string>, Func<string?>, Action<TileChangeMachine>)>(StringComparer.Ordinal)
        {
            ["a cell set after a frame wait shows from the next"] = (_ => EachFrameProgram, () => null, AssertEachFrame),
            ["a constant cell set in an if or a loop shows when it runs"] = (_ => ConstantCellInBranchProgram, () => null, AssertConstantCellInBranch),
            ["a run-time cell set in Start, in Update and in a helper both call shows"] = (_ => RuntimeCellInGameProgram, () => null, AssertRuntimeCellInGame),
            ["a constant cell set after a run-time write of the same cell shows the constant one"] = (_ => CellAfterRuntimeWriteProgram, () => null, AssertCellAfterRuntimeWrite),
            ["a cell set twice in setup before a frame wait shows the second, and the first again after a run-time write that may set it"] = (_ => CellSetTwiceProgram, () => null, AssertCellSetTwice),
            ["a setup fill after a run-time write that may set one of its cells shows the fill"] = (_ => FillAfterRuntimeWriteProgram, () => null, AssertFillAfterRuntimeWrite),
            ["a loop that fills the queue waits for a vertical blank"] = (_ => FullQueueProgram, () => null, machine => AssertBlockOnceDone(machine, columns: 4..24, rows: 2..10)),
            ["a program that never waits writes each cell in a vertical blank"] = (_ => NeverWaitingProgram, () => null, AssertNeverWaiting),
            ["a library's cell writes show at the next frame boundary, and the room it reads counts them"] = (LibraryCellsProgram, () => null, AssertLibraryCells),
            ["a library's cell write shows the machine's own tile in a scene with a tileset"] = (LibraryCellInSceneProgram, () => NumberedWorld.Value, AssertLibraryCellInScene),
            ["a library's cell write shows the machine's own tile in the scene a program activates"] = (LibraryCellInActiveSceneProgram, () => TwoNumberedWorlds.Value, AssertLibraryCellShown),
            ["a library's flush writes the queued cells at once while a commit holds the display off"] = (_ => LibraryCellFlushProgram, () => TwoNumberedWorlds.Value, AssertLibraryCellShown),
            ["an activation drops the cells queued for the scene it replaces"] = (_ => ActivationProgram, () => ActivationWorlds.Value, AssertActivation),
            ["a run-time tile number shows the tileset's tile"] = (_ => RunTimeNumberProgram, () => NumberedWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 6), (1, 0, 3), (2, 0, 1), .. Enumerable.Range(0, 8).Select(tile => (4 + tile, 4, tile))])),
            ["a folded operand keeps its run-time write in setup and a resource binds by slot"] = (
                _ => FoldedSetupProgram, () => NumberedWorld.Value,
                machine => AssertTilesetTiles(machine, [(4, 4, 3), (5, 4, 6), (6, 4, 3)])),
            ["a setup tile number shows the tileset's tile"] = (_ => SetupNumberProgram, () => NumberedWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 6), (1, 0, 3), (4, 6, 8), (5, 6, 1), (6, 6, 7), (7, 6, 7)])),
            ["a tile Scene.SetTile names shows the tileset's tile in a scene whose map places it nowhere"] = (_ => SetUnplacedTileProgram, () => NamedNumberedWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 6), (1, 0, 3), (4, 4, 8), (5, 4, 1)])),
            ["an animated tile Scene.SetTile names animates in a scene whose map places it nowhere"] = (_ => SetUnplacedTileProgram, () => AnimatedNamedNumberedWorld.Value, AssertAnimatedUnplacedTile),
            ["a setup cell shows over the map only when set after Scene.Map"] = (_ => SetupOverMapProgram, () => null, AssertSetupOverMap),
            ["a tile number shows the active scene's tileset tile"] = (_ => ActiveSceneNumberProgram, () => TwoNumberedWorlds.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 2), (1, 0, 5), .. Enumerable.Range(0, 8).Select(tile => (4 + tile, 2, tile))],
                ReversedNumberedTiles.Value)),
            ["a run-time tile of a 16x16 tileset shows whole at its grid cell"] = (_ => LargeRunTimeProgram, () => LargeWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 4), (1, 0, 1), .. Enumerable.Range(0, 5).Select(tile => (3 + tile, 2, tile))],
                LargeTiles.Value,
                size: 16)),
            [WholeLargestTile] = (_ => LargestRunTimeProgram, () => LargestWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(3, 2, 4), (0, 0, 1), (1, 0, 1), (1, 1, 1), (1, 3, 1)],
                LargestTiles.Value,
                size: 32)),
            ["a setup tile and fill of a 16x16 tileset show whole at the grid"] = (_ => LargeSetupProgram, () => PlainLargeWorld.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 1), (4, 3, 5), (6, 3, 2), (7, 3, 2)],
                LargeTiles.Value,
                size: 16)),
            ["samples/text-print shows the font's glyphs where its setup prints them"] = (
                _ => System.IO.File.ReadAllText(TestRepository.Path("samples/text-print/text.rcs")),
                () => TestRepository.Path("samples/text-print"),
                AssertTextPrintSample),
            [PrintBesideSpriteCase] = (_ => PrintBesideSpriteProgram, () => PrintBesideSprite.Value, AssertPrintBesideSprite),
            [PrintBesideDrawnSpriteCase] = (_ => PrintBesideDrawnSpriteProgram, () => PrintBesideSprite.Value, AssertTextPrintSample),
            ["a tile number shows whole in a scene of larger tiles after one of 8x8"] = (_ => MixedScenesProgram, () => MixedWorlds.Value, machine => AssertTilesetTiles(
                machine,
                [(0, 0, 1), (1, 1, 3), (5, 2, 4)],
                LargeTiles.Value,
                size: 16)),
            [RunTimeTextSampleCase] = (
                _ => System.IO.File.ReadAllText(TestRepository.Path("samples/text-runtime/text.rcs")),
                () => TestRepository.Path("samples/text-runtime"),
                AssertRunTimeTextSample),
            [RepeatedPrintCase] = (RepeatedPrintProgram, () => TestRepository.Path("samples/text-print/assets/fonts"), AssertRepeatedPrint),
            [NoFrameWaitPrintCase] = (
                _ => NoFrameWaitPrintProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                machine => AssertNoFrameWaitPrint(machine, [(0, 3, "ABCDEFGHIJKLMNOPQRST")])),
            ["a print on every frame past the 128th kept cell shows whole"] = (_ => LatePrintProgram, () => TestRepository.Path("samples/text-print/assets/fonts"), AssertLatePrint),
            ["a function of the program that passes its text to a print prints it where that print stands, beside its other prints"] = (
                _ => SinkFunctionPrintProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                machine => AssertPrintedScreen(machine, [(2, 3, "TITLE"), (2, 4, "UNDER"), (2, 6, "SHOWN"), (2, 7, "UNDER"), (2, 9, "COINS")])),
            ["a print at a row or a column that is not a constant shows where it says, and nothing past the screen's edge"] = (
                _ => VariablePositionPrintProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                machine => AssertPrintedScreen(machine, [(3, 2, "R W"), (3, 17, "END"), (-2, 5, "ABCD"), (30, 5, "WXYZ"), (18, 6, "WXYZ"), (-1, 7, "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEF"), (-1, 10, "ABC"), (0, 11, "VWXYZ!?ABC")])),
            ["a runtime column folded after planning still prints in setup"] = (
                _ => FoldedPositionProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                machine => AssertPrintedScreen(machine, [(0, 3, "L")])),
            [WholeScreenPrintCase] = (
                _ => WholeScreenPrintProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                machine => AssertPrintedScreen(machine, [(17, 16, "ABCDEF"), (-1, 0, "XYZ"), (16, 12, "AB")])),
            [ScenePrintCase] = (_ => ScenePrintProgram, () => NumberedWorldWithFont.Value, AssertScenePrint),
            [ScenesPrintCase] = (
                _ => ActiveSceneNumberProgram
                    .Replace("void Main()", "FontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGHIJKLMNOPQRSTUVWXYZ!?\");\n\nvoid Main()", StringComparison.Ordinal)
                    .Replace("Video.Init();", "Video.Init();\n    Text.Print(Ui, 4, 7, \"HELLO WORLD!\");", StringComparison.Ordinal),
                () => TwoNumberedWorldsWithFont.Value,
                machine => AssertTilesetTiles(
                    machine,
                    [(0, 0, 2), (1, 0, 5), .. Enumerable.Range(0, 8).Select(tile => (4 + tile, 2, tile))],
                    ReversedNumberedTiles.Value)),
            ["a run-time print shows over each scene it is made in, after each activation"] = (
                _ => ScenesRunTimePrintProgram,
                () => TwoNumberedWorldsWithFont.Value,
                AssertScenesRunTimePrint),
            ["a print left when an activation begins does not show on the new scene, and one made while it is pending shows once it completes"] = (
                _ => PendingActivationPrintProgram,
                () => TwoNumberedWorldsWithFont.Value,
                AssertPendingActivationPrint),
            ["a printed number shows each format's characters in its widest form's cells"] = (
                _ => NumberFormatsProgram,
                () => NumberFont.Value,
                AssertNumberFormats),
            ["a sink of the program's own prints every part its members write, a number's digits in its cells"] = (
                _ => OwnSinkProgram,
                () => NumberFont.Value,
                machine => AssertNoFrameWaitPrint(machine, [(0, 2, "LABV"), (0, 3, "LAV042BV")], (NumberFontImage, NumberCharacters))),
            ["a printed number shows in a program that never waits for a frame"] = (
                _ => NoFrameWaitNumberProgram,
                () => NumberFont.Value,
                machine => AssertNoFrameWaitPrint(machine, [(0, 3, "001234L")], (NumberFontImage, NumberCharacters))),
            ["a number printed on every frame never stalls the game, and shows its last value"] = (
                _ => EveryFrameNumberProgram,
                () => NumberFont.Value,
                AssertEveryFrameNumber),
            ["samples/hud shows its face and its changing count in the HUD's row at the bottom of the screen"] = (
                _ => System.IO.File.ReadAllText(TestRepository.Path("samples/hud/hud.rcs")),
                () => TestRepository.Path("samples/hud"),
                AssertHudSample),
            [ScrollingHudCase] = (
                _ => WithTune(System.IO.File.ReadAllText(TestRepository.Path("samples/scrolling-hud/scrolling-hud.rcs"))),
                () => TestRepository.Path("samples/scrolling-hud"),
                machine => AssertMusicEveryFrame(AssertScrollingHud(machine, (4, 4)))),
            [RepeatingScrollingHudCase] = (
                _ => RepeatingScrollingHudProgram,
                () => CorridorWithHudFont.Value,
                machine => AssertScrollingHud(machine, (0, 4))),
            [HudOverSetCase] = (
                _ => HudOverSetProgram,
                () => TestRepository.Path("samples/text-print/assets/fonts"),
                AssertHudOverSet),
            [ScrollingHudOverSetCase] = (
                _ => ScrollingHudOverSetProgram,
                () => TestRepository.Path("samples/scrolling-hud"),
                AssertScrollingHudOverSet),
            ["the HUD's rows show whole again over each scene an activation brings, with what was last printed"] = (
                _ => HudScenesProgram,
                () => TwoTallWorldsWithFont.Value,
                AssertHudScenes),
            [ScrollingHudScenesCase] = (
                _ => ScrollingHudScenesProgram,
                () => TwoTallWorldsColoredBelowWithFont.Value,
                AssertHudScenes),
            ["the HUD's row shows whole over the scene the program starts with"] = (
                _ => HudBootSceneProgram,
                () => TwoTallWorldsWithFont.Value,
                AssertHudBootScene),
            ["a dynamic byte array prints ASCII glyphs, clamps out-of-range bytes to blank, overwrites stale glyphs, and drains 54 cells within its VBlank budget"] = (
                _ => DynamicTextBufferProgram,
                () => NumberFont.Value,
                AssertDynamicTextBuffer),
            ["a dynamic byte array prints inside Scene.Cover and multi-row Hud.Print"] = (
                _ => DynamicTextCoverAndHudProgram,
                () => TwoTallWorldsWithFont.Value,
                AssertDynamicTextCoverAndHud),
        };

    /// <summary>
    /// The case of prints whose column and row are both not constants, which keep every cell of the screen (#3264): more
    /// than the 256 the NES keeps.
    /// </summary>
    public const string WholeScreenPrintCase = "a print at a column and a row that are not constants shows where they say";

    /// <summary>
    /// The case of a setup print over a scene whose tiles the glyphs' come before (#3234): the glyphs show, and so do the
    /// scene's own tiles, numbered after them.
    /// </summary>
    public const string ScenePrintCase = "a setup print over a scene shows the font's glyphs beside the scene's own tiles";

    /// <summary>
    /// The case of a setup print in a program of two scenes (#3234): each scene's tiles, numbered after the glyphs', show
    /// once it is active, and a tile number its tileset's tile.
    /// </summary>
    public const string ScenesPrintCase = "a tile number shows the active scene's tileset tile in a program that prints";

    /// <summary>The cases the NES keeps the cells of.</summary>
    public static TheoryData<string> NesNames => NamesWhere(name => name is not WholeScreenPrintCase and not HudOverSetCase);

    /// <summary>
    /// The case of samples/scrolling-hud (#1225) with a tune (<see cref="WithTune"/>, #3438): the HUD stays still while
    /// the camera scrolls the scene on both axes, which the Game Boy shows through its window and the NES through a split
    /// of the screen (#1226), and every frame serves the music once; the Master System and the Game Gear draw it with
    /// sprites over the map (#3241), which MasterSystemSpriteHudTests checks.
    /// </summary>
    public const string ScrollingHudCase = "samples/scrolling-hud shows its HUD still while the camera scrolls 4 pixels a frame on both axes, a game step and a music update on every frame";

    /// <summary>
    /// The case of samples/scrolling-hud's program over a scene that repeats vertically, as games/ship's (#3361): the HUD
    /// stays still while the camera scrolls 4 pixels a frame down past the scene's repeat and back, which the NES shows
    /// through a split of the screen from the name tables the camera never shows.
    /// </summary>
    public const string RepeatingScrollingHudCase = "a HUD over a scene that repeats vertically shows still while the camera scrolls 4 pixels a frame down and back, a game step on every frame";

    /// <summary>
    /// The case of a Tilemap.Set in the HUD's rows (#1225): on the Game Boy, whose HUD is the window, it writes the
    /// background behind the window and leaves a print the HUD has pending there; where the HUD is the background's last
    /// rows the later write shows, as for any other cell.
    /// </summary>
    public const string HudOverSetCase = "a run-time tilemap write in the HUD's rows goes behind the window and leaves the HUD's print";

    /// <summary>
    /// The case of a Tilemap.Set under the HUD while the camera scrolls the map (#1226): the HUD, the Game Boy's window or
    /// the NES's split, shows rows the write does not reach, so the print the HUD has pending there shows.
    /// </summary>
    public const string ScrollingHudOverSetCase = "a run-time tilemap write under a HUD the camera does not scroll leaves the HUD's print";

    /// <summary>
    /// The case of a HUD of two rows over two scenes under a camera that scrolls the map (#1226): the HUD shows whole over
    /// each scene, the NES's, whose camera never moves horizontally over scenes 32 columns wide, from the right name
    /// tables, which neither scene's image writes (#3361).
    /// </summary>
    public const string ScrollingHudScenesCase = "the HUD's rows show whole over each scene an activation brings under a camera that scrolls the map";

    /// <summary>
    /// The cases the Master System and the Game Gear show: not those of a HUD under a camera that scrolls the map, which
    /// they draw with sprites over the map (#3241, MasterSystemSpriteHudTests), nor the window's.
    /// </summary>
    public static IEnumerable<string> MasterSystemNames =>
        All.Where(name => name is not ScrollingHudCase and not RepeatingScrollingHudCase and not HudOverSetCase and not ScrollingHudOverSetCase and not ScrollingHudScenesCase);

    /// <summary>The case of samples/text-runtime, 64 cells printed at run time in one frame (#3233).</summary>
    public const string RunTimeTextSampleCase = "samples/text-runtime shows 64 cells printed in one frame within their frames while the game steps on every frame";

    /// <summary>
    /// The case of a print made on every frame, of two prints to the same cells in one frame, of run-time writes of
    /// cells a print left pending, of a font chosen at run time, and of a setup print of a cell a run-time write sets
    /// before it (#3233).
    /// </summary>
    public const string RepeatedPrintCase = "a print on every frame never stalls the game, and a cell shows the last of the writes and prints to it";

    /// <summary>The case of a print at run time in a program that never waits for a frame (#3233).</summary>
    public const string NoFrameWaitPrintCase = "a print at run time shows in a program that never waits for a frame";

    /// <summary>The case whose sprite tile and glyphs the setup draws as background side by side.</summary>
    public const string PrintBesideSpriteCase = "a print beside a sprite shows the font's glyphs after the sprite's tiles";

    /// <summary>The case whose sprite the setup does not draw as background, though the glyphs follow its tiles.</summary>
    public const string PrintBesideDrawnSpriteCase = "a print beside a sprite only drawn as a sprite shows the font's glyphs";

    /// <summary>
    /// The source of the case <paramref name="name"/> on a target whose vertical blank writes
    /// <paramref name="queueCapacity"/> cells, its <c>TilemapQueueCapacity</c>.
    /// </summary>
    public static string Source(string name, int queueCapacity) => Cases[name].Source(queueCapacity);

    /// <summary>The directory of the case <paramref name="name"/>'s assets, or null when it has none.</summary>
    public static string? Directory(string name) => Cases[name].Directory();

    /// <summary>Plays the case <paramref name="name"/> on a machine running its <see cref="Source"/>.</summary>
    public static void Assert(string name, TileChangeMachine machine) => Cases[name].Assert(machine);

    /// <summary>
    /// A frame loop's program with a tune: the runner's, whose variants the Game Boy and the NES play and the Master
    /// System resolves, played from <c>Video.Init</c> on and served once a loop, right after <c>Camera.Apply</c>, as a
    /// game serves its music beside a camera that scrolls.
    /// </summary>
    public static string WithTune(string source)
    {
        var tune = TestRepository.Path("samples/shared/platformer-assets/music/runner.vgz");
        return source
            .Replace("FontAsset Ui", $"MusicAsset Tune = Music.Asset(\"{tune}\");\nFontAsset Ui", StringComparison.Ordinal)
            .Replace("Video.Init();", "Video.Init();\n    Audio.Init();\n    Music.Play(Tune);", StringComparison.Ordinal)
            .Replace("Camera.Apply();", "Camera.Apply();\n        Audio.Update();", StringComparison.Ordinal);
    }

    // A line printed on every frame, of 20 cells, more than any target writes a frame, so a frame boundary that runs out of
    // room goes on from the cell it stopped at (#3263); at frame 50, after one run-time Tilemap.Set fewer than the queue
    // holds, which with the next fill the queue, two prints to the same cells, the second last, whose S a Tilemap.Set of tile 0 then blanks in the same
    // frame and whose T a Tilemap.Set of the solid tile replaces at frame 51, while the full queue still keeps the print's cells pending, beside a
    // set of a cell 8 rows below the !, whose place has the same low byte; a print with the first font at frame 60,
    // whose A a print of a space blanks at frame 90, and one at frame 80 with a font of the same image whose characters
    // run backwards, held in a local the loop switches to it at frame 70, beside a print further along its row; 64
    // cells printed at frame 100, whose R in row 16 a Tilemap.Set of tile 0 then blanks, and which stay pending while
    // the loop sets three quarters of the queue a frame for 60 frames, each set looking for a pending cell of its
    // place; in setup, a print of a cell a run-time Tilemap.Set
    // writes before it, its third, in the second of its text's two parts (#3235), then a constant set of its fourth, which
    // shows over the print the queue writes (#2410), a print in an if a constant decides,
    // which the source wrote, and a print of a cell a print in an if writes before it. The sets never find the queue
    // full, which would make the game wait.
    private static string RepeatedPrintProgram(int queueCapacity) => $$"""
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        FontAsset Back = Font.Asset("font.png", "?!ZYXWVUTSRQPONMLKJIHGFEDCBA");
        const string Tail = "ER";

        void Main()
        {
            Video.Init();
            u8 tile = 1;
            Tilemap.Set(4, 9, tile);
            Text.Print(Ui, 2, 9, $"OV{Tail}");
            Tilemap.Set(5, 9, 1);
            if (true)
            {
                Text.Print(Ui, 2, 11, "TRUE");
            }

            if (tile == 1)
            {
                Text.Print(Ui, 2, 13, "IF");
            }

            Text.Print(Ui, 2, 13, "OK");

            u16 frames = 0;
            FontAsset font = Ui;
            while (true)
            {
                Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
                if (frames == 50)
                {
                    for (u8 column = 0; column < {{queueCapacity - 1}}; column += 1)
                    {
                        Tilemap.Set(column, 12, tile);
                    }

                    Text.Print(Ui, 2, 6, "FIRST");
                    Text.Print(Ui, 2, 6, "LAST!");
                    Tilemap.Set(4, 6, 0);
                }

                if (frames == 51)
                {
                    Tilemap.Set(5, 6, tile);
                    Tilemap.Set(6, 14, tile);
                }

                if (frames == 60)
                {
                    Text.Print(font, 2, 1, "AB");
                }

                if (frames == 70)
                {
                    font = Back;
                }

                if (frames == 80)
                {
                    Text.Print(font, 2, 7, "AB");
                    Text.Print(Ui, 10, 7, "Z");
                }

                if (frames == 90)
                {
                    Text.Print(Ui, 2, 1, " ");
                }

                if (frames == 100)
                {
                    Text.Print(Ui, 2, 15, "ABCDEFGHIJKLMNOP");
                    Text.Print(Ui, 2, 16, "QRSTUVWXYZ!?ABCD");
                    Text.Print(Ui, 2, 17, "EFGHIJKLMNOPQRST");
                    Text.Print(Ui, 2, 0, "UVWXYZ!?GAMEOVER");
                    Tilemap.Set(3, 16, 0);
                }

                if (frames >= 100 && frames < 160)
                {
                    for (u8 column = 0; column < {{queueCapacity * 3 / 4}}; column += 1)
                    {
                        Tilemap.Set(column, 12, tile);
                    }
                }

                frames += 1;
                Video.WaitVBlank();
            }
        }
        """;

    // A sink of the program's own that wraps the SDK's, as HudLine does (#3404): its start writes an L first and its text
    // a V after each run, so a member writes two parts; one print in setup, one with a number in an if.
    private const string OwnSinkProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF-LV ");

        [text_sink] struct Tagged
        {
            TextLine line;

            void Begin(i16 font, i16 x, i16 y) { line.Begin(font, x, y); line.Text("L"); }

            void Text(string text) { line.Text(text); line.Text("V"); }

            void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { line.Unsigned(value, alignment, digits, radix, width); }
        }

        void Tag(i16 font, i16 x, i16 y, [text_sink_args("font", "x", "y")] Tagged text)
        {
            Text.Print(font, x, y, text.line);
        }

        void Main()
        {
            Video.Init();
            u8 score = 42;
            u8 shown = 0;
            Tag(Ui, 0, 2, "AB");
            if (shown == 0)
            {
                Tag(Ui, 0, 3, $"A{score:D3}B");
            }

            shown = 1;
            while (true) { }
        }
        """;

    // A print in an if of a number's padding zeros and digits and a letter, in a program with no frame wait (#3235).
    private const string NoFrameWaitNumberProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF-LV ");

        void Main()
        {
            Video.Init();
            u16 score = 1234;
            u8 shown = 0;
            if (shown == 0)
            {
                Text.Print(Ui, 0, 3, $"{score:D6}L");
            }

            shown = 1;
            while (true) { }
        }
        """;

    // A print in an if of 20 cells, more than the queue holds, in a program with no frame wait, whose queue writes each
    // cell in a vertical blank of its own.
    private const string NoFrameWaitPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            u8 shown = 0;
            if (shown == 0)
            {
                Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
            }

            shown = 1;
            while (true) { }
        }
        """;

    // Seven rows of 20 cells printed once, and on every frame a line of 20 cells after them, from the 141st kept cell: a
    // frame boundary that runs out of room in that line, more than 256 bytes into the kept cells, goes on from there
    // (#3269).
    private const string LatePrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            u8 shown = 0;
            while (true)
            {
                if (shown == 0)
                {
                    Text.Print(Ui, 0, 0, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, 1, "BCDEFGHIJKLMNOPQRSTU");
                    Text.Print(Ui, 0, 2, "CDEFGHIJKLMNOPQRSTUV");
                    Text.Print(Ui, 0, 3, "DEFGHIJKLMNOPQRSTUVW");
                    Text.Print(Ui, 0, 4, "EFGHIJKLMNOPQRSTUVWX");
                    Text.Print(Ui, 0, 5, "FGHIJKLMNOPQRSTUVWXY");
                    Text.Print(Ui, 0, 6, "GHIJKLMNOPQRSTUVWXYZ");
                    shown = 1;
                }

                Text.Print(Ui, 0, 7, "HIJKLMNOPQRSTUVWXYZ!");
                Video.WaitVBlank();
            }
        }
        """;

    // Numbers of each type and format once (#3235): a u8 after text, an i8's least value, a zero, padding zeros, a
    // positive width, a negative one, a negative i16, with padding zeros and a width, the hex of a negative i16 and of a
    // u8, a u16's greatest value beside an i16's least, hex digits padded, numbers between texts at a column that is not
    // a constant, a u16 from column 30, whose last three cells pass the right edge of the screens 32 columns wide, and,
    // at columns -1, -3 and -7 that are not constants, an i8 after a V that does not show, one whose first three cells
    // do not, and one none of whose cells do; in setup, a u8 between texts; 30 frames later the u8 after text, now 9,
    // printed again; and 10 frames later, the last print, alone in its frame, a u16 of padding zeros printed again, now
    // 8. Ui has a space, which the cells a number does not fill show; Plain, of the same image, has none, so its u8
    // after text leaves those cells blank. A print whose column and second number are calls with effects evaluates
    // each once, in order, its first number read before the second call; each call prints a V of its own, before the
    // print it is evaluated for (#3404).
    private const string NumberFormatsProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF-LV ");
        FontAsset Plain = Font.Asset("font.png", "0123456789ABCDEF-LV*");

        static class Calls { static u8 made; }
        u8 Next() { Calls.made += 1; Text.Print(Ui, 0, 16, "V"); return Calls.made; }

        void Main()
        {
            Video.Init();
            u8 level = 10;
            i8 small = -128;
            u16 none = 0;
            u16 score = 7;
            u16 big = 65535;
            i16 depth = -1234;
            i16 low = -32768;
            i16 column = 3;
            u8 shown = 0;
            Text.Print(Ui, 1, 16, $"L{level}V");
            while (true)
            {
                if (shown == 0)
                {
                    Text.Print(Plain, 1, 0, $"LV {level}");
                    Text.Print(Ui, 1, 1, $"{small}L");
                    Text.Print(Ui, 1, 2, $"{none}L");
                    Text.Print(Ui, 1, 3, $"{score:D6}");
                    Text.Print(Ui, 1, 4, $"{score,5}L");
                    Text.Print(Ui, 1, 5, $"{score,-5}L");
                    Text.Print(Ui, 1, 6, $"{depth}L");
                    Text.Print(Ui, 1, 7, $"{depth:D6}");
                    Text.Print(Ui, 1, 8, $"{depth,8}");
                    Text.Print(Ui, 1, 9, $"{depth:X4}{level:X}L");
                    Text.Print(Ui, 1, 10, $"{big}{low}");
                    Text.Print(Ui, 1, 11, $"{big:X}{level:X1}{score:X3}L");
                    Text.Print(Ui, column, 12, $"V{level,-4}V{small,5}");
                    Text.Print(Ui, column + 27, 13, $"{big}");
                    Text.Print(Ui, column - 4, 14, $"V{small}L");
                    Text.Print(Ui, column - 6, 15, $"{small}L");
                    Text.Print(Ui, column - 10, 17, $"{small}");
                    Text.Print(Ui, Next() + 2, 13, $"{Calls.made}V{Next()}");
                }

                if (shown == 30)
                {
                    level = 9;
                    Text.Print(Plain, 1, 0, $"LV {level}");
                }

                if (shown == 40)
                {
                    score = 8;
                    Text.Print(Ui, 1, 3, $"{score:D6}");
                }

                if (shown < 41)
                {
                    shown += 1;
                }

                Video.WaitVBlank();
            }
        }
        """;

    // What NumberFormatsProgram shows, each number in the cells of its widest form, the font's space where its value
    // does not fill them: no digit of 10 is left after 9, and nothing wraps from past the right edge, where a '.', which
    // the font lacks, is the blank background.
    private static readonly (int Column, int Row, string Text)[] NumberFormatLines =
    [
        (1, 0, "LV.9.."), (1, 1, "-128L"), (1, 2, "0    L"), (1, 3, "000008"), (1, 4, "    7L"), (1, 5, "7    L"),
        (1, 6, "-1234 L"), (1, 7, "-001234"), (1, 8, "   -1234"), (1, 9, "FB2EA L"), (1, 10, "65535-32768"),
        (1, 11, "FFFFA 007 L"), (3, 12, "V10  V -128"), (0, 13, "..."), (3, 13, "1  V2  "), (0, 14, "-128L"), (0, 15, "8L."), (0, 16, "VL10 V"), (0, 17, "."),
    ];

    // A u16 and an i16 printed on every frame, each a step further until the 600th, which leaves them at 600 and -31800.
    private const string EveryFrameNumberProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF-LV ");

        void Main()
        {
            Video.Init();
            u16 steps = 0;
            u16 count = 0;
            i16 depth = 0;
            while (true)
            {
                Text.Print(Ui, 2, 4, $"L{count}");
                Text.Print(Ui, 2, 5, $"V{depth}");
                if (count < 600)
                {
                    count += 1;
                    depth -= 53;
                }

                steps += 1;
                Video.WaitVBlank();
            }
        }
        """;

    // Functions of the program that take text through the SDK's sink and pass it to Text.Print (#3404), each after a
    // line of its own under the text: one in setup position, one only above row 9, in an if, at run time; and one that
    // adds an S to the text before it prints it.
    private const string SinkFunctionPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Title(i16 font, i16 x, i16 y, [text_sink_args("font", "x", "y")] TextLine text)
        {
            Text.Print(font, x, y + 1, "UNDER");
            Text.Print(font, x, y, text);
        }

        void Label(i16 font, i16 x, i16 y, [text_sink_args("font", "x", "y")] TextLine text)
        {
            if (y < 9)
            {
                Text.Print(font, x, y + 1, "UNDER");
                Text.Print(font, x, y, text);
            }
        }

        void Plural(i16 font, i16 x, i16 y, [text_sink_args("font", "x", "y")] TextLine text)
        {
            text.Text("S");
            Text.Print(font, x, y, text);
        }

        void Main()
        {
            Video.Init();
            Title(Ui, 2, 3, "TITLE");
            Plural(Ui, 2, 9, "COIN");
            Label(Ui, 2, 6, "SHOWN");
            Label(Ui, 2, 12, "HIDDEN");
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    private const string FoldedPositionProgram = """
        import RetroSharp.Portable2D;
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        void Main()
        {
            Video.Init();
            u8 column = 2;
            Text.Print(Ui, column & 0, 3, "L");
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Prints at a row that is not a constant, at a constant column, and at a column that is not a constant, on a
    // constant row (#3264): row 2; row 258, whose byte is 2, after it; row -1; row 17, the last of the narrowest screen;
    // row 40, past every screen; column -2, whose last two characters show; column 30, whose last two pass the right
    // edge of the screens 32 columns wide; column -1 of a text longer than any row, which shows a row of it; column 268,
    // whose byte is 12, after it; column 18, whose first two show on the narrowest screen, after the prints of the row
    // below its own, which a cell past its row's edge would reach; column -6, before the screen by more than its text;
    // column -256; columns 257 and 509, whose high byte is 1; column 40, past every screen; column -245 of a text of 255
    // characters, the most such a print takes, whose last 10 show; beside them, a print at a constant position past the
    // left edge; and 30 frames later, once all show, a space at row 2 over its O, which blanks the cell.
    private const string VariablePositionPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            i16 row = 2;
            i16 column = -2;
            u8 shown = 0;
            while (true)
            {
                if (shown == 0)
                {
                    Text.Print(Ui, 3, row, "ROW");
                    Text.Print(Ui, 3, row + 256, "ZZZ");
                    Text.Print(Ui, 3, row - 3, "ZZZ");
                    Text.Print(Ui, 3, row + 15, "END");
                    Text.Print(Ui, 3, row + 38, "ZZZ");
                    Text.Print(Ui, column, 5, "ABCD");
                    Text.Print(Ui, column + 32, 5, "WXYZ");
                    Text.Print(Ui, column + 1, 7, "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEF");
                    Text.Print(Ui, column + 270, 7, "Q");
                    Text.Print(Ui, column + 20, 6, "WXYZ");
                    Text.Print(Ui, column - 4, 9, "ZZZZ");
                    Text.Print(Ui, column - 254, 9, "ZZ");
                    Text.Print(Ui, column + 259, 9, "ZZZZ");
                    Text.Print(Ui, column + 511, 9, "ZZZZ");
                    Text.Print(Ui, column + 42, 9, "ZZ");
                    Text.Print(Ui, -1, 10, "ABC");
                    Text.Print(Ui, column - 243, 11, "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABC");
                }

                if (shown == 30)
                {
                    Text.Print(Ui, 4, row, " ");
                }

                if (shown < 31)
                {
                    shown += 1;
                }

                Video.WaitVBlank();
            }
        }
        """;

    // Prints whose column and row are both not constants: from column 17 of row 16, whose first three characters show
    // on the narrowest screen; from column -1 of row 0; from column 256 of row 17, whose bytes are 0 and 17; and, last,
    // from column 16 of row 12, whose first cell on the narrowest screen is the 257th kept, at the first one's low byte.
    private const string WholeScreenPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            i16 column = 17;
            u8 row = 16;
            u8 shown = 0;
            while (true)
            {
                if (shown == 0)
                {
                    Text.Print(Ui, column, row, "ABCDEF");
                    Text.Print(Ui, column - 18, row - 16, "XYZ");
                    Text.Print(Ui, column + 239, row + 1, "Q");
                    Text.Print(Ui, column - 1, row - 4, "AB");
                    shown = 1;
                }

                Video.WaitVBlank();
            }
        }
        """;

    // samples/text-print's lines in a program whose sprite takes tile 6 before the glyphs, which its setup draws as
    // background too; the sprite itself stays clear of them.
    private const string PrintBesideSpriteProgram = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("hero.png");
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        FontAsset Alt = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            Tilemap.Set(1, 1, 6);
            Text.Print(Ui, 0, 0, "AB");
            Text.Print(Ui, -1, 4, "AB");
            Text.Print(Ui, 31, 2, "HELLO");
            Text.Print(Ui, 4, 7, "HELLO WORLD!");
            Text.Print(Ui, 3, 9, "TEXT ON SCREEN");
            Text.Print(Alt, 0, 14, "ZOO?");
            while (true)
            {
                Video.WaitVBlank();
                Sprite.Draw(Hero, 120, 100, 0);
            }
        }
        """;

    // samples/text-print's lines in a program whose sprite takes the tiles before the glyphs, though no cell draws it.
    private const string PrintBesideDrawnSpriteProgram = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("hero.png");
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            Text.Print(Ui, 4, 7, "HELLO WORLD!");
            Text.Print(Ui, 3, 9, "TEXT ON SCREEN");
            while (true)
            {
                Video.WaitVBlank();
                Sprite.Draw(Hero, 120, 100, 0);
            }
        }
        """;

    // One cell a frame along row 5; shown counts the cells set before the last frame wait.
    private const string EachFrameProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 x = 0;
            u8 shown = 0;
            while (true)
            {
                Video.WaitVBlank();
                shown = x;
                if (x < 20)
                {
                    Tilemap.Set(x, 5, 1);
                    x += 1;
                }
            }
        }
        """;

    // Run-time cells at the top of Start, and in a helper that Start and Update both call (#2369).
    private const string RuntimeCellInGameProgram = """
        import RetroSharp.Portable2D;

        struct G : IGame
        {
            u8 t;
            u8 frames;
            u8 done;

            void Paint()
            {
                u8 a = t;
                Tilemap.Set((i16)a, 2, 1);
            }

            void Start()
            {
                t = 3;
                u8 b = t;
                Tilemap.Set((i16)b + 2, 4, 1);
                Paint();
            }

            void Update()
            {
                frames += 1;
                if (frames == 5)
                {
                    t = 7;
                    Paint();
                    done = 1;
                }
            }

            void Draw() { }
        }

        void Main() { G g; Game.Run(ref g); }
        """;

    // Cell 3,3 is set to the solid tile and then to the filled one before a frame wait, which shows the filled one;
    // then a run-time write that may set the cell, and the cell set to the solid tile again, which shows from the next
    // frame. The earlier writes, which no run-time write comes before, are drawn with the setup (#2410).
    private const string CellSetTwiceProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 waited = 0;
            u8 done = 0;
            Tilemap.Set(3, 3, 1);
            Tilemap.Set(3, 3, 2);
            Video.WaitVBlank();
            waited = 1;
            for (u8 i = 0; i < 6; i += 1)
            {
                Video.WaitVBlank();
            }

            u8 a = 5;
            Tilemap.Set((i16)a, 3, 0);
            Tilemap.Set(3, 3, 1);
            done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // A setup fill after a run-time write that may set its cells (row 3), and after one in an if (row 5); the later write wins,
    // as does a constant cell set after a fill's late cell (#2350). A helper fills row 7 before and after a run-time write
    // there: every target finds each copy of the helper's fill as the setup walk does, and the second wins (#2410).
    private const string FillAfterRuntimeWriteProgram = """
        import RetroSharp.Portable2D;

        struct G : IGame
        {
            u8 t;
            u8 done;

            void Row7() { Tilemap.Fill(4, 7, 4, 1, 2); }

            void Start()
            {
                t = 5;
                u8 a = t;
                Row7();
                Tilemap.Set((i16)a, 7, 1);
                Row7();
                Tilemap.Set((i16)a, 3, 1);
                Tilemap.Fill(tile: 2, width: 4, height: 1, x: 4, y: 3);
                Tilemap.Set(6, 3, 1);
                if (true) { Tilemap.Set(5, 5, 1); }
                Tilemap.Fill(4, 5, 4, 1, 2);
                done = 1;
            }

            void Update() { }

            void Draw() { }
        }

        void Main() { G g; Game.Run(ref g); }
        """;

    // A helper that blanks a cell at run time and then sets a constant tile on it, called from Start and from Update, and
    // a loop of Start followed by a constant cell of the loop's (#2369): the later write wins in source order.
    private const string CellAfterRuntimeWriteProgram = """
        import RetroSharp.Portable2D;

        struct G : IGame
        {
            u8 t;
            u8 frames;
            u8 done;

            void Paint(i16 row)
            {
                u8 b = t;
                Tilemap.Set((i16)b, row, 0);
                Tilemap.Set(6, row, 1);
            }

            void Start()
            {
                t = 6;
                Paint(3);
                for (u8 i = 12; i < 15; i += 1)
                {
                    Tilemap.Set(i, 8, 0);
                }

                Tilemap.Set(13, 8, 1);
            }

            void Update()
            {
                frames += 1;
                if (frames == 3)
                {
                    Paint(5);
                    done = 1;
                }
            }

            void Draw() { }
        }

        void Main() { G g; Game.Run(ref g); }
        """;

    // Constant arguments in an if and a loop of Main's top level, inside an if at frame 10, inside a loop in an if at
    // frame 12, and in a helper with work of its own called twice at frame 13; done at frame 14.
    private const string ConstantCellInBranchProgram = """
        import RetroSharp.Portable2D;

        void Mark(u8 x)
        {
            u8 y = x + 1;
            y += x;
            Tilemap.Set(12, 2, 1);
        }

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 done = 0;
            u8 level = 1;
            if (level == 1)
            {
                Tilemap.Set(2, 1, 1);
            }

            for (u8 j = 0; j < 2; j += 1)
            {
                Tilemap.Set(6, 1, 1);
            }

            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 10)
                {
                    Tilemap.Set(4, 3, 1);
                }

                if (ticks == 12)
                {
                    for (u8 i = 0; i < 2; i += 1)
                    {
                        Tilemap.Set(8, 5, 1);
                    }
                }

                if (ticks == 13)
                {
                    Mark(1);
                    Mark(2);
                }

                if (ticks == 14)
                {
                    done = 1;
                }
            }
        }
        """;

    // A 20x8 block in one pass, more than any target's queue holds, then a frame wait.
    private const string FullQueueProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 done = 0;
            for (u8 y = 2; y < 10; y += 1)
            {
                for (u8 x = 4; x < 24; x += 1)
                {
                    Tilemap.Set(x, y, 1);
                }
            }

            Video.WaitVBlank();
            done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // A library's declarations of the target's hardware work (#3346), under names of its own.
    private const string LibraryCellEntries = """
        [intrinsic("vblank_cell_write")]
        extern void lib_cell_write(u8 column, u8 row, u8 tile);

        [intrinsic("vblank_cell_room")]
        extern u8 lib_cell_room();
        """;

    // Three writes before a frame wait: one plain, one at column 35, which wraps to 3, and one at row 40, past every
    // target's map; the room read before them, after them in a byte and a word, and after the wait. Then a write of
    // cell 8,2 and a constant Tilemap.Set of the same cell in setup position, which comes after it, so it shows.
    private static string LibraryCellsProgram(int queueCapacity) => $$"""
        import RetroSharp.Portable2D;

        {{LibraryCellEntries}}

        void Main()
        {
            Video.Init();
            u8 capacity = {{queueCapacity}};
            u8 before = lib_cell_room();
            lib_cell_write(3, 4, 1);
            lib_cell_write(35, 6, 1);
            lib_cell_write(5, 40, 1);
            u8 queued = lib_cell_room();
            i16 wide = lib_cell_room();
            lib_cell_write(8, 2, 1);
            Tilemap.Set(8, 2, 0);
            u8 after = 0;
            u8 done = 0;
            Video.WaitVBlank();
            after = lib_cell_room();
            done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // Over the numbered world's scene, whose tileset numbers its own tiles: the library writes the machine's tile 1 at
    // 4,4, and Tilemap.Set the tileset's tile 1 at 5,4, two writes the room reads queued.
    private static string LibraryCellInSceneProgram(int queueCapacity) =>
        LibraryCellInScenesProgram(queueCapacity, "", """Scene.Load("level.tmj");""", "queued = lib_cell_room();");

    // The same once a program that activates scenes has made the second of two numbered scenes active, in a program that
    // writes cells and never reads the room.
    private static string LibraryCellInActiveSceneProgram(int queueCapacity) => LibraryCellInScenesProgram(
        queueCapacity,
        """
        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");
        """,
        """
        Scene.BeginActivate(One);
        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
        Scene.BeginActivate(Two);
        while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
        """,
        "");

    private static string LibraryCellInScenesProgram(int queueCapacity, string scenes, string start, string readRoom) => $$"""
        import RetroSharp.Portable2D;

        {{LibraryCellEntries}}

        {{scenes}}

        void Main()
        {
            Video.Init();
            {{start}}
            u8 capacity = {{queueCapacity}};
            u8 ticks = 0;
            u8 queued = 0;
            u8 done = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    lib_cell_write(4, 4, 1);
                    Tilemap.Set(5, 4, 1);
                    {{readRoom}}
                }

                if (ticks == 31)
                {
                    done = 1;
                }
            }
        }
        """;

    // A library's flush of the queued cells (#3329): with the display held off from the activation's commit on, the two
    // cell writes of LibraryCellInScenesProgram, then the flush and the show, and no frame wait after them, so only the
    // flush writes the cells.
    private const string LibraryCellFlushProgram = $$"""
        import RetroSharp.Portable2D;

        [intrinsic("vblank_cell_write")]
        extern void lib_cell_write(u8 column, u8 row, u8 tile);

        [intrinsic("vblank_cell_flush")]
        extern void lib_cell_flush();

        [intrinsic("{{Portable2DPlugin.WorldHoldOperationId}}")]
        extern bool lib_hold();

        [intrinsic("{{Portable2DPlugin.WorldShowOperationId}}")]
        extern void lib_show();

        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 done = 0;
            lib_hold();
            Scene.BeginActivate(Two);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            lib_cell_write(4, 4, 1);
            Tilemap.Set(5, 4, 1);
            lib_cell_flush();
            lib_show();
            done = 1;
            while (true)
            {
            }
        }
        """;

    // Twenty cells along row 7 and no frame wait at all.
    private const string NeverWaitingProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 done = 0;
            for (u8 x = 0; x < 20; x += 1)
            {
                Tilemap.Set(x, 7, 1);
            }

            done = 1;
            while (true)
            {
            }
        }
        """;

    // One cell set and shown at frame 10, then two set right before the activation of world two, all below the
    // four rows the maps draw; the loop waits for the activation without a frame wait. Cell 6,8 is never set.
    private const string ActivationProgram = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 x = 0;
            u8 done = 0;
            Scene.BeginActivate(One);
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 10)
                {
                    Tilemap.Set(x + 10, 8, 3);
                }

                if (ticks == 30)
                {
                    Tilemap.Set(x + 4, 8, 3);
                    Tilemap.Set(x + 5, 9, 3);
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation())
                    {
                    }

                    done = 1;
                }

                Scene.AdvanceActivation();
            }
        }
        """;

    // At frame 30, Scene.SetTile draws the tile named "eight", which the map places nowhere, at cell 4,4 (#3332).
    private const string SetUnplacedTileProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            u8 ticks = 0;
            u8 done = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    bool set = Scene.SetTile(32, 32, "eight");
                    if (set) { done = 1; }
                }
            }
        }
        """;

    private const string FoldedSetupProgram = """
        import RetroSharp.Portable2D;
        inline [resource("tilemap_set")] void Paint(i16 column, i16 row, i16 number) { }
        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            u8 tile = 6;
            Tilemap.Set((tile & 0) + 36, 4, (tile & 0) + 3);
            u8 other = 3;
            Paint(5, 4, tile);
            Paint(6, 4, other);
            u8 done = 0;
            while (true) { Video.WaitVBlank(); done = 1; }
        }
        """;

    // The issue's case (#2368): at frame 30, tiles 0 to 7 along row 4, a number the loop computes.
    private const string RunTimeNumberProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            u8 ticks = 0;
            u8 done = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    for (u8 i = 0; i < 8; i += 1)
                    {
                        Tilemap.Set(4 + i, 4, i);
                    }
                }

                if (ticks == 31)
                {
                    done = 1;
                }
            }
        }
        """;

    // The setup's constant cells: tile 8, which the map does not draw, tile 1, which it does, and a fill of tile 7,
    // which it does not either.
    private const string SetupNumberProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            Tilemap.Set(4, 6, 8);
            Tilemap.Set(5, 6, 1);
            Tilemap.Fill(6, 6, 2, 1, 7);
            u8 done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // samples/text-print's lines over the numbered world.
    private const string ScenePrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            Text.Print(Ui, 4, 7, "HELLO WORLD!");
            Text.Print(Ui, 3, 9, "TEXT ON SCREEN");
            u8 done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // Scene one, then at frame 2 a print over its map's rows; at frame 20 scene two, then the same print. stage tells
    // which scene the print has had time to show over: 1 for one, 2 for two.
    private const string ScenesRunTimePrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 stage = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 2)
                {
                    Text.Print(Ui, 4, 2, "HELLO WORLD!");
                }

                if (ticks == 10)
                {
                    stage = 1;
                }

                if (ticks == 20)
                {
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    Text.Print(Ui, 4, 2, "HELLO WORLD!");
                }

                if (ticks == 30)
                {
                    stage = 2;
                }
            }
        }
        """;

    // Scene one, then a HUD of two rows, the second's SCORE printed once and AB beside it by a Text.Print of setup, whose
    // screen row is the HUD's second, one below the playfield, which Viewport.Height measures (#3237); at frame 20 scene
    // two, with no print after it. stage tells which scene the HUD shows over: 1 for one, 15 frames after it, which the
    // NES's HUD of two rows and row 29 below them, 96 cells at 8 a frame, needs from the boot (#3236, #3477); 2 for two,
    // as soon as it shows, since its activation leaves the HUD as it was (#4097).
    private const string HudScenesProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 stage = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Hud.Print(Ui, 1, 1, "SCORE");
            Text.Print(Ui, 7, Viewport.Height / 8 + 1, "AB");
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 15)
                {
                    stage = 1;
                }

                if (ticks == 20)
                {
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    stage = 2;
                }
            }
        }
        """;

    // One scene, the one the program starts with, which no activation redraws, and a HUD of one row with SCORE (#3236);
    // a print at run time above the HUD, at tick 30, keeps cells before the HUD's, which the scene shows until then.
    private const string HudBootSceneProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        SceneAsset One = Scene.Load("one.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            Hud.Print(Ui, 1, 0, "SCORE");
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    Text.Print(Ui, 1, 2, "AB");
                }
            }
        }
        """;

    // A HUD of one row; at frame 10 a print in it, then two run-time writes of the same cells, the playfield's height
    // being the HUD's first row (#3237), in the same step; at frame 12, once the print shows, a write of row 32, past the
    // 32 rows of a tilemap, which a write drops: on the Game Boy its place would be the window's map's first row, the HUD's.
    private const string HudOverSetProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 10)
                {
                    Hud.Print(Ui, 16, 0, "AB");
                    Tilemap.Set(16, Viewport.Height / 8, 1);
                    Tilemap.Set(17, Viewport.Height / 8, 1);
                }

                if (ticks == 12)
                {
                    Tilemap.Set(16, ticks + 20, 1);
                }
            }
        }
        """;

    // samples/scrolling-hud's map and font under a camera that scrolls a pixel a frame; at frame 10 the HUD prints LINES
    // from its column 1 and, in the same step, two run-time writes set the map's cells under its first two letters.
    private const string ScrollingHudOverSetProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("assets/fonts/font.png", "0123456789LINES");

        void Main()
        {
            Video.Init();
            Scene.Load("assets/maps/scrolling-hud.tmj");
            u8 ticks = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                Camera.SetPosition(ticks, 0);
                if (ticks == 10)
                {
                    Hud.Print(Ui, 1, 0, "LINES");
                    Tilemap.Set(1, Viewport.Height / 8, 1);
                    Tilemap.Set(2, Viewport.Height / 8, 1);
                }
            }
        }
        """;

    // samples/scrolling-hud's program over samples/world-strip's corridor, which repeats every 10 rows, its camera 4 pixels
    // a frame down to 240 and back, past several of the corridor's repeats.
    private const string RepeatingScrollingHudProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789LINES");
        IconAsset Face = Icon.Asset("face.png");

        void Main()
        {
            Video.Init();
            Scene.Strip("corridor.png", border: 16, fill: 8);
            u8 cameraY = 0;
            bool forward = true;
            u8 ticks = 0;
            u8 count = 0;
            u8 frames = 0;
            Hud.Print(Ui, 1, 0, $"{Face} {count:D3}");
            while (true)
            {
                Video.WaitVBlank();
                Camera.SetPosition(0, cameraY);
                Camera.Apply();
                ticks += 1;
                if (forward)
                {
                    cameraY += 4;
                    forward = cameraY < 240;
                }
                else
                {
                    cameraY -= 4;
                    forward = cameraY == 0;
                }

                frames += 1;
                if (frames == 30)
                {
                    frames = 0;
                    count += 1;
                    Hud.Print(Ui, 1, 0, $"{Face} {count:D3}");
                }
            }
        }
        """;

    // HudScenesProgram under a camera that moves 8 pixels down at tick 5 and back at tick 6, so it scrolls the map and
    // shows each scene from its top when the case looks.
    private const string ScrollingHudScenesProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 stage = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Hud.Print(Ui, 1, 1, "SCORE");
            Text.Print(Ui, 7, Viewport.Height / 8 + 1, "AB");
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                Camera.SetPosition(0, ticks == 5 ? 8 : 0);
                Camera.Apply();
                if (ticks == 10)
                {
                    stage = 1;
                }

                if (ticks == 20)
                {
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    stage = 2;
                }
            }
        }
        """;

    // Scene one; at frame 10 a print and a HUD print, then scene two begins in the same step, before any frame boundary,
    // then another print while the activation is pending, above the first so that the first's cells are the last the
    // program keeps outside the HUD, a frame boundary while it is still pending, and the loop waits for it with frame
    // waits.
    private const string PendingActivationPrintProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 done = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 10)
                {
                    Text.Print(Ui, 4, 2, "OLD");
                    Hud.Print(Ui, 1, 0, "HUD");
                    Scene.BeginActivate(Two);
                    Text.Print(Ui, 4, 1, "NEW");
                    Video.WaitVBlank();
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    done = 1;
                }
            }
        }
        """;

    // A cell set before Scene.Map, a map whose first two columns are solid tiles over rows 4 to 7, as wide as every
    // screen so that it shows from column 0 (#3604), then a cell and two more over it: those after show, the one before
    // is covered by the map (#2375).
    private const string SetupOverMapProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Tilemap.Set(1, 5, 2);
            Scene.Column(0, 1, 1, 1, 1);
            Scene.Column(1, 1, 1, 1, 1);
            Scene.Map(32, 4, 4);
            Tilemap.Set(0, 5, 2);
            Tilemap.Fill(2, 5, 2, 1, 3);
            u8 done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // Scene one, then scene two, each activated in turn; then tiles 0 to 7 along row 2, a number the loop computes.
    private const string ActiveSceneNumberProgram = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 done = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Scene.BeginActivate(Two);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 2)
                {
                    for (u8 i = 0; i < 8; i += 1)
                    {
                        Tilemap.Set(4 + i, 2, i);
                    }
                }

                if (ticks == 3)
                {
                    done = 1;
                }
            }
        }
        """;

    // Tiles 0 to 4 of a 16x16 tileset along row 2 of its grid at frame 30, a number the loop computes (#2373).
    private const string LargeRunTimeProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            u8 ticks = 0;
            u8 done = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    for (u8 i = 0; i < 5; i += 1)
                    {
                        Tilemap.Set(19 + i, 2, i);
                    }
                }

                if (ticks == 31)
                {
                    done = 1;
                }
            }
        }
        """;

    // Tile 4 whole at 3,2 of a 32x32 grid, then tile 2 at rows 255 and 64, past its 7 rows, which show nowhere (#2373).
    private const string LargestRunTimeProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            u8 ticks = 0;
            u8 done = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 30)
                {
                    u8 far = ticks + 225;
                    u8 wraps = ticks + 34;
                    Tilemap.Set(3, 2, 4);
                    Tilemap.Set(1, far, 2);
                    Tilemap.Set(1, wraps, 2);
                }

                if (ticks == 32)
                {
                    done = 1;
                }
            }
        }
        """;

    // The setup's constant cells of a 16x16 tileset: tile 5 and a fill of tile 2 over two cells, below the map's rows.
    private const string LargeSetupProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("level.tmj");
            Tilemap.Set(4, 3, 5);
            Tilemap.Fill(6, 3, 2, 1, 2);
            u8 done = 1;
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    // Scene one over 8x8 tiles, then scene two over 16x16 ones: cells set after the second activation are its grid's.
    private const string MixedScenesProgram = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one.tmj");
        SceneAsset Two = Scene.Load("two.tmj");

        void Main()
        {
            Video.Init();
            u8 ticks = 0;
            u8 done = 0;
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Scene.BeginActivate(Two);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (ticks == 2)
                {
                    u8 a = 3;
                    u8 b = 4;
                    Tilemap.Set(1, 1, a);
                    Tilemap.Set(5, 2, b);
                }

                if (ticks == 3)
                {
                    done = 1;
                }
            }
        }
        """;

    // Tiles of four grays, each a pattern of its own, in a strip; right to left when reversed; with colored, a
    // checkered tile after them, red and white.
    private static string NumberedTilesImage(bool reversed, int size = 8, int count = 10, bool colored = false)
    {
        var directory = TestTemp.Directory("collectibles");
        var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        byte[] grays = [255, 170, 85, 0];
        TestPng.Write(written, (count + (colored ? 1 : 0)) * size, size, (x, y) =>
        {
            if (x / size == count)
            {
                return (x + y) % 2 == 0 ? ((byte)255, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
            }

            var (tile, column) = (reversed ? count - 1 - (x / size) : x / size, x % size);
            var gray = grays[((column * column) + (3 * y) + (tile * (column + (2 * y) + 1)) + (tile * tile)) % 4];
            return (gray, gray, gray);
        });
        var path = Path.Combine(directory, $"numbered-tiles-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(written)))[..16]}.png");
        File.Move(written, path, overwrite: true);
        return path;
    }

    private static string NumberedMap(int height, object[]? tiles = null)
    {
        var data = Enumerable.Repeat(1 + 1, 32 * height).ToArray();
        (data[0], data[1]) = (6 + 1, 3 + 1);
        return CollectiblePrograms.Worlds(NumberedTiles.Value, 8, 32, height, ("level.tmj", data, tiles ?? []));
    }

    // Each frame, every cell set before the last frame wait shows, and no cell not yet set does.
    private static void AssertEachFrame(TileChangeMachine machine)
    {
        for (var frame = 0; frame < 40; frame++)
        {
            machine.Frame($"frame {frame}");
            var shown = machine.Byte("shown");
            var set = machine.Byte("x");
            for (var column = 0; column < 20; column++)
            {
                if (column < shown)
                {
                    Xunit.Assert.True(machine.ShownTile(column, 5) == Solid, $"frame {frame}: cell {column} was set before the frame wait but holds {machine.ShownTile(column, 5)}.");
                }
                else if (column >= set)
                {
                    Xunit.Assert.True(machine.ShownTile(column, 5) == 0, $"frame {frame}: cell {column}, not yet set, holds {machine.ShownTile(column, 5)}.");
                }
            }
        }

        Xunit.Assert.Equal(20, machine.Byte("shown"));
    }

    // The frame wait after the block returns with every cell of it written, and none beside it.
    private static void AssertBlockOnceDone(TileChangeMachine machine, Range columns, Range rows)
    {
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 40, "the block took more than 40 frames to write.");
            machine.Frame($"frame {frames}");
            frames++;
        }

        AssertBlock(machine, columns, rows);
    }

    // The three run-time cells show once Update has painted the helper's second cell.
    private static void AssertRuntimeCellInGame(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("g.done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its calls.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("once done");
        machine.Frame("once written");
        foreach (var (column, row) in new[] { (3, 2), (5, 4), (7, 2) })
        {
            Xunit.Assert.True(machine.ShownTile(column, row) == Solid, $"the run-time cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {Solid}.");
        }
    }

    // After the first frame wait the cell shows the second tile, and the first once the last write has run.
    private static void AssertCellSetTwice(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("waited") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its first wait.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("after the wait");
        Xunit.Assert.True(machine.ShownTile(3, 3) == Filled, $"the cell 3,3 holds tile {machine.ShownTile(3, 3)} after the wait, not {Filled}.");
        for (var frames = 0; machine.Byte("done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its last write.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("once done");
        machine.Frame("once written");
        Xunit.Assert.True(machine.ShownTile(3, 3) == Solid, $"the cell 3,3 holds tile {machine.ShownTile(3, 3)} at the end, not {Solid}.");
    }

    // Every cell of the fills shows the fill's tile, but the constant cell set after the first.
    private static void AssertFillAfterRuntimeWrite(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("g.done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its calls.");
            machine.Frame($"frame {frames}");
        }

        for (var frame = 0; frame < 4; frame++)
        {
            machine.Frame($"once done {frame}");
        }

        foreach (var (column, row, expected) in new[] { (4, 3, Filled), (5, 3, Filled), (6, 3, Solid), (7, 3, Filled), (5, 5, Filled), (6, 5, Filled), (4, 7, Filled), (5, 7, Filled) })
        {
            Xunit.Assert.True(machine.ShownTile(column, row) == expected, $"the cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {expected}.");
        }
    }

    // The helper's cell shows its constant tile from Start and from Update, and so does the loop's one after the loop.
    private static void AssertCellAfterRuntimeWrite(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("g.done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its calls.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("once done");
        machine.Frame("once written");
        foreach (var (column, row, expected) in new[] { (6, 3, Solid), (6, 5, Solid), (12, 8, 0), (13, 8, Solid), (14, 8, 0) })
        {
            Xunit.Assert.True(machine.ShownTile(column, row) == expected, $"the cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {expected}.");
        }
    }

    // The cells of the frame loop and the helper do not show before their calls run, and all five do once they have.
    private static void AssertConstantCellInBranch(TileChangeMachine machine)
    {
        for (var waited = 0; machine.Byte("ticks") < 9; waited++)
        {
            Xunit.Assert.True(waited < 40, "the program took more than 40 frames to reach its calls.");
            machine.Frame("before the calls");
        }

        Xunit.Assert.True(machine.ShownTile(4, 3) == 0 && machine.ShownTile(8, 5) == 0 && machine.ShownTile(12, 2) == 0, "a cell shows before the call that sets it runs.");
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to run its calls.");
            machine.Frame($"frame {frames}");
            frames++;
        }

        machine.Frame("once done");
        Xunit.Assert.True(machine.ShownTile(4, 3) == Solid, $"the constant cell set in an if holds tile {machine.ShownTile(4, 3)}, not {Solid}.");
        Xunit.Assert.True(machine.ShownTile(8, 5) == Solid, $"the constant cell set in a loop holds tile {machine.ShownTile(8, 5)}, not {Solid}.");
        Xunit.Assert.True(machine.ShownTile(12, 2) == Solid, $"the constant cell set in a helper holds tile {machine.ShownTile(12, 2)}, not {Solid}.");
        Xunit.Assert.True(machine.ShownTile(2, 1) == Solid, $"the constant cell set in Main's if holds tile {machine.ShownTile(2, 1)}, not {Solid}.");
        Xunit.Assert.True(machine.ShownTile(6, 1) == Solid, $"the constant cell set in Main's for holds tile {machine.ShownTile(6, 1)}, not {Solid}.");
    }

    // The room is the queue's capacity, less the two writes it holds, in a byte and a word, and the capacity again once
    // the frame boundary wrote them; then cells 3,4 and 3,6 show the tile, and no other cell of the top rows does, 8,2
    // the constant set after the library's write included.
    private static void AssertLibraryCells(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its frame wait.");
            machine.Frame($"frame {frames}");
        }

        var capacity = machine.Byte("capacity");
        Xunit.Assert.Equal(capacity, machine.Byte("before"));
        Xunit.Assert.Equal(capacity - 2, machine.Byte("queued"));
        Xunit.Assert.Equal(capacity - 2, machine.Word("wide"));
        Xunit.Assert.Equal(capacity, machine.Byte("after"));
        machine.Frame("once done");
        for (var row = 0; row < 12; row++)
        {
            for (var column = 0; column < 32; column++)
            {
                var expected = column == 3 && row is 4 or 6 ? Solid : 0;
                Xunit.Assert.True(machine.ShownTile(column, row) == expected, $"cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {expected}.");
            }
        }
    }

    // The library's cell joins the queue once, and shows the machine's tile 1, which the scene's own tile 1 is not.
    private static void AssertLibraryCellInScene(TileChangeMachine machine)
    {
        AssertLibraryCellShown(machine);
        Xunit.Assert.Equal(machine.Byte("capacity") - 2, machine.Byte("queued"));
    }

    // The library's cell shows the machine's tile 1, which the scene's own tile 1 is not.
    private static void AssertLibraryCellShown(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 200, "the program took more than 200 frames to write its cells.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("once done");
        Xunit.Assert.True(machine.ShownTile(5, 4) != Solid, "the scene's tile 1 is the machine's tile 1, so the case no longer tells them apart.");
        Xunit.Assert.Equal(Solid, machine.ShownTile(4, 4));
    }

    // Once the loop ends, every cell it set is written.
    private static void AssertNeverWaiting(TileChangeMachine machine)
    {
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 40, "the cells took more than 40 frames to write.");
            machine.Frame($"frame {frames}");
            frames++;
        }

        machine.Frame("after the loop");
        AssertBlock(machine, columns: 0..20, rows: 7..8);
    }

    // Once world two is active, the two cells queued for world one, below its map, show what the untouched cell shows.
    private static void AssertActivation(TileChangeMachine machine)
    {
        for (var frame = 0; frame < 20; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        // Scenes may number their tiles alike, so the 8x8 pixels the screen shows at a cell tell them apart.
        string Shown(int column, int row) =>
            string.Join(",", Enumerable.Range(0, 64).Select(pixel => machine.ScreenPixel((column * 8) + (pixel % 8), (row * 8) + (pixel / 8))));
        var sky = Shown(5, 0);
        var written = machine.ShownTile(10, 8);
        var untouched = machine.ShownTile(6, 8);
        Xunit.Assert.True(written != untouched, $"the written cell shows tile {written}, as the untouched cell: the test could no longer tell a written cell from an untouched one.");
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 200, "scene two took more than 200 frames to activate.");
            machine.Frame($"activation frame {frames}");
            frames++;
        }

        for (var frame = 0; frame < 5; frame++)
        {
            machine.Frame($"frame {frame} after the activation");
        }

        var ground = Shown(5, 0);
        Xunit.Assert.True(ground != sky, "scene two shows at 5,0 what scene one does: the test no longer tells them apart.");
        Xunit.Assert.True(Shown(0, 0) == ground, "cell 0,0 does not show scene two's tile.");
        Xunit.Assert.True(machine.ShownTile(4, 8) == machine.ShownTile(6, 8), $"cell 4,8 holds tile {machine.ShownTile(4, 8)}, not the untouched cell's {machine.ShownTile(6, 8)}: a cell queued for scene one reached the screen after the activation.");
        Xunit.Assert.True(machine.ShownTile(5, 9) == machine.ShownTile(6, 8), $"cell 5,9 holds tile {machine.ShownTile(5, 9)}, not the untouched cell's {machine.ShownTile(6, 8)}: a cell queued for scene one reached the screen after the activation.");
    }

    // Once the program is done, each cell shows its tileset tile: its 8x8 pixels are the tile's in the tileset image,
    // the numbered tiles unless another is given, under one one-to-one mapping of the image's colors to the target's,
    // as WorldStripScreen matches a screen.
    private static void AssertTilesetTiles(TileChangeMachine machine, (int Column, int Row, int Tile)[] cells, string? tileset = null, int size = 8)
    {
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 200, "the program took more than 200 frames to set its cells.");
            machine.Frame($"frame {frames}");
            frames++;
        }

        machine.Frame("once done");
        AssertShownTiles(machine, cells, tileset ?? NumberedTiles.Value, size);
    }

    // Once the program is done, the changed cell shows each frame of its tile's animation within a second, the map's
    // cells pinning the mapping of the image's colors to the target's.
    private static void AssertAnimatedUnplacedTile(TileChangeMachine machine)
    {
        AssertTilesetTiles(machine, [(0, 0, 6), (1, 0, 3), (5, 4, 1)]);
        var shown = new HashSet<int>();
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"animation frame {frame}");
            shown.UnionWith(new[] { 8, 9 }.Where(tile => Mismatch(machine, [(0, 0, 6), (1, 0, 3), (4, 4, tile)], NumberedTiles.Value) is null));
        }

        Xunit.Assert.True(shown.SetEquals([8, 9]), $"In a second the changed cell 4,4 showed tiles {string.Join(", ", shown)} of the animation's tiles 8 and 9.");
    }

    // Each cell's pixels are those of its tile in the image, read left to right and top to bottom, under one one-to-one
    // mapping of the image's colors to the target's.
    private static void AssertShownTiles(TileChangeMachine machine, (int Column, int Row, int Tile)[] cells, string tileset, int size = 8) =>
        Xunit.Assert.Null(Mismatch(machine, cells, tileset, size));

    // The first pixel that tells a cell from its tile, or null when every cell shows its tile, as AssertShownTiles says.
    private static string? Mismatch(TileChangeMachine machine, (int Column, int Row, int Tile)[] cells, string tileset, int size = 8)
    {
        var image = PngImage.Read(tileset);
        var shown = new Dictionary<uint, uint>();
        var source = new Dictionary<uint, uint>();
        foreach (var (column, row, tile) in cells)
        {
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var offset = TilePixel(image, tile, size, x, y);
                    var expected = (uint)(image.RgbaPixels[offset] << 16 | image.RgbaPixels[offset + 1] << 8 | image.RgbaPixels[offset + 2]);
                    var actual = machine.ScreenPixel((column * size) + x, (row * size) + y);
                    if (shown.TryGetValue(expected, out var known) ? known != actual : source.ContainsKey(actual))
                    {
                        return $"cell {column},{row} shows {actual:X6} at its pixel {x},{y}, where the tileset's tile {tile} has {expected:X6}: it does not show that tile.";
                    }

                    shown[expected] = actual;
                    source[actual] = expected;
                }
            }
        }

        return null;
    }

    // The offset of pixel x, y of tile among the size-by-size tiles of an image, read left to right and top to bottom.
    private static int TilePixel(PngImage image, int tile, int size, int x, int y) =>
        image.PixelOffset(((tile % (image.Width / size)) * size) + x, ((tile / (image.Width / size)) * size) + y);

    // samples/text-print's two lines, by their first cell, and the characters of its font in glyph order.
    private static readonly (int Column, int Row, string Text)[] SampleLines = [(4, 7, "HELLO WORLD!"), (3, 9, "TEXT ON SCREEN")];
    private const string SampleCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?";

    // The sprite case's lines: the sample's, lines at the screen's left and top edges, one from column -1, one from
    // column 31, which shows at most its first cell, on the screens 32 columns wide, and one in a second font of the
    // same image, whose glyphs load after the first's.
    private static readonly (int Column, int Row, string Text)[] EdgeLines = [(0, 0, "AB"), (-1, 4, "AB"), (31, 2, "HELLO"), (0, 14, "ZOO?"), .. SampleLines];

    // Once the screen shows, each character's cell inside the narrowest screen, 20 columns wide, shows its glyph of the
    // font's image, in its colors (#3253), whose white is the blank background of a cell nothing drew, here the one at
    // blank, and a space, which the font lacks, that background. The Master System shows its screen only after some frames of boot, fewer than 35
    // for this sample, so the test looks after 60.
    private static void AssertTextPrintSample(TileChangeMachine machine) => AssertTextPrintSample(machine, SampleLines, (0, 0));

    // Once the program is done, the scene's own tiles show where its map and no print draws them, and the sample's
    // lines their glyphs of the font's image.
    private static void AssertScenePrint(TileChangeMachine machine)
    {
        AssertTilesetTiles(machine, [(0, 0, 6), (1, 0, 3), (2, 0, 1), (4, 6, 1)]);
        AssertShownTiles(machine, [.. TextCells(SampleLines).Where(cell => cell.Glyph >= 0)], FontImage);
    }

    // Once the print has had time to show over each scene, the scene's own tiles show where the print does not reach,
    // and the print's characters their glyphs: over scene one, then over scene two.
    private static void AssertScenesRunTimePrint(TileChangeMachine machine)
    {
        (int Column, int Row, string Text)[] line = [(4, 2, "HELLO WORLD!")];
        (int Stage, (int Column, int Row, int Tile)[] Tiles, string Tileset)[] scenes =
        [
            (1, [(0, 0, 1), (1, 0, 1), (3, 2, 1), (16, 2, 1), (4, 3, 1)], NumberedTiles.Value),
            (2, [(0, 0, 2), (1, 0, 5), (3, 2, 5), (16, 2, 5), (4, 3, 5)], ReversedNumberedTiles.Value),
        ];
        var frames = 0;
        foreach (var (stage, tiles, tileset) in scenes)
        {
            while (machine.Byte("stage") < stage)
            {
                Xunit.Assert.True(frames < 300, $"the program took more than 300 frames to reach stage {stage}.");
                machine.Frame($"frame {frames}");
                frames++;
            }

            machine.Frame($"stage {stage}");
            AssertShownTiles(machine, tiles, tileset);
            AssertShownTiles(machine, [.. TextCells(line).Where(cell => cell.Glyph >= 0)], FontImage);
        }
    }

    // The sample's count, printed every 30 frames from 000, shows in the screen's last row beside its face, in the
    // sample's font and the face's colors, once it reaches 3.
    private static void AssertHudSample(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("count") < 3; frame++)
        {
            Xunit.Assert.True(frame < 200, "the sample took more than 200 frames to count 3.");
            machine.Frame($"frame {frame}");
        }

        for (var frame = 0; frame < 5; frame++)
        {
            machine.Frame($"frame {frame} after the count reached 3");
        }

        var mismatch = HudSampleMismatch(machine, "samples/hud", 3, (0, 0));
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // The first pixel of the HUD row of samples/hud or samples/scrolling-hud (TileChangeMachine.HudBottom) that does not
    // show the sample's face from column 1 and count, with the blank background around them and in the rows below it
    // (#3477) as the cell at blank shows it; null when every pixel does.
    private static string? HudSampleMismatch(TileChangeMachine machine, string sample, int count, (int Column, int Row) blank)
    {
        var bottom = machine.HudBottom;
        return TextMismatch(machine, [(1, bottom, "@")], blank, font: (TestRepository.Path($"{sample}/assets/icons/face.png"), "@"))
            ?? TextMismatch(machine, [(0, bottom, " "), (2, bottom, $" {count:D3} "), .. BelowHud(machine)], blank, machine.ScreenCells.Columns, font: (TestRepository.Path($"{sample}/assets/fonts/font.png"), "0123456789LINES"));
    }

    // The screen's rows below the HUD's last, which a television may crop (#3477), each blank across the screen.
    private static IEnumerable<(int Column, int Row, string Text)> BelowHud(TileChangeMachine machine) =>
        Enumerable.Range(machine.HudBottom + 1, machine.ScreenCells.Rows - 1 - machine.HudBottom).Select(row => (0, row, new string(' ', machine.ScreenCells.Columns)));

    // samples/scrolling-hud's program, from its 8th step, past the boot's scene load, for 600 frames, the camera's way to
    // the end of its path and back several times: each displayed frame runs one game step, the loop's, and shows the
    // camera, as the picture's scroll shows it, step further on each axis; and from the fifth, at every frame the count
    // has not changed in for three, the HUD's row shows the face and the count, still, on screen, among them frames
    // whose scroll is off a cell's edge on each axis the camera moves along. Returns the music updates of each frame.
    private static IReadOnlyList<int> AssertScrollingHud(TileChangeMachine machine, (int X, int Y) step)
    {
        var bottom = machine.HudBottom;
        for (var frame = 0; machine.Byte("ticks") < 8; frame++)
        {
            Xunit.Assert.True(frame < 60, "the sample took more than 60 frames to reach its 8th step.");
            machine.Frame($"boot frame {frame}");
        }

        var ticks = machine.Byte("ticks");
        var services = machine.MusicServices;
        var (x, y) = machine.ShownCamera("from the 8th step");
        var offEdge = 0;
        var served = new List<int>();
        for (var frame = 0; frame < 600; frame++)
        {
            machine.Frame($"frame {frame}");
            var nextTicks = machine.Byte("ticks");
            var nextServices = machine.MusicServices;
            var (nextX, nextY) = machine.ShownCamera($"frame {frame}");
            Xunit.Assert.True(nextTicks == ((ticks + 1) & 0xFF), $"frame {frame} ran {(nextTicks - ticks) & 0xFF} game steps, not one.");
            served.Add((nextServices - services) & 0xFF);
            Xunit.Assert.True((Math.Abs(nextX - x), Math.Abs(nextY - y)) == step, $"frame {frame} shows the camera moved from {x},{y} to {nextX},{nextY}, not {step.X} and {step.Y} pixels.");
            (ticks, services, x, y) = (nextTicks, nextServices, nextX, nextY);
            if (frame >= 5 && machine.Byte("frames") >= 3)
            {
                var mismatch = HudSampleMismatch(machine, "samples/scrolling-hud", machine.Byte("count"), (0, bottom));
                Xunit.Assert.True(mismatch is null, $"frame {frame}, camera shown at {x},{y}: {mismatch}");
                offEdge += (step.X == 0 || x % 8 != 0) && (step.Y == 0 || y % 8 != 0) ? 1 : 0;
            }
        }

        Xunit.Assert.True(offEdge >= 10, $"only {offEdge} of the frames the HUD was compared on show the scroll off a cell's edge on each axis the camera moves along: the case no longer shows the HUD over a scene that scrolls by pixels.");
        return served;
    }

    // Each frame served the music once: no music tick dropped, and none doubled.
    private static void AssertMusicEveryFrame(IReadOnlyList<int> served)
    {
        var wrong = served.Select((count, frame) => (Count: count, Frame: frame)).Where(frame => frame.Count != 1)
            .Select(frame => $"frame {frame.Frame} served the music {frame.Count} times, not once.").FirstOrDefault();
        Xunit.Assert.True(wrong is null, wrong);
    }

    // At frame 10 the HUD prints AB from its column 16 and, in the same step, two run-time writes set the same cells of
    // the background, the screen's last row, the HUD's, and at frame 12 one a row past the tilemap: the print shows.
    private static void AssertHudOverSet(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("ticks") < 15; frame++)
        {
            Xunit.Assert.True(frame < 60, "the program took more than 60 frames to reach tick 15.");
            machine.Frame($"frame {frame}");
        }

        var bottom = machine.HudBottom;
        var mismatch = TextMismatch(machine, [(15, bottom, " AB ")], (0, bottom));
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // By frame 15 the HUD's row shows LINES from its column 1, over the cells the writes set, and the blank background
    // in its column 0.
    private static void AssertScrollingHudOverSet(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("ticks") < 15; frame++)
        {
            Xunit.Assert.True(frame < 60, "the program took more than 60 frames to reach tick 15.");
            machine.Frame($"frame {frame}");
        }

        var bottom = machine.HudBottom;
        var font = (TestRepository.Path("samples/scrolling-hud/assets/fonts/font.png"), "0123456789LINES");
        var mismatch = TextMismatch(machine, [(0, bottom, " LINES ")], (0, bottom), font: font);
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // Over each scene the HUD's two rows show whole: SCORE and AB in the screen's last row and the blank background in the
    // cells no print writes, in that row and the one above it, the HUD's first; the scene shows above the HUD, whose
    // last row the case checks clear of the HUD's attribute rows.
    private static void AssertHudScenes(TileChangeMachine machine)
    {
        var bottom = machine.HudBottom;
        (int Stage, int Tile, string Tileset)[] scenes =
        [
            (1, 1, NumberedTiles.Value),
            (2, 5, ReversedNumberedTiles.Value),
        ];
        var frames = 0;
        foreach (var (stage, tile, tileset) in scenes)
        {
            while (machine.Byte("stage") < stage)
            {
                Xunit.Assert.True(frames < 300, $"the program took more than 300 frames to reach stage {stage}.");
                machine.Frame($"frame {frames}");
                frames++;
            }

            machine.Frame($"stage {stage}");
            AssertShownTiles(machine, [(0, 0, tile), (0, bottom - 3, tile)], tileset);
            AssertWholeHud(machine, bottom - 1, "SCORE AB", $"at stage {stage}");
        }
    }

    // Over the scene the program starts with, which no activation redraws, the HUD's row shows whole from the first frames,
    // and the cells kept for the print above it show the scene until it prints, then its glyphs: 20 frames leave room for
    // the Master System's boot, which uploads the scene, and for its HUD's 32 cells, two frames' writes.
    private static void AssertHudBootScene(TileChangeMachine machine)
    {
        for (var frame = 0; frame < 20; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var bottom = machine.HudBottom;
        AssertShownTiles(machine, [(0, 0, 1), (1, 2, 1), (2, 2, 1), (0, bottom - 1, 1)], NumberedTiles.Value);
        AssertWholeHud(machine, bottom, "SCORE", "over the first scene");
        for (var frame = 0; machine.Byte("ticks") < 35; frame++)
        {
            Xunit.Assert.True(frame < 100, "the program took more than 100 more frames to reach tick 35.");
            machine.Frame($"frame {frame} until the print above the HUD");
        }

        AssertShownTiles(machine, [(0, 2, 1), (3, 2, 1)], NumberedTiles.Value);
        AssertShownTiles(machine, TextCells([(1, 2, "AB")]), FontImage);
    }

    // The HUD's rows, from top to its last (TileChangeMachine.HudBottom), show whole: text from column 1 of the last row,
    // in the font's colors, and the blank background in every other cell, whose first, 0 of the last row, shows one
    // color, and in the rows below it, which a television may crop (#3477).
    private static void AssertWholeHud(TileChangeMachine machine, int top, string text, string context)
    {
        var (columns, bottom) = (machine.ScreenCells.Columns, machine.HudBottom);
        var first = machine.ScreenPixel(0, bottom * 8);
        Xunit.Assert.True(
            Enumerable.Range(0, 64).All(pixel => machine.ScreenPixel(pixel % 8, (bottom * 8) + (pixel / 8)) == first),
            $"{context} the HUD's cell 0,{bottom}, which no print writes, does not show the blank background.");
        (int Column, int Row, string Text)[] blanks =
        [
            .. Enumerable.Range(top, bottom - top).Select(row => (0, row, new string(' ', columns))),
            (0, bottom, " "),
            (1 + text.Length, bottom, new string(' ', columns - 1 - text.Length)),
            (1, bottom, text),
            .. BelowHud(machine),
        ];
        var mismatch = TextMismatch(machine, blanks, (0, bottom), columns);
        Xunit.Assert.True(mismatch is null, $"{context} {mismatch}");
    }

    // Once scene two is active, the print made while its activation was pending shows its glyphs, and so does the HUD
    // print made as it began, which the activation leaves pending in the HUD (#4121); the cells of the print left from
    // scene one show scene two's own tile, as the cells around them do.
    private static void AssertPendingActivationPrint(TileChangeMachine machine)
    {
        var frames = 0;
        while (machine.Byte("done") == 0)
        {
            Xunit.Assert.True(frames < 300, "scene two took more than 300 frames to activate.");
            machine.Frame($"frame {frames}");
            frames++;
        }

        for (var frame = 0; frame < 5; frame++)
        {
            machine.Frame($"frame {frame} after the activation");
        }

        AssertShownTiles(machine, [(0, 0, 2), (1, 0, 5), (3, 2, 5), (4, 2, 5), (5, 2, 5), (6, 2, 5), (7, 2, 5)], ReversedNumberedTiles.Value);
        AssertShownTiles(machine, TextCells([(4, 1, "NEW")]), FontImage);
        var hud = TextMismatch(machine, [(1, machine.HudBottom, "HUD")], (0, machine.HudBottom));
        Xunit.Assert.True(hud is null, $"after the activation {hud}");
    }

    private static void AssertTextPrintSample(TileChangeMachine machine, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank)
    {
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        AssertShownTiles(machine, [.. TextCells(lines).Where(cell => cell.Glyph >= 0)], FontImage);
        var mismatch = TextMismatch(machine, lines, blank);
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // Dynamic u8[N] over RAM ASCII bytes (#4211, #4223):
    // - Row 1: $"{cursor}{opt}" with cursor = "V " and opt = "A0-F\0\x80\xff" -> "V A0-F   " (clamps 0, 128, 255 to blank)
    // - Row 2: boundary bytes [0, 31, 32(' '), 45('-'), 46('.' unmapped), 48('0'), 86('V'), 87('W' > max), 127, 255]
    //          in Plain (no space, min='-'=45, max='V'=86) -> "   - 0V   "
    // - Row 3: mixes static text, numeric hole, and u8[N] on the SAME font Ui ("L" + level(12) + " " + tag("AB"))
    // - Row 4: overwrites stale glyphs ("ABCDEF01" then reprinted with "LV\0\0\0\0\0\0" -> "LV      ")
    // - Rows 6, 7, 8: three 18-cell u8[18] lines (54 cells) printed in one frame after step 20, proving exact
    //   VBlank drain within ceil(54 / TilemapQueueCapacity) frames with zero stalls.
    private const string DynamicTextBufferProgram = """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "0123456789ABCDEF-LV ");
        FontAsset Plain = Font.Asset("font.png", "0123456789ABCDEF-LV*");
        const u8 RomMsg[] = [76, 86, 45, 48, 49]; // "LV-01"

        void Main()
        {
            Video.Init();
            u8 cursor[2];
            cursor[0] = 86; // 'V'
            cursor[1] = 32; // ' '
            u8 opt[7];
            opt[0] = 65;  // 'A'
            opt[1] = 48;  // '0'
            opt[2] = 45;  // '-'
            opt[3] = 70;  // 'F'
            opt[4] = 0;   // NUL -> blank
            opt[5] = 128; // >127 -> blank
            opt[6] = 255; // >127 -> blank

            u8 clamp[10];
            clamp[0] = 0;   // NUL -> blank
            clamp[1] = 31;  // < min -> blank
            clamp[2] = 32;  // ' ' (absent in Plain) -> blank
            clamp[3] = 45;  // '-' (in Plain)
            clamp[4] = 46;  // '.' (unmapped inside range) -> blank
            clamp[5] = 48;  // '0'
            clamp[6] = 86;  // 'V' (max in Plain)
            clamp[7] = 87;  // 'W' (> max) -> blank
            clamp[8] = 127; // > max -> blank
            clamp[9] = 255; // > 127 -> blank

            u8 tag[2];
            tag[0] = 65; // 'A'
            tag[1] = 66; // 'B'

            u8 stale[8];
            stale[0] = 65; stale[1] = 66; stale[2] = 67; stale[3] = 68;
            stale[4] = 69; stale[5] = 70; stale[6] = 48; stale[7] = 49;

            u8 row0[18];
            u8 row1[18];
            u8 row2[18];
            for (u8 i = 0; i < 18; i += 1)
            {
                row0[i] = i < 10 ? 48 + i : 55 + i; // "0123456789ABCDEFGH" -> 'G','H' unmapped -> "0123456789ABCDEF  "
                row1[i] = i < 6 ? 65 + i : 48 + (i - 6) % 10; // "ABCDEF012345678901"
                row2[i] = i < 10 ? 57 - i : 45; // "9876543210--------"
            }

            u8 level = 12;
            u8 steps = 0;
            while (true)
            {
                if (steps == 0)
                {
                    Text.Print(Ui, 1, 1, $"{cursor}{opt}");
                    Text.Print(Plain, 1, 2, $"{clamp}");
                    Text.Print(Ui, 1, 3, $"L{level} {tag}");
                    Text.Print(Plain, 1, 4, $"{stale}");
                    Text.Print(Ui, 1, 5, $"{RomMsg}");
                }

                if (steps == 12)
                {
                    stale[0] = 76; // 'L'
                    stale[1] = 86; // 'V'
                    for (u8 i = 2; i < 8; i += 1) { stale[i] = 0; }
                    Text.Print(Plain, 1, 4, $"{stale}");
                }

                if (steps == 20)
                {
                    Text.Print(Plain, 1, 6, $"{row0}");
                    Text.Print(Plain, 1, 7, $"{row1}");
                    Text.Print(Plain, 1, 8, $"{row2}");
                }

                if (steps < 60) { steps += 1; }
                Video.WaitVBlank();
            }
        }
        """;

    // Dynamic u8[N] inside Scene.Cover() and a 2-row Hud.Print over a scene (#4211, #4223).
    private const string DynamicTextCoverAndHudProgram = """
        import RetroSharp.Portable2D;

        SceneAsset One = Scene.Load("one.tmj");
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

        struct CoverDemo : IGame
        {
            u8 ticks;

            void Start()
            {
                u8 status[4];
                status[0] = 71; status[1] = 79; status[2] = 79; status[3] = 68; // "GOOD"
                u8 bark[6];
                bark[0] = 72; bark[1] = 73; bark[2] = 33; bark[3] = 0; bark[4] = 200; bark[5] = 32; // "HI!   "
                Hud.Print(Ui, 1, 0, $"HP {status}");
                Hud.Print(Ui, 1, 1, $"! {bark}");
            }

            void Update()
            {
                if (ticks == 4)
                {
                    u8 line0[3];
                    line0[0] = 72; line0[1] = 73; line0[2] = 33; // "HI!"
                    u8 line1[3];
                    line1[0] = 79; line1[1] = 75; line1[2] = 63; // "OK?"
                    Scene.Cover();
                    Text.Print(Ui, 2, Viewport.Height / 8 - 3, $"{line0}");
                    Text.Print(Ui, 2, Viewport.Height / 8 - 2, $"{line1}");
                }

                if (ticks < 60) { ticks += 1; }
            }

            void Draw() { }
        }

        void Main()
        {
            CoverDemo demo;
            Game.Run(ref demo);
        }
        """;

    private static void AssertDynamicTextBuffer(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("steps") < 20; frame++)
        {
            Xunit.Assert.True(frame < 80, "DynamicTextBufferProgram took more than 80 frames to reach step 20.");
            machine.Frame($"pre-burst frame {frame}");
        }

        // Before step 20's 54-cell burst, rows 1..4 are already rendered (including stale overwrite on row 4) and rows 6..8 are blank.
        var plainFont = (NumberFontImage, "0123456789ABCDEF-LV*");
        var uiFont = (NumberFontImage, NumberCharacters);
        var beforeBlank = TextMismatch(machine, [(1, 6, ".................."), (1, 7, ".................."), (1, 8, "..................")], (0, 14), font: plainFont);
        Xunit.Assert.True(beforeBlank is null, $"before 54-cell burst: {beforeBlank}");

        var drainFrames = 1 + ((54 + machine.TilemapQueueCapacity - 1) / machine.TilemapQueueCapacity);
        for (var frame = 1; frame <= drainFrames; frame++)
        {
            machine.Frame($"burst drain frame {frame}");
        }

        Xunit.Assert.True(machine.Byte("steps") == 20 + drainFrames, $"over {drainFrames} drain frames steps advanced by {machine.Byte("steps") - 20}, not {drainFrames}.");

        // Verify Ui rows (explicit space glyph, including const ROM u8[] hole on row 5) and Plain rows (tile 0 blank for space/0/unmapped/>max).
        var uiMismatch = TextMismatch(machine, [(1, 1, "V A0-F   "), (1, 3, "L12  AB"), (1, 5, "LV-01")], (0, 14), font: uiFont);
        Xunit.Assert.True(uiMismatch is null, $"Ui rows: {uiMismatch}");

        var plainMismatch = TextMismatch(
            machine,
            [
                (1, 2, "...-.0V..."),
                (1, 4, "LV......"),
                (1, 6, "0123456789ABCDEF.."),
                (1, 7, "ABCDEF012345678901"),
                (1, 8, "9876543210--------"),
            ],
            (0, 14),
            font: plainFont);
        Xunit.Assert.True(plainMismatch is null, $"Plain rows: {plainMismatch}");
    }

    private static void AssertDynamicTextCoverAndHud(TileChangeMachine machine)
    {
        for (var frame = 0; frame < 30; frame++)
        {
            machine.Frame($"cover and hud frame {frame}");
        }

        var hudRow0 = machine.HudBottom - 1;
        var hudRow1 = machine.HudBottom;
        var coverRow0 = machine.HudBottom - 4;
        var coverRow1 = machine.HudBottom - 3;
        var mismatch = TextMismatch(
            machine,
            [
                (2, coverRow0, "HI!"),
                (2, coverRow1, "OK?"),
                (1, hudRow0, "HP GOOD"),
                (1, hudRow1, "! HI!   "),
            ],
            (0, hudRow1));
        Xunit.Assert.True(mismatch is null, $"Scene.Cover and multi-row HUD: {mismatch}");
    }

    private static string FontImage => TestRepository.Path("samples/text-print/assets/fonts/font.png");

    // Each character's cell of the lines inside a screen of columns, by default the narrowest, 20 columns wide, with its
    // glyph of the font of characters, by default the sample's, -1 for a character the font lacks.
    private static (int Column, int Row, int Glyph)[] TextCells((int Column, int Row, string Text)[] lines, int columns = 20, string characters = SampleCharacters) =>
    [
        .. lines
            .SelectMany(line => line.Text.Select((character, index) => (Column: line.Column + index, line.Row, Glyph: characters.IndexOf(character))))
            .Where(cell => cell.Column >= 0 && cell.Column < columns),
    ];

    // The first pixel of the lines' cells that does not show its glyph of the font's image in its colors (#3253), whose
    // white is the blank background of a cell nothing drew, here the one at blank, nor for a character the font lacks
    // that background, inside a screen of columns; null when every pixel does. The font is the sample's unless font
    // names an image and its characters.
    private static string? TextMismatch(TileChangeMachine machine, (int Column, int Row, string Text)[] lines, (int Column, int Row) blank, int columns = 20, (string Image, string Characters)? font = null) =>
        TextMismatch(machine.ScreenPixel, machine.ScreenRgb, lines, blank, columns, font);

    // Shared screen-text verifier for both TileChangeMachine and ProgramRun tests.
    internal static string? TextMismatch(
        Func<int, int, uint> screenPixel,
        Func<int, int, uint> screenRgb,
        (int Column, int Row, string Text)[] lines,
        (int Column, int Row) blank,
        int columns = 20,
        (string Image, string Characters)? font = null)
    {
        var image = PngImage.Read(font?.Image ?? FontImage);
        foreach (var (column, row, glyph) in TextCells(lines, columns, font?.Characters ?? SampleCharacters))
        {
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var offset = glyph < 0 ? -1 : TilePixel(image, glyph, 8, x, y);
                    var white = offset < 0
                        || image.RgbaPixels[offset + 3] == 0
                        || (image.RgbaPixels[offset] == 255 && image.RgbaPixels[offset + 1] == 255 && image.RgbaPixels[offset + 2] == 255);
                    var background = screenPixel((blank.Column * 8) + x, (blank.Row * 8) + y);
                    if (white && screenPixel((column * 8) + x, (row * 8) + y) != background)
                    {
                        return $"cell {column},{row} shows {screenPixel((column * 8) + x, (row * 8) + y):X6} at its pixel {x},{y}, which is blank, not the background's {background:X6}.";
                    }

                    var expected = white ? 0 : (uint)(image.RgbaPixels[offset] << 16 | image.RgbaPixels[offset + 1] << 8 | image.RgbaPixels[offset + 2]);
                    var shown = screenRgb((column * 8) + x, (row * 8) + y);
                    if (!white && !ShowsColor(shown, expected))
                    {
                        return $"cell {column},{row} shows {shown:X6} at its pixel {x},{y}, where the font has {expected:X6}: the glyph does not keep the font's colors.";
                    }
                }
            }
        }

        return null;
    }

    // samples/text-runtime's lines, by their first cell.
    private static readonly (int Column, int Row, string Text)[] RunTimeLines =
        [(2, 4, "ABCDEFGHIJKLMNOP"), (2, 6, "QRSTUVWXYZ!?ABCD"), (2, 8, "EFGHIJKLMNOPQRST"), (2, 10, "UVWXYZ!?GAMEOVER")];

    // The sample prints its 64 cells after its 60th step, in one frame, none showing before: they show whole within
    // the frame that prints and the frames the queue takes to write them, 64 / TilemapQueueCapacity, while the game
    // takes a step on every displayed frame (a step is a pass of its loop): the prints' copy may move one step past
    // the harness's frame edge, so the steps are counted over those frames, none lost.
    private static void AssertRunTimeTextSample(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("steps") < 60; frame++)
        {
            Xunit.Assert.True(frame < 120, "the sample took more than 120 frames to reach its 60th step.");
            machine.Frame($"frame {frame}");
        }

        var blank = (Column: 0, Row: 14);
        var before = TextMismatch(machine, [.. RunTimeLines.Select(line => (line.Column, line.Row, new string(' ', line.Text.Length)))], blank);
        Xunit.Assert.True(before is null, $"before the prints: {before}");
        var frames = 1 + ((64 + machine.TilemapQueueCapacity - 1) / machine.TilemapQueueCapacity);
        for (var frame = 1; frame <= frames; frame++)
        {
            machine.Frame($"print frame {frame}");
        }

        Xunit.Assert.True(machine.Byte("steps") == 60 + frames, $"over the {frames} frames of the prints the game took {machine.Byte("steps") - 60} steps, not {frames}.");

        var mismatch = TextMismatch(machine, RunTimeLines, blank);
        Xunit.Assert.True(mismatch is null, $"{frames} frames after the prints: {mismatch}");
    }

    // Over 600 frames the program takes 600 steps, one on every frame, also on frame 50, whose sets leave the queue full
    // at the frame boundary: a step's work may move its counter past the harness's frame edge, so the steps are counted
    // over the frames, also over frames 100 to 160, whose sets each look for a pending print's cell while 64 are. The
    // line printed on every frame shows; of the two prints of frame 50 to the same cells the second
    // shows, with the cell the later set of tile 0 blanks blank and the one of the solid tile solid; the print with the first font shows its glyphs, but for the
    // space printed over its A, and the print after the switch those of the backwards font; the setup prints show over the run-time set and the print in an if
    // before them, and the print in the constant if shows.
    private static void AssertRepeatedPrint(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Word("frames") == 0; frame++)
        {
            Xunit.Assert.True(frame < 60, "the program took more than 60 frames to reach its loop.");
            machine.Frame($"boot frame {frame}");
        }

        var start = machine.Word("frames");
        for (var frame = 0; frame < 600; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Xunit.Assert.True(machine.Word("frames") == start + 600, $"over 600 frames the program took {machine.Word("frames") - start} steps, not 600.");

        var mismatch = TextMismatch(machine, [(2, 0, "UVWXYZ!?GAMEOVER"), (2, 1, " B"), (0, 3, "ABCDEFGHIJKLMNOPQRST"), (2, 6, "LA "), (6, 6, "!"), (2, 7, "?!"), (10, 7, "Z"), (2, 9, "OVE"), (2, 11, "TRUE"), (2, 13, "OK"), (2, 15, "ABCDEFGHIJKLMNOP"), (2, 16, "Q STUVWXYZ!?ABCD"), (2, 17, "EFGHIJKLMNOPQRST")], (0, 14));
        Xunit.Assert.True(mismatch is null, mismatch);

        // The sets' cells, which each set looked up among the kept ones on its way to the queue, the print's T the set
        // of frame 51 replaced, and the setup print's R the constant set after it replaced.
        foreach (var (column, row) in Enumerable.Range(0, 6).Select(column => (column, 12)).Append((5, 6)).Append((5, 9)))
        {
            Xunit.Assert.True(machine.ShownTile(column, row) == Solid, $"the cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {Solid}.");
        }
    }

    // The program prints once and never waits for a frame: its lines show, every cell, in the sample's font or font.
    private static void AssertNoFrameWaitPrint(TileChangeMachine machine, (int Column, int Row, string Text)[] lines, (string Image, string Characters)? font = null)
    {
        for (var frame = 0; machine.Byte("shown") == 0; frame++)
        {
            Xunit.Assert.True(frame < 60, "the program took more than 60 frames to print.");
            machine.Frame($"frame {frame}");
        }

        machine.Frame("after the print");
        var mismatch = TextMismatch(machine, lines, (0, 14), font: font);
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // After 120 frames, every line shows, the one printed on every frame whole.
    private static void AssertLatePrint(TileChangeMachine machine)
    {
        for (var frame = 0; frame < 120; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var mismatch = TextMismatch(
            machine,
            [(0, 0, "ABCDEFGHIJKLMNOPQRST"), (0, 1, "BCDEFGHIJKLMNOPQRSTU"), (0, 2, "CDEFGHIJKLMNOPQRSTUV"), (0, 3, "DEFGHIJKLMNOPQRSTUVW"), (0, 4, "EFGHIJKLMNOPQRSTUVWX"), (0, 5, "FGHIJKLMNOPQRSTUVWXY"), (0, 6, "GHIJKLMNOPQRSTUVWXYZ"), (0, 7, "HIJKLMNOPQRSTUVWXYZ!")],
            (0, 14));
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // Ten frames after the last print, each number's cells show the glyphs of the font's image for its
    // characters, and blank cells the background.
    private static void AssertNumberFormats(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Byte("shown") < 41; frame++)
        {
            Xunit.Assert.True(frame < 120, "the program took more than 120 frames to print its numbers.");
            machine.Frame($"frame {frame}");
        }

        for (var frame = 0; frame < 10; frame++)
        {
            machine.Frame($"after the prints, frame {frame}");
        }

        var mismatch = TextMismatch(machine, NumberFormatLines, (19, 17), font: (NumberFontImage, NumberCharacters));
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // Over 600 frames the program takes 600 steps, one on every frame, and its numbers, printed on every frame, then show
    // their last values.
    private static void AssertEveryFrameNumber(TileChangeMachine machine)
    {
        for (var frame = 0; machine.Word("steps") == 0; frame++)
        {
            Xunit.Assert.True(frame < 60, "the program took more than 60 frames to reach its loop.");
            machine.Frame($"boot frame {frame}");
        }

        var start = machine.Word("steps");
        for (var frame = 0; frame < 600; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Xunit.Assert.True(machine.Word("steps") == start + 600, $"over 600 frames the program took {machine.Word("steps") - start} steps, not 600.");
        // The last step's text reaches the screen in the vertical blanks after it, two of them where a machine's frame
        // ends with its picture, as the NES's does.
        machine.Frame("after the 600th step");
        machine.Frame("two frames after the 600th step");
        var mismatch = TextMismatch(machine, [(2, 4, "L600  "), (2, 5, "V-31800")], (19, 17), font: (NumberFontImage, NumberCharacters));
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    private static string NumberFontImage => Path.Combine(NumberFont.Value, "font.png");

    // After 60 frames each cell of the target's screen shows the character the lines put there, and every other cell
    // the blank background: nothing else was written.
    private static void AssertPrintedScreen(TileChangeMachine machine, (int Column, int Row, string Text)[] lines)
    {
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var (columns, rows) = machine.ScreenCells;
        var screen = Enumerable.Range(0, rows).Select(_ => Enumerable.Repeat(' ', columns).ToArray()).ToArray();
        foreach (var (column, row, text) in lines.Where(line => line.Row < rows))
        {
            foreach (var (character, index) in text.Select((character, index) => (character, index)).Where(cell => cell.index + column >= 0 && cell.index + column < columns))
            {
                screen[row][column + index] = character;
            }
        }

        var mismatch = TextMismatch(machine, [.. screen.Select((cells, row) => (0, row, new string(cells)))], (19, 1), columns);
        Xunit.Assert.True(mismatch is null, mismatch);
    }

    // Whether a target shows the art's color as its own nearest: each channel within 0x20, which the NES's master palette
    // (the font's gray #AAAAAA is its #BCBCBC) and the Master System's four levels a channel keep.
    private static bool ShowsColor(uint shown, uint art) =>
        new[] { 16, 8, 0 }.All(shift => Math.Abs((int)((shown >> shift) & 0xFF) - (int)((art >> shift) & 0xFF)) <= 0x20);

    // The edge lines, the sprite's tile, 6, drawn as background at 1,1, and row 3 blank: the cells past the right edge
    // of the line at column 31 do not wrap onto it.
    private static void AssertPrintBesideSprite(TileChangeMachine machine)
    {
        AssertTextPrintSample(machine, EdgeLines, (2, 12));
        AssertShownTiles(machine, [(1, 1, 0)], Path.Combine(PrintBesideSprite.Value, "hero.png"));
        for (var x = 0; x < 5 * 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                Xunit.Assert.True(
                    machine.ScreenPixel(x, (3 * 8) + y) == machine.ScreenPixel((2 * 8) + (x % 8), (12 * 8) + y),
                    $"row 3 shows {machine.ScreenPixel(x, (3 * 8) + y):X6} at its pixel {x},{y}, not the blank background: a clipped cell wrapped onto it.");
            }
        }
    }

    private static void AssertSetupOverMap(TileChangeMachine machine)
    {
        for (var frames = 0; machine.Byte("done") == 0; frames++)
        {
            Xunit.Assert.True(frames < 40, "the program took more than 40 frames to reach its loop.");
            machine.Frame($"frame {frames}");
        }

        machine.Frame("once done");
        foreach (var (column, expected) in new[] { (0, 2), (1, Solid), (2, 3), (3, 3) })
        {
            Xunit.Assert.True(machine.ShownTile(column, 5) == expected, $"the cell {column},5 holds tile {machine.ShownTile(column, 5)}, not {expected}.");
        }
    }

    private static void AssertBlock(TileChangeMachine machine, Range columns, Range rows)
    {
        for (var row = 0; row < 12; row++)
        {
            for (var column = 0; column < 32; column++)
            {
                var expected = row >= rows.Start.Value && row < rows.End.Value && column >= columns.Start.Value && column < columns.End.Value ? Solid : 0;
                Xunit.Assert.True(machine.ShownTile(column, row) == expected, $"cell {column},{row} holds tile {machine.ShownTile(column, row)}, not {expected}.");
            }
        }
    }
}
