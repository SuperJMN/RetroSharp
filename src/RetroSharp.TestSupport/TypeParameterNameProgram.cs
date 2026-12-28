namespace RetroSharp.TestSupport;

// A program whose own types may be named like the type parameters of the templates it uses: the
// SDK's ActorSlots<T, const N> and Contact queries, and its own Row<T, const N> and Twice<U>. A type
// parameter's name is local to its template, so the program must compile and run the same whatever
// it names its types. Colliding() names them T, N and U; Distinct() names them otherwise. The
// program passes its type T for the parameter T (an argument named like the parameter it fills),
// its type N for the parameter T of a template that also has a constant parameter N, and its union U
// both to Twice<U> and to a helper outside every template, where U is the union.
internal static class TypeParameterNameProgram
{
    // The values the program leaves, which do not depend on the names of its types.
    internal const string Expected =
        "free=0 touching=1 apart=0 itself=1 gemSum=11 shapeSum=17 twiceActor=6 twiceGem=20 twiceShape=14 readShape=109 sizes=1";

    internal static string Colliding() => Source("T", "N", "U");

    internal static string Distinct() => Source("Walker", "Gem", "Shape");

    private static string Source(string actor, string gem, string shape) => $$"""
        import RetroSharp.Portable2D;

        interface IValue { pure u8 Value(); }

        struct {{actor}} : IActor, IHitBox, IValue
        {
            bool on;
            i16 x;
            u8 value;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => 40;
            pure i16 HitLeft() => x;
            pure i16 HitTop() => 40;
            pure i16 HitWidth() => 8;
            pure i16 HitHeight() => 8;
            void Draw(i16 screenX, i16 screenY) { }
            pure u8 Value() => value;
        }

        struct {{gem}} : IValue { u8 value; }
        pure u8 Value(this {{gem}} item) => item.value + 1;

        struct Coin : IValue { u8 value; }
        pure u8 Value(this Coin item) => item.value;

        union {{shape}}(Coin, {{gem}}) : IValue;

        struct Row<T, const N> where T : IValue
        {
            T items[N];
            inline u8 Sum()
            {
                u8 total = 0;
                for (u8 i in 0..N)
                {
                    total += items[i].Value();
                }

                return total;
            }
        }

        inline pure u8 Twice<U>(U item) where U : IValue => item.Value() + item.Value();

        inline pure u8 SizeOf<U>(U item) where U : IValue => sizeof(U);

        pure u8 ReadShape({{shape}} item) => item switch
        {
            Coin coin => coin.value,
            {{gem}} found => found.value + 100,
        };

        void Main()
        {
            u8 done = 0;
            ActorSlots<{{actor}}, 3> pool;
            pool.slots[1].on = true;
            pool.slots[1].x = 20;
            pool.slots[1].value = 3;
            i8 free = pool.FreeSlot();
            u8 touching = Contact.SlotTouchesBox(pool, 1, 24, 44, 8, 8) ? 1 : 0;
            u8 apart = Contact.SlotTouchesBox(pool, 1, 60, 44, 8, 8) ? 1 : 0;
            u8 itself = Contact.SlotsTouch(pool, 1, pool, 1) ? 1 : 0;
            Row<{{gem}}, 2> gems;
            gems.items[0].value = 4;
            gems.items[1].value = 5;
            u8 gemSum = gems.Sum();
            Coin coin = { value: 7 };
            {{gem}} gem = { value: 9 };
            Row<{{shape}}, 2> shapes;
            shapes.items[0] = coin;
            shapes.items[1] = gem;
            u8 shapeSum = shapes.Sum();
            u8 twiceActor = Twice(pool.slots[1]);
            u8 twiceGem = Twice(gem);
            u8 twiceShape = Twice<{{shape}}>(shapes.items[0]);
            u8 readShape = ReadShape(shapes.items[1]);
            u8 sizes = SizeOf(gem) == sizeof({{gem}}) && SizeOf(shapes.items[0]) == sizeof({{shape}}) && SizeOf(pool.slots[0]) == sizeof({{actor}}) ? 1 : 0;
            done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;
}
