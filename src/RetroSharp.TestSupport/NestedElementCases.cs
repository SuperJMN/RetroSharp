namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// An element of a struct or class array that holds another aggregate, as an actor in ActorSlots holds
/// a SubpixelShot8 (#1311): its nested fields are read and written through a constant and a runtime
/// index, the nested aggregate's methods are called on <c>slots[i].motion</c>, it is passed with
/// <c>ref</c>, an element method calls them on its own field, and a nested struct field is copied whole.
/// Each body that a runtime index selects
/// writes the index, a static field, through a call, so it keeps working on the element its call selected only if the
/// element is selected once. Expected values are written out by hand.
/// </summary>
internal static class NestedElementCases
{
    private const string Types = """
        struct Motion
        {
            i16 x;
            i8 speed;
            void Step(bool f)
            {
                x += speed;
                Clobber();
                if (f) { speed = speed + 10; }
            }
            inline pure bool Below(i16 limit) => x < limit;
        }
        struct Shot : ISlot
        {
            u8 age;
            Motion motion;
            bool active;
            Spot spot;
            Kind kind;
            pure bool IsActive() => active;
            void Update(bool f)
            {
                motion.Step(f);
                age = age + 1;
            }
        }
        struct Spot { u8 x; u8 y; }
        enum Kind { Snow, Fire, Ice }
        void ShowKind(Kind k) { Clobber(); Shared.seen = k == Kind.Ice ? 1 : 0; }
        interface ISlot { pure bool IsActive(); }
        struct Slots<T, const N> where T : ISlot { T slots[N]; }
        void StepIt(ref Motion m, bool f)
        {
            m.x += m.speed;
            Clobber();
            if (f) { m.speed = m.speed + 10; }
        }
        void StepTwice(ref Motion m, bool f) { m.Step(f); m.Step(f); }
        void UpdateIt(ref Shot s, bool f) { s.motion.Step(f); s.age = s.age + 1; }
        void Show(Motion m) { Clobber(); Shared.seen = m.x; }
        void Clobber() { Shared.slot = 0; }
        static class Shared { static u8 slot; static i16 seen; }
        """;

    private static string Program(string statements) => $$"""
        {{Types}}
        void Main()
        {
            Slots<Shot, 3> pool;
            Shot shots[3];
            pool.slots[0].motion.x = 7;
            pool.slots[0].motion.speed = 1;
            pool.slots[2].motion.x = 300;
            pool.slots[2].motion.speed = -5;
            shots[2].motion.x = -40;
            shots[2].motion.speed = 3;
            Shared.slot = 2;
            bool f = true;
            {{statements}}
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>A program and the values it must leave.</summary>
    public static TheoryData<string, string> Programs => new()
    {
        // Nested fields keep their own bytes in each element: written through a constant and a
        // runtime index, read back through both, and the element's other fields stay apart.
        {
            Program("""
                pool.slots[1].motion.x = 1000;
                pool.slots[Shared.slot].motion.x += 5;
                pool.slots[Shared.slot].age = 9;
                pool.slots[Shared.slot].active = true;
                pool.slots[1].age = (u8)pool.slots[Shared.slot].motion.speed + 10;
                shots[1].motion.speed = shots[Shared.slot].motion.speed;
                """),
            "pool.slots[0].motion.x=7 pool.slots[1].motion.x=1000 pool.slots[2].motion.x=305 pool.slots[2].motion.speed=-5 "
            + "pool.slots[2].age=9 pool.slots[2].active=1 pool.slots[1].age=5 shots[1].motion.speed=3 shots[2].motion.x=-40"
        },

        // The nested aggregate's method on an element a runtime index selects, in a generic field
        // and in a local array.
        {
            Program("pool.slots[Shared.slot].motion.Step(f);"),
            "pool.slots[2].motion.x=295 pool.slots[2].motion.speed=5 pool.slots[0].motion.x=7 pool.slots[0].motion.speed=1 Shared::slot=0"
        },
        {
            Program("shots[Shared.slot].motion.Step(f);"),
            "shots[2].motion.x=-37 shots[2].motion.speed=13 shots[0].motion.speed=0 Shared::slot=0"
        },

        // The same method through a constant index.
        {
            Program("pool.slots[2].motion.Step(f);"),
            "pool.slots[2].motion.x=295 pool.slots[2].motion.speed=5 Shared::slot=0"
        },

        // A helper that takes the nested aggregate with ref.
        {
            Program("StepIt(ref pool.slots[Shared.slot].motion, f);"),
            "pool.slots[2].motion.x=295 pool.slots[2].motion.speed=5 pool.slots[0].motion.speed=1 Shared::slot=0"
        },
        {
            Program("StepIt(ref pool.slots[0].motion, f);"),
            "pool.slots[0].motion.x=8 pool.slots[0].motion.speed=11 Shared::slot=0"
        },

        // A helper that calls the nested aggregate's method on its ref parameter, or on a field of it.
        {
            Program("StepTwice(ref pool.slots[Shared.slot].motion, f);"),
            "pool.slots[2].motion.x=300 pool.slots[2].motion.speed=15 pool.slots[0].motion.x=7 Shared::slot=0"
        },
        {
            Program("UpdateIt(ref pool.slots[Shared.slot], f);"),
            "pool.slots[2].motion.x=295 pool.slots[2].motion.speed=5 pool.slots[2].age=1 pool.slots[0].age=0 Shared::slot=0"
        },

        // A helper that takes the nested aggregate by value reads the element its call selected.
        {
            Program("Show(pool.slots[Shared.slot].motion);"),
            "Shared::seen=300 Shared::slot=0"
        },

        // An enum field of the element passed to a parameter of its type is selected once too.
        {
            Program("pool.slots[2].kind = Kind.Ice; ShowKind(pool.slots[Shared.slot].kind);"),
            "Shared::seen=1 Shared::slot=0"
        },

        // A value method of the nested aggregate, through a runtime and a constant index.
        {
            Program("bool below = pool.slots[Shared.slot].motion.Below(301); bool above = pool.slots[2].motion.Below(300);"),
            "below=1 above=0"
        },

        // A nested struct field is copied whole into and out of an element, as a struct field is.
        {
            Program("""
                Spot s = { x: 4, y: 9 };
                pool.slots[Shared.slot].spot = s;
                Spot back;
                back = pool.slots[Shared.slot].spot;
                shots[1].spot = pool.slots[2].spot;
                """),
            "pool.slots[2].spot.x=4 pool.slots[2].spot.y=9 back.x=4 back.y=9 shots[1].spot.y=9 pool.slots[0].spot.x=0 pool.slots[2].active=0"
        },

        // An element method that calls the method of its own nested field.
        {
            Program("pool.slots[Shared.slot].Update(f);"),
            "pool.slots[2].motion.x=295 pool.slots[2].motion.speed=5 pool.slots[2].age=1 pool.slots[0].age=0 pool.slots[0].motion.speed=1 Shared::slot=0"
        },
        {
            Program("for (u8 k in 0..3) { pool.slots[k].Update(false); }"),
            "pool.slots[0].motion.x=8 pool.slots[2].motion.x=295 pool.slots[0].age=1 pool.slots[1].age=1 pool.slots[2].age=1"
        },
    };

    /// <summary>
    /// Elements whose layout the targets cannot flatten yet, and the message that names the field at fault:
    /// an array field, directly or in a nested aggregate, and a nested aggregate that holds a union field.
    /// </summary>
    public static TheoryData<string, string> Rejected => new()
    {
        {
            """
            struct Shot { u8 age; u8 trail[3]; }
            void Main() { Shot shots[2]; shots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "Field 'trail' of 'Shot' is an array, which an array element cannot hold yet."
        },
        {
            """
            struct Motion { i16 x; u8 trail[2]; }
            struct Shot { u8 age; Motion motion; }
            struct Pool { Shot slots[2]; }
            void Main() { Pool pool; pool.slots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "Field 'trail' of 'Motion' is an array, which an array element cannot hold yet."
        },
        {
            """
            struct A { u8 a; }
            struct B { i16 b; }
            union Mode(A, B);
            struct Inner { Mode mode; u8 count; }
            struct Shot { u8 age; Inner inner; }
            void Main() { Shot shots[2]; shots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "Field 'inner' of 'Shot' has type 'Inner', which holds a union field; an array element cannot hold such an aggregate yet."
        },
    };

    /// <summary>
    /// The same program with a nested <c>Motion</c> in each element and with its fields written into the
    /// element by hand: the nested layout costs no byte and no cycle.
    /// </summary>
    public static (string Nested, string Flat) CostPrograms { get; } = (
        """
        struct Motion { i16 x; i8 speed; inline void Step() { x += speed; } }
        struct Shot { u8 age; Motion motion; bool active; void Update() { motion.Step(); age = age + 1; } }
        struct Pool { Shot slots[3]; }
        void StepIt(ref Motion m) { m.x += m.speed; }
        void Main()
        {
            Pool pool;
            u8 i = 1;
            pool.slots[i].motion.x = 300;
            pool.slots[i].motion.speed = -5;
            pool.slots[2].motion.speed = 4;
            pool.slots[i].motion.Step();
            pool.slots[2].motion.Step();
            StepIt(ref pool.slots[i].motion);
            pool.slots[i].Update();
            pool.slots[i].active = pool.slots[2].motion.x > 0;
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        struct Shot { u8 age; i16 x; i8 speed; bool active; inline void Step() { x += speed; } void Update() { Step(); age = age + 1; } }
        struct Pool { Shot slots[3]; }
        void StepIt(ref Shot m) { m.x += m.speed; }
        void Main()
        {
            Pool pool;
            u8 i = 1;
            pool.slots[i].x = 300;
            pool.slots[i].speed = -5;
            pool.slots[2].speed = 4;
            pool.slots[i].Step();
            pool.slots[2].Step();
            StepIt(ref pool.slots[i]);
            pool.slots[i].Update();
            pool.slots[i].active = pool.slots[2].x > 0;
            u8 done = 1;
            while (true) { }
        }
        """);

    /// <summary>Checks the runs of <see cref="CostPrograms"/> against each other.</summary>
    public static void AssertNestedFieldsCostNothing<TMachine>(CodegenRun<TMachine> nested, CodegenRun<TMachine> flat)
    {
        nested.AssertValues("pool.slots[1].motion.x=285 pool.slots[1].motion.speed=-5 pool.slots[1].age=1 pool.slots[1].active=1 pool.slots[2].motion.x=4");
        flat.AssertValues("pool.slots[1].x=285 pool.slots[1].speed=-5 pool.slots[1].age=1 pool.slots[1].active=1 pool.slots[2].x=4");
        Assert.True(
            nested.Variables["pool.slots[2].motion.speed"].Address == flat.Variables["pool.slots[2].speed"].Address,
            $"{nested.Target}: a nested field does not sit where the same field written into the element sits.");
        var flatBytes = flat.ProgramBytes ?? throw new InvalidOperationException($"{flat.Target}: the build does not tell the program's size.");
        Assert.True(nested.ProgramBytes == flatBytes, $"{nested.Target}: nested fields take {nested.ProgramBytes} bytes, not the {flatBytes} of the same fields written into the element.");
        Assert.True(nested.Cycles == flat.Cycles, $"{nested.Target}: nested fields run in {nested.Cycles} cycles, not the {flat.Cycles} of the same fields written into the element.");
    }
}
