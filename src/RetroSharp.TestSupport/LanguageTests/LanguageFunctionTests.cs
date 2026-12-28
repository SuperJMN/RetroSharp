namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The language's functions compile and run alike on every target: static and inline helpers, ref
/// aggregates, default and named arguments, receivers and class methods. Where a function
/// names what a simpler program spells out, both build the same ROM. Each target project derives a
/// sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class LanguageFunctionTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// A function with scalar parameters of both widths, large enough for a target to emit it once and call it
    /// (#3485), called with different run-time arguments.
    /// </summary>
    internal const string TwoCallsOfOneFunction = """
        static class Tally { static u16 words; static u8 bytes; static u8 calls; }
        void Add(u16 far, u8 near, bool twice)
        {
            Tally.words += far;
            Tally.bytes += near;
            if (twice)
            {
                Tally.words += far;
                Tally.bytes += near;
            }
            Tally.words += 1;
            Tally.words -= 1;
            Tally.calls++;
        }
        void Main()
        {
            u16 first = 300;
            u8 step = 5;
            Add(first, step, false);
            Add(first + 1000, step + 2, true);
            u16 words = Tally.words;
            u8 bytes = Tally.bytes;
            u8 calls = Tally.calls;
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Functions that return a value, which a target emits once (#3819), called inside expressions that hold an
    /// operand while the call runs, and in their own argument, from a <c>Main</c> longer than a small test bank. It
    /// leaves <c>sum=59 nested=102 wide=7136</c>.
    /// </summary>
    internal static string ValueCallsInsideExpressionsAcrossBanks { get; } = $$"""
        u8 Mix(u8 a, u8 b) => (u8)(a + b + a + b + a + b + a + a - b + b);
        u16 Wide(u16 a, u8 b) => (u16)(a + b + a + b + a + b + a + b + a + a);
        void Main()
        {
            u8 x = 3;
            u8 y = 4;
            u8 pad = 0;
            u16 big = 1000;
            u8 sum = x + Mix(x, y) + Mix(y, x);
            u8 nested = Mix(x, Mix(y, x));
            u16 wide = big + Wide(big, (u8)Wide(x, y));
        {{string.Concat(Enumerable.Repeat("    pad += 2;\n    pad -= 2;\n", 60))}}
            u8 done = 1;
            while (true) { }
        }
        """;

    // The fixture supplies the interrupt's write between the store and the condition.
    internal const string InterruptedRead = """
        struct Mailbox { u8 signal; u8 seen; u16 total; }
        void Check(ref Mailbox box, u8 value)
        {
            box.signal = value;
            if (box.signal == 42) { box.seen += 1; }
            box.total += value;
            box.total += value;
            box.total += value;
            box.total += value;
            box.total += value;
            box.total += value;
        }
        void Main()
        {
            Mailbox mailbox;
            Check(ref mailbox, 37);
            Check(ref mailbox, 99);
            u8 done = 1;
            while (true) { }
        }
        """;

    // The second call compares -108 with the unsigned word with the same bits.
    internal const string SharedLoop = """
        static class Tally { static i16 value; static u8 count; static u16 total; }
        void Collect(u16 seed, u16 limit)
        {
            Tally.value = (i16)(i8)(seed + 128);
            Tally.count = 0;
            do
            {
                Tally.count += 1;
                if (Tally.count == 2) { continue; }
                if (Tally.value < limit && !(Tally.value == limit))
                {
                    Tally.total += 1;
                }
                else
                {
                    Tally.total += 10;
                }
                if (Tally.count >= 4) { break; }
            } while (Tally.count < 7);
            if (limit <= Tally.value) { return; }
            Tally.total += 100;
        }
        void Main()
        {
            Collect(130, 1);
            Collect(20, 65428);
            u16 total = Tally.total;
            i16 last = Tally.value;
            u8 count = Tally.count;
            u8 done = 1;
            while (true) { }
        }
        """;

    internal const string SignedTable = """
        const i8 Deltas[] = [-3, 5];
        static class Tally { static i16 total; static u16 pad; }
        void Collect(u8 seed)
        {
            Tally.total += Deltas[seed];
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
        }
        void Main()
        {
            Collect(1);
            Collect(0);
            i16 total = Tally.total;
            u16 pad = Tally.pad;
            u8 done = 1;
            while (true) { }
        }
        """;

    // The supplied a in the inner call belongs to the outer invocation, even after evaluating 7.
    internal const string NestedDefault = """
        static class Tally { static u16 total; static u16 pad; static u16 converted; }
        u16 Mix(u16 a, u16 b = Mix(7, a)) =>
            a + b + a - a + a - a + a - a + b - b + b - b + b - b + a - a + b - b + a - a;
        void Collect(u16 seed)
        {
            Tally.total += Mix(seed);
            Tally.total += Mix(seed);
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.pad += seed;
            Tally.converted = (u16)(u8)-1;
        }
        void Main()
        {
            Collect(10);
            Collect(20);
            u16 total = Tally.total;
            u16 pad = Tally.pad;
            u16 converted = Tally.converted;
            u8 done = 1;
            while (true) { }
        }
        """;

    // Both caller and callee are shared. The left operand and the first argument of the outer
    // call are live across another call of the same body. The default refers to that first argument.
    internal static string NestedBankCalls { get; } = $$"""
        static class Tally { static u16 total; static u16 pad; }
        u16 Combine(u16 a, u16 b, u16 c = a + 1) =>
            a + b + c + a + b + c + a + b + c + a - b + b - c + c - a + a - b + b - c + c - a;
        void Collect(u16 seed)
        {
            Tally.total += Combine(seed, Combine(seed + 1, 2, 3));
        {{string.Concat(Enumerable.Repeat("    Tally.pad += seed;\n", 48))}}
        }
        void Main()
        {
            Tally.total = 300;
            Collect(10);
            Collect(20);
            u16 total = Tally.total;
            u16 pad = Tally.pad;
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// A function a target emits once whose <c>if</c> holds more code than a small test bank: the jump over it
    /// crosses banks. It leaves <c>words=2900 calls=2</c>.
    /// </summary>
    internal static string ASharedBodyWithAJumpAcrossBanks { get; } = $$"""
        static class Tally { static u16 words; static u8 calls; }
        void Add(u16 far, bool twice)
        {
            Tally.words += far;
            if (twice)
            {
        {{string.Concat(Enumerable.Repeat("        Tally.words += 1;\n        Tally.words -= 1;\n", 60))}}
                Tally.words += far;
            }
            Tally.calls++;
        }
        void Main()
        {
            u16 first = 300;
            Add(first, first == 0);
            Add(first + 1000, first != 0);
            u16 words = Tally.words;
            u8 calls = Tally.calls;
            u8 done = 1;
            while (true) { }
        }
        """;

    // Each call's arguments, a word among them, reach the body as that call gave them, whether the target expands
    // the function at each call or emits it once with its parameters in slots.
    [Fact]
    public void Two_calls_of_a_function_with_different_arguments_keep_their_values_apart()
    {
        Target.RunToDone(TwoCallsOfOneFunction).AssertValues("words=2900 bytes=19 calls=2");
    }

    /// <summary>
    /// A class whose method is large enough for a target to emit it once for each variable it is called on (#1479):
    /// two variables of Main's, each called twice, and a method that calls it on its own receiver.
    /// </summary>
    internal const string AMethodCalledOnTwoVariables = """
        struct Counter
        {
            u16 total;
            u8 calls;
            void Add(u16 amount, bool twice)
            {
                u16 whole = amount;
                if (twice)
                {
                    whole += amount;
                }
                total += whole;
                total += 1;
                total -= 1;
                calls++;
            }
            void AddBoth(u16 amount)
            {
                Add(amount, false);
                Add(amount, true);
            }
        }
        void Main()
        {
            Counter left;
            Counter right;
            u16 step = 300;
            left.Add(step, false);
            right.AddBoth(7);
            left.Add(step + 700, true);
            u16 leftTotal = left.total;
            u8 leftCalls = left.calls;
            u16 rightTotal = right.total;
            u8 rightCalls = right.calls;
            u8 done = 1;
            while (true) { }
        }
        """;

    // Each variable has a body of its own, so a call on one never writes the other, and a method's calls on its
    // own receiver are calls on the variable it was called on. The two bodies declare the same local.
    [Fact]
    public void A_method_shared_for_each_variable_it_is_called_on_keeps_the_variables_apart()
    {
        Assert.Superset(new HashSet<string> { "Add@left", "Add@right" }, Target.CalledFunctions(AMethodCalledOnTwoVariables).ToHashSet());
        Target.RunToDone(AMethodCalledOnTwoVariables).AssertValues("leftTotal=2300 leftCalls=2 rightTotal=21 rightCalls=2");
    }

    // A pool's elements have one body (#3805): a call that chooses its element at run time gives it the element's
    // index and writes that element alone, beside a call on a constant element, and so do the calls a method makes
    // on its own receiver and on a field of it, which has a body of its own. The last call changes the variable
    // that chose its element while the body runs.
    [Fact]
    public void A_method_shared_for_the_elements_of_a_pool_keeps_the_elements_apart()
    {
        const string source = """
            struct Cursor { u8 at; }
            struct Tally
            {
                u16 total;
                void Add(u16 amount, bool twice)
                {
                    u16 whole = amount;
                    if (twice)
                    {
                        whole += amount;
                    }
                    total += whole;
                    total += 1;
                    total -= 1;
                }
            }
            struct Counter
            {
                Tally tally;
                u8 calls;
                void Add(u16 amount, bool twice)
                {
                    tally.Add(amount, twice);
                    calls++;
                }
                void AddBoth(u16 amount)
                {
                    Add(amount, false);
                    Add(amount, true);
                }
                void AddAndMove(ref Cursor cursor, u16 amount)
                {
                    cursor.at = 0;
                    tally.Add(amount, false);
                    calls += 10;
                }
            }
            void Main()
            {
                Counter counters[3];
                u8 pick = 2;
                counters[pick].Add(300, false);
                pick = 0;
                counters[pick].AddBoth(7);
                counters[2].Add(1000, true);
                Cursor cursor;
                cursor.at = 1;
                counters[cursor.at].AddAndMove(ref cursor, 5);
                u8 at = cursor.at;
                u16 first = counters[0].tally.total;
                u8 firstCalls = counters[0].calls;
                u16 second = counters[1].tally.total;
                u8 secondCalls = counters[1].calls;
                u16 last = counters[2].tally.total;
                u8 lastCalls = counters[2].calls;
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Counter.Add@counters[]", "Tally.Add@counters[].tally" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("first=21 firstCalls=2 second=5 secondCalls=10 last=2300 lastCalls=2 at=0");
    }

    // A function that returns a value is one body too (#3819), and each call reads its own result: a byte, a word
    // and a bool as a condition, two calls in one expression, and a call whose argument calls the same function,
    // which writes the slots the outer call has already written; an enum, and a function whose body calls another
    // shared one. Two different functions meet in the forms a target evaluates in an order of its own: a comparison
    // as a value, an element and what it is assigned, a for loop's three parts, and an operand a constant leaves
    // out. Mix is 5a + 3b, Alt 6a + 2b, Wide 6a + 4b, Deep 13a + 8.
    [Fact]
    public void A_shared_function_that_returns_a_value_gives_each_call_its_own_result()
    {
        const string source = """
            u8 Mix(u8 a, u8 b) => (u8)(a + b + a + b + a + b + a + a - b + b);
            u8 Alt(u8 a, u8 b) => (u8)(a + a + a + b + b + a + a - b + b + a);
            u16 Wide(u16 a, u8 b) => (u16)(a + b + a + b + a + b + a + b + a + a);
            bool Between(u8 low, u8 value, u8 high) =>
                value >= low && value <= high && value != low + 20 && value != high + 20 && value != low + 40 && value != high + 40;
            enum Tone { Low, Mid, High }
            Tone Pick(u8 a, u8 b) => (u8)(a + b + a + b + a + b + a + b) > 30 ? Tone.High : (u8)(a + b + a + b) > 10 ? Tone.Mid : Tone.Low;
            u8 Deep(u8 a) => (u8)(Mix(a, 1) + Mix(1, a) + a + a + a + a + a);
            void Main()
            {
                u8 x = 3;
                u8 y = 4;
                u8 first = Mix(x, y);
                u8 second = Mix(y, first);
                u8 nested = Mix(x, Mix(y, x));
                u8 leftNested = Mix(Mix(y, x), x);
                u8 sum = Mix(x, 1) + Mix(1, y);
                u16 big = 1000;
                u16 wide = Wide(big, y);
                u16 wider = Wide(wide, x) + 1;
                u16 nestedWide = Wide(big, Mix(x, y)) + Wide(Wide(big, 1), 2);
                u16 keptWide = Wide(big, (u8)Wide(x, y));
                u8 hits = 0;
                if (Between(x, y, 9)) { hits += 1; }
                if (!Between(y, x, 9)) { hits += 2; }
                bool between = Between(first, second, 200);
                if (between) { hits += 4; }
                Tone tone = Pick(x, y);
                Tone loud = Pick(y, y + 1);
                if (tone == Tone.Mid && loud == Tone.High) { hits += 8; }
                u8 deep = Deep(x);
                u8 deeper = Deep(Deep(y));
                bool ordered = Mix(x, 8) > Alt(8, x);
                bool reversed = Alt(8, x) > Mix(x, 8);
                u8 cells[8];
                cells[2] = 0;
                cells[Mix(x, y) & 7] = Alt(y, x);
                cells[Alt(x, y) & 7] += Mix(y, x);
                u8 cell = cells[3];
                u8 added = cells[2];
                u8 loops = 0;
                for (u8 i = Mix(x, 0) & 1; i < (Alt(x, y) & 3); i += Deep(x) | 1) { loops += 1; }
                if (true || Between(y, x, 9)) { hits += 16; }
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Mix", "Alt", "Wide", "Between", "Pick", "Deep" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("first=27 second=101 nested=102 leftNested=154 sum=35 wide=6016 wider=36109 nestedWide=42140 keptWide=6136 hits=31 deep=47 deeper=20 ordered=0 reversed=1 cell=30 added=29 loops=1");
    }

    // A value function computed by statements is one body too (#3825), and each call reads its own result where its
    // statement keeps it: a byte, a word, a bool as a condition and an enum, from a return before, inside and after a
    // loop; two calls in one expression, a call whose argument calls the same function, a for loop's initializer, a
    // default and named arguments, a method on a variable of Main, and a function whose body calls another shared
    // one. Take as a statement of its own runs for what it does. Small, which is inline, and Once, called once, stay
    // copies: Once returns inside a loop and names a local as its caller names the one the call fills. Scale is a - b when a > b, else
    // a * b + b, or 200 once the product passes 100; Wide is 4a + 2b, or a when b is 0; Deep is Scale(a, 1) +
    // Scale(1, a) + a.
    [Fact]
    public void A_shared_function_computed_by_statements_gives_each_call_its_own_result()
    {
        const string source = """
            enum Tone { Low, Mid, High }
            u8 Scale(u8 a, u8 b = 1)
            {
                if (a > b) { return (u8)(a - b); }
                u8 total = 0;
                for (u8 i = 0; i < b; i += 1)
                {
                    total += a;
                    if (total > 100) { return 200; }
                }
                return (u8)(total + b);
            }
            u16 Wide(u16 a, u8 b)
            {
                u16 total = a;
                if (b == 0) { return total; }
                total += a;
                total += b;
                total += a;
                total += b;
                return (u16)(total + a);
            }
            bool Between(u8 low, u8 value, u8 high)
            {
                if (value < low) { return false; }
                if (value > high) { return false; }
                return value != low + 20 && value != high + 20 && value != low + 40 && value != high + 40;
            }
            Tone Pick(u8 a, u8 b)
            {
                u8 total = (u8)(a + b + a + b);
                if (total > 30) { return Tone.High; }
                if (total > 10) { return Tone.Mid; }
                return Tone.Low;
            }
            u8 Deep(u8 a)
            {
                u8 left = Scale(a, 1);
                u8 right = Scale(1, a);
                if (left > right) { return left; }
                return (u8)(left + right + a);
            }
            inline u8 Small(u8 a)
            {
                if (a > 3) { return 1; }
                return 2;
            }
            u8 Once(u8 a)
            {
                u8 once = 0;
                for (u8 i = 0; i < 9; i += 1)
                {
                    once += a;
                    if (once > 10) { return once; }
                }
                return 0;
            }
            struct Counter
            {
                u8 count;
                u8 Take(u8 amount)
                {
                    if (amount > count)
                    {
                        u8 had = count;
                        count = 0;
                        return had;
                    }
                    count -= amount;
                    count += amount;
                    count -= amount;
                    return amount;
                }
            }
            void Main()
            {
                u8 x = 3;
                u8 y = 4;
                u8 first = Scale(x, y);
                u8 second = 0;
                second = Scale(y, first);
                u8 nested = Scale(x, Scale(y, x));
                u8 sum = Scale(x, 1) + Scale(1, y);
                u8 capped = Scale(30, 40);
                u8 byDefault = Scale(x);
                u8 named = Scale(b: y, a: x);
                u16 big = 1000;
                u16 wide = Wide(big, y);
                u16 wider = Wide(wide, x) + 1;
                u16 flat = Wide(big, 0);
                u8 hits = 0;
                if (Between(x, y, 9)) { hits += 1; }
                if (!Between(y, x, 9)) { hits += 2; }
                bool between = Between(first, second, 200);
                if (between) { hits += 4; }
                Tone tone = Pick(x, y);
                Tone loud = Pick(y, 12);
                if (tone == Tone.Mid && loud == Tone.High) { hits += 8; }
                u8 deep = Deep(x);
                u8 deeper = Deep(Deep(y));
                Counter counter;
                counter.count = 10;
                u8 took = counter.Take(y);
                counter.Take(1);
                u8 again = counter.Take(9);
                u8 left = counter.count;
                u8 loops = 0;
                for (u8 i = Scale(x, 1); i < 4; i += 1) { loops += 1; }
                u8 small = Small(x) + Small(y);
                u8 once = Once(y);
                u8 done = 1;
                while (true) { }
            }
            """;

        var called = Target.CalledFunctions(source).ToHashSet();
        Assert.Superset(new HashSet<string> { "Scale", "Wide", "Between", "Pick", "Deep", "Take@counter" }, called);
        Assert.DoesNotContain("Small", called);
        Assert.DoesNotContain("Once", called);
        Target.RunToDone(source).AssertValues("first=16 second=80 nested=2 sum=10 capped=200 byDefault=2 named=16 wide=4008 wider=16039 flat=1000 hits=15 deep=11 deeper=59 took=4 again=5 left=0 loops=2 small=3 once=12");
    }

    // A call of a value function computed by statements that stays a copy costs what the copy of an inline one
    // costs, which the frontend expands (#3825): a function with one return at its end ends where its code ends, so
    // the condition that follows reads the value just stored without loading it again, and both programs are one ROM.
    [Fact]
    public void A_copy_of_a_function_computed_by_statements_builds_the_rom_of_an_inline_ones()
    {
        const string source = """
            static class Tally { static u8 calls; }
            bool Near(u8 x, u8 y)
            {
                Tally.calls += 1;
                return x == y;
            }
            void Main()
            {
                u8 seed[2];
                bool near = Near(seed[0], seed[1]);
                if (near) { seed[1] = 1; }
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Equal(Target.Compile(source.Replace("bool Near", "inline bool Near")), Target.Compile(source));
    }

    // A call of a shared body stands among the SDK's operations in the order the program runs them: before and
    // after an operation of the same expression, with an operation inside the body, which runs at each call, and
    // before a shared void function, as its argument too. A body's operations are read wherever its calls stand,
    // also where they only choose the element a field is written or read of, or are a condition. No pad buttons are held during this run.
    [Fact]
    public void A_shared_function_that_returns_a_value_keeps_its_place_among_sdk_operations()
    {
        const string source = """
            [intrinsic("pad_read")]
            extern u8 Pad();
            u8 Mix(u8 a, u8 b) => (u8)(a + b + a + b + a + b + a + a - b + b);
            u8 Timed(u8 a, u8 b) => (u8)((Pad() & 128) + a + b + a + b + a + b + a + a - b + b);
            u8 TimedLeft(u8 a) => (u8)(((Pad() & 128) + a + a + a + a + a + a + a + a + a) & 1);
            u8 TimedRight(u8 a) => (u8)(((Pad() & 128) + a + a + a + a + a + a + a + a + a + 1) & 1);
            bool TimedOdd(u8 a) => (((Pad() & 128) + a + a + a + a + a + a + a + a + a) & 1) != 0;
            struct Cell { u8 value; }
            static class Tally { static u8 total; }
            void Add(u8 amount)
            {
                u8 scratch = amount;
                scratch += 2;
                Tally.total += scratch;
                Tally.total += scratch;
                Tally.total += scratch;
            }
            void Main()
            {
                u8 x = 3;
                u8 y = 4;
                u8 early = (Pad() & 128) + Mix(x, y);
                u8 late = Mix(y, x) + (Pad() & 128);
                u8 timed = Timed(x, y) + Timed(y, x);
                u8 both = Timed(x, 1) + (Pad() & 128) + Mix(1, y);
                Add(Mix(x, y));
                Add(late);
                u8 total = Tally.total;
                Cell grid[2];
                grid[TimedLeft(x)].value = 7;
                grid[TimedLeft(y)].value = 9;
                u8 odd = grid[TimedRight(y)].value;
                u8 even = grid[TimedRight(x)].value;
                u8 odds = 0;
                if (TimedOdd(x)) { odds += 1; }
                if (TimedOdd(y)) { odds += 2; }
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Mix", "Timed", "Add", "TimedLeft", "TimedRight", "TimedOdd" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("early=27 late=29 timed=56 both=35 total=180 odd=7 even=9 odds=1");
    }

    // A shared function's argument is evaluated at its call, into the body's slot, before the body runs: a scene query
    // given to it runs there, once a call, among the SDK operations around the call (#1381). Column 0's bottom tile is
    // solid and column 1's is not.
    [Fact]
    public void A_shared_function_given_a_scene_query_evaluates_it_at_each_call()
    {
        const string source = """
            static class Tally { static u8 hits; static u8 calls; }
            void Count(bool hit)
            {
                if (hit)
                {
                    Tally.hits += 1;
                    Tally.hits += 2;
                    Tally.hits += 4;
                }
                Tally.calls += 1;
            }
            void Main()
            {
                Scene.Column(0, 1, 1);
                Scene.Column(1, 1, 1);
                Scene.Flags(0, 0, 1);
                Scene.Flags(1, 0, 0);
                Scene.Map(2, 0, 2);
                Count(Scene.AabbTiles(0, 8, 8, 8, 1));
                Count(Scene.AabbTiles(8, 8, 8, 8, 1));
                u8 hits = Tally.hits;
                u8 calls = Tally.calls;
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Contains("Count", Target.CalledFunctions(source));
        Target.RunToDone(source).AssertValues("hits=7 calls=2");
    }

    // An SDK call no run reaches, past a `return`, is left out: the program builds, to the ROM of the program without
    // the call (#3622), whether the call is a statement, a camera step on the other axis or a query whose value is
    // stored. A target reads what a call does from the call it emits, so a call it never emits is never read.
    [Theory]
    [InlineData("Video.WaitVBlank();")]
    [InlineData("Camera.SetPosition(0, x);")]
    [InlineData("x = Scene.AabbTiles(0, 8, 8, 8, 1) ? 1 : 2;")]
    public void An_sdk_call_past_a_return_builds_and_adds_nothing_to_the_rom(string unreachable)
    {
        const string source = """
            void Main()
            {
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Flags(1, 0, 0);
                Scene.Map(2, 10, 2);
                Camera.Init(2, 10, 2);
                u8 x = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    x += 1;
                    Camera.SetPosition(x, 0);
                    Camera.Apply();
                    if (x == 200)
                    {
                        return;
                        UNREACHABLE
                    }
                }
            }
            """;

        Assert.Equal(Target.Compile(source.Replace("UNREACHABLE", "")), Target.Compile(source.Replace("UNREACHABLE", unreachable)));
    }

    // A value method on a pool's slot chosen at run time shares the body for the array's elements, as a void one
    // does (#3805): each call gives the element's index and reads that element's value. A shared function also
    // chooses the element a field is written and read of. Score is 3 health + 3 bonus + 4 mode, Slot 9a & 1.
    [Fact]
    public void A_value_method_shared_for_the_elements_of_a_pool_reads_the_element_each_call_chooses()
    {
        const string source = """
            struct Foe
            {
                u8 mode;
                u8 health;
                u8 Score(u8 bonus) => (u8)(health + bonus + health + bonus + health + bonus + mode + mode + mode + mode);
            }
            u8 Slot(u8 a) => (u8)((a + a + a + a + a + a + a + a + a) & 1);
            void Main()
            {
                Foe foes[3];
                foes[0].mode = 1;
                foes[0].health = 2;
                foes[1].mode = 3;
                foes[1].health = 5;
                foes[2].mode = 7;
                foes[2].health = 11;
                u8 pick = 1;
                u8 middle = foes[pick].Score(1);
                pick = 2;
                u8 last = foes[pick].Score(pick);
                pick = 0;
                u8 head = foes[pick].Score(0);
                u8 one = 1;
                foes[Slot(one)].mode = 9;
                u8 seen = foes[Slot(one)].mode;
                u8 after = foes[pick].Score(one);
                foes[Slot(one)].health = foes[pick].Score(2);
                u8 stored = foes[1].health;
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Score@foes[]", "Slot" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("middle=30 last=67 head=10 seen=9 after=13 stored=16");
    }

    // A function expanded at each call that uses a parameter as an index gives a constant element in each copy
    // (#3805): the two copies on one element share that element's body, beside the copy on another element, and a
    // second parameter given a constant element is that element in every copy.
    [Fact]
    public void A_constant_that_reaches_an_index_through_an_expanded_function_is_that_element()
    {
        const string source = """
            struct Tally
            {
                u16 total;
                u8 calls;
                void Add(u16 amount)
                {
                    u16 twice = amount + amount;
                    u16 back = twice - amount;
                    total += back;
                    total += 1;
                    total -= 1;
                    calls++;
                }
            }
            struct Pool
            {
                Tally tallies[4];
                Tally sums[2];
                inline void AddAt(u8 which, u16 amount) { tallies[which].Add(amount); }
                inline void SumAt(u8 which) { Sum(tallies[which], ref sums[1]); }
            }
            void Sum(Tally from, ref Tally into)
            {
                into.total += from.total;
                into.calls += from.calls;
                into.total += 1;
                into.total -= 1;
                into.calls += 2;
                into.calls -= 2;
            }
            void Main()
            {
                Pool pool;
                pool.AddAt(1, 500);
                pool.AddAt(2, 6);
                pool.AddAt(1, 70);
                pool.SumAt(1);
                pool.SumAt(2);
                u16 sum = pool.sums[1].total;
                u8 sumCalls = pool.sums[1].calls;
                u16 first = pool.tallies[1].total;
                u8 firstCalls = pool.tallies[1].calls;
                u16 second = pool.tallies[2].total;
                u8 secondCalls = pool.tallies[2].calls;
                u16 untouched = pool.tallies[0].total;
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Equal(["Add@pool.tallies[1]"], Target.CalledFunctions(source));
        Target.RunToDone(source).AssertValues("first=570 firstCalls=2 second=6 secondCalls=1 untouched=0 sum=576 sumCalls=3");
    }

    // A shared body takes its locals above those live at each of its calls: the locals of the body that calls it,
    // which it reads again after the calls, and those of the block of Main that calls it.
    [Fact]
    public void A_shared_body_called_from_another_leaves_its_callers_locals_as_they_were()
    {
        const string source = """
            struct Counter
            {
                u16 total;
                void Add(u16 amount)
                {
                    u16 twice = amount + amount;
                    u16 back = twice - amount;
                    total += back;
                    total += 1;
                    total -= 1;
                }
                void AddAround(u16 amount)
                {
                    u8 kept = 7;
                    u16 held = amount + 1;
                    Add(held);
                    Add(amount);
                    total += kept;
                    total += held;
                }
            }
            void Main()
            {
                Counter counter;
                u16 inBlock = 0;
                u16 total = 0;
                u8 done = 0;
                counter.AddAround(100);
                {
                    u16 mine = 40;
                    u16 other = 2;
                    counter.Add(mine);
                    counter.AddAround(200);
                    inBlock = mine + other;
                }
                total = counter.total;
                done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Add@counter", "AddAround@counter" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("total=958 inBlock=42");
    }

    // The parameters of a shared body take bytes of RAM of their own. A program whose variables leave no room for
    // them is compiled with the function expanded, as it fits, while the function with no parameter keeps its body,
    // and one with a byte less to hold shares both.
    [Fact]
    public void A_program_with_no_ram_left_for_a_shared_bodys_parameters_expands_the_function_and_runs()
    {
        static string Source(long filled)
        {
            var chunks = new List<string>();
            var remaining = filled;
            for (var index = 0; remaining > 0; index++)
            {
                var size = Math.Min(250, remaining);
                chunks.Add($"                u8 fill{index}[{size}];");
                remaining -= size;
            }

            return $$"""
                struct Counter
                {
                    u16 total;
                    void Add(u8 amount)
                    {
                        total += amount;
                        total += amount;
                        total += 1;
                        total -= 1;
                        total -= amount;
                    }
                    void Rest()
                    {
                        total += 2;
                        total += 3;
                        total -= 2;
                        total -= 3;
                    }
                }
                void Main()
                {
                    Counter counter;
                {{string.Join("\n", chunks)}}
                    u8 step = 5;
                    counter.Add(step);
                    counter.Rest();
                    step += 2;
                    counter.Add(step);
                    counter.Rest();
                    u16 total = counter.total;
                    u8 done = 1;
                    while (true) { }
                }
                """;
        }

        // Find the largest filler that still compiles (with Add expanded), across one or two user RAM regions.
        Assert.Throws<CapacityExceededException>(() => Target.Build(Source(9000)));
        var low = 0L;
        var high = 9000L;
        while (low + 1 < high)
        {
            var mid = (low + high) / 2;
            if (Builds(Source(mid))) low = mid;
            else high = mid;
        }

        var most = low;
        Assert.Equal(["Rest@counter"], Target.CalledFunctions(Source(most)));
        Target.RunToDone(Source(most)).AssertValues("total=12");
        Assert.Contains("Add@counter", Target.CalledFunctions(Source(most - 1)));
        Target.RunToDone(Source(most - 1)).AssertValues("total=12");
    }

    // A shared body's locals must avoid the union of bytes live at every call of it, where an inline copy only avoids
    // the bytes live at its own call: two sibling calls whose live spans cover disjoint halves of user-locals both fit
    // when expanded (the second reuses the hole left before its live span), while the shared body's union leaves fewer
    // than the 101 bytes Churn's work[] needs. A program that only fits expanded is compiled so, and one with room for
    // the body shares it.
    [Fact]
    public void A_program_with_no_ram_left_for_a_shared_bodys_locals_expands_the_function_and_runs()
    {
        static string Source(long half) => $$"""
            struct Counter
            {
                u16 total;
                u8 calls;
                void Churn()
                {
                    u8 work[108];
                    work[0] = calls;
                    work[107] = work[0] + 1;
                    total += work[107];
                    total += 1;
                    total -= 1;
                    calls++;
                }
            }
            void Main()
            {
                Counter counter;
                {
                    u8 holdA[{{half}}];
                    holdA[0] = 1;
                    counter.Churn();
                    counter.total += holdA[0] - 1;
                }
                {
                    u8 pad[{{half}}];
                    u8 holdB[{{half}}];
                    pad[0] = 1;
                    holdB[0] = pad[0];
                    counter.Churn();
                    counter.total += holdB[0] - 1;
                }
                u16 total = counter.total;
                u8 done = 1;
                while (true) { }
            }
            """;
        var capacity = Assert.Throws<CapacityExceededException>(() => Target.Build(Source(200))).Capacity;
        // Two disjoint live halves leave < 108 bytes above their union and Main's own locals for the shared body, while
        // each inline call has at least 108 bytes free (above holdA at the first call, and in pad's released hole at the
        // second). Each half and the shared body's 108 bytes exceed any target's fast-locals high-RAM pool (107 bytes on
        // the Game Boy), so all of them take user locals.
        var tightHalf = (capacity - 6) / 2;

        Assert.DoesNotContain("Churn@counter", Target.CalledFunctions(Source(tightHalf)));
        Target.RunToDone(Source(tightHalf)).AssertValues("total=3");
        Assert.Contains("Churn@counter", Target.CalledFunctions(Source(tightHalf - 60)));
        Target.RunToDone(Source(tightHalf - 60)).AssertValues("total=3");
    }

    [Fact]
    public void A_default_can_write_an_earlier_value_parameter_without_changing_the_caller()
    {
        const string source = """
            inline u8 Sum(u8 x, u8 y = (x = x + 1), u8 z = x + y) => x + y + z;
            void Main()
            {
                u8 x = 20;
                u8 n = 2;
                u8 local = Sum(n);
                u8 literal = Sum(3);
                u8 effect = Sum(x: (n = n + 2));
                u8 done = 1;
                while (true) { }
            }
            """;

        Target.RunToDone(source).AssertValues("x=20 n=4 local=12 literal=16 effect=20");
    }

    [Fact]
    public void An_expression_helper_can_write_its_parameter_without_changing_the_caller()
    {
        const string source = """
            inline u8 Step(u8 p) => (p = p + 3) + p;
            inline u8 Replace(u8 p) => p + (p = 10);
            void Main()
            {
                u8 x = 5;
                u8 direct = Step(x);
                u8 computed = Step(x + 1);
                u8 literal = Step(7);
                u8 before = Replace(x);
                u8 done = 1;
                while (true) { }
            }
            """;

        Target.RunToDone(source).AssertValues("x=5 direct=16 computed=18 literal=20 before=15");
    }

    // Expanded call binding preserves evaluation order under same-type ref/global aliasing, omitted defaults that write,
    // pure helper calls that read storage alongside a sibling field, and indexed lvalue assignments inside expressions.
    [Fact]
    public void An_expanded_call_keeps_aliasing_and_indexed_assignment_arguments_exact()
    {
        const string source = """
            struct Inner { u8 x; u8 y; }
            struct Pair { Inner a; Inner b; }
            struct Box { u8 x; u8 y; }
            static class G
            {
                static Box g;
                static Pair p;
            }
            inline u8 SetGlobalAndUse(u8 v) { G.g.x = 99; return v; }
            inline u8 SetRefAndUse(ref Box dst, u8 v) { dst.x = 99; return v; }
            void MutateDefault(u8 d = (G.g.x = 99)) { }
            inline u8 CallDefaultAndUse(u8 v) { MutateDefault(); return v; }
            inline u8 ReadA() => G.p.a.x;
            inline u8 SetPairAAndUse(u8 v) { G.p.a.x = 99; return v; }
            u8 RunSameStruct(ref Box b) => SetGlobalAndUse(b.x + 1);
            u8 RunTwoRefs(ref Box a, ref Box b) => SetRefAndUse(ref b, a.x + 1);
            inline i16 Twice(i16 v) => v + v;
            void Main()
            {
                G.g.x = 10;
                u8 outSameStruct = RunSameStruct(ref G.g);
                G.g.x = 20;
                u8 outTwoRefs = RunTwoRefs(ref G.g, ref G.g);
                G.g.x = 10;
                u8 outDefaultWrite = CallDefaultAndUse(G.g.x + 1);
                G.p.a.x = 10;
                G.p.b.y = 5;
                u8 outPureRead = SetPairAAndUse(ReadA() + G.p.b.y);
                i16 arr[4];
                u8 i = 0;
                i16 outIdxAssign = Twice((arr[i] = 300) * 2);
                i16 arr0 = arr[0];
                u8 done = 1;
                while (true) { }
            }
            """;

        Target.RunToDone(source).AssertValues("outSameStruct=11 outTwoRefs=21 outDefaultWrite=11 outPureRead=15 outIdxAssign=1200 arr0=300");
    }

    private bool Builds(string source)
    {
        try
        {
            Target.Build(source);
            return true;
        }
        catch (CapacityExceededException)
        {
            return false;
        }
    }

    /// <summary>
    /// A function large enough for a target to emit it once, called with an argument whose value calls it again.
    /// </summary>
    internal const string AnArgumentCallsTheSameFunction = """
            static class Tally { static u8 left; static u8 right; }
            void Put(u8 x, u8 y)
            {
                Tally.left += x;
                Tally.right += y;
                Tally.left += x;
                Tally.right += y;
                Tally.left -= x;
                Tally.right -= y;
            }
            u8 Next(u8 value)
            {
                Put(value, value);
                return value + 1;
            }
            void Main()
            {
                u8 start = 20;
                Put(1, Next(start));
                u8 left = Tally.left;
                u8 right = Tally.right;
                u8 done = 1;
                while (true) { }
            }
            """;

    // An argument computed by a function that itself calls the callee is computed before the call's own arguments
    // are in place: the inner call's parameters do not replace the outer call's.
    [Fact]
    public void An_argument_whose_value_calls_the_same_function_leaves_the_outer_calls_arguments()
    {
        Target.RunToDone(AnArgumentCallsTheSameFunction).AssertValues("left=21 right=41");
    }

    // A shared body's parameter slots are named by the compiler, apart from every name a program can write: neither
    // another function and parameter that spell the same joined name nor a local of that name shares a slot's bytes.
    [Fact]
    public void Names_a_program_writes_never_reach_another_functions_parameter()
    {
        const string source = """
            static class Tally { static u8 left; static u8 right; }
            void Put(u8 x__p_y)
            {
                Tally.left += x__p_y;
                Tally.left += x__p_y;
                Tally.left += x__p_y;
                Tally.left -= x__p_y;
                Tally.left -= x__p_y;
            }
            void Put__p_x(u8 y)
            {
                Put(y + 1);
                Tally.right += y;
                Tally.right += y;
                Tally.right += y;
                Tally.right -= y;
                Tally.right -= y;
            }
            void Main()
            {
                u8 Put__p_x__p_y = 9;
                u8 start = 20;
                Put__p_x(start);
                Put__p_x(start + 10);
                Put(start);
                u8 left = Tally.left;
                u8 right = Tally.right;
                u8 kept = Put__p_x__p_y;
                u8 done = 1;
                while (true) { }
            }
            """;

        Assert.Superset(new HashSet<string> { "Put", "Put__p_x" }, Target.CalledFunctions(source).ToHashSet());
        Target.RunToDone(source).AssertValues("left=72 right=50 kept=9");
    }

    // A local named like its class hides nothing of the method: there 'player.x' is the local's field, and every
    // unqualified field, index and call of the method still reaches the receiver, which has no name its author writes.
    [Fact]
    public void A_local_named_like_its_class_leaves_the_unqualified_members_to_the_receiver()
    {
        var run = Target.RunToDone("""
            struct Counter { u8 count; void Inc() { count++; } }
            struct Spot { u8 x; }
            struct Player
            {
                u8 x;
                u8 copy;
                u8 items[2];
                Counter counter;
                void Bump() { x += 1; }
                void Tick()
                {
                    Spot player;
                    player.x = 50;
                    x = 3;
                    x <<= 1;
                    Bump();
                    items[1] = 7;
                    counter.Inc();
                    copy = player.x;
                }
            }
            void Main()
            {
                Player hero;
                hero.x = 9;
                hero.Tick();
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("hero.x=7 hero.copy=50 hero.items[1]=7 hero.counter.count=1");
    }

    // A function named like an instance method of a class is a separate function, as in C#: a call with no receiver
    // outside the class reaches the function, and one inside the class reaches the method. So is the entry point: an
    // instance method named Main is an ordinary method, and the program starts at the free Main.
    [Fact]
    public void A_function_named_like_an_instance_method_is_reached_by_a_call_with_no_receiver()
    {
        var run = Target.RunToDone("""
            struct Hero
            {
                u8 hp;
                u8 hits;
                u8 started;
                void Hit() { hp = 1; hits++; }
                void Act() { Hit(); }
                void Main() { started = 1; }
            }
            u8 Hit() => 5;
            void Main()
            {
                Hero hero;
                hero.Hit();
                hero.Act();
                hero.Main();
                u8 value = Hit();
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("hero.hp=1 hero.hits=2 hero.started=1 value=5");
    }

    [Fact]
    public void Executes_a_qualified_chain_of_static_pure_helpers()
    {
        const string source = """
            static class Geometry
            {
                static inline pure bool Axis(i16 a, i16 b) => a < b;
                static inline pure bool Rect(i16 a, i16 b) => Geometry.Axis(a, b);
            }
            inline pure bool Overlap(i16 a, i16 b) => Geometry.Rect(a, b);

            void Main() {
                Video.Init();
                i16 low = 1;
                i16 high = 2;
                bool hit = Overlap(low, high);
                bool miss = Overlap(high, low);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("hit=1 miss=0");
    }

    [Fact]
    public void Inline_statement_value_helper_mutates_and_returns_without_call_abi()
    {
        const string source = """
            struct State { u8 value; }
            struct Cursor { u8 index; u8 captures; }
            void Add(ref State target, u8 amount) { target.value += amount; }
            inline bool Try(ref State target, bool act, ref Cursor cursor, u8 amount)
            {
                u8 fresh = amount;
                cursor.captures++;
                if (act) { Add(target: ref target, amount: fresh); }
                return act;
            }
            void Main()
            {
                Video.Init();
                State states[2];
                Cursor cursor;
                states[0].value = 10;
                states[1].value = 20;
                cursor.index = 0;
                bool trueResult = Try(target: ref states[cursor.index], act: true, cursor: ref cursor, amount: 3);
                u8 selectedAfterTrue = states[0].value;
                u8 neighborAfterTrue = states[1].value;
                cursor.index = 0;
                bool falseResult = Try(ref states[cursor.index], false, ref cursor, 9);
                u8 selectedAfterFalse = states[0].value;
                State local;
                local.value = 4;
                bool localResult = Try(ref local, true, ref cursor, 2);
                u8 localAfter = local.value;
                u8 captureCount = cursor.captures;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var build = Target.Build(source);

        Target.RunToDone(build).AssertValues(
            "trueResult=1 falseResult=0 localResult=1 selectedAfterTrue=13 neighborAfterTrue=20 selectedAfterFalse=13 localAfter=6 captureCount=3");
        Assert.DoesNotContain("Try", Target.CalledFunctions(source));
        Assert.DoesNotContain(build.Variables, variable => variable.Name.StartsWith("Try__", StringComparison.Ordinal));
        Assert.Equal(3, build.Variables.Count(variable => variable.Name.Contains("$substitution_Try_", StringComparison.Ordinal) && variable.Name.EndsWith("_fresh", StringComparison.Ordinal)));
    }

    // Covers a named local and an operand expression that an SDK call stores in a local, in a helper called twice (#1993).
    [Fact]
    public void Inlined_user_function_locals_are_unique_per_call()
    {
        const string source = """
            void apply_camera(u8 x) {
                u8 scratch = x;
                Camera.SetPosition(scratch * 3, 0);
                return;
            }

            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(2, 10, 2);
                Camera.Init(2, 10, 2);
                apply_camera(14);
                apply_camera(15);
                return;
            }
            """;

        _ = Target.Build(source);
    }

    // A call has the type its declaration returns, an extern one too: the camera's X, a target intrinsic declared i16,
    // is a signed word beside byte operands, so the camera at the world's left edge minus one is negative.
    [Fact]
    public void A_call_of_a_word_intrinsic_compares_as_the_signed_word_its_declaration_returns()
    {
        const string source = """
            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(2, 10, 2);
                Camera.Init(2, 10, 2);
                u8 negative = portable2d_camera_x() - 1 < 0 ? 1 : 0;
                u8 wide = portable2d_camera_x() > 255 ? 1 : 0;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("negative=1 wide=0");
    }

    // A word intrinsic in a byte context gives its low byte, as any word does: the camera's X past pixel 0, cast to u8
    // (#3367), over a scene as wide as every screen, where the camera starts at 0 (#3524).
    [Fact]
    public void A_word_intrinsic_in_a_byte_context_reads_its_low_byte()
    {
        const string source = """
            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(32, 10, 2);
                Camera.Init(32, 10, 2);
                Camera.SetPosition(5, 0);
                Camera.Apply();
                Video.WaitVBlank();
                Video.WaitVBlank();
                u8 low = (u8)Camera.X();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("low=5");
    }

    [Fact]
    public void Runtime_indexed_i8_field_compares_signed_against_positive_constant()
    {
        const string source = """
            const i8 TerminalVelocity = 5;
            struct EnemyState { i8 velocityY; u8 marker; }
            void Main()
            {
                Video.Init();
                EnemyState enemies[2];
                enemies[0].marker = 0;
                u8 runtimeIndex = enemies[0].marker;
                enemies[runtimeIndex].velocityY = -6;
                if (enemies[runtimeIndex].velocityY < TerminalVelocity)
                {
                    enemies[runtimeIndex].marker = 2;
                    enemies[runtimeIndex].velocityY++;
                }
                else
                {
                    enemies[runtimeIndex].marker = 1;
                }
                enemies[1].velocityY = -6;
                if (enemies[1].velocityY < TerminalVelocity)
                {
                    enemies[1].marker = 2;
                    enemies[1].velocityY++;
                }
                else
                {
                    enemies[1].marker = 1;
                }
                i8 indexedVelocity = enemies[runtimeIndex].velocityY;
                u8 indexedMarker = enemies[runtimeIndex].marker;
                i8 literalVelocity = enemies[1].velocityY;
                u8 literalMarker = enemies[1].marker;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("indexedVelocity=-5 indexedMarker=2 literalVelocity=-5 literalMarker=2");
    }

    [Fact]
    public void Indexed_ref_i8_addition_preserves_signed_runtime_value()
    {
        const string source = """
            type Pixel = i16;
            struct Probe { Pixel x; }
            struct Scratch { Pixel value; }
            void Move(ref Probe probe, i8 direction, ref Scratch scratch)
            {
                scratch.value = probe.x;
                probe.x = scratch.value + direction;
            }
            void Main()
            {
                Video.Init();
                Probe probes[2];
                Scratch scratch;
                i8 direction = 0;
                u8 index = 0;
                probes[index].x = 60;
                direction = -1;
                Move(ref probes[index], direction, ref scratch);
                Pixel indexedResult = probes[index].x;
                probes[1].x = 60;
                Move(ref probes[1], direction, ref scratch);
                Pixel constantResult = probes[1].x;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("indexedResult=59 constantResult=59");
    }

    [Fact]
    public void Substituted_i8_literal_preserves_signed_comparison_semantics()
    {
        const string source = """
            struct Result { u8 value; }
            void ApplyDirection(ref Result result, i8 direction)
            {
                result.value = direction > 0 ? 3 : direction < 0 ? 253 : 0;
            }
            void Main()
            {
                Video.Init();
                Result substituted;
                ApplyDirection(ref substituted, -1);
                u8 substitutedResult = substituted.value;
                i8 typedDirection = -1;
                i8 typedResult = typedDirection > 0 ? 3 : typedDirection < 0 ? -3 : 0;
                u8 unsignedDirection = 255;
                u8 unsignedResult = unsignedDirection > 0 ? 3 : unsignedDirection < 0 ? 253 : 0;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("substitutedResult=253 typedResult=-3 unsignedResult=3");
    }

    [Fact]
    public void Inline_helper_local_does_not_capture_same_named_argument()
    {
        const string source = """
            struct Result { u8 observed; u8 mutated; }
            inline void Capture(ref Result result, u8 screenX)
            {
                u8 probeX = screenX;
                result.observed = probeX;
                probeX += 1;
                result.mutated = probeX;
            }
            void Main()
            {
                Video.Init();
                Result result;
                u8 probeX = 37;
                Capture(ref result, probeX);
                u8 observed = result.observed;
                u8 mutated = result.mutated;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("observed=37 mutated=38");
    }

    // A local of a nested block, a loop or a case may hide a local, a parameter, a designation or a top-level constant of its name. It is seen
    // from its declaration on, so what declares it reads the one it hides: an initializer, whatever helper computes it, a
    // let, a const local and a range's end; and a sibling block's local that held its bytes before leaves nothing behind
    // (#2995).
    [Fact]
    public void A_local_that_hides_another_reads_the_hidden_one_in_its_initializer()
    {
        const string source = """
            struct Box { i16 left; i16 rows; }
            inline i16 Plus(i16 v) => v + 1;
            i16 Bump(i16 v) { i16 n = v; n += 1; return n; }
            Box Make(i16 left) { Box box; box.left = left + 1; box.rows = 3; return box; }
            struct Walk { u8 wx; }
            struct Fly { u8 wing; }
            union Phase(Walk, Fly);
            const i16 K = 4;
            void Main()
            {
                i16 x = 1;
                Box b;
                b.left = 7;
                { i16 x = 5; Box b; b.left = 9; }
                i16 plus = 0;
                i16 bump = 0;
                i16 made = 0;
                { i16 x = Plus(x); plus = x; }
                { i16 x = Bump(x); bump = x; }
                { Box b = Make(b.left); made = b.left; }
                i16 lets = 0;
                { let x = x + 3; lets = x; }
                u8 i = 3;
                u8 ranged = 0;
                for (u8 i in 0..i) { ranged += 1; }
                const i16 c = 2;
                i16 constant = 0;
                { const i16 c = c + 7; constant = c; }
                Phase p;
                p = Walk { wx: 12 };
                i16 walked = 0;
                switch (p) { case Walk w { { i16 w = Plus(w.wx); walked = w; } } case Fly f { } }
                i16 fromConstant = 0;
                { i16 K = 9; }
                { i16 K = Bump(K); fromConstant = K; }
                i16 outer = x;
                u8 done = 1;
                while (true) { }
            }
            """;

        Target.RunToDone(source).AssertValues(
            "plus=2 bump=2 made=8 lets=4 ranged=3 constant=9 walked=13 fromConstant=5 outer=1");
    }

    [Fact]
    public void Four_slot_fixed_collection_keeps_the_selected_element_and_evaluates_each_index_once() =>
        Target.RunToDone(CodegenResultCases.FourSlots).AssertValues(CodegenResultCases.FourSlotResults);

    [Fact]
    public void Indexed_ref_mutates_the_selected_element_once()
    {
        const string source = """
            struct State { u8 value; }
            struct Cursor { u8 index; }
            void Inner(ref State state) { state.value = 6; }
            void Mutate(ref State state, ref State alias, ref Cursor cursor)
            {
                u8 before = state.value;
                state.value = before + 1;
                cursor.index = 0;
                Inner(ref state);
                alias.value = 7;
                state.value += 1;
            }
            void Main()
            {
                Video.Init();
                State states[2];
                Cursor cursor;
                u8 directIndex = 0;
                states[1].value = 1;
                states[directIndex].value = 10;
                cursor.index = 1;
                Mutate(ref states[cursor.index], alias: ref states[cursor.index], cursor: ref cursor);
                u8 selected = states[1].value;
                u8 neighbor = states[directIndex].value;
                u8 capturedIndex = cursor.index;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.RunToDone(source).AssertValues("selected=8 neighbor=10 capturedIndex=0");
        Assert.DoesNotContain(Target.CalledFunctions(source), function => function is "Mutate" or "Inner");
    }

    [Fact]
    public void Explicit_ref_aggregate_parameter_mutates_caller()
    {
        const string source = """
            struct State { u8 value; }
            void Set(ref State state) { state.value = 7; }
            void Main() {
                Video.Init();
                State state;
                Set(ref state);
                u8 observed = state.value;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).RunUntil("observed", 7);
    }

    [Fact]
    public void Explicit_ref_aggregate_supports_forwarding_receivers_and_reads()
    {
        const string source = """
            struct State { u8 value; }
            void Touch(this State state) { state.value += 1; }
            void Inner(ref State state) { state.value = 7; }
            void Outer(ref State state) { Inner(state: ref state); state.Touch(); }
            u8 Read(State state) => state.value;
            void Main() { Video.Init(); State state; Outer(ref state); u8 observed = Read(state); }
            """;

        _ = Target.Compile(source);
    }

    [Fact]
    public void Explicit_ref_forwarding_substitutes_the_caller_identifier()
    {
        const string source = """
            struct State { u8 value; }
            void Inner(ref State target) { target.value = 9; }
            void Outer(ref State alias) { Inner(ref alias); }
            void Main() {
                Video.Init();
                State caller;
                Outer(ref caller);
                u8 observed = caller.value;
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Target.Run(source).RunUntil("observed", 9);
    }

    [Theory]
    [InlineData("void Set(ref u8 state) { } void Main() { Video.Init(); u8 state; Set(ref state); }", DiagnosticCodes.FixedAggregateRefViolation, "Helper 'Set' parameter 'state' uses ref")]
    [InlineData("void Set(ref State state) { } void Main() { Video.Init(); State states[2]; Set(ref states); }", DiagnosticCodes.CallArgumentMismatch, "'states' is a whole array; pass one element with 'ref states[index]' instead.")]
    [InlineData("void Set(ref State state) { } void Forward(State state) { Set(ref state); } void Main() { Video.Init(); State state; Forward(state); }", DiagnosticCodes.FixedAggregateRefViolation, "Helper 'Forward' parameter 'state' is read-only at ref forwarding to helper 'Set' parameter 'state'; declare 'ref State state' and pass 'ref state'.")]
    public void Explicit_ref_aggregate_diagnostics_name_helper_and_parameter(string functions, string expectedCode, string expected)
    {
        var source = $"struct State {{ u8 value; }} {functions}";

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), expectedCode);

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Compiles_parameterless_user_functions_like_inline_video_blocks()
    {
        const string directSource = """
            void Main() {
                Video.Init();
                Palette.Set(0, 0);
                Palette.Set(1, 1);
                Tilemap.Set(8, 7, 1);
                Tilemap.Set(9, 7, 2);
                Video.Present();
            }
            """;

        const string functionSource = """
            void setup_palette() {
                Palette.Set(0, 0);
                Palette.Set(1, 1);
                return;
            }

            void draw_mark() {
                Tilemap.Set(8, 7, 1);
                Tilemap.Set(9, 7, 2);
                return;
            }

            void Main() {
                Video.Init();
                setup_palette();
                draw_mark();
                Video.Present();
            }
            """;

        Assert.Equal(Target.Compile(directSource), Target.Compile(functionSource));
    }

    [Fact]
    public void Compiles_parameterized_static_user_functions_like_inline_video_blocks()
    {
        const string directSource = """
            void Main() {
                Video.Init();
                Tilemap.Set(14, 12, 1);
                Tilemap.Set(15, 12, 2);
                Video.Present();
            }
            """;

        const string functionSource = """
            void draw_tile(u8 x, u8 tile) {
                Tilemap.Set(x, 12, tile);
                return;
            }

            void Main() {
                Video.Init();
                draw_tile(14, 1);
                draw_tile(15, 2);
                Video.Present();
            }
            """;

        Assert.Equal(Target.Compile(directSource), Target.Compile(functionSource));
    }

    [Fact]
    public void Compiles_parameterized_runtime_user_functions_like_inline_video_blocks()
    {
        const string directSource = """
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(2, 10, 2);
                Camera.Init(2, 10, 2);
                Camera.SetPosition(4, 0);
            }
            """;

        const string functionSource = """
            void apply_camera(u8 amount) {
                Camera.SetPosition(amount, 0);
                return;
            }

            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(2, 10, 2);
                Camera.Init(2, 10, 2);
                apply_camera(4);
            }
            """;

        Assert.Equal(Target.Compile(directSource), Target.Compile(functionSource));
    }

    [Fact]
    public void Compiles_expression_bodied_value_functions_like_single_return_helpers()
    {
        const string blockSource = """
            u8 choose_speed(u8 moving, u8 fast) {
                return moving != 0 ? fast : 0;
            }

            void Main() {
                Video.Init();
                u8 moving = 1;
                u8 fast = 2;
                u8 speed = choose_speed(moving, fast);
            }
            """;

        const string expressionSource = """
            u8 choose_speed(u8 moving, u8 fast) => moving != 0 ? fast : 0;

            void Main() {
                Video.Init();
                u8 moving = 1;
                u8 fast = 2;
                u8 speed = choose_speed(moving, fast);
            }
            """;

        Assert.Equal(Target.Compile(blockSource), Target.Compile(expressionSource));
    }

    [Fact]
    public void Compiles_default_and_named_arguments_like_explicit_arguments()
    {
        const string step = "u8 step(u8 value, u8 amount = value + 1) => value + amount;";
        static string Calling(string call) => $"{step} void Main() {{ Video.Init(); u8 next = {call}; }}";

        var explicitRom = Target.Compile(Calling("step(4, 5)"));

        Assert.Equal(explicitRom, Target.Compile(Calling("step(4)")));
        Assert.Equal(explicitRom, Target.Compile(Calling("step(amount: 5, value: 4)")));
        Assert.Equal(explicitRom, Target.Compile(Calling("step(value: 4)")));
    }

    [Fact]
    public void Compiles_immutable_let_binding_like_equivalent_local_storage()
    {
        const string variableSource = """
            void Main() {
                Video.Init();
                u8 speed = 2;
                u8 next = speed + 1;
                u8 sink = 0;
                sink = next;
            }
            """;

        const string letSource = """
            void Main() {
                Video.Init();
                let speed = 2;
                u8 next = speed + 1;
                u8 sink = 0;
                sink = next;
            }
            """;

        Assert.Equal(Target.Compile(variableSource), Target.Compile(letSource));
    }

    [Fact]
    public void Compiles_inline_pure_helper_contracts_like_equivalent_current_helpers()
    {
        const string implicitSource = """
            u8 step(u8 value, u8 amount = 1) => value + amount;

            void Main() {
                Video.Init();
                u8 next = step(4);
            }
            """;

        const string explicitSource = """
            inline pure u8 step(u8 value, u8 amount = 1) => value + amount;

            void Main() {
                Video.Init();
                u8 next = step(4);
            }
            """;

        Assert.Equal(Target.Compile(implicitSource), Target.Compile(explicitSource));
    }

    [Fact]
    public void Compiles_switch_expression_like_equivalent_conditional_expression()
    {
        const string conditionalSource = """
            void Main() {
                Video.Init();
                u8 state = 2;
                u8 speed = state == 0 ? 0 : state == 1 ? 2 : state >= 2 && state < 5 ? 3 : 1;
                u8 sink = 0;
                sink = speed;
            }
            """;

        const string switchSource = """
            void Main() {
                Video.Init();
                u8 state = 2;
                u8 speed = state switch { 0 => 0, 1 => 2, 2..5 => 3, _ => 1 };
                u8 sink = 0;
                sink = speed;
            }
            """;

        Assert.Equal(Target.Compile(conditionalSource), Target.Compile(switchSource));
    }

    [Fact]
    public void Compiles_receiver_method_calls_like_static_helper_calls()
    {
        const string staticSource = """
            struct Actor { u8 x; }

            inline void Move(this Actor actor, u8 dx) {
                actor.x += dx;
            }

            void Main() {
                Video.Init();
                Actor actor;
                Move(actor, 2);
            }
            """;

        const string receiverSource = """
            struct Actor { u8 x; }

            inline void Move(this Actor actor, u8 dx) {
                actor.x += dx;
            }

            void Main() {
                Video.Init();
                Actor actor;
                actor.Move(2);
            }
            """;

        Assert.Equal(Target.Compile(staticSource), Target.Compile(receiverSource));
    }

    [Fact]
    public void Compiles_static_class_instance_methods_like_struct_receiver_helpers()
    {
        const string structSource = """
            struct Actor { u8 x; }

            inline void Move(this Actor actor, u8 dx) {
                actor.x += dx;
            }

            void Main() {
                Video.Init();
                Actor actor;
                actor.Move(2);
            }
            """;

        const string classSource = """
            struct Actor {
                u8 x;

                inline void Move(u8 dx) {
                    x += dx;
                }
            }

            void Main() {
                Video.Init();
                Actor actor;
                actor.Move(2);
            }
            """;

        Assert.Equal(Target.Compile(structSource), Target.Compile(classSource));
    }

    [Fact]
    public void Compiles_static_class_self_calls_like_receiver_helper_calls()
    {
        const string structSource = """
            struct Actor { u8 x; }

            inline void Nudge(this Actor actor) {
                actor.x += 1;
            }

            inline void Move(this Actor actor) {
                Nudge(actor);
            }

            void Main() {
                Video.Init();
                Actor actor;
                actor.Move();
            }
            """;

        const string classSource = """
            struct Actor {
                u8 x;

                inline void Nudge() {
                    x += 1;
                }

                inline void Move() {
                    Nudge();
                }
            }

            void Main() {
                Video.Init();
                Actor actor;
                actor.Move();
            }
            """;

        Assert.Equal(Target.Compile(structSource), Target.Compile(classSource));
    }

    [Fact]
    public void Compiles_static_class_static_methods_constants_and_initializers_like_flat_code()
    {
        const string flatSource = """
            const Step = 2;

            inline u8 Apply(u8 value) {
                return value + Step;
            }

            struct Actor { u8 x; }

            void Main() {
                Video.Init();
                Actor actor = { x: Step };
                actor.x = Apply(actor.x);
            }
            """;

        const string classSource = """
            static class Tuning {
                static const Step = 2;

                static inline u8 Apply(u8 value) {
                    return value + Tuning.Step;
                }
            }

            struct Actor { u8 x; }

            void Main() {
                Video.Init();
                Actor actor = { x: Tuning.Step };
                actor.x = Tuning.Apply(actor.x);
            }
            """;

        Assert.Equal(Target.Compile(flatSource), Target.Compile(classSource));
    }

    // Each static method is its own function, whatever underscores its class and its name hold: A_B.C, A.B_C and the
    // free function A_B_C are three functions, and so are P_Q_R.S, P_Q.R_S and P.Q_R_S (#2671).
    [Fact]
    public void Each_call_of_a_static_method_runs_its_own_method_whatever_underscores_the_names_hold()
    {
        var run = Target.RunToDone("""
            static class A_B { static u8 C() { return 1; } }
            static class A { static u8 B_C() { return 2; } }
            u8 A_B_C() { return 3; }
            static class P_Q_R { static u8 S() { return 4; } }
            static class P_Q { static u8 R_S() { return 5; } }
            static class P { static u8 Q_R_S() { return 6; } }
            void Main()
            {
                u8 c = A_B.C();
                u8 bc = A.B_C();
                u8 top = A_B_C();
                u8 s = P_Q_R.S();
                u8 rs = P_Q.R_S();
                u8 qrs = P.Q_R_S();
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("c=1 bc=2 top=3 s=4 rs=5 qrs=6");
    }

    [Fact]
    public void Compiles_static_class_const_groups_like_enum_groups()
    {
        const string program = """
            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 3, 4);
                Scene.Map(Strip.Width, Strip.StreamY, Strip.Height);
                Camera.Init(Strip.Width, Strip.StreamY, Strip.Height);
                i16 cameraX = 4;
                i16 playerWorldX = cameraX + Player.ScreenX;
                Camera.SetPosition(cameraX, 0);
            }
            """;
        const string enumGroups = """
            enum Strip { Width = 2, StreamY = 10, Height = 2 }
            enum Player { ScreenX = 72 }
            """;
        const string staticClassGroups = """
            static class Strip { const i16 Width = 2; const i16 StreamY = 10; const i16 Height = 2; }
            static class Player { const i16 ScreenX = 72; }
            """;

        Assert.Equal(Target.Compile(enumGroups + program), Target.Compile(staticClassGroups + program));
    }

    [Fact]
    public void Compiles_pixel_struct_receiver_helpers_like_flat_state_updates()
    {
        const string flatSource = """
            type Pixel = i16;
            enum Player { StartY = 73 }

            void Main() {
                Video.Init();
                Pixel playerY;
                Pixel velocityY;
                Pixel grounded;
                Pixel jumping;
                Pixel displayFrame;
                playerY = Player.StartY;
                velocityY = 0;
                grounded = 1;
                displayFrame = 0;
                jumping = 0;
                velocityY += 1;
                playerY += velocityY;
                u8 done = 1; while (true) { }
            }
            """;

        const string receiverSource = """
            type Pixel = i16;
            enum Player { StartY = 73 }

            struct PlayerState {
                Pixel y;
                Pixel velocityY;
                Pixel grounded;
                Pixel jumping;
                Pixel displayFrame;
            }

            inline void Reset(this PlayerState player) {
                player.y = Player.StartY;
                player.velocityY = 0;
                player.grounded = 1;
                player.displayFrame = 0;
                player.jumping = 0;
            }

            inline void ApplyGravity(this PlayerState player) {
                player.velocityY += 1;
                player.y += player.velocityY;
            }

            void Main() {
                Video.Init();
                PlayerState player;
                player.Reset();
                player.ApplyGravity();
                u8 done = 1; while (true) { }
            }
            """;

        Target.RunToDone(flatSource).AssertValues("playerY=74 velocityY=1 grounded=1 jumping=0 displayFrame=0");
        Target.RunToDone(receiverSource).AssertValues("player.y=74 player.velocityY=1 player.grounded=1 player.jumping=0 player.displayFrame=0");
    }

    [Fact]
    public void Let_word_inference_matches_explicit_storage_and_lowering()
    {
        const string declarations = """
            const i16 FootOffset = 31;
            const u16 DistanceStep = 4u16;
            struct State { i16 y; i16 hit; u16 distance; u8 frame; }
            """;
        const string setup = """
            Video.Init();
            State state;
            state.y = 273;
            state.hit = -1;
            state.distance = 300u16;
            state.frame = 7;
            """;
        var inferredSource = $$"""
            {{declarations}}
            void Main() {
                {{setup}}
                let footWorldY = state.y + FootOffset;
                let noHit = state.hit;
                let farDistance = state.distance + DistanceStep;
                let nextFrame = state.frame + 1;
            }
            """;
        var explicitSource = $$"""
            {{declarations}}
            void Main() {
                {{setup}}
                i16 footWorldY = state.y + FootOffset;
                i16 noHit = state.hit;
                u16 farDistance = state.distance + DistanceStep;
                u8 nextFrame = state.frame + 1;
            }
            """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(inferredSource));
    }

    // #1473: a let local reaches SDK receiver functions, here the ActorSlots pool's, as its explicitly typed form does.
    [Fact]
    public void A_let_local_passed_to_pool_calls_builds_the_explicitly_typed_rom()
    {
        static string Calls(string declaration) => ActorSpawnProgram.ProgramWith($$"""
            {{declaration}} cameraX = Camera.X();
            arena.enemies.SpawnLayer(Stage, "enemies", cameraX, 0);
            arena.enemies.SpawnWindow(Stage, "enemies", cameraX, 0, 0, 128);
            arena.enemies.Draw(cameraX, 0);
            """);
        var directory = ActorSpawnProgram.MapDirectory();

        Assert.Equal(Target.Compile(Calls("i16"), directory), Target.Compile(Calls("let"), directory));
    }

    [Fact]
    public void Drawing_sample_compiles_with_helper_functions()
    {
        var sourcePath = TestRepository.Path("samples/static-drawing/drawing.rcs");
        var source = File.ReadAllText(sourcePath);

        Assert.Contains("void DrawFace()", source);

        _ = Target.Compile(source, Path.GetDirectoryName(sourcePath));
    }

    // A value function returns where its body returns (#2986), inline or not: a guard, a chain of them, an else that
    // returns while its if goes on, a return from a
    // loop and from a nested loop, from an endless loop, a struct, a call that is a statement of its own (Count adds
    // 1, then 2), an operand, a while condition and a do-while body.
    [Fact]
    public void A_value_function_returns_where_its_body_returns()
    {
        var run = Target.RunToDone("""
            struct Counter { u8 calls; }
            struct Point { u8 x; u8 y; }
            u8 Clamp(u8 v) { if (v > 200) { return 200; } return v; }
            inline u8 InlineClamp(u8 v) { if (v > 200) { return 200; } return v; }
            u8 Grade(u8 score) { if (score >= 90) { return 4; } else if (score >= 70) { return 3; } if (score >= 50) { return 2; } return 1; }
            u8 Bound(u8 v) { u8 r = v; if (r < 100) { r = r + 1; } else { return 100; } return r; }
            u8 FirstAbove(u8 limit) { for (u8 i = 0; i < 10; i++) { if (i * 3 > limit) { return i; } } return 99; }
            u8 Pair(u8 target)
            {
                for (u8 i = 0; i < 4; i++) { for (u8 j = 0; j < 4; j++) { if (i + j == target) { return i * 10 + j; } } }
                return 77;
            }
            u8 Spin(u8 v) { u8 i = 0; while (true) { if (i == v) { return i; } i++; } }
            Point Make(u8 x) { if (x == 0) { Point origin = { x: 1, y: 1 }; return origin; } Point made = { x: x, y: 2 }; return made; }
            u8 Count(ref Counter c, u8 v) { c.calls++; if (v == 0) { return 0; } c.calls++; return v; }
            void Main()
            {
                Counter counter = { calls: 0 };
                u8 high = Clamp(250);
                u8 low = Clamp(7);
                u8 inlineHigh = InlineClamp(201);
                u8 inlineLow = InlineClamp(200);
                u8 grades = Grade(95) * 10 + Grade(75);
                u8 grade2 = Grade(55);
                u8 grade1 = Grade(10);
                u8 bounded = Bound(5);
                u8 capped = Bound(150);
                u8 found = FirstAbove(10);
                u8 none = FirstAbove(200);
                u8 pair = Pair(5);
                u8 noPair = Pair(9);
                u8 spun = Spin(6);
                Point origin = Make(0);
                Point made = Make(5);
                Count(ref counter, 0);
                Count(ref counter, 5);
                u8 n = 0;
                while (Clamp(n) < 5) { n++; }
                u8 m = 0;
                do { m = Clamp(m + 1); } while (m < 3);
                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues(
            "high=200 low=7 inlineHigh=200 inlineLow=200 grades=43 grade2=2 grade1=1 bounded=6 capped=100 found=4 none=99 pair=23 noPair=77 spun=6 "
            + "origin.x=1 origin.y=1 made.x=5 made.y=2 counter.calls=3 n=5 m=3");
    }

    // #2418: a function Main never calls is not compiled, so the calls inside it do not make a helper a shared subroutine.
    [Fact]
    public void A_helper_called_twice_only_from_a_function_Main_never_calls_builds()
    {
        const string source = """
            void Look(i16 x) { Camera.SetPosition(x, 0); }
            void Twice(i16 y) { Look(y); Look(y + 1); }

            void Main() {
                Video.Init();
                Scene.Column(0, 0, 4);
                Scene.Map(1, 11, 2);
                Camera.Init(1, 11, 2);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.NotEmpty(Target.Compile(source));
    }

    // #4223: fixed-size array parameters (read-only, ref, const ROM arrays, countof, <const N>, struct elements,
    // aliasing with zero hidden copies, ref locals/returns) run across every target.
    [Fact]
    public void Fixed_size_array_parameters_work_for_ram_ref_const_rom_generics_and_countof()
    {
        var run = Target.RunToDone("""
            struct Pair { u8 lo; u8 hi; }
            struct Box { u8 items[4]; }
            static class Store { static u8 data[4]; }
            const u8 Rom[] = [3, 5, 7, 9];
            static class Palette { const u8 Levels[] = [2, 4, 6]; }
            type Byte = u8;

            pure u8 Sum<const N>(Byte values[N])
            {
                u8 total = 0;
                for (u8 i = 0; i < countof(values); i += 1)
                {
                    total += values[i];
                }
                return total;
            }

            void AddOffset<const N>(ref u8 dst[N], u8 delta)
            {
                for (u8 i = 0; i < N; i += 1)
                {
                    dst[i] += delta;
                }
            }

            void CopyBytes<const N>(u8 src[N], ref u8 dst[N])
            {
                for (u8 i = 0; i < N; i += 1)
                {
                    dst[i] = src[i];
                }
            }

            void Copy<T, const N>(T src[N], ref T dst[N])
            {
                for (u8 i = 0; i < N; i += 1)
                {
                    dst[i] = src[i];
                }
            }

            u8 SumPairs<const N>(Pair items[N])
            {
                u8 total = 0;
                for (u8 i = 0; i < N; i += 1)
                {
                    total += items[i].lo + items[i].hi;
                }
                return total;
            }

            u8 ForwardSum<const N>(u8 values[N]) => Sum(values);

            void MixInPlace(u8 src[4], ref u8 dst[4])
            {
                dst[0] = (u8)(dst[0] + src[1]);
                dst[2] = src[0];
            }

            ref u8 At(ref u8 data[4], u8 i) => ref data[i];

            void Touch(ref u8 data[4])
            {
                ref u8 first = ref data[0];
                first = 7;
                At(ref data, 1) = 9;
            }

            void Main()
            {
                const u8 LocalRom[] = [10, 20, 30];
                u8 ram[4] = [1, 2, 3, 4];
                u8 copied[4];
                u8 aliased[4] = [1, 2, 3, 4];
                u8 touched[4] = [0, 0, 5, 6];
                Box box;
                Pair pairs[2] = [{ lo: 1, hi: 2 }, { lo: 3, hi: 4 }];
                Pair pairsCopy[2];

                u8 ramSum = Sum(ram);
                u8 romSum = Sum(Rom);
                u8 clsRomSum = Sum(Palette.Levels);
                u8 locRomSum = ForwardSum(LocalRom);

                CopyBytes(Rom, ref copied);
                AddOffset(ref copied, 1);
                AddOffset(ref copied, 2);
                u8 copiedSum = Sum(copied);

                CopyBytes(ram, ref box.items);
                u8 boxSum = Sum(box.items);

                CopyBytes(box.items, ref Store.data);
                AddOffset(ref Store.data, 10);
                u8 staticSum = Sum(Store.data);

                Copy(pairs, ref pairsCopy);
                u8 pairSum = SumPairs(pairsCopy);

                MixInPlace(aliased, ref aliased);
                u8 aliasedSum = Sum(aliased);

                Touch(ref touched);
                u8 touchedSum = Sum(touched);

                u8 done = 1;
                while (true) { }
            }
            """);

        run.AssertValues("ramSum=10 romSum=24 clsRomSum=12 locRomSum=60 copiedSum=36 boxSum=10 staticSum=50 pairSum=10 aliasedSum=12 touchedSum=27");
    }

    // #4223: array parameters in interfaces, default bodies, union dispatch, generic structes, named/swapped arguments,
    // explicit const expressions, target variants, custom text sinks, and shared bodies without parameter slots.
    [Fact]
    public void Fixed_size_array_parameters_work_with_interfaces_unions_classes_named_args_targets_text_sinks_and_shared_bodies()
    {
        var run = Target.RunToDone("""
            interface ICodec
            {
                void Write(ref u8 dst[4]);
                u8 Head(u8 src[4]) => src[0];
            }
            struct Alpha : ICodec
            {
                void Write(ref u8 dst[4]) { dst[0] = 11; }
            }
            struct Beta : ICodec
            {
                void Write(ref u8 dst[4]) { dst[0] = 22; }
            }
            union AnyCodec(Alpha, Beta) : ICodec;

            void Apply(ICodec codec, ref u8 dst[4]) { codec.Write(ref dst); }

            struct Ring<const N>
            {
                u8 slots[N];
                void Load(u8 src[N])
                {
                    for (u8 i = 0; i < N; i += 1)
                    {
                        slots[i] = src[i];
                    }
                }
                u8 Total()
                {
                    u8 sum = 0;
                    for (u8 i = 0; i < N; i += 1)
                    {
                        sum += slots[i];
                    }
                    return sum;
                }
            }

            void CopyBytes<const N>(u8 src[N], ref u8 dst[N])
            {
                for (u8 i = 0; i < N; i += 1)
                {
                    dst[i] = src[i];
                }
            }

            u8 Tail<const N>(u8 data[N + 1]) => data[N];

            [target("gb")]
            u8 Pick(u8 data[4]) => data[0];
            [target("nes")]
            u8 Pick(u8 data[4]) => data[1];
            [target("sms")]
            u8 Pick(u8 data[4]) => data[2];
            [target("gg")]
            u8 Pick(u8 data[4]) => data[3];

            [text_sink] struct Accumulator
            {
                static u8 sum;
                void Begin() { sum = 0; }
                void Text(string text) { }
                void Value<const N>(u8 buf[N])
                {
                    for (u8 i = 0; i < N; i += 1)
                    {
                        sum += buf[i];
                    }
                }
            }
            void Emit(Accumulator text) { }
            void EmitGeneric<const M>(u8 row[M]) { Emit($"{row}"); }

            const u8 RomBytes[] = [5, 7];

            void Main()
            {
                u8 buf[4] = [0, 0, 0, 0];
                Alpha a;
                Beta b;
                Apply(a, ref buf);
                u8 ifaceVal = buf[0];

                AnyCodec any = a;
                buf[0] = 0;
                any.Write(ref buf);
                u8 alphaHead = any.Head(buf);

                any = b;
                any.Write(ref buf);
                u8 betaHead = any.Head(buf);

                u8 src[4] = [10, 20, 30, 40];
                u8 swapped[4];
                Ring<4> ring;
                ring.Load(src);
                u8 ringSum = ring.Total();

                CopyBytes(dst: ref swapped, src: src);
                u8 swapFirst = swapped[0];
                u8 swapLast = swapped[3];
                u8 tail = Tail<3>(src);
                u8 picked = Pick(src);

                u8 hole[3] = [1, 2, 3];
                Emit($"{hole}{RomBytes}");
                u8 sinkRamRom = Accumulator.sum;
                EmitGeneric(hole);
                u8 sinkGeneric = Accumulator.sum;

                u8 done = 1;
                while (true) { }
            }
            """);

        var expectedPicked = Target.Id switch
        {
            "gb" => 10,
            "nes" => 20,
            "sms" => 30,
            "gg" => 40,
            _ => throw new InvalidOperationException($"Unexpected target '{Target.Id}'."),
        };

        run.AssertValues($"ifaceVal=11 alphaHead=11 betaHead=22 ringSum=100 swapFirst=10 swapLast=40 tail=40 picked={expectedPicked} sinkRamRom=18 sinkGeneric=6");

        const string sharedSource = """
            void Fill(ref u8 dst[8], u8 v)
            {
                for (u8 i = 0; i < 8; i += 1)
                {
                    dst[i] = v;
                }
                dst[0] += v;
                dst[1] += v;
                dst[2] += v;
                dst[3] += v;
            }
            u8 WeightedSum(u8 data[8], u8 extra)
            {
                u8 total = extra;
                for (u8 i = 0; i < 8; i += 1)
                {
                    total += data[i];
                }
                total += data[0];
                total += data[1];
                total += data[2];
                total += data[3];
                return total;
            }
            void Main()
            {
                u8 buf[8];
                u8 a = 1;
                u8 b = 2;
                Fill(ref buf, a);
                u8 first = WeightedSum(buf, a);
                Fill(ref buf, b);
                u8 second = WeightedSum(buf, b);
                u8 done = 1;
                while (true) { }
            }
            """;

        var shared = Target.CalledFunctions(sharedSource);
        Assert.Contains("Fill@buf", shared);
        Assert.Contains("WeightedSum@buf", shared);
        Target.RunToDone(sharedSource).AssertValues("first=21 second=42");
    }
}
