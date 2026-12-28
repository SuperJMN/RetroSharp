namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A method declared <c>ref T</c> returns the storage its body names, and each call of it is that storage written where
/// the call is (#3039): a program written with ref methods runs as, and compiles to the very ROM of, the program that
/// writes their targets by hand. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class RefReturnTests
{
    internal abstract ITargetUnderTest Target { get; }

    public static TheoryData<string, string, string> Programs => new()
    {
        { AccessorsSource, AccessorsByHandSource, "firstX=5 boltX=20 boltY=15 lastX=11 dx=13 dy=15 count=8 word=14 callCount=1 made=4 sum=9 cell=21" },
        { TraitsSource, TraitsByHandSource, "crawlerX=6 crawlerStep=1 heldStep=0 hopperX=42 hops=1 foeX=42 foeTwice=84" },
    };

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_ref_method_call_runs_and_compiles_as_its_target_written_by_hand(string refSource, string byHandSource, string values)
    {
        var refBuild = Target.Build(refSource);
        var byHandBuild = Target.Build(byHandSource);

        foreach (var build in new[] { refBuild, byHandBuild })
        {
            var run = Target.Run(build);
            run.RunUntil("done", 1);
            run.AssertValues(values);
        }

        Assert.Equal(byHandBuild.Rom, refBuild.Rom);
    }

    // A call's result is read, written whole and through a member, with =, +=, ++ and the compound operators the
    // parser spells out (whose argument with effects runs once, and whose ref argument may be a ref call), called on,
    // passed by ref and bound to a ref local. The methods return an element of the receiver's array, of a generic's
    // array of its type parameter and at a constant index, a field of it, a static field, a ref parameter (here bound
    // to an element selected at run time) and the result of another ref method. The members of a value helper's
    // result are read and called on, the value held as its statements build it.
    private const string AccessorsSource = """
        struct Motion { u8 dx; u8 dy; }

        struct Bolt
        {
            u8 x;
            u8 y;
            Motion motion;
            void Move(u8 distance) { x += distance; }
            pure u8 Sum() => x + y;
        }

        struct Pool
        {
            Bolt bolts[3];
            u8 count;
            ref Bolt At(u8 slot) => ref bolts[slot];
            ref u8 Count() => ref count;
            ref Motion MotionAt(u8 slot) => ref At(slot).motion;
        }

        static class Shared { static u8 word; }

        ref u8 Word() => ref Shared.word;
        ref Bolt Pick(ref Bolt bolt) { return ref bolt; }
        ref u8 Cell(ref Bolt bolt) => ref bolt.x;

        struct Slots<T, const N> { T slots[N]; ref T At(u8 i) => ref slots[i]; }

        void Nudge(ref Bolt bolt) { bolt.y += 3; }

        static class Calls { static u8 count; }
        u8 Next() { Calls.count++; return 1; }
        Bolt Make() { Bolt made; made.x = 4; made.y = 5; return made; }
        const u8 Second = 1;

        void Main()
        {
            Video.Init();
            Pool pool;
            u8 index = 1;
            pool.At(0).x = 5;
            pool.At(index).x = 7;
            pool.At(index).x += 2;
            pool.At(index).y = 4;
            pool.At(Next()).y *= 3;
            pool.Count() = 3;
            pool.Count()++;
            pool.Count() <<= 1;
            Word() = 6;
            Word() += pool.Count();
            pool.At(index).Move(1);
            Cell(ref pool.At(index)) *= 2;
            Nudge(ref pool.At(index));
            ref Bolt last = ref pool.At(2);
            last.x = 11;
            pool.MotionAt(index).dx = 13;
            Pick(ref pool.bolts[index]).motion.dy = 15;
            Slots<Motion, 3> cells;
            cells.At(Second).dx = 21;
            u8 firstX = pool.At(0).x;
            u8 boltX = pool.At(index).x;
            u8 boltY = pool.At(index).y;
            u8 lastX = pool.bolts[2].x;
            u8 dx = pool.bolts[1].motion.dx;
            u8 dy = pool.MotionAt(1).dy;
            u8 count = pool.Count();
            u8 word = Shared.word;
            u8 callCount = Calls.count;
            u8 made = Make().x;
            u8 sum = Make().Sum();
            u8 cell = cells.slots[1].dx;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string AccessorsByHandSource = """
        struct Motion { u8 dx; u8 dy; }

        struct Bolt
        {
            u8 x;
            u8 y;
            Motion motion;
            void Move(u8 distance) { x += distance; }
            pure u8 Sum() => x + y;
        }

        struct Pool
        {
            Bolt bolts[3];
            u8 count;
        }

        static class Shared { static u8 word; }

        struct Slots<T, const N> { T slots[N]; }

        void Nudge(ref Bolt bolt) { bolt.y += 3; }

        static class Calls { static u8 count; }
        u8 Next() { Calls.count++; return 1; }
        Bolt Make() { Bolt made; made.x = 4; made.y = 5; return made; }
        const u8 Second = 1;

        void Main()
        {
            Video.Init();
            Pool pool;
            u8 index = 1;
            pool.bolts[0].x = 5;
            pool.bolts[index].x = 7;
            pool.bolts[index].x += 2;
            pool.bolts[index].y = 4;
            pool.bolts[Next()].y *= 3;
            pool.count = 3;
            pool.count++;
            pool.count <<= 1;
            Shared.word = 6;
            Shared.word += pool.count;
            pool.bolts[index].Move(1);
            pool.bolts[index].x *= 2;
            Nudge(ref pool.bolts[index]);
            ref Bolt last = ref pool.bolts[2];
            last.x = 11;
            pool.bolts[index].motion.dx = 13;
            pool.bolts[index].motion.dy = 15;
            Slots<Motion, 3> cells;
            cells.slots[Second].dx = 21;
            u8 firstX = pool.bolts[0].x;
            u8 boltX = pool.bolts[index].x;
            u8 boltY = pool.bolts[index].y;
            u8 lastX = pool.bolts[2].x;
            u8 dx = pool.bolts[1].motion.dx;
            u8 dy = pool.bolts[1].motion.dy;
            u8 count = pool.count;
            u8 word = Shared.word;
            u8 callCount = Calls.count;
            u8 made = Make().x;
            u8 sum = Make().Sum();
            u8 cell = cells.slots[1].dx;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // An interface reaches the state of each type through one ref requirement: its bodies read, write and call on the
    // requirement's result, and one of them is a ref body over it. They run on each type, through an interface
    // parameter, and through a union, whose projections run them on its case.
    private const string TraitsSource = """
        struct EnemyBody
        {
            u8 x;
            u8 stepX;
            pure u8 Twice() => x + x;
        }

        interface IEnemy
        {
            ref EnemyBody Body();
            ref u8 PosX() => ref Body().x;
            pure u8 X() => Body().x;
            pure u8 Twice() => Body().Twice();
            void HoldStill() { Body().stepX = 0; }
            void Update();
        }

        struct Crawler : IEnemy
        {
            EnemyBody body;
            ref EnemyBody Body() => ref body;
            void Update() { Body().x += 1; Body().stepX = 1; }
        }

        struct Hopper : IEnemy
        {
            u8 hops;
            EnemyBody body;
            ref EnemyBody Body() => ref body;
            void Update() { hops++; PosX() = 40; }
        }

        union Foe(Crawler, Hopper) : IEnemy;

        inline void Step(ref IEnemy enemy) { enemy.Update(); enemy.PosX() += 2; }

        void Main()
        {
            Video.Init();
            Crawler crawler;
            Hopper hopper;
            crawler.body.x = 3;
            Step(ref crawler);
            Step(ref hopper);
            u8 crawlerStep = crawler.body.stepX;
            crawler.HoldStill();
            u8 heldStep = crawler.body.stepX;
            u8 crawlerX = crawler.X();
            u8 hopperX = hopper.PosX();
            u8 hops = hopper.hops;
            Foe foe = hopper;
            u8 foeX = foe.X();
            u8 foeTwice = foe.Twice();
            foe.HoldStill();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string TraitsByHandSource = """
        struct EnemyBody
        {
            u8 x;
            u8 stepX;
            pure u8 Twice() => x + x;
        }

        interface IEnemy
        {
            pure u8 X();
            pure u8 Twice();
            void HoldStill();
            void Update();
        }

        struct Crawler : IEnemy
        {
            EnemyBody body;
            void Update() { body.x += 1; body.stepX = 1; }
            pure u8 X() => body.x;
            pure u8 Twice() => body.Twice();
            void HoldStill() { body.stepX = 0; }
        }

        struct Hopper : IEnemy
        {
            u8 hops;
            EnemyBody body;
            void Update() { hops++; body.x = 40; }
            pure u8 X() => body.x;
            pure u8 Twice() => body.Twice();
            void HoldStill() { body.stepX = 0; }
        }

        union Foe(Crawler, Hopper) : IEnemy;

        inline void StepCrawler(ref Crawler enemy) { enemy.Update(); enemy.body.x += 2; }
        inline void StepHopper(ref Hopper enemy) { enemy.Update(); enemy.body.x += 2; }

        void Main()
        {
            Video.Init();
            Crawler crawler;
            Hopper hopper;
            crawler.body.x = 3;
            StepCrawler(ref crawler);
            StepHopper(ref hopper);
            u8 crawlerStep = crawler.body.stepX;
            crawler.HoldStill();
            u8 heldStep = crawler.body.stepX;
            u8 crawlerX = crawler.X();
            u8 hopperX = hopper.body.x;
            u8 hops = hopper.hops;
            Foe foe = hopper;
            u8 foeX = foe.X();
            u8 foeTwice = foe.Twice();
            foe.HoldStill();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;
}
