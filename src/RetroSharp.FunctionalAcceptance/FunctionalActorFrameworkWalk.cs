namespace RetroSharp.FunctionalAcceptance;

/// <summary>
/// One slot of <c>samples/actor-framework</c>'s pool after a frame: whether it holds a live enemy,
/// which case of the sample's <c>Enemy</c> union it holds, its world X, its health, and its tile
/// contact (its <c>state</c>: 1 while its box overlaps the ground).
/// </summary>
public sealed record FunctionalActorFrameworkSlot(bool Live, FunctionalActorFrameworkKind Kind, int X, int Health, int Contact = 1);

/// <summary>The cases of the sample's <c>union Enemy(Crawler, Bat, Drake)</c>, in tag order.</summary>
public enum FunctionalActorFrameworkKind
{
    Crawler,
    Bat,
    Drake,
}

/// <summary>
/// What happens to the three enemies of <c>samples/actor-framework</c> while the camera scrolls right
/// and back, read from the pool after each frame, as the scenario's signals name it: the Crawler comes
/// back with its authored fields and never comes back while its origin stays in view, it walks 1 px on
/// every frame it stays in its slot, the Crawler and the Bat touch the ground row within the scene, the game defeats the
/// Bat, which is still there when the camera reaches X 184 and gone at 185, and the Drake is disabled
/// as it comes in. Every target reads its slots its own way and reports them here.
/// </summary>
public sealed class FunctionalActorFrameworkWalk
{
    // The Bat's world X is 168: the window keeps it while its X is at most 16 px left of the camera.
    private const int LastCameraXKeepingTheBat = 184;

    private int? previousCameraX;
    private int? previousCrawlerX;
    private int? liveCrawlerX;
    private bool returning;
    private bool crawlerImmediateRespawn;
    private bool crawlerStepped;
    private bool crawlerMissedAStep;
    private bool groundMissed;
    private bool batDefeated;
    private bool batRetainedAtMargin;
    private bool batDroppedOutsideMargin;
    private bool drakeDisabled;
    private int authoredCrawlers;
    private int activeBats;
    private int activeDrakes;

    /// <summary>
    /// Records a frame: the camera X the game set, its slots, and the sample's own count of Crawlers
    /// that came in holding every field Tiled authored, which only it can see before their first step.
    /// </summary>
    public void Update(int cameraX, IReadOnlyList<FunctionalActorFrameworkSlot> slots, int authoredCrawlerCount)
    {
        returning |= previousCameraX is { } previous && cameraX < previous;
        previousCameraX = cameraX;
        authoredCrawlers = authoredCrawlerCount;
        var live = slots.Where(slot => slot.Live).ToArray();
        activeBats = live.Count(slot => slot.Kind == FunctionalActorFrameworkKind.Bat);
        activeDrakes = live.Count(slot => slot.Kind == FunctionalActorFrameworkKind.Drake);
        int? crawlerX = null;
        foreach (var crawler in live.Where(slot => slot.Kind == FunctionalActorFrameworkKind.Crawler))
        {
            // The Crawler walks left: an X greater than the last one seen means it came in again.
            crawlerImmediateRespawn |= !returning && previousCrawlerX is { } before && crawler.X > before;
            previousCrawlerX = crawler.X;
            crawlerX = crawler.X;
        }

        // While it stays in its slot from one frame to the next, the Crawler takes one 1 px step.
        if (crawlerX is { } now && liveCrawlerX is { } last && Math.Abs(now - last) <= 1)
        {
            crawlerStepped = true;
            crawlerMissedAStep |= now == last;
        }

        liveCrawlerX = crawlerX;
        // The Crawler and the Bat stand on the ground row from their first step on, wherever their
        // 8 px box overlaps the scene's columns; the Drake never takes one. The Crawler walks off the
        // scene's left edge while the window still shows its origin, and keeps its slot there.
        groundMissed |= live.Any(slot => slot.Kind != FunctionalActorFrameworkKind.Drake && slot.Contact != 1 && slot.X > -8);

        batDefeated |= live.Any(slot => slot.Kind == FunctionalActorFrameworkKind.Bat && slot.Health == 0);
        // Only on the way right: on the way back the defeated Bat is gone for good.
        batRetainedAtMargin |= !returning && cameraX == LastCameraXKeepingTheBat && activeBats != 0;
        batDroppedOutsideMargin |= !returning && cameraX == LastCameraXKeepingTheBat + 1 && activeBats == 0;
        // A disabled Drake leaves its case in the slot, not live, until the slot holds another enemy.
        drakeDisabled |= slots.Any(slot => !slot.Live && slot.Kind == FunctionalActorFrameworkKind.Drake);
    }

    /// <summary>The scenario's signals of the walk so far; each flag is 1 once it happened.</summary>
    public IReadOnlyDictionary<string, long> Signals => new Dictionary<string, long>(StringComparer.Ordinal)
    {
        // 1 at the start, and 2 once the camera brought the Crawler back afresh.
        ["crawlerRestored"] = authoredCrawlers >= 2 ? 1 : 0,
        ["crawlerImmediateRespawn"] = crawlerImmediateRespawn ? 1 : 0,
        ["crawlerPaced"] = crawlerStepped && !crawlerMissedAStep ? 1 : 0,
        ["enemiesOnGround"] = groundMissed ? 0 : 1,
        ["batDefeated"] = batDefeated ? 1 : 0,
        ["batRetainedAtMargin"] = batRetainedAtMargin ? 1 : 0,
        ["batDroppedOutsideMargin"] = batDroppedOutsideMargin ? 1 : 0,
        ["drakeDisabled"] = drakeDisabled ? 1 : 0,
        ["activeBatCount"] = activeBats,
        ["activeDrakeCount"] = activeDrakes,
    };
}
