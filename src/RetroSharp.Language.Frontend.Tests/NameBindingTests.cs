using RetroSharp.Core;

namespace RetroSharp.Language.Frontend.Tests;

/// <summary>
/// The bind of the faithful tree, outside type lowering (#2709): each name's symbol has its own identity and the
/// declarations that introduce it, so the references of one symbol never mix with those of another of the same name.
/// </summary>
public sealed class NameBindingTests
{
    [Fact]
    public void A_name_hidden_by_a_parameter_and_by_a_block_local_names_the_innermost_declaration()
    {
        var file = new SourceFile("game.rcs", """
                                              u8 x;
                                              void F(u8 x, u8 y = x)
                                              {
                                                 x = 1;
                                                 {
                                                    u8 x = 2;
                                                    x = 3;
                                                 }
                                                 x = 4;
                                              }
                                              void G()
                                              {
                                                 x = 5;
                                              }
                                              void Main() { }
                                              """);
        var bound = Bound.Of(file);

        var global = bound.SymbolAt(file, "x = 5");
        var parameter = bound.SymbolAt(file, "x = 1");
        var local = bound.SymbolAt(file, "x = 3");

        bound.DeclaredAt(global).Should().Equal(Bound.Span(file, "x;"));
        bound.DeclaredAt(parameter).Should().Equal(Bound.Span(file, "x, u8"));
        bound.DeclaredAt(local).Should().Equal(Bound.Span(file, "x = 2"));
        bound.SymbolAt(file, "x, u8").Should().BeSameAs(parameter);
        bound.ReferencesOf(global).Should().Equal(Bound.Span(file, "x = 5"));
        bound.ReferencesOf(parameter).Should().Equal(Bound.Span(file, "x)"), Bound.Span(file, "x = 1"), Bound.Span(file, "x = 4"));
        bound.ReferencesOf(local).Should().Equal(Bound.Span(file, "x = 3"));
    }

    [Fact]
    public void Two_classes_with_members_of_the_same_name_each_have_their_own_symbols()
    {
        var file = new SourceFile("game.rcs", """
                                              struct A
                                              {
                                                 u8 v;
                                                 void M() { v = 1; }
                                                 void N() { M(); v = 2; }
                                                 static void S() { }
                                              }
                                              struct B
                                              {
                                                 u8 v;
                                                 void M() { v = 3; }
                                                 void N() { M(); }
                                                 static void S() { }
                                              }
                                              void Main() { A.S(); B.S(); }
                                              """);
        var bound = Bound.Of(file);

        var methodOfA = bound.SymbolAt(file, "M(); v = 2");
        var methodOfB = bound.SymbolAt(file, "M(); }");
        var fieldOfA = bound.SymbolAt(file, "v = 1");

        bound.DeclaredAt(methodOfA).Should().Equal(Bound.Span(file, "M() { v = 1"));
        bound.DeclaredAt(methodOfB).Should().Equal(Bound.Span(file, "M() { v = 3"));
        bound.ReferencesOf(methodOfA).Should().Equal(Bound.Span(file, "M(); v = 2"));
        bound.SymbolAt(file, "v = 2").Should().BeSameAs(fieldOfA);
        bound.ReferencesOf(fieldOfA).Should().Equal(Bound.Span(file, "v = 1"), Bound.Span(file, "v = 2"));
        bound.DeclaredAt(bound.SymbolAt(file, "v = 3")).Should().Equal(Bound.Span(file, "v;", occurrence: 1));
        bound.DeclaredAt(bound.SymbolAt(file, "S(); B")).Should().Equal(Bound.Span(file, "S() { }"));
        bound.DeclaredAt(bound.SymbolAt(file, "S(); }")).Should().Equal(Bound.Span(file, "S() { }", occurrence: 1));
    }

    [Fact]
    public void Receiver_functions_of_two_types_are_two_symbols_and_target_variants_of_one_function_are_one()
    {
        var file = new SourceFile("game.rcs", """
                                              struct A { u8 v; }
                                              struct B { u8 v; }
                                              bool IsOn(this A a) => a.v == 1;
                                              bool IsOn(this B b) => b.v == 1;
                                              [target("gb")] void Beep() { }
                                              [target("nes")] void Beep() { }
                                              void Main() { Beep(); }
                                              """);
        var bound = Bound.Of(file);

        var onA = bound.SymbolAt(file, "IsOn(this A");
        var onB = bound.SymbolAt(file, "IsOn(this B");

        onA.Should().NotBeSameAs(onB);
        bound.DeclaredAt(onA).Should().Equal(Bound.Span(file, "IsOn(this A", "IsOn".Length));
        bound.DeclaredAt(bound.SymbolAt(file, "Beep(); }"))
            .Should().Equal(Bound.Span(file, "Beep() { }", "Beep".Length), Bound.Span(file, "Beep() { }", "Beep".Length, occurrence: 1));
    }

    [Fact]
    public void Only_target_variants_with_the_same_bound_signature_share_an_overload_symbol()
    {
        var file = new SourceFile("game.rcs", """
                                              type Small = u8;
                                              struct Hero { u8 x; }
                                              [target("gb")] void Draw<T>(T value, Small x) { }
                                              [target("nes")] void Draw<U>(U other, u8 y) { }
                                              [target("gb")] void Draw<T>(T value, i16 x) { }
                                              [target("nes")] void Draw<U>(U other, i16 y) { }
                                              void Main() { Hero h; u8 a = 0; i16 b = 300; Draw(h, a); Draw(h, b); }
                                              """);
        var bound = Bound.Of(file);

        var wide = bound.SymbolAt(file, "Draw<T>(T value, i16");
        bound.DeclaredAt(wide).Should().Equal(Bound.Span(file, "Draw<T>(T value, i16"), Bound.Span(file, "Draw<U>(U other, i16"));
        bound.ReferencesOf(wide).Should().Equal(Bound.Span(file, "Draw(h, b)"));
        bound.ReferencesOf(bound.SymbolAt(file, "Draw<U>(U other, u8")).Should().Equal(Bound.Span(file, "Draw(h, a)"));
    }

    [Fact]
    public void Array_lengths_in_overload_signatures_compare_bound_const_parameters_by_position()
    {
        var file = new SourceFile("game.rcs", """
                                              [target("gb")] u8 Tail<const N>(u8 data[N + 1]) => data[N];
                                              [target("nes")] u8 Tail<const M>(u8 data[M + 1]) => data[M];
                                              [target("gb")] u8 Tail<const N>(u8 data[N + 2]) => data[N];
                                              [target("nes")] u8 Tail<const M>(u8 data[M + 2]) => data[M];
                                              void Main() { u8 a[3]; u8 x = Tail<2>(a); }
                                              """);
        var bound = Bound.Of(file);

        var tail = bound.SymbolAt(file, "Tail<const M>(u8 data[M + 1]");
        bound.DeclaredAt(tail).Should().Equal(Bound.Span(file, "Tail<const N>"), Bound.Span(file, "Tail<const M>"));
        bound.ReferencesOf(tail).Should().Equal(Bound.Span(file, "Tail<2>"));
    }

    [Fact]
    public void Two_templates_for_the_same_target_can_differ_in_constraints_or_named_arguments()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IEnemy { }
                                              interface IPlayer { }
                                              struct Hero : IPlayer { u8 x; }
                                              [target("gb")] void Draw<T>(T enemy) where T : IEnemy { }
                                              [target("gb")] void Draw<T>(T player) where T : IPlayer { }
                                              [target("nes")] void Draw<T>(T hero) where T : IPlayer { }
                                              [target("gb")] void Move<T>(T left) { }
                                              [target("gb")] void Move<T>(T right) { }
                                              [target("gb")] void Aim<T>(T high) { }
                                              [target("gb")] void Aim<T>(T low) { }
                                              [target("nes")] void Aim<U>(U angle) { }
                                              void Main() { Hero h; Draw(h); Move(right: h); }
                                              """);
        var bound = Bound.Of(file);

        bound.ReferencesOf(bound.SymbolAt(file, "Draw<T>(T player")).Should().Equal(Bound.Span(file, "Draw(h)"));
        bound.ReferencesOf(bound.SymbolAt(file, "Draw<T>(T enemy")).Should().BeEmpty();
        bound.ReferencesOf(bound.SymbolAt(file, "Move<T>(T right")).Should().Equal(Bound.Span(file, "Move(right:"));
        bound.ReferencesOf(bound.SymbolAt(file, "Move<T>(T left")).Should().BeEmpty();
        bound.DeclaredAt(bound.SymbolAt(file, "Aim<U>")).Should().Equal(Bound.Span(file, "Aim<U>"));
    }

    [Fact]
    public void A_class_type_parameter_is_one_symbol_in_its_field_lengths_and_in_every_method()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Pool<const N>
                                              {
                                                 u8 slots[N];
                                                 u8 Size() => N;
                                                 u8 Last() => N - 1;
                                              }
                                              void Main() { }
                                              """);
        var bound = Bound.Of(file);

        var parameter = bound.SymbolAt(file, "N;");

        bound.DeclaredAt(parameter).Should().Equal(Bound.Span(file, "N>"));
        bound.ReferencesOf(parameter).Should().Equal(Bound.Span(file, "N]"), Bound.Span(file, "N;"), Bound.Span(file, "N - 1"));
    }

    [Fact]
    public void A_class_declared_twice_sees_its_own_members_and_leaves_the_duplicate_to_its_own_error()
    {
        var file = new SourceFile("game.rcs", """
                                              static class Foo { const u8 X = 1; static u8 Get() { return X; } }
                                              static class Foo { const u8 Y = 2; }
                                              void Main() { }
                                              """);
        var bound = Bound.Of([file], whole: new WholeProgram([]));

        bound.DeclaredAt(bound.SymbolAt(file, "X; }")).Should().Equal(Bound.Span(file, "X = 1"));
    }

    [Fact]
    public void A_library_type_that_composition_renamed_is_declared_in_the_library()
    {
        var library = new SourceFile("sdk/sound.rcs", """
                                                      enum Tone { Low, High }
                                                      static class Lib_Sound { static void Play() { } }
                                                      """) { IsLibrary = true };
        var game = new SourceFile("game.rcs", """
                                              void Main()
                                              {
                                                 Tone tone = Tone.High;
                                                 Lib_Sound.Play();
                                              }
                                              """);
        var bound = Bound.Of([library, game], [new(DeclarationKind.Type, "Lib_Sound", "", "Sound", "Lib")]);

        var sound = bound.SymbolAt(game, "Lib_Sound.");

        bound.DeclaredAt(bound.SymbolAt(game, "Tone.High")).Should().Equal(Bound.Span(library, "Tone"));
        bound.DeclaredAt(bound.SymbolAt(game, "High;")).Should().Equal(Bound.Span(library, "High"));
        bound.DeclaredAt(sound).Should().Equal(Bound.Span(library, "Lib_Sound"));
        bound.DeclaredAt(bound.SymbolAt(game, "Play();")).Should().Equal(Bound.Span(library, "Play"));
    }

    // The type of a receiver on the faithful tree is the pipeline's type rule read through the bind's symbols (#2711):
    // each name has the type of what it names where it is written, an alias is the type it names, and an unqualified call
    // inside a type names the type's method.
    [Fact]
    public void A_receiver_has_the_type_of_what_its_names_name()
    {
        var file = new SourceFile("game.rcs", """
                                              type Pos = Vec;
                                              type Small = u8;
                                              struct Vec { u8 x; }
                                              struct Walker { u8 y; }
                                              union Flyer(Vec, Walker);
                                              void Nudge(this Vec v) { }
                                              void Bump(this u8 b) { }
                                              u8 Count(this Vec v) => 1;
                                              const u8 Mask = 15;
                                              const Small Few = 2;
                                              Small Tiny() => 1;
                                              struct Lamp
                                              {
                                                 Vec at;
                                                 Vec rim;
                                                 Pos spot;
                                                 Pos edge;
                                                 Vec spots[2];
                                                 static Vec origin;
                                                 static Vec lights[2];
                                                 u8 Level() { return 1; }
                                                 void Shine(Vec offset)
                                                 {
                                                    Vec local;
                                                    ref Vec alias = ref spots[1];
                                                    let copy = local;
                                                    Pos named;
                                                    let level = Level();
                                                    Lamp other;
                                                    Flyer flyer;
                                                    i8 signed;
                                                    let masked = signed & Mask;
                                                    let tiny = Tiny();
                                                    let cast = (Small)3;
                                                    let few = Few;
                                                    Vec pair[2];
                                                    let counted = spots[0].Count();
                                                    local.Nudge();
                                                    at.Nudge();
                                                    offset.Nudge();
                                                    alias.Nudge();
                                                    copy.Nudge();
                                                    named.Nudge();
                                                    spot.Nudge();
                                                    spots[0].Nudge();
                                                    Lamp.origin.Nudge();
                                                    other.rim.Nudge();
                                                    Lamp.lights[1].Nudge();
                                                    masked.Bump();
                                                    tiny.Bump();
                                                    cast.Bump();
                                                    few.Bump();
                                                    counted.Bump();
                                                    Few.Bump();
                                                    other.edge.Nudge();
                                                    pair[0].Nudge();
                                                    switch (flyer) { case Walker both, Vec both { both.Nudge(); } }
                                                    switch (flyer) { case Walker w { w.y = level; } case Vec v { v.Nudge(); } }
                                                 }
                                                 void Dim() { u8 at = 0; at.Bump(); }
                                              }
                                              i16 Level() => 1;
                                              void Main() { }
                                              """);
        var bound = Bound.Of(file);

        bound.TypeAt(file, "local.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "at.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "offset.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "alias.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "copy.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "named.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "spot.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "spots[0]").Should().BeNull();
        bound.TypeAt(file, "[0]").Should().Be("Vec");
        bound.TypeAt(file, "origin.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "rim.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "other.rim").Should().Be("Lamp");
        bound.TypeAt(file, "v.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "w.y").Should().Be("Walker");
        bound.TypeSymbolAt(file, "v.Nudge").Should().BeSameAs(bound.SymbolAt(file, "Vec { u8 x"));
        bound.TypeAt(file, "level; }").Should().Be("u8");
        bound.TypeAt(file, "at.Bump").Should().Be("u8");
        bound.TypeAt(file, "[1].Nudge").Should().Be("Vec");
        bound.TypeAt(file, "masked.Bump").Should().Be("u8");
        bound.TypeAt(file, "tiny.Bump").Should().Be("u8");
        bound.TypeAt(file, "cast.Bump").Should().Be("u8");
        bound.TypeAt(file, "few.Bump").Should().Be("u8");
        bound.TypeAt(file, "Few.Bump").Should().Be("u8");
        bound.TypeAt(file, "edge.Nudge").Should().Be("Vec");
        bound.TypeAt(file, "pair[0]").Should().BeNull();
        bound.TypeAt(file, "both.Nudge").Should().BeNull();
        bound.TypeAt(file, "counted.Bump").Should().Be("u8");
    }

    // A name in a type position names the type where it is written (#2811), and the type of a receiver is that symbol,
    // aliases followed: a receiver function's 'this' type and its receiver's type are one symbol.
    [Fact]
    public void A_receiver_type_is_the_symbol_its_type_names_where_it_is_written()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Vec { u8 x; }
                                              struct Enemy { u8 hp; }
                                              enum Mood { Calm, Angry }
                                              type Pos = Vec;
                                              type Spot = Pos;
                                              static class Rules { const u8 K = 2; }
                                              struct ActorSlots<T, const N> { T items[N]; }
                                              struct Lamp
                                              {
                                                 Vec at;
                                                 void Dim() { Shine(); }
                                              }
                                              interface IHeld { }
                                              struct Box<Vec> where Vec : IHeld
                                              {
                                                 Vec held;
                                                 void Show() { held.Poke(); u8 got = held.x; }
                                              }
                                              void Nudge(this Vec v) { }
                                              void Tug(this Spot s) { }
                                              void Shine(this Lamp l) { }
                                              void Fill(this ActorSlots<Enemy, 4> s) { }
                                              void Soothe(this Mood m) { }
                                              Mood Feel() => Mood.Calm;
                                              void Hide(u8 Vec) { Vec inner; inner.Nudge(); }
                                              void Main()
                                              {
                                                 Vec v;
                                                 Spot spot;
                                                 Lamp lamp;
                                                 ActorSlots<Enemy, 4> enemies;
                                                 v.Nudge();
                                                 spot.Tug();
                                                 lamp.Shine();
                                                 lamp.at.Nudge();
                                                 enemies.Fill();
                                                 let mood = Feel();
                                                 mood.Soothe();
                                                 let either = v;
                                                 either.Nudge();
                                                 u8 size = sizeof(ActorSlots<Enemy, Rules.K>);
                                              }
                                              """);
        var bound = Bound.Of(file);
        var vec = bound.SymbolAt(file, "Vec { u8 x");

        bound.TypeSymbolAt(file, "v.Nudge").Should().BeSameAs(vec).And.BeSameAs(bound.ReceiverTypeOf("Nudge"));
        bound.TypeSymbolAt(file, "spot.Tug").Should().BeSameAs(vec).And.BeSameAs(bound.ReceiverTypeOf("Tug"));
        bound.TypeSymbolAt(file, "inner.Nudge").Should().BeSameAs(vec);
        bound.TypeSymbolAt(file, "either.Nudge").Should().BeSameAs(vec);
        bound.TypeSymbolAt(file, "at.Nudge").Should().BeSameAs(vec);
        bound.TypeSymbolAt(file, "lamp.Shine();\n").Should().BeSameAs(bound.SymbolAt(file, "Lamp\n")).And.BeSameAs(bound.ReceiverTypeOf("Shine"));
        bound.TypeSymbolAt(file, "enemies.Fill").Should().BeSameAs(bound.SymbolAt(file, "ActorSlots<T")).And.BeSameAs(bound.ReceiverTypeOf("Fill"));
        bound.SymbolAt(file, "Enemy, 4> s").Should().BeSameAs(bound.SymbolAt(file, "Enemy { u8"));
        bound.TypeSymbolAt(file, "mood.Soothe").Should().BeSameAs(bound.SymbolAt(file, "Mood { Calm")).And.BeSameAs(bound.ReceiverTypeOf("Soothe"));
        bound.SymbolAt(file, "K>)").Should().BeSameAs(bound.SymbolAt(file, "K = 2"));
        var held = bound.TypeSymbolAt(file, "held.Poke");
        held.Should().NotBeSameAs(vec);
        bound.DeclaredAt(held!).Should().Equal(Bound.Span(file, "Vec>"));
        bound.TypeAt(file, ".x;").Should().BeNull();
    }

    // The types a declaration or a call lists are bound where they are written too: a union's cases and conformances, a
    // struct's and an interface's, a constraint, and a call's type arguments, in the generic function that writes them.
    [Fact]
    public void Each_type_of_a_type_list_names_its_symbol_where_it_is_written()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IShape { }
                                              interface IRound : IShape { }
                                              struct Vec : IShape { u8 x; }
                                              struct Disc { u8 r; }
                                              union Shape(Vec, Disc) : IRound;
                                              u8 Size<T>() where T : IShape => sizeof(T);
                                              u8 Wrap<Vec>() where Vec : IShape => Size<Vec>();
                                              const u8 Capacity = 4;
                                              u8 Twice<const N>() => N;
                                              void Main() { u8 s = Size<Disc>(); u8 t = Twice<Capacity>(); }
                                              """);
        var bound = Bound.Of(file);
        var shape = bound.SymbolAt(file, "IShape { }");

        bound.SymbolAt(file, "IShape { }\ns").Should().BeSameAs(shape);
        bound.SymbolAt(file, "IShape { u8").Should().BeSameAs(shape);
        bound.SymbolAt(file, "Vec, Disc").Should().BeSameAs(bound.SymbolAt(file, "Vec : IShape"));
        bound.SymbolAt(file, "Disc)").Should().BeSameAs(bound.SymbolAt(file, "Disc { u8"));
        bound.SymbolAt(file, "IRound;").Should().BeSameAs(bound.SymbolAt(file, "IRound :"));
        bound.SymbolAt(file, "IShape => sizeof").Should().BeSameAs(shape);
        bound.SymbolAt(file, "Disc>()").Should().BeSameAs(bound.SymbolAt(file, "Disc { u8"));
        bound.DeclaredAt(bound.SymbolAt(file, "Vec>();")).Should().Equal(Bound.Span(file, "Vec>() where"));
        bound.SymbolAt(file, "Capacity>()").Should().BeSameAs(bound.SymbolAt(file, "Capacity = 4"));
    }

    // A document being written binds too, and its receivers have types, whatever errors the rest of it has.
    [Fact]
    public void A_receiver_of_an_unfinished_member_access_has_its_type()
    {
        var file = new SourceFile("game.rcs", """
                                              enum Huge { Low = -1, High = 40000 }
                                              enum Past { Top = 2147483647, Next }
                                              const Loop = Again;
                                              const Again = Loop;
                                              struct Vec { u8 x; }
                                              type Spot = Vec;
                                              type Spot = Vec;
                                              type Ring = Loop2;
                                              type Loop2 = Ring;
                                              void Main()
                                              {
                                                 Vec local;
                                                 let next = Past.Next;
                                                 next.Bump();
                                                 Spot spot;
                                                 spot.Bump();
                                                 Ring ring;
                                                 ring.Bump();
                                                 let cycle = Loop;
                                                 cycle.Bump();
                                                 local.
                                              """);
        var program = new RetroSharpParser().ParseRecovering(file).Program;
        var bound = new Bound(program, LanguageFrontend.Bind(program));

        bound.TypeAt(file, "local.").Should().Be("Vec");
        bound.TypeAt(file, "next.Bump").Should().BeOneOf(new string?[] { null, "Past" });
        bound.TypeAt(file, "cycle.Bump").Should().BeOneOf(new string?[] { null, "u8" });
        bound.TypeAt(file, "spot.Bump").Should().Be("Vec");
        bound.TypeSymbolAt(file, "ring.Bump").Should().BeNull();
    }

    // A call the text cuts short, as it is while being typed, says nothing yet of the arguments it will have: its
    // parse error is its error, while a finished call keeps its own. So does one whose candidates none takes yet.
    [Theory]
    [InlineData("", "Pick(1")]
    [InlineData("struct Mark { u8 v; }\nvoid Hop(Mark m) { }\nvoid Hop(this Mark m, u8 a) { }\n", "Mark m;\n   Hop(m, m")]
    public void An_unclosed_call_is_not_judged_by_its_arguments(string declarations, string unclosed)
    {
        var file = new SourceFile("game.rs", $"{declarations}u8 Pick(u8 a, u8 b) => a;\nvoid Main()\n{{\n   u8 x = Pick(1, 2, 3);\n   {unclosed}\n}}");
        var program = new RetroSharpParser().ParseRecovering(file).Program;

        var binding = LanguageFrontend.Bind(program, whole: new WholeProgram([]));

        binding.Errors.Select(error => (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length)))
            .Should().Equal((DiagnosticCodes.CallArgumentMismatch, "3"));
    }

    // A member reached through a value is looked up in the declaration of the value's type, after the walk, as Roslyn's
    // member lookup: a field or an instance method of a struct, a receiver function of that type, a built-in one
    // included (#3089), the interface method a union conforms to or a type parameter is constrained by.
    [Fact]
    public void A_member_reached_through_a_value_names_the_member_its_type_declares()
    {
        var file = new SourceFile("game.rcs", """
                                              enum Huge { Low = -1, High = 40000 }
                                              struct Vec { u8 x; }
                                              struct Rect { u8 x; }
                                              type Spot = Vec;
                                              interface IShape { u8 Area(); }
                                              struct Disc : IShape { u8 r; }
                                              struct Square : IShape { u8 side; }
                                              union Shape(Disc, Square) : IShape;
                                              u8 Area(this Disc d) => d.r;
                                              u8 Area(this Square s) => s.side;
                                              void Bump(this Vec v) { }
                                              void Bump(this Rect r) { }
                                              Rect Turned(this Vec v) { Rect r; return r; }
                                              void Raise(this Huge h) { }
                                              type Small = u8;
                                              void Bump(this u8 b) { }
                                              u8 Twice(this byte b) => b;
                                              void Nudge(this Small s) { }
                                              enum Wide { Low, High = 300 }
                                              void Widen(this Wide w) { }
                                              static class Tables { const u8 Steps[] = [1, 2]; }
                                              struct Hero { u8 hp; void Hit() { } }
                                              struct Foe { u8 hp; void Hit() { } }
                                              struct Box<T> { u8 count; void Put() { } }
                                              struct Pool<T> where T : IShape { T items[2]; u8 Sum() => items[0].Area(); }
                                              Vec Make() { Vec v; return v; }
                                              void Main()
                                              {
                                                 Vec v;
                                                 Rect r;
                                                 Spot spot;
                                                 Hero hero;
                                                 Foe foe;
                                                 Huge huge;
                                                 Box<u8> box;
                                                 Shape shape;
                                                 Vec many[2];
                                                 let copy = v;
                                                 v.x = 1;
                                                 r.x = 2;
                                                 many[1].x = 3;
                                                 spot.Bump();
                                                 copy.Bump();
                                                 r.Bump();
                                                 hero.hp = 4;
                                                 hero.Hit();
                                                 foe.Hit();
                                                 huge.Raise();
                                                 box.Put();
                                                 shape.Area();
                                                 many[0].Bump();
                                                 Bump(r);
                                                 Make().Bump();
                                                 v.Turned().Bump();
                                                 switch (shape) { case Disc d { d.r = 5; } case Square q { } }
                                                 u8 n;
                                                 Small small;
                                                 let twin = n;
                                                 n.Bump();
                                                 small.Bump();
                                                 twin.Bump();
                                                 v.x.Bump();
                                                 Tables.Steps[1].Bump();
                                                 Bump(n);
                                                 n.Twice();
                                                 n.Nudge();
                                                 Wide wide;
                                                 u16 stored;
                                                 wide.Widen();
                                                 stored.Widen();
                                              }
                                              """);
        var bound = Bound.Of(file);

        bound.DeclaredAt(bound.MemberAt(file, "x = 1")).Should().Equal(Bound.Span(file, "x; }"));
        bound.DeclaredAt(bound.MemberAt(file, "x = 2")).Should().Equal(Bound.Span(file, "x; }", occurrence: 1));
        bound.DeclaredAt(bound.MemberAt(file, "x = 3")).Should().Equal(Bound.Span(file, "x; }"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   copy")).Should().Equal(Bound.Span(file, "Bump(this Vec"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   r.")).Should().Equal(Bound.Span(file, "Bump(this Vec"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   hero")).Should().Equal(Bound.Span(file, "Bump(this Rect"));
        bound.DeclaredAt(bound.MemberAt(file, "hp = 4")).Should().Equal(Bound.Span(file, "hp; void"));
        bound.DeclaredAt(bound.MemberAt(file, "Hit();\n   foe")).Should().Equal(Bound.Span(file, "Hit() { } }"));
        bound.DeclaredAt(bound.MemberAt(file, "Hit();\n   huge")).Should().Equal(Bound.Span(file, "Hit() { } }", occurrence: 1));
        bound.DeclaredAt(bound.MemberAt(file, "Raise();")).Should().Equal(Bound.Span(file, "Raise(this"));
        bound.DeclaredAt(bound.MemberAt(file, "Put();\n")).Should().Equal(Bound.Span(file, "Put() { }"));
        bound.DeclaredAt(bound.MemberAt(file, "Area();\n   many")).Should().Equal(Bound.Span(file, "Area(); }"));
        bound.DeclaredAt(bound.MemberAt(file, "Area(); }\nVec")).Should().Equal(Bound.Span(file, "Area(); }"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   Bump(r)")).Should().Equal(Bound.Span(file, "Bump(this Vec"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump(r)")).Should().Equal(Bound.Span(file, "Bump(this Rect"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   v.Turned")).Should().Equal(Bound.Span(file, "Bump(this Vec"));
        bound.DeclaredAt(bound.MemberAt(file, "r = 5")).Should().Equal(Bound.Span(file, "r; }"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   switch")).Should().Equal(Bound.Span(file, "Bump(this Rect"));
        bound.Binding.Symbols.Should().ContainSingle(symbol => symbol.Declarations.Any(declaration => declaration.Name == Bound.Span(file, "q { }")));
        bound.ReferencesOf(bound.MemberAt(file, "hp = 4")).Should().Equal(Bound.Span(file, "hp = 4"));
        bound.Binding.MemberOf(bound.NodeAt(file, Bound.Span(file, "v.x").Start)!).Should().BeNull();
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   small")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   twin")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   v.x")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   Tables")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump();\n   Bump(n)")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump(n)")).Should().Equal(Bound.Span(file, "Bump(this u8"));
        bound.DeclaredAt(bound.MemberAt(file, "Twice();")).Should().Equal(Bound.Span(file, "Twice(this byte"));
        bound.DeclaredAt(bound.MemberAt(file, "Nudge();")).Should().Equal(Bound.Span(file, "Nudge(this Small"));
        bound.Binding.MembersOf((ExpressionSyntax)bound.NodeAt(file, Bound.Span(file, "n.Twice").Start)!)
            .Select(member => (member.Name, bound.DeclaredAt(member.Symbol).Single()))
            .Should().Equal(("Bump", Bound.Span(file, "Bump(this u8")), ("Twice", Bound.Span(file, "Twice(this byte")), ("Nudge", Bound.Span(file, "Nudge(this Small")));

        // An enum is its own type, not the integer type that stores it.
        bound.DeclaredAt(bound.MemberAt(file, "Widen();\n   stored")).Should().Equal(Bound.Span(file, "Widen(this Wide"));
        bound.Binding.MemberOf(bound.NodeAt(file, Bound.Span(file, "Widen();\n}").Start)!).Should().BeNull();
    }

    // A receiver function that composition placed in a namespace is a member of its type under the name its author wrote,
    // which a call through a value writes; a direct call names it by the name composition gave it (#2942).
    [Fact]
    public void A_receiver_function_composition_renamed_is_a_member_under_its_authors_name()
    {
        var file = new SourceFile("game.rcs", """
                                              interface Game_IRest { void Rest(); }
                                              struct Game_Bat : Game_IRest { u8 hp; }
                                              struct Game_Owl : Game_IRest { u8 hp; }
                                              void Game_Rest(this Game_Bat b) { }
                                              void Game_Rest(this Game_Owl o) { }
                                              void Game_Wake<T>(ref T s) where T : Game_IRest { Game_Rest(s); }
                                              void Main()
                                              {
                                                 Game_Bat one;
                                                 Game_Bat herd[2];
                                                 one.Rest();
                                                 herd[1].Rest();
                                                 Game_Rest(one);
                                              }
                                              """);
        var bound = Bound.Of(
            [file],
            [new(DeclarationKind.Function, "Game_Rest", "", "Rest", "Game"), new(DeclarationKind.Function, "Game_Wake", "", "Wake", "Game")],
            new WholeProgram([]));

        bound.DeclaredAt(bound.MemberAt(file, "Rest();\n   herd")).Should().Equal(Bound.Span(file, "Game_Rest(this Game_Bat"));
        bound.DeclaredAt(bound.MemberAt(file, "Rest();\n   Game_Rest")).Should().Equal(Bound.Span(file, "Game_Rest(this Game_Bat"));
        bound.DeclaredAt(bound.MemberAt(file, "Game_Rest(one)")).Should().Equal(Bound.Span(file, "Game_Rest(this Game_Bat"));
        bound.DeclaredAt(bound.MemberAt(file, "Game_Rest(s)")).Should().Equal(Bound.Span(file, "Rest(); }"));
    }

    // A bare call in a struct reaches its receiver function on the targets that keep it and the interface body
    // elsewhere. A generic one called so takes its type arguments from the type's own.
    [Fact]
    public void A_bare_call_in_a_class_method_names_the_receiver_function_written_for_the_class()
    {
        var file = new SourceFile("game.rcs", """
                                              interface ICounter { pure u8 Read(); pure u8 Twice() => Read() + Read(); pure u8 Half() => 1; }
                                              struct Hero : ICounter { u8 value; pure u8 Read() => value; pure u8 Quad() => Twice() + Twice() + Half(); }
                                              type Champion = Hero;
                                              [target("gb")] pure u8 Twice(this Hero hero) => 7;
                                              [target("nes")] pure u8 Twice(this Hero hero) => 8;
                                              pure u8 Half(this Champion champion) => 2;
                                              struct Mark { u8 v; }
                                              struct Box<T> { T item; void Get() { Take(); } void Put(T v) { Store(v); } }
                                              U Take<U>(this Box<U> box) => box.item;
                                              void Store<U>(this Box<U> box, U v) { box.item = v; }
                                              void Main() { Hero hero; u8 q = hero.Quad(); Box<Mark> box; box.Get(); }
                                              """);
        var bound = Bound.Of(file);

        const string twice = "Twice() + Twice() +";
        bound.SymbolAt(file, twice).Should().BeNull();
        new[] { "gb", "nes", "sms" }.Select(target => bound.FunctionAt(file, twice, target)).Should()
            .Equal(Bound.Span(file, "Twice(this Hero"), Bound.Span(file, "Twice(this Hero", occurrence: 1), Bound.Span(file, "Twice() => Read()"));
        bound.DeclaredAt(bound.SymbolAt(file, "Half(); }")).Should().Equal(Bound.Span(file, "Half(this Champion"));
        bound.TypeArgumentsAt(file, "Take(); }").Should().Equal(("T", Bound.Span(file, "T> { T item")));
    }

    // A generic call has its type arguments, written or inferred from its arguments' types, in its callee's parameters'
    // order and in the caller's terms, as Roslyn's TargetMethod.TypeArguments; null where the bind cannot complete them.
    // A type is a symbol and its arguments, a constant argument by its value: a member of a closed generic value has its
    // declared type substituted by the value's arguments, and a generic call's result its return type substituted by
    // the call's type arguments, or no type where those give no one answer. Under a substitution of a generic function's
    // type parameters, its calls have the type arguments their arguments' types give there (#2955).
    [Fact]
    public void A_generic_call_has_its_type_arguments_as_written_or_inferred()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IActor { void Step(); }
                                              struct Bat : IActor { u8 hp; }
                                              void Step(this Bat b) { }
                                              struct Enemy : IActor { u8 hp; void Step() { } }
                                              struct ActorSlots<T, const N> where T : IActor { T slots[N]; void Draw() { } void Each() { Draw(); } }
                                              type EnemyPool = ActorSlots<Enemy, 4>;
                                              struct Box<T> { T v; }
                                              void Helper<T>(ref T a) where T : IActor { }
                                              void Tick<T>(ref T a) where T : IActor { a.Step(); Helper(ref a); Take(a.hp); Take<T>(a); }
                                              struct Crate<T> { T v; void Fill(T x) { } void Go() { Fill(v); Poke(); } }
                                              void Poke<U>(this Crate<U> c) { }
                                              T Same<T>(T v) => v;
                                              Box<T> Wrap<T>(T v) { Box<T> b; return b; }
                                              void Take<T>(T v) { }
                                              void Both<T>(T a, T b) { }
                                              T Q<T>(T k, u8 b) where T : IActor => k;
                                              u8 Q(Bat k, u8 b) => b;
                                              struct Shell<T> { Box<T> inner; }
                                              T Open<T>(Box<T> b) => b.v;
                                              Box<Bat> MakeBox() { Box<Bat> b; return b; }
                                              void Unwrap(this Box<Bat> b) { }
                                              void Unwrap(this Enemy e) { }
                                              const u8 MaxEnemies = 4;
                                              void Pair<T, const N>(ActorSlots<T, N> a, ActorSlots<T, N> b) where T : IActor { }
                                              T Swap<T, U>(T a, U b) => a;
                                              [target("nes")] T Swap<U, T>(U a, T b) => b;
                                              struct Ghost : IActor { u8 hp; }
                                              void Step(this Ghost g) { }
                                              union Either<T>(Ghost, T) : IActor where T : IActor;
                                              type Pixel = u8;
                                              [target("gb")] u8 Paint(Pixel x) => 1;
                                              [target("nes")] u8 Paint(u8 x) => 2;
                                              [target("gb")] T Echo<T>(T v) => v;
                                              [target("nes")] T Echo<T>(T v) => v;
                                              [target("gb")] T Mixed<T>(T v) => v;
                                              [target("nes")] Bat Mixed(Bat v) => v;
                                              [target("gb")] T Pick<T>(T v, u8 n) => v;
                                              [target("nes")] T Pick<T>(u8 v, T n) => n;
                                              T Twin<T>(T v) => v;
                                              T Twin<T>(T v, u8 n = 0) => v;
                                              void Main()
                                              {
                                                 Bat bat;
                                                 ActorSlots<Enemy, 4> pool;
                                                 EnemyPool other;
                                                 Tick(ref bat);
                                                 pool.Draw();
                                                 other.Draw();
                                                 Take<u16>(3);
                                                 Take(Same(bat));
                                                 Take(Wrap(bat));
                                                 pool.slots[0].Step();
                                                 bat.Step();
                                                 Both(bat, 3);
                                                 Same(bat).Step();
                                                 Shell<Bat> shell;
                                                 Take(shell.inner);
                                                 Open(shell);
                                                 Take(Q(bat, 1));
                                                 Paint(1);
                                                 Take(Echo(bat));
                                                 Take(Mixed(bat));
                                                 u8 count = 1;
                                                 Pick(bat, count);
                                                 Twin(bat);
                                                 Unwrap(Wrap(bat));
                                                 Open(MakeBox());
                                                 Open(shell.inner);
                                                 ActorSlots<Enemy, MaxEnemies> more;
                                                 Pair(pool, more);
                                                 u16 wide = 300;
                                                 Take(Swap(count, wide));
                                                 Either<Bat> either;
                                                 either.Step();
                                                 Box<Enemy> held;
                                                 Both(Wrap(bat), held);
                                                 ActorSlots<Enemy, 0x04> hexed;
                                                 Pair(pool, hexed);
                                                 Box raw;
                                                 Take(raw.v);
                                              }
                                              """);
        var bound = Bound.Of(file);
        var tickT = Bound.Span(file, "T>(ref T a) where T : IActor { a.Step");
        var box = Bound.Span(file, "Box<T> { T v; }");
        var bat = Bound.Span(file, "Bat : IActor");
        var enemy = Bound.Span(file, "Enemy : IActor");

        bound.TypeArgumentsAt(file, "Tick(ref bat)").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Helper(ref a)").Should().Equal(("T", tickT));
        bound.TypeArgumentsAt(file, "Draw();\n   other").Should().Equal(("Enemy", enemy), ("4", null));
        bound.TypeArgumentsAt(file, "Draw();\n   Take").Should().Equal(("Enemy", enemy), ("4", null));
        bound.TypeArgumentsAt(file, "Draw(); } }").Should().Equal(("T", Bound.Span(file, "T, const N")), ("N", Bound.Span(file, "N> where")));
        bound.TypeArgumentsAt(file, "Take<u16>").Should().Equal(("u16", null));
        bound.TypeArgumentsAt(file, "Take(Same").Should().Equal(("Bat", bat));
        bound.TypeAt(file, "Same(bat)").Should().Be("Bat");
        bound.TypeArgumentsAt(file, "Take(Wrap").Should().Equal(("Box<Bat>", box));
        bound.TypeAt(file, "Wrap(bat)").Should().Be("Box<Bat>");
        bound.TypeArgumentsAt(file, "Take(a.hp)").Should().BeNull();
        bound.TypeArgumentsAt(file, "Step();\n   Both").Should().BeEmpty();
        bound.DeclaredAt(bound.MemberAt(file, "Step();\n   bat")).Should().Equal(Bound.Span(file, "Step() { } }"));
        bound.TypeArgumentsAt(file, "Both(bat, 3)").Should().BeNull();
        bound.DeclaredAt(bound.MemberAt(file, "Step();\n   Shell")).Should().Equal(Bound.Span(file, "Step(this Bat"));
        bound.TypeArgumentsAt(file, "Take(shell").Should().Equal(("Box<Bat>", box));
        bound.TypeArgumentsAt(file, "Open(shell)").Should().BeNull();
        bound.TypeArgumentsAt(file, "Q(bat, 1)").Should().BeEmpty();
        bound.TypeAt(file, "Q(bat, 1)").Should().Be("u8");
        bound.TypeArgumentsAt(file, "Paint(1)", "Paint(u8").Should().BeEmpty();
        bound.TypeArgumentsAt(file, "Echo(bat)", "Echo<T>").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Take(Echo").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Mixed(bat)").Should().BeNull();
        bound.FunctionAt(file, "Mixed(bat)").Should().Equal(Bound.Span(file, "Mixed<T>"), Bound.Span(file, "Mixed(Bat"));
        bound.TypeArgumentsAt(file, "Mixed(bat)", "Mixed<T>").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Mixed(bat)", "Mixed(Bat").Should().BeEmpty();
        bound.TypeArgumentsAt(file, "Pick(bat", "Pick<T>(T v").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Pick(bat", "Pick<T>(u8 v").Should().Equal(("u8", null));
        bound.TypeArgumentsAt(file, "Twin(bat)").Should().BeNull();
        bound.TypeAt(file, "Twin(bat)").Should().BeNull();
        bound.DeclaredAt(bound.MemberAt(file, "Unwrap(Wrap")).Should().Equal(Bound.Span(file, "Unwrap(this Box<Bat>"));
        bound.TypeArgumentsAt(file, "Open(MakeBox").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Open(shell.inner").Should().Equal(("Bat", bat));
        bound.TypeArgumentsAt(file, "Pair(pool, more)").Should().Equal(("Enemy", enemy), ("4", null));
        bound.TypeAt(file, "Swap(count").Should().BeNull();
        var either = bound.NodeAt(file, Bound.Span(file, "Step();\n   Box<Enemy>").Start)!;
        bound.Binding.ImplementationsOf(either, "gb").SelectMany(implementation => bound.DeclaredAt(implementation.Function)).Should().Equal(Bound.Span(file, "Step(this Ghost"), Bound.Span(file, "Step(this Bat"));
        bound.TypeArgumentsAt(file, "Both(Wrap").Should().BeNull();
        bound.TypeArgumentsAt(file, "Pair(pool, hexed)").Should().Equal(("Enemy", enemy), ("4", null));
        bound.TypeArgumentsAt(file, "Take(raw.v)").Should().BeNull();
        bound.TypeArgumentsAt(file, "Take<T>").Should().Equal(("T", tickT));
        var crateT = Bound.Span(file, "T> { T v; void Fill");
        bound.TypeArgumentsAt(file, "Fill(v)").Should().Equal(("T", crateT));
        bound.TypeArgumentsAt(file, "Poke();").Should().Equal(("T", crateT));

        var tick = bound.Program.Functions.Single(function => function.Name == "Tick");
        var crate = bound.Program.Aggregates.Single(source => source.Name == "Crate");
        var batType = bound.Binding.TypeOf(bound.Program.Functions.First(function => function.Name == "Step").Parameters[0].WrittenType!);
        var underBat = bound with
        {
            Binding = bound.Binding.Under(new Dictionary<NameSymbol, ResolvedType>
            {
                [bound.Binding.TypeParametersOf(tick)[0]] = batType,
                [bound.Binding.TypeParametersOf(crate)[0]] = batType,
            }),
        };
        underBat.TypeArgumentsAt(file, "Take(a.hp)").Should().Equal(("u8", null));
        underBat.TypeArgumentsAt(file, "Helper(ref a)").Should().Equal(("Bat", bat));
        underBat.TypeArgumentsAt(file, "Take<T>").Should().Equal(("Bat", bat));
        underBat.TypeArgumentsAt(file, "Fill(v)").Should().Equal(("Bat", bat));
        underBat.TypeArgumentsAt(file, "Poke();").Should().Equal(("Bat", bat));
    }

    // A call names, among the declarations it may name, the one its arguments apply to (#2956), and its one candidate even
    // when they do not: of those that apply, one taking every argument as it is beats one converting one, and on a tie a
    // function that is not generic beats a template of its kind; a tie across kinds (a receiver template beside a helper,
    // a wide enum's storage type beside it) or none applying names none. A function that misses a required argument does
    // not apply, by the rule of a call's shape. The group of a name holds a function taking no receiver beside types'
    // methods, which the call reaches through the type of its first value (#2822), and on the implicit receiver the
    // members of its declaring type that share its name; a union's cases are those its
    // arguments give; a type parameter is not the struct it is named like; a value of an interface meets a constraint
    // and implements its interface, as a concrete type that conforms does.
    [Fact]
    public void A_call_names_the_declaration_its_arguments_apply_to()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IKind { }
                                              struct Mark : IKind { u8 v; }
                                              struct Lamp : IKind { u8 v; }
                                              struct Rock { u8 v; }
                                              T Q<T>(T k, u8 b) where T : IKind => k;
                                              u8 Q(Mark k, u8 b) => b;
                                              u8 R<T>(T k) where T : IKind => 1;
                                              u8 R(Mark k, u8 b) => 2;
                                              void Bump<T>(this T self, u8 by) where T : IKind { }
                                              void Bump(Mark m, u8 v) { }
                                              enum Color { Red = 300, Blue = 301 }
                                              void Set(this Mark m, u16 v) { }
                                              void Set(Mark m, Color c) { }
                                              struct Actor { u8 x; void Move(u8 dx) { } }
                                              struct Enemy { u8 y; void Move(u8 dy) { } }
                                              struct Walker { Mark at; void Step(u8 dx) { } T Echo<T>(T v) => v; void Go() { Step(1); Echo(at); } }
                                              void Step(this Walker w, u8 dx, u8 dy) { }
                                              u8 Move(Actor a) => 1;
                                              union Either<T>(Rock, T);
                                              u8 Hold(Either<Lamp> e, u8 x) => 1;
                                              u8 Hold<T>(T v, T w) where T : IKind => 2;
                                              u8 Draw(Lamp l) => 1;
                                              u8 Draw<T>(T v) => 2;
                                              void Paint<Lamp>(ref Lamp x) { Draw(x); }
                                              u8 W(u8 v) => 1;
                                              u8 W(u16 v) => 2;
                                              u8 Widen(u16 v) => 1;
                                              u8 Widen(Mark m) => 2;
                                              u8 Only(Mark m) => 1;
                                              u8 Sort(IKind k, u8 n) => 1;
                                              u8 Sort(Rock r, u8 n) => 2;
                                              void Use(IKind k) { Q(k, 1); }
                                              void Main()
                                              {
                                                 Mark mark;
                                                 Lamp lamp;
                                                 Rock rock;
                                                 Actor actor;
                                                 u8 a = Q(mark, 1);
                                                 Q(lamp, 2);
                                                 Q(rock, 3);
                                                 R(mark);
                                                 Bump(mark, 1);
                                                 Set(mark, Color.Red);
                                                 Move(actor);
                                                 Move(actor, 2);
                                                 Hold(lamp, 1);
                                                 u8 small = 1;
                                                 W(small);
                                                 Widen(small);
                                                 Only(lamp);
                                                 Sort(mark, 1);
                                                 Sort(rock, 1);
                                              }
                                              """);
        var bound = Bound.Of(file);

        bound.FunctionAt(file, "Q(mark").Should().Equal(Bound.Span(file, "Q(Mark k"));
        bound.TypeAt(file, "Q(mark").Should().Be("u8");
        bound.FunctionAt(file, "Q(lamp").Should().Equal(Bound.Span(file, "Q<T>"));
        bound.TypeArgumentsAt(file, "Q(lamp").Should().Equal(("Lamp", Bound.Span(file, "Lamp : IKind")));
        bound.FunctionAt(file, "Q(rock").Should().BeEmpty();
        bound.TypeArgumentsAt(file, "Q(rock").Should().BeNull();
        bound.FunctionAt(file, "R(mark)").Should().Equal(Bound.Span(file, "R<T>"));
        bound.FunctionAt(file, "Bump(mark").Should().BeEmpty();
        bound.FunctionAt(file, "Set(mark").Should().BeEmpty();
        bound.FunctionAt(file, "Move(actor);").Should().Equal(Bound.Span(file, "Move(Actor a"));
        bound.FunctionAt(file, "Move(actor, 2)").Should().Equal(Bound.Span(file, "Move(u8 dx"));
        bound.DeclaredAt(bound.MemberAt(file, "Move(actor, 2)")).Should().Equal(Bound.Span(file, "Move(u8 dx"));
        bound.FunctionAt(file, "Hold(lamp").Should().Equal(Bound.Span(file, "Hold(Either"));
        bound.FunctionAt(file, "W(small)").Should().Equal(Bound.Span(file, "W(u8 v"));
        bound.FunctionAt(file, "Widen(small)").Should().Equal(Bound.Span(file, "Widen(u16"));
        bound.FunctionAt(file, "Step(1)").Should().Equal(Bound.Span(file, "Step(u8 dx"));
        bound.TypeArgumentsAt(file, "Echo(at)").Should().Equal(("Mark", Bound.Span(file, "Mark : IKind")));
        bound.FunctionAt(file, "Only(lamp)").Should().Equal(Bound.Span(file, "Only(Mark"));
        bound.FunctionAt(file, "Sort(mark").Should().Equal(Bound.Span(file, "Sort(IKind"));
        bound.FunctionAt(file, "Sort(rock").Should().Equal(Bound.Span(file, "Sort(Rock"));
        bound.FunctionAt(file, "Q(k, 1)").Should().Equal(Bound.Span(file, "Q<T>"));
        bound.FunctionAt(file, "Draw(x)").Should().Equal(Bound.Span(file, "Draw<T>"));
        bound.TypeArgumentsAt(file, "Draw(x)").Should().Equal(("Lamp", Bound.Span(file, "Lamp>(ref")));
    }

    // Two receiver functions that two namespaces write for one type make a call through a value of it ambiguous, whatever
    // its arguments; one written for another instantiation of the type is not one of them.
    [Fact]
    public void A_call_through_a_value_two_namespaces_write_a_member_for_names_none()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Plain { u8 v; }
                                              struct Coin { u8 v; }
                                              struct Box<T> { T v; }
                                              void First_Touch(this Plain p, u8 n) { }
                                              void Second_Touch(this Plain p) { }
                                              void First_Fill(this Box<Coin> b) { }
                                              void Second_Fill(this Box<Plain> b) { }
                                              void Main()
                                              {
                                                 Plain plain;
                                                 Box<Coin> coins;
                                                 plain.Touch(1);
                                                 coins.Fill();
                                              }
                                              """);
        var bound = Bound.Of(
            [file],
            [
                new(DeclarationKind.Function, "First_Touch", "", "Touch", "First"), new(DeclarationKind.Function, "Second_Touch", "", "Touch", "Second"),
                new(DeclarationKind.Function, "First_Fill", "", "Fill", "First"), new(DeclarationKind.Function, "Second_Fill", "", "Fill", "Second"),
            ]);

        bound.FunctionAt(file, "Touch(1)").Should().BeEmpty();
        bound.FunctionAt(file, "Fill();").Should().Equal(Bound.Span(file, "First_Fill"));
    }

    // A value of a generic's type parameter reaches the members of its constraints, not those of the generic that declares
    // the parameter (#2956).
    [Fact]
    public void A_value_of_a_type_parameter_reaches_its_constraints_members_not_its_generics()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IKind { void Tick(u8 n); }
                                              struct Pool<T> where T : IKind { T item; u8 n; void Tick() { item.Tick(3); } }
                                              """);
        var bound = Bound.Of(file);

        bound.DeclaredAt(bound.MemberAt(file, "Tick(3)")).Should().Equal(Bound.Span(file, "Tick(u8"));
    }

    // A call to an interface's member has the type the member declares, with a body or without, as Roslyn types an
    // invocation by its method's signature, so a call through its value names that type's member (#3167).
    [Fact]
    public void A_call_to_an_interface_requirement_has_the_type_it_declares()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Body { u8 x; }
                                              bool Live(this Body b) => b.x != 0;
                                              interface IThing
                                              {
                                                 ref Body Core();
                                                 Body Copy();
                                                 bool Alive() => Core().Live();
                                                 bool Alive2() => Copy().Live();
                                              }
                                              struct Rock : IThing { Body body; }
                                              ref Body Core(this Rock r) => ref r.body;
                                              Body Copy(this Rock r) => r.body;
                                              union Thing(Rock) : IThing;
                                              Thing thing;
                                              void Main() { bool a = thing.Copy().Live(); }
                                              """);
        var bound = Bound.Of(file);

        bound.TypeAt(file, "Core().Live").Should().Be("Body");
        bound.FunctionAt(file, "Live();\n   bool Alive2").Should().Equal(Bound.Span(file, "Live(this Body"));
        bound.FunctionAt(file, "Live();\n}").Should().Equal(Bound.Span(file, "Live(this Body"));
        bound.FunctionAt(file, "Live(); }").Should().Equal(Bound.Span(file, "Live(this Body"));
    }

    // A receiver function over a type parameter of its own is a member of each type that meets its constraints, beside
    // the type's own receiver functions, and of a type parameter's value after its constraints' interfaces, with those
    // they compose, as C# finds a constraint's member before an extension method (#2956).
    [Fact]
    public void A_receiver_template_is_a_member_of_each_type_that_meets_its_constraints()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IKind { u8 Kind(); }
                                              interface IBig : IKind { }
                                              struct Lamp : IKind { u8 v; }
                                              struct Rock { u8 v; }
                                              u8 Kind(this Lamp l) => 1;
                                              void Bump<T>(this T self, u8 by) where T : IKind { }
                                              u8 Kind<T>(this T self) where T : IKind => 2;
                                              void Hold<U>(ref U u) where U : IBig { u.Kind(); u.Bump(1); }
                                              void Main()
                                              {
                                                 Lamp lamp;
                                                 Rock rock;
                                                 lamp.Bump(1);
                                                 rock.Bump(1);
                                                 lamp.Kind();
                                              }
                                              """);
        var bound = Bound.Of(file);

        bound.DeclaredAt(bound.MemberAt(file, "Bump(1);\n   rock")).Should().Equal(Bound.Span(file, "Bump<T>"));
        bound.FunctionAt(file, "Bump(1);\n   rock").Should().Equal(Bound.Span(file, "Bump<T>"));
        bound.TypeArgumentsAt(file, "Bump(1);\n   rock").Should().Equal(("Lamp", Bound.Span(file, "Lamp : IKind")));
        bound.Binding.MemberOf(bound.NodeAt(file, Bound.Span(file, "Bump(1);\n   lamp").Start)!).Should().BeNull();
        bound.DeclaredAt(bound.MemberAt(file, "Kind();\n}")).Should().Equal(Bound.Span(file, "Kind(this Lamp"));
        bound.DeclaredAt(bound.MemberAt(file, "Kind(); u.Bump")).Should().Equal(Bound.Span(file, "Kind(); }"));
        bound.DeclaredAt(bound.MemberAt(file, "Bump(1); }")).Should().Equal(Bound.Span(file, "Bump<T>"));
        bound.TypeArgumentsAt(file, "Bump(1); }").Should().Equal(("U", Bound.Span(file, "U>(ref U u)")));
    }

    // A call in a generic function chooses in the caller's terms, and again under each substitution its callers give; a
    // [target] variant beside an overload naming no target is chosen on its target, the overload on every other; a tier
    // of the lookup through a value hides a later one only on the targets it keeps a member for.
    [Fact]
    public void A_call_chooses_per_substitution_and_per_target()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IKind { }
                                              struct Lamp : IKind { u8 v; }
                                              struct Other : IKind { u8 v; }
                                              u8 Draw(Lamp l) => 1;
                                              u8 Draw<T>(T v) where T : IKind => 2;
                                              void Tick<U>(ref U a) where U : IKind { Draw(a); }
                                              [target("gb")] u8 Show(Lamp l) => 1;
                                              u8 Show<T>(T v) where T : IKind => 2;
                                              struct Box { u8 v; [target("nes")] void Ping() { } }
                                              [target("gb")] void Ping(this Box b) { }
                                              void Main() { Lamp lamp; Show(lamp); Box box; box.Ping(); }
                                              """);
        var bound = Bound.Of(file);
        var tick = bound.Program.Functions.Single(function => function.Name == "Tick");
        Bound Under(string type) => bound with
        {
            Binding = bound.Binding.Under(new Dictionary<NameSymbol, ResolvedType>
            {
                [bound.Binding.TypeParametersOf(tick)[0]] = bound.Binding.TypeDeclaredBy(bound.Program.Aggregates.Single(structure => structure.Name == type)),
            }),
        };

        bound.FunctionAt(file, "Draw(a)").Should().Equal(Bound.Span(file, "Draw<T>"));
        bound.TypeArgumentsAt(file, "Draw(a)").Should().Equal(("U", Bound.Span(file, "U>(ref U a)")));
        Under("Lamp").FunctionAt(file, "Draw(a)").Should().Equal(Bound.Span(file, "Draw(Lamp"));
        Under("Other").FunctionAt(file, "Draw(a)").Should().Equal(Bound.Span(file, "Draw<T>"));
        Under("Other").TypeArgumentsAt(file, "Draw(a)").Should().Equal(("Other", Bound.Span(file, "Other : IKind")));
        bound.FunctionAt(file, "Show(lamp)").Should().Equal(Bound.Span(file, "Show(Lamp"), Bound.Span(file, "Show<T>"));
        bound.TypeArgumentsAt(file, "Show(lamp)").Should().BeNull();
        bound.TypeArgumentsAt(file, "Show(lamp)", "Show<T>").Should().Equal(("Lamp", Bound.Span(file, "Lamp : IKind")));
        bound.FunctionAt(file, "Ping();").Should().Equal(Bound.Span(file, "Ping() {"), Bound.Span(file, "Ping(this"));
        new[] { "gb", "nes", "sms" }.Select(target => bound.FunctionAt(file, "Show(lamp)", target)).Should().Equal(Bound.Span(file, "Show(Lamp"), Bound.Span(file, "Show<T>"), Bound.Span(file, "Show<T>"));
        new[] { "gb", "nes", "sms" }.Select(target => bound.FunctionAt(file, "Ping();", target)).Should().Equal(Bound.Span(file, "Ping(this"), Bound.Span(file, "Ping() {"), null);
    }

    // A call on an implicit receiver is chosen through the receiver's type for each target, as one through a value of it
    // is (#3183): a member the type writes for another target only leaves it the body it takes from an interface.
    [Fact]
    public void A_bare_call_on_a_receiver_is_chosen_through_the_receivers_type_for_each_target()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IWaiter { void Count(); void Hold() { Count(); } }
                                              struct Elsewhere : IWaiter { u8 n; void Count() { } void Wait() { Hold(); } [target("nes")] void Hold() { } }
                                              void Main() { Elsewhere e; e.Wait(); }
                                              """);
        var bound = Bound.Of(file);

        new[] { "gb", "nes" }.Select(target => bound.FunctionAt(file, "Hold(); }", target)).Should().Equal(Bound.Span(file, "Hold() { Count"), Bound.Span(file, "Hold() { } }"));
        bound.ReferencesOf(bound.SymbolAt(file, "Hold() { } }")).Should().BeEmpty();
    }

    // A function's body under a specialization's arguments is bound as specialization compiles it (#2961): a member of a
    // type parameter's value has its argument's field type, a call through a value of a type parameter runs the concrete
    // type's member with its type arguments, and a call through an interface-typed parameter, written M(x) or x.M(), is
    // looked up through that value.
    [Fact]
    public void A_body_under_a_specialization_is_bound_by_its_arguments()
    {
        var file = new SourceFile("game.rcs", """
                                              interface ICue { void Cue(); }
                                              struct Mute : ICue { u8 v; }
                                              struct Fader : ICue { Mute inner; }
                                              void Cue(this Mute m) { }
                                              void Cue(this Fader f) { }
                                              void Hold<U>(ref U u) where U : ICue { u.Cue(); }
                                              void Tick<T>(ref T x) where T : ICue { Hold(ref x.inner); x.inner.Cue(); }
                                              struct Bat { u8 hp; }
                                              interface IStep { void Step(); }
                                              struct Box<T, const N> : IStep { T items[N]; void Step() { } }
                                              void Run<T>(ref T a) where T : IStep { a.Step(); }
                                              const u8 Two = 2;
                                              void Main()
                                              {
                                                 Fader fader;
                                                 Tick(ref fader);
                                                 Box<Bat, 2> one;
                                                 Box<Bat, 0x02> two;
                                                 Box<Bat, Two> three;
                                                 Run(ref one);
                                                 Run(ref two);
                                                 Run(ref three);
                                              }
                                              """);
        var bound = Bound.Of(file);
        var mute = Bound.Span(file, "Mute : ICue");
        ResolvedType Declared(string name) => bound.Binding.TypeDeclaredBy(bound.Program.Aggregates.Single(structure => structure.Name == name));
        Bound Under(string function, ResolvedType argument) => bound with
        {
            Binding = bound.Binding.Under(new Dictionary<NameSymbol, ResolvedType>
            {
                [bound.Binding.TypeParametersOf(bound.Program.Functions.Single(declared => declared.Name == function))[0]] = argument,
            }),
        };

        var underFader = Under("Tick", Declared("Fader"));
        underFader.TypeArgumentsAt(file, "Hold(ref").Should().Equal(("Mute", mute));
        underFader.DeclaredAt(underFader.MemberAt(file, "Cue(); }\nstruct Bat")).Should().Equal(Bound.Span(file, "Cue(this Mute"));
        Under("Hold", Declared("Mute")).DeclaredAt(Under("Hold", Declared("Mute")).MemberAt(file, "Cue(); }\nvoid Tick")).Should().Equal(Bound.Span(file, "Cue(this Mute"));
        var box = bound.ResolvedAt(file, "one);")!;
        Under("Run", box).DeclaredAt(Under("Run", box).MemberAt(file, "Step(); }\nconst")).Should().Equal(Bound.Span(file, "Step() { }"));
        Under("Run", box).TypeArgumentsAt(file, "Step(); }\nconst").Should().Equal(("Bat", Bound.Span(file, "Bat {")), ("2", null));
        bound.ResolvedAt(file, "two);").Should().Be(box);
        bound.ResolvedAt(file, "three);").Should().Be(box);
    }

    // A call whose first value is of an interface or a type parameter is looked up through that value, however written,
    // as the language specializes it: under the value's type it runs that type's member, not a lone receiver function of
    // another type the call's name finds (#2961).
    [Theory]
    [InlineData("", "Fader", "Cue(this Fader")]
    [InlineData("struct Quiet : ICue { u8 hp; void Cue() { } }", "Quiet", "Cue() { }")]
    public void A_call_through_an_interface_value_is_looked_up_through_it(string other, string receiver, string implementation)
    {
        var file = new SourceFile("game.rcs", $$"""
                                              interface ICue { void Cue(); }
                                              struct Fader : ICue { u8 v; }
                                              void Cue(this Fader f) { }
                                              {{other}}
                                              inline void Bell(ICue cue) { Cue(cue); cue.Cue(); }
                                              void Ring<T>(ref T x) where T : ICue { Cue(x); }
                                              """);
        var bound = Bound.Of(file);
        var bell = bound.Program.Functions.Single(function => function.Name == "Bell");
        var type = bound.Binding.TypeDeclaredBy(bound.Program.Aggregates.Single(declared => declared.Name == receiver));
        var specialized = bound with
        {
            Binding = bound.Binding.Under(new Dictionary<NameSymbol, ResolvedType> { [bound.Binding.SymbolOf(bell.Parameters[0])!] = type }),
        };
        var requirement = Bound.Span(file, "Cue(); }\nstruct");

        foreach (var marker in new[] { "Cue(cue)", "Cue(); }\nvoid Ring" })
        {
            bound.FunctionAt(file, marker).Should().Equal(requirement);
            specialized.FunctionAt(file, marker).Should().Equal(Bound.Span(file, implementation));
        }

        bound.FunctionAt(file, "Cue(x)").Should().Equal(requirement);
        bound.ReferencesOf(bound.SymbolAt(file, "Cue(this Fader")).Should().BeEmpty();
    }

    // A document being written is looked up too: a call the text leaves unclosed names its member.
    [Fact]
    public void A_member_of_an_unfinished_call_on_a_value_is_named()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Vec { u8 x; }
                                              void Move(this Vec v, u8 dx) { }
                                              void Main()
                                              {
                                                 Vec v;
                                                 v.Move(1,
                                              """);
        var program = new RetroSharpParser().ParseRecovering(file).Program;
        var bound = new Bound(program, LanguageFrontend.Bind(program));

        bound.DeclaredAt(bound.MemberAt(file, "Move(1")).Should().Equal(Bound.Span(file, "Move(this"));
    }

    // A name after 'global::' is found in the global namespace, a program's top level when it has no namespaces, past a
    // nearer declaration of its name (#2966).
    [Fact]
    public void A_name_after_global_is_found_at_the_top_level_past_a_nearer_one()
    {
        var file = new SourceFile("game.rcs", """
                                              struct Player { u8 x; }
                                              const u8 K = 3;
                                              u8 Read() => K;
                                              u8 count;
                                              struct Box { const u8 K = 1; u8 count; u8 Get(global::Player one) { global::count = 2; return global::K + global::Read() + K; } }
                                              """);
        var bound = Bound.Of(file);

        bound.DeclaredAt(bound.SymbolAt(file, "global::K")).Should().Equal(Bound.Span(file, "K = 3"));
        bound.DeclaredAt(bound.SymbolAt(file, "global::Read")).Should().Equal(Bound.Span(file, "Read() => K"));
        bound.DeclaredAt(bound.SymbolAt(file, "global::Player")).Should().Equal(Bound.Span(file, "Player {"));
        bound.DeclaredAt(bound.SymbolAt(file, "global::count")).Should().Equal(Bound.Span(file, "count;"));
        bound.DeclaredAt(bound.SymbolAt(file, "K; }")).Should().Equal(Bound.Span(file, "K = 1"));
    }

    // Past a local, a parameter or a type parameter of its name, a name after global:: is an error until #2973: the
    // passes after the bind read the name as written.
    [Theory]
    [InlineData("u8 Get() { u8 K = 1; return global::K; }", "global::K", "local")]
    [InlineData("u8 Get(u8 K) { return global::K; }", "global::K", "parameter")]
    [InlineData("u8 Get<Player>(ref Player p) { global::Player q; return 0; }", "global::Player", "type parameter")]
    public void A_name_after_global_that_a_local_parameter_or_type_parameter_hides_is_an_error_at_it(string function, string name, string kind)
    {
        var file = new SourceFile("game.rcs", "struct Player { u8 x; }\nconst u8 K = 3;\n" + function);
        var program = new RetroSharpParser().Parse(file).Value;

        var binding = LanguageFrontend.Bind(program, whole: new WholeProgram([]));

        var error = binding.Errors.Should().ContainSingle().Subject;
        (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length)).Should().Be((DiagnosticCodes.GlobalNameHidden, name));
        error.Message.Should().Contain($"the {kind} ");
    }

    private const string Kinds = """
                                 interface IKind { }
                                 interface IBig : IKind { }
                                 struct Mark : IKind { u8 v; }
                                 struct Lamp : IKind { u8 v; }
                                 struct Rock { u8 v; }

                                 """;

    // A call whose build chooses no function among several, none applying or several tying, is an error of the bind, with
    // the message and at the node specialization and the static interfaces' lowering give it (#3093): a tie of templates,
    // a helper beside a member taking a receiver (#2765's generic helper too), receiver members alone; a candidate's
    // refused argument or shape, an interface helper's interface parameter first; several templates named; none named by
    // a broken constraint, a constant type argument, a count of type arguments, type arguments for no template, or
    // inference. A call in a template nothing instantiates is judged where it is written, and a tie of a target's variant
    // on that target's build. One candidate of a group, a helper beside a struct's method, has its shape judged (#2822).
    [Theory]
    [InlineData("void Bump<T>(T self, u8 v) where T : IKind { }\nvoid Bump<T>(this T self, u8 v) where T : IKind { }\nvoid Bump(this Mark m, u8 v) { }\nvoid Main() { Mark m; Bump(m, 1); }",
        DiagnosticCodes.GenericCall, "Bump(m, 1)", "Generic helper call 'Bump' is ambiguous between 2 applicable declarations.")]
    [InlineData("void Poke<T>(this T self, u8 by) where T : IKind { }\nvoid Poke<T>(this T self, u8 by, u8 n = 0) where T : IKind { }\nvoid Main() { Mark m; m.Poke(1); }",
        DiagnosticCodes.InterfaceReceiverCall, "m.Poke(1)", "A call of 'Poke' through a value is ambiguous between 2 receiver methods 'Poke' whose receiver types each take its value; rename one, or write their receiver types so that only one takes it.")]
    [InlineData("void Bump(this Mark m, u8 v) { }\nvoid Bump(Mark m, u8 v) { }\nvoid Main() { Mark m; Bump(m, 1); }",
        DiagnosticCodes.InterfaceReceiverCall, "Bump(m, 1)", "Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Mark.Bump'. Use receiver syntax to select the receiver method.")]
    [InlineData("void Sort(IKind k, u8 n) { }\nvoid Sort(this Mark m, u8 n) { }\nvoid Main() { Mark m; Sort(m, 1); }",
        DiagnosticCodes.InterfaceReceiverCall, "Sort(m, 1)", "Call 'Sort' is ambiguous between static interface helper 'Sort' and receiver method 'Mark.Sort'. Use receiver syntax to select the receiver method.")]
    [InlineData("type Spot = Mark;\nvoid Bump(this Spot m, u8 v) { }\nvoid Bump(Spot m, u8 v) { }\nvoid Main() { Spot m; Bump(m, 1); }",
        DiagnosticCodes.InterfaceReceiverCall, "Bump(m, 1)", "Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Mark.Bump'. Use receiver syntax to select the receiver method.")]
    [InlineData("struct Coin : IKind { u8 n; void Bump(u8 v) { n = v; } }\nvoid Bump<T>(T self, u8 v) where T : IKind { }\nvoid Main() { Coin c; u8 v = 1; Bump(c, v); }",
        DiagnosticCodes.InterfaceReceiverCall, "Bump(c, v)", "Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Coin.Bump'. Use receiver syntax to select the receiver method.")]
    [InlineData("struct Coin { u8 n; void Bump(u8 v) { n = v; } }\nvoid Bump(Coin c, u8 v) { }\nvoid Main() { Coin c; Bump(c, 1); }",
        DiagnosticCodes.InterfaceReceiverCall, "Bump(c, 1)", "Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Coin.Bump'. Use receiver syntax to select the receiver method.")]
    [InlineData("enum Color { Red = 300, Blue = 301 }\nvoid Set(this Mark m, u16 v) { }\nvoid Set(Mark m, Color c) { }\nvoid Main() { Mark m; Set(m, Color.Red); }",
        DiagnosticCodes.InterfaceReceiverCall, "Set(m, Color.Red)", "Call 'Set' is ambiguous between global helper 'Set' and receiver method 'Mark.Set'. Use receiver syntax to select the receiver method.")]
    [InlineData("void Bump(this Mark m, u8 v) { }\nvoid Bump(Mark m, u8 v) { }\nvoid Main() { Mark m; Lamp l; Bump(m, l); }",
        DiagnosticCodes.CallArgumentMismatch, "l", "Call 'Bump' does not match global helper 'Bump': parameter 'v' of type 'u8' does not take an argument of type 'Lamp'.")]
    [InlineData("void Bump(this Mark m, u8 v) { }\nvoid Bump(Mark m, u8 v, u8 w) { }\nvoid Main() { Mark m; Lamp l; Bump(m, l); }",
        DiagnosticCodes.CallArgumentMismatch, "Bump(m, l)", "Expected argument 3 for 'Bump' because parameter 'w' has no default value.")]
    [InlineData("u8 Hit(ref Mark m, u8 b) => b;\nu8 Hit<T>(T v, u8 n, u8 k) where T : IKind => n;\nvoid Main() { Mark m; u8 x = Hit(m, 1); }",
        DiagnosticCodes.FixedAggregateRefViolation, "m", "Helper 'Hit' parameter 'm' requires argument 'ref m'.")]
    [InlineData("[target(\"gb\")] void Set(ref Mark m) { }\n[target(\"nes\")] void Set(Mark m) { }\nvoid Unused() { Mark m; Set(m); }",
        DiagnosticCodes.FixedAggregateRefViolation, "m", "Helper 'Set' parameter 'm' requires argument 'ref m'.")]
    [InlineData("void Sort(IKind k, u8 n) { }\nvoid Sort(this Rock r, Lamp n) { }\nvoid Main() { Rock r; Sort(r, 1); }",
        DiagnosticCodes.StaticInterfaceSpecialization, "Sort(r, 1)", "Cannot specialize helper 'Sort': type 'Rock' does not implement interface 'IKind' for parameter 'k'.")]
    [InlineData("void Sort(IKind k, u8 n) { }\nvoid Sort(this u8 b, Lamp n) { }\nvoid Main() { u8 b = 1; Sort(b, 2); }",
        DiagnosticCodes.StaticInterfaceSpecialization, "Sort(b, 2)", "Cannot specialize helper 'Sort': argument for interface parameter 'k' has unresolved concrete aggregate type.")]
    [InlineData("u8 Twin<T>(T v, u8 n) where T : IKind => 1;\nu8 Twin<T>(T v, u8 n) where T : IBig => 2;\nvoid Main() { Mark m; Lamp l; u8 x = Twin(m, l); }",
        DiagnosticCodes.CallArgumentMismatch, "l", "Call 'Twin' does not match global helper 'Twin': parameter 'n' of type 'u8' does not take an argument of type 'Lamp'.")]
    [InlineData("void Poke<T>(this T self, u8 by) where T : IKind { }\nvoid Poke<T>(T self, Mark by, u8 n) where T : IBig { }\nvoid Main() { Mark m; Lamp l; Poke(m, l); }",
        DiagnosticCodes.CallArgumentMismatch, "l", "Call 'Poke' does not match receiver method 'Mark.Poke': parameter 'by' of type 'u8' does not take an argument of type 'Lamp'.")]
    [InlineData("u8 Twin<T>(T v, Mark n) where T : IKind => 1;\nu8 Twin<T>(T v, Lamp n, u8 k) where T : IKind => 2;\nvoid Main() { Mark m; Rock r; u8 x = Twin(m, r); }",
        DiagnosticCodes.CallArgumentMismatch, "Twin(m, r)", "Call 'Twin' does not match any of the 2 declarations of 'Twin'.")]
    [InlineData("void Poke<T>(this T self, Mark by) where T : IKind { }\nvoid Poke<T>(this T self, Lamp by, u8 n) where T : IKind { }\nvoid Main() { Mark m; Rock r; m.Poke(r); }",
        DiagnosticCodes.CallArgumentMismatch, "m.Poke(r)", "Call 'Poke' does not match any of the 2 declarations of 'Poke'.")]
    [InlineData("void Poke<T>(this T self, Mark by) where T : IKind { }\nvoid Poke<T>(this T self, Lamp by, u8 n) where T : IKind { }\nvoid Main() { Mark marks[2]; Rock r; marks[1].Poke(r); }",
        DiagnosticCodes.CallArgumentMismatch, "marks[1].Poke(r)", "Call 'Poke' does not match any of the 2 declarations of 'Poke'.")]
    [InlineData("void Poke<T>(this T self, Mark by) where T : IKind { }\nvoid Poke<T>(this T self, Lamp by, u8 n) where T : IKind { }\nvoid Main() { Mark m; Rock r; Poke(m, r); }",
        DiagnosticCodes.CallArgumentMismatch, "Poke(m, r)", "Call 'Poke' does not match any of the 2 declarations of 'Poke'.")]
    [InlineData("void Poke<T>(this Mark self, T kind) where T : IKind { }\nvoid Poke<T>(this Mark self, Lamp last, T kind) where T : IKind { }\nvoid Main() { Mark m; m.Poke(); }",
        DiagnosticCodes.GenericCall, "m.Poke()", "Cannot infer a complete generic type vector for receiver method 'm.Poke'.")]
    [InlineData("void Poke<T>(this Mark self, T kind) where T : IKind { }\nvoid Poke<T>(this Mark self, Lamp last, T kind) where T : IKind { }\nvoid Main() { Mark marks[2]; marks[1].Poke(); }",
        DiagnosticCodes.GenericCall, "marks[1].Poke()", "Cannot infer a complete generic type vector for receiver method 'Poke'.")]
    [InlineData("struct Coin : IKind { u8 n; void Go() { Poke(); } }\nvoid Poke<T>(this Coin self, T kind) where T : IKind { }\nvoid Poke<T>(this Coin self, Lamp last, T kind) where T : IKind { }\nvoid Main() { Coin c; c.Go(); }",
        DiagnosticCodes.GenericCall, "Poke()", "Cannot infer a complete generic type vector for receiver method 'Poke'.")]
    [InlineData("void Poke<T>(this Mark self, T kind) where T : IKind { }\nvoid Poke<T>(this Mark self, Lamp last, T kind) where T : IKind { }\nvoid Main() { Mark m; Poke(m); }",
        DiagnosticCodes.GenericCall, "Poke(m)", "Cannot infer a unique complete generic type vector for helper 'Poke' from its arguments; inference does not use the result type.")]
    [InlineData("u8 Q<T>(T k) where T : IKind => 1;\nu8 Q<T>(T k, u8 n = 1) where T : IBig => 2;\nvoid Main() { Rock r; u8 x = Q(r); }",
        DiagnosticCodes.GenericTypeArgument, "Q(r)", "Type argument 'Rock' for 'T' in helper 'Q' does not satisfy the full transitive constraint set: IKind.")]
    [InlineData("u8 Q<T>(T k) where T : IKind => 1;\nu8 Q<T>(T k, u8 n = 1) where T : IBig => 2;\nvoid Main() { u8 x = Q(5); }",
        DiagnosticCodes.GenericTypeArgument, "Q(5)", "Type argument 'u8' for 'T' in helper 'Q' must be a concrete closed struct or named closed union; scalar and open type arguments are unsupported.")]
    [InlineData("u8 Pick<T>(T v) where T : IKind => 1;\nu8 Pick<T>(T v, u8 n) where T : IKind => 2;\nvoid Main() { Mark m; u8 x = Pick<3>(m); }",
        DiagnosticCodes.GenericTypeArgument, "Pick<3>(m)", "Constant argument '3' cannot fill type parameter 'T' in helper 'Pick'; it expects a concrete closed struct or named closed union.")]
    [InlineData("u8 Pick<T>(T v) where T : IKind => 1;\nu8 Pick<T, U>(T v, U w) where T : IKind where U : IKind => 2;\nvoid Main() { Mark m; u8 x = Pick<Mark, Lamp, Rock>(m); }",
        DiagnosticCodes.GenericCall, "Pick<Mark, Lamp, Rock>(m)", "Explicit generic helper call 'Pick' supplies 3 type argument(s); the complete list must contain 1 or 2.")]
    [InlineData("void Poke<T>(this T self) where T : IKind { }\nvoid Poke<T>(this T self, u8 n) where T : IKind { }\nvoid Main() { Mark m; m.Poke<Mark, Lamp>(); }",
        DiagnosticCodes.GenericCall, "m.Poke<Mark, Lamp>()", "Cannot infer a complete generic type vector for receiver method 'm.Poke'.")]
    [InlineData("void Poke<T>(this T self) where T : IKind { }\nvoid Poke<T>(this T self, u8 n) where T : IKind { }\nvoid Main() { Mark marks[2]; marks[0].Poke<Mark, Lamp>(); }",
        DiagnosticCodes.GenericCall, "marks[0].Poke<Mark, Lamp>()", "Cannot infer a complete generic type vector for receiver method 'Poke'.")]
    [InlineData("T Make<T>() where T : IKind { T t; return t; }\nT Make<T>(u8 n) where T : IKind { T t; return t; }\nvoid Main() { Mark m = Make(); }",
        DiagnosticCodes.GenericCall, "Make()", "Cannot infer a unique complete generic type vector for helper 'Make' from its arguments; inference does not use the result type.")]
    [InlineData("u8 Twin<T>(T v) where T : IKind => 1;\nu8 Twin<T>(T v, u8 n = 0) where T : IKind => 2;\nvoid Never<U>(ref U a) where U : IKind { Mark m; u8 r = Twin(m); }",
        DiagnosticCodes.GenericCall, "Twin(m)", "Generic helper call 'Twin' is ambiguous between 2 applicable declarations.")]
    [InlineData("void Bump(this Mark m, u8 v) { }\nvoid Bump(Mark m, u8 v) { }\nvoid Main() { Mark m; Bump<Mark>(m, 1); }",
        DiagnosticCodes.GenericCall, "Bump<Mark>(m, 1)", "Generic helper 'Bump' is unknown; explicit type arguments require a generic declaration.")]
    [InlineData("u8 Twin<T>(T v, IKind k, u8 n) where T : IKind => 1;\nu8 Twin<T>(T v, IKind k, u8 n) where T : IBig => 2;\nvoid Main() { Mark m; Lamp l; u8 x = Twin(m, l, l); }",
        DiagnosticCodes.CallArgumentMismatch, "l", "Call 'Twin' does not match global helper 'Twin': parameter 'n' of type 'u8' does not take an argument of type 'Lamp'.")]
    [InlineData("interface IHas { pure u8 Kind(); }\nstruct Coin : IHas { u8 n; pure u8 Kind() => n; }\nstruct Gem : IHas { u8 n; pure u8 Kind() => n; }\nunion Thing(Coin, Gem) : IHas;\nu8 Kind(Thing t) => 1;\nvoid Main() { Coin c; Thing t = c; u8 x = Kind(t); }",
        DiagnosticCodes.InterfaceReceiverCall, "Kind(t)", "Call 'Kind' is ambiguous between global helper 'Kind' and receiver method 'Thing.Kind'. Use receiver syntax to select the receiver method.")]
    [InlineData("[target(\"gb\")] void Bump(Mark m, u8 v) { }\nvoid Bump(this Mark m, u8 v) { }\nvoid Main() { Mark m; Bump(m, 1); }",
        DiagnosticCodes.InterfaceReceiverCall, "Bump(m, 1)", "Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Mark.Bump'. Use receiver syntax to select the receiver method.")]
    [InlineData("struct Actor { u8 x; void Move(u8 dx) { } }\nstruct Enemy { u8 y; }\nvoid Move(Lamp l) { }\nvoid Main() { Enemy e; Move(e, 1); }",
        DiagnosticCodes.CallArgumentMismatch, "1", "Expected at most 1 argument(s) for 'Move', but got 2.")]
    [InlineData("struct Box<T> { T v; }\nvoid Bump(this Box<Mark> b, u8 a) { }\nvoid Bump(this Box<Lamp> b, u8 a, u8 c) { }\nvoid Main() { Box<Lamp> b; b.Bump(1, 2, 3); }",
        DiagnosticCodes.CallArgumentMismatch, "3", "Expected at most 2 argument(s) for 'Box.Bump', but got 3.")]
    [InlineData("struct Box<T> { T v; }\nvoid Bump<T>(this Box<T> b, u8 a) where T : IKind { }\nvoid Bump(this Box<Lamp> b, u8 a, u8 c) { }\nvoid Main() { Box<Mark> b; b.Bump(1, 2, 3); }",
        DiagnosticCodes.CallArgumentMismatch, "2", "Expected at most 1 argument(s) for 'Box.Bump', but got 3.")]
    public void A_call_no_candidate_takes_or_several_tie_is_an_error_at_its_node(string source, string code, string node, string message)
    {
        var (file, binding) = BoundWhole(Kinds + source, "gb");

        var error = binding.Errors.Should().ContainSingle().Subject;
        (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length), error.Message).Should().Be((code, node, message));
    }

    // The bind leaves to specialization a call that depends on a type parameter or on an interface value, whose type is
    // a parameter specialization closes per call, and one passing a value of no type the bind knows; and to the build a
    // tie or a refusal among candidates that hold one declaration twice (a name declared twice, a receiver's type through
    // an alias, bodies two interfaces give a type for one member), a call of a member an interface the value's type
    // conforms to requires and the type does not write, whose conformance the build judges, and a call that the build's
    // target does not compile
    // or whose build chooses (#3093). A call the bind judges and the declaration it names takes is no error either: one
    // of templates that differ in ref-ness, which overload choice tells apart, and one of a [target] variant, against the
    // variant of its build.
    [Theory]
    [InlineData("gb", "u8 Twin<T>(T v) where T : IKind => 1;\nu8 Twin<T>(T v, u8 n = 0) where T : IKind => 2;\nvoid Tick<U>(ref U a) where U : IKind { u8 r = Twin(a); }")]
    [InlineData("gb", "void Use(Mark m, u8 a) { }\nvoid Use<T>(T v) where T : IKind { }\nvoid F(IKind k) { Use(k, 1); }")]
    [InlineData("gb", "u8 Twin<T>(T v) where T : IKind => 1;\nu8 Twin<T>(T v, u8 n = 0) where T : IKind => 2;\nvoid Main() { u8 r = Twin(Peek()); }")]
    [InlineData("gb", "u8 W(u8 v) => 1;\nu8 W(u16 v) => 2;\nvoid Main() { u8 x = W(1); }")]
    [InlineData("gb", "u8 P<T>(ref T k) where T : IBig => 1;\nu8 P<T>(T k) where T : IKind => 2;\nvoid Main() { Mark m; u8 x = P(m); }")]
    [InlineData("gb", "[target(\"gb\")] void Set(ref Mark m) { }\n[target(\"nes\")] void Set(Mark m) { }\n[target(\"nes\")] void Go() { Mark m; Set(m); }")]
    [InlineData("nes", "[target(\"gb\")] void Set(ref Mark m) { }\n[target(\"nes\")] void Set(Mark m) { }\nvoid Main() { Mark m; Set(m); }")]
    [InlineData("gb", "[target(\"gb\")] void Bump(Mark m, u8 v) { }\nvoid Bump(this Mark m, u8 v) { }\n[target(\"nes\")] void Go() { Mark m; Bump(m, 1); }")]
    [InlineData("nes", "[target(\"gb\")] void Bump(Mark m, u8 v) { }\nvoid Bump(this Mark m, u8 v) { }\nvoid Main() { Mark m; Bump(m, 1); }")]
    [InlineData("gb", "void Bump(this Mark m, u8 a) { }\nvoid Bump(this Mark m, u16 a) { }\nvoid Main() { Mark m; m.Bump(1); }")]
    [InlineData("gb", "void Sort(IKind k, u8 n) { }\nvoid Sort(Mark k, u8 n, u8 o) { }\nvoid Main() { Rock r; Sort(r, 1); }")]
    [InlineData("gb", "void Bump(Mark m, u8 v) { }\nvoid Bump(Mark m, u8 v, u8 w) { }\nvoid Bump(this Mark m, u8 v) { }\nvoid Main() { Mark m; Bump(m, 1); }")]
    [InlineData("gb", "type Spot = Mark;\nvoid Bump(this Mark m, u8 a) { }\nvoid Bump(this Spot m, u16 a) { }\nvoid Main() { Mark m; m.Bump(1); }")]
    [InlineData("gb", "interface IRun { void Go(); }\nstruct Runner : IRun { u8 v; }\nvoid Main() { Runner r; r.Go(); }")]
    [InlineData("gb", "interface IA { void Spawn(u8 x) { } }\ninterface IB { void Spawn(u8 x) { } }\nstruct Walker : IA, IB { u8 v; }\nvoid Main() { Walker w; w.Spawn(1); }")]
    [InlineData("gb", "struct Box<T> { T v; }\nvoid Bump(this Box<Mark> b, u8 a) { }\nvoid Bump(this Box<Lamp> b, u8 a) { }\nvoid Main() { Box<Lamp> b; Lamp l; b.Bump(l); }")]
    [InlineData("gb", "u8 Twin<T>(Mark v) => 1;\nu8 Twin<T>(Mark v, u8 n = 0) => 2;\nvoid Tick<U>() { Mark m; u8 r = Twin<U>(m); }")]
    public void A_call_the_bind_leaves_to_specialization_or_the_build_is_no_bind_error(string target, string source)
    {
        BoundWhole(Kinds + source, target).Binding.Errors.Should().BeEmpty();
    }

    // A generic type a [target] variant writes is judged in the build of its own target alone, as the variant's calls
    // are: a constant argument out of range there does not fail the build of another target, which drops it (#2961).
    [Theory]
    [InlineData("gb", 0)]
    [InlineData("nes", 1)]
    public void A_type_a_variant_of_another_target_writes_is_judged_in_its_own_build(string target, int errors)
    {
        BoundWhole("struct Box<const N> { u8 v; }\n[target(\"nes\")] void Wide() { Box<0> b; }", target).Binding.Errors.Should().HaveCount(errors);
    }

    // A receiver function written for one instance of a generic type takes a value of that instance alone, as the build
    // looks it up by its receiver's type, arguments included (#3093): a call through another instance names none, not
    // the one candidate the type's receiver functions give. One written for a type the value converts to, a union of the
    // value's type, still takes it.
    [Fact]
    public void A_receiver_function_for_an_instance_of_a_generic_type_takes_values_of_that_instance()
    {
        var file = new SourceFile("game.rcs", Kinds + """
                                                      struct Box<T> { T v; }
                                                      struct Coin { u8 n; }
                                                      struct Gem { u8 n; }
                                                      union Thing(Coin, Gem);
                                                      void Bump(this Box<Mark> b, u8 a) { }
                                                      void Poke(this Thing t) { }
                                                      void Hit<T>(this Box<T> b) where T : IKind { }
                                                      void Main() { Box<Mark> m; m.Bump(1); Box<Lamp> l; l.Bump(2); Coin c; Poke(c); l.Hit(); }
                                                      """);
        var bound = Bound.Of(file);

        bound.FunctionAt(file, "Bump(1)").Should().Equal(Bound.Span(file, "Bump(this"));
        bound.FunctionAt(file, "Bump(2)").Should().BeEmpty();
        bound.FunctionAt(file, "Poke(c)").Should().Equal(Bound.Span(file, "Poke(this"));
        bound.FunctionAt(file, "Hit()").Should().Equal(Bound.Span(file, "Hit<T>"));
    }

    // The value converts to the receiver's union. The result then chooses an overload in the next call,
    // even when a different target takes the first call by a different signature.
    [Theory]
    [InlineData("u8", "")]
    [InlineData("i16", "")]
    [InlineData("i16", "u8 Zig(this Lamp l, u8 x) => 3;")]
    public void A_receiver_conversion_chooses_among_the_builds_functions(string otherType, string other)
    {
        var file = new SourceFile("game.rcs", $$"""
            struct Hero { u8 hp; }
            struct Lamp { u8 x; }
            union Either(Hero, Lamp);
            [target("gb")] u8 Zig(this Either u, u8 x) => 1;
            [target("nes")] u8 Zig(this Either u, {{otherType}} x) => 2;
            {{other}}
            void Inspect<T>(T hero, u8 x) { }
            void Inspect<T>(T hero, i16 x) { }
            void Main() { Hero h; let z = Zig(h, 1); Inspect(h, z); }
            """);
        var bound = Bound.Of(file);

        bound.FunctionAt(file, "Zig(h, 1)", "gb").Should().Be(Bound.Span(file, "Zig(this Either"));
        bound.FunctionAt(file, "Zig(h, 1)", "nes").Should().Be(Bound.Span(file, "Zig(this Either", occurrence: 1));
        bound.ReferencesOf(bound.SymbolAt(file, "Inspect<T>(T hero, u8")).Should().Equal(Bound.Span(file, "Inspect(h, z)"));
    }

    // Members of one name that several interfaces a union conforms to declare are one member, which the first in
    // conformance order stands for when none writes a body: a call through the union names it.
    [Fact]
    public void A_requirement_two_interfaces_of_a_union_declare_is_one_member()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IA { pure u8 Kind(); }
                                              interface IB { pure u8 Kind(); }
                                              interface IAB : IA, IB { }
                                              struct Coin : IAB { u8 n; pure u8 Kind() => n; }
                                              struct Gem : IAB { u8 n; pure u8 Kind() => n; }
                                              union Thing(Coin, Gem) : IAB;
                                              void Main() { Coin c; Thing t = c; u8 x = t.Kind() + 0; }
                                              """);
        var bound = Bound.Of(file);

        bound.DeclaredAt(bound.MemberAt(file, "Kind() + 0")).Should().Equal(Bound.Span(file, "Kind(); }"));
    }

    // Members of one name that composition merges are one member, which the declaration that writes its body stands
    // for: a call through a type that takes the body, through the interface and on the receiver of the interface's own
    // body names that declaration alike.
    [Fact]
    public void A_merged_member_is_the_declaration_that_writes_its_body_wherever_it_is_called()
    {
        var file = new SourceFile("game.rcs", """
                                              interface IValue { u8 Read() => 1; }
                                              interface IE : IValue { u8 Read(); u8 Twice() => Read() + 0; }
                                              struct A : IE { u8 a; }
                                              u8 Get(IE e) => e.Read() + 1;
                                              void Main() { A a; u8 r = a.Read() + 2; }
                                              """);
        var bound = Bound.Of(file);

        var body = Bound.Span(file, "Read() =>");
        new[] { "Read() + 0", "Read() + 1", "Read() + 2" }.SelectMany(call => bound.FunctionAt(file, call)).Should().Equal(body, body, body);
    }

    // Receiver functions two namespaces write for the value's type make a call through it ambiguous, each named after
    // its namespace.
    [Fact]
    public void Receiver_functions_two_namespaces_write_for_a_type_tie_through_its_value()
    {
        var file = new SourceFile("game.rcs", Kinds + """
                                                      void First_Touch(this Mark m, u8 n) { }
                                                      void Second_Touch(this Mark m, u8 n) { }
                                                      void Main() { Mark m; m.Touch(1); }
                                                      """);
        var program = new RetroSharpParser().Parse(file).Value.With(declarations:
        [
            new(DeclarationKind.Function, "First_Touch", "", "Touch", "First"), new(DeclarationKind.Function, "Second_Touch", "", "Touch", "Second"),
        ]);

        var binding = LanguageFrontend.Bind(program, new WholeProgram([]) { Target = "gb" });

        var error = binding.Errors.Should().ContainSingle().Subject;
        (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length), error.Message).Should().Be((DiagnosticCodes.InterfaceReceiverCall, "m.Touch(1)",
            "A call of 'Touch' through a value is ambiguous between receiver methods 'First.Touch' and 'Second.Touch'; call the one you mean directly, as First.Touch(...)."));
    }

    // The bind judges every member call of the whole program, wherever it is written and whatever its receiver, as
    // Roslyn's binder judges every invocation (#3535): one that names no method is its one error, at the call, with the
    // receiver as written.
    [Theory]
    [InlineData("void Main() { u8 n = 3; let a = n + 1; u8 l = a.Low(); }", "a.Low()", "a.Low")]
    [InlineData("struct S { u8 a; } void Main() { S slots[2]; u8 i = 1; ref S e = ref slots[i]; e.Missing(); }", "e.Missing()", "e.Missing")]
    [InlineData("struct P { u8 x; } static class Shared { static P p; } void Main() { Shared.p.Missing(); }", "Shared.p.Missing()", "Shared.p.Missing")]
    [InlineData("static class Shared { static u8 slots[3]; } void Main() { u8 lo = Shared.slots[1].Low(); }", "Shared.slots[1].Low()", "Shared.slots[1].Low")]
    [InlineData("const u8 T[] = [1, 2, 3]; void Main() { u8 a = 1; u8 lo = T[a].Low(); }", "T[a].Low()", "T[a].Low")]
    [InlineData("struct P { u8 x; } P Make() { P p; return p; } void Main() { Make().Missing(); }", "Make().Missing()", "Make().Missing")]
    [InlineData("struct Mark { u8 n; } type Alias = Mark; void Main() { Alias a; a.Missing(); }", "a.Missing()", "a.Missing")]
    [InlineData("struct A { u8 x; } struct B { u8 y; } union U(A, B); void Main() { U value; switch (value) { case A playing { playing.Missing(); } case B b { } } }", "playing.Missing()", "playing.Missing")]
    [InlineData("struct A { u8 x; } struct B { u8 y; } union U(A, B); void Main() { A first; first.Missing(); }", "first.Missing()", "first.Missing")]
    [InlineData("static class Mark { static u8 Make() => 1; } void Main() { u8 v = Mark.Missing(); }", "Mark.Missing()", "Mark.Missing")]
    [InlineData("struct P { u8 x; } void Main() { u8 v = P.Missing(); }", "P.Missing()", "P.Missing")]
    [InlineData("enum Dir { Up, Down } void Main() { u8 v = Dir.Missing(); }", "Dir.Missing()", "Dir.Missing")]
    [InlineData("static class Mark { static u8 Make() => 1; } type Alias = Mark; void Main() { u8 v = Alias.Missing(); }", "Alias.Missing()", "Alias.Missing")]
    [InlineData("struct Mark { u8 n; } type Alias = Mark; void Main() { u8 v = Alias.Missing(); }", "Alias.Missing()", "Alias.Missing")]
    [InlineData("interface IKind { pure u8 Kind(); } void Main() { u8 v = IKind.Missing(); }", "IKind.Missing()", "IKind.Missing")]
    [InlineData("interface IKind { pure u8 Kind(); } u8 Use<T>(T k) where T : IKind => T.Missing(); void Main() { }", "T.Missing()", "T.Missing")]
    [InlineData("static class Mark { static u8 Make() => 1; static u8 Twice = Mark.Missing(); } void Main() { u8 v = Mark.Twice; }", "Mark.Missing()", "Mark.Missing")]
    [InlineData("static class Mark { static u8 Make() => 1; } void F(u8 v = Mark.Missing()) { } void Main() { F(); }", "Mark.Missing()", "Mark.Missing")]
    [InlineData("static class Mark { static u8 Make() => 1; } u8 level = Mark.Missing(); void Main() { }", "Mark.Missing()", "Mark.Missing")]
    [InlineData("struct K { u8 x; } K k; u8 level = k.Missing(); void Main() { }", "k.Missing()", "k.Missing")]
    [InlineData("struct S { u8 a; } void Main() { S s; s.Missing<u8>(); }", "s.Missing<u8>()", "s.Missing")]
    [InlineData("struct Mark { u8 n; } struct Lamp { u8 n; } struct Rock { u8 n; } struct Box<T> { T v; } void Bump(this Box<Mark> b, u8 a) { } void Bump(this Box<Lamp> b, u8 a) { } void Main() { Box<Rock> b; b.Bump(1); }", "b.Bump(1)", "b.Bump")]
    public void A_member_call_that_names_no_method_is_one_bind_error_at_the_call(string source, string located, string member)
    {
        var (file, binding) = BoundWhole(source, "gb");

        binding.Errors.Select(error => (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length), error.Message))
            .Should().Equal((DiagnosticCodes.UnresolvedStaticCall, located, $"Unknown static or receiver method '{member}'."));
    }

    // A static call through an alias of a type, alias after alias, names the type's static method, as one through the
    // type does, and through an alias of a closed generic struct takes the alias's type arguments for the type's (#3535).
    [Fact]
    public void A_static_call_through_an_alias_names_the_static_method_of_its_class()
    {
        var file = new SourceFile("game.rcs", """
                                              static class Mark { static u8 Make() => 1; }
                                              struct Rock { u8 a; }
                                              struct Box<T> { T v; static u8 Pack() => 2; }
                                              type Alias = Mark;
                                              type Again = Alias;
                                              type Rocks = Box<Rock>;
                                              void Main() { u8 v = Alias.Make(); u8 w = Again.Make(); u8 p = Rocks.Pack(); }
                                              """);

        var bound = Bound.Of([file], whole: new WholeProgram([]) { Target = "gb" });

        new[] { "Make(); u8 w", "Make(); u8 p" }.SelectMany(call => bound.FunctionAt(file, call)).Should().Equal(Bound.Span(file, "Make() =>"), Bound.Span(file, "Make() =>"));
        bound.FunctionAt(file, "Pack(); }").Should().Equal(Bound.Span(file, "Pack() =>"));
        bound.TypeArgumentsAt(file, "Pack(); }").Should().Equal(("Rock", Bound.Span(file, "Rock { u8")));
    }

    // A call through a value names a member of the value's type alone: a function that takes the value first without
    // 'this', a receiver function of the integer type that stores an enum, an enum's of that integer, a method of another
    // type of the name, whatever its parameters, a ref one included, are none, in each receiver syntax.
    [Theory]
    [InlineData("S one; one.Run();", "one.Run()", "one.Run")]
    [InlineData("S arr[2]; u8 i = 0; arr[i].Run();", "arr[i].Run()", "arr[i].Run")]
    [InlineData("Wide w = Wide.B; u16 r = w.Twice();", "w.Twice()", "w.Twice")]
    [InlineData("Wide ws[2]; u8 i = 1; u16 r = ws[i].Twice();", "ws[i].Twice()", "ws[i].Twice")]
    [InlineData("u16 v = 1; v.Raise();", "v.Raise()", "v.Raise")]
    [InlineData("u8 pool; pool.Despawn();", "pool.Despawn()", "pool.Despawn")]
    [InlineData("Enemy enemy; i16 v = enemy.Value();", "enemy.Value()", "enemy.Value")]
    [InlineData("Enemy enemy; State state; enemy.Fill(ref state);", "enemy.Fill(ref state)", "enemy.Fill")]
    public void A_call_through_a_value_names_only_a_member_of_its_type(string body, string located, string member)
    {
        var (file, binding) = BoundWhole($$"""
                                           struct S { u8 a; }
                                           struct Other { u8 b; void Run() { b = 1; } void Despawn() { } }
                                           void Run(S s) { }
                                           enum Wide { A = 0, B = 300 }
                                           u16 Twice(this u16 v) => v + v;
                                           void Raise(this Wide w) { }
                                           struct State { u8 value; }
                                           struct Hero { pure i16 Value() => 1; void Fill(ref State state) { state.value = 1; } }
                                           struct Enemy { u8 hp; }
                                           void Main() { {{body}} }
                                           """, "gb");

        binding.Errors.Select(error => (error.Code, file.Text.Substring(error.Location.Start, error.Location.Length), error.Message))
            .Should().Equal((DiagnosticCodes.UnresolvedStaticCall, located, $"Unknown static or receiver method '{member}'."));
    }

    // The whole program built for the target, with 'Peek' a function the pipeline declares later, which the bind types
    // as nothing.
    private static (SourceFile File, NameBinding Binding) BoundWhole(string source, string target)
    {
        var file = new SourceFile("game.rcs", source);
        var program = new RetroSharpParser().Parse(file).Value;
        return (file, LanguageFrontend.Bind(program, new WholeProgram(["Peek"]) { Target = target }));
    }

    private sealed record Bound(ProgramSyntax Program, NameBinding Binding)
    {
        // The member the node at the marker reaches through a value.
        public NameSymbol MemberAt(SourceFile file, string marker) =>
            Binding.MemberOf(NodeAt(file, Span(file, marker).Start)!)!;

        public static Bound Of(SourceFile file) => Of([file]);

        public static Bound Of(
            IReadOnlyList<SourceFile> files,
            IReadOnlyList<DeclarationSymbol>? declared = null,
            WholeProgram? whole = null)
        {
            var parser = new RetroSharpParser();
            var parsed = parser.Parse(files.Select(file => parser.Read(file)).ToArray()).Value;
            var program = declared is null ? parsed : parsed.With(declarations: declared);
            var binding = LanguageFrontend.Bind(program, whole);
            binding.Errors.Should().BeEmpty();
            return new Bound(program, binding);
        }

        // The span of the first name in the text that starts at the given occurrence of a marker.
        public static SourceSpan Span(SourceFile file, string marker, int? length = null, int occurrence = 0)
        {
            var start = -1;
            for (var i = 0; i <= occurrence; i++)
            {
                start = file.Text.IndexOf(marker, start + 1, StringComparison.Ordinal);
            }

            return new SourceSpan(file, start, length ?? marker.TakeWhile(c => c == '_' || char.IsLetterOrDigit(c)).Count());
        }

        public NameSymbol SymbolAt(SourceFile file, string marker) =>
            Binding.SymbolOf(NodeAt(file, Span(file, marker).Start)!)!;

        // The type of the smallest expression at the start of the marker.
        public string? TypeAt(SourceFile file, string marker) => ResolvedAt(file, marker)?.Name;

        public NameSymbol? TypeSymbolAt(SourceFile file, string marker) => ResolvedAt(file, marker)?.Symbol;

        // The type a receiver function's 'this' parameter is written with.
        public NameSymbol? ReceiverTypeOf(string function) =>
            Binding.TypeOf(Program.Functions.Single(declared => declared.Name == function).Parameters[0].WrittenType!)?.Symbol;

        // Each type argument the one declaration the call at the marker names gives it: its name and where its symbol is
        // declared, null for none; null where the call names none or several.
        public IEnumerable<(string Name, SourceSpan? Declared)>? TypeArgumentsAt(SourceFile file, string marker)
        {
            var call = NodeAt(file, Span(file, marker).Start)!;
            return Binding.FunctionOf(call) is [var one] ? Named(Binding.TypeArgumentsOf(call, one)) : null;
        }

        // Those the call at the marker gives the declaration it names whose name is at the other marker.
        public IEnumerable<(string Name, SourceSpan? Declared)>? TypeArgumentsAt(SourceFile file, string marker, string declaration)
        {
            var call = NodeAt(file, Span(file, marker).Start)!;
            return Named(Binding.TypeArgumentsOf(call, Binding.FunctionOf(call).Single(chosen => chosen.NameSpan == Span(file, declaration))));
        }

        private static IEnumerable<(string Name, SourceSpan? Declared)>? Named(IReadOnlyList<ResolvedType>? arguments) =>
            arguments?.Select(argument => (argument.Name, argument.Symbol?.Declarations.Select(declaration => (SourceSpan?)declaration.Name).FirstOrDefault()));

        // Where each declaration the call at the marker names on its targets writes its name.
        public IEnumerable<SourceSpan> FunctionAt(SourceFile file, string marker) =>
            Binding.FunctionOf(NodeAt(file, Span(file, marker).Start)!).Select(declaration => declaration.NameSpan);

        // Where the declaration the call at the marker names in a build for the target writes its name.
        public SourceSpan? FunctionAt(SourceFile file, string marker, string target) =>
            Binding.FunctionOf(NodeAt(file, Span(file, marker).Start)!, target)?.NameSpan;

        public ResolvedType? ResolvedAt(SourceFile file, string marker) =>
            Binding.TypeOf((ExpressionSyntax)NodeAt(file, Span(file, marker).Start)!);

        public IEnumerable<SourceSpan> DeclaredAt(NameSymbol symbol) => symbol.Declarations.Select(declaration => declaration.Name);

        // Where each reference writes the name: a node's name, or an identifier itself.
        public IEnumerable<SourceSpan> ReferencesOf(NameSymbol symbol) =>
            Binding.References.Where(reference => ReferenceEquals(reference.Value, symbol))
                .Select(reference => reference.Key.NameSpan.Document is null ? reference.Key.Span : reference.Key.NameSpan);

        // The innermost node the file writes at the position.
        public Syntax? NodeAt(SourceFile file, int position) => Program.NodesAt(file, position).LastOrDefault();
    }
}
