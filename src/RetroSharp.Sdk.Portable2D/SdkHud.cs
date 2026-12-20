namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The program's HUD (#3236): its <paramref name="Rows"/>, the highest row a Hud.Print names plus one, at the bottom of the
/// screen, as the Portable2D analyzer declares them, and <paramref name="At"/>, the Hud.Print that names that row, where
/// a target that cannot show it says why. A program without Hud.Print has none (<see cref="None"/>). The HUD takes the
/// screen's last rows, above those a television may crop (<see cref="Target2DCapabilities.CroppedBottomRows"/>, #3477),
/// which it keeps blank: the Game Boy's window (#1225), under any camera; on the NES background rows under a camera that
/// does not scroll the map and a split of the screen under one that does (#1226); on the Master System and the Game Gear
/// the last background rows under a camera that does not scroll the map and sprites under one that does (#3241).
/// </summary>
public sealed record SdkHud(int Rows, SourceSpan At)
{
    /// <summary>A program without a HUD.</summary>
    internal static SdkHud None { get; } = new(0, SourceSpan.Program);

    /// <summary>
    /// The HUD the Portable2D analyzer declared among the program's <paramref name="facts"/>
    /// (<see cref="Portable2DIds.HudRowsFactId"/>): at most one, of 1 row or more, else the analyzer broke Portable2D's
    /// own rule, an internal error; <see cref="None"/> without one.
    /// </summary>
    internal static SdkHud Declared(IReadOnlyList<SdkDeclaredFact> facts) =>
        facts.Where(fact => fact.Name == Portable2DIds.HudRowsFactId).ToArray() switch
        {
            [] => None,
            [{ Value: < 1 } fact] => throw new InternalCompilerError($"Portable2D's HUD analyzer declared a HUD of {fact.Value} rows; a HUD has 1 row or more."),
            [var fact] => new SdkHud(fact.Value, fact.At),
            _ => throw new InternalCompilerError("Portable2D's HUD analyzer declared the program's HUD more than once."),
        };

    /// <summary>
    /// The screen row of the HUD's top row once the HUD stands below the playfield (<see cref="Below"/>): the rows of
    /// <c>Viewport.Height</c> the program's analyses declared, where hud.rcs prints too; 0 before, where
    /// <see cref="Holds"/> holds no row only without a HUD, so a caller that reads the HUD's rows passes the placed HUD.
    /// </summary>
    public int Top { get; private init; }

    /// <summary>
    /// The playfield's rows on a screen of <paramref name="screen"/> cells (#3237), which the camera's vertical limit
    /// counts: the screen's without a HUD, which a plan made without the frontend's preparation holds, and the HUD's
    /// <see cref="Top"/> under one.
    /// </summary>
    public int PlayfieldRows(Size2D screen) => Rows == 0 ? screen.Height : Top;

    /// <summary>The HUD below a playfield of <paramref name="playfield"/> rows (Portable2DConstants.PlayfieldRows), which gives its <see cref="Top"/>.</summary>
    internal SdkHud Below(int playfield) => this with { Top = playfield };

    /// <summary>
    /// Whether the screen row <paramref name="row"/> is in the HUD's area, from its first row to the screen's last: its rows
    /// and the rows below them a television may crop (#3477), which it keeps blank; none without a HUD.
    /// </summary>
    internal bool Holds(int row) => Rows != 0 && row >= Top;

    /// <summary>
    /// Fails at <see cref="At"/> when the HUD's rows, with the rows below them a television may crop, leave the screen of
    /// the target of <paramref name="capabilities"/>, <paramref name="targetName"/>, no row of its own.
    /// </summary>
    internal void RequireRoom(Target2DCapabilities capabilities, string targetName)
    {
        var (screen, cropped) = (capabilities.ScreenTiles.Height, capabilities.CroppedBottomRows);
        if (Rows + cropped >= screen)
        {
            var shown = cropped == 0 ? "" : $", {screen - cropped} of which a television always shows";
            throw Diagnostics.Error(
                At,
                DiagnosticCodes.SdkArgumentForm,
                $"'Hud.Print' at row {Rows - 1} makes a HUD of {Rows} rows, and the {targetName} screen has {screen} rows{shown}; print in fewer HUD rows, or write the text with Text.Print.");
        }
    }

    /// <summary>Whether the program has a HUD and its camera (<paramref name="camera"/>) scrolls the map.</summary>
    public bool UnderScrollingCamera(SdkCameraStreamingFeatures camera) => Rows != 0 && camera.Scrolls;

    /// <summary>
    /// Whether the target draws the program's HUD with sprites under its camera, a HUD or none, which the program reads as
    /// <c>Hud.UsesSprites</c> (#3375): the target's background scrolls whole, so no row of it stays still under a camera
    /// that scrolls the map (<see cref="Target2DCapabilities.ScrollsBackgroundWhole"/>), and the camera does; false before
    /// <see cref="Drawn"/>.
    /// </summary>
    internal bool UsesSprites { get; private init; }

    /// <summary>Whether the HUD is drawn with sprites (#3241): a HUD where the target draws it with sprites (<see cref="UsesSprites"/>).</summary>
    public bool Sprites => UsesSprites && Rows != 0;

    // The program's first camera call that scrolls the map, which makes UsesSprites true.
    private SourceSpan Scrolls { get; init; }

    /// <summary>
    /// The HUD as the target of <paramref name="capabilities"/> draws it under the program's <paramref name="camera"/>
    /// (<see cref="UsesSprites"/>).
    /// </summary>
    internal SdkHud Drawn(Target2DCapabilities capabilities, SdkCameraStreamingFeatures camera) =>
        this with { UsesSprites = capabilities.ScrollsBackgroundWhole && camera.Scrolls, Scrolls = camera.ScrollsAt };

    /// <summary>
    /// The error of a program whose camera scrolls the map, which makes <see cref="UsesSprites"/> true, only in code that
    /// <c>Hud.UsesSprites</c> leaves out when true, at that camera's call.
    /// </summary>
    internal CompilerDiagnosticException SpritesNeverSettle() =>
        Diagnostics.Error(
            Scrolls,
            DiagnosticCodes.SdkArgumentForm,
            "Hud.UsesSprites never settles: a camera that scrolls the map makes it true, and this camera scrolls it only where Hud.UsesSprites is false; "
            + "move the camera out of the code Hud.UsesSprites decides.");

    /// <summary>
    /// The warning, where the HUD is drawn with sprites, for each HUD row whose cells may show more glyphs than a line of
    /// the target of <paramref name="capabilities"/>, <paramref name="targetName"/>, shows sprites: it shows that many a
    /// frame, in turn, and flickers (#3375). A row's glyphs are the cells of its screen row that one of
    /// <paramref name="prints"/>, those that write the HUD (<see cref="SdkStaticSetupPlan.HudPrints"/>), may show a glyph in, on a screen of <paramref name="screen"/> cells: a character of
    /// constant text that has one, a blank none, an icon, every cell of a number (its proven range's widest form, or its
    /// type's when none is proved), and any cell of the row for a
    /// print at a column that is not a constant, as the HUD's kept cells may hold them together. It warns at the row's first
    /// print, and says how the camera, <paramref name="camera"/>, moves.
    /// </summary>
    internal IEnumerable<Diagnostic> SpriteRowWarnings(
        IReadOnlyList<SdkStaticSetupStep.PrintText> prints,
        Size2D screen,
        Target2DCapabilities capabilities,
        string targetName,
        SdkCameraStreamingFeatures camera)
    {
        var perLine = capabilities.MaxSpritesPerScanline;
        for (var row = 0; Sprites && row < Rows; row++)
        {
            var line = Top + row;
            var cells = prints
                .SelectMany(print => SdkTextPrints.Reach(print, screen).Where(cell => cell.Row == line).Select(cell => (Print: print, cell.Column)))
                .ToList();
            var glyphs = cells.Where(cell => MayShowGlyph(cell.Print, cell.Column)).Select(cell => cell.Column).Distinct().Count();
            if (glyphs > perLine)
            {
                yield return Diagnostics.Warning(
                    cells[0].Print.Span,
                    Portable2DDiagnosticCodes.HudRowFlickers,
                    $"On the {targetName} the background cannot stay still while the camera moves {(camera.StreamsRows ? "vertically" : "horizontally")}, "
                    + $"so this HUD is drawn with sprites, {perLine} to a line. The HUD's row {row} has {glyphs}. "
                    + "Use an icon and a number, or write another row under `if (Hud.UsesSprites)`.");
            }
        }
    }

    /// <summary>
    /// The warning, where the HUD is drawn with sprites on the target of <paramref name="capabilities"/>,
    /// <paramref name="targetName"/>, whose scrolling camera blanks the screen's leftmost pixels, sprites included
    /// (<see cref="Target2DCapabilities.ScrollingLeftInset"/>), for each of <paramref name="prints"/> at a constant
    /// position that shows a glyph of the HUD's rows in those columns, on a screen of <paramref name="screen"/> cells:
    /// that glyph never shows (#3713). A blank shows none, a number every cell of its widest form, as
    /// <see cref="SpriteRowWarnings"/> counts; which cells a print at another position shows is known only at run time.
    /// </summary>
    internal IEnumerable<Diagnostic> HiddenColumnWarnings(
        IReadOnlyList<SdkStaticSetupStep.PrintText> prints,
        Size2D screen,
        Target2DCapabilities capabilities,
        string targetName)
    {
        var inset = capabilities.ScrollingLeftInset;
        var hidden = inset / 8;
        return prints
            .Where(print => Sprites && hidden != 0 && print is { X: not null, Y: not null })
            .Where(print => SdkTextPrints.Visible(print, screen).Any(cell => Holds(cell.Row) && cell.Column < hidden && ShowsGlyph(print, cell.Index)))
            .Select(print => Diagnostics.Warning(
                print.Span,
                Portable2DDiagnosticCodes.TextClipped,
                $"On the {targetName} a camera that scrolls the map blanks the screen's leftmost {inset} pixels, the HUD's sprites included, "
                + $"so what this print shows left of column {hidden} does not show; print from column {hidden}."));
    }

    /// <summary>
    /// The glyphs of <paramref name="fonts"/> as a target that draws the HUD with sprites places them (#4248): it copies
    /// into its sprite tiles only those the HUD can show, each at its background tile plus one constant. The HUD can show
    /// the glyphs (<see cref="SdkStaticSetupStep.PrintText.Loaded"/>) of each of <paramref name="prints"/> that may write a
    /// cell of its rows on a screen of <paramref name="screen"/> cells (<see cref="SdkTextPrints.Reach"/>), the prints
    /// that write the HUD (<see cref="SdkStaticSetupPlan.HudPrints"/>).
    /// <c>Placed</c> is the order the fonts' glyphs take background tiles in: the fonts the HUD shows a glyph of first,
    /// each with those glyphs first (<see cref="SdkLoadedFont.Leading"/>), then the others; <c>Shown</c> the shortest run
    /// of them from the first that holds every glyph the HUD can show, which the sprite tiles copy. Glyphs only the
    /// playfield prints, of a font placed before another the HUD shows, lie in that run too.
    /// </summary>
    public (IReadOnlyList<SdkLoadedFont> Placed, IReadOnlyList<SdkLoadedFont> Shown) SpriteGlyphs(
        IReadOnlyList<SdkLoadedFont> fonts,
        IReadOnlyList<SdkStaticSetupStep.PrintText> prints,
        Size2D screen)
    {
        var reaching = prints.Where(print => Shows(print, screen)).ToArray();
        var shown = reaching
            .GroupBy(print => print.Font.Handle.Name)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<int>)group.SelectMany(print => print.Loaded).ToHashSet());
        // The copy holds a font's ASCII glyph mapping only when a dynamic byte-array print of it reaches the HUD, so an error that
        // the copy has no room advises trimming only such a font (SdkLoadedFont.FewerGlyphs).
        var charBuffers = reaching.Where(print => print.Numbers.Any(run => run.IsAscii)).Select(print => print.Font.Handle.Name).ToHashSet();
        SdkLoadedFont[] placed =
        [
            .. fonts
                .OrderBy(font => !shown.ContainsKey(font.Name))
                .Select(font => shown.TryGetValue(font.Name, out var glyphs) ? font.Leading(glyphs) : font),
        ];
        var last = Array.FindLastIndex(placed, font => shown.ContainsKey(font.Name));
        SdkLoadedFont[] copied = last < 0
            ? []
            : [.. placed[..last], placed[last].Take(placed[last].Glyphs.Count(shown[placed[last].Name].Contains))];
        return (placed, [.. copied.Select(font => charBuffers.Contains(font.Name) ? font : font with { Ascii = null })]);
    }

    /// <summary>
    /// Whether <paramref name="print"/> may write a cell of the HUD's rows on a screen of <paramref name="screen"/> cells
    /// (<see cref="SdkTextPrints.Reach"/>), so the HUD can show its glyphs.
    /// </summary>
    internal bool Shows(SdkStaticSetupStep.PrintText print, Size2D screen) =>
        SdkTextPrints.Reach(print, screen).Any(cell => Holds(cell.Row));

    // Whether print may show a glyph in the screen column column of its row: at a constant column, its character there,
    // a glyph of its text or a cell of a number; at another, any of its characters.
    private static bool MayShowGlyph(SdkStaticSetupStep.PrintText print, int column) =>
        print.X is { } x ? ShowsGlyph(print, column - x) : Enumerable.Range(0, print.Glyphs.Length).Any(index => ShowsGlyph(print, index));

    private static bool ShowsGlyph(SdkStaticSetupStep.PrintText print, int index) =>
        print.Glyphs[index] is not null || print.Numbers.Any(number => index >= number.Offset && index < number.Offset + number.Width);

    /// <summary>
    /// The build report's account of the HUD: its rows, the screen rows it takes, after the target's <paramref name="layer"/>
    /// that shows them, and <paramref name="why"/>; by default the screen's last background rows, which a camera that does
    /// not scroll the map leaves still. Null without a HUD.
    /// </summary>
    public BuildReportHud? Report(
        string layer = "background rows",
        string why = "the camera does not scroll the map, so the screen's last background rows stay still") =>
        Rows == 0 ? null : new BuildReportHud(Rows, $"{layer} {Top} to {Top + Rows - 1}", why);
}
