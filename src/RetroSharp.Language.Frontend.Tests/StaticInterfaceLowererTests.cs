using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.TestSupport;

namespace RetroSharp.Language.Frontend.Tests;

public class StaticInterfaceLowererTests
{
    [Fact]
    public void Instance_method_calls_through_nested_fields_resolve_without_overriding_local_shadowing()
    {
        var lowered = Lower(
            """
            struct Counter { i16 value; void Increment() { value += 1; } }
            struct State { Counter counter; }
            static class Utility { static void Run() { } }
            struct Container
            {
                State state;
                void Step()
                {
                    state.counter.Increment();
                    Utility.Run();
                    State state;
                    state.counter.Increment();
                }
            }
            void Main() { Container container; container.Step(); }
            """);
        var step = lowered.Functions.Single(function => function.Parameters.FirstOrDefault() is { IsReceiver: true, Type: "Container" });
        var calls = CallsIn(step.Block).ToArray();
        calls.Should().HaveCount(3);
        calls[0].Name.Should().Be(calls[2].Name);
        calls[1].Parameters.Should().BeEmpty();
        var field = calls[0].Parameters.First().Should().BeOfType<MemberAccessSyntax>().Which;
        field.Target.Should().BeOfType<MemberAccessSyntax>();
        var local = calls[2].Parameters.First().Should().BeOfType<MemberAccessSyntax>().Which;
        local.Target.Should().BeOfType<IdentifierSyntax>().Which.Identifier.Should().Be("state");
    }

    [Fact]
    public void A_method_called_on_an_array_element_resolves_to_the_element_type_not_the_enclosing_class()
    {
        var lowered = Lower(
            """
            struct Walker { i16 x; void Update(i16 step) { x += step; } }
            struct Squad
            {
                Walker walkers[2];
                Walker first;
                void Update()
                {
                    for (u8 i in 0..countof(walkers)) { walkers[i].Update(1); }
                    first.Update(2);
                }
            }
            void Main() { Squad squad; squad.Update(); }
            """);
        string ReceiverName(string type) => lowered.Functions
            .Single(function => function.Parameters.FirstOrDefault() is { IsReceiver: true } receiver && receiver.Type == type)
            .Name;
        var squadUpdate = lowered.Functions.Single(function => function.Name == ReceiverName("Squad"));

        var calls = CallsIn(squadUpdate.Block).ToArray();

        calls.Select(call => call.Name).Should().Equal(ReceiverName("Walker"), ReceiverName("Walker"));
        var element = calls[0].Parameters.First().Should().BeOfType<IndexExpressionSyntax>().Which;
        element.BaseIdentifier.Should().Be("Squad::this.walkers");
        calls[0].Parameters.Should().HaveCount(2);
    }

    // An element's method takes what the method of a named receiver takes: a byte for a word parameter.
    [Theory]
    [InlineData("walkers[i].Update(v);")]
    [InlineData("walkers[i].Update(Player.Step);")]
    public void A_method_called_on_an_array_element_takes_an_argument_that_converts_to_its_parameter(string call)
    {
        var lowered = Lower(
            $$"""
              static class Player { const u8 Step = 5; }
              struct Walker { i16 x; void Update(i16 step) { x += step; } }
              void Main() { Walker walkers[2]; Walker first; u8 i = 1; u8 v = 3; {{call}} first.Update(v); }
              """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToArray();

        calls[0].Name.Should().Be(calls[1].Name);
    }

    // A call that names its receiver first takes what the method of a named receiver takes, a constant or local byte
    // for a word parameter, as 'w.Move(v)' does.
    [Theory]
    [InlineData("Move(w, Speed.Max);")]
    [InlineData("Move(w, Pace);")]
    [InlineData("Move(w, v);")]
    public void A_receiver_method_called_as_a_function_takes_an_argument_that_converts_to_its_parameter(string call)
    {
        var lowered = Lower(
            $$"""
              const u8 Pace = 3;
              static class Speed { const u8 Max = 3; }
              struct Walker { i16 x; }
              void Move(this Walker w, i16 step) { }
              void Main() { Walker w; u8 v = 3; {{call}} w.Move(v); }
              """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToArray();

        calls[0].Name.Should().Be(calls[1].Name);
    }

    // Every form of call refuses an argument its receiver method's parameter does not take, a struct for a word, a byte
    // for a struct or another struct for a ref parameter; receiver syntax does so beside a global function that would
    // take it.
    private const string GlobalUpdate = "void Update(Walker walker, Other step) { }";
    private const string GlobalPick = "void Pick(Walker walker, u8 p, Mark kind) { }";

    [Theory]
    [InlineData("Update", "step", "o", "i16", "Other", "walkers[i].Update(o);")]
    [InlineData("Update", "step", "o", "i16", "Other", "first.Update(o);")]
    [InlineData("Update", "step", "o", "i16", "Other", "Update(walkers[i], o);")]
    [InlineData("Update", "step", "o", "i16", "Other", "", "Update(o);")]
    [InlineData("Take", "other", "v", "Other", "u8", "first.Take(v);")]
    [InlineData("Take", "other", "v", "Other", "u8", "walkers[i].Take(v);")]
    [InlineData("Take", "other", "v", "Other", "u8", "Take(first, v);")]
    [InlineData("Update", "step", "o", "i16", "Other", "first.Update(o);", "", GlobalUpdate)]
    [InlineData("Update", "step", "o", "i16", "Other", "walkers[i].Update(o);", "", GlobalUpdate)]
    [InlineData("Set", "p", "v", "Other", "u8", "first.Set(v, k);")]
    [InlineData("Set", "p", "v", "Other", "u8", "walkers[i].Set(v, k);")]
    [InlineData("Place", "p", "v", "Other", "u8", "Place(first, v, k);")]
    [InlineData("Copy", "other", "ref first", "Other", "Walker", "first.Copy(ref first);")]
    [InlineData("Pick", "p", "v", "Other", "u8", "first.Pick(v, k);")]
    [InlineData("Pick", "p", "v", "Other", "u8", "walkers[i].Pick(v, k);")]
    [InlineData("Pick", "p", "x", "Other", "i16", "", "Pick(x, mark);")]
    [InlineData("Choose", "p", "v", "Other", "u8", "Choose(first, v, k);")]
    [InlineData("Pick", "p", "v", "Other", "u8", "first.Pick(v, k);", "", GlobalPick)]
    [InlineData("Pick", "p", "v", "Other", "u8", "walkers[i].Pick(v, k);", "", GlobalPick)]
    public void A_receiver_method_refuses_an_argument_that_does_not_convert(string method, string parameter, string argument, string parameterType, string argumentType, string inMain, string inWalker = "", string global = "")
    {
        var source = $$"""
                       struct Other { u8 a; }
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       struct Walker
                       {
                           i16 x;
                           Mark mark;
                           void Update(i16 step) { x += step; }
                           void Take(Other other) { x = other.a; }
                           void Set(Other p, IKind kind) { x = p.a; }
                           void Pick<T>(Other p, T kind) where T : IKind { x = p.a; }
                           void Copy(ref Other other) { x = other.a; }
                           void Push(Other o) { {{inWalker}} }
                       }
                       void Place(this Walker walker, Other p, IKind kind) { walker.x = p.a; }
                       void Choose<T>(this Walker walker, Other p, T kind) where T : IKind { walker.x = p.a; }
                       struct Lamp { u8 n; void Pick(u8 p) { n = p; } }
                       {{global}}
                       void Main() { Walker walkers[2]; Walker first; Other o; Mark k; u8 i = 1; u8 v = 3; {{inMain}} first.Push(o); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.CallArgumentMismatch, source, argument);

        error.Message.Should().Be($"Call '{method}' does not match receiver method 'Walker.{method}': parameter '{parameter}' of type '{parameterType}' does not take an argument of type '{argumentType}'.");
    }

    // A call to a function without a receiver, generic or not, refuses an argument its parameter does not take by the
    // same rule as a receiver method, at that argument: a struct for a byte, a byte for a struct, a named argument, a
    // static method, a static interface helper's concrete parameter, a generic helper whose type arguments are
    // inferred or given (an argument passed by ref against its parameter is reported as such first), a pointer to
    // another type, and a value, an element or a field passed by ref; a call none of a generic helper's declarations
    // takes is reported against all of them.
    [Theory]
    [InlineData("u8 r = Twice(o);", "o", "Call 'Twice' does not match global helper 'Twice': parameter 'x' of type 'u8' does not take an argument of type 'Other'.")]
    [InlineData("u8 r = Read(v);", "v", "Call 'Read' does not match global helper 'Read': parameter 'o' of type 'Other' does not take an argument of type 'u8'.")]
    [InlineData("u8 r = Read(o: v);", "v", "Call 'Read' does not match global helper 'Read': parameter 'o' of type 'Other' does not take an argument of type 'u8'.")]
    [InlineData("u8 r = Geometry.Half(o);", "o", "Call 'Geometry.Half' does not match static method 'Geometry.Half': parameter 'x' of type 'u8' does not take an argument of type 'Other'.")]
    [InlineData("u8 r = Judge(k, v);", "v", "Call 'Judge' does not match static interface helper 'Judge': parameter 'o' of type 'Other' does not take an argument of type 'u8'.")]
    [InlineData("u8 r = Pair(k, v);", "v", "Call 'Pair' does not match global helper 'Pair': parameter 'o' of type 'Other' does not take an argument of type 'u8'.")]
    [InlineData("u8 r = Pair<Mark>(k, v);", "v", "Call 'Pair' does not match global helper 'Pair': parameter 'o' of type 'Other' does not take an argument of type 'u8'.")]
    [InlineData("ptr<Mark> q; Aim(q);", "q", "Call 'Aim' does not match global helper 'Aim': parameter 'p' of type 'ptr<Other>' does not take an argument of type 'ptr<Mark>'.")]
    [InlineData("Fill(ref k);", "ref k", "Call 'Fill' does not match global helper 'Fill': parameter 'o' of type 'Other' does not take an argument of type 'Mark'.")]
    [InlineData("Mark marks[2]; Fill(ref marks[v]);", "ref marks[v]", "Call 'Fill' does not match global helper 'Fill': parameter 'o' of type 'Other' does not take an argument of type 'Mark'.")]
    [InlineData("Holder h; Fill(ref h.mark);", "ref h.mark", "Call 'Fill' does not match global helper 'Fill': parameter 'o' of type 'Other' does not take an argument of type 'Mark'.")]
    [InlineData("u8 r = Two(k, v);", "Two(k, v)", "Call 'Two' does not match any of the 2 declarations of 'Two'.")]
    public void A_helper_call_refuses_an_argument_that_does_not_convert(string inMain, string located, string message)
    {
        var source = $$"""
                       struct Other { u8 a; u8 b; }
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       struct Holder { Mark mark; }
                       static class Geometry { static u8 Half(u8 x) => x; }
                       u8 Twice(u8 x) => x + x;
                       u8 Read(Other o) => o.b;
                       void Fill(ref Other o) { o.a = 1; }
                       void Aim(ptr<Other> p) { }
                       u8 Judge(IKind kind, Other o) => o.a;
                       u8 Pair<T>(T k, Other o) where T : IKind => o.a;
                       u8 Two<T>(T k, Other o) where T : IKind => o.a;
                       u8 Two<T>(T k, Mark m) where T : IKind => m.n;
                       void Main() { Other o; Mark k; u8 v = 3; {{inMain}} }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.CallArgumentMismatch, source, located);

        error.Message.Should().Be(message);
    }

    // The rule judges only the arguments a call supplies, between types the language declares: a default is the
    // callee's, whatever the caller's scope names and whichever element a ref argument indexes, and a type the language
    // does not declare, such as the resource handle an SDK plugin binds after this stage, gets no verdict as an
    // argument's type or as a parameter's.
    [Theory]
    [InlineData("Other origin; origin.a = 1; u8 r = Twice();")]
    [InlineData("Other items[2]; Bump(ref items[Next()]);")]
    [InlineData("SpriteAsset hero; u8 r = Twice(hero);")]
    [InlineData("u8 v = 3; Show(v);")]
    public void A_helper_call_takes_what_the_rule_does_not_judge(string inMain)
    {
        var source = $$"""
                       struct Other { u8 a; }
                       const u8 origin = 3;
                       u8 Twice(u8 x = origin) => x + x;
                       inline u8 Next() => 0;
                       inline void Bump(ref Other item, u8 amount = item.a) { item.a += amount; }
                       void Show(SpriteAsset sprite) { }
                       void Main() { {{inMain}} }
                       """;

        var lower = () => Lower(source);

        lower.Should().NotThrow();
    }

    // A union case's designation is a receiver like a local of its case type: a call on it, or on a field of it, that
    // passes an argument its method does not take is reported at that argument, in a switch case as in a switch arm, and a
    // switch arm's value has the type the designation gives it.
    [Theory]
    [InlineData("switch (s) { case Playing playing { playing.Take(v); } case Paused paused { } }", "v", "Take", "Playing.Take")]
    [InlineData("switch (s) { case Playing playing { Take(playing, v); } case Paused paused { } }", "v", "Take", "Playing.Take")]
    [InlineData("switch (s) { case Playing playing { playing.motion.Push(v); } case Paused paused { } }", "v", "Push", "Motion.Push")]
    [InlineData("u8 r = s switch { Playing playing => playing.Read(v), Paused paused => 0 };", "v", "Read", "Playing.Read")]
    [InlineData("let r = s switch { Playing playing => playing.n, Paused paused => paused.m }; first.Take(r);", "r", "Take", "Playing.Take")]
    public void A_call_on_a_union_case_designation_refuses_an_argument_that_does_not_convert(string inMain, string argument, string method, string identity)
    {
        var source = $$"""
                       struct Other { u8 a; }
                       struct Motion { u8 n; void Push(Other o) { n = o.a; } }
                       struct Playing { u8 n; Motion motion; }
                       struct Paused { u8 m; }
                       union State(Playing, Paused);
                       void Take(this Playing p, Other o) { p.n = o.a; }
                       u8 Read(this Playing p, Other o) => o.a;
                       void Main() { State s; Playing first; u8 v = 3; {{inMain}} }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.CallArgumentMismatch, source, argument);

        error.Message.Should().Be($"Call '{method}' does not match receiver method '{identity}': parameter 'o' of type 'Other' does not take an argument of type 'u8'.");
    }

    // A union case's designation takes the calls its case type's methods take, on it or on a field of it, in a switch
    // case as in a switch arm, and in the form of a function call, its receiver named after another argument too
    // (#2756); in every row the union's projection of its interface requirement calls a method that is neither pure nor
    // inline on each designation.
    [Theory]
    [InlineData("switch (s) { case Playing playing { playing.Take(o); } case Paused paused { } }")]
    [InlineData("switch (s) { case Playing playing { Take(playing, o); } case Paused paused { } }")]
    [InlineData("switch (s) { case Playing playing { Take(o: o, p: playing); } case Paused paused { } }")]
    [InlineData("switch (s) { case Playing playing { playing.motion.Push(o); } case Paused paused { } }")]
    [InlineData("u8 r = s switch { Playing playing => playing.Read(o), Paused paused => 0 };")]
    [InlineData("u8 r = s switch { Playing playing => Read(o: o, p: playing), Paused paused => 0 };")]
    public void A_union_case_designation_takes_the_calls_its_case_methods_take(string inMain)
    {
        var source = $$"""
                       interface IValue { u8 Value(); }
                       struct Other { u8 a; }
                       struct Motion { u8 n; void Push(Other o) { n = o.a; } }
                       struct Playing : IValue { u8 n; Motion motion; u8 Value() => n; }
                       struct Paused : IValue { u8 m; u8 Value() => m; }
                       union State(Playing, Paused) : IValue;
                       void Take(this Playing p, Other o) { p.n = o.a; }
                       u8 Read(this Playing p, Other o) => p.n + o.a;
                       void Main() { State s; Other o; {{inMain}} }
                       """;

        var lower = () => Finalized(source);

        lower.Should().NotThrow();
    }

    // A receiver method called as a function takes as its receiver the argument its receiver parameter binds, named
    // after another argument as written first, alone or among receiver methods of its name on other types (#2756).
    [Theory]
    [InlineData("Playing first; u8 r = Read(o: o, p: first); u8 t = Read(first, o);", "")]
    [InlineData("Playing first; u8 r = Read(o: o, p: first); u8 t = Read(first, o);", "u8 Read(this Paused p, Other o) => p.m + o.a;")]
    public void A_receiver_method_called_as_a_function_takes_its_named_receiver(string inMain, string other)
    {
        var lowered = Lower(
            $$"""
              struct Other { u8 a; }
              struct Playing { u8 n; }
              struct Paused { u8 m; }
              union State(Playing, Paused);
              u8 Read(this Playing p, Other o) => p.n + o.a;
              {{other}}
              void Main() { State s; Other o; {{inMain}} }
              """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToArray();

        calls.Should().HaveCount(2);
        calls[0].Name.Should().Be(calls[1].Name);
    }

    // An interface value is the receiver of a receiver method its interface requires, named after another argument as
    // written first (#2756).
    [Theory]
    [InlineData("Read(k, o)")]
    [InlineData("Read(o: o, l: k)")]
    public void An_interface_value_is_the_named_receiver_of_a_receiver_method(string call)
    {
        var source = $$"""
                       struct Other { u8 a; }
                       interface IKind { u8 Read(Other o); }
                       struct Lamp : IKind { u8 n; }
                       u8 Read(this Lamp l, Other o) => l.n + o.a;
                       u8 Use(IKind k) { Other o; return {{call}}; }
                       void Main() { Lamp lamp; u8 r = Use(lamp); }
                       """;

        var lower = () => Lower(source);

        lower.Should().NotThrow();
    }

    // A named receiver argument whose type has no such method is reported as one written first is,
    // even beside an unrelated type's method of that name.
    [Theory]
    [InlineData("Read(o: first, p: m)")]
    [InlineData("Read(m, first)")]
    [InlineData("Read(m, first)", "struct Actor { u8 value; u8 Read() => value; }")]
    public void A_receiver_method_called_as_a_function_on_a_type_without_it_is_reported(string call, string other = "")
    {
        var source = $$"""
                       struct Other { u8 a; }
                       struct Mark { u8 n; }
                       struct Playing { u8 n; }
                       {{other}}
                       u8 Read(this Playing p, Other o) => p.n + o.a;
                       void Main() { Playing first; Mark m; u8 r = {{call}}; }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceReceiverCall, source, call);

        error.Message.Should().Be("Type 'Mark' has no receiver method 'Read'.");
    }

    // A receiver method's call that leaves out an argument is reported at the call, in every form of receiver syntax and
    // on a receiver its interface constrains.
    [Theory]
    [InlineData("first.Take()", 2)]
    [InlineData("holder.first.Take()", 2)]
    [InlineData("walkers[i].Take()", 2)]
    [InlineData("taker.Take()", 1)]
    public void A_receiver_method_call_without_an_argument_is_reported_at_the_call(string call, int argument)
    {
        var source = $$"""
                       struct Other { u8 a; }
                       interface ITake { void Take(Other other); }
                       struct Walker : ITake { i16 x; void Take(Other other) { x = other.a; } }
                       struct Holder { Walker first; }
                       void Use(ref ITake taker) { Walker walkers[2]; Walker first; Holder holder; u8 i = 1; {{call}}; }
                       void Main() { Walker walker; Use(ref walker); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.CallArgumentMismatch, source, call);

        error.Message.Should().Be($"Expected argument {argument} for 'Take' because parameter 'other' has no default value.");
    }

    // An interface value for a concrete parameter of a receiver method is reported at the argument, on a named receiver
    // as on an element, for a method template as for a plain method, and as for a function template; a receiver
    // function called as a function reports it whether its receiver is written first or named after it (#2756).
    private const string ConcreteTemplateParameter =
        "argument for concrete helper parameter 'x' cannot consume interface value 'IKind'; static interfaces expose behavior only and define no runtime value.";

    private const string ConcreteMethodParameter =
        "Interface value 'IKind' may only be forwarded to an interface-typed helper parameter or used for an interface member call; 'SetN' requires a concrete helper contract.";

    private const string ConcreteFunctionParameter =
        "Interface value 'IKind' may only be forwarded to an interface-typed helper parameter or used for an interface member call; 'Fill' requires a concrete helper contract.";

    [Theory]
    [InlineData("box.Put(given, mark)", ConcreteTemplateParameter)]
    [InlineData("boxes[i].Put(given, mark)", ConcreteTemplateParameter)]
    [InlineData("box.SetN(given)", ConcreteMethodParameter)]
    [InlineData("boxes[i].SetN(given)", ConcreteMethodParameter)]
    [InlineData("Show(given, mark)", ConcreteTemplateParameter)]
    [InlineData("Fill(box, given)", ConcreteFunctionParameter)]
    [InlineData("Fill(x: given, b: box)", ConcreteFunctionParameter)]
    public void An_interface_value_for_a_concrete_parameter_is_reported_at_the_argument(string call, string message)
    {
        var source = $$"""
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       struct Box { u8 n; void Put(u8 x, IKind kind) { n = x; } void SetN(u8 x) { n = x; } }
                       void Fill(this Box b, Mark x) { b.n = x.n; }
                       void Show(u8 x, IKind kind) { }
                       void Use(IKind given) { Box box; Box boxes[2]; Mark mark; u8 i = 1; {{call}}; }
                       void Main() { Mark m; Use(m); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceValueUse, source, "given");

        error.Message.Should().Be(message);
    }

    // A receiver method template names the interface that an argument for its interface parameter does not implement.
    [Theory]
    [InlineData("first.Set(o, o)")]
    [InlineData("walkers[i].Set(o, o)")]
    public void A_receiver_method_template_names_the_interface_an_argument_does_not_implement(string call)
    {
        var source = $$"""
                       struct Other { u8 a; }
                       interface IKind { pure u8 Kind(); }
                       struct Walker { i16 x; void Set(Other p, IKind kind) { x = p.a; } }
                       void Main() { Walker walkers[2]; Walker first; Other o; u8 i = 1; {{call}}; }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.StaticInterfaceSpecialization, source, call);

        error.Message.Should().EndWith("type 'Other' does not implement interface 'IKind' for parameter 'kind'.");
    }

    // A receiver method takes a let whose type the lowering does not know yet, and a case of its parameter's union, in
    // every form of call.
    [Theory]
    [InlineData("walkers[i].Update(v);")]
    [InlineData("first.Update(v);")]
    [InlineData("Update(first, v);")]
    [InlineData("", "Update(v);")]
    [InlineData("walkers[i].Take(k);")]
    [InlineData("first.Take(k);")]
    [InlineData("", "Take(k);")]
    public void A_receiver_method_takes_a_let_and_a_case_of_its_union_in_every_form_of_call(string inMain, string inWalker = "")
    {
        var source = $$"""
                       struct K { u8 a; }
                       struct J { u8 b; }
                       union Slot(K, J);
                       struct Walker
                       {
                           i16 x;
                           void Update(i16 step) { x += step; }
                           void Take(Slot slot) { x += 1; }
                           void Push(i16 a, K k) { let v = a + 2; {{inWalker}} }
                       }
                       void Main() { Walker walkers[2]; Walker first; u8 i = 1; i16 a = 3; let v = a + 2; K k; {{inMain}} first.Push(a, k); }
                       """;

        var lower = () => Lower(source);

        lower.Should().NotThrow();
    }

    // A generic receiver method takes what a plain one takes, a byte for a word, a case of its union or a type that
    // implements an interface parameter, in every form of call and with its type argument written, beside a generic
    // method of its name on another receiver.
    [Theory]
    [InlineData("first.Nudge(b, m);")]
    [InlineData("walkers[i].Nudge(b, m);")]
    [InlineData("Hop(first, b, m);")]
    [InlineData("", "Nudge(b, mark);")]
    [InlineData("first.Hold(k, m);")]
    [InlineData("walkers[i].Hold(k, m);")]
    [InlineData("first.Mix(m, m);")]
    [InlineData("first.Put<Slot>(k);")]
    public void A_generic_receiver_method_takes_an_argument_that_converts_in_every_form_of_call(string inMain, string inWalker = "")
    {
        var source = $$"""
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       struct K : IKind { u8 a; pure u8 Kind() => a; }
                       struct J : IKind { u8 b; pure u8 Kind() => b; }
                       union Slot(K, J) : IKind;
                       struct Walker
                       {
                           i16 x;
                           Mark mark;
                           void Nudge<T>(i16 step, T kind) where T : IKind { x += step; }
                           void Hold<T>(Slot slot, T kind) where T : IKind { x += 1; }
                           void Mix<T>(IKind other, T kind) where T : IKind { x += other.Kind(); }
                           void Put<T>(T value) where T : IKind { x += 1; }
                           void Push(u8 b) { {{inWalker}} }
                       }
                       void Hop<T>(this Walker walker, i16 step, T kind) where T : IKind { walker.x += step; }
                       void Hop<T>(this Mark mark, i16 step, T kind) where T : IKind { mark.n = 1; }
                       void Main() { Walker walkers[2]; Walker first; u8 i = 1; u8 b = 3; K k; Mark m; {{inMain}} first.Push(b); }
                       """;

        var lowered = Finalized(source);

        lowered.Functions.SelectMany(function => CallsIn(function.Block)).Select(call => call.Name)
            .Should().BeSubsetOf(lowered.Functions.Select(function => function.Name));
    }

    // A call on a receiver takes its type's method beside a generic method of its name that it does not take: one of
    // another type, which is not specialized for it, an open one whose constraint the receiver's type breaks, or one
    // whose constraint it keeps but whose arguments do not apply.
    [Theory]
    [InlineData("lamp.Pick(m);")]
    [InlineData("lamps[i].Pick(m);")]
    [InlineData("Pick(lamp, m);")]
    [InlineData("lamp.Bump(o);")]
    [InlineData("lamps[i].Bump(o);")]
    [InlineData("Bump(lamp, o);")]
    [InlineData("box.Bump(o);")]
    [InlineData("boxes[i].Bump(o);")]
    [InlineData("Bump(box, o);")]
    [InlineData("m.Bump(o);")]
    [InlineData("marks[i].Bump(o);")]
    [InlineData("Bump(m, o);")]
    [InlineData("seal.Bump(o);")]
    [InlineData("seals[i].Bump(o);")]
    public void A_call_on_a_receiver_takes_its_types_method_beside_a_generic_method_of_its_name(string call)
    {
        var lowered = Finalized(
            $$"""
              interface IKind { pure u8 Kind(); }
              struct Mark : IKind { u8 n; pure u8 Kind() => n; }
              struct Other { u8 a; }
              struct Walker { i16 x; void Pick<T>(T kind) where T : IKind { x += 1; } }
              struct Lamp { u8 n; }
              struct Seal : IKind { u8 n; pure u8 Kind() => n; void Bump(Other o) { n = o.a; } }
              struct Box<T> where T : IKind { T value; u8 n; }
              void Pick(this Lamp lamp, Mark kind) { lamp.n = 1; }
              void Bump(this Lamp lamp, Other o) { lamp.n = o.a; }
              void Bump(this Box<Mark> box, Other o) { box.n = o.a; }
              void Bump(this Mark mark, Other o) { mark.n = o.a; }
              void Bump<T>(this T self, u8 x) where T : IKind { }
              void Main() { Lamp lamps[2]; Lamp lamp; Box<Mark> boxes[2]; Box<Mark> box; Mark marks[2]; Mark m; Seal seals[2]; Seal seal; Other o; u8 i = 1; {{call}} }
              """);

        lowered.Functions.Should().NotContain(function => function.Parameters.Any(parameter => parameter.Type == "Walker"));
        lowered.Functions.SelectMany(function => CallsIn(function.Block)).Select(called => called.Name)
            .Should().BeSubsetOf(lowered.Functions.Select(function => function.Name));
    }

    // A call on a receiver whose arguments neither its type's method nor a generic method of its name takes is reported
    // against its type's method.
    [Theory]
    [InlineData("m.Bump(k)")]
    [InlineData("marks[i].Bump(k)")]
    public void A_call_that_no_method_of_its_name_takes_is_reported_against_the_receivers_method(string call)
    {
        var source = $$"""
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       struct Other { u8 a; }
                       struct K { u8 b; }
                       void Bump(this Mark mark, Other o) { mark.n = o.a; }
                       void Bump<T>(this T self, u8 x) where T : IKind { }
                       void Main() { Mark marks[2]; Mark m; K k; u8 i = 1; {{call}}; }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.CallArgumentMismatch, source, "k");

        error.Message.Should().Be("Call 'Bump' does not match receiver method 'Mark.Bump': parameter 'o' of type 'Other' does not take an argument of type 'K'.");
    }

    // A call without receiver syntax that a generic receiver method and a global function both take as they are is
    // ambiguous, whether or not another call specializes the method first.
    [Theory]
    [InlineData("")]
    [InlineData("m.Bump(v);")]
    public void A_call_that_a_generic_receiver_method_and_a_global_function_both_take_is_ambiguous(string before)
    {
        var source = $$"""
                       interface IKind { pure u8 Kind(); }
                       struct Mark : IKind { u8 n; pure u8 Kind() => n; }
                       void Bump<T>(this T self, u8 v) where T : IKind { }
                       void Bump(Mark m, u8 v) { }
                       void Main() { Mark m; u8 v = 1; {{before}} Bump(m, v); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceReceiverCall, source, "Bump(m, v)");

        error.Message.Should().Be("Call 'Bump' is ambiguous between global helper 'Bump' and receiver method 'Mark.Bump'. Use receiver syntax to select the receiver method.");
    }

    // An argument is typed by the expression type rule, an enum member and a let of one included, so the candidate that
    // takes it as it is beats the receiver method that converts it, a global function as a static interface helper.
    [Theory]
    [InlineData("void Paint(Mark m, Color c) { }", "", "Color.Red")]
    [InlineData("void Paint(Mark m, Color c) { }", "let c = Color.Red;", "c")]
    [InlineData("void Paint(IMark m, Color c) { m.Touch(); }", "", "Color.Red")]
    public void A_call_binds_the_candidate_that_takes_an_enum_argument_as_it_is_over_a_receiver_method_that_converts_it(
        string helper,
        string before,
        string argument)
    {
        var lowered = Lower(
            $$"""
              enum Color { Red, Blue }
              interface IMark { void Touch(); }
              struct Mark : IMark { u8 v; void Touch() { } }
              void Paint(this Mark m, u8 v) { }
              {{helper}}
              void Main() { Mark m; {{before}} Paint(m, {{argument}}); }
              """);

        var call = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Single();

        lowered.Functions.Single(function => function.Name == call.Name).Parameters[1].Type.Should().Be("Color");
    }

    // A call's result has its function's declared type, a receiver method's included, so it specializes an interface
    // helper and takes its type's receiver method.
    [Theory]
    [InlineData("Use(Pick(m));")]
    [InlineData("Use(m.Other(m));")]
    [InlineData("Touch(Pick(m));")]
    public void A_call_result_is_a_value_of_its_functions_return_type(string call)
    {
        var lowered = Lower(
            $$"""
              interface IMark { void Touch(); }
              struct Mark : IMark { u8 v; void Touch() { } inline Mark Other(Mark o) => o; }
              inline Mark Pick(Mark o) => o;
              void Use(IMark m) { m.Touch(); }
              void Main() { Mark m; {{call}} }
              """);

        var touch = ReceiverNamesByType(lowered).Single(pair => pair.Key == "Mark" && lowered.Functions.Single(function => function.Name == pair.Value).Type == "void").Value;
        lowered.Functions.Should().Contain(function => CallsIn(function.Block).Any(called => called.Name == touch));
    }

    // A named constant applies to a parameter as the literal it folds to, so two candidates whose integer types both hold
    // it tie, as for the literal.
    [Theory]
    [InlineData("SMALL")]
    [InlineData("5")]
    public void A_named_constant_ties_two_candidates_as_the_literal_it_folds_to_does(string argument)
    {
        var source = $$"""
                       struct Mark { u8 v; }
                       const SMALL = 5;
                       void Set(this Mark m, u16 v) { }
                       void Set(Mark m, u8 v) { }
                       void Main() { Mark m; Set(m, {{argument}}); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceReceiverCall, source, $"Set(m, {argument})");

        error.Message.Should().Be("Call 'Set' is ambiguous between global helper 'Set' and receiver method 'Mark.Set'. Use receiver syntax to select the receiver method.");
    }

    // A local hides the interface parameter of its name, in a nested block as in the body: it is a value of its own
    // type, not an interface value.
    [Theory]
    [InlineData("{ u8 m = 1; m = m + 1; }")]
    [InlineData("u8 m = 1; m = m + 1;")]
    [InlineData("const m = 1; u8 n = m + 1;")]
    public void A_local_named_like_an_interface_parameter_is_a_value_of_its_own_type(string local)
    {
        var lowered = Lower(
            $$"""
              interface IMark { void Touch(); }
              struct Mark : IMark { u8 v; void Touch() { } }
              void Read(IMark m) { m.Touch(); {{local}} }
              void Main() { Mark m; Read(m); }
              """);

        lowered.Functions.Should().ContainSingle(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
    }

    // Named arguments run in the order they are written, on an element as on a named receiver.
    [Theory]
    [InlineData("walkers[i].Put(b: Second(), a: First());")]
    [InlineData("first.Put(b: Second(), a: First());")]
    public void A_receiver_method_runs_named_arguments_in_the_order_they_are_written(string call)
    {
        var lowered = Lower(
            $$"""
              u8 First() => 1;
              u8 Second() => 2;
              struct Walker { i16 x; void Put(u8 a, u8 b) { x = a + b; } }
              void Main() { Walker walkers[2]; Walker first; u8 i = 1; {{call}} }
              """);

        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Select(argument => argument.Name)
            .Where(name => name is "First" or "Second")
            .Should().Equal("Second", "First");
    }

    // Receiver syntax names the receiver's method, on an element as on a named receiver, beside a global function of its
    // name, whether the arguments match that function or not.
    [Theory]
    [InlineData("u8 step")]
    [InlineData("Other step")]
    public void A_method_called_on_an_array_element_is_the_receivers_beside_a_global_function_of_its_name(string parameter)
    {
        var lowered = Lower(
            $$"""
              struct Other { u8 a; }
              struct Walker { i16 x; void Update(i16 step) { x += step; } }
              void Update(Walker walker, {{parameter}}) { }
              void Main() { Walker walkers[2]; Walker first; u8 i = 1; u8 v = 3; walkers[i].Update(v); first.Update(v); }
              """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToArray();

        calls[0].Name.Should().Be(calls[1].Name).And.NotBe("Update");
    }

    // Inside a helper's specialization an interface value is a value of its concrete type, so a call that passes it first
    // names that type's receiver function among those of its name, which the interface does not require of it: the call
    // is refused, in each form, and so is one that takes an interface value too.
    [Theory]
    [InlineData("Paint(m, 1);", "Paint")]
    [InlineData("m.Paint(1);", "Paint")]
    [InlineData("Stamp(m, m);", "Stamp")]
    [InlineData("m.Stamp(m);", "Stamp")]
    public void A_receiver_function_the_interface_does_not_require_is_refused_through_an_interface_value(string call, string member)
    {
        var source = $$"""
                       interface IMark { void Touch(); }
                       struct Mark : IMark { u8 v; void Touch() { } }
                       struct Other { u8 w; }
                       void Paint(this Mark m, u8 v) { }
                       void Paint(this Other o, u8 v) { }
                       void Stamp(this Mark m, IMark by) { }
                       void Use(IMark m) { {{call}} }
                       void Main() { Mark m; Use(m); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceReceiverCall, source, call.TrimEnd(';'));

        error.Message.Should().Be($"Interface 'IMark' has no requirement '{member}'.");
    }

    // Receiver syntax on an element names the method of its type beside a static interface helper of its name.
    [Fact]
    public void A_method_called_on_an_array_element_is_the_receivers_beside_a_static_interface_helper_of_its_name()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue
            {
                i16 v;
                pure i16 Value() => v;
                pure i16 Run() => v + 2;
            }
            pure i16 Run(IValue item) => item.Value();
            void Main() { Item items[2]; Item first; u8 i = 1; i16 a = items[i].Run(); i16 b = first.Run(); }
            """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToArray();

        calls[0].Name.Should().Be(calls[1].Name).And.NotBe("Run");
    }

    // Without receiver syntax the candidate whose arguments all have its parameters' types beats one that converts
    // them, global function or receiver method.
    [Theory]
    [InlineData("u8", "small", true)]
    [InlineData("u8", "Speed.Max", true)]
    [InlineData("u16", "word", false)]
    public void A_call_without_receiver_syntax_takes_the_candidate_its_arguments_match_exactly(
        string globalStep,
        string argument,
        bool takesGlobal)
    {
        var lowered = Lower(
            $$"""
              static class Speed { const u8 Max = 3; }
              struct Walker { i16 x; void Update(i16 step) { x += step; } }
              void Update(Walker walker, {{globalStep}} step) { }
              void Main() { Walker first; u8 small = 3; i16 word = 3; Update(first, {{argument}}); }
              """);

        var call = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Single();

        (call.Name == "Update").Should().Be(takesGlobal);
    }

    // A static interface helper whose arguments all have its parameters' types beats a receiver method that converts
    // one of them.
    [Fact]
    public void A_call_without_receiver_syntax_takes_the_static_interface_helper_its_arguments_match_exactly()
    {
        var lowered = Lower(
            """
            static class Speed { const u8 Max = 3; }
            interface IValue { pure i16 Value(); }
            struct Item : IValue
            {
                i16 v;
                pure i16 Value() => v;
                pure i16 Run(i16 n) => v + n;
            }
            pure i16 Run(IValue item, u8 n) => item.Value() + n;
            void Main() { Item first; i16 a = Run(first, Speed.Max); }
            """);

        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Single().Name
            .Should().StartWith("__rs_spec_");
    }

    [Fact]
    public void A_method_called_on_an_array_element_in_a_generic_class_resolves_to_the_element_type()
    {
        var lowered = Lower(
            """
            interface IValue { pure u8 Value(); }
            struct Hero : IValue { u8 v; pure u8 Value() => v; }
            struct Walker { u8 steps; void Update(u8 step) { steps += step; } }
            struct Box<T> where T : IValue
            {
                Walker walkers[2];
                T items[2];
                u8 seen;
                pure u8 Value() => seen;
                void Update() { walkers[1].Update(1); seen = items[1].Value(); }
            }
            void Main() { Box<Hero> box; box.Update(); }
            """);
        string ReceiverName(string type, string returnType) => lowered.Functions
            .Single(function => function.Parameters.FirstOrDefault() is { IsReceiver: true } receiver
                                && receiver.Type == type
                                && function.Type == returnType)
            .Name;
        var boxUpdate = lowered.Functions.Single(function =>
            function.Parameters.FirstOrDefault() is { IsReceiver: true } receiver
            && receiver.Type != "Walker" && receiver.Type != "Hero"
            && function.Type == "void");

        CallsIn(boxUpdate.Block).Select(call => call.Name)
            .Should().Equal(ReceiverName("Walker", "void"), ReceiverName("Hero", "u8"));
    }

    [Fact]
    public void Specializes_interface_parameters_independently_deduplicates_and_erases_the_surface()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }

            struct Hero : IValue
            {
                i16 x;
                pure i16 Value() => x;
            }

            struct Enemy : IValue
            {
                i16 x;
                pure i16 Value() => x;
            }

            pure i16 Difference(IValue left, IValue right) => left.Value() - right.Value();

            inline i16 Main()
            {
                Hero hero;
                Enemy enemy;
                return Difference(hero, enemy) + Difference(enemy, hero) + Difference(hero, enemy);
            }
            """);

        lowered.Interfaces.Should().BeEmpty();
        lowered.Structs.Should().OnlyContain(structure => structure.Conformances.Count == 0);
        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().NotContain(parameter => parameter.Type == "IValue");

        var specializations = lowered.Functions
            .Where(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .ToList();
        specializations.Should().HaveCount(2);
        specializations.Select(function => function.Parameters.Select(parameter => parameter.Type).ToArray())
            .Should().BeEquivalentTo([
                new[] { "Hero", "Enemy" },
                new[] { "Enemy", "Hero" },
            ]);
        specializations.Should().OnlyContain(function => function.IsPure);

        var receiverNames = lowered.Functions
            .Where(function => function.Parameters.FirstOrDefault() is { IsReceiver: true })
            .Select(function => function.Name)
            .ToList();
        receiverNames.Should().OnlyHaveUniqueItems();
        receiverNames.Should().OnlyContain(name => name.StartsWith("__rs_recv_", StringComparison.Ordinal));

        var mainCalls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).ToList();
        mainCalls.Where(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .Select(call => call.Name)
            .Should().HaveCount(3)
            .And.Contain(name => mainCalls.Count(call => call.Name == name) == 2);
    }

    [Fact]
    public void Preserves_named_default_ref_inline_and_nested_specialization_contracts()
    {
        var lowered = Lower(
            """
            interface IMutable { void Add(i16 amount); }

            struct Counter : IMutable
            {
                i16 value;
                void Add(i16 delta) { value += delta; }
            }

            inline void Apply(ref IMutable target, i16 amount = 2)
            {
                target.Add(amount: amount);
            }

            inline void Forward(ref IMutable item)
            {
                Apply(amount: 3, target: ref item);
            }

            void Main()
            {
                Counter counter;
                Forward(ref counter);
                Apply(ref counter);
            }
            """);

        var specializations = lowered.Functions
            .Where(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .ToList();
        specializations.Should().HaveCount(2);
        specializations.Should().OnlyContain(function => function.IsInline);
        specializations.Should().OnlyContain(function =>
            function.Parameters.First().Type == "Counter" && function.Parameters.First().IsRef);

        var apply = specializations.Single(function => function.Parameters.Count == 2);
        apply.Parameters[1].Type.Should().Be("i16");
        var applyCall = CallsIn(apply.Block).Single();
        applyCall.Parameters.Should().HaveCount(2);
        applyCall.Parameters.First().Should().BeOfType<IdentifierSyntax>();
        applyCall.Parameters.Last().Should().BeOfType<IdentifierSyntax>();

        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block).Should().Contain(call => call.Name == apply.Name);

    }

    [Fact]
    public void Binds_interface_dependent_defaults_to_the_supplied_argument_not_a_caller_homonym()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct One : IValue { pure i16 Value() => 1; }
            struct Two : IValue { pure i16 Value() => 2; }
            pure i16 Pick(IValue item, i16 fallback = item.Value()) => fallback;
            inline i16 Main()
            {
                One one;
                Two item;
                return Pick(one);
            }
            """);

        var oneValue = lowered.Functions.Single(function =>
            function.Parameters.FirstOrDefault() is { IsReceiver: true, Type: "One" }).Name;
        var mainCall = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .First(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
        mainCall.Parameters.ElementAt(1).Should().BeOfType<FunctionCall>()
            .Which.Name.Should().Be(oneValue);
    }

    [Fact]
    public void Rejects_interface_dependent_defaults_that_use_behavior_outside_the_constraint()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue
                              {
                                  pure i16 Value() => 1;
                                  pure i16 Hidden() => 2;
                              }
                              pure i16 Read(IValue item, i16 fallback = item.Hidden()) => fallback;
                              inline i16 Main() { Item item; return Read(item); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("Interface 'IValue' has no requirement 'Hidden'.");
    }

    [Fact]
    public void Binds_interface_dependent_default_names_against_the_requirement()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Add(i16 amount); }
            struct Item : IValue { pure i16 Add(i16 delta) => delta; }
            pure i16 Read(IValue item, i16 fallback = item.Add(amount: 1)) => fallback;
            inline i16 Main() { Item item; return Read(item); }
            """);

        var add = lowered.Functions.Single(function =>
            function.Parameters.FirstOrDefault() is { IsReceiver: true, Type: "Item" }).Name;
        var mainCall = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .First(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
        mainCall.Parameters.ElementAt(1).Should().BeOfType<FunctionCall>().Which.Name.Should().Be(add);
    }

    [Fact]
    public void Evaluates_an_indexed_ref_once_when_an_interface_default_uses_the_parameter()
    {
        var lowered = Lower(
            """
            interface IMutable { pure u8 Value(); void Add(u8 amount); }
            struct Item : IMutable
            {
                u8 value;
                pure u8 Value() => value;
                void Add(u8 amount) { value += amount; }
            }
            inline u8 NextIndex() => 0;
            inline void Apply(ref IMutable item, u8 amount = item.Value()) { item.Add(amount); }
            void Main() { Item items[2]; Apply(ref items[NextIndex()]); }
            """);

        var mainCall = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .First(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
        var specialization = lowered.Functions.Single(function => function.Name == mainCall.Name);

        var substituted = LanguageFrontend.ExpandStatementHelper(specialization, mainCall, LanguageFrontend.FunctionsByName(lowered));

        CallsIn(substituted).Count(call => call.Name == "NextIndex").Should().Be(1);
    }

    [Fact]
    public void Rejects_a_selected_impure_default_from_a_pure_specialization()
    {
        Action lower = () => Lower(
            """
            u8 state;
            inline u8 Tick() => state = state + 1;
            inline pure u8 Pick(u8 value = Tick()) => value;
            interface IValue { pure u8 Value(); }
            struct Item : IValue { pure u8 Value() => 1; }
            inline pure u8 Query(IValue item) => Pick();
            inline u8 Main() { Item item; return Query(item); }
            """);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*pure function 'Query'*");
    }

    [Fact]
    public void Accepts_an_unselected_impure_default_in_a_pure_specialization()
    {
        Lower(
            """
            u8 state;
            inline u8 Tick() => state = state + 1;
            inline pure u8 Pick(u8 value = Tick()) => value;
            interface IValue { pure u8 Value(); }
            struct Item : IValue { pure u8 Value() => 1; }
            inline pure u8 Query(IValue item) => Pick(1);
            inline u8 Main() { Item item; return Query(item); }
            """);
    }

    [Theory]
    [InlineData("fallback")]
    [InlineData("later")]
    public void Rejects_self_or_forward_default_parameter_dependencies_before_caller_binding(
        string unavailableParameter)
    {
        var source = $$"""
                       interface IValue { pure i16 Value(); }
                       struct Item : IValue { pure i16 Value() => 1; }
                       pure i16 Read(
                           IValue item,
                           i16 fallback = {{unavailableParameter}} + item.Value(),
                           i16 later = 0) => fallback;
                       inline i16 Main()
                       {
                           Item item;
                           i16 {{unavailableParameter}} = 40;
                           return Read(item);
                       }
                       """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage($"*default value cannot reference parameter '{unavailableParameter}' before it is available*");
    }

    [Fact]
    public void Rejects_an_invalid_default_dependency_even_when_the_argument_is_supplied()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue { pure i16 Value() => 1; }
                              pure i16 Read(
                                  IValue item,
                                  i16 fallback = fallback,
                                  i16 later = 0) => fallback;
                              inline i16 Main()
                              {
                                  Item item;
                                  return Read(item, 1);
                              }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("Helper 'Read' parameter 'fallback' default value cannot reference parameter 'fallback' before it is available*");
    }

    [Fact]
    public void Rejects_mutation_through_a_non_ref_interface_parameter_after_specialization()
    {
        Action lower = () => Lower(
            """
            interface IMutable { void Add(i16 amount); }
            struct Counter : IMutable
            {
                i16 value;
                void Add(i16 amount) { value += amount; }
            }
            void Apply(IMutable target) { target.Add(1); }
            void Main() { Counter counter; Apply(counter); }
            """);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*read-only at mutating receiver call*");
    }

    [Fact]
    public void Keeps_global_helpers_distinct_from_same_named_receiver_members_and_self_calls()
    {
        var lowered = Lower(
            """
            struct Hero
            {
                i16 value;
                pure i16 Value() => value;
                pure i16 Twice() => Value() + Value();
            }

            struct Enemy
            {
                i16 value;
                pure i16 Value() => value;
            }

            pure i16 Value(i16 scalar) => scalar;

            inline i16 Main()
            {
                Hero hero;
                Enemy enemy;
                return hero.Value() + enemy.Value() + hero.Twice() + Value(hero) + Value(3);
            }
            """);

        lowered.Functions.Select(function => function.Name).Should().OnlyHaveUniqueItems();
        lowered.Functions.Should().ContainSingle(function => function.Name == "Value" && !function.Parameters[0].IsReceiver);
        var receiverValues = lowered.Functions
            .Where(function => function.Parameters.FirstOrDefault() is { IsReceiver: true }
                               && function.Parameters[0].Type is "Hero" or "Enemy")
            .Where(function => function.Type == "i16")
            .Where(function => !CallsIn(function.Block).Any())
            .ToList();
        receiverValues.Select(function => function.Name).Should().OnlyHaveUniqueItems();
        receiverValues.Should().OnlyContain(function => function.Name.StartsWith("__rs_recv_", StringComparison.Ordinal));

        var heroTwice = lowered.Functions.Single(function =>
            function.Parameters.FirstOrDefault() is { IsReceiver: true, Type: "Hero" }
            && CallsIn(function.Block).Count() == 2);
        CallsIn(heroTwice.Block).Select(call => call.Name)
            .Should().OnlyContain(name => name == receiverValues.Single(function => function.Parameters[0].Type == "Hero").Name);
        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Should().Contain(call => call.Name == "Value");
        var heroValueName = receiverValues.Single(function => function.Parameters[0].Type == "Hero").Name;
        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Count(call => call.Name == heroValueName)
            .Should().Be(2);
    }

    [Fact]
    public void Rejects_interface_values_copied_into_inferred_locals()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue { pure i16 Value() => 1; }
                              pure i16 Read(IValue target)
                              {
                                  let alias = target;
                                  return alias.Value();
                              }
                              inline i16 Main() { Item item; return Read(item); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*local 'alias' would require interface storage*");
    }

    [Fact]
    public void Rejects_a_method_called_on_a_field_of_an_interface_value()
    {
        const string source = """
                              interface IValue { u8 Value(); }
                              struct Motion { u8 n; void Push() { n = n + 1; } }
                              struct Playing : IValue { u8 n; Motion motion; u8 Value() => n; }
                              void Drive(ref IValue value) { value.motion.Push(); }
                              void Main() { Playing playing; Drive(ref playing); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*Interface 'IValue' exposes required methods only; member access 'motion' would depend on concrete storage layout*");
    }

    [Fact]
    public void Rejects_interface_values_assigned_to_concrete_storage()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue { pure i16 Value() => 1; }
                              pure i16 Read(IValue target)
                              {
                                  Item alias;
                                  alias = target;
                                  return alias.Value();
                              }
                              inline i16 Main() { Item item; return Read(item); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*assignment would require interface storage*");
    }

    [Theory]
    [InlineData("return 1 == target;", "*binary operator '==' cannot consume interface value 'IValue'*", "target")]
    [InlineData("return countof(target);", "*countof cannot consume interface value 'IValue'*", "countof(target)")]
    [InlineData("i16 values[1]; return values[target];", "*index expression cannot consume interface value 'IValue'*", "target")]
    [InlineData("i16 values[1]; values[target] = 1; return 0;", "*index expression cannot consume interface value 'IValue'*", "target")]
    [InlineData("Item items[1] = [target]; return 0;", "*array initializer cannot consume interface value 'IValue'*", "target")]
    [InlineData("Holder holder = { value: target }; return 0;", "*struct initializer field 'value' cannot consume interface value 'IValue'*", "target")]
    public void Rejects_interface_values_embedded_in_expressions_or_initializers(
        string body,
        string expectedMessage,
        string located)
    {
        var source = $$"""
                       interface IValue { pure i16 Value(); }
                       struct Item : IValue { pure i16 Value() => 1; }
                       struct Holder { Item value; }
                       i16 Read(IValue target) { {{body}} }
                       inline i16 Main() { Item item; return Read(item); }
                       """;

        var error = DiagnosticAssert.Throws(() => Lower(source), DiagnosticCodes.InterfaceValueUse, source, located);

        error.Message.Should().Match(expectedMessage);
    }

    [Fact]
    public void Rejects_forwarding_to_an_unrelated_constraint_even_when_the_concrete_type_implements_both()
    {
        const string source = """
                              interface ILeft { pure i16 Left(); }
                              interface IRight { pure i16 Right(); }
                              struct Both : ILeft, IRight
                              {
                                  pure i16 Left() => 1;
                                  pure i16 Right() => 2;
                              }
                              pure i16 ReadRight(IRight value) => value.Right();
                              pure i16 ReadThroughLeft(ILeft value) => ReadRight(value);
                              inline i16 Main() { Both value; return ReadThroughLeft(value); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*constraint 'ILeft' does not include required interface 'IRight'*");
    }

    [Fact]
    public void Allows_forwarding_a_composed_constraint_to_its_parent()
    {
        var lowered = Lower(
            """
            interface IBase { pure i16 BaseValue(); }
            interface IDerived : IBase { pure i16 DerivedValue(); }
            struct Item : IDerived
            {
                pure i16 BaseValue() => 1;
                pure i16 DerivedValue() => 2;
            }
            pure i16 ReadBase(IBase value) => value.BaseValue();
            pure i16 ReadThroughDerived(IDerived value) => ReadBase(value);
            inline i16 Main() { Item value; return ReadThroughDerived(value); }
            """);

        lowered.Interfaces.Should().BeEmpty();
        lowered.Functions.SelectMany(function => function.Parameters)
            .Should().NotContain(parameter => parameter.Type == "IBase" || parameter.Type == "IDerived");
    }

    // Neither candidate is better when both take the arguments as they are, or both convert one.
    [Theory]
    [InlineData("i16", "word")]
    [InlineData("u16", "small")]
    public void Rejects_a_direct_call_that_matches_both_a_global_helper_and_a_receiver_method(string globalStep, string argument)
    {
        var source = $$"""
                       struct Item { pure i16 Value(i16 step) => step; }
                       pure i16 Value(Item item, {{globalStep}} step) => 2;
                       inline i16 Main() { Item item; u8 small = 3; i16 word = 3; return Value(item, {{argument}}); }
                       """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*ambiguous between global helper 'Value' and receiver method 'Item.Value'*");
    }

    [Fact]
    public void Rejects_a_direct_call_that_matches_both_an_interface_template_and_a_receiver_method()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue
                              {
                                  pure i16 Value() => 1;
                                  pure i16 Run() => 2;
                              }
                              pure i16 Run(IValue item) => item.Value();
                              inline i16 Main() { Item item; return Run(item); }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("*ambiguous between static interface helper 'Run' and receiver method 'Item.Run'*");
    }

    [Fact]
    public void Specializes_same_named_receiver_templates_by_concrete_receiver_identity()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 1; }
            struct FirstHost { pure i16 Read(IValue item) => item.Value(); }
            struct SecondHost { pure i16 Read(IValue item) => item.Value() + 1; }
            inline i16 Main()
            {
                FirstHost first;
                SecondHost second;
                Item item;
                return first.Read(item) + Read(second, item);
            }
            """);

        var specializations = lowered.Functions
            .Where(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .ToList();
        specializations.Should().HaveCount(2);
        specializations.Select(function => function.Parameters[0].Type)
            .Should().BeEquivalentTo("FirstHost", "SecondHost");
        specializations.Select(function => function.Name).Should().OnlyHaveUniqueItems();

        var callableNames = lowered.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Should().OnlyContain(call => callableNames.Contains(call.Name));
    }

    [Fact]
    public void Keeps_global_calls_that_share_a_source_name_with_a_receiver_template()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 1; }
            struct Host { pure i16 Run(IValue item) => item.Value(); }
            pure i16 Run(i16 value) => value;
            inline i16 Main()
            {
                Host host;
                Item item;
                return host.Run(item) + Run(1);
            }
            """);

        CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Should().Contain(call => call.Name == "Run")
            .And.Contain(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("return target.value;", "*member access 'value' would depend on concrete storage layout*")]
    [InlineData("target.value = 2; return 0;", "*member access 'value' would depend on concrete storage layout*")]
    public void Rejects_concrete_layout_access_through_an_interface_parameter(
        string body,
        string expectedMessage)
    {
        var source = $$"""
                       interface IValue { pure i16 Value(); }
                       struct Item : IValue
                       {
                           i16 value;
                           pure i16 Value() => value;
                       }
                       i16 Read(IValue target) { {{body}} }
                       inline i16 Main() { Item item; return Read(item); }
                       """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage(expectedMessage);
    }

    [Fact]
    public void Nested_specializations_reuse_the_same_concrete_clone()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 7; }
            pure i16 Read(IValue item) => item.Value();
            pure i16 Twice(IValue item) => Read(item) + Read(item);
            inline i16 Main() { Item item; return Twice(item); }
            """);

        var specializations = lowered.Functions
            .Where(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .ToList();
        specializations.Should().HaveCount(2);
        var nested = specializations.Single(function => CallsIn(function.Block).Count() == 2);
        CallsIn(nested.Block).Select(call => call.Name).Distinct()
            .Should().ContainSingle();
    }

    [Fact]
    public void Does_not_specialize_a_recursive_template_default_when_it_is_supplied()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue { pure i16 Value() => 1; }
                              pure i16 Loop(
                                  IValue item,
                                  i16 fallback = Loop(item, 0)) => fallback;
                              inline i16 Main()
                              {
                                  Item item;
                                  return Loop(item, 1);
                              }
                              """;

        Action lower = () => Lower(source);

        lower.Should().NotThrow();
    }

    [Fact]
    public void Specializes_a_recursive_template_default_only_when_it_is_selected()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 1; }
            pure i16 Loop(
                IValue item,
                i16 fallback = Loop(item, 0)) => fallback;
            inline i16 Main()
            {
                Item item;
                return Loop(item);
            }
            """);

        var calls = CallsIn(lowered.Functions.Single(function => function.Name == "Main").Block)
            .Where(call => call.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .ToList();
        calls.Should().HaveCount(2);
        calls.Select(call => call.Name).Distinct(StringComparer.Ordinal).Should().ContainSingle();
    }

    [Fact]
    public void Rejects_a_recursive_template_default_that_omits_itself()
    {
        const string source = """
                              interface IValue { pure i16 Value(); }
                              struct Item : IValue { pure i16 Value() => 1; }
                              pure i16 Loop(
                                  IValue item,
                                  i16 fallback = Loop(item)) => fallback;
                              inline i16 Main()
                              {
                                  Item item;
                                  return Loop(item);
                              }
                              """;

        Action lower = () => Lower(source);

        lower.Should().Throw<InvalidOperationException>()
            .WithMessage("Recursive static interface specialization is unsupported: Loop.fallback -> Loop.fallback.");
    }

    [Fact]
    public void Generated_names_are_stable_when_concrete_declaration_order_changes()
    {
        const string prefix = """
                              interface IValue { pure i16 Value(); }
                              pure i16 Read(IValue value) => value.Value();
                              """;
        const string hero = "struct Hero : IValue { pure i16 Value() => 1; }";
        const string enemy = "struct Enemy : IValue { pure i16 Value() => 2; }";
        const string main = "inline i16 Main() { Hero hero; Enemy enemy; return Read(hero) + Read(enemy); }";

        var first = Lower(prefix + hero + enemy + main);
        var second = Lower(prefix + enemy + hero + main);

        SpecializationNamesByParameter(first).Should().Equal(SpecializationNamesByParameter(second));
        ReceiverNamesByType(first).Should().Equal(ReceiverNamesByType(second));
    }

    [Fact]
    public void Specializations_replace_their_template_without_moving_functions_after_main()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 1; }
            pure i16 Read(IValue value) => value.Value();
            inline i16 Main() { Item item; return Read(item); }
            """);

        var functions = lowered.Functions.ToList();
        functions.Last().Name.Should().Be("Main");
        functions.FindIndex(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .Should().BeLessThan(functions.FindIndex(function => function.Name == "Main"));
    }

    [Fact]
    public void Erases_template_calls_from_enum_and_attribute_expression_carriers()
    {
        var lowered = Lower(
            """
            interface IValue { pure i16 Value(); }
            struct Item : IValue { pure i16 Value() => 1; }
            Item shared;
            pure i16 Read(IValue item) => item.Value();
            enum Values { Current = Read(shared) }
            [custom(Read(shared))]
            i16 Main() => 0;
            """);

        var specialization = lowered.Functions.Single(function =>
            function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal));
        lowered.Enums.Single().Members.Single().Value.Value.Should().BeOfType<FunctionCall>()
            .Which.Name.Should().Be(specialization.Name);
        lowered.Functions.Single(function => function.Name == "Main")
            .Attributes.Single().Arguments.Single().Should().BeOfType<FunctionCall>()
            .Which.Name.Should().Be(specialization.Name);
    }

    [Fact]
    public void Resolves_type_aliases_in_attribute_expression_carriers_before_discarding_aliases()
    {
        var parsed = new RetroSharpParser().Parse(
            "type Value = i16; [custom(sizeof(Value))] void Main() { }");
        parsed.Should().Succeed();

        var resolved = Prepared.Of(parsed.Value).Program;

        resolved.TypeAliases.Should().BeEmpty();
        resolved.Functions.Single().Attributes.Single().Arguments.Single()
            .Should().BeOfType<SizeOfSyntax>()
            .Which.Type.Should().Be("i16");
    }

    [Fact]
    public void Resolves_type_aliases_in_enum_expression_carriers_before_discarding_aliases()
    {
        var parsed = new RetroSharpParser().Parse(
            "type Value = i16; enum Values { Current = sizeof(Value) }");
        parsed.Should().Succeed();

        var resolved = Prepared.Of(parsed.Value).Program;

        resolved.TypeAliases.Should().BeEmpty();
        resolved.Enums.Single().Members.Single().Value.Value
            .Should().BeOfType<SizeOfSyntax>()
            .Which.Type.Should().Be("i16");
    }

    [Fact]
    public void A_method_call_the_interface_lowering_rewrites_stays_where_the_author_wrote_it()
    {
        var lowered = Lower(
            """
            struct Counter { i16 value; void Increment() { value += 1; } }
            struct Container
            {
                Counter counter;
                void Step()
                {
                    counter.Increment();
                }
            }
            void Main() { Container container; container.Step(); }
            """);

        var step = lowered.Functions.Single(function => function.Parameters.FirstOrDefault() is { IsReceiver: true, Type: "Container" });

        var call = Assert.Single(step.Block.Statements);
        call.SourceText().Should().Be("counter.Increment();");
    }

    // A body an interface writes runs, in each type's copy, the type's own implementation of each member it calls: a
    // member two composed interfaces declare is one, and a receiver template over a type parameter implements none, so
    // the type's receiver function, else the copy of the body it takes, runs.
    [Theory]
    [InlineData("""
                interface IValue { u8 Read(); }
                interface IE : IValue { u8 Read(); u8 Twice() => Read() + Read(); }
                struct A : IE { u8 a; }
                u8 Read(this A x) => x.a;
                void Main() { A a; u8 r = a.Twice(); }
                """)]
    [InlineData("""
                interface IValue { u8 Read() => 1; }
                interface IE : IValue { u8 Read() => 2; u8 Twice() => Read() + Read(); }
                struct A : IE { u8 a; }
                u8 Read(this A x) => x.a;
                void Main() { A a; u8 r = a.Twice(); }
                """)]
    [InlineData("""
                interface IValue { u8 Read(); }
                interface IE : IValue { u8 Read() => 1; u8 Twice() => Read() + Read(); }
                struct A : IE { u8 a; }
                void Main() { A a; u8 r = a.Twice(); }
                """)]
    [InlineData("""
                interface IE { void Up(); void Twice() { Up(); Up(); } }
                struct A : IE { u8 a; }
                void Up(this A x) { x.a = 1; }
                void Up<T>(this T x) where T : IE { }
                void Main() { A a; a.Twice(); }
                """)]
    [InlineData("""
                interface IE { void Up() { } void Twice() { Up(); Up(); } }
                struct A : IE { u8 a; }
                void Up<T>(this T x) where T : IE { }
                void Main() { A a; a.Twice(); }
                """)]
    public void A_body_copy_calls_the_implementation_its_type_has_of_each_member(string source)
    {
        var lowered = Lower(source);

        var ofA = lowered.Functions.Where(function => function.Parameters.FirstOrDefault() is { Type: "A" }).ToList();
        var twice = ofA.Single(function => CallsIn(function.Block).Any());
        var implementation = ofA.Single(function => function != twice);
        CallsIn(twice.Block).Select(call => call.Name).Should().Equal(implementation.Name, implementation.Name);
    }

    private static ProgramSyntax Lower(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepare(parsed.Value);
    }

    private static ProgramSyntax Prepare(ProgramSyntax program) =>
        Prepared.Of(program).Program;

    // The source prepared and finalized with its bind.
    private static ProgramSyntax Finalized(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.Should().Succeed();
        return Prepared.Finalized(parsed.Value).Program;
    }

    private static IEnumerable<KeyValuePair<string, string>> SpecializationNamesByParameter(ProgramSyntax program) =>
        program.Functions
            .Where(function => function.Name.StartsWith("__rs_spec_", StringComparison.Ordinal))
            .OrderBy(function => function.Parameters[0].Type, StringComparer.Ordinal)
            .Select(function => KeyValuePair.Create(function.Parameters[0].Type, function.Name));

    private static IEnumerable<KeyValuePair<string, string>> ReceiverNamesByType(ProgramSyntax program) =>
        program.Functions
            .Where(function => function.Parameters.FirstOrDefault() is { IsReceiver: true })
            .OrderBy(function => function.Parameters[0].Type, StringComparer.Ordinal)
            .Select(function => KeyValuePair.Create(function.Parameters[0].Type, function.Name));

    private static IEnumerable<FunctionCall> CallsIn(BlockSyntax block) =>
        block.Statements.SelectMany(CallsIn);

    private static IEnumerable<FunctionCall> CallsIn(StatementSyntax statement) => statement switch
    {
        ConstDeclarationSyntax constant => CallsIn(constant.Value),
        DeclarationSyntax declaration => declaration.Initialization.Match(CallsIn, Enumerable.Empty<FunctionCall>),
        ExpressionStatementSyntax expression => CallsIn(expression.Expression),
        IfElseSyntax conditional => CallsIn(conditional.Condition)
            .Concat(CallsIn(conditional.ThenBlock))
            .Concat(conditional.ElseBlock.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
        WhileSyntax loop => CallsIn(loop.Condition).Concat(CallsIn(loop.Body)),
        DoWhileSyntax loop => CallsIn(loop.Body).Concat(CallsIn(loop.Condition)),
        RangeForSyntax loop => CallsIn(loop.Start).Concat(CallsIn(loop.End)).Concat(CallsIn(loop.Body)),
        ForSyntax loop => loop.Initializer.Match(CallsIn, Enumerable.Empty<FunctionCall>)
            .Concat(loop.Condition.Match(CallsIn, Enumerable.Empty<FunctionCall>))
            .Concat(loop.Increment.Match(CallsIn, Enumerable.Empty<FunctionCall>))
            .Concat(CallsIn(loop.Body)),
        SwitchSyntax switchSyntax => CallsIn(switchSyntax.Subject)
            .Concat(switchSyntax.Cases.SelectMany(switchCase => CallsIn(switchCase.Block)))
            .Concat(switchSyntax.DefaultBlock.Match(CallsIn, Enumerable.Empty<FunctionCall>)),
        ReturnSyntax returnSyntax => returnSyntax.Expression.Match(CallsIn, Enumerable.Empty<FunctionCall>),
        BreakSyntax or ContinueSyntax => [],
        _ => throw new InvalidOperationException($"Unknown statement '{statement.GetType().Name}'."),
    };

    private static IEnumerable<FunctionCall> CallsIn(ExpressionSyntax expression)
    {
        if (expression is FunctionCall call)
        {
            yield return call;
        }

        foreach (var child in expression switch
        {
            AssignmentSyntax assignment => new[] { assignment.Right },
            PostfixMutationSyntax => [],
            FunctionCall functionCall => functionCall.Parameters,
            QualifiedCallSyntax qualified => qualified.Parameters,
            NamedArgumentSyntax named => [named.Expression],
            RefArgumentSyntax reference => [reference.Target],
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            UnaryExpressionSyntax unary => [unary.Operand],
            ConditionalExpressionSyntax conditional => [conditional.Condition, conditional.WhenTrue, conditional.WhenFalse],
            CastSyntax cast => [cast.Expression],
            MemberAccessSyntax member => [member.Target],
            IndexExpressionSyntax index => [index.Index],
            ArrayInitializerSyntax array => array.Elements,
            StructInitializerSyntax structure => structure.Fields.Select(field => field.Expression),
            SwitchExpressionSyntax switchExpression => switchExpression.Arms.Select(arm => arm.Value)
                .Concat(switchExpression.DefaultValue.Match(
                    value => (IEnumerable<ExpressionSyntax>)new[] { value },
                    () => Array.Empty<ExpressionSyntax>())),
            ConstantSyntax or IdentifierSyntax or SizeOfSyntax or OffsetOfSyntax or CountOfSyntax => [],
            _ => throw new InvalidOperationException($"Unknown expression '{expression.GetType().Name}'."),
        })
        {
            foreach (var nested in CallsIn(child))
            {
                yield return nested;
            }
        }
    }
}
