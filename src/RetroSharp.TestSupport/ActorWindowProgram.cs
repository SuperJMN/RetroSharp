namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;

// A program that asks ActorSlots.InWindow about actors it places around a camera window and frees
// slots with pool.Retire, and counts every answer or slot that disagrees with the rules: an actor is
// in the window from cameraX - margin to cameraX + Viewport.Width + margin, both included, also
// where those bounds pass the ends of the i16 range; and a retired slot holds its type's zero value,
// which is not active, while the other slots keep theirs. Positions are written from Viewport.Width,
// so the program means the same on every target.
internal static class ActorWindowProgram
{
    private const string Declarations = """
                                        enum Mode { Idle, Walking }

                                        struct Motion
                                        {
                                            i16 vx;
                                            u8 ticks;
                                        }

                                        struct Walker : IActor
                                        {
                                            bool on;
                                            i16 x;
                                            i16 y;
                                            u8 hp;
                                            Mode mode;
                                            Motion motion;
                                            pure bool IsActive() => on;
                                            pure i16 X() => x;
                                            pure i16 Y() => y;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Bat : IActor
                                        {
                                            bool on;
                                            i16 x;
                                            u8 wing;
                                            pure bool IsActive() => on;
                                            pure i16 X() => x;
                                            pure i16 Y() => 0;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Hopper : IActor
                                        {
                                            bool on;
                                            i16 x;
                                            i8 jump;
                                            pure bool IsActive() => on;
                                            pure i16 X() => x;
                                            pure i16 Y() => 0;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        union Flyer(Bat, Hopper) : IActor;

                                        struct Arena
                                        {
                                            ActorSlots<Walker, 3> walkers;
                                            ActorSlots<Flyer, 2> flyers;
                                        }

                                        inline pure u8 KindOf(Flyer actor) => actor switch { Bat bat => 1, Hopper hopper => 2 };
                                        inline pure u8 WingOf(Flyer actor) => actor switch { Bat bat => bat.wing, Hopper hopper => 0 };

                                        // A pool named by a parameter retires as one named by its field.
                                        inline void RetireThrough(ref ActorSlots<Walker, 3> pool, u8 slot) { pool.Retire(slot); }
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
            i16 camera = 0;
            i16 margin = 0;
            Arena arena;
            {{WindowChecks()}}
            {{RetireChecks()}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // The camera, the margin and the actor's X, as source expressions, and whether it is in the window.
    private static readonly (string Camera, int Margin, string X, bool Expected)[] WindowCases =
    [
        // Each bound, inside and one pixel past it.
        ("100", 32, "67", false),
        ("100", 32, "68", true),
        ("100", 32, "140", true),
        ("100", 32, "100 + Viewport.Width + 32", true),
        ("100", 32, "100 + Viewport.Width + 33", false),
        // No margin, left of the world's origin.
        ("-20", 0, "-21", false),
        ("-20", 0, "-20", true),
        ("-20", 0, "-20 + Viewport.Width", true),
        ("-20", 0, "-19 + Viewport.Width", false),
        // A wide margin.
        ("0", 1000, "-1001", false),
        ("0", 1000, "-1000", true),
        ("0", 1000, "Viewport.Width + 1000", true),
        ("0", 1000, "Viewport.Width + 1001", false),
        // The window's right bound passes 32767, where cameraX + Viewport.Width + margin wraps.
        ("32757 - Viewport.Width", 32, "32767", true),
        ("32757 - Viewport.Width", 32, "32725 - Viewport.Width", true),
        ("32757 - Viewport.Width", 32, "32724 - Viewport.Width", false),
        // The window's left bound passes -32768, where cameraX - margin wraps.
        ("-32758", 32, "-32768", true),
        ("-32758", 32, "-32758 + Viewport.Width + 32", true),
        ("-32758", 32, "-32758 + Viewport.Width + 33", false),
    ];

    private static string WindowChecks()
    {
        var builder = new StringBuilder();
        var check = 0;
        foreach (var (camera, margin, x, expected) in WindowCases)
        {
            var answer = expected ? 1 : 0;
            // A constant slot, camera and margin, then run-time ones. Slot 2 lies outside every
            // window, so a query that read another slot than the one it names would answer otherwise.
            builder.AppendLine(CultureInfo.InvariantCulture, $"arena.walkers.slots[1].x = {x}; arena.walkers.slots[2].x = 5000;");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (arena.walkers.InWindow(1, {camera}, {margin})) {{ r = 1; }} else {{ r = 0; }}");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {answer}) {{ failures += 1; lastFailure = {++check}; }}");
            builder.AppendLine(CultureInfo.InvariantCulture, $"slot = 1; camera = {camera}; margin = {margin};");
            builder.AppendLine("if (arena.walkers.InWindow(slot, camera, margin)) { r = 1; } else { r = 0; }");
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (r != {answer}) {{ failures += 1; lastFailure = {++check}; }}");
        }

        return builder.ToString();
    }

    private static string RetireChecks()
    {
        var builder = new StringBuilder();
        var check = 100;
        void Expect(string condition) =>
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (!({condition})) {{ failures += 1; lastFailure = {++check}; }}");

        void Fill(int index) => builder.AppendLine(CultureInfo.InvariantCulture,
            $"arena.walkers.slots[{index}].on = true; arena.walkers.slots[{index}].x = {index + 7}; arena.walkers.slots[{index}].y = -3; " +
            $"arena.walkers.slots[{index}].hp = 9; arena.walkers.slots[{index}].mode = Mode.Walking; " +
            $"arena.walkers.slots[{index}].motion.vx = -300; arena.walkers.slots[{index}].motion.ticks = 4;");

        void ExpectZero(int index)
        {
            var walker = $"arena.walkers.slots[{index}]";
            Expect($"!{walker}.IsActive()");
            Expect($"{walker}.x == 0 && {walker}.y == 0 && {walker}.hp == 0");
            Expect($"{walker}.mode == Mode.Idle && {walker}.motion.vx == 0 && {walker}.motion.ticks == 0");
        }

        void ExpectKept(int index)
        {
            var walker = $"arena.walkers.slots[{index}]";
            Expect($"{walker}.IsActive() && {walker}.x == {index + 7} && {walker}.y == -3 && {walker}.hp == 9");
            Expect($"{walker}.mode == Mode.Walking && {walker}.motion.vx == -300 && {walker}.motion.ticks == 4");
        }

        // A single type: a constant slot, a run-time one, and a pool named by a parameter.
        Fill(0);
        Fill(1);
        Fill(2);
        builder.AppendLine("arena.walkers.Retire(1);");
        ExpectZero(1);
        ExpectKept(0);
        ExpectKept(2);
        builder.AppendLine("slot = 2; arena.walkers.Retire(slot);");
        ExpectZero(2);
        ExpectKept(0);
        builder.AppendLine("RetireThrough(ref arena.walkers, 0);");
        ExpectZero(0);

        // A union: the slot takes the union's zero value, its first case with zero fields.
        builder.AppendLine("Hopper hopper = { on: true, x: 40, jump: -5 }; Bat bat = { on: true, x: 60, wing: 3 };");
        builder.AppendLine("arena.flyers.slots[0] = bat; arena.flyers.slots[1] = hopper;");
        builder.AppendLine("slot = 1; arena.flyers.Retire(slot);");
        Expect("!arena.flyers.slots[1].IsActive()");
        Expect("KindOf(arena.flyers.slots[1]) == 1 && WingOf(arena.flyers.slots[1]) == 0 && arena.flyers.slots[1].X() == 0");
        Expect("arena.flyers.slots[0].IsActive() && KindOf(arena.flyers.slots[0]) == 1 && WingOf(arena.flyers.slots[0]) == 3 && arena.flyers.slots[0].X() == 60");

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }
}
