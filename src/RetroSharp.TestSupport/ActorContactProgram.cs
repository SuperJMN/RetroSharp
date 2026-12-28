namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;

// A program that asks the Portable2D contact queries about actors whose hit boxes it places, and
// counts every answer that disagrees with the overlap rule computed here: two boxes touch when they
// overlap by at least one pixel on both axes, an edge that only meets touches nothing, positions are
// signed, and an inactive slot touches nothing. The actors draw from another origin than their hit
// box, so a query that read X() and Y() instead of the box would answer otherwise, and an enemy's
// box is wider than it is tall, so one that swapped width and height would too.
internal static class ActorContactProgram
{
    private const int ShotSize = 8;
    private const int EnemyWidth = 16;
    private const int EnemyHeight = 12;

    private const string Declarations = """
                                        struct Shot : IActor, IHitBox
                                        {
                                            bool on;
                                            i16 x;
                                            i16 y;
                                            pure bool IsActive() => on;
                                            pure i16 X() => x - 40;
                                            pure i16 Y() => y + 40;
                                            pure i16 HitLeft() => x;
                                            pure i16 HitTop() => y;
                                            pure i16 HitWidth() => 8;
                                            pure i16 HitHeight() => 8;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Enemy : IActor, IHitBox
                                        {
                                            bool on;
                                            i16 x;
                                            i16 y;
                                            pure bool IsActive() => on;
                                            pure i16 X() => x + 40;
                                            pure i16 Y() => y - 40;
                                            pure i16 HitLeft() => x;
                                            pure i16 HitTop() => y;
                                            pure i16 HitWidth() => 16;
                                            pure i16 HitHeight() => 12;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Arena
                                        {
                                            ActorSlots<Shot, 2> shots;
                                            ActorSlots<Enemy, 3> enemies;
                                        }
                                        """;

    internal static string Source() => $$"""
        import RetroSharp.Portable2D;

        {{Declarations}}

        void Main() {
            u8 failures = 0;
            u8 lastFailure = 0;
            u8 done = 0;
            u8 r = 0;
            u8 slot = 0;
            u8 other = 0;
            Arena arena;
            {{Checks()}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // A query, and the statement it stands for written out with the actors' fields: they cost the same. A box
    // coordinate of a slot chosen at run time is read once, into a local, where the overlap rule first needs it, and
    // one of a constant slot or a variable is read in place at each use (#3938).
    internal static Xunit.TheoryData<string, string> SizeComparisons => new()
    {
        {
            "if (Contact.SlotTouchesBox(arena.enemies, 1, left, top, 10, 6)) { r += 1; }",
            "if (arena.enemies.slots[1].on && arena.enemies.slots[1].x < left + 10 && arena.enemies.slots[1].x + 16 > left && " +
            "arena.enemies.slots[1].y < top + 6 && arena.enemies.slots[1].y + 12 > top) { r += 1; }"
        },
        {
            "if (Contact.SlotsTouch(arena.shots, 0, arena.enemies, other)) { r += 1; }",
            "if (arena.shots.slots[0].on && arena.enemies.slots[other].on) { " +
            "i16 otherLeft = arena.enemies.slots[other].x; " +
            "if (arena.shots.slots[0].x < otherLeft + 16 && arena.shots.slots[0].x + 8 > otherLeft) { " +
            "i16 otherTop = arena.enemies.slots[other].y; " +
            "if (arena.shots.slots[0].y < otherTop + 12 && arena.shots.slots[0].y + 8 > otherTop) { r += 1; } } }"
        },
        {
            "if (Contact.SlotsTouch(arena.enemies, slot, arena.enemies, other)) { r += 1; }",
            "if (arena.enemies.slots[slot].on && arena.enemies.slots[other].on) { " +
            "i16 ownLeft = arena.enemies.slots[slot].x; i16 otherLeft = arena.enemies.slots[other].x; " +
            "if (ownLeft < otherLeft + 16 && ownLeft + 16 > otherLeft) { " +
            "i16 ownTop = arena.enemies.slots[slot].y; i16 otherTop = arena.enemies.slots[other].y; " +
            "if (ownTop < otherTop + 12 && ownTop + 12 > otherTop) { r += 1; } } }"
        },
    };

    internal static string SizeProgram(string statement) => $$"""
        import RetroSharp.Portable2D;

        {{Declarations}}

        void Main() {
            u8 r = 0;
            u8 slot = 1;
            u8 other = 2;
            i16 left = -24;
            i16 top = 30;
            Arena arena;
            arena.enemies.slots[1].on = true;
            {{statement}}
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private static bool Overlap(int left, int top, int width, int height, int otherLeft, int otherTop, int otherWidth, int otherHeight) =>
        left < otherLeft + otherWidth && left + width > otherLeft && top < otherTop + otherHeight && top + height > otherTop;

    private static string Checks()
    {
        var builder = new StringBuilder();
        var check = 0;
        void Check(string setup, string condition, bool expected)
        {
            builder.AppendLine(setup);
            builder.AppendLine(CultureInfo.InvariantCulture, $"if ({condition}) {{ r = 1; }} else {{ r = 0; }}");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {(expected ? 1 : 0)}) {{ failures += 1; lastFailure = {++check}; }}");
        }

        string Place(string pool, int index, bool on, int x, int y) =>
            $"arena.{pool}.slots[{index}].on = {(on ? "true" : "false")}; arena.{pool}.slots[{index}].x = {x}; arena.{pool}.slots[{index}].y = {y};";

        // An enemy against a box: meeting at an edge, overlapping by one pixel, each side, on both
        // axes, left of and above the origin; through a constant slot and a run-time one.
        const int boxLeft = -24, boxTop = -300, boxWidth = 10, boxHeight = 6;
        var offsets = new[] { -EnemyWidth - 1, -EnemyWidth, -EnemyWidth + 1, 0, boxWidth - 1, boxWidth, boxWidth + 1 };
        foreach (var dx in offsets)
        {
            foreach (var dy in new[] { -EnemyHeight, -EnemyHeight + 1, boxHeight - 1, boxHeight })
            {
                var (x, y) = (boxLeft + dx, boxTop + dy);
                var expected = Overlap(x, y, EnemyWidth, EnemyHeight, boxLeft, boxTop, boxWidth, boxHeight);
                var box = $"{boxLeft}, {boxTop}, {boxWidth}, {boxHeight}";
                Check(Place("enemies", 1, true, x, y), $"Contact.SlotTouchesBox(arena.enemies, 1, {box})", expected);
                Check($"{Place("enemies", 2, true, x, y)} slot = 2;", $"Contact.SlotTouchesBox(arena.enemies, slot, {box})", expected);
                Check(Place("enemies", 2, false, x, y), $"Contact.SlotTouchesBox(arena.enemies, slot, {box})", false);
                Check(string.Empty, $"Contact.BoxesOverlap({x}, {y}, {EnemyWidth}, {EnemyHeight}, {box})", expected);
            }
        }

        // A shot against an enemy of the other pool, a smaller box against a larger one.
        const int enemyLeft = 100, enemyTop = -8;
        foreach (var (dx, dy) in new[] { (-ShotSize, 0), (-ShotSize + 1, 0), (EnemyWidth - 1, 4), (EnemyWidth, 4), (4, -ShotSize), (4, -ShotSize + 1), (4, EnemyHeight - 1), (4, EnemyHeight) })
        {
            var (x, y) = (enemyLeft + dx, enemyTop + dy);
            var expected = Overlap(x, y, ShotSize, ShotSize, enemyLeft, enemyTop, EnemyWidth, EnemyHeight);
            var setup = $"{Place("shots", 0, true, x, y)} {Place("enemies", 0, true, enemyLeft, enemyTop)}";
            Check(setup, "Contact.SlotsTouch(arena.shots, 0, arena.enemies, 0)", expected);
            Check($"{setup} slot = 0; other = 0;", "Contact.SlotsTouch(arena.shots, slot, arena.enemies, other)", expected);
            Check($"{setup} arena.shots.slots[0].on = false;", "Contact.SlotsTouch(arena.shots, 0, arena.enemies, 0)", false);
            Check($"{setup} arena.enemies.slots[0].on = false;", "Contact.SlotsTouch(arena.shots, 0, arena.enemies, 0)", false);
        }

        // Two enemies of the same pool, as a pair.
        foreach (var (dx, dy) in new[] { (-EnemyWidth, 3), (-EnemyWidth + 1, 3), (EnemyWidth - 1, -3), (EnemyWidth, -3), (2, EnemyHeight), (2, -EnemyHeight + 1), (-EnemyHeight, 2), (2, EnemyWidth - 1) })
        {
            var (x, y) = (-60 + dx, 20 + dy);
            var expected = Overlap(-60, 20, EnemyWidth, EnemyHeight, x, y, EnemyWidth, EnemyHeight);
            var setup = $"{Place("enemies", 0, true, -60, 20)} {Place("enemies", 2, true, x, y)} slot = 0; other = 2;";
            Check(setup, "Contact.SlotsTouch(arena.enemies, slot, arena.enemies, other)", expected);
            Check(setup, "Contact.SlotsTouch(arena.enemies, 2, arena.enemies, 0)", expected);
            Check($"{setup} arena.enemies.slots[2].on = false;", "Contact.SlotsTouch(arena.enemies, slot, arena.enemies, other)", false);
        }

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }
}
