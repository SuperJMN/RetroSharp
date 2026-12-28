namespace RetroSharp.Language.Frontend.Tests;

// Whether a void function is emitted once and called, or expanded at each call (#3485): one decision for every
// target, by what its copies cost against one body and its calls, and by what those calls can cost a frame.
public class SharedBodiesTests
{
    private const string Storage = """
                                   struct Box { u8 value; }
                                   struct Pair { Box left; Box right; Box both[2]; }

                                   """;

    // A body large enough that two copies cost more than one body and two calls.
    private const string Work = """
                                void Work(u8 amount) {
                                    u8 scratch = amount;
                                    scratch += 2;
                                    total += scratch;
                                    total += scratch;
                                    total += scratch;
                                }

                                """;

    [Fact]
    public void A_function_called_twice_whose_copies_cost_more_than_a_body_and_its_calls_is_shared()
    {
        var work = Choice(Work + "void Main() { u8 total = 0; Work(1); Work(2); }", "Work");

        work.Shared.Should().BeTrue();
        work.Copies.Should().Be(2);
        work.SavedBytes.Should().BePositive();
        work.Reason.Should().BeNull();
    }

    [Fact]
    public void A_function_with_one_copy_is_not_listed()
    {
        Decide(Work + "void Main() { u8 total = 0; Work(1); }").Should().BeEmpty();
    }

    [Fact]
    public void A_body_no_larger_than_its_calls_stays_expanded()
    {
        var bump = Choice("void Bump(u8 amount) { total += amount; }\nvoid Main() { u8 total = 0; Bump(1); Bump(2); }", "Bump");

        bump.Shared.Should().BeFalse();
        bump.Reason.Should().Be(SharedBodyChoice.SavesNothing);
    }

    [Fact]
    public void An_inline_function_stays_expanded_with_its_reason()
    {
        var work = Choice(Work.Replace("void Work(u8 amount)", "inline void Work(u8 amount)") + "void Main() { u8 total = 0; Work(1); Work(2); }", "Work");

        work.Shared.Should().BeFalse();
        work.Reason.Should().Be(SharedBodyChoice.Inline);
    }

    // A receiver, a ref parameter and an aggregate parameter name the caller's storage (#1479): the calls that give
    // one variable of Main's share the body compiled for it.
    [Theory]
    [InlineData("void Work(this Box box, u8 amount)", "Work(box, 1); Work(box, 2);", "box")]
    [InlineData("void Work(ref Box box, u8 amount)", "Work(ref box, 1); Work(ref box, 2);", "box")]
    [InlineData("void Work(Box box, u8 amount)", "Work(box, 1); Work(box, 2);", "box")]
    [InlineData("void Work(ref u8 value, u8 amount)", "Work(ref box.value, 1); Work(ref box.value, 2);", "box.value")]
    [InlineData("void Work(this Box box, u8 amount)", "Work(boxes[1], 1); Work(boxes[1], 2);", "boxes[1]")]
    [InlineData("void Work(this Box box, u8 amount)", "Work(pair.right, 1); Work(pair.right, 2);", "pair.right")]
    [InlineData("void Work(this Box box, ref u8 value, u8 amount)", "Work(box, ref pair.left.value, 1); Work(box, ref pair.left.value, 2);", "box|pair.left.value")]
    public void Calls_that_give_the_same_variable_of_main_share_the_body_for_that_storage(string signature, string calls, string storage)
    {
        var work = Choice(Storage + Work.Replace("void Work(u8 amount)", signature) + $"void Main() {{ u8 total = 0; Box box; Box boxes[2]; Pair pair; {calls} }}", "Work");

        work.Shared.Should().BeTrue();
        work.Storage.Should().Equal(storage.Split('|'));
        work.Copies.Should().Be(2);
    }

    [Fact]
    public void Each_storage_has_its_own_body_and_is_chosen_for_by_its_own_calls()
    {
        var choices = Decide(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box box; Pair pair; Work(box, 1); Work(pair.left, 2); Work(box, 3); Work(pair.right, 4); Work(box, 5); }");

        var work = choices.Should().ContainSingle().Subject;
        work.Storage.Should().Equal("box");
        work.Shared.Should().BeTrue();
        work.Copies.Should().Be(3);
    }

    // The elements of an array of Main's are one storage (#3805): the calls that give one chosen at run time, itself
    // or a field of it, share the body compiled for the array's elements, and so do the calls a function called on
    // such an element makes on its own receiver.
    [Theory]
    [InlineData("void Work(this Box box, u8 amount)", "", "u8 i = 1; Work(boxes[i], 1); Work(boxes[i], 2);", "boxes[]")]
    [InlineData("void Work(this Box box, u8 amount)", "", "u8 i = 1; u8 j = 0; Work(boxes[i], 1); Work(boxes[j], 2);", "boxes[]")]
    [InlineData("void Work(this Box box, u8 amount)", "", "u8 i = 1; Work(pairs[i].left, 1); Work(pairs[i + 1].left, 2);", "pairs[].left")]
    [InlineData("void Work(this Box box, u8 amount)", "", "u8 i = 1; Work(pair.both[i], 1); Work(pair.both[i + 1], 2);", "pair.both[]")]
    [InlineData("void Work(this Box box, u8 amount)", "void Twice(this Box box) { Work(box, 1); Work(box, 2); }\n", "u8 i = 1; Twice(boxes[i]);", "boxes[]")]
    [InlineData("void Work(this Box box, ref u8 value, u8 amount)", "", "u8 i = 1; Work(box, ref boxes[i].value, 1); Work(box, ref boxes[i].value, 2);", "box|boxes[].value")]
    public void Calls_that_give_elements_of_one_array_of_main_share_the_body_for_its_elements(string signature, string caller, string calls, string storage)
    {
        var work = Choice(Storage + Work.Replace("void Work(u8 amount)", signature) + caller
            + $"void Main() {{ u8 total = 0; Box box; Box boxes[2]; Pair pairs[2]; Pair pair; {calls} }}", "Work");

        work.Shared.Should().BeTrue();
        work.Storage.Should().Equal(storage.Split('|'));
        work.Copies.Should().Be(2);
    }

    // An element a constant chooses is a variable at an address of its own: its calls keep the body compiled for
    // it, which reaches it without an index, beside the body for the elements chosen at run time.
    [Fact]
    public void A_constant_element_keeps_a_body_of_its_own()
    {
        var program = Parse(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box boxes[2]; u8 i = 1; Work(boxes[i], 1); Work(boxes[0], 2); Work(boxes[i], 3); Work(boxes[0], 4); }");
        var functions = LanguageFrontend.FunctionsByName(program);
        var plan = LanguageFrontend.SharedBodies(functions, new Dictionary<string, string>());
        var calls = functions["Main"].Block.Statements.OfType<ExpressionStatementSyntax>().Select(statement => (FunctionCall)statement.Expression).ToList();

        plan.Choices.Should().HaveCount(2).And.OnlyContain(choice => choice.Shared && choice.Copies == 2);
        plan.Choices.Select(choice => choice.Storage!.Single()).Should().BeEquivalentTo("boxes[0]", "boxes[]");
        calls.Select(call => plan.Of(functions["Work"], call)!.Name).Should().Equal("Work@boxes[]", "Work@boxes[0]", "Work@boxes[]", "Work@boxes[0]");
    }

    // A function that stays expanded is read once for each copy, with the constants the copy's call gives: a
    // parameter used as an index is a constant element there, as in the code a target emits for the copy, and the
    // two copies that give the same constant are two calls on that element.
    [Theory]
    [InlineData("inline void WorkAt(this Pool pool, u8 which, u8 amount) { Work(pool.boxes[which], amount); }")]
    [InlineData("inline void WorkAt(this Pool pool, u8 which, u8 amount) { Through(pool, which, amount); }\ninline void Through(this Pool pool, u8 which, u8 amount) { Work(pool.boxes[which], amount); }")]
    public void A_constant_that_reaches_an_index_through_an_expanded_function_is_a_constant_element(string through)
    {
        var choices = Decide(Storage + "struct Pool { Box boxes[3]; }\n" + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)") + through
            + "\nvoid Main() { u8 total = 0; Pool pool; WorkAt(pool, 1, 5); WorkAt(pool, 2, 6); WorkAt(pool, 1, 7); }");

        var work = choices.Should().ContainSingle(choice => choice.Function == "Work").Subject;
        work.Storage.Should().Equal("pool.boxes[1]");
        work.Copies.Should().Be(2);
        work.Shared.Should().BeTrue();
    }

    // The same function called with a value read at run time is one more call on the array's elements, and a
    // function that is shared reads its parameter from its slot, whatever constant a call gives.
    [Theory]
    [InlineData("inline void WorkAt(this Pool pool, u8 which, u8 amount)", "u8 i = 2; WorkAt(pool, 1, 5); WorkAt(pool, i, 6); WorkAt(pool, i, 7);", "pool.boxes[]")]
    [InlineData("void WorkAt(this Pool pool, u8 which, u8 amount)", "WorkAt(pool, 1, 5); WorkAt(pool, 2, 6); WorkAt(pool, 1, 7); WorkAt(pool, 2, 8);", null)]
    public void An_index_read_at_run_time_through_a_function_is_an_element_of_the_array(string signature, string calls, string? shared)
    {
        var choices = Decide(Storage + "struct Pool { Box boxes[3]; }\n" + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + signature + " { Work(pool.boxes[which], amount); total += which; total += amount; total += which; }\n"
            + $"void Main() {{ u8 total = 0; Pool pool; {calls} }}");

        choices.Where(choice => choice.Function == "Work").Select(choice => (choice.Storage!.Single(), choice.Copies, choice.Shared))
            .Should().Equal(shared is null ? [] : [(shared, 2, true)]);
    }

    // A copy is read with its storage as its call writes it. An expansion captures an index that is not a literal,
    // so the copy at a call that writes one element's index as a cast reaches the element through the capture, and
    // the calls inside it are calls on the array's elements, where those of the copy at the literal are calls on the
    // element.
    [Fact]
    public void A_copy_is_read_with_its_storage_as_its_call_writes_it()
    {
        var choices = Decide(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "inline void Twice(this Box box, u8 amount) { Work(box, amount); Work(box, amount); }\n"
            + "void Main() { u8 total = 0; Box boxes[2]; Twice(boxes[1], 1); Twice(boxes[(u8)1], 2); }");

        choices.Where(choice => choice.Function == "Work").Select(choice => (choice.Storage!.Single(), choice.Copies))
            .Should().BeEquivalentTo([("boxes[1]", 2), ("boxes[]", 2)]);
    }

    // Calls on a constant element the decision keeps expanded, here by what they can cost a frame, stay copies
    // beside a shared body for the array's elements.
    [Fact]
    public void Calls_on_a_constant_element_kept_expanded_do_not_enter_the_arrays_body()
    {
        var program = Parse(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box boxes[2]; u8 i = 1; Work(boxes[i], 1); Work(boxes[i], 2); while (total < 9) { Work(boxes[0], 3); Work(boxes[0], 4); } }");
        var functions = LanguageFrontend.FunctionsByName(program);
        var plan = LanguageFrontend.SharedBodies(functions, new Dictionary<string, string>());
        var hot = ((WhileSyntax)functions["Main"].Block.Statements.Last()).Body.Statements.OfType<ExpressionStatementSyntax>().Select(statement => (FunctionCall)statement.Expression);

        plan.Bodies.Select(body => body.Name).Should().Equal("Work@boxes[]");
        plan.Choices.Should().ContainSingle(choice => !choice.Shared).Which.Reason.Should().Be(SharedBodyChoice.CallsCostMore);
        hot.Select(call => plan.Of(functions["Work"], call)).Should().AllSatisfy(body => body.Should().BeNull());
    }

    // A call writes the index of the element it gives to a slot of the body, before the value parameters' slots that
    // follow it.
    [Fact]
    public void A_call_gives_the_body_for_an_arrays_elements_the_index_of_its_element()
    {
        var program = Parse(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u16 amount)")
            + "void Main() { u8 total = 0; Box boxes[2]; u8 i = 1; Work(boxes[i], 300); Work(boxes[i - 1], 2); }");
        var functions = LanguageFrontend.FunctionsByName(program);
        var plan = LanguageFrontend.SharedBodies(functions, new Dictionary<string, string>());
        var calls = functions["Main"].Block.Statements.OfType<ExpressionStatementSyntax>().Select(statement => (FunctionCall)statement.Expression).ToList();

        var body = plan.Bodies.Should().ContainSingle().Subject;
        calls.Select(call => plan.Of(functions["Work"], call)).Should().AllBeEquivalentTo(body);
        body.StorageRoots.Should().Equal("boxes");
        body.Slots.Should().Equal((SharedBody.SlotName("Work@boxes[]", "box"), "u8"), (SharedBody.SlotName("Work@boxes[]", "amount"), "u16"));
        calls.Select(call => body.OrderedArguments(call).Select(argument => (argument.Slot, argument.Type)).ToList())
            .Should().AllSatisfy(written => written.Should().Equal(body.Slots));
        calls.Select(call => string.Join(" ", body.OrderedArguments(call).Select(argument => LanguageFrontend.SourceText(argument.Value))))
            .Should().Equal("i 300", "i - 1 2");
    }

    // The index is a byte each call writes, as a parameter's is.
    [Fact]
    public void The_index_of_an_element_costs_a_byte_at_each_call()
    {
        var source = Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box boxes[2]; while (total < 9) { Work(boxes[total], 1); Work(boxes[total], 2); } }";

        Choice(source, "Work").CyclesAFrame.Should().Be(2 * (12 + (2 * 4)));
    }

    // The storage is chosen where the program runs and is no element of an array of Main's: a local of the function
    // that calls, spelled like a variable of Main's here, as a receiver and as a ref parameter.
    [Theory]
    [InlineData("void Work(this Box box, u8 amount)", "void Twice() { Box box; Work(box, 1); Work(box, 2); }\n", "Twice();", "?")]
    [InlineData("void Work(this Box box, ref u8 value, u8 amount)", "void Twice() { u8 value = 0; Work(box, ref value, 1); Work(box, ref value, 2); }\n", "Twice();", "box|?")]
    public void Calls_that_give_storage_chosen_at_run_time_stay_expanded_with_the_reason(string signature, string caller, string calls, string storage)
    {
        var work = Choice(Storage + Work.Replace("void Work(u8 amount)", signature) + caller
            + $"void Main() {{ u8 total = 0; Box box; Box boxes[2]; Pair pairs[2]; {calls} }}", "Work");

        work.Shared.Should().BeFalse();
        work.Storage.Should().Equal(storage.Split('|'));
        work.Reason.Should().Be(SharedBodyChoice.StorageChosenAtRunTime);
    }

    // The name would be two variables: the one Main's block declares and the one a block inside it declares.
    [Fact]
    public void A_variable_a_block_of_main_declares_again_is_no_fixed_storage()
    {
        var work = Choice(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box box; { Box box; Work(box, 1); } Work(box, 2); }", "Work");

        work.Shared.Should().BeFalse();
        work.Reason.Should().Be(SharedBodyChoice.StorageChosenAtRunTime);
    }

    // Twice is called once on box, so the two calls it makes on its own receiver are two calls on box, and its call
    // on a field of it is a call on that field of box.
    [Fact]
    public void A_call_inside_a_method_is_bound_to_the_storage_the_method_is_called_on()
    {
        var source = Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)") + """
            void Twice(this Pair pair) { Work(pair.left, 1); Work(pair.left, 2); Work(pair.right, 3); }
            void Main() { u8 total = 0; Pair pair; Twice(pair); Work(pair.right, 4); }
            """;

        var choices = Decide(source);

        choices.Should().HaveCount(2).And.OnlyContain(choice => choice.Function == "Work" && choice.Shared && choice.Copies == 2);
        choices.Select(choice => choice.Storage!.Single()).Should().Equal("pair.left", "pair.right");
    }

    // A parameter of a shared body takes bytes of RAM no other variable shares. A target whose RAM has no room for
    // them asks again, and what has no parameter is still shared.
    [Fact]
    public void Without_room_for_parameters_only_the_functions_that_have_none_are_shared()
    {
        var source = Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + Work.Replace("void Work(u8 amount)", "void Rest(this Box box)").Replace("amount", "box.value")
            + "void Main() { u8 total = 0; Box box; Work(box, 1); Work(box, 2); Rest(box); Rest(box); }";

        var choices = Plan(source, room: SharedBodyRoom.WithoutParameters).Choices.ToDictionary(choice => choice.Function);

        choices["Work"].Shared.Should().BeFalse();
        choices["Work"].Reason.Should().Be(SharedBodyChoice.NoRoomForParameters);
        choices["Rest"].Shared.Should().BeTrue();
        Plan(source).Choices.Should().OnlyContain(choice => choice.Shared);
    }

    // A target that keeps shared bodies where they do not fit asks again with no room, and every function is a copy.
    [Fact]
    public void Without_room_for_bodies_nothing_is_shared()
    {
        var source = Storage + Work.Replace("void Work(u8 amount)", "void Rest(this Box box)").Replace("amount", "box.value")
            + "void Main() { u8 total = 0; Box box; Rest(box); Rest(box); }";

        var plan = Plan(source, room: SharedBodyRoom.None);

        plan.Bodies.Should().BeEmpty();
        plan.Choices.Should().ContainSingle().Which.Reason.Should().Be(SharedBodyChoice.NoRoomForBodies);
        Plan(source).Bodies.Should().ContainSingle();
    }

    // A target whose calls go through a helper gives what they cost: the same function in the same loop is shared
    // where a call is plain and a copy where it costs four times as much.
    [Fact]
    public void A_call_costs_a_frame_what_the_target_says()
    {
        var source = "void Large(u8 amount) {\n" + string.Concat(Enumerable.Repeat("    total += amount;\n", 12)) + "}\n"
            + "void Main() { u8 total = 0; while (total < 9) { Large(1); Large(2); } }";

        var plain = Plan(source).Choices.Single();
        var throughAHelper = Plan(source, callCycles: 4 * LanguageFrontend.PlainCallCycles).Choices.Single();

        plain.CyclesAFrame.Should().Be(2 * (12 + 4));
        throughAHelper.CyclesAFrame.Should().Be(2 * (48 + 4));
        throughAHelper.SavedBytes.Should().Be(plain.SavedBytes).And.BeInRange(2 * plain.CyclesAFrame, (2 * throughAHelper.CyclesAFrame) - 1);
        plain.Shared.Should().BeTrue();
        throughAHelper.Shared.Should().BeFalse();
        throughAHelper.Reason.Should().Be(SharedBodyChoice.CallsCostMore);
    }

    // A target places a body's locals above those live at its calls, so it emits a body after every body that calls it.
    [Fact]
    public void The_bodies_are_listed_after_the_bodies_that_call_them()
    {
        var source = Storage + Work.Replace("void Work(u8 amount)", "void Inner(this Box box, u8 amount)") + """
            void Middle(this Box box) { Inner(box, 1); Inner(box, 2); total += 1; total += 2; total += 3; total += 4; }
            void Alone(this Box box) { total += 5; total += 6; total += 7; total += 8; total += 9; }
            void Main() { u8 total = 0; Box box; Alone(box); Inner(box, 3); Middle(box); Alone(box); Middle(box); }
            """;

        var bodies = Plan(source).Bodies.Select(body => body.Name).ToList();

        bodies.Should().BeEquivalentTo("Alone@box", "Middle@box", "Inner@box");
        bodies.IndexOf("Middle@box").Should().BeLessThan(bodies.IndexOf("Inner@box"));
    }

    // A call that gives the storage a body is shared for enters it, and only such a call: the plan answers each call
    // as its expansion writes it.
    [Fact]
    public void The_plan_gives_a_call_the_body_shared_for_its_storage()
    {
        var program = Parse(Storage + Work.Replace("void Work(u8 amount)", "void Work(this Box box, u8 amount)")
            + "void Main() { u8 total = 0; Box box; Box other; Work(box, 1); Work(box, 2); Work(other, 3); }");
        var functions = LanguageFrontend.FunctionsByName(program);
        var plan = LanguageFrontend.SharedBodies(functions, new Dictionary<string, string>());
        var calls = functions["Main"].Block.Statements.OfType<ExpressionStatementSyntax>().Select(statement => (FunctionCall)statement.Expression).ToList();

        var entered = calls.Select(call => plan.Of(functions["Work"], call)?.Name).ToList();

        entered.Should().Equal("Work@box", "Work@box", null);
        var body = plan.Bodies.Should().ContainSingle().Subject;
        body.Slots.Should().Equal((SharedBody.SlotName("Work@box", "amount"), "u8"));
    }

    [Fact]
    public void A_reason_from_the_layer_above_keeps_a_function_expanded()
    {
        var work = Choice(
            Work + "void Main() { u8 total = 0; Work(1); Work(2); }",
            "Work",
            new Dictionary<string, string> { ["Work"] = "it draws sprites" });

        work.Shared.Should().BeFalse();
        work.Reason.Should().Be("it draws sprites");
    }

    [Fact]
    public void Enum_and_word_parameters_share()
    {
        var source = "enum Mode { Idle, Run }\n" + Work.Replace("void Work(u8 amount)", "void Work(Mode mode, i16 far, u8 amount)")
            + "void Main() { u8 total = 0; Work(Mode.Idle, 300, 1); Work(Mode.Run, 400, 2); }";

        Choice(source, "Work").Shared.Should().BeTrue();
    }

    // Sharing a function leaves one copy of what it calls: its callee is decided with the copies its callers leave.
    [Fact]
    public void A_function_called_once_from_a_shared_body_has_one_copy()
    {
        var source = Work + "void Outer(u8 amount) { Work(amount); total += 1; }\nvoid Main() { u8 total = 0; Outer(1); Outer(2); }";

        var choices = Decide(source);

        choices.Should().ContainSingle().Which.Should().Match<SharedBodyChoice>(choice => choice.Function == "Outer" && choice.Shared);
    }

    // An expanded caller copies what it calls: two calls of a function that cannot share are two copies of its callee.
    [Fact]
    public void A_function_called_from_an_expanded_function_has_that_functions_copies()
    {
        var source = Work + "inline void Outer(u8 amount) { Work(amount); }\nvoid Main() { u8 total = 0; Outer(1); Outer(2); }";

        var work = Choice(source, "Work");

        work.Copies.Should().Be(2);
        work.Shared.Should().BeTrue();
    }

    // A value-returning function is expanded where it is called, with the calls it makes.
    [Fact]
    public void Calls_through_a_value_returning_function_count()
    {
        var source = Work + "u8 Twice(u8 amount) { Work(amount); return amount; }\nvoid Main() { u8 total = 0; total = Twice(1); total = Twice(2); }";

        var choices = Decide(source);

        choices.Should().ContainSingle(choice => choice.Function == "Work").Which.Copies.Should().Be(2);
        choices.Should().NotContain(choice => choice.Function == "Twice");
    }

    // A call is a copy wherever it sits, in every statement form a target compiles.
    [Theory]
    [InlineData("{ Work(1); }")]
    [InlineData("if (total == 1) { Work(1); }")]
    [InlineData("if (total == 0) { total = 2; } else { Work(1); }")]
    [InlineData("while (total == 1) { Work(1); }")]
    [InlineData("do { Work(1); } while (total == 1);")]
    [InlineData("for (u8 i = 0; i < 2; i++) { Work(1); }")]
    [InlineData("for (u8 i in 0..2) { Work(1); }")]
    [InlineData("switch (total) { case 1 { Work(1); } }")]
    [InlineData("switch (total) { case 0 { total = 2; } default { Work(1); } }")]
    public void A_call_counts_wherever_it_sits(string secondCall)
    {
        Choice(Work + $"void Main() {{ u8 total = 0; Work(1); {secondCall} }}", "Work").Copies.Should().Be(2);
    }

    [Fact]
    public void A_call_a_constant_condition_removes_is_not_a_copy()
    {
        Decide(Work + "void Main() { u8 total = 0; Work(1); if (false) { Work(2); } }").Should().BeEmpty();
    }

    // The same body and calls, outside every loop and in the loop a game's frames run in: there each call can cost
    // every frame, and this body saves too little for that.
    [Theory]
    [InlineData("Work(1); Work(2);", true, 0)]
    [InlineData("while (total < 9) { Work(1); Work(2); }", false, 32)]
    [InlineData("do { Work(1); Work(2); } while (total < 9);", false, 32)]
    [InlineData("for (u8 i = 0; i < 9; i++) { Work(1); Work(2); }", false, 32)]
    [InlineData("for (u8 i in 0..9) { Work(1); Work(2); }", false, 32)]
    [InlineData("while (total < 9) { u8 i = 0; while (i < 2) { Work(1); Work(2); i++; } }", false, 256)]
    public void Calls_in_a_loop_cost_the_frame_and_a_small_saving_does_not_pay_them(string calls, bool shared, int cycles)
    {
        var work = Choice(Work + $"void Main() {{ u8 total = 0; {calls} }}", "Work");

        work.CyclesAFrame.Should().Be(cycles);
        work.Shared.Should().Be(shared);
        if (!shared)
        {
            work.Reason.Should().Be(SharedBodyChoice.CallsCostMore);
        }
    }

    [Fact]
    public void Nested_loop_estimates_leave_room_for_the_work_between_calls()
    {
        var source = Work + """
            void Scan(u8 amount) {
                for (u8 k in 0..128) { Work(amount); Work(k); Work(total); }
            }
            void Main() {
                u8 total = 0;
                while (true) {
                    for (u8 i in 0..80) {
                        for (u8 j in 0..80) {
                            Scan(i); Scan(j); Scan(total); Scan(i);
                        }
                    }
                }
            }
            """;

        var scan = Choice(source, "Scan");

        scan.CyclesAFrame.Should().BeInRange(1, 29_780);
        scan.Shared.Should().BeTrue();
    }

    [Fact]
    public void A_cold_loop_folded_out_of_the_hot_calls_does_not_discount_their_price()
    {
        var source = Work + """
            void Scan(bool full) {
                if (full) {
                    for (u8 k in 0..128) { Work(k); Work(total); }
                }
                total++;
            }
            void Main() {
                u8 total = 0;
                Scan(true); Scan(true);
                while (true) {
                    for (u8 i in 0..80) { Scan(false); }
                }
            }
            """;

        var shortCalls = Choice(source, "Scan");
        var fullCalls = Choice(source.Replace("Scan(false)", "Scan(true)"), "Scan");

        shortCalls.Reason.Should().Be(SharedBodyChoice.CallsCostMore);
        shortCalls.CyclesAFrame.Should().BeGreaterThan(fullCalls.CyclesAFrame);
    }

    [Fact]
    public void A_large_body_called_in_the_frame_loop_is_shared()
    {
        var large = "void Large(u8 amount) {\n" + string.Concat(Enumerable.Repeat("    total += amount;\n", 12)) + "}\n";

        var choice = Choice(large + "void Main() { u8 total = 0; while (total < 9) { Large(1); Large(2); } }", "Large");

        choice.Shared.Should().BeTrue();
        choice.CyclesAFrame.Should().Be(32);
    }

    // A call in a loop inside the frame's loop runs several times a frame, through the functions that reach it too:
    // as often as a loop that counts with constants counts, and 8 times for any other loop.
    [Theory]
    [InlineData("for (u8 i in 0..4) { Work(i); }", 4)]
    [InlineData("for (u8 i = 0; i < 20; i += 5) { Work(i); }", 4)]
    [InlineData("for (u8 i in 2..2) { Work(i); }", 0)]
    [InlineData("for (u8 i in 0..4) { Work(i); i = 0; }", 8)]
    [InlineData("for (u8 i in 0..limit) { Work(i); }", 8)]
    [InlineData("u8 i = 0; while (i < 4) { Work(i); i++; }", 8)]
    public void A_nested_loop_multiplies_what_a_call_costs_a_frame_by_its_passes(string loop, int passes)
    {
        var source = Work + $$"""
                              u8 limit;
                              inline void Each() { {{loop}} }
                              inline void Once() { Work(9); }
                              void Main() { u8 total = 0; while (total < 9) { Each(); Once(); } }
                              """;

        Choice(source, "Work").CyclesAFrame.Should().Be((passes + 1) * 16);
    }

    // The loop a game's frames run in counts once a frame, whether or not it counts with constants.
    [Fact]
    public void The_outermost_loop_counts_once_a_frame_whatever_it_counts()
    {
        Choice(Work + "void Main() { u8 total = 0; for (u8 frame in 0..200) { Work(1); Work(2); } }", "Work").CyclesAFrame.Should().Be(32);
    }

    [Fact]
    public void A_word_parameter_costs_two_bytes_at_each_call()
    {
        var source = Work.Replace("void Work(u8 amount)", "void Work(u16 amount)") + "void Main() { u8 total = 0; while (total < 9) { Work(1); Work(2); } }";

        Choice(source, "Work").CyclesAFrame.Should().Be(2 * (12 + (2 * 4)));
    }

    // A returned expression large enough that two copies cost more than one body, two calls and the result's bytes.
    private const string Mix = "u8 Mix(u8 a, u8 b) => (u8)((((a + b) * 3) + ((a ^ b) & 7) + (a - b) + (a | b)) & 127);\n";

    // A function that returns a value is chosen for as a void one is (#3819): one body, its value handed back in a
    // slot of the function's type that each call reads.
    [Fact]
    public void A_value_function_called_twice_whose_copies_cost_more_than_a_body_and_its_calls_is_shared()
    {
        var plan = Plan(Mix + "void Main() { u8 x = 1; u8 first = Mix(x, 2); u8 second = Mix(first, x); }");

        var mix = plan.Choices.Should().ContainSingle(choice => choice.Function == "Mix").Subject;
        mix.Shared.Should().BeTrue();
        mix.Copies.Should().Be(2);
        mix.SavedBytes.Should().BePositive();
        plan.Bodies.Should().ContainSingle().Which.Result.Should().Be(("$result$Mix", "u8"));
    }

    [Fact]
    public void A_value_function_no_larger_than_its_calls_stays_expanded()
    {
        var sum = Choice("u8 Sum(u8 a, u8 b) => (u8)(a + b);\nvoid Main() { u8 x = 1; u8 first = Sum(x, 2); u8 second = Sum(first, x); }", "Sum");

        sum.Shared.Should().BeFalse();
        sum.Reason.Should().Be(SharedBodyChoice.SavesNothing);
    }

    // A function that only reads a field stays a copy, which is the read itself, however many nodes the estimate
    // counts for an element chosen at run time.
    [Fact]
    public void A_value_function_that_returns_a_field_stays_expanded()
    {
        var source = Storage + "bool Holds(this Box box) => (bool)box.value;\n"
                     + "void Main() { Box boxes[4]; u8 i = 1; bool first = Holds(boxes[i]); i += 1; bool second = Holds(boxes[i]); }";

        var holds = Choice(source, "Holds");

        holds.Shared.Should().BeFalse();
        holds.Reason.Should().Be(SharedBodyChoice.ReadsStorage);
    }

    // The result costs a call what a parameter of its size costs, and a frame twice that: the body stores it and the
    // call loads it.
    [Theory]
    [InlineData("u8", "u8", 2 * (12 + (2 * 4) + (1 * 8)))]
    [InlineData("u16", "u16", 2 * (12 + (2 * 4) + (2 * 8)))]
    public void A_value_functions_result_is_priced_by_its_bytes(string type, string cast, int cyclesAFrame)
    {
        var source = Mix.Replace("u8 Mix", type + " Mix").Replace("(u8)(", $"({cast})(")
                     + $"void Main() {{ u8 x = 1; {type} total = 0; while (x < 9) {{ total = Mix(x, 2); total = Mix(x, 3); }} }}";

        Choice(source, "Mix").CyclesAFrame.Should().Be(cyclesAFrame);
    }

    // Each byte of the result costs a call 4 bytes, as a parameter's does.
    [Fact]
    public void A_wider_result_saves_less_at_each_call()
    {
        const string calls = "void Main() { u8 x = 1; u16 first = Mix(x, 2); u16 second = Mix(x, 3); }";

        var narrow = Choice(Mix + calls, "Mix");
        var wide = Choice(Mix.Replace("u8 Mix", "u16 Mix").Replace("(u8)(", "(u16)(") + calls, "Mix");

        wide.Bytes.Should().Be(narrow.Bytes);
        wide.SavedBytes.Should().Be(narrow.SavedBytes - (2 * 4));
    }

    // The result's slot takes RAM as a parameter's does: a program with no room for the slots keeps the function
    // expanded, though it has no parameter.
    [Fact]
    public void A_value_function_without_parameters_stays_expanded_when_there_is_no_room_for_slots()
    {
        var source = "u8 Sum() => (u8)(total + total + total + total + total + total + total + total + total + total + total + total);\n"
                     + "void Main() { u8 total = 1; u8 first = Sum(); total += 1; u8 second = Sum(); }";

        Plan(source).Choices.Should().ContainSingle().Which.Shared.Should().BeTrue();
        Plan(source, room: SharedBodyRoom.WithoutParameters).Choices.Should().ContainSingle().Which.Reason.Should().Be(SharedBodyChoice.NoRoomForParameters);
    }

    // A value method on a pool's slot chosen at run time shares the body for the array's elements, as a void one
    // does (#3805), with the element's index in a slot beside the result's.
    [Fact]
    public void A_value_method_on_an_element_chosen_at_run_time_shares_the_body_for_the_arrays_elements()
    {
        var source = Storage + Mix.Replace("u8 Mix(u8 a, u8 b)", "u8 Mix(this Box box, u8 a, u8 b)").Replace("(a | b)", "(box.value | b)")
                     + "void Main() { Box boxes[4]; u8 i = 1; u8 first = Mix(boxes[i], i, 2); i += 1; u8 second = Mix(boxes[i], first, i); }";

        var plan = Plan(source);

        var mix = plan.Choices.Should().ContainSingle(choice => choice.Function == "Mix").Subject;
        mix.Shared.Should().BeTrue();
        mix.Storage.Should().Equal("boxes[]");
        plan.Bodies.Should().ContainSingle().Which.Slots.Select(slot => slot.Name).Should().Contain("$parameter$Mix@boxes[]$box");
    }

    // A value function computed by statements reaches the decision as its result form (#3825), which is chosen for
    // as any function is: a call writes a slot for each parameter the function declares and none for the result,
    // which the body leaves in the result's slot and the call then stores in the local it fills. The result costs a
    // call what a parameter's byte costs. Its calls are statements, so none keeps a slot on the stack for an argument
    // that calls a function, as a call inside an expression does. The function's last return only stores: the body
    // ends there.
    [Fact]
    public void A_value_function_computed_by_statements_is_shared_with_its_result_in_a_slot_each_call_stores()
    {
        const string source = """
                              u8 Scale(u8 a, u8 b)
                              {
                                  if (a > b) { return (u8)(a - b); }
                                  u8 total = 0;
                                  for (u8 i = 0; i < b; i += 1) { total += a; }
                                  return (u8)(total + b);
                              }
                              u8 Twice(u8 v) => (u8)(v + v);
                              void Main() { u8 x = 3; u8 first = Scale(x, 2); u8 second = 0; second = Scale(first, x); u8 third = Scale(x, Twice(first)); }
                              """;
        var program = Prepared.FinalizedUnprepared(Parse(source)).Program;

        var plan = LanguageFrontend.SharedBodies(
            LanguageFrontend.FunctionsByName(program),
            new Dictionary<string, string>(),
            new(LanguageFrontend.PlainCallCycles),
            SharedBodyRoom.All);

        var body = plan.Bodies.Should().ContainSingle().Subject;
        var choice = plan.Choices.Should().ContainSingle().Subject;
        var calls = program.Functions.Single(function => function.Name == "Main").Block.Statements
            .OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Expression)
            .OfType<FunctionCall>()
            .Where(call => call.Name == body.Function.Name)
            .ToList();
        body.Result.Should().Be(($"$result${body.Name}", "u8"));
        body.Slots.Should().Equal(($"$parameter${body.Name}$a", "u8"), ($"$parameter${body.Name}$b", "u8"));
        calls.Select(call => body.OrderedArguments(call).Select(argument => argument.Slot))
            .Should().AllSatisfy(written => written.Should().Equal(body.Slots.Select(slot => slot.Name)));
        calls.Select(call => Assert.IsType<AssignmentSyntax>(body.Returned(call)!.Expression))
            .Select(store => (Assert.IsType<IdentifierLValue>(store.Left).Identifier, Assert.IsType<IdentifierSyntax>(store.Right).Identifier))
            .Should().Equal(("first", body.Result!.Value.Name), ("second", body.Result!.Value.Name), ("third", body.Result!.Value.Name));
        body.Expand().Statements[^1].Should().BeOfType<ExpressionStatementSyntax>("the function's last return stores its value and ends the body, with no jump to its end");
        (choice.Function, choice.Shared, choice.Copies).Should().Be((body.Function.Name, true, 3));
        choice.SavedBytes.Should().Be((2 * choice.Bytes) - (3 * (4 + (4 * 3))) - 1);
    }

    // A constant argument that fixes array addresses and shift counts (such as Input.Count's button) makes each
    // expanded copy smaller and faster than one shared body that indexes and shifts at run time: the decision keeps
    // it expanded without inline, while calls with run-time arguments still share.
    [Fact]
    public void A_function_whose_constant_arguments_fix_array_addresses_and_shifts_stays_expanded()
    {
        const string body = """
                            static class Pad { static u8 held; static u8 holds[8]; }
                            u8 Bit(u8 button) => (u8)(1 << button);
                            void Count(u8 button)
                            {
                                if ((Pad.held & Bit(button)) == 0)
                                {
                                    Pad.holds[button] = 0;
                                }
                                else if (Pad.holds[button] != 255)
                                {
                                    Pad.holds[button] += 1;
                                }
                            }
                            """;
        const string constantCalls = body + """
                            void Main()
                            {
                                while (true)
                                {
                                    Count(0); Count(1); Count(2); Count(3);
                                    Count(4); Count(5); Count(6); Count(7);
                                }
                            }
                            """;
        const string runtimeCalls = body + """
                            void Main()
                            {
                                u8 a = 0; u8 b = 1;
                                Count(a); Count(b); Count(a); Count(b);
                            }
                            """;

        var constant = Choice(constantCalls, "Count");
        var runtime = Choice(runtimeCalls, "Count");

        constant.Shared.Should().BeFalse();
        constant.Reason.Should().BeOneOf(SharedBodyChoice.SavesNothing, SharedBodyChoice.CallsCostMore);
        runtime.Shared.Should().BeTrue();
    }

    // When every call passes a constant that prunes a large arm of the body, the copies only contain the taken arm
    // while one shared body must hold every arm: the decision prices the copies by what each copy compiles.
    [Fact]
    public void A_function_whose_constant_arguments_prune_branches_is_priced_by_its_folded_copies()
    {
        const string source = """
                              static class Sink { static u8 a; static u8 b; }
                              void Choose(bool heavy)
                              {
                                  if (heavy)
                                  {
                                      Sink.a += 1; Sink.a += 2; Sink.a += 3; Sink.a += 4;
                                      Sink.b += 1; Sink.b += 2; Sink.b += 3; Sink.b += 4;
                                  }
                                  else
                                  {
                                      Sink.a = 1;
                                  }
                              }
                              void Main() { Choose(false); Choose(false); }
                              """;

        var choice = Choice(source, "Choose");

        choice.Shared.Should().BeFalse();
        choice.Reason.Should().Be(SharedBodyChoice.SavesNothing);
    }

    // An extern intrinsic that a target lowers inline contributes its target-supplied byte estimate to callers' body
    // sizes (#3486): without the estimate the wrapper looks too small to share, and with it the wrapper is shared.
    [Fact]
    public void An_inline_lowered_extern_intrinsic_contributes_its_bytes_to_shared_body_sizing()
    {
        const string source = """
                              extern void heavy_intrinsic();
                              void Present() { heavy_intrinsic(); }
                              void Main() { while (true) { Present(); Present(); } }
                              """;

        var withoutSize = Plan(source, callCycles: 50).Choices.Single();
        var withSize = Plan(source, callCycles: 50, externBytes: function => function.Name == "heavy_intrinsic" ? 1500 : 0).Choices.Single();

        withoutSize.Shared.Should().BeFalse();
        withSize.Shared.Should().BeTrue();
        withSize.Bytes.Should().BeGreaterThanOrEqualTo(1500);
    }

    // Mutually exclusive branches that each perform run-time indexing (such as TextLine.Layout's radix branch) do
    // not add their run-time-index cycles together: a call only runs one arm, so a constant branch selector does not
    // falsely charge the shared body for both arms' run-time indexing.
    [Fact]
    public void Mutually_exclusive_branches_do_not_sum_runtime_index_cycles_against_a_shared_body()
    {
        const string source = """
                              static class Formatter { static u8 digits[5]; static u8 count; }
                              void Emit(u8 radix, u8 n)
                              {
                                  Formatter.count = 0;
                                  if (radix == 16)
                                  {
                                      Formatter.digits[Formatter.count] = n; Formatter.count += 1;
                                      Formatter.digits[Formatter.count] = n; Formatter.count += 1;
                                  }
                                  else
                                  {
                                      Formatter.digits[Formatter.count] = n; Formatter.count += 1;
                                      Formatter.digits[Formatter.count] = n; Formatter.count += 1;
                                      Formatter.digits[Formatter.count] = n; Formatter.count += 1;
                                  }
                              }
                              void Main()
                              {
                                  u8 x = 3;
                                  while (true)
                                  {
                                      Emit(10, x);
                                      Emit(10, x);
                                      Emit(10, x);
                                      Emit(10, x);
                                  }
                              }
                              """;

        var choice = Choice(source, "Emit");

        choice.CyclesAFrame.Should().Be(4 * (LanguageFrontend.PlainCallCycles + (4 * 2)));
    }

    // A function that writes to its own by-value parameter (such as Screen.Play clamping frames) binds the constant
    // argument in a local during copy measurement rather than substituting a literal into the assignment lvalue.
    [Fact]
    public void A_function_that_assigns_a_by_value_parameter_measures_constant_calls_without_error()
    {
        const string source = """
                              static class State { static u8 last; }
                              void Play(u8 frames)
                              {
                                  if (frames == 0) { frames = 1; }
                                  State.last = frames;
                                  State.last += frames;
                                  State.last += frames;
                                  State.last += frames;
                              }
                              void Main()
                              {
                                  Play(20);
                                  Play(10);
                              }
                              """;

        var choice = Choice(source, "Play");

        choice.Shared.Should().BeTrue();
    }

    // Constant arguments that fold array indexes into direct addresses save both the extra bytes and the extra
    // per-call cycles of run-time indexing, keeping small indexed helpers expanded even without shifts.
    [Fact]
    public void A_function_whose_constant_arguments_fix_array_addresses_without_shifts_stays_expanded()
    {
        const string source = """
                              static class Counters { static u8 values[8]; }
                              void Bump(u8 slot)
                              {
                                  if (Counters.values[slot] < 255) { Counters.values[slot] += 1; }
                                  else { Counters.values[slot] = 0; }
                              }
                              void Main()
                              {
                                  while (true)
                                  {
                                      Bump(0);
                                      Bump(1);
                                      Bump(2);
                                      Bump(3);
                                  }
                              }
                              """;

        var choice = Choice(source, "Bump");

        choice.Shared.Should().BeFalse();
        choice.CyclesAFrame.Should().BeGreaterThan(4 * (LanguageFrontend.PlainCallCycles + 4));
    }

    // A value parameter that never appears in the folded body and receives constants at every call takes no slot;
    // one that receives a non-constant expression keeps its slot so caller evaluation is not dropped.
    [Fact]
    public void An_unused_value_parameter_with_constant_arguments_takes_no_slot()
    {
        const string source = """
                              static class Sink { static u8 n; }
                              void Work(u8 used, u8 deadConst, u8 deadRuntime)
                              {
                                  Sink.n += used;
                                  Sink.n += used;
                                  Sink.n += used;
                                  Sink.n += used;
                                  Sink.n += used;
                              }
                              void Main()
                              {
                                  u8 x = 1;
                                  u8 y = 2;
                                  Work(x, 0, y);
                                  Work(x + 1, 0, y + 1);
                              }
                              """;

        var body = Plan(source).Bodies.Should().ContainSingle(each => each.Function.Name == "Work").Subject;
        var slots = body.Slots.Select(slot => slot.Name).ToList();

        slots.Should().Contain(SharedBody.SlotName("Work", "used"));
        slots.Should().NotContain(SharedBody.SlotName("Work", "deadConst"));
        slots.Should().Contain(SharedBody.SlotName("Work", "deadRuntime"));
    }

    private static SharedBodyChoice Choice(string source, string function, IReadOnlyDictionary<string, string>? expanded = null) =>
        Decide(source, expanded).Should().ContainSingle(choice => choice.Function == function).Subject;

    private static IReadOnlyList<SharedBodyChoice> Decide(string source, IReadOnlyDictionary<string, string>? expanded = null) =>
        Plan(source, expanded).Choices;

    private static SharedBodyPlan Plan(
        string source,
        IReadOnlyDictionary<string, string>? expanded = null,
        int callCycles = LanguageFrontend.PlainCallCycles,
        SharedBodyRoom room = SharedBodyRoom.All,
        Func<FunctionSyntax, int>? externBytes = null)
    {
        var program = Parse(source);
        return LanguageFrontend.SharedBodies(
            LanguageFrontend.FunctionsByName(program),
            expanded ?? new Dictionary<string, string>(),
            new(callCycles),
            room,
            externBytes);
    }

    private static ProgramSyntax Parse(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        parsed.IsSuccess.Should().BeTrue(parsed.IsFailure ? parsed.Error.Message : string.Empty);
        return parsed.Value;
    }
}
