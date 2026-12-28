namespace RetroSharp.TestSupport;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

// A program that steps the RetroSharp.Kinematics enemy pieces (enemy-motion.rcs, cadence.rcs) inside actors of
// ActorSlots pools, reached through a run-time slot, and counts every value that disagrees with the
// behavior each piece takes over from V1's EnemyBehavior: a Walker moves along X and a Flyer along Y by
// a signed speed; a Patrol walks the way it faces and turns round on the turnSteps-th step; a Shooter
// is due on every period-th step only, and Every picks the steps within it; a Chaser turns toward its target, keeps its facing when
// the target is at its own X, and walks the way it faces. Expected values are written out by hand. The
// other slot of each pool must keep its zero value, so a step that reached the wrong element fails.
internal static class EnemyMotionProgram
{
    private const string Declarations = """
                                        struct Mover : IActor
                                        {
                                            WalkerMotion walk;
                                            FlyerMotion fly;
                                            bool on;
                                            pure bool IsActive() => on;
                                            pure i16 X() => walk.x;
                                            pure i16 Y() => fly.y;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        // Paces 2 px a step, turning on every third step, as a game's actor
                                        // steps its piece with constants.
                                        struct Pacer : IActor
                                        {
                                            PatrolMotion motion;
                                            bool on;
                                            pure bool IsActive() => on;
                                            pure i16 X() => motion.x;
                                            pure i16 Y() => motion.y;
                                            void Step() { motion.Step(2, 3); }
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Gunner : IActor
                                        {
                                            Cadence gun;
                                            bool on;
                                            pure bool IsActive() => on;
                                            pure i16 X() => 0;
                                            pure i16 Y() => 0;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Hunter : IActor
                                        {
                                            ChaserMotion motion;
                                            bool on;
                                            pure bool IsActive() => on;
                                            pure i16 X() => motion.x;
                                            pure i16 Y() => motion.y;
                                            void Draw(i16 screenX, i16 screenY) { }
                                        }

                                        struct Arena
                                        {
                                            ActorSlots<Mover, 2> movers;
                                            ActorSlots<Pacer, 2> pacers;
                                            ActorSlots<Gunner, 2> gunners;
                                            ActorSlots<Hunter, 2> hunters;
                                        }
                                        """;

    /// <summary>The program; it sets <c>done</c> to 1 and counts in <c>failures</c>, naming the last in <c>lastFailure</c>.</summary>
    internal static string Source() => $$"""
        import RetroSharp.Portable2D;
        import RetroSharp.Kinematics;

        {{Declarations}}

        void Main() {
            u8 failures = 0;
            u8 lastFailure = 0;
            u8 done = 0;
            u8 slot = 1;
            u8 cooldown = 4;
            i8 speed = 3;
            i16 target = 0;
            Arena arena;
            {{Checks()}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // The union program's pool, and the bytes of each of its slots: the tag and the larger case, a
    // Hunter (ChaserMotion's two i16 and a bool, Cadence's u8, and its own bool), with
    // no byte for either piece beyond its fields.
    internal const string UnionPool = "arena.foes";
    internal const int UnionSlots = 2;
    internal const int UnionBytesPerSlot = 1 + 2 + 2 + 1 + 1 + 1;

    private const string UnionDeclarations = """
                                             interface IFoe : IActor
                                             {
                                                 void Step();
                                             }

                                             // Paces 2 px a step, turning on every third step.
                                             struct Pacer : IFoe
                                             {
                                                 PatrolMotion motion;
                                                 bool on;
                                                 pure bool IsActive() => on;
                                                 pure i16 X() => motion.x;
                                                 pure i16 Y() => motion.y;
                                                 void Step() { motion.Step(2, 3); }
                                                 void Draw(i16 screenX, i16 screenY) { }
                                             }

                                             // Turns toward X 40, walks 1 px a step and asks for a shot on
                                             // every second step: two pieces in one case.
                                             struct Hunter : IFoe
                                             {
                                                 ChaserMotion motion;
                                                 Cadence gun;
                                                 bool on;
                                                 pure bool IsActive() => on;
                                                 pure i16 X() => motion.x;
                                                 pure i16 Y() => motion.y;
                                                 void Step() { motion.FaceToward(40); motion.Step(1); gun.Step(2); }
                                                 void Draw(i16 screenX, i16 screenY) { }
                                             }

                                             union Foe(Pacer, Hunter) : IFoe;

                                             struct Arena
                                             {
                                                 ActorSlots<Foe, 2> foes;
                                             }
                                             """;

    /// <summary>
    /// The pieces inside the cases of one union pool (#1449): a case is spawned from a local of its
    /// class, stepped through the pool as a game steps it, read and stepped through a pattern's
    /// designation, copied out, replaced by the other case and retired. It sets <c>done</c> to 1 and
    /// counts in <c>failures</c>, naming the last in <c>lastFailure</c>.
    /// </summary>
    internal static string UnionSource() => $$"""
        import RetroSharp.Portable2D;
        import RetroSharp.Kinematics;

        {{UnionDeclarations}}

        void Main() {
            u8 failures = 0;
            u8 lastFailure = 0;
            u8 done = 0;
            u8 slot = 1;
            i16 copied = 0;
            Arena arena;
            Pacer pacer;
            Hunter hunter;
            {{UnionChecks()}}
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    /// <summary>
    /// The capacity report shows the union pool's slots at the tag plus the larger case, its pieces'
    /// fields flattened in place.
    /// </summary>
    internal static void AssertUnionPool(UserStorageBreakdown breakdown)
    {
        var pool = Assert.Single(breakdown.Pools);
        Assert.Equal(UnionPool, pool.Name);
        Assert.Equal(UnionSlots, pool.Slots);
        Assert.Equal(UnionBytesPerSlot, pool.BytesPerSlot);
        Assert.Equal(UnionSlots * UnionBytesPerSlot, pool.Bytes);
    }

    /// <summary>The checked-out Portable2D and Kinematics source libraries the program imports.</summary>
    internal static SdkLibraryRegistry Registry() =>
        SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D"), TestRepository.Directory("sdk/RetroSharp.Kinematics")]);

    private static string Checks()
    {
        var builder = new StringBuilder();
        var check = 0;
        void Run(string statements) => builder.AppendLine(statements);
        void Expect(string condition) =>
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (!({condition})) {{ failures += 1; lastFailure = {++check}; }}");

        // Walker: X by a signed speed, Y untouched; a run-time speed as a constant one; negative world X.
        var walk = "arena.movers.slots[slot].walk";
        Run($"{walk}.Reset(100, 7);");
        Run($"{walk}.Step(3); {walk}.Step(3); {walk}.Step(3); {walk}.Step(3); {walk}.Step(3);");
        Expect($"{walk}.x == 115 && {walk}.y == 7");
        Run($"{walk}.Step(-20);");
        Expect($"{walk}.x == 95");
        Run($"speed = -3; {walk}.Step(speed);");
        Expect($"{walk}.x == 92 && {walk}.y == 7");
        Run($"{walk}.Reset(-5, 0); {walk}.Step(-4);");
        Expect($"{walk}.x == -9");

        // Flyer: Y by a signed speed, X untouched.
        var fly = "arena.movers.slots[slot].fly";
        Run($"{fly}.Reset(10, 200); {fly}.Step(2); {fly}.Step(2); {fly}.Step(2);");
        Expect($"{fly}.y == 206 && {fly}.x == 10");
        Run($"{fly}.Step(-7);");
        Expect($"{fly}.y == 199 && {fly}.x == 10");

        // Patrol at 2 px, turning on every third step: right to 56, back to 50, right again.
        var pacer = "arena.pacers.slots[slot]";
        Run($"{pacer}.motion.Reset(50, 9);");
        Expect($"!{pacer}.motion.facingLeft");
        (int X, bool Left)[] patrol = [(52, false), (54, false), (56, true), (54, true), (52, true), (50, false), (52, false)];
        foreach (var (x, left) in patrol)
        {
            Run($"{pacer}.Step();");
            Expect($"{pacer}.motion.x == {x} && {(left ? "" : "!")}{pacer}.motion.facingLeft && {pacer}.motion.y == 9");
        }

        // Cadence with a run-time period of 4: due on steps 4, 8 and 12 only; Every(2) on phases 0 and 2.
        var gun = "arena.gunners.slots[slot].gun";
        Run($"{gun}.Reset();");
        for (var step = 1; step <= 12; step++)
        {
            Run($"{gun}.Step(cooldown);");
            Expect($"{(step % 4 == 0 ? "" : "!")}{gun}.Due() && {gun}.phase == {step % 4} && {(step % 2 == 0 ? "" : "!")}{gun}.Every(2) && {(step % 4 == 0 ? "" : "!")}{gun}.Every(4)");
        }

        // Reset restarts the count: two steps, a reset, and the next shot comes four steps later.
        Run($"{gun}.Step(cooldown); {gun}.Step(cooldown); {gun}.Reset(); {gun}.Step(cooldown); {gun}.Step(cooldown); {gun}.Step(cooldown);");
        Expect($"!{gun}.Due()");
        Run($"{gun}.Step(cooldown);");
        Expect($"{gun}.Due()");
        // A period of 1 is due on every step.
        Run($"{gun}.Step(1);");
        Expect($"{gun}.Due()");
        Run($"{gun}.Step(1);");
        Expect($"{gun}.Due()");
        // Phase 6 of a period of 8 is on every 3rd phase and every 2nd, not every 4th.
        Run($"{gun}.Reset(); {gun}.Step(8); {gun}.Step(8); {gun}.Step(8); {gun}.Step(8); {gun}.Step(8); {gun}.Step(8);");
        Expect($"{gun}.phase == 6 && {gun}.Every(3) && {gun}.Every(2) && !{gun}.Every(4) && !{gun}.Due()");

        // Chaser: starts facing right, turns toward its target, keeps its facing on it.
        var hunter = "arena.hunters.slots[slot].motion";
        Run($"{hunter}.Reset(10, 3); {hunter}.Step(1);");
        Expect($"{hunter}.x == 11 && !{hunter}.facingLeft && {hunter}.y == 3");
        Run($"{hunter}.Reset(100, 3); {hunter}.FaceToward(60); {hunter}.Step(2);");
        Expect($"{hunter}.x == 98 && {hunter}.facingLeft");
        Run($"{hunter}.FaceToward(98); {hunter}.Step(1);");
        Expect($"{hunter}.x == 97 && {hunter}.facingLeft");
        Run($"target = 150; {hunter}.FaceToward(target); {hunter}.Step(3);");
        Expect($"{hunter}.x == 100 && !{hunter}.facingLeft");
        Run($"{hunter}.FaceToward(100); {hunter}.Step(1);");
        Expect($"{hunter}.x == 101 && !{hunter}.facingLeft");
        // Past its target it turns back on the next FaceToward.
        Run($"{hunter}.FaceToward(100); {hunter}.Step(3);");
        Expect($"{hunter}.x == 98 && {hunter}.facingLeft");
        Run($"{hunter}.FaceToward(100);");
        Expect($"!{hunter}.facingLeft");
        Run($"target = -300; {hunter}.FaceToward(target);");
        Expect($"{hunter}.facingLeft && {hunter}.y == 3");

        // Every step went to slot 1: slot 0 of each pool still holds its zero value.
        Expect("arena.movers.slots[0].walk.x == 0 && arena.movers.slots[0].walk.y == 0 && arena.movers.slots[0].fly.y == 0");
        Expect("arena.pacers.slots[0].motion.x == 0 && arena.pacers.slots[0].motion.steps == 0 && !arena.pacers.slots[0].motion.facingLeft");
        Expect("arena.gunners.slots[0].gun.phase == 0");
        Expect("arena.hunters.slots[0].motion.x == 0 && !arena.hunters.slots[0].motion.facingLeft");

        if (check > byte.MaxValue)
        {
            throw new InvalidOperationException("lastFailure is a byte; split the checks.");
        }

        return builder.ToString();
    }

    private static string UnionChecks()
    {
        var builder = new StringBuilder();
        var check = 0;
        void Run(string statements) => builder.AppendLine(statements);
        void Expect(string condition) =>
            builder.AppendLine(CultureInfo.InvariantCulture, $"if (!({condition})) {{ failures += 1; lastFailure = {++check}; }}");

        // What the slot's case holds, read through a pattern's designation.
        static string Case(string slot, string pacer, string hunter) =>
            $"(arena.foes.slots[{slot}] switch {{ Pacer p => {pacer}, Hunter h => {hunter} }})";
        var foe = "arena.foes.slots[slot]";
        const string step = "for (u8 i in 0..countof(arena.foes.slots)) { if (arena.foes.slots[i].IsActive()) { arena.foes.slots[i].Step(); } }";

        // A Pacer spawned from a local: the copy carries its piece's fields into the slot.
        Run("pacer.motion.Reset(50, 9); pacer.on = true; arena.foes.slots[slot] = pacer;");
        Expect($"{foe}.IsActive() && {foe}.X() == 50 && {foe}.Y() == 9 && {Case("slot", "!p.motion.facingLeft && p.motion.steps == 0", "false")}");

        // Stepped through the pool at 2 px, turning on every third step: right to 56, back to 50, right again.
        (int X, bool Left)[] patrol = [(52, false), (54, false), (56, true), (54, true), (52, true), (50, false), (52, false)];
        foreach (var (x, left) in patrol)
        {
            Run(step);
            Expect($"{foe}.X() == {x} && {Case("slot", $"{(left ? "" : "!")}p.motion.facingLeft && p.motion.y == 9", "false")}");
        }

        // Stepped and written through a designation, then copied out of it.
        Run("switch (arena.foes.slots[slot]) { case Pacer p { p.motion.Step(2, 3); p.motion.x += 100; p.motion.steps++; } case Hunter h { } }");
        Expect($"{foe}.X() == 154 && {Case("slot", "p.motion.steps == 3 && !p.motion.facingLeft", "false")}");
        Run("switch (arena.foes.slots[slot]) { case Pacer p { PatrolMotion motion = p.motion; copied = motion.x; } case Hunter h { } }");
        Expect("copied == 154");

        // The slot takes a Hunter, whose pieces overlap the Pacer's bytes: it turns toward X 40, walks
        // 1 px a step and fires on every second step.
        Run("hunter.motion.Reset(100, 3); hunter.gun.Reset(); hunter.on = true; arena.foes.slots[slot] = hunter;");
        Expect($"{foe}.IsActive() && {foe}.X() == 100 && {foe}.Y() == 3 && {Case("slot", "false", "!h.motion.facingLeft && h.gun.phase == 0")}");
        (int X, bool Due)[] hunt = [(99, false), (98, true), (97, false), (96, true)];
        foreach (var (x, due) in hunt)
        {
            Run(step);
            Expect($"{foe}.X() == {x} && {Case("slot", "false", $"h.motion.facingLeft && {(due ? "" : "!")}h.gun.Due()")}");
        }

        // Slot 0 was never filled: it holds the zero value, the first case with every field zero.
        Expect($"!arena.foes.slots[0].IsActive() && arena.foes.slots[0].X() == 0 && {Case("0", "p.motion.steps == 0 && !p.motion.facingLeft && p.motion.y == 0", "false")}");

        // Retired, the slot takes that zero value too.
        Run("arena.foes.Retire(slot);");
        Expect($"!{foe}.IsActive() && {foe}.X() == 0 && {foe}.Y() == 0 && {Case("slot", "p.motion.steps == 0 && !p.motion.facingLeft", "false")}");

        return builder.ToString();
    }
}
