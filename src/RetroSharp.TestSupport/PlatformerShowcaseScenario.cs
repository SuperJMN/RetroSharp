namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// samples/platformer-showcase on one target's test machine, as <see cref="PlatformerShowcaseScenario"/> plays
/// it. Each target project implements it over its own machine.
/// </summary>
internal abstract class PlatformerShowcaseMachine
{
    /// <summary>The buttons held down, by the names the test machine gives them.</summary>
    public abstract ISet<string> Held { get; }

    /// <summary>The name the machine gives the button the game reads as Button.A.</summary>
    public virtual string ButtonA => "a";

    /// <summary>The world columns of 8x8 cells the background holds at once, which streaming rewrites in turn.</summary>
    public abstract int RingColumns { get; }

    /// <summary>
    /// Runs one displayed frame, and asserts that it reset nothing and wrote video memory only while the
    /// hardware allows it.
    /// </summary>
    public abstract void Frame(string context);

    /// <summary>A byte variable of the sample, by the name its build gives it.</summary>
    public abstract int Byte(string variable);

    /// <summary>A signed word variable of the sample, by the name its build gives it.</summary>
    public abstract int Word(string variable);

    /// <summary>The active world: 1 for the first declared, 2 for the second, 0 for none.</summary>
    public abstract int ActiveWorld { get; }

    /// <summary>
    /// A value that the playing theme sets and keeps, such as where its data starts or loops, so two
    /// themes read differently and the same theme reads the same each time it plays.
    /// </summary>
    public abstract int Theme { get; }

    /// <summary>Whether the screen shows the picture: the LCD, the VDP's display or the PPU's rendering is on.</summary>
    public abstract bool DisplayOn { get; }

    /// <summary>
    /// The tile the background holds for the active world's 8x8 cell at <paramref name="column"/>,
    /// <paramref name="row"/>, read from the tilemap where the target streams that world column and row;
    /// meaningful while the camera holds it.
    /// </summary>
    public abstract int ShownTile(int column, int row);

    /// <summary>The sprite pieces the screen shows, in screen pixels.</summary>
    public abstract IReadOnlyList<PixelBox> Sprites();

    /// <summary>The camera the scroll registers show: the left and top edges of the picture, in world pixels.</summary>
    public abstract (int X, int Y) ShownCamera();
}

/// <summary>
/// What a player of samples/platformer-showcase sees on every target (#1526). The hero walks right through
/// the meadow and takes the ground coins, climbs the vine to the ledge beside its top and takes the coins
/// there, drops off and walks over the spikes, which hurt it once, on to the spring's block, far enough for
/// the background to stream the coins' columns out. It walks back, jumping the spikes: the taken coins are
/// still sky. It walks right again, jumps onto the spring, which launches it far higher than a jump onto
/// the high ledge, takes the coin there, which shows sky at once, and goes through the door: the cave becomes active with its own
/// music. It walks left in the cave until the background streams the cave's own ceiling and low ledge, not
/// the meadow's columns beside them in the map holding both worlds. The cave's door brings it back to the
/// meadow with the meadow's music, and the coins are there again and can be taken again. Inputs follow what the hero does rather than fixed frames. Every frame is
/// checked for resets and unsafe video writes by the machine, and every frame that shows a world with the
/// hero not blinking shows the hero's sprite where the hero is.
/// </summary>
internal sealed class PlatformerShowcaseScenario(PlatformerShowcaseMachine machine)
{
    public const string SampleDirectory = "samples/platformer-showcase";
    public const string SourcePath = "src/main.rcs";

    private const int Meadow = 1;
    private const int Cave = 2;

    // main.rcs: the start, the ground, the hearts.
    private const int StartX = 32;
    private const int GroundY = 112;
    private const int Hearts = 3;
    private const int Body = 16;

    // meadow.tmj, in world pixels (tiles of 16): coins on the ground in columns 4..6 of row 7; the vine in
    // column 8 from its top tile, a one-way platform at row 3, to the ground, with a one-way ledge beside its
    // top in columns 9..11 and coins above it in columns 10..11 of row 2; the spikes in the ground's column
    // 15; the spring's block on the ground in column 22; the high one-way ledge in columns 24..28 of row 3,
    // with a coin in column 26 and the door in column 27 of row 2. The cave's door takes the hero to the
    // meadow's column 13, on the ground. The meadow is 64 columns of 8x8 cells wide.
    private static readonly int[] GroundCoinColumns = [4, 5, 6];
    private static readonly int[] LedgeCoinColumns = [10, 11];
    private const int HighLedgeCoinColumn = 26;
    private const int CoinRow = 7;
    private const int LedgeCoinRow = 2;
    private const int VineColumn = 8;
    private const int VineLeft = 128;
    private const int VineRight = 143;
    private const int LedgeTopY = 48;
    private const int LedgeRight = 191;
    private const int SpikesLeft = 240;
    private const int SpikesRight = 255;
    private const int SpringLeft = 352;
    private const int HighLedgeLeft = 384;
    private const int HighLedgeRight = 463;
    private const int DoorLeft = 432;
    private const int DoorRight = 447;
    private const int MeadowEntryX = 208;
    private const int MeadowColumns = 64;

    // cave.tmj: the meadow's door takes the hero to the cave's column 16, and the cave's door is on the
    // ground in column 20.
    private const int CaveEntryX = 256;
    private const int CaveDoorLeft = 320;

    // cave.tmj also has a ground ceiling in row 0, sky in row 3 and a one-way ledge in columns 6..9 of row 5;
    // the meadow has sky in row 0 and the vine in column 8 of row 5.
    private static readonly int[] CaveLedgeColumns = [6, 7, 8, 9];
    private const int CaveLedgeRow = 5;
    private const int LedgeRow = 3;
    private const int CaveSkyRow = 3;

    // An activation copies a whole world, a few rows a frame on the NES; it completes well within this.
    private const int ActivationFrames = 600;

    // The displayed frames a taken coin on the screen may take to show sky.
    private const int RedrawFrames = 2;

    // The picture shows the sprites of a step up to two frames later, so a sprite may trail the hero by
    // the few pixels it moves in two steps.
    private const int SpriteLag = 2;
    private const int SpriteSlack = 8;

    private int frame;
    private int steady;
    private int lastHeroX;

    private readonly record struct Hero(int Frame, int X, int Y, int VelocityY, bool Grounded, bool Climbing, int Hearts, int Hurts, int Launches, int Coins)
    {
        public int FeetY => Y + Body;

        public override string ToString() =>
            $"frame {Frame}: x {X}, y {Y}, velocity y {VelocityY}, {(Grounded ? "grounded" : "airborne")}{(Climbing ? ", climbing" : "")}, hearts {Hearts}, hurts {Hurts}, launches {Launches}, coins {Coins}";
    }

    /// <summary>The whole level: the pieces, the coins, both doors and the coins again.</summary>
    public void Run()
    {
        Boot();
        var sky = machine.ShownTile(0, 0);
        var coin = Cell(GroundCoinColumns[0], CoinRow);
        var vine = machine.ShownTile(VineColumn * 2, 8);
        Assert.True(coin.All(tile => tile != sky) && vine != sky,
            $"The coin's tiles {string.Join(", ", coin)} or the vine's {vine} are not told from the sky's {sky}; the scenario cannot see them.");
        foreach (var column in GroundCoinColumns)
        {
            AssertCell("coin", column, CoinRow, coin, "at the start");
        }

        // The ground coins, taken on the way to the vine.
        var hero = PlayWhile(current => current.X < VineLeft - 12, 200, "walk right to the vine", "right");
        hero = PlayFor(12)[^1];
        Assert.True(hero.Coins == GroundCoinColumns.Length, $"Walking over the ground coins should take all {GroundCoinColumns.Length}: {hero}.");
        foreach (var column in GroundCoinColumns)
        {
            AssertSky(column, CoinRow, sky, "just after the hero took it");
        }

        ClimbTheVine(hero);

        // Along the ledge beside the vine's top, over its coins, and off its end to the ground.
        hero = PlayWhile(current => current.X <= LedgeRight, 200, "walk off the ledge's end", "right");
        hero = PlayWhile(current => !current.Grounded || current.Y != GroundY, 120, "land on the ground below the ledge", "right");
        Assert.True(hero.Coins == GroundCoinColumns.Length + LedgeCoinColumns.Length, $"Walking along the ledge should take its coins: {hero}.");
        foreach (var column in LedgeCoinColumns)
        {
            AssertSky(column, LedgeCoinRow, sky, "just after the hero took it");
        }

        WalkOverTheSpikes();

        // On to the spring's block, far enough for a background narrower than the meadow to stream the
        // coins' columns out.
        hero = PlayWhile(current => current.X < SpringLeft - Body - 2, 200, "walk right up to the spring's block", "right");
        hero = PlayFor(10)[^1];
        Assert.True(hero.Launches == 0, $"Walking up to the spring's block should not launch the hero: {hero}.");
        if (MeadowColumns > machine.RingColumns)
        {
            Assert.True(machine.ShownTile(VineColumn * 2, 8) != vine,
                $"By the spring the background still holds the vine's column, so the walk back does not stream the coins' columns in again: {hero}.");
        }

        // Back left, jumping the spikes, until the screen shows the coins whole again, a tile in from its
        // left edge: still sky.
        var jumpApex = WalkJumpingTheSpikes("left", current => current.X > 80);
        hero = PlayFor(10)[^1];
        Assert.True(machine.ShownCamera().X <= GroundCoinColumns[0] * 16 - 16,
            $"Back at x {hero.X} the camera is at x {machine.ShownCamera().X}: the screen does not show the coins again.");
        foreach (var column in GroundCoinColumns)
        {
            AssertSky(column, CoinRow, sky, "after the camera scrolled away and back");
        }

        Assert.True(hero.Coins == GroundCoinColumns.Length + LedgeCoinColumns.Length && hero.Hurts == 1,
            $"Scrolling away and back should change neither the coins nor the hurts: {hero}.");
        Assert.True(jumpApex.FeetY > LedgeTopY,
            $"A held jump should not reach the high ledge at y {LedgeTopY}, which the spring is for, but its feet rose to y {jumpApex.FeetY}.");

        WalkJumpingTheSpikes("right", current => current.X < SpringLeft - Body - 2);
        BounceOnTheSpring(jumpApex);

        // Along the high ledge, over its coin, to the door. The coin is past the 32 columns of 8x8 cells a
        // background holds from the meadow's left edge, so its redraw goes where the camera streams it (#1554).
        var collected = GroundCoinColumns.Length + LedgeCoinColumns.Length + 1;
        AssertCell("coin", HighLedgeCoinColumn, LedgeCoinRow, coin, "on the high ledge, before the hero reached it");
        hero = PlayWhile(current => current.Coins < collected, 120, "take the high ledge's coin", "right");
        PlayFor(RedrawFrames, "right");
        AssertSky(HighLedgeCoinColumn, LedgeCoinRow, sky, $"{RedrawFrames} frames after the hero took it");
        hero = PlayWhile(current => current.X < DoorLeft - 8, 120, "walk right to the door", "right");
        hero = PlayFor(10)[^1];
        Assert.True(hero.X + Body > DoorLeft && hero.X <= DoorRight && hero.Y == LedgeTopY - Body, $"The hero should stand in front of the door: {hero}.");
        Assert.True(hero.Coins == collected, $"Walking along the high ledge should take its coin and only it: {hero}.");

        var meadowTheme = machine.Theme;
        GoThroughTheDoor(Cave, CaveEntryX);
        Assert.True(machine.Theme != meadowTheme, "The meadow's door did not change the music: the meadow's theme still plays.");
        Assert.True(Read().Coins == collected, $"The door changed the coins: {Read()}.");

        // Left in the cave until its low ledge shows whole: a background narrower than the cave streams those
        // columns in as the camera moves left, and they are the cave's, with its ceiling and its ledge, not the
        // columns of the meadow, which the map holding both worlds keeps beside them. A world loads its own
        // tiles, so the cave's ceiling and sky are read where the camera shows them at the entry.
        var caveCeiling = Cell(CaveEntryX / 16, 0);
        var caveSky = Cell(CaveEntryX / 16, CaveSkyRow);
        Assert.True(!caveCeiling.Intersect(caveSky).Any(), $"The cave's ceiling {string.Join(", ", caveCeiling)} is not told from its sky {string.Join(", ", caveSky)}.");
        PlayWhile(_ => machine.ShownCamera().X > CaveLedgeColumns[0] * 16 - 16, 200, "walk left in the cave until its low ledge shows", "left");
        PlayFor(10);
        var caveLedge = Cell(CaveLedgeColumns[0], CaveLedgeRow);
        Assert.True(caveLedge.Except(caveSky).Except(caveCeiling).Any(),
            $"After the camera moved left in the cave, its ledge at column {CaveLedgeColumns[0]} shows tiles {string.Join(", ", caveLedge)}, only the cave's sky or ceiling: not the cave's columns.");
        foreach (var column in CaveLedgeColumns)
        {
            AssertCell("cave's ledge", column, CaveLedgeRow, caveLedge, "after the camera moved left in the cave");
            AssertCell("cave's ceiling", column, 0, caveCeiling, "after the camera moved left in the cave");
        }

        PlayWhile(current => current.X < CaveDoorLeft - 8, 200, "walk right to the cave's door", "right");
        PlayFor(10);
        GoThroughTheDoor(Meadow, MeadowEntryX);
        Assert.True(machine.Theme == meadowTheme, "The cave's door did not bring the meadow's theme back.");

        // The activation put the coins back: each shows as a coin once the screen shows it whole, a tile in
        // from its left edge, and the hero takes them again.
        var checkedColumns = new HashSet<int>();
        hero = Read();
        for (var index = 0; index < 300 && hero.X > 72; index++)
        {
            hero = Play("left");
            foreach (var column in GroundCoinColumns)
            {
                if (!checkedColumns.Contains(column) && machine.ShownCamera().X <= column * 16 - 16 && hero.X >= column * 16 + Body)
                {
                    AssertCell("coin", column, CoinRow, coin, "back in the meadow, before the hero reached it");
                    checkedColumns.Add(column);
                }
            }
        }

        Assert.True(checkedColumns.SetEquals(GroundCoinColumns),
            $"The screen never showed the coins in columns {string.Join(", ", GroundCoinColumns.Except(checkedColumns))} before the hero reached them, so the scenario did not see them come back: {hero}.");
        hero = PlayFor(10)[^1];
        Assert.True(hero.Coins == collected + GroundCoinColumns.Length, $"Back in the meadow the hero should take the ground coins again: {hero}.");
        foreach (var column in GroundCoinColumns)
        {
            AssertSky(column, CoinRow, sky, "after the hero took it again");
        }

        Assert.True(hero.Hearts == Hearts - 1, $"The spikes hurt once, so a heart should be gone: {hero}.");
    }

    private void Boot()
    {
        for (var index = 0; index < 10; index++)
        {
            Step("boot");
        }

        for (var index = 0; index < ActivationFrames && (machine.ActiveWorld != Meadow || !machine.DisplayOn); index++)
        {
            Step("activating the meadow");
        }

        for (var index = 0; index < 20; index++)
        {
            Step("start");
        }

        var hero = Read();
        Assert.True(machine.ActiveWorld == Meadow, $"The meadow is not active at the start: scene {machine.ActiveWorld}.");
        Assert.True(hero.X == StartX && hero.Y == GroundY && hero.Grounded && hero.Hearts == Hearts && hero.Coins == 0,
            $"The hero should start on the meadow's ground at x {StartX} with {Hearts} hearts and no coins: {hero}.");
    }

    // Up in front of the vine climbs it a pixel a frame and never sinks, and stops with the feet on its top.
    private void ClimbTheVine(Hero onVine)
    {
        Assert.True(onVine.Grounded && onVine.Y == GroundY && onVine.X + Body > VineLeft && onVine.X <= VineRight && !onVine.Climbing,
            $"The hero should stand on the ground in front of the vine: {onVine}.");
        var climb = new List<Hero> { onVine };
        var hero = onVine;
        while (hero.Y > LedgeTopY - Body && climb.Count < 200)
        {
            hero = Play("up");
            climb.Add(hero);
        }

        Assert.True(hero.Y == LedgeTopY - Body, $"Climbing never brought the feet to the vine's top at y {LedgeTopY}: {hero}.");
        Assert.True(climb.Skip(2).SkipLast(1).All(step => step.Climbing), $"The hero let go of the vine before its top: {climb.Skip(2).SkipLast(1).FirstOrDefault(step => !step.Climbing)}.");
        for (var index = 1; index < climb.Count; index++)
        {
            Assert.True(climb[index].Y <= climb[index - 1].Y && climb[index].Y >= climb[index - 1].Y - 1,
                $"Climbing is a pixel a frame up with no gravity, but the hero went from y {climb[index - 1].Y}: {climb[index]}.");
        }

        Assert.True(climb.Count <= onVine.Y - hero.Y + 8, $"The climb from y {onVine.Y} to y {hero.Y} took {climb.Count} frames: it stalls.");
        hero = PlayFor(10, "up")[^1];
        Assert.True(hero.Grounded && hero.Y == LedgeTopY - Body && !hero.Climbing, $"Out of the vine's top the hero should stand on it: {hero}.");
    }

    // Walks right over the spikes in the ground: they hurt once, cost a heart and bounce the hero.
    private void WalkOverTheSpikes()
    {
        var trace = new List<Hero> { Read() };
        while (trace.Count < 200 && trace[^1].X <= SpikesRight + 24)
        {
            trace.Add(Play("right"));
        }

        var hurt = trace.FindIndex(step => step.Hurts > 0);
        Assert.True(hurt > 0, $"Walking over the spikes should hurt the hero: {trace[^1]}.");
        var before = trace[hurt - 1];
        var now = trace[hurt];
        Assert.True(before.X + Body > SpikesLeft && before.X <= SpikesRight, $"The spikes should hurt only a hero on them: {before}, then {now}.");
        Assert.True(now.Hurts == 1 && now.Hearts == Hearts - 1, $"A hurt should cost one heart: {now}.");
        Assert.True(trace.Skip(hurt).Take(4).Any(step => step.Y < GroundY), $"A hurt should bounce the hero up: {now}.");
        var hero = PlayWhile(current => !current.Grounded, 120, "land after the hurt", "right");
        Assert.True(hero.Hurts == 1, $"Walking over the spikes once should hurt once: {hero}.");
    }

    // Walks the given way while the condition holds, holding the jump from a few pixels before the spikes
    // until well past them, so the hero jumps them; returns the jump's highest point.
    private Hero WalkJumpingTheSpikes(string way, Func<Hero, bool> condition)
    {
        var (from, to) = way == "left" ? (SpikesRight - Body + 24, SpikesLeft - 40) : (SpikesLeft - Body - 10, SpikesRight + 40);
        var hero = Read();
        var hurts = hero.Hurts;
        var jump = new List<Hero>();
        for (var index = 0; index < 400 && condition(hero); index++)
        {
            var jumping = way == "left" ? hero.X <= from && hero.X >= to : hero.X >= from && hero.X <= to;
            hero = jumping ? Play(way, machine.ButtonA) : Play(way);
            if (jumping)
            {
                jump.Add(hero);
            }
        }

        Assert.True(!condition(hero), $"The hero did not walk {way} past the spikes within 400 frames: {hero}.");
        hero = PlayWhile(current => !current.Grounded, 120, "land after jumping the spikes");
        Assert.True(jump.Count > 0 && jump.Any(step => !step.Grounded), $"The hero did not jump the spikes walking {way}: {hero}.");
        Assert.True(hero.Hurts == hurts, $"Jumping the spikes walking {way} should not hurt: {hero}.");
        return jump.MinBy(step => step.Y);
    }

    // Jumps onto the spring's block: it launches the hero once, far higher than a jump, onto the high ledge.
    private void BounceOnTheSpring(Hero jumpApex)
    {
        PlayFor(4, machine.ButtonA, "right");
        var hero = PlayWhile(current => current.X < SpringLeft - 2 && current.Launches == 0, 60, "jump over the spring's block", machine.ButtonA, "right");
        hero = PlayWhile(current => current.Launches == 0, 60, "land on the spring");
        Assert.True(hero.Launches == 1, $"Landing on the spring should launch the hero once: {hero}.");
        var flight = new List<Hero> { hero };
        while (flight.Count < 240 && !(flight[^1].Grounded && flight.Count > 4))
        {
            flight.Add(flight[^1].X < HighLedgeLeft + 8 ? Play("right") : Play());
        }

        var apex = flight.MinBy(step => step.Y);
        hero = flight[^1];
        Assert.True(apex.FeetY < LedgeTopY - 16 && apex.Y < jumpApex.Y - 32,
            $"The spring should launch the hero far higher than its jump, whose top was y {jumpApex.Y}: {apex}.");
        Assert.True(hero.Launches == 1, $"The spring launched the hero more than once: {hero}.");
        Assert.True(hero.Grounded && hero.FeetY == LedgeTopY && hero.X + Body > HighLedgeLeft && hero.X <= HighLedgeRight,
            $"After the launch the hero should land on the high ledge at y {LedgeTopY}: {hero}.");
    }

    // Up in front of a door: its world becomes active with the hero standing at the door's entry, and shows.
    private void GoThroughTheDoor(int target, int entryX)
    {
        Play("up");
        Play("up");
        for (var index = 0; index < ActivationFrames && machine.ActiveWorld != target; index++)
        {
            Play();
        }

        Assert.True(machine.ActiveWorld == target, $"Up at the door did not activate scene {target}: scene {machine.ActiveWorld} is active.");
        for (var index = 0; index < ActivationFrames && !machine.DisplayOn; index++)
        {
            Play();
        }

        Assert.True(machine.DisplayOn, $"World {target} never showed after its activation.");
        var hero = PlayFor(10)[^1];
        Assert.True(machine.ActiveWorld == target, $"World {target} did not stay active.");
        Assert.True(hero.X == entryX && hero.Y == GroundY && hero.Grounded && hero.VelocityY == 0,
            $"In scene {target} the hero should stand still on the ground at the door's entry x {entryX}: {hero}.");
    }

    // The four 8x8 tiles of an authored 16x16 cell.
    private int[] Cell(int column, int row) =>
        [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
         machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];

    private void AssertCell(string what, int column, int row, int[] expected, string when)
    {
        var shown = Cell(column, row);
        Assert.True(shown.SequenceEqual(expected), $"The {what} at column {column}, row {row} shows tiles {string.Join(", ", shown)} {when}, not the {what}'s {string.Join(", ", expected)}.");
    }

    private void AssertSky(int column, int row, int sky, string when)
    {
        var shown = Cell(column, row);
        Assert.True(shown.All(tile => tile == sky), $"The coin at column {column}, row {row} shows tiles {string.Join(", ", shown)} {when}, not the sky's {sky}.");
    }

    // One frame, then the hero's sprite where the hero is, once the world has shown and the hero has
    // neither blinked nor jumped to a door's entry for a few steps: the picture may show a step or two before.
    private void Step(string what)
    {
        frame++;
        machine.Frame($"frame {frame} ({what})");
        // A door moves the hero to the other world's entry a few frames before that world shows.
        var heroX = machine.Word("game.hero.body.x");
        var moved = Math.Abs(heroX - lastHeroX) > SpriteSlack;
        lastHeroX = heroX;
        steady = machine.DisplayOn && machine.ActiveWorld != 0 && machine.Byte("game.spikes.cooldown") == 0 && !moved ? steady + 1 : 0;
        if (steady > SpriteLag)
        {
            var camera = machine.ShownCamera();
            var x = heroX - camera.X;
            var y = machine.Word("game.hero.body.y") - camera.Y;
            var sprites = machine.Sprites();
            Assert.True(sprites.Any(piece => Math.Abs(piece.X - x) <= SpriteSlack && Math.Abs(piece.Y - y) <= SpriteSlack),
                $"Frame {frame} ({what}) in scene {machine.ActiveWorld} shows no sprite near the hero at screen x {x}, y {y}: {string.Join(", ", sprites.Take(8))}.");
        }
    }

    private Hero Play(params string[] held)
    {
        machine.Held.Clear();
        foreach (var button in held)
        {
            machine.Held.Add(button);
        }

        Step(string.Join("+", held) is { Length: > 0 } buttons ? buttons : "idle");
        return Read();
    }

    private List<Hero> PlayFor(int frames, params string[] held)
    {
        var trace = new List<Hero>();
        for (var index = 0; index < frames; index++)
        {
            trace.Add(Play(held));
        }

        return trace;
    }

    // Plays frames while the condition holds, and fails if it still holds after the limit.
    private Hero PlayWhile(Func<Hero, bool> condition, int limit, string what, params string[] held)
    {
        var hero = Read();
        for (var index = 0; index < limit && condition(hero); index++)
        {
            hero = Play(held);
        }

        Assert.True(!condition(hero), $"The hero did not {what} within {limit} frames: {hero}.");
        return hero;
    }

    private Hero Read() => new(
        frame,
        machine.Word("game.hero.body.x"),
        machine.Word("game.hero.body.y"),
        machine.Word("game.hero.body.velocityY"),
        machine.Byte("game.hero.body.grounded") != 0,
        machine.Byte("game.climb.climbing") != 0,
        machine.Byte("game.hearts"),
        machine.Byte("game.hurts"),
        machine.Byte("game.launches"),
        machine.Byte("game.coins"));
}
