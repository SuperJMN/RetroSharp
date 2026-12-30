namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A cost bound on a span a program marks (<see cref="CodegenRun{TMachine}"/>), in each target's
/// own cycles: Game Boy T-cycles, NES CPU cycles and Master System T-states. With
/// <see cref="RelativeTo"/>, the bound is on how much more the span costs than that other span.
/// </summary>
internal sealed record CodegenSpanBudget(string What, int From, int GameBoy, int Nes, int MasterSystem, int? RelativeTo = null)
{
    public int For(string target) => target switch
    {
        "Game Boy" => GameBoy,
        "NES" => Nes,
        "Master System" => MasterSystem,
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "No budget for this target."),
    };
}

/// <summary>A program, the values it must leave and the cost bounds of the spans it marks.</summary>
internal sealed record CodegenCase
{
    public CodegenCase(string name, string source, string expected, IReadOnlyList<CodegenSpanBudget> budgets)
    {
        Name = name;
        Source = CodegenResultCases.KeepFragmentExpectedAlive(source, expected);
        Expected = expected;
        Budgets = budgets;
    }

    public string Name { get; }

    public string Source { get; }

    public string? DisplayOffSource { get; init; }

    /// <summary>The directory of the files the program names, when it names any.</summary>
    public string? Directory { get; init; }

    public string Expected { get; }

    public IReadOnlyList<CodegenSpanBudget> Budgets { get; }

    public override string ToString() => Name;
}

/// <summary>
/// Language fragments that run on every target's test CPU: each leaves values written out by hand
/// and stays within a cost budget, instead of matching the instructions it compiles to, so a
/// correct codegen change keeps them passing (#1299). A budget is about 25% over the larger of what
/// the fragment costs today and what it cost before loads of what A held were left out (#1285) and
/// before for loops tested their condition after each pass (#1277), so neither change would have
/// touched it; a helper call on each statement, a runtime loop or a branch per byte costs more.
/// Each fragment runs twice, so a frame interrupt can lengthen only one of the passes it measures.
/// </summary>
internal static class CodegenResultCases
{
    public const string FourSlots = """
        struct Slot { u8 contacts; u8 state; }
        struct Cursor { u8 index; u8 calls; }
        u8 Select(ref Cursor cursor) { cursor.calls++; return cursor.index; }
        u8 Contacts(ref Slot slot) => slot.contacts;
        inline u8 Read(u8 n, ref Slot slot) => n + slot.contacts;
        inline u8 Move(ref Cursor c) => c.index = 2;
        u8 Advance(ref Slot slot, ref Cursor cursor)
        {
            cursor.index = 3;
            slot.state += 1;
            return Contacts(ref slot);
        }
        void Main()
        {
            Slot slots[4];
            slots[1].contacts = 5;
            slots[2].contacts = 7;
            Cursor cursor;
            cursor.index = 1;
            u8 total = Contacts(ref slots[Select(ref cursor)]);
            ref Slot first = ref slots[Select(ref cursor)];
            cursor.index = 2;
            total += Advance(ref slots[cursor.index], ref cursor);
            total += Contacts(ref first);
            cursor.index = 1;
            u8 before = Read(Move(ref cursor), ref slots[cursor.index]);
            cursor.index = 1;
            u8 named = Read(slot: ref slots[cursor.index], n: Move(ref cursor));
            cursor.index = 1;
            u8 after = Read(cursor.index, ref slots[Move(ref cursor)]);
            u8 done = 1;
            while (true) { }
        }
        """;

    public const string FourSlotResults =
        "total=17 cursor.calls=2 before=9 named=7 after=8 slots[0].state=0 slots[1].state=0 slots[2].state=1 slots[3].state=0";

    private const string FragmentKeepMarker = "// __fragment_keep__";

    // Both sums wrap to 150. Widening that byte again must observe the intervening
    // sign conversion, even if the addition itself only needs the low lane.
    internal static string LowLane(string type) => $$"""
        void Main()
        {
            u8 a = 201;
            u8 b = 205;
            u8 sum = (u8)(({{type}})a + ({{type}})b);
            i16 negative = (i16)(i8)sum;
            u16 positive = (u16)sum;
            u8 done = 1;
            while (true) { }
        }
        """;

    internal static void AssertLowLane<T>(CodegenRun<T> wide, CodegenRun<T> narrow)
    {
        const string values = "sum=150 negative=-106 positive=150";
        wide.AssertValues(values);
        narrow.AssertValues(values);
        Xunit.Assert.True(wide.ProgramBytes <= narrow.ProgramBytes);
    }

    /// <summary>
    /// Wraps a fragment in a program: <paramref name="declarations"/> before <c>Main</c>, then two
    /// passes of <paramref name="setup"/> and the measured <paramref name="measured"/> between
    /// <c>mark = 1</c> and <c>mark = 2</c>, then <c>done = 1</c>. A <paramref name="baseline"/> runs
    /// after it in each pass, between <c>mark = 3</c> and <c>mark = 4</c>, for a budget relative to it.
    /// The values a fragment asserts are kept live until after <c>mark = 4</c> (outside both measured spans)
    /// so function-wide liveness (#1485) does not overlay them before the run checks their bytes after <c>done = 1</c>.
    /// </summary>
    public static string Fragment(string declarations, string setup, string measured, string baseline = "") => $$"""
        {{declarations}}
        void Main()
        {
            u8 mark = 0;
            u8 done = 0;
            for (u8 pass = 0; pass < 2; pass++)
            {
                {{setup}}
                mark = 1;
                {{measured}}
                mark = 2;
                mark = 3;
                {{baseline}}
                mark = 4;
                {{FragmentKeepMarker}}
            }
            done = 1;
            while (true) { }
        }
        """;

    internal static string KeepFragmentExpectedAlive(string source, string expected)
    {
        if (!source.Contains(FragmentKeepMarker, StringComparison.Ordinal))
        {
            return source;
        }

        var checks = expected
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('=', 2)[0])
            .Where(name => !name.Contains("::", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Select(name => $"if ({name} == {name}) {{ mark = 5; }}")
            .ToArray();
        var keep = checks.Length == 0 ? string.Empty : $"if (done != 0) {{ {string.Join(" ", checks)} }}";
        return source.Replace(FragmentKeepMarker, keep, StringComparison.Ordinal);
    }

    // Twelve steps along Walk (8 ticks, so it wraps) and six along Pop (3 ticks, so it holds), each reading the
    // frame's number and then advancing a tick the program keeps; then the next ticks of constant ones and the frame a
    // one-pass clip holds long past its end (201 would wrap to its first); and frame 201 of High, read at run time into
    // an i16, which a u8 widens with a zero high byte (sign extension would give -55), whatever an indexed tick left in
    // the registers.
    private static string AnimationSteps { get; } =
        "u8 wt = 0; u8 pt = 0; "
        + string.Concat(Enumerable.Range(0, 12).Select(step => $"u8 w{step} = (u8)Animation.Frame(Walk, wt); wt = Animation.Advance(Walk, wt); "))
        + string.Concat(Enumerable.Range(0, 6).Select(step => $"u8 p{step} = (u8)Animation.Frame(Pop, pt); pt = Animation.Advance(Pop, pt); "))
        + "u8 a = Animation.Advance(Walk, 7); u8 b = Animation.Advance(Walk, 3); u8 c = Animation.Advance(Pop, 2); u8 d = Animation.Advance(Pop, 0); u8 late = 201; u8 e = (u8)Animation.Frame(Pop, late); "
        + "u8 farFrame = (u8)Animation.Frame(Pop, 256); u8 farTick = Animation.Advance(Pop, 256); u8 before = Animation.Advance(Pop, -2); u8 beforeFrame = (u8)Animation.Frame(Pop, -2); "
        + "u8 ticks[2]; ticks[1] = wt; u8 k = 1; i16 wide = (i16)Animation.Frame(High, ticks[k]);";

    public const string CopyBytes = "byte loop copies to a constant and a variable bound";
    public const string BoundBytes = "byte loop stops at a nonzero constant and skips an empty range";
    public const string ShiftBytes = "byte loop shifts overlapping elements down from the last index";
    public const string FillBytes = "byte loop clears exactly the selected elements";
    public const string SumBytes = "byte loop adds each element once with wraparound";
    public const string Overlap = "an overlapping byte copy reads each preceding write in loop order";
    public const string AliasedLimit = "an unchecked byte copy can overwrite its own limit";
    public const string WrappedOffset = "a displaced byte index wraps before the array access";
    public const string ReusedArrayName = "reusing an array name cannot write past the new array";
    public const string ShadowedArray = "a shadowing array uses its own stride and leaves the outer selection intact";
    public const string InlineArgument = "an inline parameter keeps the value at the call across a write by another helper";
    public const string FieldReadThroughAParameter = "a field read through a receiver, a ref or an aggregate parameter keeps its value when the call to its right writes it";

    public const string TargetReadBeforeItsValue = "an assignment reads its target and its index before its value, and a receiver is the place it names";

    public const string PartPassedBesideAWrite = "a part passed by value stays where it is when the call to its right writes a part beside it";

    // Both 6142 and 6143 split these positions alike and take the same paths,
    // even at 6141 where the high bytes tie. Only 6143 permits dropping a jump.
    public static string PositionScan(int bound, string op = ">", string declarations = "", string after = "") => KeepFragmentExpectedAlive(Fragment(
        declarations,
        """
        u16 positions[6];
        positions[0] = 0; positions[1] = 255; positions[2] = 256;
        positions[3] = 6141; positions[4] = 6144; positions[5] = 65535;
        u8 hits = 0;
        """,
        $"for (u8 i = 0; i < 6; i++) {{ if (positions[i] {op} {bound}) {{ hits += 1; }} }}",
        after), "hits");

    private const string ReceiverOrderDeclarations = """
        struct Part { u8 kind; u16 size; }
        struct Dot { u8 r; u16 w; }
        struct Box { u16 s; u8 t; }
        union Shape(Dot, Box);
        struct Cell
        {
            u16 value;
            u8 slot;
            bool Less() { return value < Store.Replace(); }
            bool LessLow() => value < Store.Low();
            u16 Sum() => value + Store.Replace();
            u16 Returned() { u16 r = value + Store.Replace(); return r; }
            u16 Passed() => Pair(value, Store.Replace());
            u16 SumElement() => value + Store.ReplaceElement();
            u16 Own() { Store.calls += 1; value = 999; return 268; }
            u16 Overwritten() => (value = 5) + Store.Replace();
            u8 Passes() { u8 n = 0; while (value < Store.Replace()) { n += 1; } return n; }
            void Add() { value += Store.Replace(); }
            void Put(u16 v) { value = value + v; }
            u16 Get() { return value; }
            u16 ReadBack() { u16 r = (value = 5) + Store.ReadByMethod(); return r; }
            u16 ReadAtNext() { u16 r = (slot = 2) + Store.ReadAtSlot(); return r; }
            u16 BeforeDefault() { u16 r = value + Store.GivenDefault(); return r; }
            void PutHere() { Put(Store.Replace()); }
            void StoreWord() { Store.words[slot] = Store.Move(); }
            void PutElement() { Store.cells[slot].Put(Store.Move()); }
            u16 Late() => Twice(value, Store.Leave());
            u16 LateRead() => Flipped(value, Store.Leave());
            inline u16 Plus(u16 v) { u16 r = value + v; return r; }
            u16 PlusLeft() => Plus(Store.Leave());
            u16 LateWrite() => Twice(value, (Store.cell.value = 5));
            u16 LateAssigned() { u16 r = 0; r = Twice(value, Store.Leave()); return r; }
            void AddLeft() { value += Store.Leave(); }
            void StoreLeft() { Store.words[slot] = Store.MoveOn(); }
            void AddAtNext() { Store.words[(slot = slot + 1)] += Store.Replace(); }
        }
        struct Outer { u8 pad; Cell inner; Part part; u16 OwnInner() { Store.calls += 1; inner.value = 999; return 268; } u16 PartPassed() => PartOf(part, Store.ReplacePart()); bool Less() => inner.value < Store.ReplaceNested(); u16 Sum() => inner.value + Store.ReplaceNested(); }
        struct Holder
        {
            u16 value; Shape shape;
            u16 Read() => ShapeRead(shape);
            void Rebox() { shape = Box { s: 999, t: 9 }; }
            u16 ReadNamed() { ref u16 named = ref value; u16 r = 0; switch (shape) { case Dot d { r = Late(d, named, (Store.holder.value = 5)); } case Box b { } } return r; }
            u16 WriteNamed() { ref u16 named = ref value; u16 r = 0; switch (shape) { case Dot d { r = Late(d, Store.holder.value, (named = 5)); } case Box b { } } return r; }
        }
        static class Store
        {
            static Cell cell; static Cell cells[3]; static Outer outer; static Cell other; static Shape shape; static Holder holder; static u16 words[4]; static u8 bytes[2]; static u8 at; static u8 calls;
            static void Reset()
            {
                calls = 0; at = 1; cell.value = 267; cell.slot = 1; outer.inner.value = 267;
                cells[0].value = 1; cells[1].value = 267; cells[2].value = 1; words[1] = 10; words[2] = 20; words[3] = 30;
                outer.part.size = 300; bytes[1] = 5; other.value = 267; shape = Dot { r: 4, w: 267 }; holder.shape = Dot { r: 4, w: 267 }; holder.value = 267;
            }
            static u16 Replace() { calls += 1; cell.value = 999; return 268; }
            static u16 ReadByMethod() { u16 seen = cell.Get(); return seen; }
            static u16 ReadAtSlot() { u16 seen = cells[cell.slot].Get(); return seen; }
            static u16 GivenDefault() { u16 given = Store.Given(); return given; }
            static u16 Given(u16 v = Store.Replace()) { u16 given = v; return given; }
            static u16 Low() { calls += 1; cell.value = 100; return 200; }
            static u16 ReplaceElement() { calls += 1; cells[at].value = 999; return 268; }
            static u16 ReplaceNested() { calls += 1; outer.inner.value = 999; return 268; }
            static u16 Move() { calls += 1; cell.slot = 2; return 268; }
            static u16 Leave() => (cell.value = 999);
            static u8 MoveOn() => (cell.slot = 3);
            static u16 ReplacePart() { calls += 1; outer.part.size = 999; return 268; }
            static u8 Fill() { calls += 1; bytes[1] = 200; return 4; }
            static u16 Smash() { calls += 1; shape = Dot { r: 9, w: 999 }; return 268; }
            static u16 SmashHeld() { calls += 1; holder.shape = Dot { r: 9, w: 999 }; return 268; }
        }
        inline u16 Pair(u16 a, u16 b) => a + b;
        u16 ByRef(ref Cell c) => c.value + Store.Replace();
        u16 Two(ref Cell a, ref Cell b) => a.value + b.Own();
        u16 Inside(ref Outer o, ref Cell c) => o.inner.value + c.Own();
        u16 Around(ref Cell c, ref Outer o) => c.value + o.OwnInner();
        u16 ByValue(Cell c) => c.value + Store.Replace();
        inline u16 Flipped(u16 a, u16 b) { u16 r = b; r += a; return r; }
        inline u16 Twice(u16 a, u16 b) { u16 r = b; r += b; r += a; return r; }
        u16 CellOf(Cell c, u16 v) => c.value + v;
        u16 PartOf(Part p, u16 v) => p.size + v;
        u16 ShapeOf(Shape s, u16 v) => s switch { Dot d => d.w + v, Box b => 0 };
        u16 Late(Dot d, u16 a, u16 b) => b + b + a + d.r;
        void Rebox(ref Shape s) { s = Box { s: 999, t: 9 }; }
        u16 AfterCall(ref Shape s, u16 v) { Rebox(ref s); return v + 70; }
        u16 AfterWrite(ref Shape s, u16 v) { s = Box { s: 999, t: 9 }; return v + 70; }
        u16 AfterMethod(ref Holder h, u16 v) { h.Rebox(); return v + 70; }
        u16 ShapeRead(Shape s) => s switch { Dot d => d.w + Store.SmashHeld(), Box b => 0 };
        u16 SecondOf(u8 xs[2], u8 v) => xs[1] + v;
        u16 Listed(u8 xs[2]) => SecondOf(xs, Store.Fill());
        u16 Copied(ref Cell c) => CellOf(c, Store.Replace());
        u8 CopiedInDo(ref Cell c) { u8 n = 0; do { n += 1; } while (CellOf(c, Store.Replace()) < 1000 && n < 5); return n; }
        u16 CopiedInFor(ref Cell c) { u16 t = 0; for (u8 i = 0; i < 2; t += CellOf(c, Store.Replace())) { i += 1; } return t; }
        u8 ShapeInDo(ref Shape s) { u8 n = 0; do { n += 1; } while (ShapeOf(s, Store.Smash()) < 1000 && n < 5); return n; }
        """;

    private static CodegenSpanBudget Span(int gameBoy, int nes, int masterSystem, string what = "the fragment") =>
        new(what, 1, gameBoy, nes, masterSystem);

    // The values live across frames on machines with video. The display-off
    // runner stops at the first write of done, after the same 24 steps.
    private static string Velocity(bool display) => $$"""
        {{(display ? "import RetroSharp.Portable2D;" : "")}}
        void Main()
        {
            {{(display ? "Video.Init(); Video.Present();" : "")}}
            u8 mark = 0;
            u8 done = 0;
            i16 x = 250;
            i16 v = 7;
            while (true)
            {
                {{(display ? "Video.WaitVBlank();" : "")}}
                mark = 1;
                for (u8 i = 0; i < 24; i += 1) { x += v; v -= 1; }
                mark = 2;
                done = 1;
            }
        }
        """;

    public static IReadOnlyList<CodegenCase> All { get; } =
    [
        new(
            "zero tests and low bytes survive borrow and overflow",
            Fragment("u8 Difference(u16 a, u16 b) { return (u8)(a - b); }",
                "u16 x = 512; u16 y = 257; u8 zero = 0; u8 full = 255;",
                """
                u8 borrow = Difference(x, y);
                u8 overflow = (u8)(y + full);
                u8 hits = 0;
                if (zero == 0) { hits += 1; }
                if ((u8)(full + 1) == 0) { hits += 2; }
                if (Difference(x, 256) == 0) { hits += 4; }
                if (full != 0) { zero = overflow; }
                if (zero == 0) { hits += 8; }
                bool empty = (zero & full) != 0;
                bool present = (borrow & full) != 0;
                """),
            "borrow=255 overflow=0 hits=15 empty=0 present=1",
            []),
        new(
            "word loop accumulates a signed velocity across carry and borrow",
            Velocity(display: true),
            "x=142 v=-17",
            [Span(6000, 1300, 3850)]) { DisplayOffSource = Velocity(display: false) },
        new(
            "word loop indexes bytes and preserves the full cursor",
            Fragment("",
                "u8 a[24]; u8 b[25]; a[0] = 13; a[23] = 42; b[24] = 99; i16 cursor = 0;",
                "while (cursor < 24) { b[cursor] = a[cursor]; cursor += 1; }"),
            "b[0]=13 b[23]=42 b[24]=99 cursor=24",
            [Span(5900, 1700, 5500)]),
        new(
            "word loop updates both lanes of each element",
            Fragment("",
                "i16 a[25]; a[0] = 255; a[23] = -500; i16 delta = 257;",
                "for (u8 i = 0; i < 24; i += 1) { a[i] += delta; }"),
            "a[0]=512 a[1]=257 a[23]=-243 a[24]=0",
            [Span(4100, 1200, 4200)]),
        new(
            CopyBytes,
            Fragment("",
                """
                u8 a[24]; u8 b[25]; u8 c[25]; u8 n = 24;
                a[0] = 17; a[12] = 49; a[23] = 83;
                b[24] = 101; c[24] = 102;
                """,
                "for (u8 i = 0; i < 24; i += 1) { b[i] = a[i]; }",
                "for (u8 i = 0; i < n; i += 1) { c[i] = a[i]; }"),
            "b[0]=17 b[12]=49 b[23]=83 b[24]=101 c[0]=17 c[12]=49 c[23]=83 c[24]=102",
            [new("variable copy", 3, 1400, 820, 1400), new("constant compared to variable", 1, 0, 0, 0, RelativeTo: 3)]),
        new(
            BoundBytes,
            Fragment("",
                "u8 b[9]; b[0] = 8; b[3] = 11; b[4] = 17; b[7] = 23; u8 i = b[0];",
                """
                while (i > 3) { b[i] = b[i - 1]; i -= 1; }
                while (i < 3) { b[i] = b[i + 2]; i += 1; }
                """),
            "i=3 b[3]=11 b[4]=11 b[5]=17 b[8]=23",
            []),
        new(
            ShiftBytes,
            Fragment("",
                "u8 b[24]; b[0] = 11; b[1] = 22; b[21] = 33; b[22] = 44; b[23] = 55;",
                "for (u8 i = 23; i > 0; i -= 1) { b[i] = b[i - 1]; }"),
            "b[0]=11 b[1]=11 b[2]=22 b[22]=33 b[23]=44",
            [Span(1400, 550, 1400)]),
        new(
            FillBytes,
            Fragment("",
                "u8 b[25]; b[0] = 11; b[10] = 22; b[23] = 33; b[24] = 44;",
                "for (u8 i = 0; i < 24; i += 1) { b[i] = 0; }"),
            "b[0]=0 b[10]=0 b[23]=0 b[24]=44",
            [Span(2700, 590, 2700)]),
        new(
            SumBytes,
            Fragment("",
                "u8 a[24]; for (u8 j = 0; j < 24; j += 1) { a[j] = j; } u8 sum = 7;",
                "for (u8 i = 0; i < 24; i += 1) { sum += a[i]; }"),
            "sum=27",
            [Span(3500, 710, 3500)]),
        new(
            Overlap,
            Fragment(
                "",
                """
                u8 left[17];
                u8 right[17];
                left[0] = 9;
                right[16] = 37;
                u8 first = 0;
                u8 past = 16;
                u8 i = first;
                u8 j = past;
                """,
                """
                while (i < past)
                {
                    left[i + 1] = left[i];
                    i += 1;
                }
                while (j > first)
                {
                    j -= 1;
                    right[j] = right[j + 1];
                }
                """),
            "i=16 j=0 left[1]=9 left[16]=9 right[15]=37 right[0]=37",
            [Span(2600, 900, 2600)]),
        new(
            AliasedLimit,
            Fragment(
                "",
                """
                u8 buffer[6];
                u8 index[6];
                u8 output[6];
                index[3] = 7;
                index[4] = 3;
                u8 stop = 4;
                buffer[3] = 1;
                buffer[4] = 5;
                buffer[5] = 83;
                u8 i = 3;
                """,
                """
                while (i < buffer[4])
                {
                    buffer[i + 1] = buffer[i];
                    i += 1;
                }
                while (index[4] < stop)
                {
                    index[index[4] + 1] = index[index[4]];
                    index[4] += 1;
                }
                u8 written = index[4];
                index[4] = 3;
                stop = 5;
                while (index[4] < stop)
                {
                    output[index[4]] = index[index[4]];
                    index[4] += 1;
                }
                """),
            "i=4 buffer[4]=1 buffer[5]=83 written=8 output[4]=4",
            []),
        new(
            WrappedOffset,
            """
            void Main()
            {
                u8 i = 8;
                u8 past = 9;
                u8 data[12];
                data[8] = 29;
                while (i < past)
                {
                    data[i + 248] = data[i];
                    i += 1;
                }
                u8 result = data[0];
                u8 done = 1;
                while (true) { }
            }
            """,
            "result=29",
            []),
        new(
            "equal high bytes decide at 256 but still need the low byte at 257",
            Fragment(
                "",
                "u16 a = 255; u16 b = 256; u16 c = 257; u16 d = 258; u8 zero = 0;",
                """
                u8 below = 0;
                if (a < 256) { below += 1; }
                if (b < 256) { below += 2; }
                if (c < 256) { below += 4; }
                if (b < 257) { below += 8; }
                if (c < 257) { below += 16; }
                if (d < 257) { below += 32; }
                u8 above = 0;
                if (a >= 256 || zero != 0) { above += 1; }
                if (b >= 256 || zero != 0) { above += 2; }
                if (c >= 256 || zero != 0) { above += 4; }
                if (b >= 257 || zero != 0) { above += 8; }
                if (c >= 257 || zero != 0) { above += 16; }
                if (d >= 257 || zero != 0) { above += 32; }
                bool equal = b <= 256; bool past = c > 256;
                u16 prior = 6142; u16 last = 6143; u16 next = 6144;
                bool under = prior <= 6143; bool over = prior > 6143;
                bool edge = last > 6143; bool beyond = next > 6143;
                bool through = last <= 6143; bool after = next <= 6143;
                u8 live = 0;
                if (last > 6142) { live += 1; }
                if (last <= 6142) { live += 2; }
                if (c >= 257) { live += 4; }
                if (c < 257) { live += 8; }
                """),
            "below=9 above=54 equal=1 past=1 under=1 over=0 edge=0 beyond=1 through=1 after=0 live=5",
            []),
        new(
            "signed word ordering keeps the borrow across both sign boundaries",
            Fragment(
                "",
                "i16 min = -32768; i16 max = 32767; i16 negative = -256; i16 zero = 0; i16 above = 257;",
                """
                bool first = min < max;
                bool last = max < min;
                bool borrow = negative < -255;
                bool same = negative < -256;
                bool cross = min < 1;
                bool positive = max >= -1;
                bool near = above < 258;
                bool reversed = 256 < above;
                bool pair = negative < zero + 1;
                bool below = zero < negative + 1;
                """),
            "first=1 last=0 borrow=1 same=0 cross=1 positive=1 near=1 reversed=1 pair=1 below=0",
            []),
        new(
            "word boundaries leave signed ordering and calls through aliases intact",
            Fragment(
                "struct Pos { u16 x; } u16 Next(ref Pos p) { u16 old = p.x; p.x += 1; return old; }",
                "i16 min = -32768; i16 max = 32767; Pos pos; pos.x = 255; ref Pos alias = ref pos;",
                """
                bool low = min < 256;
                bool high = max >= 256;
                bool before = Next(ref alias) < 256;
                bool at = Next(ref alias) >= 256;
                bool same = pos.x <= Next(ref alias);
                bool within = Next(ref alias) <= 511;
                u16 afterCalls = pos.x;
                u8 earlier = 0;
                if (pos.x < (alias.x = 511)) { earlier = 1; }
                """),
            "low=1 high=1 before=1 at=1 same=1 within=1 afterCalls=259 earlier=1 pos.x=511",
            []),
        new(
            "word comparisons either side of a full low byte keep both answers",
            Fragment(
                "",
                """
                u16 first = 0; u16 a = 254; u16 b = 255; u16 c = 256;
                u16 d = 510; u16 e = 511; u16 f = 512; u16 last = 65535;
                """,
                """
                u8 upto = 0;
                if (first <= 255) { upto += 1; }
                if (a <= 255) { upto += 2; }
                if (b <= 255) { upto += 4; }
                if (c <= 255) { upto += 8; }
                if (d <= 511) { upto += 16; }
                if (e <= 511) { upto += 32; }
                if (f <= 511) { upto += 64; }
                if (last <= 511) { upto += 128; }
                u8 over = 0;
                if (first > 255) { over += 1; }
                if (a > 255) { over += 2; }
                if (b > 255) { over += 4; }
                if (c > 255) { over += 8; }
                if (d > 511) { over += 16; }
                if (e > 511) { over += 32; }
                if (f > 511) { over += 64; }
                if (last > 511) { over += 128; }
                """),
            "upto=55 over=200",
            []),
        new(
            "a ping-pong and a one-pass animation clip answer their frames and next ticks at run time",
            Fragment(
                "import RetroSharp.Portable2D; SpriteAsset Hero = Sprite.Asset(\"hero.aseprite\"); AnimationClip Walk = Animation.Clip(Hero, \"walk\"); AnimationClip Pop = Animation.Clip(Hero, \"pop\"); AnimationClip High = Animation.Clip(Hero, \"high\");",
                "",
                AnimationSteps),
            // Walk is 0 0 1 1 2 2 1 1 and starts over; Pop is 3 3 4 and holds the 4; High shows 200, then 201 from tick 4.
            "w0=0 w1=0 w2=1 w3=1 w4=2 w5=2 w6=1 w7=1 w8=0 w9=0 w10=1 w11=1 wt=4 "
            + "p0=3 p1=3 p2=4 p3=4 p4=4 p5=4 pt=2 a=0 b=4 c=2 d=1 e=4 farFrame=4 farTick=2 before=255 beforeFrame=4 wide=201",
            [])
        {
            Directory = TestAseprite.OfTicks([2, 2, 2, 2, 1, .. Enumerable.Repeat(1, 195), 4, 4])
                .Tag("walk", 0, 2, direction: 2).Tag("pop", 3, 4, repeat: 1).Tag("high", 200, 201).WriteAlone("hero.aseprite"),
        },
        new(
            "a cast keeps its type in a comparison, folded or not, as a constant or written out",
            Fragment(
                "const W = (u16)100;",
                "",
                """
                u8 c = 200;
                u16 w = 0;
                u8 sum = 0;
                u8 wrapped = 0;
                u8 named = 0;
                if (c + ((u16)100 + 0) > 255) { sum = 1; }
                if (w > -(u16)1) { wrapped = 1; }
                if (c + W > 255) { named = 1; }
                """),
            "sum=1 wrapped=0 named=1",
            []),
        new(
            "type aliases compile as their underlying types",
            Fragment(
                """
                type ActorIndex = u8;
                struct Vec2 { u8 x; u8 y; }
                type Position = Vec2;
                """,
                "",
                """
                ActorIndex actor = 7;
                Position position;
                position.x = actor;
                """),
            "actor=7 position.x=7 position.y=0",
            [Span(160, 35, 140)]),
        new(
            "constant array indices address their bytes directly",
            Fragment(
                "const u8 Count = 4; const u8 First = 0; const u8 Second = 1;",
                "",
                """
                u8 values[Count];
                values[First] = 40;
                values[Second] = values[First];
                """),
            "values[0]=40 values[1]=40 values[2]=0 values[3]=0",
            [Span(220, 50, 190)]),
        new(
            "countof is an immediate",
            Fragment(
                "",
                "",
                """
                u8 values[4];
                u8 size = countof(values);
                values[0] = size;
                """),
            "size=4 values[0]=4",
            [Span(220, 50, 190)]),
        new(
            "compound assignment is direct arithmetic on its target",
            Fragment("", "u8 x = 1; u8 y = 2;", "x += y; x -= 1;"),
            "x=2 y=2",
            [Span(150, 35, 130)]),
        new(
            "increment, decrement and a postfix for increment are direct arithmetic",
            Fragment(
                "",
                "",
                """
                u8 x = 0;
                x++;
                x--;
                for (u8 i = 0; i < 3; i++) { x += i; }
                """),
            "x=3",
            [Span(620, 140, 510)]),
        new(
            "a range for loop counts directly",
            Fragment("", "", "u8 x = 0; for (u8 i in 0..3) { x += i; }"),
            "x=3",
            [Span(600, 130, 490)]),
        new(
            "a for loop branches directly",
            Fragment("", "", "u8 x = 0; for (u8 i = 0; i < 3; i += 1) { x += i; }"),
            "x=3",
            [Span(600, 130, 490)]),
        new(
            "word comparisons and assignment arguments evaluate left to right",
            Fragment(
                """
                inline u8 Twice(u8 value) => value + value;
                inline i16 Twice16(i16 value) => value + value;
                inline u8 Pure8(u8 value) => value;
                """,
                "bool on = true; bool off = false;",
                """
                i16 wx = 20;
                bool wlt = wx < Twice16(wx = 5);
                i16 we = 10;
                bool weq = we == Twice16(we = 5);
                u16 counter = 255;
                u16 difference = (counter += 2) - (counter += 1);
                u8 sp = 3;
                u8 spRes = Twice(sp + (sp = 5));
                u8 a = 0;
                u8 b = 0;
                u8 nested = Twice(a = (b = 5) + 1);
                u8 wrapped = Twice(Pure8(a = 7));
                u8 guardedOn = Twice(on ? (a = 9) : 0);
                u8 guardedOff = Twice(off ? (a = 99) : 0);
                """),
            "wlt=0 weq=1 difference=65535 counter=258 spRes=16 nested=12 wrapped=14 guardedOn=18 guardedOff=0 a=9 b=5",
            []),
        new(
            "a stored word reaches both arms until an arm replaces it, and each loop trip reads the latest value",
            Fragment("", "u16 input = 255; u8 i = 0; u16 total = 0;", """
                u16 value = input + 3;
                while (i < 3)
                {
                    value = value + 1;
                    if (i == 1) { value = value + 256; }
                    total += value;
                    i++;
                }
                """),
            "value=517 total=1292",
            []),
        new(
            InlineArgument,
            Fragment(
                """
                static class Store {
                    static u16 w;
                    static u16 W() { w = 999; return 70; }
                }
                inline u16 Block(u16 i) { u16 o = Store.W(); o += i; return o; }
                inline u16 Expression(u16 i) => Store.W() + i;
                """,
                "Store.w = 200;",
                """
                u16 block = Block(Store.w);
                u16 first = Store.w;
                Store.w = 200;
                u16 expression = Expression(Store.w);
                u16 last = Store.w;
                """),
            "block=270 first=999 expression=270 last=999",
            []),
        // #181: inside a method or a helper a field is read through a receiver, a ref or an aggregate parameter, which the
        // call to its right may name as a variable of its own. The left side is read first all the same: 267 against 268
        // is less and adds to 535, though the call has left 999 there. Low returns 200, for the branch not taken. Twice
        // and Flipped read their first parameter last and Leave is one expression, so all are expanded in place. A struct
        // or a union passed by value is copied before the call too, on each pass where a loop evaluates it after its body.
        new(
            FieldReadThroughAParameter,
            Fragment(
                ReceiverOrderDeclarations,
                "",
                """
                Store.Reset(); u8 less = 2; if (Store.cell.Less()) { less = 1; } else { less = 0; } u16 written = Store.cell.value; u8 calls = Store.calls;
                Store.Reset(); u8 low = 2; if (Store.cell.LessLow()) { low = 1; } else { low = 0; } u8 lowCalls = Store.calls;
                Store.Reset(); u16 sum = Store.cell.Sum();
                Store.Reset(); u16 returned = Store.cell.Returned();
                Store.Reset(); u16 passed = Store.cell.Passed();
                Store.Reset(); u16 element = Store.cells[1].SumElement(); u16 elementWritten = Store.cells[1].value;
                Store.Reset(); u16 selected = Store.cells[Store.at].SumElement();
                Store.Reset(); bool nestedLess = Store.outer.Less(); u16 nestedWritten = Store.outer.inner.value;
                Store.Reset(); u16 nested = Store.outer.Sum();
                Store.Reset(); u16 byRef = ByRef(ref Store.cell);
                Store.Reset(); u16 two = Two(ref Store.cell, ref Store.cell); u8 twoCalls = Store.calls;
                Store.Reset(); u16 inside = Inside(ref Store.outer, ref Store.outer.inner);
                Store.Reset(); u16 around = Around(ref Store.outer.inner, ref Store.outer);
                Store.Reset(); u16 byValue = ByValue(Store.cell);
                Store.Reset(); u16 overwritten = Store.cell.Overwritten(); u16 last = Store.cell.value;
                Store.Reset(); u8 passes = Store.cell.Passes(); u8 passCalls = Store.calls;
                Store.Reset(); u16 late = Store.cell.Late();
                Store.Reset(); u16 lateRead = Store.cell.LateRead();
                Store.Reset(); u16 lateWrite = Store.cell.LateWrite();
                Store.Reset(); u16 lateNamed = Store.holder.ReadNamed(); Store.Reset(); u16 lateWriteNamed = Store.holder.WriteNamed();
                Store.Reset(); u16 lateAssigned = Store.cell.LateAssigned();
                Store.Reset(); u16 copied = Copied(ref Store.cell);
                Store.Reset(); u16 copiedApart = Copied(ref Store.other);
                Store.Reset(); u8 copiedInDo = CopiedInDo(ref Store.cell);
                Store.Reset(); u16 copiedInFor = CopiedInFor(ref Store.cell);
                Store.Reset(); u8 shapeInDo = ShapeInDo(ref Store.shape);
                Store.Reset(); u16 part = Store.outer.PartPassed();
                Store.Reset(); u16 shape = ShapeOf(Store.shape, Store.Smash());
                Store.Reset(); u16 heldShape = Store.holder.Read();
                Store.Reset(); u16 afterCall = 0; switch (Store.shape) { case Dot d { afterCall = AfterCall(ref Store.shape, d.w); } case Box b { } }
                Store.Reset(); u16 afterWrite = 0; switch (Store.shape) { case Dot d { afterWrite = AfterWrite(ref Store.shape, d.w); } case Box b { } }
                Store.Reset(); u16 afterMethod = 0; switch (Store.holder.shape) { case Dot d { afterMethod = AfterMethod(ref Store.holder, d.w); } case Box b { } }
                Store.Reset(); u16 readBack = Store.cell.ReadBack();
                Store.Reset(); u16 readAtNext = Store.cell.ReadAtNext();
                Store.Reset(); u16 beforeDefault = Store.cell.BeforeDefault();
                """),
            "less=1 written=999 calls=1 low=0 lowCalls=1 sum=535 returned=535 passed=535 element=535 elementWritten=999 selected=535 "
            + "nestedLess=1 nestedWritten=999 nested=535 byRef=535 two=535 twoCalls=1 inside=535 around=535 byValue=535 overwritten=273 last=999 passes=1 passCalls=2 "
            + "late=2265 lateRead=1266 lateWrite=277 lateNamed=281 lateWriteNamed=281 lateAssigned=2265 copied=535 copiedApart=535 copiedInDo=2 copiedInFor=1802 shapeInDo=2 part=568 shape=535 heldShape=535 afterCall=337 afterWrite=337 afterMethod=337 readBack=10 readAtNext=3 beforeDefault=535",
            []),
        // The same call to the right of an assignment: what a compound assignment reads of its target and the index of its
        // element are read before it, and a receiver or an array is a place, whose method or helper sees what the call wrote. Each is written
        // over the variable itself and through a receiver.
        new(
            TargetReadBeforeItsValue,
            Fragment(
                ReceiverOrderDeclarations,
                "",
                """
                Store.Reset(); Store.cell.value += Store.Replace(); u16 added = Store.cell.value;
                Store.Reset(); Store.cell.Add(); u16 addedThrough = Store.cell.value;
                Store.Reset(); Store.words[Store.cell.slot] = Store.Move(); u16 stored = Store.words[1];
                Store.Reset(); Store.cell.StoreWord(); u16 storedThrough = Store.words[1];
                Store.Reset(); Store.words[Store.cell.slot] += Store.Move(); u16 both = Store.words[1]; u16 moved = Store.words[2];
                Store.Reset(); Store.cell.Put(Store.Replace()); u16 put = Store.cell.value;
                Store.Reset(); Store.cell.PutHere(); u16 putThrough = Store.cell.value;
                Store.Reset(); u16 plusLeft = Store.cell.PlusLeft();
                Store.Reset(); Store.cells[Store.cell.slot].Put(Store.Move()); u16 placed = Store.cells[1].value;
                Store.Reset(); Store.cell.PutElement(); u16 placedThrough = Store.cells[1].value;
                Store.Reset(); Store.cell.value += Store.Leave(); u16 left = Store.cell.value;
                Store.Reset(); Store.cell.AddLeft(); u16 leftThrough = Store.cell.value;
                Store.Reset(); Store.words[Store.cell.slot] = Store.MoveOn(); u16 on = Store.words[1]; u16 past = Store.words[3];
                Store.Reset(); Store.cell.StoreLeft(); u16 onThrough = Store.words[1]; u16 pastThrough = Store.words[3];
                Store.Reset(); u16 listed = SecondOf(Store.bytes, Store.Fill()); Store.Reset(); u16 listedThrough = Listed(Store.bytes);
                Store.Reset(); Store.cell.AddAtNext(); u16 next = Store.words[2]; u8 nextSlot = Store.cell.slot;
                """),
            "added=535 addedThrough=535 stored=268 storedThrough=268 both=278 moved=20 put=1267 putThrough=1267 plusLeft=1998 placed=535 placedThrough=535 "
            + "left=1266 leftThrough=1266 on=3 past=30 onThrough=3 pastThrough=30 listed=204 listedThrough=204 next=288 nextSlot=2",
            []),
        // #181: the call writes only the other Body, so the one passed, which the compiler could not copy, needs no copy;
        // the same whether it writes the field itself, through a method or a ref, or reads a sibling through one.
        new(
            PartPassedBesideAWrite,
            """
            struct Point { u8 x; }
            struct Body { Point at; u16 mass; void Grow(u16 to) { mass = to; } u16 Weight() => mass; }
            struct Pair
            {
                Body left; Body right;
                u16 M() => Weigh(left, Store.Grow());
                u16 ByMethod() => Weigh(left, Store.GrowByMethod());
                u16 ByRef() => Weigh(left, Store.GrowByRef());
                u16 BesideAUnion() => Weigh(left, Store.Calm());
            }
            struct Walk { u8 n; u16 w; }
            struct Rest { u16 s; }
            union Mode(Walk, Rest);
            struct Foe { u16 hp; Mode mode; u16 Step() { u16 to = 0; switch (mode) { case Walk k { to = k.w + Store.CalmOther(); } case Rest r { } } return to; } }
            union Outfit(Point, Rest);
            struct Friend { u16 hp; Outfit outfit; }
            static class Store
            {
                static Pair pair; static u8 calls; static Foe foe; static Friend friend;
                static u16 Grow() { calls += 1; pair.right.mass = 999; return 268; }
                static u16 GrowByMethod() { calls += 1; pair.right.Grow(998); return 268; }
                static u16 GrowByRef() { calls += 1; Enlarge(ref pair.right); return pair.left.Weight(); }
                static u16 Calm() { foe.mode = Rest { s: 5 }; return 268; }
                static u16 CalmOther() { friend.outfit = Rest { s: 6 }; return 268; }
            }
            void Enlarge(ref Body body) { body.mass = 997; }
            u16 Weigh(Body b, u16 v) => b.mass + v;
            void Main()
            {
                Store.pair.left.mass = 267; Store.pair.right.mass = 1; Store.calls = 0;
                u16 result = Store.pair.M();
                u16 written = Store.pair.right.mass; u8 calls = Store.calls;
                u16 byMethod = Store.pair.ByMethod(); u16 byMethodWritten = Store.pair.right.mass;
                u16 besideAUnion = Store.pair.BesideAUnion(); Store.foe.mode = Walk { n: 1, w: 267 }; u16 step = Store.foe.Step();
                u16 byRef = Store.pair.ByRef(); u16 byRefWritten = Store.pair.right.mass;
                u8 done = 1; while (true) { }
            }
            """,
            "result=535 written=999 calls=1 byMethod=535 byMethodWritten=998 besideAUnion=535 step=535 byRef=534 byRefWritten=997",
            []),
        // Compare both fields with their constant-index equivalents.
        new(
            "struct array fields take a runtime index times the stride",
            Fragment(
                "struct Actor { u8 x; u8 y; bool active; }",
                """
                Actor actors[3];
                actors[2].x = 5;
                actors[2].y = 3;
                u8 i = 2;
                """,
                """
                actors[1].active = true;
                u8 copy = actors[1].active;
                actors[i].y += 1;
                u8 runtimeCopy = actors[i].x;
                """,
                """
                actors[2].y += 1;
                u8 constantCopy = actors[2].x;
                """),
            "actors[1].active=1 copy=1 actors[2].y=5 runtimeCopy=5 constantCopy=5 actors[0].y=0 actors[1].y=0 actors[2].active=0",
            [
                Span(250, 85, 220),
                new("the runtime index over a constant one for two fields", 1, 100, 55, 95, RelativeTo: 3),
            ]),
        // Include the index work on every active pass.
        new(
            "a hand-written actor pool loop works on fixed storage",
            Fragment(
                "struct Actor { u8 x; u8 y; u8 active; }",
                "Actor actors[3] = [{ active: 1, x: 4 }, { x: 9 }, { active: 1, x: 12 }];",
                """
                for (u8 i = 0; i < countof(actors); i += 1)
                {
                    if (actors[i].active != 0) { actors[i].x += 1; }
                }
                """,
                """
                for (u8 i = 0; i < countof(actors); i += 1)
                {
                    if (actors[i].active != 0) { actors[2].x += 1; }
                }
                """),
            "actors[0].x=5 actors[1].x=9 actors[2].x=15",
            [
                Span(770, 230, 660),
                new("updating actors[i].x after testing actors[i].active over updating a constant element", 1, 70, 45, 65, RelativeTo: 3),
            ]),
        new(
            "struct array fields of mixed widths use the whole stride",
            Fragment(
                "struct Actor { u16 worldX; u8 y; }",
                "",
                """
                Actor actors[2];
                actors[1].worldX = 300;
                actors[1].y = 7;
                u8 i = 1;
                actors[i].y += 1;
                """),
            "actors[1].worldX=300 actors[1].y=8 actors[0].worldX=0 actors[0].y=0",
            [Span(420, 105, 360)]),
        // A whole element of a struct array field is copied field by field with a constant, a runtime and a
        // called index (#1318); the call runs once for the copy, not once per field.
        new(
            "a whole struct element of an array field copies every field",
            Fragment(
                """
                struct Point { u8 x; u16 y; }
                struct Holder { Point points[3]; Point pt; }
                struct Counter { u8 calls; }
                inline u8 Next(this Counter counter) { counter.calls += 1; return 2; }
                """,
                "Holder holder; Counter counter = { calls: 0 }; Point p = { x: 7, y: 300 }; u8 i = 1;",
                """
                holder.points[0] = p;
                p.x = 9;
                p.y = 500;
                holder.points[i] = p;
                holder.points[counter.Next()] = holder.points[i];
                holder.pt = holder.points[0];
                """),
            "holder.points[0].x=7 holder.points[0].y=300 holder.points[1].x=9 holder.points[1].y=500 "
            + "holder.points[2].x=9 holder.points[2].y=500 holder.pt.x=7 holder.pt.y=300 counter.calls=1",
            [Span(1060, 300, 900)]),
        new(
            "an array store can change a fixed index without changing a sibling field",
            Fragment(
                """
                struct Point { u8 x; u8 y; }
                struct Cursor { u8 current; u8 keys[2]; }
                """,
                """
                Cursor c; c.current = 1; c.keys[0] = 0;
                Point points[2];
                points[0].x = 2; points[0].y = 3;
                points[1].x = 4; points[1].y = 5;
                u8 at = 0;
                """,
                """
                u8 x = points[c.current].x;
                u8 first = points[c.keys[0]].x;
                c.keys[at] = 1;
                u8 second = points[c.keys[0]].y;
                u8 y = points[c.current].y;
                """),
            "x=4 first=2 second=5 y=5",
            []),
        // An index that reads a field of the element being written, through a local's array field and through a
        // class method's implicit field, is stored once before the copy: storing x first would otherwise move the
        // y store to another element (#1318).
        new(
            "a whole struct copy reads once an index that the copy itself writes",
            Fragment(
                """
                struct Point { u8 x; u16 y; }
                struct Holder { Point points[4]; Point pt; void Self() { points[points[0].x] = pt; } }
                """,
                """
                Holder h;
                h.points[0].x = 0; h.points[0].y = 0; h.points[1].y = 0;
                h.points[2].x = 1; h.points[2].y = 700; h.points[3].x = 2; h.points[3].y = 0;
                h.pt.x = 1; h.pt.y = 900;
                """,
                """
                h.points[3] = h.points[h.points[3].x];
                h.Self();
                """),
            "h.points[3].x=1 h.points[3].y=700 h.points[0].x=1 h.points[0].y=900 h.points[1].y=0",
            [Span(440, 150, 380)]),
        // A class value with a union field is copied as a struct value is: its tag and the bytes of its case go with its
        // other fields, to a local, an element at a constant and at a runtime index and a field (#3726).
        new(
            "a whole class value with a union field copies its fields, its tag and its case",
            """
            struct Walker { u8 hp; bool on; }
            union Mode(Walker, u8);
            struct Actor { u8 id; Mode mode; }
            static class Store { static Actor hero; static Actor others[2]; static Actor kept; }
            u8 Score(Mode mode) => mode switch { Walker w => w.on ? w.hp + 100 : w.hp, u8 n => n + 50 };
            void Main()
            {
                Store.hero.id = 3;
                Store.hero.mode = Walker { hp: 6, on: true };
                Actor copy;
                copy = Store.hero;
                Store.others[1] = Store.hero;
                u8 i = 0;
                Store.hero.id = 4;
                Store.hero.mode = 9;
                Store.others[i] = Store.hero;
                Store.kept = copy;
                u8 copyId = copy.id; u8 copyMode = Score(copy.mode);
                u8 elementId = Store.others[1].id; u8 elementMode = Score(Store.others[1].mode);
                u8 runtimeId = Store.others[0].id; u8 runtimeMode = Score(Store.others[0].mode);
                u8 fieldId = Store.kept.id; u8 fieldMode = Score(Store.kept.mode);
                u8 done = 1;
                while (true) { }
            }
            """,
            "copyId=3 copyMode=106 elementId=3 elementMode=106 runtimeId=4 runtimeMode=59 fieldId=3 fieldMode=106",
            []),
        new(
            "break and continue leave and restart a bare loop",
            Fragment(
                "",
                "",
                """
                u8 x = 0;
                u8 after = 0;
                while (true)
                {
                    x++;
                    if (x == 1) { continue; }
                    after += 1;
                    if (x == 3) { break; }
                }
                """),
            "x=3 after=2",
            [Span(640, 170, 510)]),
        new(
            "continue goes to a for loop's increment and break leaves it",
            Fragment(
                "",
                "",
                """
                u8 x = 0;
                for (u8 i = 0; i < 4; i += 1)
                {
                    if (i == 1) { continue; }
                    if (i == 3) { break; }
                    x += 1;
                }
                """),
            "x=2",
            [Span(820, 205, 640)]),
        new(
            "continue goes to a do-while loop's condition",
            Fragment(
                "",
                "",
                """
                u8 x = 0;
                do
                {
                    x++;
                    if (x == 1) { continue; }
                    x += 2;
                } while (x < 3);
                u8 y = 0;
                do
                {
                    y++;
                    if (y == 1) { continue; }
                    y += 10;
                } while (y < 1);
                """),
            "x=4 y=1",
            [Span(640, 155, 510)]),
        new(
            // The right-hand sides the first two conditions skip multiply at run time: evaluating them
            // would cost a multiply loop, far over the budget.
            "logical conditions short-circuit",
            Fragment(
                "",
                "u8 x = 0; u8 y = 1; u8 w = 200; u8 z = 0;",
                """
                if (x != 0 && y * w > 3) { z += 1; }
                if (y != 0 || x * w > 3) { z += 2; }
                if (y != 0 && x == 0) { z += 4; }
                if (y == 0 || x != 0) { z += 8; }
                """),
            "z=6",
            [Span(400, 95, 330)]),
        new(
            "a negated condition inverts its branch",
            Fragment(
                "",
                "",
                """
                u8 x = 0;
                if (!(x != 0)) { x += 1; }
                u8 y = 5;
                if (!(y != 0)) { y += 1; }
                """),
            "x=1 y=5",
            [Span(230, 55, 190)]),
        new(
            "an else-if chain takes one branch",
            Fragment(
                "",
                "u8 results[3];",
                """
                for (u8 s in 0..3)
                {
                    u8 x = s;
                    if (x == 0) { x += 1; } else if (x == 1) { x += 2; } else { x += 3; }
                    results[s] = x;
                }
                """),
            "results[0]=1 results[1]=3 results[2]=5",
            [Span(1090, 245, 900)]),
        new(
            "bitwise compound assignment masks its target directly",
            Fragment(
                "const Solid = 1; const Hazard = 2; const Toggle = 4;",
                "",
                """
                u8 flags = 10;
                flags |= Solid;
                flags &= ~Hazard;
                flags ^= Toggle;
                """),
            "flags=13",
            [Span(210, 45, 180)]),
        new(
            "16-bit bitwise compound assignment updates both bytes across storage forms",
            Fragment(
                """
                struct Flags { u16 bits; }
                inline u16 MixValue(u16 value, u16 mask)
                {
                    value |= 0x8010;
                    value &= mask;
                    value ^= 0x0305;
                    return value;
                }
                inline void MixRef(ref Flags target, u16 mask)
                {
                    target.bits |= mask;
                    target.bits &= 0x7FF8;
                    target.bits ^= 0x0102;
                }
                """,
                """
                u16 local = 0x1234;
                i16 signed = 0x0F0F;
                Flags field = { bits: 0x3579 };
                u16 values[2] = [0x0010, 0x2468];
                u16 mask = 0x8FF0;
                u16 caller = 0x0246;
                Flags refTarget = { bits: 0x1024 };
                """,
                """
                local |= 0x8000;
                local &= 0x8FF0;
                local ^= 0x0305;
                signed |= 0x4000;
                signed &= 0x4FF0;
                signed ^= -0x0FFD;
                field.bits |= 0x0804;
                field.bits &= 0x0F0F;
                field.bits ^= mask;
                values[1] |= 0x8001;
                values[1] &= 0x8FF7;
                values[1] ^= 0x0103;
                u16 fromInline = MixValue(caller, mask);
                MixRef(ref refTarget, 0x4008);
                """),
            "local=33077 signed=-16637 field.bits=33533 values[0]=16 values[1]=34146 caller=582 fromInline=33109 refTarget.bits=20778",
            [Span(2_950, 720, 2_550)]),
        new(
            "a runtime array index addresses its byte",
            Fragment("", "u8 values[4]; values[1] = 6; u8 i = 1;", "values[i] += 1;"),
            "values[0]=0 values[1]=7 values[2]=0 values[3]=0",
            [Span(130, 30, 120)]),
        new(
            "a switch compares its subject with each case",
            Fragment(
                "",
                "u8 values[4];",
                """
                for (u8 state in 0..4)
                {
                    u8 value = 0;
                    switch (state)
                    {
                        case 0 { value = 10; }
                        case 1 { value = 20; }
                        default { value = 30; }
                    }
                    values[state] = value;
                }
                """),
            "values[0]=10 values[1]=20 values[2]=30 values[3]=30",
            [Span(1370, 290, 1130)]),
        new(
            "a switch case with several values shares one body",
            Fragment(
                "",
                "u8 values[3];",
                """
                for (u8 state in 0..3)
                {
                    u8 value = 0;
                    switch (state)
                    {
                        case 0, 1 { value = 10; }
                        default { value = 30; }
                    }
                    values[state] = value;
                }
                """),
            "values[0]=10 values[1]=10 values[2]=30",
            [Span(1030, 210, 860)]),
        // A switch computes its subject at one width (#3854): 16 bits when a case's constant fits no byte, so 200 + 101
        // is 301 for every case, and no case of 45, its low byte, matches it, whatever the order of the cases, the form
        // (a parameter's default included) or a range, whose end alone fits no byte; -100 + -100 is -200, not the 56 of
        // its low byte. With no such case, 8 bits: 301 is 45. A selection stored first in the subject is stored at that
        // width, 302 in a u16.
        new(
            "a switch compares its subject at one width for every case",
            Fragment(
                """
                static class G { static u8 g; static u8 big; }
                u8 Bump() { G.g = G.g; return 1; }
                u8 Given(u8 k = (G.big + 101) switch { 45 => 2, 301 => 1, _ => 3 }) => k;
                """,
                "G.g = 0; G.big = 200; bool yes = G.g == 0; u8 a = 200; u8 b = 101; i8 n = -100;",
                """
                u8 first = (a + b) switch { 45 => 2, 301 => 1, _ => 3 };
                u8 last = (a + b) switch { 301 => 1, 45 => 2, _ => 3 };
                u8 ranged = (a + b) switch { 40..50 => 2, 250..302 => 1, _ => 3 };
                u8 signed = (n + n) switch { 56 => 2, -200 => 1, _ => 3 };
                u8 low = (a + b) switch { 45 => 2, _ => 3 };
                u8 stored = ((yes ? a + b : G.g) + Bump()) switch { 46 => 2, 302 => 1, _ => 3 };
                u8 stated = 3;
                switch (a + b) { case 45 { stated = 2; } case 301 { stated = 1; } }
                u8 defaulted = Given();
                """),
            "first=1 last=1 ranged=1 signed=1 low=2 stored=1 stated=1 defaulted=1",
            []),
        // An argument with effects runs once and in source order, however many times the helper reads it:
        // substituted by name, Twice would count twice and Back would count b before a (#1885).
        new(
            "an argument with effects runs once, in order, however often the helper reads it",
            Fragment(
                """
                struct Counter { u8 calls; }
                inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
                inline u8 Twice(u8 value) => value + value;
                u8 Back(u8 a, u8 b) => b * 16 + a;
                u8 Pair(u8 a, u8 b) => a * 16 + b;
                inline bool Ignore(u8 value) => true;
                """,
                "Counter counter = { calls: 0 }; Counter other = { calls: 0 }; u8 entered = 0;",
                """
                u8 twice = Twice(counter.Next());
                u8 back = Back(counter.Next(), counter.Next());
                bool kept = Ignore(counter.Next());
                if (Ignore(counter.Next())) { entered = 1; }
                u8 ordered = Pair(other.calls, Twice(other.Next()));
                u8 backTwice = Back(other.Next(), Twice(other.Next()));
                u8 pairNext = Pair(other.calls, other.Next());
                i16 wide = other.calls * 100 + Twice(other.Next());
                """),
            // What the call reads before the argument it stores is read first: other.calls is 0, then 3, and
            // 4 * 100 keeps the width of its statement.
            "twice=2 back=50 kept=1 entered=1 ordered=2 backTwice=98 pairNext=52 wide=410 counter.calls=5 other.calls=5",
            [Span(2_080, 640, 1_780)]),
        // A default value runs where the call leaves its argument out, after the written arguments: once, however
        // many times the body reads its parameter, none included, reading the value of an earlier argument it names,
        // and held as the value at the call like a written argument; a default with effects stores first what an
        // earlier default reads and it writes (#3199).
        new(
            "an omitted default runs once at the call, after the written arguments",
            Fragment(
                """
                struct Counter { u8 calls; }
                inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
                static class Tally { static u8 hits; static u8 shown; static u8 level; static Counter counter; }
                u8 Count() { Tally.hits = Tally.hits + 1; return Tally.hits; }
                void Show(u8 frames, u8 effect = Count()) { frames = frames + 1; }
                void Twice(u8 n = Count()) { Tally.shown = Tally.shown + n; Tally.shown = Tally.shown + n; }
                u8 Late(u8 a, u8 b = Count()) => a * 16 + b;
                u8 Shift(u8 a, u8 b = a + 1) => a * 16 + b;
                u8 Roll(u8 n = Tally.counter.Next() + 1) => n + n;
                u8 Spin(u8 start = Tally.level) { u8 total = 0; for (u8 step in 0..3) { Tally.level += 1; total += start; } return total; }
                u8 Raise() { Tally.level = Tally.level + 1; return Tally.level; }
                u8 Mixed(u8 a = Count() + Tally.level, u8 b = Raise()) => a * 16 + b;
                u8 Before(u8 a = Tally.level, u8 b = Raise()) => a * 16 + b;
                """,
                "Tally.hits = 0; Tally.shown = 0; Tally.level = 2; Tally.counter.calls = 0;",
                """
                Show(4);
                Twice();
                u8 late = Late(Count());
                u8 shift = Shift(Tally.hits = Tally.hits + 1);
                u8 roll = Roll();
                u8 mixed = Mixed();
                u8 before = Before();
                u8 spin = Spin();
                u8 hits = Tally.hits;
                u8 shown = Tally.shown;
                u8 rolls = Tally.counter.calls;
                """),
            "late=52 shift=86 roll=4 mixed=131 before=52 spin=12 hits=6 shown=4 rolls=1",
            [Span(2_700, 650, 2_250)]),
        // A value the compiler stores before its statement runs only when the condition that guards it lets it
        // (#3793): Count runs for the operands that are evaluated and for no other, so hits tells which ran, and
        // what the statement reads before the operator is read first (ordered reads 3 hits, then counts the
        // fourth, and passed reads 4 though its Count never runs), and what an operand evaluates before the value
        // it stores runs with it (unwritten leaves hits as it was). The condition is read once, before what it
        // guards: moved, again and chosen test the count that their own Count then changes. A selection still
        // computes at the width of its destination, 200 + 100 being 300 in a u16 and 44 in a byte comparison,
        // whatever its other arm stores, and a switch its subject at the width of its patterns: summed tests 300.
        new(
            "a value stored first runs only when the condition that guards it lets it",
            Fragment(
                """
                static class Tally { static u8 hits; }
                struct Walker { u8 hp; }
                union Mode(Walker, u8);
                u8 Count() { Tally.hits = Tally.hits + 1; return Tally.hits; }
                u8 Score(Mode mode) => mode switch { Walker w => w.hp, u8 n => n + 1 };
                u8 Bodied(Walker w) => Score(w);
                bool Both(bool on) => on && Count() > 0;
                u8 Pair(u8 a, u8 b) => a * 16 + b;
                """,
                "Tally.hits = 0; bool yes = Tally.hits == 0; bool no = !yes; u8 a = 200; u8 b = 100; Walker walker = { hp: 4 }; Mode mode = walker; u8 kind = 2;",
                """
                bool skipped = no && Count() > 0;
                bool ran = yes && Count() == 1;
                bool kept = yes || Count() > 0;
                bool other = no || Count() == 2;
                u8 first = yes ? Count() : 9;
                u8 second = no ? Count() : 9;
                u8 ordered = Pair(Tally.hits, yes ? Count() : 0);
                u8 passed = Pair(Tally.hits, no ? Count() : 0);
                u8 unwritten = no ? (Tally.hits = 99) + Count() : 0;
                bool orJoined = no || Score(walker) == 4;
                u8 third = no ? 9 : Count();
                u8 fourth = yes ? 9 : Count();
                u8 either = no ? Count() : Count() + 30;
                u8 arm = kind switch { 1 => Count(), 2 => Count() + 10, _ => 0 };
                u8 fallback = a switch { 1 => Count(), _ => Count() + 20 };
                u8 plain = kind switch { 2 => 5, _ => Count() };
                u8 nested = yes && (no ? Count() : 1) == 1 ? Count() : 0;
                u16 wide = yes ? a + b : Count();
                bool narrow = (yes ? a + b : Count()) > 250;
                bool helper = Both(no) || Both(yes);
                u8 looped = 0;
                while (looped < 2 && Count() > 0) { looped += 1; }
                bool joined = yes && Score(walker) == 4;
                u8 branch = no ? Score(walker) : Bodied(walker);
                u8 typed = mode switch { Walker w => Score(w), u8 n => Score(n) };
                u8 moved = Tally.hits switch { 12 => Count(), _ => 0 };
                bool again = Tally.hits == 13 && Count() == 14;
                u8 chosen = Tally.hits == 14 ? Count() : 0;
                u8 summed = (a + b) switch { 300 => Count(), 44 => Count() + 100, _ => 7 };
                u8 hits = Tally.hits;
                """),
            "skipped=0 ran=1 kept=1 other=1 first=3 second=9 ordered=52 passed=64 unwritten=0 orJoined=1 third=5 fourth=9 either=36 arm=17 fallback=28 plain=5 nested=9 "
            + "wide=300 narrow=0 helper=1 looped=2 joined=1 branch=4 typed=4 moved=13 again=1 chosen=15 summed=16 hits=16",
            [Span(9_245, 2_445, 7_900)]),
        // A selection (?: or switch expression) over a struct, a class or a union assigns each branch to the
        // destination local or a compiler-owned local and evaluates only the selected branch (#3843).
        new(
            "a selection over structs or unions leaves the chosen value and runs only its branch",
            Fragment(
                """
                static class Tally { static u8 hits; }
                struct Walker { u8 hp; u8 mp; }
                struct Lamp { u8 lit; u8 Glow() => lit; }
                union Mode(Walker, u8);
                u8 SumWalker(Walker w) => w.hp + w.mp;
                u8 ReadLamp(Lamp l) => l.Glow();
                u8 ScoreMode(Mode m) => m switch { Walker w => w.hp + w.mp, u8 n => n };
                Walker PickWalker(bool f, Walker a, Walker b) => f ? a : b;
                Lamp PickLamp(u8 k, Lamp a, Lamp b) => k switch { 1 => a, _ => b };
                Mode PickMode(bool f, Mode a, Mode b) => f ? a : b;
                Walker MakeWalker(u8 hp, u8 mp) { Tally.hits = Tally.hits + 1; Walker w = { hp: hp, mp: mp }; return w; }
                Lamp MakeLamp(u8 lit) { Tally.hits = Tally.hits + 1; Lamp l = { lit: lit }; return l; }
                Mode MakeMode(u8 hp) { Tally.hits = Tally.hits + 1; Walker w = { hp: hp, mp: 1 }; Mode m = w; return m; }
                Mode MakeExprMode(Walker w) => w;
                u8 NextKind() { Tally.hits = Tally.hits + 1; return 2; }
                u8 BumpKind() => Tally.hits = Tally.hits + 1;
                """,
                "Tally.hits = 0; u8 c = 1; u8 d = 2; Walker wa = { hp: 3, mp: 4 }; Walker wb = { hp: 10, mp: 20 }; Lamp la = { lit: 5 }; Lamp lb = { lit: 9 }; Mode ma = wa; Mode mb = 14;",
                """
                Walker s = c == 1 ? wa : wb;
                u8 sDecl = s.hp + s.mp;
                s = d switch { 1 => wa, _ => wb };
                u8 sSw = s.hp + s.mp;
                u8 sArg = SumWalker(c == 1 ? wb : wa);
                Walker sRet = PickWalker(c == 1, wa, wb);
                u8 sRetV = sRet.hp + sRet.mp;
                Walker sLazy = c == 1 ? MakeWalker(6, 2) : MakeWalker(99, 99);
                u8 sLazyV = sLazy.hp + sLazy.mp;
                Walker sSubj = NextKind() switch { 1 => MakeWalker(99, 99), 2 => MakeWalker(11, 2), _ => MakeWalker(88, 88) };
                u8 sSubjV = sSubj.hp + sSubj.mp;
                Walker sExprSubj = BumpKind() switch { 3 => MakeWalker(99, 99), 4 => wb, _ => wa };
                u8 sExprSubjV = sExprSubj.hp + sExprSubj.mp;
                Walker sDef = d switch { _ => wa };
                u8 sDefV = sDef.hp + sDef.mp;
                Walker sFromUnion = MakeExprMode(wa) switch { Walker w => w, u8 n => wb };
                u8 sFromUnionV = sFromUnion.hp + sFromUnion.mp;
                Walker sFromCall = MakeMode(18) switch { Walker w => w, u8 n => wb };
                u8 sFromCallV = sFromCall.hp + sFromCall.mp;

                Lamp l = c == 1 ? la : lb;
                u8 lDecl = l.Glow();
                l = d switch { 1 => la, _ => lb };
                u8 lSw = l.Glow();
                u8 lArg = ReadLamp(c == 1 ? lb : la);
                Lamp lRet = PickLamp(c, la, lb);
                u8 lRetV = lRet.Glow();
                Lamp lLazy = d == 1 ? MakeLamp(99) : MakeLamp(12);
                u8 lLazyV = lLazy.Glow();

                Mode m = c == 1 ? ma : mb;
                u8 mDecl = ScoreMode(m);
                m = d switch { 1 => ma, _ => mb };
                u8 mSw = ScoreMode(m);
                u8 mArg = ScoreMode(c == 1 ? mb : ma);
                Mode mRet = PickMode(c == 1, ma, mb);
                u8 mRetV = ScoreMode(mRet);
                Mode mLazy = c == 1 ? MakeMode(15) : MakeMode(99);
                u8 mLazyV = ScoreMode(mLazy);

                u8 hits = Tally.hits;
                """),
            "sDecl=7 sSw=30 sArg=30 sRetV=7 sLazyV=8 sSubjV=13 sExprSubjV=30 sDefV=7 sFromUnionV=7 sFromCallV=19 lDecl=5 lSw=9 lArg=9 lRetV=5 lLazyV=12 mDecl=7 mSw=14 mArg=14 mRetV=7 mLazyV=16 hits=7",
            [Span(6_800, 1_600, 5_800)]),
        // A value the compiler stores before its statement is a local of the type its place computes it at (#3850),
        // so each statement leaves what the same statement leaves when nothing is stored first: the helper of each
        // pair writes what the value before it reads, which stores that value first, and its twin writes nothing.
        // A selection of bytes in a u16 holds 300 (#3844), and the subject of a switch stays where it is read. A
        // byte value computed at 16 bits keeps what the operators around it read of
        // it: 0 - 100 is 65436 halved unsigned, signed once an i8 is subtracted from it, a u16 that an i16 is added
        // to, and below an i16 of -3 as the -99 its 16 bits are. In a byte it wraps, 300 being 44, unless a word
        // divides it. Inside the subject of a switch it has the one width the patterns compare at, 16 bits beside a
        // 301, which no 45 matches (#3854). The index of a target written or passed by ref is a byte, and an element
        // or a field of an initializer the whole value of its type; a number in a union field the value of its own
        // type, the union's case it is stored in, so a byte sum there wraps: 200 + 100 + 1 is 45.
        new(
            "a value stored first is computed at the width of its place",
            Fragment(
                """
                static class G { static u8 g; static u8 hits; }
                struct P { u16 x; u8 y; }
                union Mode(P, u8);
                struct Holder { u8 k; Mode m; }
                u8 Read(Mode mode) => mode switch { P p => p.y, u8 v => v };
                inline u8 Slot() { u8 fresh = 2; return fresh; }
                void Set(ref P p) { p.y = 9; }
                u8 Quiet() => 1;
                u8 Bump() { G.g = G.g; return 1; }
                u8 Half() => 2;
                u8 Two() { G.g = G.g; return 2; }
                i8 Under() => 1;
                i8 Neg() { G.g = G.g; return 1; }
                u8 Count() { G.hits = G.hits + 1; return G.hits; }
                """,
                "G.g = 100; G.hits = 0; u8 arr[4] = [0, 0, 0, 0]; P ps[3]; ps[1].y = 0; ps[2].x = 0; ps[2].y = 0; u8 k = 1; u8 a = 200; u8 b = 100; u8 c = 1; u8 z = 0; u8 two = 2; i16 n = -3; u16 w = 7; bool yes = G.hits == 0;",
                """
                u16 plain = (yes ? a + G.g : 0) + Quiet();
                u16 moved = (yes ? a + G.g : 0) + Bump();
                u8 armPlain = (yes ? a + b : c) switch { 300 => 1, 44 => 2, _ => 7 };
                u8 arm = (yes ? a + b : c) switch { 300 => Count(), 44 => Count() + 1, _ => 7 };
                u16 halfPlain = (z - G.g) / Half();
                u16 half = (z - G.g) / Two();
                i16 keptPlain = ((z - G.g) - Under()) / two;
                i16 kept = ((z - G.g) - Neg()) / two;
                i16 pickedPlain = ((yes ? z - G.g : 0) - Under()) / two;
                i16 picked = ((yes ? z - G.g : 0) - Neg()) / two;
                i16 mixedPlain = n + (z - G.g) / Half();
                i16 mixed = n + (z - G.g) / Two();
                bool belowPlain = n < (z - G.g) + Quiet();
                bool below = n < (z - G.g) + Bump();
                u8 lowPlain = ((a + G.g) + Quiet()) / two;
                u8 low = ((a + G.g) + Bump()) / two;
                u8 dividedPlain = (u8)(((a + G.g) + Quiet()) / w);
                u8 divided = (u8)(((a + G.g) + Bump()) / w);
                u8 subjectPlain = ((a + G.g) + Quiet()) switch { 301 => 1, _ => 2 };
                u8 subject = ((a + G.g) + Bump()) switch { 301 => 1, _ => 2 };
                u8 eachPlain = ((a + G.g) + Quiet()) switch { 45 => 2, 301 => 1, _ => 3 };
                u8 each = ((a + G.g) + Bump()) switch { 45 => 2, 301 => 1, _ => 3 };
                G.g = 0;
                arr[(yes ? k : G.g) + Bump()] = 5;
                arr[yes ? Slot() : k] += 6;
                arr[(yes ? k : G.g) + Bump()] += 1;
                ps[(yes ? k : G.g) + Bump()].x = 7;
                Set(ref ps[(yes ? k : G.g) + Bump()]);
                G.g = 100;
                u16 list[2] = [(yes ? a + G.g : 0) + Bump(), 1];
                P made = { x: (yes ? a + G.g : 0) + Bump(), y: 1 };
                Holder held = { k: 1, m: (a + G.g) + Bump() };
                u8 inUnion = Read(held.m);
                u8 second = arr[2];
                u16 field = ps[2].x;
                u8 passed = ps[2].y;
                u16 element = list[0];
                u16 member = made.x;
                """),
            "plain=301 moved=301 armPlain=1 arm=1 halfPlain=32718 half=32718 keptPlain=-50 kept=-50 pickedPlain=-50 picked=-50 "
            + "mixedPlain=32715 mixed=32715 belowPlain=0 below=0 lowPlain=22 low=22 dividedPlain=43 divided=43 subjectPlain=1 subject=1 eachPlain=1 each=1 second=12 field=7 passed=9 element=301 member=301 inUnion=45",
            [Span(32_700, 13_050, 29_700)]),
        // A parameter is the value at the call: a helper that reads it in a loop or after a write must not see the
        // field its argument names change under it, nor re-evaluate a pure query that reads that field (#1910).
        new(
            "an argument the helper reads in a loop keeps the value at the call",
            Fragment(
                """
                struct Counter { u8 calls; }
                pure u8 Peek(Counter counter) => counter.calls;
                inline u8 Sum(ref Counter counter, u8 start)
                {
                    u8 total = 0;
                    for (u8 step in 0..3) { counter.calls += 1; total += start; }
                    return total;
                }
                inline u8 Wait(ref Counter counter, bool low)
                {
                    u8 passes = 0;
                    while (low) { counter.calls += 1; passes += 1; if (passes == 4) { break; } }
                    return passes;
                }
                inline u8 After(ref Counter counter, u8 start)
                {
                    counter.calls += 5;
                    return start;
                }
                inline u8 Drain(this Counter counter, u8 start)
                {
                    u8 total = 0;
                    for (u8 step in 0..3) { counter.calls += 1; total += start; }
                    return total;
                }
                inline u8 Outer(ref Counter c) { u8 s = Sum(ref c, c.calls); return s; }
                inline u8 Pass(ref Counter c, u8 v) { u8 s = Sum(ref c, v + 0); return s; }
                inline u8 Bump(ref Counter c) { c.calls += 5; return 0; }
                inline u8 Mix(ref Counter c, u8 start) { u8 r = Bump(ref c) + start; return r; }
                struct Hero
                {
                    u8 x;
                    Counter held;
                    inline u8 Count(u8 v) { u8 t = 0; for (u8 s in 0..3) { held.calls += 1; t += v; } return t; }
                    inline u8 ViaRef(ref Counter k) { u8 r = Count(k.calls); return r; }
                    inline u8 ViaCopy(Counter k, ref Hero h) { u8 r = Count(k.calls); return r; }
                    inline u8 Spin(u8 start) { u8 t = 0; for (u8 s in 0..3) { x += 1; t += start; } return t; }
                    inline u8 Run() { u8 r = Spin(x); return r; }
                }
                """,
                "Counter counter = { calls: 1 }; Hero hero;",
                """
                u8 sum = Sum(ref counter, counter.calls);
                counter.calls = 1;
                u8 waited = Wait(ref counter, Peek(counter) == 1);
                counter.calls = 2;
                u8 after = After(ref counter, counter.calls);
                counter.calls = 1;
                u8 drain = counter.Drain(counter.calls);
                counter.calls = 1;
                u8 outer = Outer(ref counter);
                counter.calls = 1;
                u8 forwarded = Pass(ref counter, counter.calls);
                counter.calls = 1;
                u8 mix = Mix(ref counter, counter.calls);
                hero.x = 1;
                u8 spin = hero.Spin(hero.x);
                hero.x = 1;
                u8 run = hero.Run();
                hero.held.calls = 1;
                u8 viaRef = hero.ViaRef(ref hero.held);
                hero.held.calls = 1;
                u8 viaCopy = hero.ViaCopy(hero.held, ref hero);
                """),
            "sum=3 waited=4 after=2 drain=3 outer=3 forwarded=3 mix=1 spin=3 run=3 viaRef=3 viaCopy=3 counter.calls=6",
            [Span(6800, 1600, 5600)]),
        // The innermost declaration wins (#2213): inside the scope of a parameter or local named like a static class,
        // 'Anim.First', 'Anim.Table[i]' and 'Anim.Twice()' are the variable's, and outside it they are the class's. A
        // variable of the type of its own name, 'Big Big', still sees that enum's members.
        new(
            "a variable named like a static class hides the class's constants, tables and methods in its scope",
            Fragment(
                """
                struct Q { u8 First; u8 y; u8 Table[3]; u16 Wide; bool Flag; }
                static class Anim { const u8 First = 9; const u8 Table[] = [1, 2, 3]; const u8 Wide = 9; const u8 Flag = 9; static u8 Twice(u8 n) { return n + n; } }
                enum Big { A = 300, B }
                u8 Twice(this Q q) { return q.First + 100; }
                void F(ref Q Anim) { Anim.First = 5; Anim.y = Anim.First; Anim.Table[1] = 7; }
                u8 Read(Q Anim, u8 i) { return Anim.First + Anim.Twice() + Anim.Table[i] + Anim.Table[1]; }
                inline u16 Wide(Q Anim) { let v = Anim.Wide; return v; }
                inline bool Flag(Q Anim) { bool b = Anim.Flag; return b; }
                void Pick(Big Big, ref Q o) { let w = Big.B; if (Big == Big.A) { o.Wide = w; } }
                void Own(ref Q o)
                {
                    Big Big = Big.B;
                    u16 w = Big;
                    if (Big == Big.B) { Big = Big.A; }
                    o.Wide = w + Big;
                }
                inline u8 Local()
                {
                    u8 before = Anim.First + Anim.Table[2];
                    Q Anim = { First: 1, y: 2 };
                    Anim.First = 6;
                    Anim.Table[0] = 4;
                    return before + Anim.First + Anim.Twice() + Anim.Table[0];
                }
                u8 Outside(u8 i) { return Anim.First + Anim.Twice(3) + Anim.Table[i]; }
                """,
                "Q q = { First: 1, y: 2 }; Q r = { First: 2, y: 0, Wide: 300, Flag: true }; r.Table[0] = 4; r.Table[1] = 5; r.Table[2] = 6;",
                """
                F(ref q);
                u8 read = Read(r, 2);
                u8 local = Local();
                u8 outside = Outside(1);
                u16 wide = Wide(r);
                bool flag = Flag(r);
                Q p;
                Pick(Big.A, ref p);
                u16 pick = p.Wide;
                Own(ref p);
                u16 own = p.Wide;
                """),
            "q.First=5 q.y=5 q.Table[1]=7 read=115 local=128 outside=17 wide=300 flag=1 pick=301 own=601",
            [Span(1_970, 445, 1_630)]),
        // So for an enum (#2251): inside the scope of a value named like an enum of another type (a parameter, a local, a
        // designation, the implicit receiver of a class whose receiver is named like the enum), 'Anim.First' is the
        // value's field, which a store, a 'let', a bool read, a named argument and a default value take as the field's,
        // and outside it the enum's member. A variable of the enum of its own name, 'Dir Dir', still sees that enum's
        // members, also through a helper whose call substitutes the argument for it: an inline one keeps 'Dir.Down' in
        // a local constant and table and 'Big.B' in a 'let' as the members, not as members of the argument (#2252).
        new(
            "a value named like an enum hides the enum's members in its scope",
            Fragment(
                """
                enum Anim { A, First, Flag, Wide }
                enum Dir { Up, Down }
                enum Big { A = 300, B }
                enum hero { A, Flag }
                struct Q { u16 First; u8 y; bool Flag; u16 Wide; }
                struct P { u8 z; }
                union U(Q, P);
                interface IUse { u16 Apply(Q Anim, u8 k) { return Anim.Wide + k; } }
                struct User : IUse { u8 n; }
                struct Hero { bool Flag; bool Get() { bool b = Flag; return b; } }
                void F(ref Q Anim) { Anim.First = 5; Anim.y = (u8)Anim.First; }
                inline u16 Wide(Q Anim) { let v = Anim.Wide; return v; }
                u16 Size(Q Anim) { let v = Anim.Wide; return v; }
                inline bool Flag(Q Anim) { bool b = Anim.Flag; return b; }
                bool Held(Q Anim) { bool b = Anim.Flag; return b; }
                u16 Named(Q Anim, u8 k) { return Anim.Wide + k; }
                u16 Default(Q Anim, u16 k = Anim.Wide) { return k; }
                inline u16 Through(IUse item, Q q) => item.Apply(k: 1, Anim: q);
                u16 Pick(U u)
                {
                    u16 w = 0;
                    switch (u)
                    {
                        case Q Anim { bool b = Anim.Flag; let v = Anim.Wide; if (b) { w = v; } }
                        case P p { w = p.z; }
                    }

                    return w;
                }
                inline u16 Local()
                {
                    u8 before = Anim.Wide;
                    Q Anim = { First: 300, y: 2 };
                    let v = Anim.First;
                    u16 r = v + before;
                    return r;
                }
                u8 Turn(Dir Dir) { let d = Dir.Down; u8 t = 9; if (Dir == Dir.Up) { t = d; } return t; }
                inline u8 Step(Dir Dir)
                {
                    const Dir Seq[] = [Dir.Up, Dir.Down];
                    const u8 K = Dir.Down + 1;
                    u8 t = K;
                    if (Dir == Dir.Down) { t = t + Seq[1]; }
                    return t;
                }
                inline u16 Wider(Big Big) { let w = Big.B; u16 r = 0; if (Big == Big.A) { r = w; } return r; }
                """,
                "Q q = { First: 1, y: 2 }; Q r = { First: 2, y: 0, Wide: 300, Flag: true }; User user; Hero h; h.Flag = true; U u = r;",
                """
                F(ref q);
                u16 wide = Wide(r);
                u16 size = Size(r);
                bool flag = Flag(r);
                bool held = Held(r);
                u16 named = Named(k: 1, Anim: r);
                u16 omitted = Default(r);
                u16 through = Through(user, r);
                u16 picked = Pick(u);
                bool got = h.Get();
                u16 local = Local();
                u8 turn = Turn(Dir.Up);
                u8 step = Step(Dir.Down);
                u16 wider = Wider(Big.A);
                """),
            "q.First=5 q.y=5 wide=300 size=300 flag=1 held=1 named=301 omitted=300 through=301 picked=300 got=1 local=303 turn=1 step=3 wider=301",
            [Span(2_805, 645, 2_320)]),
        // A parameter is a copy (#2031): a helper that writes it never changes the variable the call names, though
        // it never reads it again, and a constant, an expression or an omitted default compiles, held in a local.
        new(
            "a helper that writes its by-value parameter leaves the caller's variable alone",
            Fragment(
                """
                struct Box { u8 value; }
                inline void Set(u8 n) { n = 5; }
                inline u8 Inc(u8 n) { n += 1; return 0; }
                inline void Bump(u8 n) { n++; }
                inline void SetD(u8 n = 9) { n = 5; }
                inline void Outer(u8 n) { Set(n); }
                inline u8 SetE(u8 a, u8 n = a + 1) { n += 1; return n; }
                inline void SetE2(u8 a, u8 n = a) { n += 1; }
                """,
                "u8 c = 3; u8 d = 3; u8 e = 3; u8 g = 3; u8 f = 3; u8 a = 40; u8 k = 3; u8 k2 = 3; u8 v = 0; Box box = { value: 3 };",
                """
                Set(c);
                Inc(d);
                Bump(e);
                Outer(f);
                Set(box.value);
                Inc(g + 1);
                Set(9);
                SetD();
                v = SetE(k);
                SetE2(k2);
                """),
            "c=3 d=3 e=3 g=3 f=3 box.value=3 k=3 k2=3 v=5 a=40",
            [Span(700, 180, 560)]),
        // So is a parameter a helper writes through a receiver call (#4663), of a byte or a word: the call writes the
        // copy, which the helper reads after it, and a constant argument compiles.
        new(
            "a helper that writes its by-value parameter through a receiver call writes its copy",
            Fragment(
                """
                void Grow(this u8 n) { n = 5; }
                void Lift(u8 n) { n.Grow(); }
                void Raise(this i16 n) { n += 1000; }
                i16 Widen(i16 n) { n.Raise(); return n; }
                """,
                "u8 h = 3; i16 j = 3; i16 w = 0; i16 w9 = 0;",
                """
                Lift(h);
                Lift(9);
                w = Widen(j);
                w9 = Widen(9);
                """),
            "h=3 j=3 w=1003 w9=1009",
            [Span(525, 135, 545)]),
        new(
            "value-returning functions compile like inline expressions",
            Fragment(
                """
                u8 set_flag(u8 flags, u8 mask) { return flags | mask; }
                u8 clear_flag(u8 flags, u8 mask) { return flags & ~mask; }
                """,
                "u8 flags = 6;",
                """
                flags = set_flag(flags, 1);
                flags = clear_flag(flags, 2);
                """),
            "flags=5",
            [Span(130, 30, 110)]),
        new(
            "a byte cast of an inline call that folds to a wide constant reads its low byte",
            Fragment(
                """
                inline pure i16 Id(i16 value) => value;
                inline pure u8 Low(u8 page) => page;
                """,
                "",
                """
                u8 b255 = (u8)Id(255);
                u8 b256 = (u8)Id(256);
                u8 b300 = Low((u8)Id(300));
                u8 masked = (u8)((u16)Id(300) & 255);
                """),
            "b255=255 b256=0 b300=44 masked=44",
            [Span(150, 35, 125)]),
        new(
            "logical values are 0 or 1",
            Fragment(
                "",
                "u8 x = 1; u8 y = 0;",
                """
                u8 both = x != 0 && y != 0;
                u8 bothTrue = x != 0 && y == 0;
                u8 either = x != 0 || y != 0;
                u8 neither = x == 0 || y != 0;
                u8 notX = !(x != 0);
                u8 notY = !(y != 0);
                """),
            "both=0 bothTrue=1 either=1 neither=0 notX=0 notY=1",
            [Span(630, 125, 510)]),
        new(
            "a conditional value takes one branch",
            Fragment(
                "",
                "u8 moving = 1; u8 fast = 2;",
                """
                u8 speed = moving != 0 ? fast : 0;
                u8 idle = moving == 0 ? fast : 7;
                """),
            "speed=2 idle=7",
            [Span(220, 40, 170)]),
        // `px - q` and `wu + w` compile only because `q` is an i16 and `wu` a u16, and `ws`, `wd` and
        // `sh + px` only because a word type that constants give yields to the other word type: a let
        // that mixes the two word types is an error.
        new(
            "let takes the smallest type a literal fits, and byte arithmetic with a wide constant an i16",
            Fragment(
                "",
                "u8 s = 2; i16 px = 600; u16 w = 1000; bool c = s == 2;",
                """
                let q = 512 + s * 8;
                let x = q - 480;
                let v = 300;
                let n = -1;
                let d = s - 300;
                let big = s + 40000;
                let wu = w + 300;
                let fromPx = px - q;
                let fromW = wu + w;
                let ws = s + 300 + w;
                let wd = w - (s + 300);
                let k = 200 + 100;
                let z = c ? -1 : 0;
                let zs = c ? -1 : s;
                let zr = c ? -1 : 300;
                let t = ~200 + 100;
                let sh = (512 >> s) + px;
                u8 negative = 0;
                if (n < 0) { negative += 1; }
                if (d < 0) { negative += 2; }
                if (z < 0) { negative += 4; }
                u8 high = 0;
                if (big > 32767) { high = 1; }
                """),
            "q=528 x=48 v=300 n=-1 d=-298 big=40002 wu=1300 fromPx=72 fromW=2300 ws=1302 wd=698 k=300 z=-1 zs=-1 zr=-1 t=-101 sh=728 negative=7 high=1",
            [Span(3450, 825, 2870)]),
        // Each bit of `same` is a comparison whose answer depends on the type the rule gives: an i16 whatever the
        // byte operand's sign, a u16 for a constant above 32767, and a typed u16 over the i16 that constants give.
        // An i16 against a constant above 32767 is below it, so `e < 40000` agrees with `small + 300 < 40000`.
        // Each pair of bits of `also` puts a comparison in place beside the same one through a let: a suffixed
        // literal has its suffix's type, a shifted constant is an i16 and a `?:` over a typed u16 is a u16.
        // `neg - 300 < -301` fails if `neg` loads without its sign.
        new(
            "a comparison of byte arithmetic with a wide constant means the same in place as through a let",
            Fragment(
                "",
                "u8 s = 2; u8 small = 200; i8 neg = -2; u16 low = 1000; u16 w = 40000; bool c = s == 2;",
                """
                let d = s - 300;
                let e = small + 300;
                u8 same = 0;
                if (s - 300 < 0) { same += 1; }
                if (d < 0) { same += 2; }
                if (small + 300 < 40000) { same += 4; }
                if (e < 40000) { same += 8; }
                if (neg - 300 < 0) { same += 16; }
                if (s + 40000 > 32767) { same += 32; }
                if (s + 300 - low > 1000) { same += 64; }
                if (s + 300 - 400 < 0) { same += 128; }
                let su = s - 300u16;
                let sh = (512 >> s) - 600;
                let sc = (c ? w : 0) - 300;
                u8 also = 0;
                if (s - 300u16 > 32767) { also += 1; }
                if (su > 32767) { also += 2; }
                if ((512 >> s) - 600 < 0) { also += 4; }
                if (sh < 0) { also += 8; }
                if (neg - 300 < -301) { also += 16; }
                if ((c ? w : 0) - 300 > 32767) { also += 32; }
                if (sc > 32767) { also += 64; }
                """),
            "d=-298 e=500 same=255 also=127",
            [Span(5000, 1300, 4100)]),
        // An i8 against a u8 or a constant 128..255 compares as an i16, which holds both ranges: as bytes, -1 and 255
        // are the same byte and 200 reads as -56. Each bit of `neg`, `pos` and `eq` is one comparison, with the i8 on
        // either side; the bits that must stay clear catch a byte comparison that answers the other way. An i8 operation
        // wraps as a byte, as a let of it would, so `p + p` is -56 and still compares as a byte.
        new(
            "an i8 compared with an unsigned byte above 127 compares both values",
            Fragment(
                "",
                "i8 m1 = -1; i8 p = 100; i8 m56 = -56; u8 b200 = 200; u8 b100 = 100;",
                """
                u8 neg = 0;
                if (m1 < 200) { neg += 1; }
                if (m1 <= 128) { neg += 2; }
                if (m1 < b200) { neg += 4; }
                if (200 > m1) { neg += 8; }
                if (b200 > m1) { neg += 16; }
                if (m1 != 255) { neg += 32; }
                if (m1 == 255) { neg += 64; }
                if (m1 >= 128) { neg += 128; }
                u8 pos = 0;
                if (p < 200) { pos += 1; }
                if (p <= 128) { pos += 2; }
                if (p < b200) { pos += 4; }
                if (p == b100) { pos += 8; }
                if (p > 128) { pos += 16; }
                if (p >= b200) { pos += 32; }
                u8 eq = 0;
                if (m56 == 200) { eq += 1; }
                if (m56 == b200) { eq += 2; }
                if (b200 != m56) { eq += 4; }
                if (p < p + p) { eq += 8; }
                bool below = m1 < b200;
                bool same = m56 == 200;
                """),
            "neg=63 pos=15 eq=4 below=1 same=0",
            [Span(2_795, 1_025, 2_285)]),
        // A negative constant against a u8 or u8 arithmetic compares at 16 bits and signed, as an i8 variable of the
        // same value does: as bytes, -1 reads as 255 and -56 as 200. Each bit of `neg` is one comparison, with the
        // constant on either side; bit 32 must stay clear, as must bit 64, where the cast decides that `(u8)-1` is
        // 255. Bit 128 is a u8 against a constant 0..255, which keeps its answer. Each bit of `wide` is a constant
        // that fits no byte: one below -128 compares signed too, as an unsigned word would read it as 65407 or
        // 65236, so bit 64 must stay clear; one above 255 still compares unsigned (bits 16 and 32). The bits of
        // `word` are a u16 against a negative constant, which has a fixed answer: `>`, `>=` and `!=` are true and `<`,
        // `<=` and `==` false, whatever the u16 holds, on either side and for a u16 operation (`w + 0`), a value of
        // 65535 and -300 as well as -1 and `(i16)-1`; the bits of `none` must stay clear. `(u16)-1` reads as 65535, and
        // `(u8)0 - 1` is an operation the target computes, no constant the rule reads.
        new(
            "a u8 compared with a negative constant compares both values",
            Fragment(
                "",
                "u8 b200 = 200; u16 w100 = 100; u16 wmax = 65535;",
                """
                u8 neg = 0;
                if (b200 > -1) { neg += 1; }
                if (-1 < b200) { neg += 2; }
                if (b200 != -56) { neg += 4; }
                if (b200 + 0 > -1) { neg += 8; }
                if (b200 >= -128) { neg += 16; }
                if (b200 == -56) { neg += 32; }
                if (b200 > (u8)-1) { neg += 64; }
                if (b200 > 100) { neg += 128; }
                u8 wide = 0;
                if (b200 > -129) { wide += 1; }
                if (b200 > -300) { wide += 2; }
                if (b200 + 0 > -300) { wide += 4; }
                if (-300 < b200) { wide += 8; }
                if (b200 < 300) { wide += 16; }
                if (b200 < 40000) { wide += 32; }
                if (b200 < -129) { wide += 64; }
                u8 word = 0;
                if (w100 > -1) { word += 1; }
                if (-300 < w100) { word += 2; }
                if (wmax > -1) { word += 4; }
                if (-1 < wmax) { word += 8; }
                if (w100 >= -300) { word += 16; }
                if (w100 + 0 != -1) { word += 32; }
                if (-1 != wmax) { word += 64; }
                if (wmax > (i16)-1) { word += 128; }
                u8 none = 0;
                if (wmax < -1) { none += 1; }
                if (wmax <= -1) { none += 2; }
                if (wmax == -1) { none += 4; }
                if (-1 > w100) { none += 8; }
                if (-300 >= w100 + 0) { none += 16; }
                if (-1 == wmax) { none += 32; }
                if (wmax != (u16)-1) { none += 64; }
                if (w100 > (u8)0 - 1) { none += 128; }
                bool above = b200 > -1;
                bool same = b200 == -56;
                bool wordTrue = wmax > -1;
                bool wordFalse = wmax == -1;
                """),
            "neg=159 wide=63 word=255 none=0 above=1 same=0 wordTrue=1 wordFalse=0",
            [Span(3_650, 1_180, 2_900)]),
        // An i8 or i16 against a u16 compares both values, as C# does through an int: a negative signed value is below
        // every u16, and one of 0 or more compares with it unsigned. As words, -1 and 65535 are the same and 40000 reads
        // as -25536. Each bit of `holds` and `more` is one comparison that holds, with the signed operand on either side,
        // and each bit of `none` one that must stay clear; `p` (1000) against `w` (40000) fails if the words compare
        // signed, and `n` (-1) against `wmax` (65535) or `w1000` (1000) if they compare unsigned. A typed constant,
        // `100i16`, is signed too. The bits of `eq` are words that differ in one byte only, of which bits 2 and 8 must
        // stay clear. Each bit of `left` and `leftNone` puts one comparison on the left of `||`, where it jumps when
        // true, beside a false `n > w`: the bits of `left` hold and those of `leftNone` must stay clear.
        new(
            "a signed value compared with a u16 compares both values",
            Fragment(
                "",
                "i16 n = -1; i8 m = -1; i16 p = 1000; u16 w = 40000; u16 wmax = 65535; u16 w1000 = 1000;",
                """
                u8 holds = 0;
                if (n < w) { holds += 1; }
                if (m < w) { holds += 2; }
                if (w > n) { holds += 4; }
                if (n <= wmax) { holds += 8; }
                if (p < w) { holds += 16; }
                if (wmax >= m) { holds += 32; }
                if (n != wmax) { holds += 64; }
                if (p == w1000) { holds += 128; }
                u8 more = 0;
                if (n + 0 < w + 0) { more += 1; }
                if (w + 0 > m) { more += 2; }
                if (p >= w1000) { more += 4; }
                if (p > w1000 - 1) { more += 8; }
                if (100i16 < w) { more += 16; }
                if (m < w1000) { more += 32; }
                if (w1000 >= n) { more += 64; }
                u8 none = 0;
                if (n == wmax) { none += 1; }
                if (n > w) { none += 2; }
                if (w < m) { none += 4; }
                if (p >= w) { none += 8; }
                if (wmax <= n) { none += 16; }
                if (m == wmax) { none += 32; }
                if (p != w1000) { none += 64; }
                if (n + 0 >= w + 0) { none += 128; }
                u8 eq = 0;
                if (p != w1000 + 1) { eq += 1; }
                if (p == w1000 + 1) { eq += 2; }
                if (w1000 + 256 != p) { eq += 4; }
                if (w1000 + 256 == p) { eq += 8; }
                u8 left = 0;
                if (p != w1000 + 256 || n > w) { left += 1; }
                if (n < w || n > w) { left += 2; }
                if (w1000 >= n || n > w) { left += 4; }
                if (p == w1000 || n > w) { left += 8; }
                if (p < w || n > w) { left += 16; }
                if (w > p || n > w) { left += 32; }
                if (p <= w1000 || n > w) { left += 64; }
                if (w >= p || n > w) { left += 128; }
                u8 leftNone = 0;
                if (p == w1000 + 256 || n > w) { leftNone += 1; }
                if (p > w || n > w) { leftNone += 2; }
                if (w <= p || n > w) { leftNone += 4; }
                if (w1000 < m || n > w) { leftNone += 8; }
                if (p >= w || n > w) { leftNone += 16; }
                if (w < p || n > w) { leftNone += 32; }
                if (m == wmax || n > w) { leftNone += 64; }
                if (p != w1000 || n > w) { leftNone += 128; }
                bool below = n < w;
                bool same = n == wmax;
                """),
            "holds=255 more=127 none=0 eq=5 left=255 leftNone=0 below=1 same=0",
            [Span(7_340, 2_665, 6_365)]),
        // No 16-bit comparison holds a signed value and a constant only a u16 holds (above 32767) either, so an i16
        // against 40000 has a fixed answer too: `<`, `<=` and `!=` are true and `>`, `>=` and `==` false, whatever the
        // i16 holds. Bits 1, 2 and 4 of `minus` (-1) and `plus` (32767) are the true ones; bits 8, 16 and 32 must stay
        // clear, as must bit 64 of `minus`: `(i16)32767 + 1` is i16 arithmetic, which wraps to -32768, as a let of it
        // would. Each bit of `other` is one more that holds: the constant on the left, an i8, i16 arithmetic (`n + 0`),
        // -25536, whose bits are 40000's, and `(u16)-25536`, which is 40000; and `(i16)40000`, which is -25536 and
        // compares as one.
        new(
            "an i16 compared with a constant only a u16 holds has a fixed answer",
            Fragment(
                "",
                "i16 n1 = -1; i16 nmax = 32767; i16 nbits = -25536; i8 m1 = -1;",
                """
                u8 minus = 0;
                if (n1 < 40000) { minus += 1; }
                if (n1 <= 40000) { minus += 2; }
                if (n1 != 40000) { minus += 4; }
                if (n1 > 40000) { minus += 8; }
                if (n1 >= 40000) { minus += 16; }
                if (n1 == 40000) { minus += 32; }
                if (n1 < (i16)32767 + 1) { minus += 64; }
                u8 plus = 0;
                if (nmax < 40000) { plus += 1; }
                if (nmax <= 40000) { plus += 2; }
                if (nmax != 40000) { plus += 4; }
                if (nmax > 40000) { plus += 8; }
                if (nmax >= 40000) { plus += 16; }
                if (nmax == 40000) { plus += 32; }
                u8 other = 0;
                if (40000 > n1) { other += 1; }
                if (40000 != nbits) { other += 2; }
                if (m1 < 40000) { other += 4; }
                if (n1 + 0 < 40000) { other += 8; }
                if (nbits < 40000) { other += 16; }
                if (!(nbits == 40000)) { other += 32; }
                if (n1 > (i16)40000) { other += 64; }
                if (n1 < (u16)-25536) { other += 128; }
                bool below = n1 < 40000;
                bool same = nbits == 40000;
                """),
            "minus=7 plus=7 other=255 below=1 same=0",
            [Span(2_500, 700, 2_150)]),
        // A sum or difference of i8 values is signed, so it compares as signed against a constant or another operand
        // on either side, and as an i16 against an unsigned byte that may exceed 127, as a bare i8 does; so does a
        // `?:` with an i8 arm. Each bit of `signed` is one such comparison; the bits of `unsigned` must stay clear,
        // since arithmetic of u8 values compares unsigned: `big + 0` is 200 and `big + 100` wraps to 44.
        new(
            "a comparison of i8 arithmetic is signed, and one of u8 arithmetic is not",
            Fragment(
                "",
                "i8 m1 = -1; i8 m3 = -3; u8 b200 = 200; u8 big = 200; u8 one = 1; bool pick = true;",
                """
                u8 signed = 0;
                if (m1 + 0 < 5) { signed += 1; }
                if ((m1 + 0) < b200) { signed += 2; }
                if (5 > m1 + 0) { signed += 4; }
                if (b200 > (m1 + 0)) { signed += 8; }
                if (m1 - 1 < 0) { signed += 16; }
                if (m3 + one < m1) { signed += 32; }
                if (m1 + 0 != b200) { signed += 64; }
                if ((pick ? m1 : 0) < 5) { signed += 128; }
                u8 unsigned = 0;
                if (big + 0 < 5) { unsigned += 1; }
                if (big + 100 > 100) { unsigned += 2; }
                if (big + 0 < one) { unsigned += 4; }
                """),
            "signed=255 unsigned=0",
            [Span(1_650, 490, 1_350)]),
        // A let of an i8, or of byte arithmetic over one, is an i8, so it compares as signed as the same expression in
        // place does; a let of a u8 stays unsigned, and so does a mask with a byte constant.
        new(
            "a let of an i8 or of i8 arithmetic stays signed, and one of a u8 does not",
            Fragment(
                "const u8 K = 0x0F;",
                "i8 m1 = -1; u8 big = 200; const u8 MASK = 0xFF;",
                """
                let c = m1;
                let a = m1 + 0;
                let u = big;
                let k = m1 & 0xFF;
                let kc = m1 & MASK;
                let kt = m1 & (u8)0xFF;
                u8 r = 0;
                if (c < 5) { r += 1; }
                if (a < 5) { r += 2; }
                if (!(u < 5)) { r += 4; }
                if (!(k < 5)) { r += 8; }
                if (!(kc < 5)) { r += 16; }
                if (!(kt < 5)) { r += 32; }
                if (!((m1 & MASK) < 5)) { r += 64; }
                u8 s = 0;
                { u8 K = 200; let x = m1 & K; if (x < 5) { s += 1; } }
                { const u8 L = 0x0F; }
                { u8 L = 200; let y = m1 & L; if (y < 5) { s += 2; } }
                """),
            "c=-1 a=-1 u=200 k=255 kc=255 kt=255 r=127 s=3",
            [Span(1_400, 350, 1_160)]),
        // A comparison that is 16-bit only because an i8 meets an unsigned byte that may exceed 127 compares the
        // bytes its operands give: each is computed as a byte, wrapping as a variable of that byte would, and then
        // extended by its sign, so an operation means the same whatever it is compared with. With `i8 p = 100`,
        // `p + p` is -56 against a u8, a constant or another operand alike (bits 1, 2, 4 and 64), `m1 + b200` is 199
        // as an i8, -57 (bit 8), and `big + 100` wraps to 44 as a u8 (bit 16). With a word operand the operation
        // computes at 16 bits instead: `s + 1` over a `u8 s` of 255 is 256 against a `u16 w` (bit 32).
        new(
            "a mixed-sign byte comparison computes each side as a byte, and a word one at 16 bits",
            Fragment(
                "",
                "i8 p = 100; i8 m1 = -1; u8 b100 = 100; u8 b200 = 200; u8 big = 200; u8 s = 255; u16 w = 255;",
                """
                u8 wrapped = 0;
                if (p + p < b200) { wrapped += 1; }
                if (!(p + p > b100)) { wrapped += 2; }
                if (p + p < 200) { wrapped += 4; }
                if (!(m1 + b200 > b100)) { wrapped += 8; }
                if (p > big + 100) { wrapped += 16; }
                if (w < s + 1) { wrapped += 32; }
                if (p + p != b200) { wrapped += 64; }
                """),
            "wrapped=127",
            [Span(1_750, 570, 1_450)]),
        // A selection whose arms mix an i8 with an unsigned byte that may exceed 127 holds each arm's own value, which
        // no byte holds together, so it is an i16 in place as through a let: `nopick ? m1 : big` is 200 and
        // `pick ? m1 : big` is -1 against a u8 or a constant alike (bits 1 to 16), the same through a let (bit 32)
        // and a switch (bit 64); it yields to a typed u16, so adding a `u16 w300` gives 500, and a byte destination
        // still takes the low byte, 255 for -1.
        new(
            "a selection of an i8 and a u8 holds each arm's own value",
            Fragment(
                "",
                "i8 m1 = -1; u8 big = 200; u8 b100 = 100; u16 w300 = 300; bool pick = b100 == 100; bool nopick = b100 == 3;",
                """
                u8 own = 0;
                if (!((nopick ? m1 : big) < b100)) { own += 1; }
                if ((pick ? m1 : big) < b100) { own += 2; }
                if ((nopick ? m1 : 200) > 150) { own += 4; }
                if ((pick ? m1 : big) < 0) { own += 8; }
                if ((nopick ? big : m1) < 0) { own += 16; }
                let held = nopick ? m1 : big;
                if (held == 200) { own += 32; }
                let chosen = b100 switch { 3 => m1, _ => big };
                if (chosen > b100) { own += 64; }
                let total = (nopick ? m1 : big) + w300;
                u8 low = (u8)(pick ? m1 : big);
                """),
            "own=127 total=500 low=255",
            [Span(2_200, 570, 1_800)]),
        // A parameter named like an outer const hides it, as a local does (#2037): the helper reads its argument, 100,
        // not the constant 15.
        new(
            "a parameter named like a const reads its argument",
            Fragment(
                """
                struct Box { u8 v; }
                const u8 P = 0x0F;
                void Probe(u8 P, ref Box got) { got.v = P; }
                """,
                "Box got; got.v = 0;",
                """
                Probe(100, ref got);
                u8 seen = got.v;
                """),
            "seen=100",
            [Span(100, 20, 82)]),
        // A caller's parameter or local named like a global const hides it (#2044): the argument P.v is read before
        // the helper clears P, so got.v is 100, not 0.
        new(
            "a parameter or local named like a const keeps its argument at the call",
            Fragment(
                """
                struct Box { u8 v; }
                const u8 P = 0x0F;
                inline void Bump(u8 a, ref Box r, ref Box got) { r.v = 0; got.v = a; }
                void ViaParameter(ref Box P, ref Box got) { Bump(P.v, ref P, ref got); }
                void ViaLocal(ref Box got) { Box P; P.v = 100; Bump(P.v, ref P, ref got); }
                """,
                "Box got; got.v = 0; Box held; held.v = 100;",
                """
                ViaParameter(ref held, ref got);
                u8 fromParameter = got.v;
                got.v = 0;
                ViaLocal(ref got);
                u8 fromLocal = got.v;
                """),
            "fromParameter=100 fromLocal=100",
            [Span(340, 75, 280)]),
        // Each pair of values computes an operation in place and the same one through a let: an i16 that constants
        // give, a typed u16 that makes the operation around it unsigned, a mask, which is typed like any operation
        // and never negative, and a `?:` over a typed u16, which is a u16.
        new(
            "a value of byte arithmetic with a wide constant is the same in place as through a let",
            Fragment(
                "",
                "u8 s = 2; u16 w = 40000; u16 w0 = 0; i8 x2 = -2; i16 k = 300; bool c = s == 2;",
                """
                let d = s - 300;
                let h = d / 2;
                i16 half = (s - 300) / 2;
                i16 shifted = (s - 300) >> 1;
                let tw = (s - 300) + w;
                u16 inPlaceW = ((s - 300) + w) / 2;
                u16 letW = tw / 2;
                let tx = w0 + x2;
                u16 inPlaceX = (w0 + x2) / 2;
                u16 letX = tx / 2;
                let tm = (s - k) & 0xFF;
                u8 inPlaceM = (u8)(((s - k) & 0xFF) / 2);
                u16 letM = (u16)(tm / 2);
                let tc = (c ? w : 0) - 300;
                u16 inPlaceC = ((c ? w : 0) - 300) / 2;
                u16 letC = tc / 2;
                """),
            "d=-298 h=-149 half=-149 shifted=-149 inPlaceW=19851 letW=19851 inPlaceX=32767 letX=32767 inPlaceM=107 letM=107 tc=39700 inPlaceC=19850 letC=19850",
            [Span(3950, 860, 3350)]),
        // A mask has the type of the operation it is, so a mask over a word computes its product at word width, and a `?:`
        // over a typed u16 is a u16 that compares as a word. A mask with a byte constant is never negative, so it shifts
        // and divides as an unsigned value even over an i8, and a `?:` that holds a u16 divides as a u16. Each pair of
        // bits is one comparison or result in place beside the same one through a let: both bits of `mask` and of `pick`
        // must be set, the pairs `sh`, `dv` and `sel` must agree.
        new(
            "a byte mask and a selection of a word compare in place as through a let",
            Fragment(
                "",
                "u16 w = 200; u16 big = 40000; u8 b = 100; bool c = b == 100; i8 x = -1; u8 s = 2; u16 w2 = 60000; bool no = b == 3;",
                """
                let mw = w & 0xFF;
                let t = c ? big : 0;
                u8 mask = 0;
                if ((w & 0xFF) * 2 > 255) { mask += 1; }
                if (mw * 2 > 255) { mask += 2; }
                u8 pick = 0;
                if ((c ? big : 0) > b) { pick += 1; }
                if (t > b) { pick += 2; }
                let m = x & 0xF0;
                u8 sh = (x & 0xF0) >> 4;
                u8 shLet = m >> 4;
                u8 dv = (x & 0xF0) / 16;
                u8 dvLet = m / 16;
                let sv = no ? s - 300 : big;
                u16 sel = w2 / (no ? s - 300 : big);
                u16 selLet = w2 / sv;
                """),
            "mw=200 t=40000 mask=3 pick=3 m=240 sh=15 shLet=15 dv=15 dvLet=15 sv=40000 sel=1 selLet=1",
            [Span(7_050, 2_480, 6_300)]),
        // A constant wider than a byte, in byte arithmetic or a byte compound assignment, is taken as its low byte: (2 - 300) & 0xFF is 214.
        new(
            "a wide constant in byte arithmetic or a byte compound assignment takes its low byte",
            Fragment(
                "",
                "u8 s = 2;",
                """
                u8 r = (u8)(((s - 300) & 0xFF) / 2);
                u8 wide = 0;
                if (((s - 300) & 0xFF) * 2 > 255) { wide = 1; }
                u8 t = (s - 300) & 0xFF;
                u8 a = (s + 300) & 0xFF;
                u8 l = (300 + s) & 0xFF;
                u8 arr[2];
                arr[0] = s;
                arr[1] = s;
                u8 i = s - 1;
                u8 j = s - 2;
                arr[i] = (u8)(arr[i] - 300);
                arr[j] = (u8)(arr[j] + 300);
                u8 d = arr[1];
                u8 e = arr[0];
                """),
            "r=107 wide=1 t=214 a=46 l=46 d=214 e=46",
            [Span(1_710, 355, 1_450)]),
        // A byte destination divides at word width when a byte of the operation's signedness does not hold the constant:
        // 200 over an i8 and -100 (65436 unsigned) over a u8 change the result at byte width.
        new(
            "a byte constant that a byte of the operation's signedness does not hold divides at word width",
            Fragment(
                "",
                "i8 v = -120; u8 u = 250;",
                """
                i8 sq = (i8)(v / 200);
                i8 sr = (i8)(v % 200);
                u8 uq = (u8)(u / -100);
                u8 ur = (u8)(u % -100);
                """),
            "sq=0 sr=-120 uq=0 ur=250",
            [Span(10_300, 4_070, 9_450)]),
        // A constant that a byte of the operation's signedness holds divides at byte width, about a quarter of what a word
        // division costs: -5 over an i8 and 200 over a u8.
        new(
            "a byte constant that a byte of the operation's signedness holds divides at byte width",
            Fragment(
                "",
                "i8 v = -120; u8 u = 250;",
                """
                i8 sb = v / -5;
                u8 ub = u / 200;
                """),
            "sb=24 ub=1",
            [Span(1_380, 620, 1_320)]),
        new(
            "shift counts beyond a word saturate before conversion to the operand width",
            Fragment("", "u16 n = 33; i16 s = -17; u8 b = 1;",
                "u16 l = n << 65536; u16 r = n >> 65536; i16 a = s >> 65537; u8 small = b << 256;"),
            "l=0 r=0 a=-1 small=0",
            []),
        // A shift is arithmetic when its type is signed, and a shifted constant has the type it gives arithmetic, so a
        // negative one shifts its sign in by a runtime count as folded, into a word or a byte; a typed u16 and a
        // constant only a u8 holds shift logically, and an i16 200, which no i8 holds, shifts at word width into a byte.
        new(
            "a constant shifted right by a runtime count shifts as its type says, as folded",
            Fragment(
                "",
                "u8 n = 2;",
                """
                i16 sf = -16 >> 2;
                i16 sh = -16 >> n;
                i8 sb = (i8)(-16 >> n);
                let sl = -16 >> n;
                u8 ub = 200 >> n;
                u16 uw = (u16)65520 >> n;
                u8 wb = (u8)((i16)200 >> n);
                """),
            "sf=-4 sh=-4 sb=-4 sl=-4 ub=50 uw=16380 wb=50",
            [Span(1360, 535, 1210)]),
        // A word in fixed storage shifted right by 8 into a byte is its high byte, signed or not, cast or not, a local's
        // or a field's (#3756); into a word it still shifts, with the sign of its type.
        new(
            "a word in fixed storage shifted right by 8 into a byte is its high byte",
            Fragment(
                "static class Hold { static i16 v; }",
                "i16 neg = -300; i16 pos = 300; u16 big = 0xABCD; Hold.v = -300;",
                """
                u8 nh = (u8)((u16)neg >> 8);
                u8 ph = (u8)((u16)pos >> 8);
                u8 bh = (u8)(big >> 8);
                u8 sh = (u8)(neg >> 8);
                u8 bias = (u8)(((u16)neg >> 8) ^ 128);
                u8 fh = (u8)(Hold.v >> 8);
                i16 sw = neg >> 8;
                u16 uw = big >> 8;
                """),
            "nh=254 ph=1 bh=171 sh=254 bias=126 fh=254 sw=-2 uw=171",
            [Span(520, 120, 440)]),
        // A byte compared with a const array's element at a constant index or one in fixed storage reads the element in
        // place, whichever side it is on and whatever the comparison, alone or in a short-circuit test (#3756): it costs
        // little more than the same comparisons of bytes in fixed storage, the baseline.
        new(
            "a byte compared with a const array element at a fixed index reads it in place",
            Fragment(
                "const u8 Edges[] = [10, 20, 30, 128, 255];",
                "u8 i = 1; u8 a = 20; u8 lo = 19; u8 hi = 21; u8 e0 = 10; u8 e1 = 20; u8 e2 = 30; u8 e3 = 128; u8 e4 = 255;",
                """
                u8 r = 0;
                if (a == Edges[i]) { r += 1; }
                if (lo < Edges[i]) { r += 2; }
                if (hi < Edges[i]) { r += 4; }
                if (hi > Edges[i]) { r += 8; }
                if (a > Edges[i]) { r += 16; }
                if (a <= Edges[2]) { r += 32; }
                if (a >= Edges[4]) { r += 64; }
                if (a != Edges[3]) { r += 128; }
                u8 left = 0;
                if (Edges[i] > lo) { left += 1; }
                if (Edges[i] < a) { left += 2; }
                bool inside = hi > Edges[i] || (a == Edges[i] && lo > Edges[0]);
                bool outside = lo > Edges[i] || (lo == Edges[i] && hi > Edges[0]);
                """,
                """
                u8 r2 = 0;
                if (a == e1) { r2 += 1; }
                if (lo < e1) { r2 += 2; }
                if (hi < e1) { r2 += 4; }
                if (hi > e1) { r2 += 8; }
                if (a > e1) { r2 += 16; }
                if (a <= e2) { r2 += 32; }
                if (a >= e4) { r2 += 64; }
                if (a != e3) { r2 += 128; }
                u8 left2 = 0;
                if (e1 > lo) { left2 += 1; }
                if (e1 < a) { left2 += 2; }
                bool inside2 = hi > e1 || (a == e1 && lo > e0);
                bool outside2 = lo > e1 || (lo == e1 && hi > e0);
                """),
            "r=171 left=1 inside=1 outside=0 r2=171 left2=1 inside2=1 outside2=0",
            [Span(1_770, 370, 1_580), new("the table reads over the fixed bytes", 1, 440, 70, 435, RelativeTo: 3)]),
        new(
            "a const array index read at run time is one load from its table in ROM",
            Fragment(
                """
                enum Piece { I, O, T }
                const u8 Steps[] = [1, 2, 4, 8, 16];
                const i8 Deltas[4] = [-3, -1, 1];
                static class Board
                {
                    const Piece Order[] = [Piece.T, Piece.I, Piece.O];
                    const bool Solid[] = [false, true, false];
                }
                """,
                "u8 i = 2; u8 j = 0; i16 w = 2;",
                """
                const u8 Near[] = [7, 9];
                u8 step = Steps[i];
                i8 delta = Deltas[j];
                i16 wide = Deltas[j + 1];
                i8 tail = Deltas[i + 1];
                Piece piece = Board.Order[i];
                bool solid = Board.Solid[i - 1];
                u8 hits = 0;
                if (Board.Solid[i - 1]) { hits += 1; }
                if (Deltas[j] < 0) { hits += 2; }
                u8 near = Near[j + 1];
                w = 100 + Steps[(u8)w];
                """),
            "step=4 delta=-3 wide=-1 tail=0 piece=1 solid=1 hits=3 near=9 w=104",
            [Span(1500, 300, 1300)]),
        new(
            "an enum with a value over 255 keeps its 16 bits",
            Fragment(
                """
                enum Big { L = 45, A = 300, B }
                enum Turn { Back = -1, Stay, Ahead }
                struct Holder { Big kind; u8 tag; }
                Big Flip(Big value) => value == Big.A ? Big.B : Big.A;
                inline Big Pick(u8 i) { u8 next = i + 1; return next > 1 ? Big.B : Big.L; }
                """,
                "",
                """
                Big a = Big.A;
                Big b = Big.B;
                Holder holder;
                holder.kind = b;
                Big kinds[2];
                kinds[1] = Big.L;
                u8 hits = 0;
                if (a == Big.A) { hits += 1; }
                if (b != Big.L) { hits += 2; }
                if (holder.kind != Big.L) { hits += 4; }
                if (kinds[1] != b) { hits += 8; }
                u16 raw = (u16)b;
                let near = Big.A;
                Big flipped = Flip(a);
                Big picked = Pick(1);
                Turn turn = Turn.Back;
                if (turn < Turn.Stay) { hits += 16; }
                holder.tag = 9;
                u8 onLocal = 0;
                switch (b) { case Big.L { onLocal = 1; } case Big.B { onLocal = 2; } default { onLocal = 3; } }
                u8 onField = 0;
                switch (holder.kind) { case Big.L { onField = 1; } case Big.B { onField = 2; } default { onField = 3; } }
                u8 onElement = 0;
                switch (kinds[1]) { case Big.B { onElement = 1; } case Big.L { onElement = 2; } default { onElement = 3; } }
                """),
            "a=300 b=301 holder.kind=301 holder.tag=9 kinds[1]=45 hits=31 raw=301 near=300 flipped=301 picked=301 turn=-1 onLocal=2 onField=2 onElement=2",
            [Span(2_250, 520, 1_820)]),
        new(
            "an element read at a runtime index compares with its own width and sign",
            Fragment(
                """
                enum Big { L = 45, A = 300, B }
                struct Holder { u16 vals[3]; u8 tag; }
                struct Bag
                {
                    i16 vals[3];
                    inline u8 Near(u8 i) { u8 near = 0; if (vals[i] <= 45) { near += 1; } if (vals[i] == 45) { near += 2; } return near; }
                }
                """,
                "u8 i = 2;",
                """
                u16 ws[3];
                i16 ns[3];
                Big ks[3];
                Holder holder;
                Bag bag;
                ws[i] = 301;
                ns[i] = -211;
                ks[i] = Big.B;
                holder.vals[i] = 301;
                bag.vals[i] = -211;
                u8 wide = 0;
                if (ws[i] == 45) { wide += 1; }
                if (45 == ws[i]) { wide += 2; }
                if (ws[i] != 45) { wide += 4; }
                if (ws[i] < 46) { wide += 8; }
                if (ws[i] <= 45) { wide += 16; }
                if (ws[i] > 45) { wide += 32; }
                if (ws[i] >= 46) { wide += 64; }
                if (holder.vals[i] == 45) { wide += 128; }
                u8 signed = 0;
                if (ns[i] == 45) { signed += 1; }
                if (45 == ns[i]) { signed += 2; }
                if (ns[i] != 45) { signed += 4; }
                if (ns[i] < 44) { signed += 8; }
                if (ns[i] <= 45) { signed += 16; }
                if (ns[i] > 44) { signed += 32; }
                if (ns[i] >= 45) { signed += 64; }
                if (bag.vals[i] < 44) { signed += 128; }
                u8 near = bag.Near(i);
                u8 onWord = 0;
                switch (ws[i]) { case 45 { onWord = 1; } case 301 { onWord = 2; } default { onWord = 3; } }
                u8 onSigned = 0;
                switch (ns[i]) { case 45 { onSigned = 1; } case -211 { onSigned = 2; } default { onSigned = 3; } }
                u8 onEnum = 0;
                switch (ks[i]) { case Big.L { onEnum = 1; } case Big.B { onEnum = 2; } default { onEnum = 3; } }
                i8 bs[3];
                bs[i] = -3;
                u8 other = 0;
                if (bs[i] < 0) { other += 1; }
                if (ws[i] == 45 && i == 2) { other += 2; }
                bool same = ws[i] == 45;
                u8 pick = ws[i] == 45 ? 1 : 2;
                u8 high = (u8)(ws[i] >> 8);
                u8 half = (u8)(ws[i] / 2);
                """),
            "ws[2]=301 ns[2]=-211 ks[2]=301 wide=100 signed=156 near=1 onWord=2 onSigned=2 onEnum=2 other=1 same=0 pick=2 high=1 half=150",
            [Span(4700, 1300, 3900)]),
        new(
            ReusedArrayName,
            """
            struct Wide { u16 x; u8 y; }
            struct Narrow { u16 x; }
            void Main()
            {
                u8 i = 2;
                u16 first = 0;
                u16 adjacent = 0;
                u16 last = 0;
                {
                    Wide slots[3];
                    slots[2].x = 9;
                    first = slots[i].x;
                }
                {
                    Narrow slots[3];
                    u16 guard = 42;
                    slots[i].x = 1234;
                    adjacent = guard;
                    last = slots[2].x;
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            "first=9 adjacent=42 last=1234", []),
        new(
            ShadowedArray,
            """
            struct Small { u8 x; u8 y; }
            struct Big { u8 x; u8 y; u8 z; }
            void Main()
            {
                u8 i = 1;
                Small slots[3];
                slots[1].x = 9;
                u8 first = slots[i].x;
                u8 inner = 0;
                {
                    Big slots[3];
                    slots[1].x = 11;
                    inner = slots[i].x;
                }
                u8 last = slots[i].x;
                u8 done = 1;
                while (true) { }
            }
            """,
            "first=9 inner=11 last=9", []),
        new(
            "a struct array index costs about the same for a wide stride as for a narrow one",
            StrideSource(),
            "narrow[1].y=1 wide[1].y=1 wide[1].kind=1 wide[0].y=0",
            [
                new("the narrow access", 1, 150, 45, 130),
                new("the wide access", 3, 180, 65, 160),
                new("the wide access over the narrow one", 3, 60, 40, 60, RelativeTo: 1),
            ]),
        new(
            "an initializer assignment holds a value a call reads from the target before it stores",
            """
            struct P { u8 x; u8 y; }
            static class Shared { static P p; }
            u8 PX() => Shared.p.x;
            inline u8 PXS() { u8 v = Shared.p.x; return v; }
            void Main()
            {
                Shared.p = P { x: 1, y: 2 };
                Shared.p = P { x: 5, y: PX() };
                u8 r1y = Shared.p.y;
                Shared.p = P { x: 1, y: 2 };
                Shared.p = P { x: 6, y: PXS() };
                u8 r2y = Shared.p.y;
                u8 done = 1;
                while (true) { }
            }
            """,
            "r1y=1 r2y=1",
            []),
        new(
            "an initializer assignment reads what a ref parameter shares with another parameter or a field before it stores",
            """
            struct P { u8 x; u8 y; }
            struct Box { P k; u8 sx; u8 KX() => k.x; void Reset() { k = P { x: 1, y: KX() }; } void Sibling() { k = P { x: sx, y: 3 }; } }
            static class Ops
            {
                static void Swap(ref P a, ref P b) { a = P { x: b.y, y: b.x }; }
                static void SetFrom(ref P a, u8 v) { a = P { x: 9, y: v }; }
            }
            void Main()
            {
                P g = { x: 1, y: 2 };
                P h = { x: 3, y: 4 };
                Box box;
                box.k = P { x: 6, y: 8 };
                box.sx = 7;
                Ops.Swap(ref g, ref g);
                Ops.SetFrom(ref h, h.x);
                box.Reset();
                u8 r1x = g.x; u8 r1y = g.y;
                u8 r2x = h.x; u8 r2y = h.y;
                u8 r3x = box.k.x; u8 r3y = box.k.y;
                box.Sibling();
                u8 r4x = box.k.x; u8 r4y = box.k.y;
                u8 done = 1;
                while (true) { }
            }
            """,
            "r1x=2 r1y=1 r2x=9 r2y=3 r3x=1 r3y=6 r4x=7 r4y=3",
            []),
        new(
            "an initializer assignment through a ref parameter reads the variable, or the element, it names before it stores",
            """
            struct P { u8 x; u8 y; }
            static class Shared { static P g; }
            void Set(ref P a) { a = P { x: Shared.g.y, y: Shared.g.x }; }
            void Swap(ref P a) { a = P { x: a.y, y: a.x }; }
            void Main()
            {
                Shared.g = P { x: 1, y: 2 };
                P arr[2];
                Set(ref Shared.g);
                arr[0] = P { x: 3, y: 4 };
                Swap(ref arr[0]);
                u8 gx = Shared.g.x; u8 gy = Shared.g.y; u8 ax = arr[0].x; u8 ay = arr[0].y;
                u8 done = 1;
                while (true) { }
            }
            """,
            "gx=2 gy=1 ax=4 ay=3",
            []),
        new(
            "an initializer assignment stands in the branches, loops and switch cases of a function",
            """
            struct P { u8 x; u8 y; }
            void Main()
            {
                P p;
                u8 n = 1;
                if (n == 1) { p = P { x: 1 }; } else { p = P { x: 2 }; }
                u8 a = p.x;
                while (n < 4) { p = P { x: n, y: 9 }; n++; }
                u8 b = p.x; u8 by = p.y;
                for (u8 k = 0; k < 2; k++) { p = P { y: k }; }
                u8 c = p.x; u8 cy = p.y;
                switch (n) { case 4 { p = P { x: 7 }; } default { p = P { x: 8 }; } }
                u8 d = p.x; u8 dy = p.y;
                u8 done = 1;
                while (true) { }
            }
            """,
            "a=1 b=3 by=9 c=0 cy=1 d=7 dy=0",
            []),
        new(
            "an initializer assignment evaluates the index of its target once while it clears the omitted fields",
            """
            struct P { u8 x; u8 y; }
            struct Q { P inner; u8 z; }
            struct Counter { u8 calls; }
            inline u8 Pick(this Counter counter) { counter.calls += 1; return 1; }
            void Main()
            {
                Q qs[2];
                Counter counter = { calls: 0 };
                qs[0].inner.y = 21; qs[1].inner.y = 22; qs[1].z = 24;
                qs[counter.Pick()] = Q { z: 6 };
                u8 ran = counter.calls; u8 s0y = qs[0].inner.y; u8 s1y = qs[1].inner.y; u8 s1z = qs[1].z;
                u8 done = 1;
                while (true) { }
            }
            """,
            "ran=1 s0y=21 s1y=0 s1z=6",
            []),
        new(
            "an initializer assignment clears the omitted nested struct and array fields, at a runtime element too",
            """
            struct P { u8 x; u8 y; }
            struct Q { P inner; u8 arr[3]; u8 z; }
            struct R { P inner; u8 z; }
            void Main()
            {
                Q q;
                q.inner.x = 11; q.inner.y = 12; q.arr[0] = 13; q.arr[2] = 15; q.z = 1;
                q = Q { z: 5 };
                R qs[2];
                qs[0].inner.y = 21; qs[1].inner.y = 22; qs[1].inner.x = 23; qs[1].z = 24;
                u8 i = 1;
                qs[i] = R { z: 6 };
                u8 qz = q.z; u8 qix = q.inner.x; u8 qiy = q.inner.y; u8 qa0 = q.arr[0]; u8 qa2 = q.arr[2];
                u8 s0y = qs[0].inner.y; u8 s1y = qs[1].inner.y; u8 s1a = qs[1].inner.x; u8 s1z = qs[1].z;
                u8 done = 1;
                while (true) { }
            }
            """,
            "qz=5 qix=0 qiy=0 qa0=0 qa2=0 s0y=21 s1y=0 s1a=0 s1z=6",
            []),
        new(
            "an initializer assignment into a union case switches the case and zeroes the payload it leaves, also as a union field of a struct",
            """
            struct Walk { u8 wx; u16 wy; }
            struct Fly { u8 wing; }
            union Phase(Walk, Fly);
            struct S { u8 a; Phase u; u8 b; }
            void Main()
            {
                Phase ph;
                ph = Walk { wx: 31, wy: 600 };
                ph = Fly { wing: 5 };
                u8 wing = 0;
                switch (ph) { case Walk x { } case Fly f { wing = f.wing; } }
                ph = Walk { wx: 41 };
                u8 wx = 0; u16 wy = 1; u8 walks = 0;
                switch (ph) { case Walk x { wx = x.wx; wy = x.wy; walks = 1; } case Fly f { } }
                Walk w = { wx: 21, wy: 22 };
                S s2 = { a: 1, b: 2 };
                s2 = S { b: 3, u: w };
                u8 s2a = s2.a; u8 s2b = s2.b; u8 s2x = 0; u16 s2y = 0;
                switch (s2.u) { case Walk x { s2x = x.wx; s2y = x.wy; } case Fly f { } }
                u8 done = 1;
                while (true) { }
            }
            """,
            "wing=5 wx=41 wy=0 walks=1 s2a=0 s2b=3 s2x=21 s2y=22",
            []),
        new(
            "an initializer assignment into a union case holds a call's value, also a receiver call, in a slot of its own",
            """
            struct Walk { u16 a; u8 b; }
            struct Fly { u8 wing; }
            union Phase(Walk, Fly);
            struct Counter { u8 calls; }
            u16 Roll() { return 400; }
            inline u8 Pick(this Counter counter) { counter.calls += 1; return counter.calls; }
            void Main()
            {
                Phase gph;
                Counter counter = { calls: 0 };
                gph = Walk { a: Roll(), b: counter.Pick() };
                u16 a = 0; u8 b = 0;
                switch (gph) { case Walk w { a = w.a; b = w.b; } case Fly f { } }
                u8 calls = counter.calls;
                u8 done = 1;
                while (true) { }
            }
            """,
            "a=400 b=1 calls=1",
            []),
        // A name rooted at a case designation, by source form (a whole designation of a struct case and of a scalar
        // case, a nested struct of one, a scalar field of one, an expression over one) and by what consumes it: the
        // three programs below are the table, one per kind of consumer.
        new(
            "a case designation, a nested struct of one, a scalar field and an expression over it are values of their type: declared, assigned to a local, a field and an element, returned, read in an expression and as the receiver of a call, a bool as 0 or 1, and a scalar designation is written; a declaration's initializer may name its type",
            """
            struct Walker { u8 hp; bool on; }
            struct Inner { u8 a; bool b; }
            struct Outer { u8 z; Inner inner; }
            union Mode(Walker, u8);
            union Wide(Walker, u16);
            union Pair(Outer, Inner);
            struct Holder { u8 before; Walker walker; u8 after; }
            static class Store { static Mode current; static Wide wide; static Pair pair; static Walker walkers[2]; static Holder holder; }
            u8 Twice(u8 v) { return v + v; }
            bool Lit(this bool b) => b;
            Walker Read(Mode mode) { switch (mode) { case Walker w { return w; } case u8 n { } } Walker none; return none; }
            void Main()
            {
                Walker assigned;
                Inner nested;
                u8 declaredHp = 0; bool declaredOn = false; bool receiverOn = false; u8 i = 1;
                Store.holder.before = 1; Store.holder.after = 2;
                Store.current = Walker { hp: 6, on: true };
                switch (Store.current)
                {
                    case Walker w
                    {
                        Walker declared = w;
                        declaredHp = declared.hp; declaredOn = declared.on;
                        assigned = w;
                        Store.holder.walker = w;
                        Store.walkers[i] = w;
                        receiverOn = w.on.Lit();
                    }
                    case u8 n { }
                }
                Walker returned = Read(Store.current);
                u8 assignedHp = assigned.hp; bool assignedOn = assigned.on;
                u8 fieldHp = Store.holder.walker.hp; bool fieldOn = Store.holder.walker.on;
                u8 before = Store.holder.before; u8 after = Store.holder.after;
                u8 elementHp = Store.walkers[1].hp; bool elementOn = Store.walkers[1].on; u8 untouched = Store.walkers[0].hp;
                u8 returnedHp = returned.hp; bool returnedOn = returned.on;
                Store.wide = Walker { hp: 1, on: true };
                u8 staleHp = 0; bool staleOn = false;
                switch (Store.wide) { case Walker w { Store.wide = 1798; Walker stale = w; staleHp = stale.hp; staleOn = stale.on; } case u16 v { } }
                Outer outer;
                outer.z = 2; outer.inner.a = 5; outer.inner.b = true;
                Store.pair = outer;
                u8 madeA = 0;
                switch (Store.pair) { case Outer o { nested = o.inner; Inner made = o.inner; madeA = made.a; } case Inner k { } }
                u8 nestedA = nested.a; bool nestedB = nested.b;
                Store.current = 9;
                u8 sum = 0; u8 twice = 0; u8 held = 0; u8 picked = 0;
                switch (Store.current)
                {
                    case Walker w { }
                    case u8 n { sum = n + 50; twice = Twice(n); u8 copy = n; held = copy; picked = n > 3 ? n : 0; n = 5; n += 1; }
                }
                u8 written = Store.current switch { Walker w => 0, u8 n => n };
                Walker typed = Walker { hp: 2, on: true };
                u8 typedHp = typed.hp; bool typedOn = typed.on;
                u8 done = 1;
                while (true) { }
            }
            """,
            "declaredHp=6 declaredOn=1 receiverOn=1 assignedHp=6 assignedOn=1 fieldHp=6 fieldOn=1 before=1 after=2 elementHp=6 elementOn=1 untouched=0 returnedHp=6 returnedOn=1 staleHp=6 staleOn=1 madeA=5 nestedA=5 nestedB=1 sum=59 twice=18 held=9 picked=9 written=6 typedHp=2 typedOn=1",
            []),
        new(
            "a case designation, a nested struct of one, a scalar field and an expression over it convert to a union as any value of their type does: assigned to a local, an element, a union field of a struct, of an element and of a class and to the union it views, declared, set in an initializer and returned by a helper; a case initializer converts declared as assigned",
            """
            struct Walker { u8 hp; bool on; }
            union Mode(Walker, u8);
            union Flag(Walker, bool);
            struct Holder { u8 before; Mode mount; u8 after; }
            struct Hero { u8 a; Mode mode; }
            struct Inner { u8 a; bool b; }
            struct Outer { u8 z; Inner inner; }
            union Pair(Outer, Inner);
            static class Store { static Mode current; static Mode slots[2]; static Holder holders[2]; static Hero hero; static Pair pair; static Flag flag; }
            inline u8 Score(Mode mode)
            {
                u8 score = 0;
                switch (mode)
                {
                    case Walker w { score = w.hp; if (w.on) { score += 100; } }
                    case u8 n { score = n; score += 50; }
                }
                return score;
            }
            Mode Wrap(Walker walker) => walker;
            void Main()
            {
                Mode local = 3;
                Holder held = { before: 1, after: 2 };
                Mode saved = 0;
                Holder made = { before: 0, after: 0 };
                Mode wrapped = 0;
                Store.current = Walker { hp: 6, on: true };
                switch (Store.current)
                {
                    case Walker w
                    {
                        local = w; Store.slots[1] = w; held.mount = w; Store.holders[1].mount = w; Store.hero.mode = w;
                        Mode declared = w; saved = declared;
                        Holder built = { before: 3, mount: w, after: 4 }; made = built;
                        wrapped = Wrap(w);
                    }
                    case u8 n { }
                }
                u8 viewLocal = Score(local); u8 viewElement = Score(Store.slots[1]); u8 viewField = Score(held.mount);
                u8 viewFieldOfElement = Score(Store.holders[1].mount); u8 viewClass = Score(Store.hero.mode);
                u8 viewDeclared = Score(saved); u8 viewInitializer = Score(made.mount); u8 viewReturned = Score(wrapped);
                u8 viewBefore = made.before; u8 viewAfter = made.after;
                switch (Store.current)
                {
                    case Walker w
                    {
                        local = w.hp; Store.slots[1] = w.hp; held.mount = w.hp;
                        Mode declared = w.hp; saved = declared;
                        Holder built = { before: 5, mount: w.hp, after: 6 }; made = built;
                        Store.flag = w.on;
                    }
                    case u8 n { }
                }
                u8 fieldLocal = Score(local); u8 fieldElement = Score(Store.slots[1]); u8 fieldField = Score(held.mount);
                u8 fieldDeclared = Score(saved); u8 fieldInitializer = Score(made.mount);
                u8 lit = 9;
                switch (Store.flag) { case Walker w { } case bool b { bool keep = b; lit = keep ? 1 : 2; } }
                switch (Store.current)
                {
                    case Walker w { local = w.hp + 1; Mode declared = w.hp + 1; saved = declared; Store.current = w.hp; }
                    case u8 n { }
                }
                u8 sumLocal = Score(local); u8 sumDeclared = Score(saved); u8 viewed = Score(Store.current);
                Store.current = 9;
                switch (Store.current)
                {
                    case Walker w { }
                    case u8 n
                    {
                        local = n; Store.slots[1] = n; held.mount = n;
                        Mode declared = n; saved = declared;
                        Holder built = { before: 7, mount: n, after: 8 }; made = built;
                    }
                }
                u8 scalarLocal = Score(local); u8 scalarElement = Score(Store.slots[1]); u8 scalarField = Score(held.mount);
                u8 scalarDeclared = Score(saved); u8 scalarInitializer = Score(made.mount);
                Outer outer;
                outer.z = 2; outer.inner.a = 5; outer.inner.b = true;
                Store.pair = outer;
                Pair nested;
                nested = Inner { a: 1, b: false };
                Pair kept;
                kept = Inner { a: 1, b: false };
                switch (Store.pair) { case Outer o { nested = o.inner; Pair declared = o.inner; kept = declared; } case Inner i { } }
                u8 nestedLocal = nested switch { Outer o => 0, Inner i => i.b ? i.a + 100 : i.a };
                u8 nestedDeclared = kept switch { Outer o => 0, Inner i => i.b ? i.a + 100 : i.a };
                Mode whole = Walker { hp: 1, on: true };
                Mode partial = Walker { hp: 4 };
                u8 initializerWhole = Score(whole); u8 initializerPartial = Score(partial);
                u8 before = held.before; u8 after = held.after;
                u8 done = 1;
                while (true) { }
            }
            """,
            "viewLocal=106 viewElement=106 viewField=106 viewFieldOfElement=106 viewClass=106 viewDeclared=106 viewInitializer=106 viewReturned=106 viewBefore=3 viewAfter=4 "
            + "fieldLocal=56 fieldElement=56 fieldField=56 fieldDeclared=56 fieldInitializer=56 lit=1 sumLocal=57 sumDeclared=57 viewed=56 "
            + "scalarLocal=59 scalarElement=59 scalarField=59 scalarDeclared=59 scalarInitializer=59 nestedLocal=105 nestedDeclared=105 "
            + "initializerWhole=101 initializerPartial=4 before=1 after=2",
            []),
        new(
            "a case designation, a nested struct of one, a scalar field and an expression over it are passed to a by-value union parameter, of the union they view and of another union with their case: to an inline helper and to one that is not, in an expression and as a statement, beside a parameter of the case type; a scalar case known at the call is a receiver, and a case value read from a field or an element is passed where no statement captures it",
            """
            struct Walker { u8 hp; bool on; }
            struct Motion { u8 x; bool left; }
            struct Pacer { Motion motion; u8 hp; }
            struct Holder { Walker walker; }
            union Mode(Walker, u8);
            union Other(u16, Walker);
            union Enemy(Pacer, u8);
            union Moved(Pacer, Motion);
            static class Store { static Mode current; static Enemy enemy; static u8 seen; static u8 seenInline; static u8 seenBoth; static u8 cells[8]; static Holder holders[2]; }
            u8 Half(this u8 v) => v / 2;
            inline u8 Halved(Mode mode) { u8 half = 0; switch (mode) { case Walker w { } case u8 n { half = n.Half(); } } return half; }
            inline u8 Score(Mode mode)
            {
                u8 score = 0;
                switch (mode)
                {
                    case Walker w { score = w.hp; if (w.on) { score += 100; } }
                    case u8 n { score = n; score += 50; }
                }
                return score;
            }
            inline u8 ScoreOther(Other other)
            {
                u8 score = 0;
                switch (other) { case u16 v { score = 1; } case Walker w { score = w.hp; if (w.on) { score += 100; } } }
                return score;
            }
            u8 Plain(Other other) => other switch { u16 v => 1, Walker w => w.hp };
            inline u8 Take(Moved moved)
            {
                u8 score = 0;
                switch (moved) { case Pacer p { score = 1; } case Motion k { score = k.x; if (k.left) { score += 100; } } }
                return score;
            }
            void Put(Other other) { switch (other) { case u16 v { Store.seen = 1; } case Walker w { Store.seen = w.hp; } } }
            inline void PutInline(Other other) { switch (other) { case u16 v { Store.seenInline = 1; } case Walker w { Store.seenInline = w.hp + 10; } } }
            void Both(Walker walker, Other other) { switch (other) { case u16 v { Store.seenBoth = 1; } case Walker w { Store.seenBoth = w.hp + walker.hp; } } }
            void Main()
            {
                Store.current = Walker { hp: 6, on: true };
                u8 same = 0; u8 other = 0; u8 plain = 0; u8 field = 0; u8 sum = 0;
                switch (Store.current)
                {
                    case Walker w
                    {
                        same = Score(w); other = ScoreOther(w); plain = Plain(w); field = Score(w.hp); sum = Score(w.hp + 1);
                        Put(w); PutInline(w); Both(w, w);
                    }
                    case u8 n { }
                }
                Store.current = 9;
                u8 scalar = 0;
                switch (Store.current) { case Walker w { } case u8 n { scalar = Score(n); } }
                Pacer made;
                made.motion.x = 7; made.motion.left = true; made.hp = 1;
                Store.enemy = made;
                u8 nested = 0;
                switch (Store.enemy) { case Pacer p { nested = Take(p.motion); } case u8 n { } }
                u8 seen = Store.seen; u8 seenInline = Store.seenInline; u8 seenBoth = Store.seenBoth;
                u8 halved = Halved(8);
                Holder holder;
                holder.walker.hp = 3; Store.holders[1].walker.hp = 4;
                Store.cells[Plain(holder.walker)] = 5; Store.cells[Plain(Store.holders[1].walker)] = 6;
                u8 cellOfField = Store.cells[3]; u8 cellOfElement = Store.cells[4];
                u8 done = 1;
                while (true) { }
            }
            """,
            "same=106 other=106 plain=6 field=56 sum=57 scalar=59 nested=107 seen=6 seenInline=16 seenBoth=12 halved=4 cellOfField=5 cellOfElement=6",
            []),
        new(
            "a by-value union parameter bound to a case value, a struct, a scalar, a call with effects or a case designation, is that value wherever the helper reads it: copied to a union local, assigned to a local, a static field and an element, set as a union field, returned, and passed on to another helper's union parameter, inline or not, in an expression and as a statement",
            """
            struct Walker { u8 hp; bool on; }
            struct Motion { u8 x; bool left; }
            struct Pacer { Motion motion; u8 hp; }
            struct Holder { Mode mode; u8 pad; }
            union Mode(Walker, u8);
            union Moved(Pacer, Motion);
            static class Store { static Mode current; static Mode slots[2]; static Holder holder; static u8 seen; static u8 seenInline; static u8 calls; }
            u8 Next() { Store.calls += 1; return Store.calls; }
            inline u8 Score(Mode m) { u8 r = 0; switch (m) { case Walker w { r = w.hp; if (w.on) { r += 100; } } case u8 n { r = n; r += 50; } } return r; }
            u8 Plain(Mode m) => m switch { Walker w => w.hp, u8 n => n };
            void Put(Mode m) { switch (m) { case Walker w { Store.seen = w.hp; } case u8 n { Store.seen = n; } } }
            inline void PutInline(Mode m) { switch (m) { case Walker w { Store.seenInline = w.hp + 10; } case u8 n { Store.seenInline = n + 10; } } }
            inline u8 TakeMotion(Moved moved) { u8 r = 0; switch (moved) { case Pacer p { r = 1; } case Motion k { r = k.x; if (k.left) { r += 100; } } } return r; }
            inline Mode Same(Mode m) => m;
            inline u8 Copied(Mode m) { Mode copy = m; return Score(copy); }
            inline u8 Assigned(Mode m) { Mode copy; copy = m; Store.current = m; Store.slots[1] = m; return Score(copy); }
            inline u8 Field(Mode m) { Holder h = Holder { mode: m, pad: 1 }; Store.holder.mode = m; return Score(h.mode); }
            inline u8 PassedOn(Mode m) { return Score(m) + Score(m); }
            inline u8 PassedPlain(Mode m) { return Plain(m) + 1; }
            inline u8 PassedDeep(Mode m) => PassedOn(m);
            inline void PassedStatement(Mode m) { Put(m); PutInline(m); }
            u8 NotInline(Mode m) => Score(m);
            inline u8 Motions(Moved moved) { Moved copy = moved; return TakeMotion(moved) + TakeMotion(copy); }
            inline u8 Returned(Mode m) { Mode r = Same(m); return Score(r); }
            void Main()
            {
                Walker local; local.hp = 4; local.on = true;
                u8 copied = Copied(local);
                u8 assigned = Assigned(local);
                u8 current = Score(Store.current);
                u8 slot = Score(Store.slots[1]);
                u8 field = Field(local);
                u8 held = Score(Store.holder.mode);
                u8 passed = PassedOn(local);
                u8 plain = PassedPlain(local);
                u8 deep = PassedDeep(7);
                PassedStatement(local);
                u8 seen = Store.seen; u8 seenInline = Store.seenInline;
                u8 notInline = NotInline(local);
                u8 scalarCopied = Copied(9);
                u8 scalarPassed = PassedOn(9);
                u8 once = PassedOn(Next());
                u8 calls = Store.calls;
                Pacer made; made.motion.x = 7; made.motion.left = true;
                u8 motions = Motions(made.motion);
                u8 returned = Returned(local);
                Store.current = local;
                u8 viewed = 0;
                switch (Store.current) { case Walker w { viewed = Copied(w) + PassedOn(w.hp); } case u8 n { } }
                u8 done = 1;
                while (true) { }
            }
            """,
            "copied=104 assigned=104 current=104 slot=104 field=104 held=104 passed=208 plain=5 deep=114 seen=4 seenInline=14 notInline=104 "
            + "scalarCopied=59 scalarPassed=118 once=102 calls=1 motions=214 returned=104 viewed=212",
            []),
        new(
            // The union is built once before the call (#3791): what the helper writes afterwards, what its statement
            // evaluates before it and each pass of a loop's condition see it as a by-value parameter is seen.
            "a case value passed for a by-value union parameter is the union built before the call: a helper that writes what the argument names reads the value passed, inline or called, an earlier operand's write is seen, a loop's condition builds it on each pass, and an expression-bodied helper, a receiver call, a named argument and a helper called in a case block take it, and a struct a call returns is held once",
            """
            struct Walker { u8 hp; bool on; }
            union Mode(Walker, u8);
            static class Store { static u8 x; static u8 y; static u8 z; static Walker walker; static Walker other; static Mode current; static Mode kept; static u8 made; }
            Walker Make() { Store.made += 1; Walker w; w.hp = 3; w.on = true; return w; }
            inline u8 Lit(Mode m) => m switch { Walker w => w.on ? w.hp + 100 : w.hp, u8 n => n };
            inline u8 Score(Mode m) { u8 r = 0; switch (m) { case Walker w { r = w.hp; } case u8 n { r = n; } } return r; }
            inline u8 Twice(Mode m) { u8 a = Score(m); Store.x += 1; Store.walker.hp += 1; return a + Score(m); }
            inline u8 Kept(Mode m) { Store.y += 1; Store.other.hp += 1; Mode copy = m; return Score(copy); }
            inline u8 Switched(Mode m) { u8 r = 0; switch (m) { case Walker w { Store.other.hp += 1; r = w.hp; } case u8 n { Store.z += 1; r = n; } } return r; }
            u8 NotInline(Mode m) { Store.x += 1; Store.walker.hp += 1; return Score(m); }
            u8 Plain(Mode m) => m switch { Walker w => w.hp, u8 n => n };
            u8 Bodied(Walker w) => Plain(w);
            u8 Bump() { Store.walker.hp += 1; return 1; }
            u8 Sum(this Walker self, Mode m) => self.hp + Plain(m);
            u8 Pair(u8 k, Mode m) => k + Plain(m);
            void Keep(Mode m) { Store.current = m; }
            inline void KeepInline(Mode m) { Store.kept = m; Keep(m); }
            void Main()
            {
                Store.x = 10; Store.y = 20; Store.z = 30; Store.walker.hp = 40; Store.other.hp = 50;
                u8 twiceScalar = Twice(Store.x);
                u8 twiceStruct = Twice(Store.walker);
                u8 keptScalar = Kept(Store.y);
                u8 keptStruct = Kept(Store.other);
                u8 switchedScalar = Switched(Store.z);
                u8 switchedStruct = Switched(Store.other);
                u8 notInlineScalar = NotInline(Store.x);
                u8 notInlineStruct = NotInline(Store.walker);
                u8 ordered = Bump() + Plain(Store.walker);
                u8 bodied = Bodied(Store.walker);
                u8 passes = 0;
                while (Plain(Store.walker) < 48) { Store.walker.hp += 1; passes += 1; }
                Walker local; local.hp = 2;
                u8 received = local.Sum(5);
                u8 named = Pair(m: local, k: 1);
                u8 fromCall = Lit(Make()); u8 made = Store.made;
                Store.current = local;
                switch (Store.current) { case Walker w { Keep(w); } case u8 n { Keep(n); } }
                u8 keptWalker = Plain(Store.current);
                Store.current = 9;
                switch (Store.current) { case Walker w { Keep(w); } case u8 n { Keep(n); } }
                u8 keptScalarCase = Plain(Store.current);
                KeepInline(local); KeepInline(5);
                u8 keptInline = Plain(Store.kept); u8 keptCalled = Plain(Store.current);
                u8 done = 1;
                while (true) { }
            }
            """,
            "twiceScalar=20 twiceStruct=82 keptScalar=20 keptStruct=51 switchedScalar=30 switchedStruct=52 notInlineScalar=12 notInlineStruct=43 "
            + "ordered=46 bodied=45 passes=3 received=7 named=3 fromCall=103 made=1 keptWalker=2 keptScalarCase=9 keptInline=5 keptCalled=5",
            []),
        new(
            // A write the statement evaluates before a value it stores first is stored whole, as the assignment's value,
            // inside an operator or a call's arguments too; a default a call leaves out that a statement-bodied helper
            // computes is computed once, before the statement; and a union a loop builds after its body is built in
            // place on each pass (#4015).
            "a write evaluated before a stored value is held whole, in an operand or an argument, a default computed by statements runs once, and a union a do-while condition, a for increment or a range end builds is built on each pass",
            """
            static class W { static u8 b; static u8 g; static u8 calls; static u8 gs[4]; }
            struct Walker { u8 hp; } union Mode(Walker, u8);
            struct Plain { u8 x; } union Kinds(Plain, u8);
            inline u8 Stmt(u8 v) { u8 k = v + 1; return k; }
            inline u8 Add(u8 x, u8 y) => x + y;
            inline u8 Set(u8 v) => W.g = v;
            inline u8 Bumped() { u8 k = W.b + 1; W.b = k; return k; }
            u8 Doubled(u8 value = Bumped()) => value + value;
            u8 Read(Mode mode) => mode switch { Walker w => w.hp, u8 n => n };
            u8 Kind(Kinds kind) => kind switch { Plain p => p.x, u8 n => n };
            Mode Make(u8 a) { W.calls = W.calls + 1; return a; }
            Mode Same(u8 a) => a;
            void Main()
            {
                W.b = 6;
                u8 first = (W.b = 2) + Stmt(W.b);
                u8 scaled = Add((W.b = 3) * 2, Stmt(W.b));
                u8 nested = Add(Add(W.g = 2, 1), Stmt(W.g));
                u8 element = (W.gs[W.g] = 7) + Stmt(W.gs[2]);
                u8 helper = Set(5) + Stmt(W.g);
                u8 defaulted = Doubled() + 1;
                u8 bumped = W.b;
                u8 made = 1;
                do { made = made + 1; } while (Read(Make(made)) < 3);
                u8 same = 1;
                do { same = same + 1; } while (Read(Same(same)) < 4);
                u8 selected = 1;
                do { selected = selected + 1; } while ((Make(selected) switch { Walker w => w.hp, u8 n => n }) < 5);
                Plain plain = { x: 1 };
                u8 converted = 0;
                do { converted = converted + 1; plain.x = plain.x + 1; } while (Kind(plain) < 6);
                u8 loopCalls = W.calls;
                u8 stepped = 0;
                for (u8 k = 0; k < 9; k += Read(Same(2))) { stepped += 1; }
                u8 ranged = 0;
                for (u8 k in 0..Read(Make(3))) { ranged += 1; }
                u8 rangeCalls = W.calls - loopCalls;
                u8 done = 1;
                while (true) { }
            }
            """,
            "first=5 scaled=10 nested=6 element=15 helper=11 defaulted=9 bumped=4 made=3 same=4 selected=5 converted=5 loopCalls=6 stepped=5 ranged=3 rangeCalls=4",
            []),
    ];

    /// <summary>
    /// A program written with type aliases, the same program with the types they name, and that one
    /// with one more store: an alias costs no byte and no cycle, and the extra store costs some.
    /// </summary>
    public static (string Aliased, string Plain, string Longer) AliasPrograms { get; } = (
        """
        type ActorIndex = u8;
        struct Vec2 { u8 x; u8 y; }
        type Position = Vec2;
        void Main() { ActorIndex actor = 7; Position position; position.x = actor; u8 done = 1; while (true) { } }
        """,
        """
        struct Vec2 { u8 x; u8 y; }
        void Main() { u8 actor = 7; Vec2 position; position.x = actor; u8 done = 1; while (true) { } }
        """,
        """
        struct Vec2 { u8 x; u8 y; }
        void Main() { u8 actor = 7; Vec2 position; position.x = actor; position.y = actor; u8 done = 1; while (true) { } }
        """);

    /// <summary>Checks the runs of <see cref="AliasPrograms"/> against each other.</summary>
    public static void AssertAliasesCostNothing<TMachine>(CodegenRun<TMachine> aliased, CodegenRun<TMachine> plain, CodegenRun<TMachine> longer)
    {
        aliased.AssertValues("actor=7 position.x=7 position.y=0");
        longer.AssertValues("actor=7 position.x=7 position.y=7");
        var plainBytes = plain.ProgramBytes ?? throw new InvalidOperationException($"{plain.Target}: the build does not tell the program's size.");
        aliased.AssertProgramBytesWithin(plainBytes, "the program with type aliases");
        Xunit.Assert.True(aliased.ProgramBytes == plainBytes, $"{aliased.Target}: type aliases change the program from {plainBytes} to {aliased.ProgramBytes} bytes.");
        Xunit.Assert.True(aliased.Cycles == plain.Cycles, $"{aliased.Target}: type aliases change the run from {plain.Cycles} to {aliased.Cycles} cycles.");
        Xunit.Assert.True(longer.ProgramBytes > plainBytes, $"{longer.Target}: one more store leaves the program at {longer.ProgramBytes} bytes, not more than {plainBytes}: the size no longer measures the code.");
        Xunit.Assert.True(longer.Cycles > plain.Cycles, $"{longer.Target}: one more store leaves the run at {longer.Cycles} cycles, not more than {plain.Cycles}: the cycles no longer measure the run.");
    }

    /// <summary>
    /// The same program with whole struct copies and with the field stores they stand for written by hand,
    /// including those in a class method that reaches its array and index field through the implicit receiver (#1318).
    /// </summary>
    public static (string Copied, string ByHand, string Values, string What) StructCopyPrograms { get; } = (
        """
        struct Point { u8 x; u16 y; }
        struct Holder { Point points[3]; Point pt; u8 count; void Put(u8 i, Point p) { points[i] = p; points[count] = p; } }
        void Main()
        {
            Holder holder;
            Point p = { x: 7, y: 300 };
            u8 i = 1;
            holder.points[0] = p;
            holder.points[i] = p;
            holder.Put(2, p);
            holder.pt = holder.points[i];
            Point q;
            q = holder.pt;
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        struct Point { u8 x; u16 y; }
        struct Holder
        {
            Point points[3];
            Point pt;
            u8 count;
            void Put(u8 i, Point p) { points[i].x = p.x; points[i].y = p.y; points[count].x = p.x; points[count].y = p.y; }
        }
        void Main()
        {
            Holder holder;
            Point p = { x: 7, y: 300 };
            u8 i = 1;
            holder.points[0].x = p.x;
            holder.points[0].y = p.y;
            holder.points[i].x = p.x;
            holder.points[i].y = p.y;
            holder.Put(2, p);
            holder.pt.x = holder.points[i].x;
            holder.pt.y = holder.points[i].y;
            Point q;
            q.x = holder.pt.x;
            q.y = holder.pt.y;
            u8 done = 1;
            while (true) { }
        }
        """,
        "holder.points[0].x=7 holder.points[0].y=300 holder.points[1].x=7 holder.points[1].y=300 "
        + "holder.points[2].x=7 holder.points[2].y=300 holder.pt.x=7 holder.pt.y=300 q.x=7 q.y=300",
        "whole struct copies");

    /// <summary>
    /// The same program with <c>target = T { ... };</c> into a variable, a field, elements at a constant and a
    /// runtime index and a ref parameter, and with the stores written by hand: the fields left out are
    /// zeroed, the others stored once, the values that read the target held first (#1369).
    /// </summary>
    public static (string Initialized, string ByHand, string Values, string What) InitializerAssignmentPrograms { get; } = (
        """
        enum Kind { Plain, Fancy }
        const u8 Limit = 4;
        static class Anim { const u8 First = 1; }
        struct Point { u8 x; u16 y; }
        struct Rec { u8 a; Kind k; u8 c; u8 d; u8 e; u8 z; }
        struct Holder { Point points[3]; Point pt; Point alt; u8 sx; void Reset(u8 i) { points[i] = Point { x: i }; } void Sibling() { pt = Point { x: sx, y: 3 }; } }
        static class Places { static void Clear(ref Point p, u8 x) { p = Point { x: x, y: 5 }; } static void Fill(ref Rec r, u8 a, u8 d) { r = Rec { a: a, k: Kind.Fancy, c: Limit, d: d, e: Anim.First }; } }
        void Main()
        {
            Holder holder;
            Point p = { x: 9, y: 900 };
            Point q = { x: 8, y: 800 };
            Point arr[3];
            u8 i = 1;
            p = Point { x: 7 };
            arr[i] = Point { y: 9 };
            holder.pt = Point { x: 3, y: 300 };
            holder.points[0] = Point { y: 4 };
            holder.points[i] = Point { x: i, y: q.y };
            holder.Reset(2);
            q = Point { x: q.x + 1, y: q.x };
            Places.Clear(ref holder.alt, 6);
            Rec rec;
            Places.Fill(ref rec, 5, 6);
            holder.sx = 2;
            holder.Sibling();
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        enum Kind { Plain, Fancy }
        const u8 Limit = 4;
        static class Anim { const u8 First = 1; }
        struct Point { u8 x; u16 y; }
        struct Rec { u8 a; Kind k; u8 c; u8 d; u8 e; u8 z; }
        struct Holder { Point points[3]; Point pt; Point alt; u8 sx; void Reset(u8 i) { points[i].x = i; points[i].y = 0; } void Sibling() { pt.x = sx; pt.y = 3; } }
        static class Places { static void Clear(ref Point p, u8 x) { p.x = x; p.y = 5; } static void Fill(ref Rec r, u8 a, u8 d) { r.a = a; r.k = Kind.Fancy; r.c = Limit; r.d = d; r.e = Anim.First; r.z = 0; } }
        void Main()
        {
            Holder holder;
            Point p = { x: 9, y: 900 };
            Point q = { x: 8, y: 800 };
            Point arr[3];
            u8 i = 1;
            p.x = 7; p.y = 0;
            arr[i].x = 0; arr[i].y = 9;
            holder.pt.x = 3; holder.pt.y = 300;
            holder.points[0].x = 0; holder.points[0].y = 4;
            holder.points[i].x = i; holder.points[i].y = q.y;
            holder.Reset(2);
            u8 qx = q.x + 1;
            u16 qy = q.x;
            q.x = qx; q.y = qy;
            Places.Clear(ref holder.alt, 6);
            Rec rec;
            Places.Fill(ref rec, 5, 6);
            holder.sx = 2;
            holder.Sibling();
            u8 done = 1;
            while (true) { }
        }
        """,
        "p.x=7 p.y=0 holder.pt.x=2 holder.pt.y=3 holder.alt.x=6 holder.alt.y=5 holder.points[0].x=0 holder.points[0].y=4 holder.points[1].x=1 holder.points[1].y=800 "
        + "holder.points[2].x=2 holder.points[2].y=0 rec.a=5 rec.c=4 rec.d=6 rec.e=1 rec.z=0 q.x=9 q.y=8 arr[1].x=0 arr[1].y=9",
        "initializer assignments");

    /// <summary>
    /// A struct declared with an initializer and the declaration followed by the listed stores (#2214): the
    /// omitted fields, nested ones included, start at zero, and a value that reads the new struct reads zero or a
    /// field listed before it.
    /// </summary>
    public static (string Initialized, string ByHand, string Values, string What) DeclarationInitializerPrograms { get; } = (
        """
        struct Point { u8 x; u16 y; }
        struct Box { u8 n; Point at; }
        void Main()
        {
            Point p = { x: 3, y: 500 };
            Point q = { y: p.x, x: 5 };
            Box b = { n: 7 };
            for (Point r = { x: 1 }; r.x < 4; r.x++) { b.n += r.x; }
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        struct Point { u8 x; u16 y; }
        struct Box { u8 n; Point at; }
        void Main()
        {
            Point p; p.x = 3; p.y = 500;
            Point q; q.x = 5; q.y = p.x;
            Box b; b.n = 7;
            { Point r; r.x = 1; for (; r.x < 4; r.x++) { b.n += r.x; } }
            u8 done = 1;
            while (true) { }
        }
        """,
        "p.x=3 p.y=500 q.x=5 q.y=3 b.n=13 b.at.x=0 b.at.y=0",
        "struct declarations with an initializer");

    /// <summary>
    /// Methods that read a field before a call, and the same with what must be held first stored by hand (#181): nothing
    /// but the call's value when no storage it writes can be the receiver's, when it writes another field of it, itself or
    /// through a method, when it only reads, or when the field is of the method's own local; and the field too, once, when
    /// it can.
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) ReceiverReadPrograms { get; } = (
        ReceiverReadProgram(call => $"u16 r = {call.Read} + {call.Call}; return r;"),
        ReceiverReadProgram(call => (call.Held ? $"u16 held = {call.Read}; " : "") + $"u16 call = {call.Call}; u16 r = {(call.Held ? "held" : call.Read)} + call; return r;"),
        "apart=535 ticks=1 held=535 still=535 local=535 sibling=535 slot=9 byMethod=535 slotByMethod=8 readBeside=275 element=535 elementSlot=7 "
        + "nested=535 far=999 besideUnion=535 reshaped=999 anotherUnion=535 shared=535 written=999 sharedElement=535",
        "fields read before a call");

    public static (string Direct, string ByHand, string Values, string What) StableInlinePrograms { get; } = (
        StableInlineProgram("u16 i", "i", "Store.pair.stable"),
        StableInlineProgram("", "Store.pair.stable", ""),
        "r=270 changed=999", "an inline parameter untouched by the call");

    private static string StableInlineProgram(string parameter, string read, string argument) => $$"""
        struct Pair { u16 w; u16 stable; }
        static class Store {
            static Pair pair;
            static u16 W() { pair.w = 999; return 70; }
        }
        inline u16 Add({{parameter}}) { u16 o = Store.W(); o += {{read}}; return o; }
        void Main() {
            Store.pair.stable = 200;
            u16 r = Add({{argument}});
            u16 changed = Store.pair.w;
            u8 done = 1;
            while (true) { }
        }
        """;

    private static string ReceiverReadProgram(Func<(string Read, string Call, bool Held), string> body) => $$"""
        struct Dot { u8 r; u16 w; }
        struct Box { u8 s; }
        union Shape(Dot, Box);
        struct Cell
        {
            u16 value; u8 slot; Dot near; Dot far;
            u16 Own() { value = 267; return 268; }
            void Mark(u8 to) { slot = to; }
            u8 Slot() { return slot; }
            u16 Apart() { {{body(("value", "Store.Tick()", false))}} }
            u16 Held() { {{body(("value", "Store.TickBeside()", false))}} }
            u16 BesideAnotherUnion() { {{body(("value", "Store.Reshape()", false))}} }
            u16 Pure() { {{body(("value", "Store.Peek()", false))}} }
            u16 Local() { Cell mine; mine.value = 267; {{body(("mine.value", "Own()", false))}} }
            u16 Sibling() { {{body(("value", "Store.Mark()", false))}} }
            u16 ByMethod() { {{body(("value", "Store.MarkByMethod()", false))}} }
            u16 ReadBeside() { {{body(("(value = 267)", "Store.SlotByMethod()", false))}} }
            u16 Element() { {{body(("value", "Store.MarkElement()", false))}} }
            u16 Nested() { {{body(("near.w", "Store.WriteFar()", false))}} }
            u16 Shared() { {{body(("value", "Store.Replace()", true))}} }
            u16 SharedElement() { {{body(("value", "Store.ReplaceElement()", true))}} }
        }
        struct Morph
        {
            u16 value; Shape shape;
            u16 BesideUnion() { {{body(("value", "Store.Reshape()", false))}} }
        }
        struct Clock { u16 ticks; }
        struct Frame { Cell inner; Clock beside; }
        static class Store
        {
            static Frame frame; static Cell cell; static Cell cells[2]; static Morph morph; static Clock clock; static u16 kept; static u8 at;
            static u16 Tick() { clock.ticks += 1; return 268; }
            static u16 TickBeside() { frame.beside.ticks = 6; return 268; }
            static u16 Peek() { u16 seen = kept; if (cell.value == 0) { seen = 0; } return seen; }
            static u16 Mark() { cell.slot = 9; return 268; }
            static u16 MarkByMethod() { cell.Mark(8); return 268; }
            static u16 SlotByMethod() { u16 seen = cell.Slot(); return seen; }
            static u16 MarkElement() { cells[at].slot = 7; return 268; }
            static u16 WriteFar() { cell.far.w = 999; return 268; }
            static u16 Reshape() { morph.shape = Dot { r: 1, w: 999 }; return 268; }
            static u16 Replace() { cell.value = 999; return 268; }
            static u16 ReplaceElement() { cells[at].value = 999; return 268; }
        }
        void Main()
        {
            Store.cell.value = 267;
            Store.clock.ticks = 0;
            Store.kept = 268;
            Store.at = 1;
            Store.cells[1].value = 267;
            Store.cell.near.w = 267;
            Store.morph.value = 267;
            Store.frame.inner.value = 267;
            u16 apart = Store.cell.Apart();
            u16 ticks = Store.clock.ticks;
            u16 held = Store.frame.inner.Held();
            u16 still = Store.cell.Pure();
            u16 local = Store.cell.Local();
            u16 sibling = Store.cell.Sibling();
            u8 slot = Store.cell.slot;
            u16 byMethod = Store.cell.ByMethod();
            u8 slotByMethod = Store.cell.slot;
            u16 readBeside = Store.cell.ReadBeside();
            u16 element = Store.cells[Store.at].Element();
            u8 elementSlot = Store.cells[1].slot;
            u16 nested = Store.cell.Nested();
            u16 far = Store.cell.far.w;
            u16 besideUnion = Store.morph.BesideUnion();
            u16 reshaped = Store.morph.shape switch { Dot d => d.w, Box b => 0 };
            u16 anotherUnion = Store.cell.BesideAnotherUnion();
            u16 shared = Store.cell.Shared();
            u16 written = Store.cell.value;
            u16 sharedElement = Store.cells[Store.at].SharedElement();
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Checks that a program and the same program written by hand both leave <paramref name="values"/> and take the
    /// same bytes and cycles: what <paramref name="what"/> names costs nothing over writing it out.
    /// </summary>
    public static void AssertCostsWhatWrittenByHand<TMachine>(CodegenRun<TMachine> direct, CodegenRun<TMachine> byHand, string values, string what)
    {
        direct.AssertValues(values);
        byHand.AssertValues(values);
        var byHandBytes = byHand.ProgramBytes ?? throw new InvalidOperationException($"{byHand.Target}: the build does not tell the program's size.");
        Xunit.Assert.True(direct.ProgramBytes == byHandBytes, $"{direct.Target}: {what} take {direct.ProgramBytes} bytes, not the {byHandBytes} of the same program written by hand.");
        Xunit.Assert.True(direct.Cycles == byHand.Cycles, $"{direct.Target}: {what} run in {direct.Cycles} cycles, not the {byHand.Cycles} of the same program written by hand.");
    }

    /// <summary>
    /// A ref local and the element chain it names written out by hand (#1368). A constant index, a named
    /// constant, a constant expression or one a helper is given as an argument is the constant itself. A
    /// runtime index nothing after the alias writes is read in place, as in the chain; one that is written
    /// after it is taken once, so the hand form copies it to a byte first, and the alias is that byte.
    /// </summary>
    public static (string Alias, string ByHand, string Values, string What) RefLocalPrograms(string index)
    {
        var (declare, written) = index switch
        {
            "runtime" or "nested field" or "runtime, written after" => ("u8 i = 2;", "i"),
            "named constant" => ("", "Slot.Last"),
            "constant expression" => ("", "Slot.Last * 2 - 2"),
            _ => ("", "2"),
        };
        // The named constant is a constant of a class: a constant index is never written, so the alias reads it in place.
        var namesSlot = index is "named constant" or "constant expression";
        var program = (string helperBody, string body) => $$"""
            struct Motion { u8 dx; u8 dy; }
            struct Bolt
            {
                u8 x;
                u8 y;
                Motion motion;
                void Move(u8 d) { x += d; }
            }
            struct Pool { Bolt bolts[3]; }
            {{(namesSlot ? "static class Slot { const u8 Last = 2; }" : "")}}
            inline void Twice(ref Pool p, u8 k) { {{helperBody}} }
            void Main()
            {
                Bolt bolts[3];
                Pool pool;
                bolts[2].x = 4;
                {{declare}}
                {{body}}
                u8 done = 1;
                while (true) { }
            }
            """;
        if (index == "in a helper")
        {
            const string call = "Twice(ref pool, 2); Twice(ref pool, 2);";
            return (
                program("ref Bolt t = ref p.bolts[k]; t.y = t.y + 3;", call),
                program("p.bolts[k].y = p.bolts[k].y + 3;", call),
                "pool.bolts[2].y=6",
                "ref locals in a helper at a constant index");
        }

        if (index == "value helper at a parameter index")
        {
            var parameterProgram = (string helperBody) => $$"""
                struct Bolt { u8 x; u8 y; }
                struct Pool { Bolt bolts[3]; }
                inline u8 PeekAt(ref Pool p, u8 k) { {{helperBody}} }
                void Main()
                {
                    Pool pool;
                    pool.bolts[2].x = 4;
                    pool.bolts[2].y = 5;
                    u8 n = 2;
                    u8 a = PeekAt(ref pool, 2);
                    u8 b = PeekAt(ref pool, 2) + PeekAt(ref pool, n);
                    pool.bolts[0].x = a + b;
                    u8 done = 1;
                    while (true) { }
                }
                """;
            return (
                parameterProgram("ref Bolt t = ref p.bolts[k]; return t.y + t.x;"),
                parameterProgram("return p.bolts[k].y + p.bolts[k].x;"),
                "pool.bolts[0].x=27",
                "a value helper with a ref local at a parameter index");
        }

        if (index == "value helper")
        {
            var valueProgram = (string helperBody) => $$"""
                struct Bolt { u8 x; u8 y; }
                inline u8 Peek(ref Bolt b, u8 d) { {{helperBody}} }
                void Main()
                {
                    Bolt one;
                    one.y = 5;
                    u8 k = 2;
                    u8 p = Peek(ref one, k);
                    one.x = Peek(ref one, k) + p;
                    u8 done = 1;
                    while (true) { }
                }
                """;
            return (
                valueProgram("ref u8 v = ref b.y; return v + d;"),
                valueProgram("return b.y + d;"),
                "one.x=14 one.y=5",
                "a value helper with a ref local");
        }

        if (index == "nested field")
        {
            return (
                program("", "ref Motion m = ref bolts[i].motion; m.dx = m.dy + 3; m.dy += 4;"),
                program("", "bolts[i].motion.dx = bolts[i].motion.dy + 3; bolts[i].motion.dy += 4;"),
                "bolts[2].motion.dx=3 bolts[2].motion.dy=4",
                "ref locals on a nested field at a runtime index");
        }

        var writtenAfter = index == "runtime, written after";
        var take = writtenAfter ? "u8 slot = i;" : "";
        var hand = writtenAfter ? "slot" : written;
        var after = writtenAfter ? " i = 0;" : "";
        return (
            program("", $"ref Bolt mine = ref bolts[{written}]; mine.y = mine.x + 3; mine.Move(5); mine.x += mine.y;{after}"),
            program("", $"{take} bolts[{hand}].y = bolts[{hand}].x + 3; bolts[{hand}].Move(5); bolts[{hand}].x += bolts[{hand}].y;{after}"),
            "bolts[2].x=16 bolts[2].y=7",
            $"ref locals at a {(index == "runtime" ? "runtime index" : writtenAfter ? "runtime index written after the alias" : index == "constant" ? "constant index" : index == "constant expression" ? "constant expression index" : "named constant index")}");
    }

    /// <summary>
    /// The same union program with a class nested in a case and with its fields written in the case by
    /// hand (#1449): the case is filled from a local, its piece stepped, read, passed by ref and copied
    /// out through a pattern's designation, over a slot chosen at run time, and the designation is
    /// copied whole to its class and to the union.
    /// </summary>
    public static (string Nested, string ByHand, string Values, string What) UnionNestedAggregatePrograms { get; } = (
        """
        struct Motion
        {
            i16 x;
            u8 steps;
            bool left;
            inline void Step(i8 speed)
            {
                if (left) { x -= speed; } else { x += speed; }
                steps++;
                if (steps == 3) { steps = 0; left = !left; }
            }
            inline pure bool Turning() => steps == 2;
        }
        struct Walker { Motion motion; bool on; inline pure bool Turned() => motion.Turning(); }
        struct Sitter { u8 wait; }
        union Mover(Sitter, Walker);
        inline void Nudge(ref Motion motion, i16 by) { motion.x += by; }
        inline pure i16 Far(Motion motion) => motion.x + 100;
        void Main()
        {
            Mover movers[2];
            u8 slot = 1;
            Walker walker;
            walker.motion.x = 10;
            walker.on = true;
            movers[slot] = walker;
            bool turning = false;
            bool turned = false;
            for (u8 step = 0; step < 5; step++)
            {
                switch (movers[slot])
                {
                    case Sitter sitter { sitter.wait++; }
                    case Walker w { w.motion.Step(2); turning = w.motion.Turning(); turned = w.Turned(); }
                }
            }
            i16 x = 0;
            i16 copied = 0;
            i16 snap = 0;
            i16 far = 0;
            switch (movers[slot])
            {
                case Sitter sitter { }
                case Walker w
                {
                    Nudge(ref w.motion, 5);
                    far = Far(w.motion);
                    Motion motion = w.motion;
                    copied = motion.x;
                    Walker whole = w;
                    x = whole.motion.x;
                    Mover snapshot = w;
                    snap = snapshot switch { Sitter s => 0, Walker sw => sw.motion.x };
                }
            }
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        struct Motion { i16 x; u8 steps; bool left; }
        struct Walker
        {
            i16 x;
            u8 steps;
            bool left;
            bool on;
            inline void Step(i8 speed)
            {
                if (left) { x -= speed; } else { x += speed; }
                steps++;
                if (steps == 3) { steps = 0; left = !left; }
            }
            inline pure bool Turning() => steps == 2;
            inline pure bool Turned() => steps == 2;
        }
        struct Sitter { u8 wait; }
        union Mover(Sitter, Walker);
        inline void Nudge(ref Walker walker, i16 by) { walker.x += by; }
        inline pure i16 Far(Walker walker) => walker.x + 100;
        void Main()
        {
            Mover movers[2];
            u8 slot = 1;
            Walker walker;
            walker.x = 10;
            walker.on = true;
            movers[slot] = walker;
            bool turning = false;
            bool turned = false;
            for (u8 step = 0; step < 5; step++)
            {
                switch (movers[slot])
                {
                    case Sitter sitter { sitter.wait++; }
                    case Walker w { w.Step(2); turning = w.Turning(); turned = w.Turned(); }
                }
            }
            i16 x = 0;
            i16 copied = 0;
            i16 snap = 0;
            i16 far = 0;
            switch (movers[slot])
            {
                case Sitter sitter { }
                case Walker w
                {
                    Nudge(ref w, 5);
                    far = Far(w);
                    Motion motion = { x: w.x, steps: w.steps, left: w.left };
                    copied = motion.x;
                    Walker whole = w;
                    x = whole.x;
                    Mover snapshot = w;
                    snap = snapshot switch { Sitter s => 0, Walker sw => sw.x };
                }
            }
            u8 done = 1;
            while (true) { }
        }
        """,
        // Five steps of 2 px from 10, turning after the third: 12, 14, 16, then back to 14 and 12 with
        // two steps counted since the turn, so both turning queries hold; the ref helper adds 5.
        "turning=1 turned=1 x=17 far=117 copied=17 snap=17",
        "a class nested in a union case");

    /// <summary>
    /// The same program with the value of a helper computed by statements used where it stands, as a field, a
    /// runtime-indexed element, an operand, a compound assignment, an argument, a condition under <c>!</c>, on the left
    /// of <c>&amp;&amp;</c> and in a comparison, a <c>switch</c> subject, after an operand it changes, a <c>for</c>
    /// initializer, the returned expression of a helper, a <c>while</c> condition and a <c>for</c> condition whose body
    /// <c>continue</c>s, and with that value stored in a local first by hand (#1366), at the top of each pass for a loop
    /// condition and in a block that holds the loop for its initializer (#2989); the helpers need not be <c>inline</c>, a
    /// class method included (#1872).
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) InlineResultPrograms { get; } = (
        InlineResultProgram(
            "u8 Roll(this Counter counter) => counter.Next() + 1;",
            """
            actor.x = counter.Next();
            actors[i].y = counter.Next() + 1;
            actor.y += counter.Next();
            actors[0].x = Twice(counter.Next());
            if (counter.Odd()) { hits += 1; }
            if (!counter.Odd()) { hits += 2; }
            if (counter.Odd() && hits == 3) { hits += 4; }
            if (counter.Next() == 8) { hits += 8; }
            switch (counter.Next()) { case 9 { hits += 16; } }
            u8 sum = counter.calls + counter.Next();
            u8 loops = 0;
            for (u8 k = counter.Next(); k < 15; k += 1) { loops += 1; }
            u8 passes = 0;
            while (counter.Next() < 17) { passes += 1; }
            u8 steps = 0;
            u8 skipped = 0;
            for (u8 j = 0; counter.Next() < 22; steps += 1) { j += 1; if (j == 2) { skipped += 1; continue; } passes += 1; }
            Walk walk = { left: 3 };
            while (walk.Step()) { passes += 1; }
            """),
        InlineResultProgram(
            "u8 Roll(this Counter counter) { u8 next = counter.Next(); return next + 1; }",
            """
            u8 field = counter.Next();
            actor.x = field;
            u8 element = counter.Next();
            actors[i].y = element + 1;
            u8 compound = counter.Next();
            actor.y += compound;
            u8 argument = counter.Next();
            actors[0].x = Twice(argument);
            bool odd = counter.Odd();
            if (odd) { hits += 1; }
            bool negated = counter.Odd();
            if (!negated) { hits += 2; }
            bool left = counter.Odd();
            if (left && hits == 3) { hits += 4; }
            u8 compared = counter.Next();
            if (compared == 8) { hits += 8; }
            u8 subject = counter.Next();
            switch (subject) { case 9 { hits += 16; } }
            u8 before = counter.calls;
            u8 next = counter.Next();
            u8 sum = before + next;
            u8 loops = 0;
            { u8 k = counter.Next(); for (; k < 15; k += 1) { loops += 1; } }
            u8 passes = 0;
            while (true) { u8 more = counter.Next(); if (!(more < 17)) { break; } passes += 1; }
            u8 steps = 0;
            u8 skipped = 0;
            for (u8 j = 0; true; steps += 1) { u8 again = counter.Next(); if (!(again < 22)) { break; } j += 1; if (j == 2) { skipped += 1; continue; } passes += 1; }
            Walk walk = { left: 3 };
            while (true) { bool stepped = walk.Step(); if (!stepped) { break; } passes += 1; }
            """),
        "counter.calls=23 actor.x=1 actors[1].y=3 actor.y=3 actors[0].x=8 hits=31 sum=19 loops=4 passes=11 steps=4 skipped=1 walk.left=0 rolled=24",
        "helper values used where they stand");

    /// <summary>
    /// The same program with struct values computed by helpers with statements, and with each helper's
    /// statements written by hand where it is called (#2989): a declaration and an assignment are built in the local
    /// itself, a helper's initializer and a field it leaves unwritten included, from a static method, an <c>inline</c>
    /// helper that calls another, a class's static and instance methods and a class with a struct field; an assignment
    /// whose argument reads its local, an element, a field and an argument take the value from a local of its own, and a
    /// <c>for</c> initializer runs in a block that holds the loop, as the hand form does.
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) AggregateResultPrograms { get; } = (
        AggregateResultProgram(
            """
            static class Boxes
            {
                static Box Make(i16 x, i16 height) { Box box; box.rows = 0; if (height > 0) { box.rows = (height + 7) >> 3; } box.left = x & -8; return box; }
                static Box Sized(i16 height) { Box box; if (height > 0) { box.rows = height; } return box; }
                static Box Started(i16 x) { Box box = { rows: 2 }; box.left += x; return box; }
                static i16 Rows(Box box) => box.rows;
            }
            struct Walker
            {
                Point at;
                u8 left;
                static Walker Start(u8 x, u8 n) { Walker walker; walker.at.x = x; walker.at.y = x + 1; if (n > 2) { walker.left = n - 2; } return walker; }
                Walker Next() { Walker next; next.at = at; next.left = left - 1; return next; }
            }
            inline Box Twin(i16 x) { Box b = Boxes.Make(x, 20); b.rows += 1; return b; }
            """,
            """
            Box made = Boxes.Make(13, 20);
            i16 madeLeft = made.left;
            i16 madeRows = made.rows;
            Box twin = Twin(13);
            Walker walker = Walker.Start(5, 9);
            Walker next = walker.Next();
            Box sized = { left: 9, rows: 9 };
            sized = Boxes.Sized(4);
            Box started = { left: 1, rows: 1 };
            started = Boxes.Started(3);
            made = Boxes.Make(made.left + 16, made.rows);
            Box boxes[2];
            boxes[1] = Boxes.Make(30, 1);
            Holder holder;
            holder.box = Boxes.Make(-3, 0);
            u8 loops = 0;
            for (Box w = Boxes.Make(0, 24); w.rows > 0; w.rows -= 1) { loops += 1; }
            i16 counted = Boxes.Rows(Boxes.Make(1, 30));
            """),
        AggregateResultProgram(
            """
            static class Boxes { static i16 Rows(Box box) => box.rows; }
            struct Walker { Point at; u8 left; }
            """,
            """
            Box made; made.rows = 0; if (20 > 0) { made.rows = (20 + 7) >> 3; } made.left = 13 & -8;
            i16 madeLeft = made.left;
            i16 madeRows = made.rows;
            Box twin; twin.rows = 0; if (20 > 0) { twin.rows = (20 + 7) >> 3; } twin.left = 13 & -8; twin.rows += 1;
            Walker walker; walker.at.x = 5; walker.at.y = 5 + 1; if (9 > 2) { walker.left = 9 - 2; }
            Walker next; next.at = walker.at; next.left = walker.left - 1;
            Box sized = { left: 9, rows: 9 }; sized.left = 0; sized.rows = 0; if (4 > 0) { sized.rows = 4; }
            Box started = { left: 1, rows: 1 }; started = Box { rows: 2 }; started.left += 3;
            Box remade; remade.rows = 0; if (made.rows > 0) { remade.rows = (made.rows + 7) >> 3; } remade.left = (made.left + 16) & -8; made = remade;
            Box boxes[2]; Box element; element.rows = 0; if (1 > 0) { element.rows = (1 + 7) >> 3; } element.left = 30 & -8; boxes[1] = element;
            Holder holder; Box field; field.rows = 0; if (0 > 0) { field.rows = (0 + 7) >> 3; } field.left = -3 & -8; holder.box = field;
            u8 loops = 0; { Box w; w.rows = 0; if (24 > 0) { w.rows = (24 + 7) >> 3; } w.left = 0 & -8; for (; w.rows > 0; w.rows -= 1) { loops += 1; } }
            Box argument; argument.rows = 0; if (30 > 0) { argument.rows = (30 + 7) >> 3; } argument.left = 1 & -8; i16 counted = Boxes.Rows(argument);
            """),
        "madeLeft=8 madeRows=3 made.left=24 made.rows=1 twin.left=8 twin.rows=4 walker.at.x=5 walker.at.y=6 walker.left=7 next.at.y=6 next.left=6 " +
        "sized.left=0 sized.rows=4 started.left=3 started.rows=2 boxes[1].left=24 boxes[1].rows=1 holder.box.left=-8 holder.box.rows=0 loops=3 counted=4",
        "struct and class helper values");

    /// <summary>
    /// The same program reading const arrays at constant indexes, at the top level, in a class and in a block, and
    /// with the elements written as literals by hand: a constant index reads its element as a literal, and an array
    /// no runtime index reads takes no byte of ROM (#1367).
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) ConstArrayConstantIndexPrograms { get; } = (
        """
        const u8 Steps[] = [1, 2, 4, 8];
        const u8 Third = Steps[2] + 1;
        static class Board { const i8 Deltas[] = [-3, 5]; }
        void Main()
        {
            const bool Solid[] = [false, true];
            u8 step = Steps[2];
            u8 third = Third;
            i8 delta = Board.Deltas[0];
            u8 last = Steps[countof(Steps) - 1];
            bool solid = Solid[1];
            u8 done = 1;
            while (true) { }
        }
        """,
        """
        void Main()
        {
            u8 step = 4;
            u8 third = 5;
            i8 delta = -3;
            u8 last = 8;
            bool solid = true;
            u8 done = 1;
            while (true) { }
        }
        """,
        "step=4 third=5 delta=-3 last=8 solid=1",
        "const array elements read at constant indexes, also in a constant's value");

    /// <summary>
    /// The same program with value helpers that read a parameter more than once, given arguments that cost more than
    /// a variable (a field of an element chosen at run time, alone or in arithmetic), and with each such argument
    /// stored by hand in a local where the helper first reads it (#3938): before the statement when the whole
    /// expression reads it, inside the `if` of the left side when it is first read on the right of <c>&amp;&amp;</c>,
    /// in the branch of <c>?:</c> that reads it twice, and at the top of each pass for a loop's condition. The helper
    /// forms leave the same values and cost no more. A local the statement before left in range would let a negated
    /// test through if its own binding did not run, and an overlap that fails at its second comparison (<c>hits</c>
    /// keeps 16 out) reads the left edges it bound for the first.
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) BoundArgumentPrograms { get; } = (
        BoundArgumentProgram("""
            i16 twice = Twice(boxes[i].x + 1);
            i16 plain = Plain(Grid.cells[i]);
            i16 far = Far(i);
            Grid.added = 0;
            AddTwice(Grid.cells[j]);
            i16 added = Grid.added;
            i16 def = WithDefault(j);
            i16 size = Size(boxes[i].x - boxes[j].x);
            u8 wide = Wide(boxes[j].w + 1);
            u8 hits = 0;
            if (Between(boxes[i].y + 1, 0, 9)) { hits += 1; }
            if (!Between(boxes[i].y + 30, 0, 9)) { hits += 32; }
            if (Twice(boxes[i].y + 1) > 9) { hits += 64; }
            if (Between(boxes[j].y + 1, 0, 9) == on) { hits += 128; }
            if (Late(on, boxes[j].y - 1)) { hits += 2; }
            if (Late(off, boxes[j].y - 1)) { hits += 4; }
            i16 up = Sign(on, boxes[i].x + 2);
            i16 down = Sign(off, boxes[i].x + 2);
            if (Overlap(boxes[j].x, boxes[j].w, boxes[i].x, boxes[i].w)) { hits += 8; }
            if (Overlap(boxes[j].x, 2, boxes[i].x, boxes[i].w)) { hits += 16; }
            i16 count = 0;
            while (Between(boxes[i].x + count, 0, 9)) { count += 1; }
            """),
        BoundArgumentProgram("""
            i16 twiceOf = boxes[i].x + 1;
            i16 twice = twiceOf + twiceOf;
            i16 plainOf = Grid.cells[i];
            i16 plain = plainOf + plainOf;
            i16 farOf = Grid.cells[i] + 1;
            i16 far = farOf + farOf;
            Grid.added = 0;
            i16 addedOf = Grid.cells[j];
            Grid.added += addedOf;
            Grid.added += addedOf;
            i16 added = Grid.added;
            i16 defOf = Grid.cells[j] + 1;
            i16 def = defOf + defOf;
            i16 sizeOf = boxes[i].x - boxes[j].x;
            i16 size = sizeOf < 0 ? -sizeOf : sizeOf;
            u8 wideOf = boxes[j].w + 1;
            u8 wide = wideOf + wideOf;
            u8 hits = 0;
            i16 between = boxes[i].y + 1;
            if (0 < between && between < 9) { hits += 1; }
            i16 outside = boxes[i].y + 30;
            if (!(0 < outside && outside < 9)) { hits += 32; }
            i16 doubled = boxes[i].y + 1;
            if (doubled + doubled > 9) { hits += 64; }
            i16 held = boxes[j].y + 1;
            if ((0 < held && held < 9) == on) { hits += 128; }
            if (on) { i16 late = boxes[j].y - 1; if (late > 2 && late < 9) { hits += 2; } }
            if (off) { i16 late = boxes[j].y - 1; if (late > 2 && late < 9) { hits += 4; } }
            i16 up = 0;
            if (on) { i16 signed = boxes[i].x + 2; up = signed + signed; } else { up = boxes[i].x + 2 - 1; }
            i16 down = 0;
            if (off) { i16 signed = boxes[i].x + 2; down = signed + signed; } else { down = boxes[i].x + 2 - 1; }
            i16 left = boxes[j].x;
            i16 otherLeft = boxes[i].x;
            if (left < otherLeft + boxes[i].w && left + boxes[j].w > otherLeft) { hits += 8; }
            i16 left2 = boxes[j].x;
            i16 otherLeft2 = boxes[i].x;
            if (left2 < otherLeft2 + boxes[i].w && left2 + 2 > otherLeft2) { hits += 16; }
            i16 count = 0;
            while (true) { i16 moved = boxes[i].x + count; if (!(0 < moved && moved < 9)) { break; } count += 1; }
            """),
        "twice=8 plain=14 far=16 added=22 def=24 size=9 wide=22 hits=235 up=10 down=4 count=6",
        "expanded calls (inline, non-inline, nested, statement, omitted default) that read an argument more than once");

    private static string BoundArgumentProgram(string uses) => $$"""
        struct Box { i16 x; i16 y; u8 w; }
        static class Grid { static i16 cells[3]; static i16 added; }
        inline i16 Twice(i16 v) => v + v;
        i16 Plain(i16 v) => v + v;
        i16 Far(u8 k) => Twice(Grid.cells[k] + 1);
        void AddTwice(i16 v) { Grid.added += v; Grid.added += v; }
        i16 WithDefault(u8 k, i16 v = Grid.cells[k] + 1) => v + v;
        inline i16 Size(i16 v) => v < 0 ? -v : v;
        inline u8 Wide(u8 v) => v + v;
        inline bool Between(i16 v, i16 low, i16 high) => low < v && v < high;
        inline bool Late(bool ready, i16 v) => ready && v > 2 && v < 9;
        inline i16 Sign(bool up, i16 v) => up ? v + v : v - 1;
        inline bool Overlap(i16 left, i16 width, i16 otherLeft, i16 otherWidth) => left < otherLeft + otherWidth && left + width > otherLeft;
        void Main()
        {
            Box boxes[3];
            boxes[1].x = 3; boxes[1].y = 4; boxes[1].w = 5;
            boxes[2].x = -6; boxes[2].y = 7; boxes[2].w = 10;
            Grid.cells[1] = 7;
            Grid.cells[2] = 11;
            u8 i = 1;
            u8 j = 2;
            bool on = true;
            bool off = false;
            {{uses}}
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// A non-inline value function called multiple times keeps its shared body (#3949), evaluates named arguments in
    /// source order, evaluates omitted defaults against parameter slots without re-evaluating earlier arguments, and
    /// accepts assignment expressions as arguments.
    /// </summary>
    public static (string Source, string InlineSource, string Function, string Parameter, string Values) SharedValueFunctionProgram { get; } = (
        SharedValueFunctionSource(""),
        SharedValueFunctionSource("inline "),
        "Score",
        "v",
        "first=43 second=49 third=55 rev=132 def=204 calls=11 assigned=49 x=6 nestedDef=177");

    private static string SharedValueFunctionSource(string modifier) => $$"""
        struct Counter { u8 calls; }
        inline i16 Twice(i16 v) => v + v;
        {{modifier}}i16 Score(i16 v) => (v + 3) + (v - 1) + (v + 7) + (v - 2) + (v + 5) + (v + 1);
        {{modifier}}i16 Pair(i16 a, i16 b = a + 1) => (a + b) + (a + b) + (a + b) + (a + 1) + (b + 1) + a;
        {{modifier}}i16 Pair3(i16 a, i16 b, i16 c = a + 1) => (a + b) + (b + c) + (a + c) + (a + 3) + (b + 5) + (c + 7);
        void Main()
        {
            i16 cells[3];
            cells[0] = 2;
            cells[1] = 5;
            cells[2] = 9;
            u8 i = 1;
            i16 first = Score(cells[i]);
            i16 second = Score(cells[i] + 1);
            i16 third = Score(cells[i] + 2);
            Counter c = { calls: 1 };
            i16 rev = Pair(b: Twice(c.calls = 10), a: c.calls);
            i16 def = Pair(Twice(c.calls = c.calls + 1));
            u8 calls = c.calls;
            i16 x = 5;
            i16 assigned = Score(x = x + 1);
            i16 y = 1;
            i16 z = 2;
            i16 nestedDef = Pair3(10, Pair3(y, z, 3));
            i16 p2 = Pair3(y, z);
            i16 p3 = Pair3(z, y);
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// The three repeated loop positions of #2987 (do-while condition, for increment, range end) and a value
    /// helper's single expression (#3949) take arguments and statement-bodied value helpers that must be held,
    /// with no RS1109, costing no more than declaring the locals by hand.
    /// </summary>
    public static (string Direct, string ByHand, string Values, string What) RepeatedLoopAndValueHelperPrograms { get; } = (
        RepeatedLoopAndValueHelperProgram("""
            u8 passes = 0;
            do { passes += 1; } while (walk.Next());
            u8 contPasses = 0;
            u8 contSkips = 0;
            do
            {
                contPasses += 1;
                if (contPasses == 2) { contSkips += 1; continue; }
            } while (walkCont.Next());
            u8 stepped = 0;
            for (u8 k = 0; k < 9; k += walkStep.Step()) { stepped += k; }
            u8 ranged = 0;
            for (u8 k in 0..walkCount.Count()) { ranged += 1; }
            u8 four = Four(ref counter);
            u8 heldPasses = 0;
            do { heldPasses += 1; } while (Twice(counter.Next()) < 6);
            """),
        RepeatedLoopAndValueHelperProgram("""
            u8 passes = 0;
            while (true) { passes += 1; if (!walk.Next()) { break; } }
            u8 contPasses = 0;
            u8 contSkips = 0;
            while (true)
            {
                contPasses += 1;
                if (contPasses != 2) { } else { contSkips += 1; }
                bool contMore = walkCont.Next();
                if (!contMore) { break; }
            }
            u8 stepped = 0;
            for (u8 k = 0; k < 9; )
            {
                stepped += k;
                u8 s = walkStep.Step();
                k += s;
            }
            u8 ranged = 0;
            for (u8 k = 0; ; k += 1)
            {
                u8 limit = walkCount.Count();
                if (!(k < limit)) { break; }
                ranged += 1;
            }
            counter.calls = counter.calls + 1;
            u8 c0 = counter.calls;
            u8 four = c0 + c0 + 2;
            u8 heldPasses = 0;
            while (true)
            {
                heldPasses += 1;
                u8 nextVal = counter.Next();
                if (!(nextVal + nextVal < 6)) { break; }
            }
            """),
        "passes=3 contPasses=3 contSkips=1 stepped=7 ranged=4 four=4 heldPasses=2",
        "do-while condition, for increment, range end, and value-helper expression with held values");

    private static string RepeatedLoopAndValueHelperProgram(string uses) => $$"""
        struct Counter { u8 calls; }
        inline u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
        inline u8 Twice(u8 value) => value + value;
        inline u8 Four(ref Counter counter) => Twice(counter.calls = counter.calls + 1) + 2;
        struct Walk
        {
            u8 left;
            u8 step;
            inline bool Next() { bool more = left != 0; if (more) { left -= 1; } return more; }
            inline u8 Step() { step += 1; return step; }
            inline u8 Count() { u8 limit = left; return limit; }
        }
        void Main()
        {
            Walk walk = Walk { left: 2, step: 0 };
            Walk walkCont = Walk { left: 2, step: 0 };
            Walk walkStep = Walk { left: 0, step: 1 };
            Walk walkCount = Walk { left: 4, step: 0 };
            Counter counter = { calls: 0 };
            {{uses}}
            u8 done = 1;
            while (true) { }
        }
        """;

    /// <summary>
    /// Checks that both programs leave <paramref name="values"/> and that <paramref name="direct"/> takes no more
    /// bytes or cycles than <paramref name="byHand"/>: a form the compiler writes may share, inside one statement,
    /// what the statements written by hand compute again, such as an element's address.
    /// </summary>
    public static void AssertCostsNoMoreThanWrittenByHand<TMachine>(CodegenRun<TMachine> direct, CodegenRun<TMachine> byHand, string values, string what)
    {
        direct.AssertValues(values);
        byHand.AssertValues(values);
        var byHandBytes = byHand.ProgramBytes ?? throw new InvalidOperationException($"{byHand.Target}: the build does not tell the program's size.");
        Xunit.Assert.True(direct.ProgramBytes <= byHandBytes, $"{direct.Target}: {what} take {direct.ProgramBytes} bytes, over the {byHandBytes} of the same program written by hand.");
        Xunit.Assert.True(direct.Cycles <= byHand.Cycles, $"{direct.Target}: {what} run in {direct.Cycles} cycles, over the {byHand.Cycles} of the same program written by hand.");
    }

    private static string AggregateResultProgram(string helpers, string uses) => $$"""
        struct Box { i16 left; i16 rows; }
        struct Point { u8 x; u8 y; }
        struct Holder { Box box; u8 tag; }
        {{helpers}}
        void Main()
        {
            {{uses}}
            u8 done = 1;
            while (true) { }
        }
        """;

    private static string InlineResultProgram(string roll, string uses) => $$"""
        struct Counter { u8 calls; }
        struct Actor { u8 x; u8 y; }
        u8 Next(this Counter counter) { counter.calls += 1; return counter.calls; }
        inline bool Odd(this Counter counter) { counter.calls += 1; return (counter.calls & 1) != 0; }
        inline u8 Twice(u8 value) => value + value;
        struct Walk { u8 left; bool Step() { bool more = left != 0; if (more) { left -= 1; } return more; } }
        {{roll}}
        void Main()
        {
            Counter counter = { calls: 0 };
            Actor actor;
            Actor actors[2];
            u8 i = 1;
            u8 hits = 0;
            {{uses}}
            u8 rolled = counter.Roll();
            u8 done = 1;
            while (true) { }
        }
        """;

    public static TheoryData<string> Names
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var codegenCase in All)
            {
                data.Add(codegenCase.Name);
            }

            return data;
        }
    }

    public static CodegenCase Named(string name) => All.Single(codegenCase => codegenCase.Name == name);

    /// <summary>Checks a run against a case: its values, then each budget.</summary>
    public static void Assert<TMachine>(CodegenCase codegenCase, CodegenRun<TMachine> run)
    {
        run.AssertValues(codegenCase.Expected);
        foreach (var budget in codegenCase.Budgets)
        {
            var limit = budget.For(run.Target);
            if (budget.RelativeTo is { } baseline)
            {
                var extra = run.SpanCycles(budget.From) - run.SpanCycles(baseline);
                Xunit.Assert.True(extra <= limit, $"{run.Target}: {budget.What} took {extra} cycles more, over its budget of {limit}.");
            }
            else
            {
                run.AssertSpanWithin(limit, budget.What, budget.From);
            }
        }
    }

    // A narrow and a wide struct whose index multiplies by 3 and by 46: a shift-and-add multiply
    // grows with the bits of the stride, while adding the index once per byte of the stride grows
    // with the stride itself.
    private static string StrideSource()
    {
        var wideFields = string.Join(" ", Enumerable.Range(0, 42).Select(field => $"u8 state{field};"));
        return $$"""
            struct Narrow { u8 x; u8 y; u8 kind; }
            struct Wide { u16 worldX; u8 y; {{wideFields}} u8 kind; }
            void Main()
            {
                u8 mark = 0;
                Narrow narrow[2];
                Wide wide[2];
                for (u8 pass = 0; pass < 2; pass++)
                {
                    narrow[1].y = 0;
                    wide[1].y = 0;
                    wide[1].kind = 0;
                    u8 i = 1;
                    mark = 1;
                    narrow[i].y += 1;
                    mark = 2;
                    u8 j = 1;
                    mark = 3;
                    wide[j].y += 1;
                    mark = 4;
                    wide[i].kind += 1;
                }
                u8 done = 1;
                while (true) { }
            }
            """;
    }
}
