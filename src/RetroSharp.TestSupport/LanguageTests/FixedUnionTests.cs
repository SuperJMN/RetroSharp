namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// Fixed unions on every target that runs them: construction, copies, captures, projected
/// interfaces and runtime indices compute what they read as, take the storage and CPU work of the
/// tagged storage written by hand, and leave the stack balanced. Each target project derives a
/// sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class FixedUnionTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Union_projected_interfaces_execute_closed_dispatch_through_generic_aggregate_storage() =>
        Target.RunToDone(ProjectedInterfaceSource).AssertValues("slotValue=8 boxValue=10 localValue=6");

    [Fact]
    public void Runtime_indexed_projected_ref_member_mutates_the_selected_payload_and_argument() =>
        Target.RunToDone(ProjectedRefParameterSource).AssertValues("selectedValue=7 amount.value=6");

    [Fact]
    public void Fixed_unions_execute_construction_copy_mutation_expression_statement_array_and_generic_cases() =>
        Target.RunToDone(Source).AssertValues(
            "before=4 after=9 copied=9 arrayRead=7 genericRead=4 directRead=4 returnedRead=4 receiverRead=5 loopIndex=2 loopRead=7 "
            + "defaultRead=0 unionSize=4 mode.__rs_union_tag=1 mode.__rs_union_payload_1=0 mode.__rs_union_payload_2=0");

    // Draw also names an unrelated SDK instance method. Both calls pass a case to a receiver function
    // whose signature varies by target, then select an overload by the type of its result.
    [Theory]
    [InlineData("Draw")]
    [InlineData("Zig")]
    public void A_receiver_conversion_preserves_the_value_and_selects_the_following_overload(string name) =>
        Target.RunToDone($$"""
            import RetroSharp.Portable2D;
            struct Hero { u8 hp; }
            struct Lamp { u8 x; }
            union Either(Hero, Lamp);
            u8 Read(Either u) => u switch { Hero hero => hero.hp, Lamp lamp => lamp.x };
            [target("gb")] u8 {{name}}(this Either u, u8 x) => Read(u);
            [target("nes")] u8 {{name}}(this Either u, i16 x) => Read(u);
            u8 Inspect<T>(T hero, u8 value) => value;
            u8 Inspect<T>(T hero, i16 value) => 0;
            void Main()
            {
                Video.Init();
                Hero h = { hp: 7 };
                let z = {{name}}(h, 1);
                u8 result = Inspect(h, z);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """).AssertValues("result=7");

    [Fact]
    public void Fixed_union_has_the_same_storage_shape_and_proportional_cpu_cost_as_handwritten_tagged_storage()
    {
        var union = Target.Build(UnionEquivalenceSource);
        var handwritten = Target.Build(HandwrittenEquivalenceSource);

        Target.RunToDone(union).AssertValues("result=9");
        Target.RunToDone(handwritten).AssertValues("result=9");
        Assert.Equal(4, union.StorageSpan("mode"));
        Assert.Equal(4, handwritten.StorageSpan("mode"));
        AssertProportionalCpuWork(union, handwritten);
    }

    [Fact]
    public void Projected_character_slot_matches_handwritten_tag_dispatch_in_behavior_storage_and_cpu_budget()
    {
        var projected = Target.Build(ProjectedEquivalenceSource);
        var handwritten = Target.Build(ProjectedHandwrittenEquivalenceSource);
        var lowered = Target.Lower(ProjectedEquivalenceSource);

        Target.RunToDone(projected).AssertValues("result=8");
        Target.RunToDone(handwritten).AssertValues("result=8");
        Assert.Equal(8, projected.StorageSpan("slots"));
        Assert.Equal(8, handwritten.StorageSpan("slots"));
        Assert.Equal(4, projected.StorageStride("slots"));
        Assert.Equal(4, handwritten.StorageStride("slots"));
        AssertProportionalCpuWork(projected, handwritten);
        Assert.Empty(lowered.Interfaces);
        Assert.Empty(lowered.Unions);
        Assert.DoesNotContain(lowered.Structs, structure => structure.Conformances.Count != 0);
        Assert.DoesNotContain(lowered.Functions.SelectMany(function => function.Parameters), parameter => parameter.Type == "Character");
        Assert.Equal(4, Assert.Single(lowered.Structs, structure => structure.Name == "CharacterSlot").ExplicitSize);
    }

    [Fact]
    public void Representative_fixed_union_state_sample_transitions_without_parallel_tag_storage()
    {
        var sourcePath = TestRepository.File("samples/fixed-union-state/fixed-union-state.rcs");
        var build = Target.Build(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var run = Target.Run(build);

        run.RunFrames(70);

        run.AssertValues("score=121");
        Assert.DoesNotContain(build.Variables, variable => variable.Name is "tag" or "playingPayload" or "completePayload");
    }

    [Fact]
    public void Mutable_union_indices_execute_once_and_balance_the_stack() =>
        Assert.Equal(0, CheckMutableIndices(Target).StackDepth);

    internal static ProgramRun CheckMutableIndices(ITargetUnderTest target)
    {
        var build = target.Build(EvaluationAndInlineSource);
        var run = target.RunToDone(build);

        run.AssertValues("switchRead=6 bridgedRead=6 result=7 copiedRead=7 observed.value=9 directRead=9 continued=1");
        return run;
    }

    [Fact]
    public void Union_valued_field_initializers_and_runtime_indexed_access_execute() =>
        Target.RunToDone(UnionFieldArraySource).AssertValues("observed=7");

    // The alias's index is a case field, whose bytes the next case written over the union reuses (#3725).
    [Fact]
    public void An_alias_selected_by_a_case_field_keeps_its_element_when_the_union_changes_case() =>
        Target.RunToDone(AliasAcrossCaseChangeSource).AssertValues("picked=7 other=0");

    // A for loop whose union initializer reads an element through an index capture releases it once (#2929).
    [Fact]
    public void Conditional_and_loop_union_captures_preserve_control_flow()
    {
        var run = Target.RunToDone(ConditionalCaptureSource);

        run.AssertValues("andValue=0 orValue=1 conditional=9 rangeCount=2 nested=5 forCount=6");
        Assert.Equal(0, run.StackDepth);
    }

    [Fact]
    public void Parameterized_inline_helper_substitutes_transient_union_capture_indices_once()
    {
        var run = Target.RunToDone(ParameterizedCaptureSource);

        run.AssertValues("direct.value=7 dynamic.value=7 counter.value=1");
        Assert.Equal(0, run.StackDepth);
    }

    // A value helper that returns from a case of a switch over a captured union value releases the capture on that path
    // too (#2986): called four times, it leaves the stack as it found it.
    [Fact]
    public void A_value_helper_returning_from_a_captured_case_balances_the_stack()
    {
        var run = Target.RunToDone("""
            import RetroSharp.Portable2D;
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            u8 Pick(u8 index)
            {
                A first = { value: 7 };
                B second = { value: 3 };
                U values[2] = [first, second];
                switch (values[index])
                {
                    case A selected { if (selected.value == 7) { return selected.value; } }
                    case B other { }
                }
                return 1;
            }
            void Main()
            {
                Video.Init();
                u8 sum = 0;
                for (u8 k = 0; k < 4; k++) { sum = sum + Pick(k & 1); }
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """);

        run.AssertValues("sum=16");
        Assert.Equal(0, run.StackDepth);
    }

    [Fact]
    public void A_dropped_captured_union_value_balances_the_stack()
    {
        var run = Target.RunToDone("""
            import RetroSharp.Portable2D;
            struct A { u8 value; }
            struct B { u8 value; }
            union U(A, B);
            static class Store { static U values[2]; static u8 next; }
            u8 Next() => Store.next & 1;
            inline u8 Read() => Store.values[Next()] switch
            {
                A selected => selected.value,
                B other => other.value,
            };
            void Main()
            {
                Video.Init();
                u8 sum = 0;
                for (u8 k = 0; k < 4; k++) { Store.next = k; Read(); sum = sum + k; }
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """);

        run.AssertValues("sum=6");
        Assert.Equal(0, run.StackDepth);
    }

    [Fact]
    public void Return_inside_captured_union_case_exits_only_the_inline_helper_and_balances_stack()
    {
        var run = Target.RunToDone(ReturnCaptureSource);

        run.AssertValues("output.value=7 output.continued=1");
        Assert.Equal(0, run.StackDepth);
    }

    // A void helper the union lowering copies, on a case view or given a case value, returns from itself, not from the
    // caller, which writes after = 1 behind each call (#3028): a guard, a return in a loop and in a nested loop, a
    // terminal return, a helper that is not inline called twice in the caller's loop (its first call returns early, its
    // second adds 5), an inline helper given a case value, a return in an if nested in an if, a return in a while
    // nested in an if inside a for, and two guards in a row.
    [Fact]
    public void An_early_return_in_a_void_helper_the_union_lowering_copies_returns_from_the_helper()
    {
        var run = Target.RunToDone(CopiedEarlyReturnSource);

        run.AssertValues(
            "s1.n=0 s1.after=1 s2.n=5 s2.after=1 s3.n=5 s3.after=1 s4.n=5 s4.after=1 "
            + "s5.n=5 s5.c=2 s5.after=1 s6.n=5 s6.after=1 s7.n=0 s7.c=0 s7.after=1 s8.n=5 s8.c=0 s8.after=1 s9.n=1 s9.c=0 s9.after=1");
        Assert.Equal(0, run.StackDepth);
    }

    private const string CopiedEarlyReturnSource = """
        import RetroSharp.Portable2D;
        struct Inner { u8 x; }
        struct A { Inner nested; }
        struct B { u8 y; }
        union U(A, B);
        struct Sink { u8 n; u8 c; u8 after; }
        inline void Guard(Inner m, ref Sink s) { if (m.x == 5) { return; } s.n = 9; }
        inline void InLoop(Inner m, ref Sink s)
        {
            u8 i = 0;
            while (true) { i = i + 1; if (i == m.x) { s.n = i; return; } }
            s.n = 99;
        }
        inline void InNestedLoop(Inner m, ref Sink s)
        {
            u8 count = 0;
            for (u8 i = 0; i < 3; i++)
            {
                for (u8 j = 0; j < 3; j++) { count = count + 1; if (count == m.x) { s.n = count; return; } }
                s.n = 77;
            }
            s.n = 99;
        }
        inline void Last(Inner m, ref Sink s) { s.n = m.x; return; }
        void Twice(Inner m, ref Sink s) { s.c = s.c + 1; if (s.c == 1) { return; } s.n = s.n + m.x; }
        inline void Fused(U value, ref Sink s)
        {
            switch (value) { case A a { if (a.nested.x == 5) { s.n = 5; return; } } case B b { s.n = 7; } }
            s.n = 99;
        }
        inline void NestedGuard(Inner m, ref Sink s) { if (m.x > 0) { if (m.x == 5) { return; } s.n = 9; } s.c = 3; }
        inline void LoopInIf(Inner m, ref Sink s)
        {
            for (u8 i = 0; i < 3; i++)
            {
                if (m.x == 5) { while (true) { s.n = 5; return; } s.n = 66; }
                s.c = 4;
            }
            s.n = 99;
        }
        inline void TwoGuards(Inner m, ref Sink s) { if (m.x == 4) { return; } s.n = 1; if (m.x == 5) { return; } s.c = 2; }
        void Main()
        {
            Video.Init();
            U value;
            Sink s1; Sink s2; Sink s3; Sink s4; Sink s5; Sink s6; Sink s7; Sink s8; Sink s9;
            switch (value)
            {
                case A a
                {
                    a.nested.x = 5;
                    Guard(a.nested, ref s1);
                    s1.after = 1;
                    InLoop(a.nested, ref s2);
                    s2.after = 1;
                    InNestedLoop(a.nested, ref s3);
                    s3.after = 1;
                    Last(a.nested, ref s4);
                    s4.after = 1;
                    for (u8 k = 0; k < 2; k++) { Twice(a.nested, ref s5); }
                    s5.after = 1;
                    NestedGuard(a.nested, ref s7);
                    s7.after = 1;
                    LoopInIf(a.nested, ref s8);
                    s8.after = 1;
                    TwoGuards(a.nested, ref s9);
                    s9.after = 1;
                }
                case B b { s1.n = 1; }
            }
            A made;
            made.nested.x = 5;
            Fused(made, ref s6);
            s6.after = 1;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // A call the union lowering expands by name evaluates an argument with effects once, as any call does (#2753):
    // each body reads k twice, so evaluating the argument per read would count 2 and give 1 + 2 + 5 = 8, not 7.
    // Each form has its own counter and result: a pure helper, a plain one and a receiver method of the case called on the
    // designation, the designation passed to a union parameter, a helper called as a statement, an assignment as the
    // argument, a case value passed to a union parameter in a statement helper (which reads k + k = 2), and a call
    // that returns the union, which selects element k + k - 2 = 0. A value helper computed by statements on the view
    // (#2929), or one whose expression passes the view on with such an argument, runs it once wherever its value goes:
    // a declaration, an assignment, an operand, a struct it builds from the view, a for initializer twice in one block,
    // a receiver method, a case value to a union parameter; called as a statement it returns from itself, not from
    // Main, which goes on to write 42. An argument held after operands that read the view and the counter reads them
    // first: 5 + 0 + 7 = 12. A helper whose body passes the view on with such an argument runs it once too, filled, as a
    // statement, or computed through the arm a constant condition selects; FixedUnionLowererTests holds the first two apart.
    // An argument that names a ref local or the designation is the storage it names (#2921): one without effects is the
    // value at the call, 0 + 5 and 5, though the helper writes that storage through another parameter before it reads
    // it, or through a ref local passed by ref, 0 + 5; one read before an argument that writes its storage is read first,
    // 1 + 0 + 5 = 6 and 4 + 0 + 5 = 9; one with effects that writes what the body reads before it runs first,
    // 3 + 3 + 5 = 11; and one that assigns an element through a ref local is evaluated once, 1 + 1 + 5 = 7.
    [Fact]
    public void An_argument_with_effects_to_a_call_expanded_by_the_union_lowering_runs_once() =>
        Target.RunToDone(ExpandedCallArgumentSource).AssertValues(
            "s1.n=7 c1.c=1 s2.n=7 c2.c=1 s3.n=7 c3.c=1 s4.n=7 c4.c=1 s5.n=7 c5.c=1 s6.n=7 c6.c=1 "
            + "s7.n=2 c7.c=1 s8.n=7 c8.c=1 s9.n=9 c9.c=2 "
            + "v1.n=7 h1.c=1 v2.n=7 h2.c=1 v3.n=8 h3.c=1 v4.n=7 h4.c=1 v5.n=8 h5.c=1 v6.n=6 h6.c=1 v7.n=6 h7.c=1 "
            + "v8.n=8 h8.c=1 h9.c=1 v9.n=42 h10.c=1 v10.n=42 v11.n=6 v12.n=8 h12.c=1 v13.n=7 h13.c=1 h14.c=1 v15.n=8 h15.c=1 v16.n=12 h16.c=1 v17.n=8 h17.c=1 h18.c=1 v19.n=7 h19.c=1 "
            + "r2.n=5 r1.c=1 r3.n=5 r5.n=6 r4.c=1 r6.n=11 r8.n=5 r7.c=1 r10.n=9 r9.c=4 r12.n=7 r11.c=1 r14.n=5 r13.c=1 u2v=12");

    // The union a helper returns is built by the union lowering wherever its value goes (#3896). Each read starts with
    // G.g = 1, and Bump adds one to it once: Make(200) holds 200 + 1 before Bump and gives 202, passed (r1), declared
    // (r2), assigned (r3) and returned by another helper (r8); written as one expression whose value is stored first it
    // gives 202 too, read as an operand (r4 = 203); one expression with nothing stored first passes 200 (r5); a helper
    // returns each case from its own branch (r6 the Walker, r7 the u8); an argument with effects runs once before the
    // helper, 1 + 2 + 1 = 4 (r9, which Bump leaves at 3); a receiver method returns its case (r10); a local assigned a
    // value whose argument reads it, Make(Read(m)) after Make(5) gave 7 and left G.g at 2, gets 7 + 2 + 1 = 10, built
    // apart and then copied (r11).
    [Fact]
    public void A_union_a_helper_returns_is_built_wherever_its_value_goes() =>
        Target.RunToDone(UnionReturnedSource).AssertValues(
            "r1=202 g1=2 r2=202 g2=2 r3=7 g3=2 r4=203 g4=2 r5=200 r6=200 r7=9 r8=202 g8=2 r9=4 g9=3 r10=42 r11=10");

    // Multi-projection expressions over a union array at a runtime index keep each case's own field offsets and
    // constants, preserve leading short-circuit guards, and branch directly on conditional boolean conditions.
    [Fact]
    public void Union_projections_and_conditional_conditions_evaluate_the_same_on_every_case() =>
        Target.RunToDone(UnionProjectionDispatchSource).AssertValues(
            "hitSlime=1 missSlime=0 hitBat=1 missBat=0 hitTurret=1 deadSlot=0 oobGuard=0 "
            + "x0=100 x1=200 x2=300 k0=7 k1=7 k2=7 mutatedSum=113 "
            + "cT1=1 cT0=0 cF1=1 cF0=0 nT1=0 nT0=1 nF1=0 nF0=1 "
            + "fires0=0 fires1=0 fires2=1 fires2Off=0");

    private const string UnionProjectionDispatchSource = """
        import RetroSharp.Portable2D;

        interface IBox
        {
            pure bool IsActive();
            pure i16 X();
            pure i16 HitLeft();
            pure i16 HitWidth();
            pure bool Fires();
            pure u8 KindTag();
        }

        struct Slime : IBox
        {
            i16 x;
            u8 pad;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 HitLeft() => x + 2;
            pure i16 HitWidth() => 12;
            pure bool Fires() => false;
            pure u8 KindTag() => 7;
        }

        struct Bat : IBox
        {
            i16 x;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 HitLeft() => x + 3;
            pure i16 HitWidth() => 10;
            pure bool Fires() => false;
            pure u8 KindTag() => 7;
        }

        struct Turret : IBox
        {
            i16 x;
            u8 a;
            u8 tick;
            bool live;
            pure bool IsActive() => live;
            pure i16 X() => x;
            pure i16 HitLeft() => x + 1;
            pure i16 HitWidth() => 14;
            pure bool Fires() => tick == 0;
            pure u8 KindTag() => 7;
        }

        union Foe(Slime, Bat, Turret) : IBox;

        inline pure bool Overlaps(i16 sx, i16 left, i16 width) => sx < left + width && sx + 6 > left;

        struct Arena
        {
            Foe foes[4];
            bool shotLive;

            pure bool Hits(u8 i, i16 sx) =>
                shotLive &&
                i < 4 &&
                foes[i].IsActive() &&
                Overlaps(sx, foes[i].HitLeft(), foes[i].HitWidth());
        }

        u8 BranchBool(bool cond, bool whenTrue, bool whenFalse)
        {
            if (cond ? whenTrue : whenFalse) { return 1; }
            return 0;
        }

        u8 BranchNotBool(bool cond, bool whenTrue, bool whenFalse)
        {
            if (!(cond ? whenTrue : whenFalse)) { return 1; }
            return 0;
        }

        void Main()
        {
            Arena arena;
            arena.shotLive = true;
            Slime s = { x: 100, pad: 0, live: true };
            Bat b = { x: 200, live: true };
            Turret t = { x: 300, a: 0, tick: 0, live: true };
            Turret tOff = { x: 300, a: 0, tick: 5, live: false };
            arena.foes[0] = s;
            arena.foes[1] = b;
            arena.foes[2] = t;
            arena.foes[3] = tOff;

            u8 i0 = 0;
            u8 i1 = 1;
            u8 i2 = 2;
            u8 i3 = 3;
            u8 oob = 4;

            // Slime box: [102, 114). Bat box: [203, 213). Turret box: [301, 315). Shot width = 6.
            u8 hitSlime = arena.Hits(i0, 110) ? 1 : 0;
            u8 missSlime = arena.Hits(i0, 114) ? 1 : 0;
            u8 hitBat = arena.Hits(i1, 212) ? 1 : 0;
            u8 missBat = arena.Hits(i1, 213) ? 1 : 0;
            u8 hitTurret = arena.Hits(i2, 314) ? 1 : 0;
            u8 deadSlot = arena.Hits(i3, 305) ? 1 : 0;
            u8 oobGuard = arena.Hits(oob, 100) ? 1 : 0;

            i16 x0 = arena.foes[i0].X();
            i16 x1 = arena.foes[i1].X();
            i16 x2 = arena.foes[i2].X();
            u8 k0 = arena.foes[i0].KindTag();
            u8 k1 = arena.foes[i1].KindTag();
            u8 k2 = arena.foes[i2].KindTag();

            // Index mutation between two union projections must not hoist: Slime.HitLeft (102) + 1 + Bat.HitWidth (10) = 113.
            u8 idx = 0;
            i16 mutatedSum = arena.foes[idx].HitLeft() + (idx += 1) + arena.foes[idx].HitWidth();

            u8 cT1 = BranchBool(true, true, false);
            u8 cT0 = BranchBool(true, false, true);
            u8 cF1 = BranchBool(false, false, true);
            u8 cF0 = BranchBool(false, true, false);
            u8 nT1 = BranchNotBool(true, true, false);
            u8 nT0 = BranchNotBool(true, false, true);
            u8 nF1 = BranchNotBool(false, false, true);
            u8 nF0 = BranchNotBool(false, true, false);

            u8 fires0 = 0;
            if (arena.foes[i0].Fires()) { fires0 = 1; }
            u8 fires1 = 0;
            if (arena.foes[i1].Fires()) { fires1 = 1; }
            u8 fires2 = 0;
            if (arena.foes[i2].Fires()) { fires2 = 1; }
            u8 fires2Off = 0;
            if (arena.foes[i3].Fires()) { fires2Off = 1; }

            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string UnionReturnedSource = """
        import RetroSharp.Portable2D;
        static class G { static u8 g; }
        struct Walker { u8 hp; }
        union Mode(Walker, u8);
        u8 Bump() { G.g = G.g + 1; return 1; }
        u8 Read(Mode mode) => mode switch { Walker w => w.hp, u8 n => n };
        Mode Make(u8 a) { G.g = G.g; return (a + G.g) + Bump(); }
        Mode Bodied(u8 a) => (a + G.g) + Bump();
        Mode Plain(u8 a) => a;
        Mode Pick(u8 a)
        {
            if (a > 100)
            {
                Walker w = { hp: a };
                return w;
            }

            return a;
        }
        Mode Outer(u8 a) { G.g = G.g; return Make(a); }
        Mode Promote(this Walker walker) { G.g = G.g; return walker; }

        void Main()
        {
            u8 a = 200;
            G.g = 1;
            u8 r1 = Read(Make(a));
            u8 g1 = G.g;
            G.g = 1;
            Mode m = Make(a);
            u8 r2 = Read(m);
            u8 g2 = G.g;
            G.g = 1;
            m = Make(5);
            u8 r3 = Read(m);
            u8 g3 = G.g;
            G.g = 1;
            u8 r4 = Read(Bodied(a)) + 1;
            u8 g4 = G.g;
            u8 r5 = Read(Plain(a));
            u8 r6 = Read(Pick(a));
            u8 r7 = Read(Pick(9));
            G.g = 1;
            u8 r8 = Read(Outer(a));
            u8 g8 = G.g;
            G.g = 1;
            u8 r9 = Read(Make(Bump()));
            u8 g9 = G.g;
            Walker walker = { hp: 42 };
            u8 r10 = Read(walker.Promote());
            G.g = 1;
            m = Make(5);
            m = Make(Read(m));
            u8 r11 = Read(m);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // Each copy of a body declares its own locals and index captures, so two copies in one block are two (#2821).
    [Theory]
    [InlineData("struct A { u8 x; } struct B { u8 y; } struct O { u8 v; } union N(B, A); "
                + "inline void Put(N n, ref O o) { switch (n) { case B w { u8 c = w.y; o.v = c; } case A a { o.v = a.x; } } } "
                + "void Main() { O o; B b; Put(b, ref o); Put(b, ref o); while (true) { } }")]
    [InlineData("struct A { u8 x; } struct O { u16 v; } union N(u16, A); "
                + "inline void Put(N n, ref O o) { switch (n) { case u16 w { u16 c = w; o.v = c; } case A a { o.v = a.x; } } } "
                + "void Main() { O o; u16 k = 5; Put(k, ref o); Put((u16)7, ref o); while (true) { } }")]
    [InlineData("struct A { u8 x; } struct B { u8 y; } struct O { u8 v; } union N(B, A); "
                + "inline void Put(N n, ref O o) { switch (n) { case B w { o.v = w.y; } case A a { o.v = a.x; } } } "
                + "void Main() { O os[4]; B b; u8 i = 1; Put(b, ref os[i]); Put(b, ref os[i]); while (true) { } }")]
    public void Two_copies_of_a_body_in_one_block_declare_distinct_locals(string source) =>
        Assert.NotEmpty(Target.Compile(source));

    [Fact]
    public void Word_backed_transient_union_indices_fail_with_a_frontend_diagnostic()
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(I16IndexDiagnosticSource), DiagnosticCodes.FixedUnionAccess);

        Assert.Contains("index type 'i16' is not byte-backed", exception.Message, StringComparison.Ordinal);
        Assert.Contains("convert it to u8 after checking its range", exception.Message, StringComparison.Ordinal);
    }

    // The union's CPU work bound stays within a tenth (and at least 32 cycles) of the handwritten form's.
    private static void AssertProportionalCpuWork(TargetBuild union, TargetBuild handwritten)
    {
        var handwrittenUpper = Assert.IsType<long>(handwritten.CpuWorkUpper);
        var unionUpper = Assert.IsType<long>(union.CpuWorkUpper);
        Assert.True(
            unionUpper <= handwrittenUpper + Math.Max(32, handwrittenUpper / 10),
            $"The union's CPU upper bound {unionUpper} exceeded the handwritten proportional budget from {handwrittenUpper}.");
    }

    private const string Source = """
        import RetroSharp.Portable2D;
        interface ICase { }
        struct Playing : ICase { u8 value; u16 score; }
        struct Complete : ICase { u8 bonus; }
        struct None : ICase { }
        union Mode(Playing, Complete);
        union Option<T>(None, T) where T : ICase;

        inline pure u8 Value(this Playing playing) => playing.value;
        inline void Add(this Playing playing, u8 amount) { playing.value += amount; }
        inline pure Mode Wrap(Playing playing) => playing;

        inline pure u8 Read(Mode mode) => mode switch
        {
            Playing playing => playing.Value(),
            Complete complete => complete.bonus,
        };

        inline pure u8 ReadOption(Option<Playing> option) => option switch
        {
            None none => 0,
            Playing playing => playing.value,
        };

        inline void Bump(ref Mode mode)
        {
            switch (mode)
            {
                case Playing playing { playing.Add(1); }
                case Complete complete { complete.bonus += 2; }
            }
        }

        void Main()
        {
            Video.Init();
            Playing playing = { value: 4, score: 900 };
            Complete complete = { bonus: 7 };
            Mode mode = playing;
            u8 before = Read(mode);
            mode = complete;
            Bump(ref mode);
            u8 after = Read(mode);
            Mode copy = mode;
            u8 copied = Read(copy);
            Mode modes[2] = [playing, complete];
            u8 selected = 1;
            u8 arrayRead = Read(modes[selected]);
            Option<Playing> option = playing;
            u8 genericRead = ReadOption(option);
            u8 directRead = Read(playing);
            Mode returned = Wrap(playing);
            u8 returnedRead = Read(returned);
            Mode receiverMode = playing;
            Bump(ref receiverMode);
            u8 receiverRead = Read(receiverMode);
            Mode loopMode = complete;
            u8 loopIndex = 0;
            for (loopMode = playing; loopIndex < 2; loopMode = complete)
            {
                loopIndex += 1;
                if (loopIndex == 1) { continue; }
            }
            u8 loopRead = Read(loopMode);
            Mode empty;
            u8 defaultRead = Read(empty);
            u8 unionSize = sizeof(Mode);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string AliasAcrossCaseChangeSource = """
        import RetroSharp.Portable2D;
        struct Walker { u8 y; }
        struct Seeking { u8 slot; }
        struct Idle { u8 wait; }
        union Mode(Seeking, Idle);

        void Main()
        {
            Video.Init();
            Walker walkers[4];
            Seeking seeking = { slot: 1 };
            Idle idle = { wait: 3 };
            Mode mode = seeking;
            switch (mode)
            {
                case Seeking current
                {
                    ref Walker walker = ref walkers[current.slot];
                    mode = idle;
                    walker.y = 7;
                }
                case Idle waiting { }
            }
            u8 picked = walkers[1].y;
            u8 other = walkers[3].y;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ProjectedInterfaceSource = """
        import RetroSharp.Portable2D;
        interface Character
        {
            pure bool Active();
            pure u8 Value();
            void Update();
        }
        interface Drawable
        {
            void Draw();
        }
        struct Hero : Character, Drawable
        {
            bool active; u8 value;
            pure bool Active() => active;
            pure u8 Value() => value;
            void Update() { value += 1; }
            void Draw() { value += 4; }
        }
        struct Enemy : Character, Drawable
        {
            u16 x; bool active; u8 value;
            pure bool Active() => active;
            pure u8 Value() => value;
            void Update() { value += 2; }
            void Draw() { value += 4; }
        }
        struct Boss : Character, Drawable
        {
            u8 phase; u16 x; bool active; u8 value;
            pure bool Active() => active;
            pure u8 Value() => value;
            void Update() { value += 3; }
            void Draw() { value += 4; }
        }
        union CharacterSlot(Hero, Enemy, Boss) : Character, Drawable;
        struct SlotBox<T> where T : Character, Drawable { T current; }
        inline void Run<T>(ref T item) where T : Character, Drawable
        {
            if (item.Active()) { item.Update(); item.Draw(); }
        }
        inline void RunBox<T>(ref SlotBox<T> box) where T : Character, Drawable
        {
            if (box.current.Active()) { box.current.Update(); box.current.Draw(); }
        }
        inline void Apply(ref CharacterSlot item)
        {
            if (item.Active()) { item.Update(); item.Draw(); }
        }
        void Main()
        {
            Video.Init();
            Hero hero = { active: true, value: 1 };
            Enemy enemy = { x: 300, active: true, value: 2 };
            Boss boss = { phase: 1, x: 600, active: true, value: 3 };
            CharacterSlot slots[3] = [hero, enemy, boss];
            u8 index = 1;
            slots[index] = enemy;
            Run<CharacterSlot>(ref slots[index]);
            SlotBox<CharacterSlot> box = { current: boss };
            RunBox<CharacterSlot>(ref box);
            CharacterSlot local = hero;
            Apply(ref local);
            u8 slotValue = slots[index].Value();
            u8 boxValue = box.current.Value();
            u8 localValue = local.Value();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string UnionEquivalenceSource = """
        import RetroSharp.Portable2D;
        struct Playing { u8 value; u16 score; }
        struct Complete { u8 bonus; }
        union Mode(Playing, Complete);
        inline pure u8 Read(Mode mode) => mode switch
        {
            Playing playing => playing.value,
            Complete complete => complete.bonus,
        };
        void Main()
        {
            Video.Init();
            Playing playing = { value: 4, score: 900 };
            Complete complete = { bonus: 7 };
            Mode mode = playing;
            mode = complete;
            switch (mode)
            {
                case Playing active { active.value += 1; }
                case Complete finished { finished.bonus += 2; }
            }
            u8 result = Read(mode);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ProjectedRefParameterSource = """
        import RetroSharp.Portable2D;
        struct ShiftAmount { u8 value; }
        interface IShift
        {
            pure u8 Value();
            void Shift(ref ShiftAmount amount);
        }
        struct Small : IShift
        {
            u8 value;
            pure u8 Value() => value;
            void Shift(ref ShiftAmount amount) { value += amount.value; amount.value += 1; }
        }
        struct Wide : IShift
        {
            u16 padding; u8 value;
            pure u8 Value() => value;
            void Shift(ref ShiftAmount amount) { value += amount.value; amount.value += 2; }
        }
        union Slot(Small, Wide) : IShift;
        void Main()
        {
            Video.Init();
            Small small = { value: 1 };
            Wide wide = { padding: 0x1234, value: 3 };
            Slot slots[2] = [small, wide];
            u8 index = 1;
            ShiftAmount amount = { value: 4 };
            slots[index].Shift(ref amount);
            u8 selectedValue = slots[index].Value();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ProjectedEquivalenceSource = """
        import RetroSharp.Portable2D;
        interface Character { pure u8 Value(); void Update(); }
        struct Hero : Character
        {
            u8 value;
            pure u8 Value() => value;
            void Update() { value += 1; }
        }
        struct Enemy : Character
        {
            u16 x; u8 value;
            pure u8 Value() => value;
            void Update() { value += 2; }
        }
        union CharacterSlot(Hero, Enemy) : Character;
        void Main()
        {
            Video.Init();
            Hero hero = { value: 7 };
            Enemy enemy = { x: 300, value: 5 };
            CharacterSlot slots[2] = [hero, enemy];
            u8 index = 0;
            slots[index].Update();
            u8 result = slots[index].Value();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ProjectedHandwrittenEquivalenceSource = """
        import RetroSharp.Portable2D;
        struct ManualCharacterSlot { u8 tag; u8 payload0; u8 payload1; u8 payload2; }
        void Main()
        {
            Video.Init();
            ManualCharacterSlot slots[2] = [
                { tag: 0, payload0: 7, payload1: 0, payload2: 0 },
                { tag: 1, payload0: 44, payload1: 1, payload2: 5 },
            ];
            u8 index = 0;
            if (slots[index].tag == 0) { slots[index].payload0 += 1; }
            else { slots[index].payload2 += 2; }
            u8 result = slots[index].tag == 0 ? slots[index].payload0 : slots[index].payload2;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    internal const string EvaluationAndInlineSource = """
        import RetroSharp.Portable2D;
        struct A { u8 value; }
        struct B { u8 value; }
        struct Output { u8 value; }
        union U(A, B);

        inline pure u8 ReadA(A value) => value.value;

        inline pure u8 Read(U value) => value switch
        {
            A selected => ReadA(selected),
            B other => other.value,
        };

        inline void Observe(U value, ref Output observed)
        {
            switch (value)
            {
                case A selected { observed.value = selected.value; }
                case B other { observed.value = other.value; }
            }
        }

        void Main()
        {
            Video.Init();
            Output observed = { value: 0 };
            A first = { value: 5 };
            B second = { value: 7 };
            U values[2] = [first, second];
            u8 switchIndex = 0;
            u8 nestedIndex = 1;
            switch (values[switchIndex])
            {
                case A selected
                {
                    switch (values[nestedIndex])
                    {
                        case A nestedA { nestedA.value += 0; }
                        case B nestedB { selected.value += 1; nestedB.value += 0; }
                    }
                }
                case B other { other.value += 1; }
            }
            u8 switchRead = Read(values[0]);
            u8 bridgedRead = 0;
            switch (values[0])
            {
                case A selected { bridgedRead = Read(selected); }
                case B other { bridgedRead = Read(other); }
            }
            u8 copyIndex = 1;
            U copied = values[copyIndex];
            u8 targetIndex = 0;
            u8 sourceIndex = 1;
            values[targetIndex] = values[sourceIndex];
            values[targetIndex] = values[targetIndex];
            u8 result = Read(values[0]);
            u8 copiedRead = Read(copied);
            A direct = { value: 9 };
            Observe(direct, ref observed);
            u8 directRead = Read(direct);
            u8 continued = 0;
            Read(direct);
            continued = 1;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string UnionFieldArraySource = """
        import RetroSharp.Portable2D;
        struct A { u8 value; }
        struct B { u8 value; }
        union U(A, B);
        struct Holder { u8 before; U value; u8 after; }
        void Main()
        {
            Video.Init();
            A a = { value: 7 };
            Holder holder = { before: 1, value: a, after: 2 };
            Holder holders[2] = [
                { before: 1, value: a, after: 2 },
                { before: 1, value: a, after: 2 },
            ];
            u8 i = 1;
            u8 observed = 0;
            switch (holders[i].value)
            {
                case A selected { observed = selected.value; }
                case B other { observed = other.value; }
            }
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ConditionalCaptureSource = """
        import RetroSharp.Portable2D;
        struct A { u8 value; }
        struct B { u8 value; }
        union U(A, B);
        void Main()
        {
            Video.Init();
            A a = { value: 7 };
            U values[3] = [a, a, a];
            u8 index = 0;
            bool gate = false;
            bool andValue = gate && (values[index] switch { A x => x.value, B y => y.value }) == 7;
            bool orValue = !gate || (values[index] switch { A x => x.value, B y => y.value }) == 7;
            u8 conditional = gate ? values[index] switch { A x => x.value, B y => y.value } : 9;
            bool runWhile = true;
            while (runWhile && (values[index] switch { A x => x.value, B y => y.value }) == 7) { runWhile = false; }
            do { gate = false; } while (gate && (values[index] switch { A x => x.value, B y => y.value }) == 7);
            bool runFor = true;
            for (; runFor && (values[index] switch { A x => x.value, B y => y.value }) == 7;) { runFor = false; }
            u8 rangeCount = 0;
            for (u8 i in 0..(values[index] switch { A x => 2, B y => 0 })) { rangeCount += 1; }
            u8 nested = values[index] switch
            {
                A outer => values[index] switch { A inner => 5, B other => 6 },
                B other => 0,
            };
            bool runContinue = true;
            while (runContinue)
            {
                switch (values[index])
                {
                    case A selected { runContinue = false; continue; }
                    case B other { runContinue = false; continue; }
                }
            }
            bool runBreak = true;
            while (runBreak)
            {
                switch (values[index])
                {
                    case A selected { runBreak = false; break; }
                    case B other { runBreak = false; break; }
                }
            }
            u8 forCount = 0;
            for (U current = values[index]; forCount < 3; forCount++) { }
            for (U current = values[index]; forCount < 6; forCount++) { }
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ParameterizedCaptureSource = """
        import RetroSharp.Portable2D;
        struct A { u8 value; }
        struct B { u8 value; }
        struct Output { u8 value; }
        struct Counter { u8 value; }
        union U(A, B);
        inline pure u8 Next(Counter counter) => counter.value;
        inline void Read(u8 index, ref Output output)
        {
            A first = { value: 7 };
            U values[2] = [first, first];
            output.value = true
                ? values[index] switch { A selected => selected.value, B other => other.value }
                : 0;
        }
        void Main()
        {
            Video.Init();
            Counter counter = { value: 1 };
            Output direct = { value: 0 };
            Output dynamic = { value: 0 };
            Read(0, ref direct);
            Read(Next(counter), ref dynamic);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ExpandedCallArgumentSource = """
        import RetroSharp.Portable2D;
        struct Ctr { u8 c; inline u8 Next() { c = c + 1; return c; } }
        struct Sink { u8 n; }
        struct Inner { u8 x; }
        struct A { Inner nested; }
        struct B { u8 y; }
        union U(A, B);
        struct Store { U values[2]; }
        pure u8 Sum(Inner m, u8 k) => k + k + m.x;
        u8 Twice(Inner m, u8 k) => k + k + m.x;
        u8 Total(this A self, u8 k) => k + k + self.nested.x;
        inline pure u8 Pick(U value, u8 k) => value switch { A selected => k + k + selected.nested.x, B other => other.y };
        void Put(Inner m, u8 k, ref Sink into) { into.n = k + k + m.x; }
        inline void Keep(U value, u8 k, ref Sink into) { into.n = k + k; }
        inline U Get(ref Store store, u8 k) => store.values[k + k - 2];
        void Pass(Inner m, ref Ctr counter, ref Sink into) { u8 none = 0; into.n = Sum(m, counter.Next() + none); }
        u8 Held(Inner m, ref Ctr counter) { u8 k = counter.Next(); return Sum(m, k); }
        u8 Through(Inner m, ref Ctr counter) => Sum(m, counter.Next());
        Inner Copy(Inner m, ref Ctr counter) { Inner r = m; r.x = r.x + counter.Next(); return r; }
        u8 Plus(this Inner self, ref Ctr counter) { u8 k = counter.Next(); return k + k + self.x; }
        inline u8 PickHeld(U value, ref Ctr counter) { u8 k = counter.Next(); return value switch { A selected => k + k + selected.nested.x, B other => other.y }; }
        void Mark(Inner m, ref Sink into) { into.n = m.x + 1; }
        inline void Note(Inner m, ref Sink into) => Mark(m, ref into);
        u8 Rolled(Inner m, ref Ctr counter) { u8 j = 1; return Sum(m, counter.c = counter.c + 1) + j; }
        u8 Armed(Inner m, ref Ctr counter, bool on) => Sum(m, counter.Next() + (on ? 0 : m.x));
        void Bumped(Inner m, ref Ctr counter, u8 k, ref Sink into) { counter.c = counter.c + 1; into.n = k + m.x; }
        void Wiped(Inner m, ref U whole, u8 k, ref Sink into) { B other = { y: 9 }; whole = other; into.n = k; }
        u8 Ahead(Inner m, u8 k, u8 j) => j + k + m.x;
        static class Tally { static u8 t; }
        u8 Lead(Inner m, u8 k) => Tally.t + k + m.x;
        union U2(A, u8);
        U2 DoubleU(u8 v) => v + v;
        struct Bank { u8 cells[2]; }
        void Main()
        {
            Video.Init();
            U value;
            Ctr c1; Ctr c2; Ctr c3; Ctr c4; Ctr c5; Ctr c6; Ctr c7; Ctr c8; Ctr c9;
            Sink s1; Sink s2; Sink s3; Sink s4; Sink s5; Sink s6; Sink s7; Sink s8; Sink s9;
            Ctr h1; Ctr h2; Ctr h3; Ctr h4; Ctr h5; Ctr h6; Ctr h7; Ctr h8; Ctr h9; Ctr h10; Ctr h12; Ctr h13; Ctr h14; Ctr h15; Ctr h16; Ctr h17; Ctr h18; Ctr h19;
            Ctr r1; Sink r2; Sink r3; Ctr r4; Sink r5; Sink r6; Ctr r7; Sink r8; Ctr r9; Sink r10; Ctr r11; Sink r12; Ctr r13; Sink r14; u8 u2v = 0; Bank bank; u8 i = 1;
            Sink v1; Sink v2; Sink v3; Sink v4; Sink v5; Sink v6; Sink v7; Sink v8; Sink v9; Sink v10; Sink v11; Sink v12; Sink v13; Sink v15; Sink v16; Sink v17; Sink v19;
            switch (value)
            {
                case A a
                {
                    a.nested.x = 5;
                    u8 held = Held(a.nested, ref h1);
                    v1.n = held;
                    u8 assigned = 0;
                    assigned = Held(a.nested, ref h2);
                    v2.n = assigned;
                    v3.n = Held(a.nested, ref h3) + 1;
                    u8 through = Through(a.nested, ref h4);
                    v4.n = through;
                    v5.n = Through(a.nested, ref h5) + 1;
                    Inner copied = Copy(a.nested, ref h6);
                    v6.n = copied.x;
                    Inner again;
                    again = Copy(a.nested, ref h7);
                    v7.n = again.x;
                    v8.n = a.nested.Plus(ref h8) + 1;
                    a.nested.Plus(ref h9);
                    v9.n = 42;
                    Held(a.nested, ref h10);
                    v10.n = 42;
                    Note(a.nested, ref v11);
                    for (u8 i = Held(a.nested, ref h12); i < 9; i = i + 1) { v12.n = i; }
                    for (u8 i = Held(a.nested, ref h13); i < 8; i = i + 1) { v13.n = i; }
                    v16.n = a.nested.x + h16.c + Twice(a.nested, h16.Next());
                    u8 rolled = Rolled(a.nested, ref h17);
                    v17.n = rolled;
                    Rolled(a.nested, ref h18);
                    v19.n = Armed(a.nested, ref h19, true);
                    s1.n = Sum(a.nested, c1.Next());
                    s2.n = Twice(a.nested, c2.Next());
                    s3.n = a.Total(c3.Next());
                    s4.n = Pick(a, c4.Next());
                    Put(a.nested, c5.Next(), ref s5);
                    s6.n = Sum(a.nested, c6.c = c6.c + 1);
                    Pass(a.nested, ref c9, ref s9);
                    Pass(a.nested, ref c9, ref s9);
                    ref u8 seen = ref r1.c;
                    Bumped(a.nested, ref r1, seen, ref r2);
                    ref u8 counted = ref r4.c;
                    r5.n = Ahead(a.nested, counted, r4.Next());
                    ref u8 tallied = ref Tally.t;
                    r6.n = Lead(a.nested, tallied = 3);
                    ref Ctr bumping = ref r7;
                    Bumped(a.nested, ref bumping, r7.c, ref r8);
                    ref u8 written = ref r9.c;
                    r10.n = Ahead(a.nested, written, r9.c = 4);
                    ref u8 cell = ref bank.cells[i];
                    r12.n = Twice(a.nested, cell = r11.Next());
                    ref Ctr bumping2 = ref r13;
                    ref u8 seen2 = ref r13.c;
                    Bumped(a.nested, ref bumping2, seen2, ref r14);
                    U2 u2 = DoubleU(a.nested.x + 1);
                    switch (u2) { case A a2 { u2v = a2.nested.x; } case u8 n2 { u2v = n2; } }
                    Wiped(a.nested, ref value, a.nested.x, ref r3);
                }
                case B b { }
            }
            A plain;
            Keep(plain, c7.Next(), ref s7);
            plain.nested.x = 5;
            PickHeld(plain, ref h14);
            v15.n = PickHeld(plain, ref h15) + 1;
            B seven = { y: 7 };
            B nine = { y: 9 };
            Store store;
            store.values[0] = seven;
            store.values[1] = nine;
            U got = Get(ref store, c8.Next());
            switch (got)
            {
                case A a { }
                case B b { s8.n = b.y; }
            }
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string HandwrittenEquivalenceSource = """
        import RetroSharp.Portable2D;
        struct ManualMode { u8 tag; u8 payload0; u8 payload1; u8 payload2; }
        inline pure u8 Read(ManualMode mode) => mode.tag == 0 ? mode.payload0 : mode.payload0;
        void Main()
        {
            Video.Init();
            ManualMode mode = { tag: 0, payload0: 4, payload1: 132, payload2: 3 };
            mode.payload0 = 0;
            mode.payload1 = 0;
            mode.payload2 = 0;
            mode.payload0 = 7;
            mode.tag = 1;
            if (mode.tag == 0) { mode.payload0 += 1; }
            else { mode.payload0 += 2; }
            u8 result = Read(mode);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ReturnCaptureSource = """
        import RetroSharp.Portable2D;
        struct A { u8 value; }
        struct B { u8 value; }
        union U(A, B);
        struct Output { u8 value; u8 continued; }
        inline void Select(ref Output output)
        {
            A first = { value: 7 };
            U values[1] = [first];
            u8 index = 0;
            switch (values[index])
            {
                case A selected
                {
                    if (selected.value == 7)
                    {
                        output.value = selected.value;
                        return;
                    }
                    else
                    {
                        output.value = 1;
                    }
                    output.value = 99;
                }
                case B other { output.value = other.value; }
            }
            output.value = 88;
        }
        void Main()
        {
            Video.Init();
            Output output = { value: 0, continued: 0 };
            Select(ref output);
            output.continued = 1;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string I16IndexDiagnosticSource = """
        struct A { u8 value; }
        struct B { u8 value; }
        union U(A, B);
        void Main()
        {
            A first = { value: 1 };
            U values[1] = [first];
            i16 index = 0;
            u8 observed = values[index] switch { A selected => selected.value, B other => other.value };
        }
        """;
}
