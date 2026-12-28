namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A branch selected by a compile-time constant or a literal inline argument costs the same as
/// source written without the branch, on every target. Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class ConstantBranchPruningTests
{
    internal abstract ITargetUnderTest Target { get; }

    private const string Declarations = """
                                        const bool Fast = true;
                                        struct Counter { u8 value; u8 other; }
                                        inline void Step(ref Counter counter, bool fast) {
                                            if (fast) { counter.value += 2; }
                                            else { counter.other += 3; counter.value += counter.other; }
                                        }
                                        """;

    [Fact]
    public void Constant_selected_branches_emit_only_the_taken_arm()
    {
        var pruned = Target.Build(Declarations + """
                                                 void Main() {
                                                     Counter counter;
                                                     counter.value = 1;
                                                     counter.other = 0;
                                                     if (Fast) { counter.value += 2; }
                                                     else { u8 unused = 5; counter.other += unused; counter.value ^= counter.other; }
                                                     if (!Fast) { counter.other += 7; }
                                                     while (false) { counter.value += 9; }
                                                     Step(ref counter, true);
                                                     Step(ref counter, false);
                                                     u8 done = 1;
                                                 }
                                                 """);
        var handwritten = Target.Build(Declarations + """
                                                      void Main() {
                                                          Counter counter;
                                                          counter.value = 1;
                                                          counter.other = 0;
                                                          counter.value += 2;
                                                          counter.value += 2;
                                                          counter.other += 3;
                                                          counter.value += counter.other;
                                                          u8 done = 1;
                                                      }
                                                      """);

        Assert.Equal(handwritten.Rom, pruned.Rom);
        Assert.DoesNotContain(pruned.Variables, variable => variable.Name.Contains("unused", StringComparison.Ordinal));
        Target.RunToDone(pruned).AssertValues("counter.value=8");
    }

    /// <summary>
    /// A pure helper called with constant arguments is its constant result wherever that result is read: a condition
    /// over it keeps only the arm it selects, and arithmetic and call arguments over it fold, as with the result
    /// written in place. An argument the result does not need is dropped when it has no effect, <c>pure</c> or not, and so
    /// is a <c>?:</c> arm the helper's constants do not select, a field's read included, whatever the type of the arm.
    /// A struct or union initializer's field value and the index of a struct copy's or a union's target, which the lowering holds
    /// before the stores, are that constant too, with no local of their own (#3031).
    /// </summary>
    [Theory]
    [InlineData("if (Policy.On()) { DeadBody }", "if (Mode != 0) { DeadBody }")]
    [InlineData("if (Policy.Lead() < 64) { DeadBody }", "if (64 < 64) { DeadBody }")]
    [InlineData("if (Policy.Index() < 2) { DeadBody }", "if (2 < 2) { DeadBody }")]
    [InlineData("if (Clamp(Lead, 0, 64) < 64) { DeadBody }", "if (64 < 64) { DeadBody }")]
    [InlineData("Shared.word = Clamp(Lead, 0, 64) * 2 + 1;", "Shared.word = 64 * 2 + 1;")]
    [InlineData("Store(Clamp(-Lead, Floor(), 64));", "Store(-8);")]
    [InlineData("Shared.items[Slot()] = Shared.counter;", "Shared.items[2] = Shared.counter;")]
    [InlineData("if (Eight(Get()) < 5) { DeadBody }", "if (8 < 5) { DeadBody }")]
    [InlineData("Shared.shot = Shot { y: Clamp(Lead, 0, 64), x: Floor() };", "Shared.shot = Shot { y: 64, x: -8 };")]
    [InlineData("Shared.phase = Walk { a: Clamp(Lead, 0, 64) };", "Shared.phase = Walk { a: 64 };")]
    [InlineData("Shared.shots[Slot()] = Shared.shot;", "Shared.shots[2] = Shared.shot;")]
    [InlineData("Shared.phases[Slot()] = Walk { a: 64 };", "Shared.phases[2] = Walk { a: 64 };")]
    public void A_pure_helper_of_constant_arguments_emits_its_constant_result(string throughHelpers, string written)
    {
        const string Program = """
                               const i16 Mode = 0;
                               const i16 Lead = 100;
                               static class Policy { static inline bool On() { return Mode != 0; } static inline i16 Lead() { return Policy.On() ? Shared.word : Clamp(Lead, 0, 64); } static inline i16 Index() { return Policy.On() ? Shared.counter : Slot(); } }
                               struct Shot { i16 x; i16 y; i8 vx; }
                               struct Walk { i16 a; u8 b; }
                               struct Fly { u8 wing; }
                               union Phase(Walk, Fly);
                               static class Shared { static u8 counter; static i16 word; static u8 items[4]; static Shot shot; static Shot shots[4]; static Phase phase; static Phase phases[4]; }
                               inline pure i16 Clamp(i16 value, i16 low, i16 high) => value < low ? low : value > high ? high : value;
                               inline pure i16 Floor() => -8;
                               inline pure u8 Slot() => 2;
                               u8 Get() => Shared.counter;
                               i16 Eight(u8 unused) => 8;
                               void Store(i16 value) { Shared.word = value; }
                               void Main()
                               {
                                   while (true)
                                   {
                                       //CODE
                                       Shared.counter = Shared.counter + 1;
                                   }
                               }
                               """;
        const string DeadBody = """
                                Shared.counter = Shared.counter + 1;
                                Shared.word = Shared.word - Shared.counter;
                                Shared.counter = Shared.counter ^ 3;
                                Shared.word = Shared.word + 2;
                                Shared.counter = Shared.counter + Shared.counter;
                                Shared.word = Shared.word << 1;
                                Shared.counter = Shared.counter - 1;
                                """;

        string Build(string code) => Program.Replace("//CODE", code.Replace("DeadBody", DeadBody, StringComparison.Ordinal), StringComparison.Ordinal);

        Assert.Equal(Target.Build(Build(written)).Rom, Target.Build(Build(throughHelpers)).Rom);
    }

    /// <summary>
    /// A <c>?:</c> whose condition is a constant is the arm it selects, also where a const array read is in that arm,
    /// around it, indexed by it or its condition (#2643): the code costs what the arm written in its place costs.
    /// </summary>
    [Theory]
    [InlineData("u8 r = (Fixed ? Steps[1] : i) + 1;", "u8 r = Steps[1] + 1;")]
    [InlineData("u8 r = Steps[Fixed ? 1 : i] + 1;", "u8 r = Steps[1] + 1;")]
    [InlineData("u8 r = (Fixed ? 1 : i) + Steps[1];", "u8 r = 1 + Steps[1];")]
    [InlineData("u8 r = Steps[Fixed ? 3 : i] * 40 / 2;", "u8 r = Steps[3] * 40 / 2;")]
    [InlineData("u8 r = Steps[Flags[0] ? 1 : i];", "u8 r = Steps[1];")]
    [InlineData("u8 r = (Fixed ? (Fixed ? Steps[1] : i) : i) + 1;", "u8 r = Steps[1] + 1;")]
    public void A_constant_condition_selects_its_arm_as_written_by_hand(string selection, string written)
    {
        var selected = Target.Build(ArmSelection.Replace("//CODE", selection, StringComparison.Ordinal));
        var handwritten = Target.Build(ArmSelection.Replace("//CODE", written, StringComparison.Ordinal));

        Assert.Equal(handwritten.Rom, selected.Rom);
    }

    /// <summary>
    /// An arm a constant condition selects computes in the selection's type, where that type is not the arm's: a word
    /// selection, the i16 that holds an i8 and a u8, or a switch expression's word, so the value keeps the bits a byte
    /// would lose; and an untyped constant in a byte selection, which loses them, as with a runtime condition (#2643,
    /// #3446).
    /// </summary>
    [Theory]
    [InlineData("i8 a = -1; u8 r = (u8)(((Fixed ? Steps[3] : a) << 6) >> 6);", "r=8")]
    [InlineData("u8 r = (u8)(((K switch { 8 => Steps[3] * 25, _ => w }) << 6) >> 6);", "r=200")]
    [InlineData("u8 s = 200; u8 r = (u8)(((Fixed ? s : w) << 6) >> 6);", "r=200")]
    [InlineData("i8 a = -1; u8 t = 8; u8 r = (u8)(((Fixed ? t : a) << 6) >> 6);", "r=8")]
    [InlineData("u8 s = 200; u8 r = (u8)(((K switch { 8 => s, _ => w }) << 6) >> 6);", "r=200")]
    [InlineData("u8 s = 200; u8 r = (u8)(((K switch { 1 => w, _ => s }) << 6) >> 6);", "r=200")]
    [InlineData("u8 s = 200; u8 r = (u8)(((K switch { 1 => w, 8 => s, 9 => s, _ => 5 }) << 6) >> 6);", "r=200")]
    [InlineData("u8 s = 200; u8 r = (u8)(((Fixed ? 200 : s) << 1) >> 1);", "r=72")]
    [InlineData("u8 s = 200; u8 r = (u8)(((K switch { 8 => 200, _ => s }) << 1) >> 1);", "r=72")]
    [InlineData("u8 s = 200; u8 r = (u8)(((K switch { 1 => s, _ => 200 }) << 1) >> 1);", "r=72")]
    [InlineData("i8 a = -1; u8 r = (u8)(((Fixed ? 200 : a) + w) >> 1);", "r=6")]
    [InlineData("i8 a = -1; u8 t = 8; u8 s = 200; u8 r = (u8)(((Fixed ? s : (i < 5 ? t : a)) + w) >> 1);", "r=6")]
    public void A_selected_arm_computes_in_the_type_of_the_selection(string code, string values)
    {
        var program = Target.Build(ArmSelection.Replace("//CODE", code, StringComparison.Ordinal));

        Target.RunToDone(program).AssertValues(values);
    }

    /// <summary>
    /// A <c>?:</c> or a switch expression that a constant decides costs what the value it selects costs written in its
    /// place, also where that value converts to the selection's type, so the selection is kept for its type (#3446): the
    /// arm the constant excludes, a call or an operation, is not emitted (#3786).
    /// </summary>
    [Theory]
    [InlineData("u16 r = Fixed ? i : Wide(w);", "u16 r = i;")]
    [InlineData("u16 r = Fixed ? i : w * 3 + i;", "u16 r = i;")]
    [InlineData("u16 r = !Fixed ? Wide(w) : i;", "u16 r = i;")]
    [InlineData("u16 r = K switch { 8 => i, _ => Wide(w) };", "u16 r = i;")]
    [InlineData("u16 r = K switch { 1 => Wide(w), 8 => i, _ => Wide(w) + 1 };", "u16 r = i;")]
    [InlineData("u16 r = K switch { 8 => i, 9 => Wide(w), _ => Wide(w) + 1 };", "u16 r = i;")]
    [InlineData("u16 r = K switch { 8 => i, 9 => Wide(w), _ => Narrow(i) };", "u16 r = i;")]
    [InlineData("u16 r = Fixed ? (Fixed ? i : Wide(w)) : Wide(w);", "u16 r = i;")]
    [InlineData("i8 a = -1; u8 r = (u8)(Fixed ? i : a);", "i8 a = -1; u8 r = i;")]
    [InlineData("i8 a = -1; u8 r = (u8)(Fixed ? i : a) + 1;", "i8 a = -1; u8 r = i + 1;")]
    public void A_selection_kept_for_its_type_costs_the_value_it_selects(string selection, string written)
    {
        var selected = Target.Build(ArmSelection.Replace("//CODE", selection, StringComparison.Ordinal));
        var handwritten = Target.Build(ArmSelection.Replace("//CODE", written, StringComparison.Ordinal));

        Assert.Equal(handwritten.Rom, selected.Rom);
    }

    private const string ArmSelection = """
                                        const bool Fixed = true;
                                        const bool Flags[] = [true, false];
                                        const u8 K = 8;
                                        const u8 Steps[] = [1, 2, 4, 8];
                                        u16 Wide(u16 value) => value * 3 + 1;
                                        u8 Narrow(u8 value) => value ^ 5;
                                        void Main() { u8 i = 0x45; u16 w = 0x145; //CODE
                                        u8 done = 1; }
                                        """;

    private const string StringSelection = """
                                           const string Doors = "doors";
                                           static class Layers { const string Triggers = "triggers"; }
                                           struct Counter { u8 value; u8 other; }
                                           void Take(ref Counter counter, string layer) {
                                               if (layer == "triggers" && counter.value > 0) { counter.value += 2; }
                                               if (layer != Doors) { counter.other += 1; }
                                               switch (layer) { case "doors" { counter.value += 16; } default { counter.value += 32; } }
                                               //VALUES
                                           }
                                           void Forward(ref Counter counter, string layer) { Take(ref counter, layer); }
                                           void Pick(ref Counter counter, u8 room) { Take(ref counter, room == 1 ? Layers.Triggers : Doors); }
                                           void Main() {
                                               Counter counter;
                                               counter.value = 1;
                                               counter.other = 0;
                                               //CODE
                                               u8 done = 1;
                                           }
                                           """;

    /// <summary>
    /// A program never needs <c>inline</c> to compile (#3050): a function that takes a <c>string</c> (<c>Take</c>), one
    /// whose parameter chooses a string (<c>Mark</c>), and one that passes its parameter on to such a parameter
    /// (<c>Route</c>) are expanded at each call, so each call decides its string, even where a target would otherwise emit
    /// one shared body for a helper called twice.
    /// </summary>
    [Fact]
    public void A_function_whose_parameter_decides_a_string_is_expanded_at_each_call()
    {
        var program = Target.Build("""
                                   static class Score { static u8 counter; static u8 other; static u8 marks; }
                                   void Take(string layer) { if (layer == "a") { Score.counter += 1; } else { Score.counter += 2; Score.other += 1; } }
                                   void Pick(u8 scene) { Take(scene == 1 ? "a" : "b"); }
                                   void Route(u8 room) { Score.other += room; Pick(room); }
                                   void Mark(u8 scene) { Score.marks += 1; if ((scene == 2 ? "x" : "y") == "x") { Score.marks += 4; } }
                                   void Main() {
                                       Route(1);
                                       Route(2);
                                       Route(2);
                                       Take("a");
                                       Take("b");
                                       Mark(2);
                                       Mark(3);
                                       u8 done = 1;
                                   }
                                   """);

        Target.RunToDone(program).AssertValues("Score::counter=8 Score::other=8 Score::marks=6");
    }

    /// <summary>
    /// A <c>string</c> is a compile-time constant (#2978): a helper's <c>string</c> parameter, given a class
    /// constant, a <c>const string</c> through another helper, a literal or a choice a helper makes by its own constant
    /// parameter, selects by <c>==</c> and <c>!=</c> in a mixed
    /// condition and a switch statement, and the call costs what the code it selects, written by hand, costs.
    /// </summary>
    [Theory]
    [InlineData("Take(ref counter, Layers.Triggers);", "if (counter.value > 0) { counter.value += 2; } counter.other += 1; counter.value += 32;")]
    [InlineData("Forward(ref counter, Doors);", "counter.value += 16;")]
    [InlineData("Take(ref counter, \"enemies\");", "counter.other += 1; counter.value += 32;")]
    [InlineData("Pick(ref counter, 2);", "counter.value += 16;")]
    public void A_constant_string_selects_its_code_as_written_by_hand(string call, string written)
    {
        var selected = Target.Build(StringSelection.Replace("//CODE", call, StringComparison.Ordinal));
        var handwritten = Target.Build(StringSelection.Replace("//CODE", written, StringComparison.Ordinal));

        Assert.Equal(handwritten.Rom, selected.Rom);
    }

    /// <summary>
    /// A string selects a value too, in a <c>?:</c> and a switch expression, and every form leaves the values of the
    /// code each call selects.
    /// </summary>
    [Fact]
    public void A_constant_string_selects_values()
    {
        var program = Target.Build(StringSelection
            .Replace("//VALUES", """counter.other += layer == "doors" ? 4 : 8; counter.value += layer switch { "triggers" => 1, _ => 64 };""", StringComparison.Ordinal)
            .Replace("//CODE", """Take(ref counter, Layers.Triggers); Forward(ref counter, Doors); Take(ref counter, "enemies");""", StringComparison.Ordinal));

        Target.RunToDone(program).AssertValues("counter.value=212 counter.other=22");
    }

    /// <summary>
    /// A string a function chooses by its own parameter, which a call leaves variable, would be chosen at run time, where
    /// no string exists: the error is at that choice.
    /// </summary>
    [Fact]
    public void A_string_chosen_at_run_time_is_refused_at_the_choice()
    {
        var error = DiagnosticAssert.ThrowsAt(() => Target.Build(
            StringSelection.Replace("//CODE", "Choose(ref counter, counter.other);", StringComparison.Ordinal)
            + "\nvoid Choose(ref Counter counter, u8 n) { Take(ref counter, n == 1 ? \"triggers\" : \"doors\"); }"), DiagnosticCodes.StringUse, "n == 1 ? \"triggers\" : \"doors\"");

        Assert.Contains("this choice of strings is made at run time", error.Message, StringComparison.Ordinal);
    }

    private const string SdkProgram = """
                                      import RetroSharp.Portable2D;
                                      SceneAsset Level = Scene.Load("collectibles.tmj");
                                      enum TileKind { None, Coin, Gem, Dust }
                                      const bool Off = false;
                                      const bool On = true;
                                      inline u8 Mode() { return 0; }
                                      //DECLARATIONS
                                      void Main()
                                      {
                                          Video.Init();
                                          //ARM
                                          u8 done = 1;
                                          while (true) { Video.WaitVBlank(); }
                                      }
                                      """;

    private static string SdkSource(string arm, string declarations = "") =>
        SdkProgram.Replace("//DECLARATIONS", declarations, StringComparison.Ordinal).Replace("//ARM", arm, StringComparison.Ordinal);

    private TargetBuild BuildSdk(string arm, string declarations = "") =>
        Target.Build(SdkSource(arm, declarations), CollectiblePrograms.TwoWorldDirectory);

    /// <summary>
    /// An SDK call in an arm a constant condition removes, written as the constant or over an inline function whose
    /// value is that constant, selects no runtime routine: the program costs what it costs without the arm (#2880).
    /// One call per family of operation collector: world activation (<c>portable2d_world_show</c>, which games do not
    /// call, is the datum the held display is selected from), 2D and audio.
    /// </summary>
    [Theory]
    [InlineData("if (Off) { Scene.BeginActivate(Level); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }")]
    [InlineData("if (Mode() == 1) { Scene.BeginActivate(Level); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }")]
    [InlineData("if (Off) { portable2d_world_show(); }")]
    [InlineData("if (Off) { i16 coins = Scene.Collect(0, 0, 8, 8, TileKind.Coin); }")]
    [InlineData("if (Mode() == 1) { i16 coins = Scene.Collect(0, 0, 8, 8, TileKind.Coin); }")]
    [InlineData("if (Off) { Audio.Init(); Audio.Update(); }")]
    [InlineData("if (Mode() == 1) { Audio.Init(); Audio.Update(); }")]
    [InlineData("if (On) { } else { Audio.Init(); Audio.Update(); }")]
    [InlineData("while (Off) { Audio.Init(); Audio.Update(); }")]
    public void An_sdk_call_in_an_arm_a_constant_condition_removes_selects_no_runtime_routine(string arm) =>
        Assert.Equal(BuildSdk("").Rom, BuildSdk(arm).Rom);

    /// <summary>
    /// An SDK call in the arm a constant excludes from a <c>?:</c> or a switch expression selects no runtime routine
    /// either where the selection is kept for its type, the value it selects being a byte in a word selection (#3446):
    /// the program costs what it costs with that value written alone (#3786). The excluded arm is a value of the
    /// selection's type or one that converts to it, and in a switch it is the default, an arm before the selected one, or
    /// the rest of the arms after it.
    /// </summary>
    [Theory]
    [InlineData("On ? near : wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin)")]
    [InlineData("Off ? wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin) : near")]
    [InlineData("Two switch { 2 => near, _ => wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin) }")]
    [InlineData("Two switch { 1 => wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin), 2 => near, _ => wide }")]
    [InlineData("Two switch { 2 => near, 3 => wide, _ => wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin) }")]
    [InlineData("Two switch { 2 => near, 3 => wide, _ => Scene.Collect(0, 0, 8, 8, TileKind.Coin) }")]
    public void An_sdk_call_in_the_arm_excluded_from_a_selection_kept_for_its_type_selects_no_runtime_routine(string selection)
    {
        Assert.Equal(KeptSelection("near").Rom, KeptSelection(selection).Rom);
    }

    /// <summary>
    /// A selection the fold leaves whole is emitted whole, and every walk that follows what the targets emit reads all of
    /// it: with an SDK call in the arm that never runs the program builds and the selection has its value (#3786). That
    /// is a condition only a constant operand of <c>||</c> or <c>&amp;&amp;</c> decides, and an excluded arm with no
    /// integer type of its own to leave in its place: the word only constants give and the <c>i16</c> of an <c>i8</c> and
    /// a <c>u8</c>, a call in its condition included.
    /// </summary>
    [Theory]
    [InlineData("(On || near > 3) ? near : wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin)")]
    [InlineData("(Off && near > 3) ? wide + Scene.Collect(0, 0, 8, 8, TileKind.Coin) : near")]
    [InlineData("(u8)((On || near > 3) ? near : Scene.Collect(0, 0, 8, 8, TileKind.Coin))")]
    [InlineData("On ? near : near + 300 + Scene.Collect(0, 0, 8, 8, TileKind.Coin)")]
    [InlineData("Two switch { 2 => near, 3 => small, _ => near + 300 + Scene.Collect(0, 0, 8, 8, TileKind.Coin) }")]
    [InlineData("On ? near : (Scene.Collect(0, 0, 8, 8, TileKind.Coin) > 0 ? small : near)")]
    public void An_sdk_call_in_an_arm_the_fold_leaves_in_a_selection_builds_the_value_selected(string selection) =>
        Target.RunToDone(KeptSelection(selection)).AssertValues("got=1");

    private TargetBuild KeptSelection(string value) =>
        BuildSdk($"u8 near = 1; i8 small = -1; i16 wide = 300; i16 got = {value};", "const u8 Two = 2;");

    /// <summary>
    /// An arm a constant condition removes is still checked, as the language checks an <c>if (false)</c>: an SDK call's
    /// operands, the kind a <c>Scene.Collect</c> reads, and a setup call out of setup position, which a loop in that arm
    /// takes it out of, the if itself being no branch (#2880, #2391).
    /// </summary>
    [Theory]
    [InlineData("if (Off) { Scene.BeginActivate(5); }", DiagnosticCodes.ResourceSymbolUse, "5")]
    [InlineData("if (Off) { i16 coins = Scene.Collect(0, 0, 8, 8, TileKind.None); }", DiagnosticCodes.SdkArgumentOutOfRange, "TileKind.None")]
    [InlineData("if (Off) { for (u8 i = 0; i < 2; i += 1) { Palette.Set(0, 5); } }", Portable2DDiagnosticCodes.SdkCallOutsideSetup, "Palette.Set(0, 5)")]
    public void An_arm_a_constant_condition_removes_still_reports_its_errors(string arm, string code, string located) =>
        DiagnosticAssert.Throws(() => BuildSdk(arm), code, SdkSource(arm), located);

    /// <summary>
    /// An arm only a call's constant argument decides stays in what the program selects, since a target may emit the
    /// helper once for every call, with its arguments in slots, as the Game Boy does for a helper called twice; the
    /// program builds (#2880).
    /// </summary>
    [Theory]
    [InlineData("void Go(bool now) { u8 work = 1; if (now) { Scene.BeginActivate(Level); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } } }", "Go(false); Go(false);")]
    [InlineData("void Tick(bool on) { u8 work = 1; if (on) { Audio.Update(); } }", "Audio.Init(); Tick(false); Tick(true);")]
    public void An_arm_a_call_argument_decides_builds(string helper, string calls) => AssertBuilds(helper, calls);

    // Run, which loads the ROM in the target's machine, takes a banked ROM on every target: it throws when the build fails.
    private protected void AssertBuilds(string helper, string calls) =>
        _ = Target.Run(SdkSource(calls, helper), CollectiblePrograms.TwoWorldDirectory);

    /// <summary>
    /// A helper's constant value is what the helper computes at run time: it keeps the helper's type, so an operation
    /// over it that leaves that type, or a value outside it, computes what a variable of that type gives; a default
    /// reads the parameter that hides a constant of its name; an argument with an effect still runs.
    /// </summary>
    [Fact]
    public void A_pure_helper_value_is_what_the_helper_computes_at_run_time()
    {
        var run = Target.RunToDone(Target.Build("""
                                                 const i16 Lead = 100;
                                                 static class Calls { static u8 touched; static u8 lead; static i16 word; }
                                                 enum Level { Ground = 200, Roof }
                                                 inline pure i16 Big() => 30000;
                                                 inline pure u8 Two() => 2;
                                                 inline pure u8 Sum(u8 a, u8 b) => a + b;
                                                 inline u8 SumBlock(u8 a, u8 b) { u8 first = a; return first + b; }
                                                 inline pure u8 SumOr(bool c, u8 a, u8 b) => c ? a + b : 0;
                                                 inline pure u8 Low() => (u8)Calls.word;
                                                 inline pure Level Raise(Level l) => l + 100;
                                                 inline pure i16 Second(i16 Lead, i16 second = Lead) => second;
                                                 u8 Touch() => Calls.touched = 7;
                                                 i16 Eight(u8 unused) => 8;
                                                 void Main() {
                                                     i16 big = 30000;
                                                     u8 two = 2;
                                                     u8 wraps = 0;
                                                     u8 wrapsVariable = 0;
                                                     u8 halves = 0;
                                                     u8 halvesVariable = 0;
                                                     u8 below = 0;
                                                     u8 belowVariable = 0;
                                                     if (Big() + Big() > 0) { wraps = 1; } else { wraps = 2; }
                                                     if (big + big > 0) { wrapsVariable = 1; } else { wrapsVariable = 2; }
                                                     if ((Big() + Big()) / 2 < Big()) { halves = 1; } else { halves = 2; }
                                                     if ((big + big) / 2 < big) { halvesVariable = 1; } else { halvesVariable = 2; }
                                                     if (Two() - 3 > 0) { below = 1; } else { below = 2; }
                                                     if (two - 3 > 0) { belowVariable = 1; } else { belowVariable = 2; }
                                                     i16 product = Two() * 200;
                                                     i16 productVariable = two * 200;
                                                     i16 halfProduct = Two() * 200 / 2;
                                                     i16 halfProductVariable = two * 200 / 2;
                                                     Calls.lead = 200;
                                                     u8 held = Calls.lead + 100;
                                                     i16 wide = Sum(200, 100);
                                                     i16 wideArgument = Sum(Calls.lead, 100);
                                                     i16 wideVariable = held;
                                                     i16 halfSum = Sum(200, 100) / 2;
                                                     i16 halfSumArgument = Sum(Calls.lead, 100) / 2;
                                                     i16 halfSumVariable = held / 2;
                                                     u8 above = 0;
                                                     u8 aboveVariable = 0;
                                                     if (Sum(Calls.lead, 100) >= 300) { above = 1; } else { above = 2; }
                                                     if (held >= 300) { aboveVariable = 1; } else { aboveVariable = 2; }
                                                     i16 wideBlock = SumBlock(Calls.lead, 100);
                                                     i16 wideSelected = SumOr(Calls.lead > 0, Calls.lead, 100);
                                                     Calls.word = 300;
                                                     u8 lowHeld = (u8)Calls.word;
                                                     i16 low = Low();
                                                     i16 lowVariable = lowHeld;
                                                     Level ground = Level.Ground;
                                                     Level raisedHeld = Raise(ground);
                                                     i16 raised = Raise(ground);
                                                     i16 raisedConstant = Raise(Level.Ground);
                                                     i16 raisedVariable = raisedHeld;
                                                     u8 sum = Sum(200, 100);
                                                     i16 second = Second(5);
                                                     i16 eight = Eight(Touch());
                                                     u8 touched = Calls.touched;
                                                     u8 done = 1;
                                                 }
                                                 """));

        run.AssertValues("wraps=2 wrapsVariable=2 halves=1 halvesVariable=1 below=1 belowVariable=1 product=400 productVariable=400 halfProduct=200 halfProductVariable=200 wideVariable=44 halfSumVariable=22 aboveVariable=2 lowVariable=44 raisedVariable=44 sum=44 second=5 eight=8 touched=7");
        // The call's value is its return type's value, as a local of that type holding it gives (#2886).
        var pairs = new[]
        {
            ("wide", "wideVariable"), ("wideArgument", "wideVariable"), ("wideBlock", "wideVariable"), ("wideSelected", "wideVariable"), ("halfSum", "halfSumVariable"),
            ("halfSumArgument", "halfSumVariable"), ("above", "aboveVariable"), ("low", "lowVariable"), ("raised", "raisedVariable"),
            ("raisedConstant", "raisedVariable"),
        };
        Assert.Empty(pairs
            .Where(pair => run.Value(pair.Item1) != run.Value(pair.Item2))
            .Select(pair => $"{pair.Item1}: the call gives {run.Value(pair.Item1)}, a local of its type {run.Value(pair.Item2)}"));
    }

    /// <summary>
    /// An argument is its parameter's value, as a local of the parameter's type holding it gives: one wider than that type
    /// keeps its low bits, and one narrower, or a constant, computes at that type, whatever form the helper, the call or
    /// the argument takes (#2935, #3418).
    /// </summary>
    [Fact]
    public void An_argument_is_its_parameters_value()
    {
        var run = Target.RunToDone(Target.Build("""
                                                 static class Calls
                                                 {
                                                     static u8 lead;
                                                     static i16 stored;
                                                     static u8 overStored;
                                                     static i16 Double(u8 v) => v * 2;
                                                 }
                                                 inline pure u8 Over(i16 v) => v + 100 > 255 ? 1 : 2;
                                                 inline pure u8 Below(u8 v) => v - 10 > 0 ? 1 : 2;
                                                 inline pure u8 BelowDefault(u8 v = 5) => v - 10 > 0 ? 1 : 2;
                                                 inline pure u8 Under(i16 v, u8 w) => v < w + 100 ? 1 : 2;
                                                 void StoreOver(i16 v) { Calls.overStored = v + 100 > 255 ? 1 : 2; }
                                                 inline pure u8 OverOn(i16 v) => Over(v);
                                                 void StoreOverOn(i16 v) { StoreOver(v); }
                                                 inline pure i16 Twice(u8 v) => v * 2;
                                                 inline i16 TwiceBlock(u8 v) { i16 doubled = v * 2; return doubled; }
                                                 inline pure i16 TwiceSecond(u8 first, u8 second = first + 100) => second * 2;
                                                 inline pure i16 Same(i16 v) => v;
                                                 enum Level { Ground = 200, Roof }
                                                 inline pure i16 TwiceLevel(Level l) => (i16)l * 2;
                                                 void Store(u8 v) { Calls.stored = v * 2; }
                                                 void Main() {
                                                     Calls.lead = 200;
                                                     u8 held = Calls.lead + 100;
                                                     i16 twice = Twice(Calls.lead + 100);
                                                     i16 twiceNamed = Twice(v: Calls.lead + 100);
                                                     i16 twiceBlock = TwiceBlock(Calls.lead + 100);
                                                     i16 twiceMethod = Calls.Double(Calls.lead + 100);
                                                     i16 twiceDefault = TwiceSecond(Calls.lead);
                                                     i16 twiceSelected = Twice(Calls.lead > 0 ? Calls.lead + 100 : 0);
                                                     i16 twiceSwitched = Twice(Calls.lead switch { 0 => 0, 200 => Calls.lead + 100, _ => 0 });
                                                     i16 twiceDefaulted = Twice(Calls.lead switch { 0 => 0, _ => Calls.lead + 100 });
                                                     i16 twiceNested = Same(Twice(Calls.lead + 100));
                                                     u8 heldRemainder = (Calls.lead + 100) % 10;
                                                     i16 twiceRemainder = Twice((Calls.lead + 100) % 10);
                                                     i16 twiceRemainderVariable = heldRemainder * 2;
                                                     Level ground = Level.Ground;
                                                     i16 twiceLevel = TwiceLevel(ground + 100);
                                                     i16 twiceVariable = held * 2;
                                                     Store(Calls.lead + 100);
                                                     i16 stored = Calls.stored;
                                                     i16 wide = Calls.lead;
                                                     u8 overVariable = wide + 100 > 255 ? 1 : 2;
                                                     u8 over = Over(Calls.lead);
                                                     StoreOver(Calls.lead);
                                                     u8 overStored = Calls.overStored;
                                                     u8 overOn = OverOn(Calls.lead);
                                                     Calls.overStored = 0;
                                                     StoreOverOn(Calls.lead);
                                                     u8 overStoredOn = Calls.overStored;
                                                     u8 five = 5;
                                                     u8 belowVariable = five - 10 > 0 ? 1 : 2;
                                                     u8 below = Below(5);
                                                     u8 belowDefault = BelowDefault();
                                                     u8 underVariable = wide < Calls.lead + 100 ? 1 : 2;
                                                     u8 under = Under(Calls.lead, Calls.lead);
                                                     i16 fifty = 50;
                                                     u8 underConstantVariable = fifty < Calls.lead + 100 ? 1 : 2;
                                                     u8 underConstant = Under(50, Calls.lead);
                                                     u8 done = 1;
                                                 }
                                                 """));

        run.AssertValues("overVariable=1 belowVariable=1 underVariable=1 underConstantVariable=1");
        var narrower = new[]
        {
            ("over", "overVariable"), ("overStored", "overVariable"), ("overOn", "overVariable"), ("overStoredOn", "overVariable"),
            ("below", "belowVariable"), ("belowDefault", "belowVariable"),
            ("under", "underVariable"), ("underConstant", "underConstantVariable"),
        };
        Assert.Empty(narrower
            .Where(pair => run.Value(pair.Item1) != run.Value(pair.Item2))
            .Select(pair => $"{pair.Item1}: the call gives {run.Value(pair.Item1)}, a local of its parameter's type {run.Value(pair.Item2)}"));

        // The store checks prove the remainder is 0 to 9, which a u8 local holding it is, so the argument converts as well.
        run.AssertValues("twiceVariable=88 twiceRemainderVariable=8 twiceRemainder=8");
        var calls = new[] { "twice", "twiceNamed", "twiceBlock", "twiceMethod", "twiceDefault", "twiceSelected", "twiceSwitched", "twiceDefaulted", "twiceNested", "twiceLevel", "stored" };
        Assert.Empty(calls
            .Where(call => run.Value(call) != run.Value("twiceVariable"))
            .Select(call => $"{call}: the call gives {run.Value(call)}, a local of its parameter's type {run.Value("twiceVariable")}"));
    }

    /// <summary>
    /// A typed constant, by its declared type, a cast, a suffix, its array's type or its enum, computes as a variable of
    /// its type holding its value does (#2885, #2838).
    /// </summary>
    [Fact]
    public void A_typed_constant_computes_as_a_variable_of_its_type()
    {
        var run = Target.RunToDone(Target.Build("""
                                                 type Pixel = i16;
                                                 const u8 Two = 2;
                                                 const Cast = (u8)200;
                                                 const bool Flag = true;
                                                 const Selected = Flag ? Cast : 300;
                                                 const Pixel Wide = Two * 200;
                                                 const u16 Big = 50000;
                                                 const Suffixed = 200u8;
                                                 const u8 Steps[] = [200];
                                                 const Step = Steps[0];
                                                 static class Start { static u16 product = Two * 200; }
                                                 pure u8 Scaled(u8 v) => v * 200 / 2;
                                                 enum Level { Low = 200, High }
                                                 enum Far { Away = 1000 }
                                                 const Level Levels[] = [Level.High];
                                                 pure Level Pick() => Level.Low;
                                                 void Main() {
                                                     u8 two = 2;
                                                     u8 big = 200;
                                                     u8 below = 0;
                                                     u8 belowVariable = 0;
                                                     u8 cast = 0;
                                                     u8 suffixed = 0;
                                                     u8 literal = 0;
                                                     u8 step = 0;
                                                     u8 bigVariable = 0;
                                                     if (Two - 3 > 0) { below = 1; } else { below = 2; }
                                                     if (two - 3 > 0) { belowVariable = 1; } else { belowVariable = 2; }
                                                     if (Cast + 100 > 250) { cast = 1; } else { cast = 2; }
                                                     if (Suffixed + 100 > 250) { suffixed = 1; } else { suffixed = 2; }
                                                     if (200u8 + 100 > 250) { literal = 1; } else { literal = 2; }
                                                     if (Step + 100 > 250) { step = 1; } else { step = 2; }
                                                     if (big + 100 > 250) { bigVariable = 1; } else { bigVariable = 2; }
                                                     const u8 Wrapped = Two - 3;
                                                     u8 wrapped = Wrapped;
                                                     u8 wrappedVariable = two - 3;
                                                     i16 product = Two * 200;
                                                     i16 productVariable = two * 200;
                                                     u8 negated = -Two;
                                                     u8 negatedVariable = -two;
                                                     u16 started = Start.product;
                                                     u8 inlineStep = 0;
                                                     if (Steps[0] + 100 > 250) { inlineStep = 1; } else { inlineStep = 2; }
                                                     i16 inlineSum = Steps[0] + 100;
                                                     i16 inlineSumVariable = big + 100;
                                                     i16 quotient = (Two - 3) / 2;
                                                     i16 quotientVariable = (two - 3) / 2;
                                                     u8 aboveWord = 0;
                                                     u8 aboveWordVariable = 0;
                                                     if (Two - 3 > 300) { aboveWord = 1; } else { aboveWord = 2; }
                                                     if (two - 3 > 300) { aboveWordVariable = 1; } else { aboveWordVariable = 2; }
                                                     u8 castProduct = 0;
                                                     u8 castProductVariable = 0;
                                                     if (Cast * 300 > 0) { castProduct = 1; } else { castProduct = 2; }
                                                     if (big * 300 > 0) { castProductVariable = 1; } else { castProductVariable = 2; }
                                                     u8 chosen = Two * 200 > 150 ? 1 : 2;
                                                     u8 chosenVariable = two * 200 > 150 ? 1 : 2;
                                                     u8 chosenSum = (Two * 200 > 150 ? 1 : 2) + 1;
                                                     u8 chosenSumVariable = (two * 200 > 150 ? 1 : 2) + 1;
                                                     u16 halfWord = (u16)((Two * 200) / 2);
                                                     u16 halfWordVariable = (u16)((two * 200) / 2);
                                                     u8 scaled = Scaled(Two);
                                                     u8 scaledVariable = Scaled(two);
                                                     u8 selected = 0;
                                                     u8 selectedVariable = 0;
                                                     u8 selectedInline = 0;
                                                     let pick = Flag ? big : 300;
                                                     if (Selected + 100 > 250) { selected = 1; } else { selected = 2; }
                                                     if (pick + 100 > 250) { selectedVariable = 1; } else { selectedVariable = 2; }
                                                     if ((Flag ? Cast : 300) + 100 > 250) { selectedInline = 1; } else { selectedInline = 2; }
                                                     i16 aliased = Wide;
                                                     const u8 Picked = 200;
                                                     const u16 Big16 = 1000;
                                                     bool flag = true;
                                                     u16 wide = 1000;
                                                     u8 armTyped = 0;
                                                     u8 armTypedVariable = 0;
                                                     u8 armWraps = 0;
                                                     u8 armWrapsVariable = 0;
                                                     if ((Flag ? Picked : wide) + 100 > 250) { armTyped = 1; } else { armTyped = 2; }
                                                     if ((flag ? big : wide) + 100 > 250) { armTypedVariable = 1; } else { armTypedVariable = 2; }
                                                     if ((Flag ? Two * 200 : Big16) > 150) { armWraps = 1; } else { armWraps = 2; }
                                                     if ((flag ? two * 200 : wide) > 150) { armWrapsVariable = 1; } else { armWrapsVariable = 2; }
                                                     u8 armUntyped = 0;
                                                     u8 armUntypedVariable = 0;
                                                     if ((Flag ? Cast * 300 : wide) > 0) { armUntyped = 1; } else { armUntyped = 2; }
                                                     if ((flag ? big * 300 : wide) > 0) { armUntypedVariable = 1; } else { armUntypedVariable = 2; }
                                                     u16 compared = (u16)(Two * 200 > 150);
                                                     u16 comparedVariable = (u16)(two * 200 > 150);
                                                     u16 truth = Two * 200 > 150;
                                                     u16 truthVariable = two * 200 > 150;
                                                     u16 square = 1;
                                                     square = square + Big * Big;
                                                     u16 bigWord = 50000;
                                                     u16 squareVariable = 1;
                                                     squareVariable = squareVariable + bigWord * bigWord;
                                                     Level low = Level.Low;
                                                     Level high = Level.High;
                                                     Far away = Far.Away;
                                                     u8 member = 0;
                                                     u8 memberVariable = 0;
                                                     u8 element = 0;
                                                     u8 elementVariable = 0;
                                                     u8 wideMember = 0;
                                                     u8 wideMemberVariable = 0;
                                                     if (Level.Low + 100 > 250) { member = 1; } else { member = 2; }
                                                     if (low + 100 > 250) { memberVariable = 1; } else { memberVariable = 2; }
                                                     if (Levels[0] + 100 > 250) { element = 1; } else { element = 2; }
                                                     if (high + 100 > 250) { elementVariable = 1; } else { elementVariable = 2; }
                                                     if (Far.Away + 65000 > 1000) { wideMember = 1; } else { wideMember = 2; }
                                                     if (away + 65000 > 1000) { wideMemberVariable = 1; } else { wideMemberVariable = 2; }
                                                     const u8 Third = ((Far.Away + 100) / 3) & 0xFF;
                                                     u8 third = Third;
                                                     u8 thirdVariable = (u8)((away + 100) / 3);
                                                     u8 called = 0;
                                                     u8 calledVariable = 0;
                                                     if (Pick() + 100 > 250) { called = 1; } else { called = 2; }
                                                     if (low + 100 > 250) { calledVariable = 1; } else { calledVariable = 2; }
                                                     u8 done = 1;
                                                 }
                                                 """));

        run.AssertValues("below=1 belowVariable=1 cast=2 suffixed=2 literal=2 step=2 bigVariable=2 wrapped=255 wrappedVariable=255 product=400 productVariable=400 negated=254 negatedVariable=254 started=400 inlineStep=2 inlineSum=300 inlineSumVariable=300 chosen=2 chosenSum=3 halfWord=200 scaled=72 selected=1 selectedVariable=1 selectedInline=1 aliased=400 compared=0 truth=0 armTyped=1 armWraps=1 member=2 element=2 wideMember=2 third=110 called=2");
        foreach (var form in new[] { "quotient", "aboveWord", "castProduct", "chosen", "chosenSum", "halfWord", "scaled", "square", "compared", "truth", "armTyped", "armWraps", "armUntyped", "member", "element", "wideMember", "third", "called" })
        {
            Assert.True(run.Value(form + "Variable") == run.Value(form), $"{form}: the constant gives {run.Value(form)}, the variable {run.Value(form + "Variable")}.");
        }
    }

    [Theory]
    [InlineData("if (Settings.Debug) { Look(1); Look(2); }")]
    [InlineData("while (false) { Look(1); Look(2); }")]
    public void A_helper_called_twice_only_in_a_removed_branch_costs_nothing(string removed)
    {
        const string Program = """
                               static class Settings { const bool Debug = false; }
                               void Look(i16 x) { Camera.SetPosition(x, 0); }

                               void Main() {
                                   Video.Init();
                                   Scene.Column(0, 0, 4);
                                   Scene.Map(1, 11, 2);
                                   Camera.Init(1, 11, 2);
                                   //BRANCH
                                   while (true) { Video.WaitVBlank(); }
                               }
                               """;

        var pruned = Target.Build(Program.Replace("//BRANCH", removed, StringComparison.Ordinal));
        var handwritten = Target.Build(Program.Replace("//BRANCH", "", StringComparison.Ordinal));

        Assert.Equal(handwritten.Rom, pruned.Rom);
    }
}
