namespace RetroSharp.TestSupport;

/// <summary>
/// A sample whose world tiles change at run time on one target's test machine: samples/collectibles as
/// <see cref="CollectiblesSampleScenario"/> plays it (#1444), and samples/tile-switches as
/// <see cref="TileSwitchesSampleScenario"/> plays it (#1502). Each target project implements it over its own machine.
/// </summary>
internal abstract class TileChangeMachine
{
    /// <summary>The buttons held down, by the lower-case names the test machines use (<c>right</c>, <c>a</c>).</summary>
    public abstract ISet<string> Held { get; }

    /// <summary>The world columns of 8x8 cells the background holds at once, which streaming rewrites in turn.</summary>
    public abstract int RingColumns { get; }

    /// <summary>
    /// Whether the target animates a Tiled tile by rewriting the tiles its background holds, as the NES does,
    /// rather than the tile's picture, so <see cref="ShownTile"/> changes as the animation runs.
    /// </summary>
    public virtual bool AnimatesShownTiles => false;

    /// <summary>The name the machine gives the button the game reads as Button.A.</summary>
    public virtual string ButtonA => "a";

    /// <summary>The name the machine gives the button the game reads as Button.B.</summary>
    public virtual string ButtonB => "b";

    /// <summary>The name the machine gives the button the game reads as Button.Start.</summary>
    public virtual string ButtonStart => "start";

    /// <summary>
    /// Runs one displayed frame, and asserts that it reset nothing and wrote video memory only while the
    /// hardware allows it.
    /// </summary>
    public abstract void Frame(string context);

    /// <summary>A byte variable of the sample, by the name its build gives it.</summary>
    public abstract int Byte(string variable);

    /// <summary>A signed word variable of the sample, by the name its build gives it.</summary>
    public abstract int Word(string variable);

    /// <summary>
    /// The tile the background holds for the world's 8x8 cell at <paramref name="column"/>, <paramref name="row"/>,
    /// read from the tilemap where the target streams that world column and row; meaningful while the camera holds it.
    /// </summary>
    public abstract int ShownTile(int column, int row);

    /// <summary>
    /// The color the screen shows at its pixel <paramref name="x"/>, <paramref name="y"/>, in the target's own colors;
    /// the background's, where no sprite covers it.
    /// </summary>
    public virtual uint ScreenPixel(int x, int y) =>
        throw new NotSupportedException("The machine does not read the picture's pixels.");

    /// <summary>
    /// Whether the display shows the picture at the end of the last frame, for a machine whose
    /// <see cref="ScreenPixel"/> reads the background even while the display is off.
    /// </summary>
    public virtual bool ShowsPicture => true;

    /// <summary>
    /// The color the screen shows at its pixel <paramref name="x"/>, <paramref name="y"/> as 0xRRGGBB, the way the
    /// target's colors look; by default <see cref="ScreenPixel"/>, for a machine whose own colors are RGB.
    /// </summary>
    public virtual uint ScreenRgb(int x, int y) => ScreenPixel(x, y);

    /// <summary>The columns and rows of 8x8 cells the screen shows.</summary>
    public virtual (int Columns, int Rows) ScreenCells =>
        throw new NotSupportedException("The machine does not say how many cells its screen shows.");

    /// <summary>
    /// The screen row of a HUD's last row: the screen's last, or the last above those a television may crop (#3477).
    /// </summary>
    public virtual int HudBottom =>
        throw new NotSupportedException("The machine does not say where a HUD's last row is.");

    /// <summary>The run-time tilemap writes one vertical blank takes, the target's <c>TilemapQueueCapacity</c>.</summary>
    public virtual int TilemapQueueCapacity =>
        throw new NotSupportedException("The machine does not say how many tilemap writes a vertical blank takes.");

    /// <summary>The music updates the program has run since power-on, of which a test compares the low byte.</summary>
    public virtual int MusicServices =>
        throw new NotSupportedException("The machine does not count the music updates.");

    /// <summary>The world pixel at the screen's top-left corner the picture shows now.</summary>
    public virtual (int X, int Y) ShownCamera(string context) =>
        throw new NotSupportedException("The machine does not read the camera its picture shows.");
}
