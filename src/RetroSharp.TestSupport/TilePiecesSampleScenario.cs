namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// One target playing samples/tile-pieces for <see cref="TilePiecesSampleScenario"/>: it reads the sample's
/// variables by the names its build report gives them and plays one displayed frame with buttons held.
/// </summary>
internal interface ITilePiecesPlay
{
    /// <summary>A byte variable, unsigned.</summary>
    int Byte(string variable);

    /// <summary>A word variable, sign-extended.</summary>
    int Word(string variable);

    /// <summary>
    /// Plays one displayed frame holding these buttons, by their lower-case portable names (<c>left</c>,
    /// <c>up</c>, <c>a</c>). The target checks that the game never resets and writes video memory only when
    /// the hardware allows it, after each frame or at the end of the run.
    /// </summary>
    void Frame(IReadOnlyCollection<string> held);
}

/// <summary>
/// What a player sees of samples/tile-pieces on any target, played with held buttons from its start on the
/// ground between the vine and the spring. The game declares the tile kinds Vine, Spring and Spikes and
/// calls the RetroSharp.Kinematics tile pieces from their handlers: Up on the vine climbs it one pixel a
/// frame with no gravity, out at its top onto the ledge beside it, and a jump lets go of it; the spring
/// launches the hero above a ledge no jump reaches; the spikes hurt only from above, a heart at a time
/// and not again for 60 frames, and the game sends the hero back to the start after the last heart.
/// Inputs follow what the hero does rather than fixed frames, so a frame of input lag changes nothing.
/// </summary>
internal sealed class TilePiecesSampleScenario(ITilePiecesPlay play)
{
    /// <summary>The idle frames while the game starts.</summary>
    public const int StartFrames = 60;

    // main.rcs: the start, the hearts, the spikes' cooldown.
    private const int StartX = 152;
    private const int GroundY = 208;
    private const int Hearts = 3;
    private const int Cooldown = 60;

    // level.tmj, in world pixels: the vine fills columns 8..9 from row 16, its top tile, to the ground;
    // the one-way ledge beside its top spans columns 10..17 of row 16; the spikes block sits on the ground
    // in columns 2..3 and the spring block in columns 23..24; the high one-way ledge spans columns 27..36
    // of row 18.
    private const int VineLeft = 64;
    private const int VineRight = 79;
    private const int VineTopY = 128;
    private const int LedgeRight = 143;
    private const int SpikesRight = 31;
    private const int SpikesTopY = 216;
    private const int SpringLeft = 184;
    private const int SpringRight = 199;
    private const int HighLedgeLeft = 216;
    private const int HighLedgeRight = 295;
    private const int HighLedgeTopY = 144;
    private const int Body = 16;

    private int frame;

    private readonly record struct Hero(int Frame, int X, int Y, int VelocityY, bool Grounded, bool Climbing, int Hearts, int Hurts, int Launches)
    {
        public int FeetY => Y + Body;

        public override string ToString() =>
            $"frame {Frame}: x {X}, y {Y}, velocity y {VelocityY}, {(Grounded ? "grounded" : "airborne")}{(Climbing ? ", climbing" : "")}, hearts {Hearts}, hurts {Hurts}, launches {Launches}";
    }

    /// <summary>
    /// Up on the vine climbs it a pixel a frame and never sinks, stops with the feet on the vine's top
    /// tile and stands there with Up still held, and Right walks on along the ledge beside it, which no
    /// jump reaches.
    /// </summary>
    public void ClimbsTheVineToTheLedgeWithoutGravity()
    {
        Boot();
        var onVine = WalkOntoTheVine();
        var climb = new List<Hero> { onVine };
        var hero = onVine;
        while (hero.Y > VineTopY - Body && climb.Count < 200)
        {
            hero = Play("up");
            climb.Add(hero);
        }

        Assert.True(hero.Y == VineTopY - Body, $"Climbing never brought the feet to the vine's top at y {VineTopY}: {hero}.");
        Assert.True(climb.Skip(2).SkipLast(1).All(step => step.Climbing), $"The hero let go of the vine before its top: {climb.Skip(2).SkipLast(1).FirstOrDefault(step => !step.Climbing)}.");
        for (var index = 1; index < climb.Count; index++)
        {
            Assert.True(climb[index].Y <= climb[index - 1].Y, $"Climbing, the hero sank from y {climb[index - 1].Y}: gravity pulled it, {climb[index]}.");
            Assert.True(climb[index].Y >= climb[index - 1].Y - 1, $"Climbing is a pixel a frame, but the hero rose from y {climb[index - 1].Y}: {climb[index]}.");
        }

        Assert.True(climb.Count <= onVine.Y - hero.Y + 8,
            $"Climbing is a pixel a frame, but the climb from y {onVine.Y} to y {hero.Y} took {climb.Count} frames: it stalls.");

        for (var index = 0; index < 30; index++)
        {
            var standing = Play("up");
            Assert.True(standing.Y == VineTopY - Body && !standing.Climbing,
                $"Out of the vine's top with Up still held, the hero should stand on it, but {standing}.");
        }

        foreach (var walking in PlayFor(30, "right"))
        {
            Assert.True(walking.Y == VineTopY - Body, $"The ledge beside the vine's top should carry the hero: {walking}.");
        }

        hero = Read();
        Assert.True(hero.Grounded && hero.X > VineRight && hero.X + Body <= LedgeRight + 1,
            $"Right should walk the hero off the vine's top along the ledge: {hero}.");
    }

    /// <summary>
    /// Halfway up the vine the hero hangs still with nothing held, and a jump lets go of the vine: it rises,
    /// then gravity pulls it down to the ground, and it does not catch the vine again.
    /// </summary>
    public void JumpingOffTheVineLetsGo()
    {
        Boot();
        var onVine = WalkOntoTheVine();
        var hero = onVine;
        for (var index = 0; index < 48; index++)
        {
            hero = Play("up");
        }

        Assert.True(hero.Climbing && hero.Y < onVine.Y - 32, $"Holding Up should climb the vine: {hero}.");

        // The game reads the pad once a frame, so Up may still move the hero on the frame it is let go.
        PlayFor(2);
        var hanging = Read();
        for (var index = 0; index < 30; index++)
        {
            hero = Play();
            Assert.True(hero.Climbing && hero.Y == hanging.Y, $"On the vine with nothing held the hero should hang still at y {hanging.Y}, but {hero}.");
        }

        var jump = new List<Hero>();
        for (var index = 0; index < 8; index++)
        {
            jump.Add(Play("a", "right"));
        }

        hero = jump[^1];
        while (!hero.Grounded && jump.Count < 200)
        {
            hero = Play("right");
            jump.Add(hero);
        }

        Assert.True(jump.Any(step => !step.Climbing && step.Y < hanging.Y), $"The jump should carry the hero up off the vine from y {hanging.Y}: {jump[^1]}.");
        Assert.True(jump.Any(step => step.VelocityY > 0), "After the jump gravity should pull the hero down.");
        Assert.True(jump.All(step => step.Frame <= jump[0].Frame + 2 || !step.Climbing), $"The hero caught the vine again: {jump.FirstOrDefault(step => step.Frame > jump[0].Frame + 2 && step.Climbing)}.");
        Assert.True(hero.Grounded && hero.Y == GroundY, $"The hero should land on the ground after jumping off the vine: {hero}.");
    }

    /// <summary>
    /// A held jump from the ground does not bring the feet up to the high ledge; landing on the spring
    /// launches the hero once, high above it, and Right then lands it on the ledge.
    /// </summary>
    public void TheSpringLaunchesHigherThanAJump()
    {
        Boot();
        var jumpApex = Apex(PlayFor(50, "a"));
        var hero = PlayWhile(current => !current.Grounded, 60, "land after the jump");
        Assert.True(hero.Y == GroundY, $"The jump should land back on the ground: {hero}.");
        Assert.True(jumpApex.FeetY > HighLedgeTopY,
            $"A held jump should not reach the high ledge at y {HighLedgeTopY}, which the spring is for, but its feet rose to y {jumpApex.FeetY}.");
        Assert.Equal(0, hero.Launches);

        hero = PlayWhile(current => current.X < SpringLeft - Body, 120, "walk up to the spring block", "right");
        PlayFor(4, "a", "right");
        hero = PlayWhile(current => current.X < SpringLeft && current.Launches == 0, 60, "jump over the spring block", "a", "right");
        hero = PlayWhile(current => current.Launches == 0, 60, "land on the spring");
        Assert.True(hero.Launches == 1, $"Landing on the spring should launch the hero once: {hero}.");
        Assert.True(hero.X + Body > SpringLeft && hero.X <= SpringRight, $"The spring should launch the hero only from above it: {hero}.");

        var flight = new List<Hero> { hero };
        while (flight.Count < 240 && !(flight[^1].Grounded && flight.Count > 4))
        {
            flight.Add(Play("right"));
        }

        var springApex = Apex(flight);
        hero = flight[^1];
        Assert.True(springApex.FeetY < HighLedgeTopY - 16 && springApex.Y < jumpApex.Y - 32,
            $"The spring should launch the hero far higher than its jump, whose top was y {jumpApex.Y}: {springApex}.");
        Assert.True(hero.Launches == 1, $"The spring launched the hero more than once: {hero}.");
        Assert.True(hero.Grounded && hero.FeetY == HighLedgeTopY && hero.X + Body > HighLedgeLeft && hero.X <= HighLedgeRight,
            $"After the launch the hero should land on the high ledge at y {HighLedgeTopY}: {hero}.");
    }

    /// <summary>
    /// Pushing against the side of the spikes, or jumping up beside them, costs nothing; landing on them
    /// costs a heart and a bounce,
    /// and staying on them costs another heart only every 60 frames; after the last heart the game sends
    /// the hero back to the start with full hearts.
    /// </summary>
    public void SpikesHurtFromAboveOncePerCooldown()
    {
        Boot();
        var hero = PlayWhile(current => current.X > SpikesRight + 1, 200, "walk left up to the spikes", "left");
        foreach (var pushing in PlayFor(40, "left"))
        {
            Assert.True(pushing.X == SpikesRight + 1 && pushing.Hurts == 0 && pushing.Hearts == Hearts,
                $"Pushing against the side of the spikes should stop the hero beside them and cost nothing: {pushing}.");
        }

        // A jump straight up beside the spikes brings their side level with the feet: still harmless.
        var beside = PlayFor(4, "a");
        beside.AddRange(PlayFor(80));
        Assert.True(beside.Any(step => step.FeetY < SpikesTopY) && beside[^1].Grounded,
            $"The hero should jump up beside the spikes and land again: {beside[^1]}.");
        Assert.True(beside.All(step => step.Hurts == 0 && step.X == SpikesRight + 1),
            $"Jumping up beside the spikes should cost nothing: {beside.FirstOrDefault(step => step.Hurts != 0)}.");

        // Jump left onto the spikes, let go of Left above them, and stay on them with nothing held.
        var bouncing = new List<Hero> { Read() };
        bouncing.AddRange(PlayFor(4, "a", "left"));
        while (bouncing[^1].X > SpikesRight - 12 && bouncing[^1].Hurts == 0 && bouncing.Count < 60)
        {
            bouncing.Add(Play("a", "left"));
        }

        while (bouncing.Count < 400 && bouncing[^1].Hurts < Hearts)
        {
            bouncing.Add(Play());
        }

        var hurtFrames = new List<int>();
        for (var index = 1; index < bouncing.Count; index++)
        {
            var before = bouncing[index - 1];
            var now = bouncing[index];
            if (now.Hurts == before.Hurts)
            {
                continue;
            }

            Assert.True(now.Hurts == before.Hurts + 1, $"The spikes hurt more than once in a frame: {now}.");
            Assert.True(before.X <= SpikesRight && before.FeetY <= SpikesTopY,
                $"The spikes should hurt only a hero on top of them: {before}, then {now}.");
            hurtFrames.Add(now.Frame);
            if (now.Hurts < Hearts)
            {
                Assert.True(now.Hearts == Hearts - now.Hurts, $"Each hurt should cost one heart: {now}.");
                Assert.True(now.VelocityY < 0 || bouncing.Skip(index).Take(3).Any(step => step.Y < now.Y), $"A hurt should bounce the hero up: {now}.");
            }
        }

        Assert.True(hurtFrames.Count == Hearts, $"Staying on the spikes should cost all {Hearts} hearts, but they hurt {hurtFrames.Count} times: {bouncing[^1]}.");
        for (var index = 1; index < hurtFrames.Count; index++)
        {
            var gap = hurtFrames[index] - hurtFrames[index - 1];
            Assert.True(gap is >= Cooldown and <= Cooldown + 40,
                $"The spikes should hurt again only once their {Cooldown}-frame cooldown ends, and then soon, but hurts came {gap} frames apart (frames {string.Join(", ", hurtFrames)}).");
        }

        hero = PlayFor(4)[^1];
        Assert.True(hero.Hearts == Hearts && hero.X == StartX && hero.Y >= GroundY - 4,
            $"After the last heart the game should send the hero back to the start with {Hearts} hearts: {hero}.");
    }

    private void Boot()
    {
        for (var index = 0; index < StartFrames; index++)
        {
            Play();
        }

        var hero = Read();
        Assert.True(hero.X == StartX && hero.Y == GroundY && hero.Grounded && hero.Hearts == Hearts,
            $"The hero should start on the ground at x {StartX} with {Hearts} hearts: {hero}.");
    }

    // Walks left until the hero stands in front of the vine, and lets it come to rest there.
    private Hero WalkOntoTheVine()
    {
        PlayWhile(current => current.X > VineLeft + 4, 200, "walk left to the vine", "left");
        var hero = PlayFor(20)[^1];
        Assert.True(hero.Grounded && hero.Y == GroundY && hero.X + Body > VineLeft && hero.X <= VineRight && !hero.Climbing,
            $"The hero should stand on the ground in front of the vine: {hero}.");
        return hero;
    }

    private static Hero Apex(IEnumerable<Hero> trace) => trace.MinBy(step => step.Y);

    private Hero Play(params string[] held)
    {
        play.Frame(held);
        frame++;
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
        play.Word("game.player.x"),
        play.Word("game.player.y"),
        play.Word("game.player.velocityY"),
        play.Byte("game.player.grounded") != 0,
        play.Byte("game.climb.climbing") != 0,
        play.Byte("game.hearts"),
        play.Byte("game.hurts"),
        play.Byte("game.launches"));
}
