namespace RetroSharp.TestSupport;

using Xunit;

// A method called on a fixed array element selected at run time, or a helper that takes one,
// works on the element the call selected (#1272): the body reads and writes several of its fields,
// calls another method on it, and keeps working on it when the body writes the index, when a call
// it makes writes the index, or when it writes the element through another parameter. Expected
// values are written out by hand. Every case names the variables it checks and their values.
internal static class ElementCallSelectionCases
{
    public static TheoryData<string, string> All => new()
    {
        // Several fields read and written, a nested call on the receiver and a branch.
        { "walkers[index].Advance(3);", "walkers[1].x=993 walkers[1].y=45 walkers[1].z=3 walkers[1].hits=46 walkers[2].y=7" },

        // A loop in a method of the owner, which holds the array: every element in turn.
        { "crowd.StepAll();", "crowd.walkers[0].x=109 crowd.walkers[0].hits=5 crowd.walkers[1].y=43 crowd.walkers[1].hits=44 crowd.walkers[2].z=5 crowd.walkers[2].hits=14" },

        // The receiver method writes the index, a field of the element itself.
        { "walkers[walkers[0].target].Retarget();", "walkers[0].y=5 walkers[0].z=7 walkers[0].hits=1 walkers[0].target=2 walkers[2].y=7 walkers[2].z=4 walkers[2].hits=0" },
        { "for (u8 k in 0..2) { walkers[k].Retarget(); }", "walkers[0].z=7 walkers[1].z=7 walkers[1].target=2 walkers[2].z=4" },

        // A method of the owner takes the element and writes the index, directly or through a call.
        { "crowd.at = 1; crowd.Inspect(crowd.walkers[crowd.at]);", "crowd.seen=40 crowd.later=2 crowd.at=2" },
        { "crowd.at = 0; crowd.Shift(crowd.walkers[crowd.at]);", "crowd.seen=1 crowd.later=3 crowd.at=1" },

        // The body writes the element through another parameter, the same element or another one.
        { "walkers[index].Mirror(ref walkers[index]);", "walkers[1].y=18" },
        { "walkers[index].Mirror(ref walkers[other]);", "walkers[1].y=49 walkers[2].y=9" },
    };

    // Whole programs where a helper body could reach the index by name: a static field the body writes,
    // and an index in a fixed union's case view that the body overwrites by assigning another case.
    public static TheoryData<string, string> Programs => new()
    {
        {
            // An aggregate parameter the body only passes on keeps the element its call selected.
            """
            struct Walker { u8 y; u8 z; }
            static class Shared { static u8 slot; static u8 seen; }
            void Clobber() { Shared.slot = 0; }
            void Show(Walker w) { Shared.seen = w.y; }
            void Outer(Walker w) { Clobber(); Show(w); }
            void Main()
            {
                Walker walkers[3];
                walkers[0].y = 1;
                walkers[2].y = 7;
                Shared.slot = 2;
                Outer(walkers[Shared.slot]);
                u8 done = 1;
                while (true) { }
            }
            """,
            "Shared::seen=7 Shared::slot=0"
        },
        {
            // A byte parameter is the element's value at the call (#1910), also when the body changes the index first.
            """
            static class Shared { static u8 slot; static u8 seen; }
            void Clobber() { Shared.slot = 0; }
            void Bump(u8 v) { Clobber(); Shared.seen = v; }
            void Main()
            {
                u8 values[3];
                values[0] = 1;
                values[2] = 7;
                Shared.slot = 2;
                Bump(values[Shared.slot]);
                u8 done = 1;
                while (true) { }
            }
            """,
            "Shared::seen=7 Shared::slot=0"
        },
        {
            """
            struct Walker
            {
                u8 y;
                u8 z;
                void Step(bool f)
                {
                    y = y + 1;
                    Clobber();
                    if (f) { z = z + 10; }
                }
            }
            static class Shared { static u8 slot; }
            void Clobber()
            {
                Shared.slot = 0;
            }
            void Main()
            {
                Walker walkers[3];
                Shared.slot = 2;
                bool f = true;
                walkers[Shared.slot].Step(f);
                u8 done = 1;
                while (true) { }
            }
            """,
            "walkers[2].y=1 walkers[2].z=10 walkers[0].z=0 Shared::slot=0"
        },
        {
            """
            struct Walker { u8 y; u8 z; }
            void Touch(ref Walker w, bool f)
            {
                w.y = w.y + 1;
                Clobber();
                if (f) { w.z = w.z + 10; }
            }
            static class Shared { static u8 slot; }
            void Clobber()
            {
                Shared.slot = 0;
            }
            void Main()
            {
                Walker walkers[3];
                Shared.slot = 2;
                bool f = true;
                Touch(ref walkers[Shared.slot], f);
                u8 done = 1;
                while (true) { }
            }
            """,
            "walkers[2].y=1 walkers[2].z=10 walkers[0].z=0 Shared::slot=0"
        },
        {
            """
            struct A { u8 slot; }
            struct B { u8 other; }
            union Mode(A, B);
            struct Walker
            {
                u8 y;
                u8 z;
                void Hit(ref Mode m, bool f)
                {
                    y = y + 1;
                    B next = { other: 0 };
                    m = next;
                    if (f) { z = z + 10; }
                }
            }
            void Main()
            {
                Walker walkers[3];
                A start = { slot: 2 };
                Mode mode = start;
                bool f = true;
                switch (mode)
                {
                    case A a { walkers[a.slot].Hit(ref mode, f); }
                    case B b { }
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "walkers[2].y=1 walkers[2].z=10 walkers[0].z=0"
        },
    };

    public static string Source(string statements) => $$"""
        struct Walker
        {
            i16 x;
            u8 y;
            u8 z;
            i8 step;
            u8 hits;
            u8 target;

            void Bump()
            {
                hits = hits + 1;
            }

            void Advance(u8 bonus)
            {
                x += step;
                y = y + z + bonus;
                Bump();
                if (y > 50) { z = 0; } else { z = z + 1; }
                hits = hits + y;
            }

            void Retarget()
            {
                y = 5;
                target = 2;
                z = y + 2;
                hits = hits + 1;
            }

            void Mirror(ref Walker other)
            {
                other.y = 9;
                y = y + other.y;
            }
        }

        struct Crowd
        {
            Walker walkers[3];
            u8 at;
            u8 seen;
            u8 later;

            void StepAll()
            {
                for (u8 i in 0..3) { walkers[i].Advance(i); }
            }

            void Inspect(Walker walker)
            {
                seen = walker.y;
                at = 2;
                later = walker.z;
            }

            void Next()
            {
                at = at + 1;
            }

            void Shift(Walker walker)
            {
                seen = walker.y;
                Next();
                later = walker.z;
            }
        }

        void Main()
        {
            Crowd crowd;
            Walker walkers[3];
            crowd.walkers[0].x = 100;
            crowd.walkers[0].step = 9;
            crowd.walkers[0].y = 1;
            crowd.walkers[0].z = 3;
            crowd.walkers[0].target = 0;
            crowd.walkers[1].x = 1000;
            crowd.walkers[1].step = -7;
            crowd.walkers[1].y = 40;
            crowd.walkers[1].z = 2;
            crowd.walkers[1].target = 1;
            crowd.walkers[2].x = 300;
            crowd.walkers[2].step = 5;
            crowd.walkers[2].y = 7;
            crowd.walkers[2].z = 4;
            crowd.walkers[2].target = 2;
            walkers[0].x = 100;
            walkers[0].step = 9;
            walkers[0].y = 1;
            walkers[0].z = 3;
            walkers[0].target = 0;
            walkers[1].x = 1000;
            walkers[1].step = -7;
            walkers[1].y = 40;
            walkers[1].z = 2;
            walkers[1].target = 1;
            walkers[2].x = 300;
            walkers[2].step = 5;
            walkers[2].y = 7;
            walkers[2].z = 4;
            walkers[2].target = 2;
            u8 index = 1;
            u8 other = 2;
            {{statements}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // The variables a case checks, with their expected values.
    public static IEnumerable<(string Name, int Value)> Expectations(string expected) =>
        expected.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('='))
            .Select(pair => (pair[0], int.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture)));
}
