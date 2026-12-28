namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// Constrained generics on every target that runs them: closed specializations compute, lay out
/// and cost what their handwritten forms do, leave no generic or interface state behind, take the
/// placement their handwritten shape takes and reach the target's own diagnostics. Each target
/// project derives a sealed class that names its <see cref="ITargetUnderTest"/> and how it shows
/// a helper's placement.
/// </summary>
public abstract class ConstrainedGenericTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Closed_generic_helpers_and_fixed_storage_execute_like_handwritten_forms_without_runtime_generic_state()
    {
        var generic = Target.Build(GenericSource);
        var handwritten = Target.Build(HandwrittenSource);
        var lowered = Target.Lower(GenericSource);

        AssertExecuted(generic);
        AssertExecuted(handwritten);
        Assert.Equal(Layout(handwritten), Layout(generic));
        var handwrittenUpper = Assert.IsType<long>(handwritten.CpuWorkUpper);
        var genericUpper = Assert.IsType<long>(generic.CpuWorkUpper);
        Assert.True(genericUpper <= handwrittenUpper + Math.Max(32, handwrittenUpper / 10),
            $"Closed specialization CPU upper bound {genericUpper} exceeded the handwritten proportional budget from {handwrittenUpper}.");
        Assert.Empty(lowered.Interfaces);
        Assert.DoesNotContain(lowered.Structs, structure => structure.TypeParameters.Count != 0 || structure.Conformances.Count != 0);
        Assert.DoesNotContain(lowered.Functions, function => function.TypeParameters.Count != 0);
        Assert.DoesNotContain(lowered.Functions.SelectMany(function => function.Parameters), parameter =>
            parameter.Type.Contains('<', StringComparison.Ordinal) || parameter.Type is "IValue" or "T");
        Assert.DoesNotContain(generic.Variables, variable =>
            variable.Name.Contains("generic", StringComparison.OrdinalIgnoreCase)
            || variable.Name.Contains("interface", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Specialized_helper_adopts_the_same_target_placement_as_its_handwritten_shape(bool isInline)
    {
        var genericSource = WithInline(GenericPlacementSource, isInline);
        var handwrittenSource = WithInline(HandwrittenPlacementSource, isInline);
        var lowered = Target.Lower(genericSource);
        var genericHelper = Assert.Single(lowered.Functions, function =>
            function.Parameters.Count == 2
            && function.Parameters[0].Type == "State"
            && function.Parameters[0].IsRef
            && !function.Parameters[0].IsReceiver);

        AssertSamePlacement(genericSource, genericHelper.Name, handwrittenSource, "Work");
        Assert.DoesNotContain(lowered.Functions, function => function.TypeParameters.Count != 0);
        Assert.DoesNotContain(lowered.Functions.SelectMany(function => function.Parameters), parameter =>
            parameter.Type.Contains('<', StringComparison.Ordinal) || parameter.Type is "T" or "IValue");
        foreach (var source in new[] { genericSource, handwrittenSource })
        {
            var run = Target.Run(source);
            run.RunFrames(4);
            run.AssertValues("state.value=3");
        }
    }

    [Fact]
    public void Concrete_generic_recursion_reaches_the_language_recursion_diagnostic()
    {
        var generic = DiagnosticAssert.ThrowsCode(() => Target.Compile(GenericRecursiveSource), DiagnosticCodes.RecursiveFunction);
        var handwritten = DiagnosticAssert.ThrowsCode(() => Target.Compile(HandwrittenRecursiveSource), DiagnosticCodes.RecursiveFunction);

        Assert.Contains("' calls itself;", generic.Message, StringComparison.Ordinal);
        Assert.StartsWith("Function 'Again' calls itself;", handwritten.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("specialization", generic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Specialized_generic_class_field_has_the_layout_of_its_handwritten_class()
    {
        var generic = Target.Build(GenericFieldSource);
        var handwritten = Target.Build(HandwrittenFieldSource);

        Assert.Equal(Layout(handwritten), Layout(generic));
        Target.RunToDone(generic).AssertValues("total=15");
        Target.RunToDone(handwritten).AssertValues("total=15");
    }

    [Fact]
    public void Specialized_generic_class_can_be_a_field_of_the_game_class()
    {
        var game = GameFields(Target.Build(GenericGameFieldSource));

        var members = game.Where(variable => variable.Name.StartsWith("game.squad.members[", StringComparison.Ordinal)).ToList();
        var frames = Assert.Single(game, variable => variable.Name == "game.frames");
        Assert.Equal(3, game.Count);
        Assert.Equal(
            [("game.squad.members[0].v", members[0].Address, 1), ("game.squad.members[1].v", members[0].Address + 1, 1)],
            Layout(members));
        Assert.Equal(1, frames.Size);
        Assert.DoesNotContain(members, member => member.Address == frames.Address);
    }

    [Fact]
    public void Constant_capacity_closes_one_layout_per_value_and_loops_over_every_slot()
    {
        var build = Target.Build(ConstantPoolSource);

        var variables = build.Variables.ToDictionary(variable => variable.Name);
        var big = Enumerable.Range(0, 4).Select(index => variables[$"big.slots[{index}].value"]).ToList();
        var small = Enumerable.Range(0, 2).Select(index => variables[$"small.slots[{index}].value"]).ToList();
        Assert.Equal(Enumerable.Range(big[0].Address, 4), big.Select(variable => variable.Address));
        Assert.Equal(Enumerable.Range(small[0].Address, 2), small.Select(variable => variable.Address));
        Assert.DoesNotContain(variables.Keys, name => name.StartsWith("big.slots[4]", StringComparison.Ordinal)
                                                     || name.StartsWith("small.slots[2]", StringComparison.Ordinal));
        var run = Target.RunToDone(build);
        Assert.All(big, slot => Assert.Equal(2, run.ByteAt(slot.Address)));
        Assert.All(small, slot => Assert.Equal(1, run.ByteAt(slot.Address)));
        run.AssertValues("bigSum=8 smallSum=2 bigSize=4 smallSize=2 guard=90");
    }

    [Fact]
    public void Constant_capacity_pool_can_be_a_field_of_the_game_class()
    {
        var build = Target.Build(ConstantPoolGameFieldSource);

        var game = GameFields(build);
        var slots = game.Where(variable => variable.Name.StartsWith("game.enemies.slots[", StringComparison.Ordinal)).ToList();
        var framesVariable = Assert.Single(game, variable => variable.Name == "game.frames");
        Assert.Equal(4, game.Count);
        Assert.Equal(
            [
                ("game.enemies.slots[0].value", slots[0].Address, 1),
                ("game.enemies.slots[1].value", slots[0].Address + 1, 1),
                ("game.enemies.slots[2].value", slots[0].Address + 2, 1),
            ],
            Layout(slots));
        Assert.Equal(1, framesVariable.Size);
        Assert.DoesNotContain(slots, slot => slot.Address == framesVariable.Address);
        var run = Target.Run(build);
        run.RunFrames(6);
        var frames = run.ByteAt(framesVariable.Address);
        Assert.True(frames > 0, "The game never ran its update.");
        Assert.All(slots, slot => Assert.Equal(frames, run.ByteAt(slot.Address)));
    }

    /// <summary>
    /// Asserts that a specialized helper is placed as its handwritten shape is, inline or as a
    /// subroutine, as the target's build shows it.
    /// </summary>
    private protected abstract void AssertSamePlacement(string genericSource, string genericHelper, string handwrittenSource, string handwrittenHelper);

    private static IEnumerable<(string Name, int Address, int Size)> Layout(TargetBuild build) => Layout(build.Variables);

    private static IEnumerable<(string Name, int Address, int Size)> Layout(IEnumerable<CodegenVariable> variables) =>
        variables.Select(variable => (variable.Name, variable.Address, variable.Size));

    private static List<CodegenVariable> GameFields(TargetBuild build) =>
        [.. build.Variables.Where(variable => variable.Name.StartsWith("game.", StringComparison.Ordinal))];

    private static string WithInline(string source, bool isInline) =>
        source.Replace("INLINE ", isInline ? "inline " : string.Empty, StringComparison.Ordinal);

    private void AssertExecuted(TargetBuild build) =>
        Target.RunToDone(build).AssertValues("heroRead=5 enemyRead=9 staticHero=4 staticEnemy=7 before=25");

    private protected const string GenericPlacementSource = """
        interface IMutable { void Add(u8 amount); }
        struct State : IMutable { u8 value; void Add(u8 amount) { value += amount; } }
        INLINE void Work<T>(ref T item, u8 amount) where T : IMutable
        {
            item.Add(amount);
            if (amount == 1) { return; }
            if (amount == 2) { return; }
            if (amount == 3) { return; }
        }
        void Main()
        {
            State state;
            Work(ref state, 1);
            Work(ref state, 2);
        }
        """;

    private protected const string HandwrittenPlacementSource = """
        struct State { u8 value; void Add(u8 amount) { value += amount; } }
        INLINE void Work(ref State item, u8 amount)
        {
            item.Add(amount);
            if (amount == 1) { return; }
            if (amount == 2) { return; }
            if (amount == 3) { return; }
        }
        void Main()
        {
            State state;
            Work(ref state, 1);
            Work(ref state, 2);
        }
        """;

    private protected const string GenericRecursiveSource = """
        interface IMarker { }
        struct State : IMarker { }
        void Again<T>(T value) where T : IMarker { Again<T>(value); }
        void Main() { State state; Again(state); }
        """;

    private protected const string HandwrittenRecursiveSource = """
        struct State { }
        void Again(State value) { Again(value); }
        void Main() { State state; Again(state); }
        """;

    private protected const string GenericSource = """
        interface IValue { pure u8 Value(); }
        struct Hero : IValue { u8 value; pure u8 Value() => value; }
        struct Enemy : IValue { u8 value; }
        pure u8 Value(this Enemy enemy) => enemy.value;

        struct Cell<T> where T : IValue
        {
            u8 stored;
            static inline pure u8 ReadValue(T item) => item.Value();
        }
        inline pure u8 Read<T>(T item) where T : IValue => item.Value();
        inline pure u8 ReadCell<T>(Cell<T> cell, T item) where T : IValue => cell.stored + Read(item);

        void Main()
        {
            Video.Init();
            Cell<Hero> heroCell;
            Cell<Enemy> enemyCell;
            Hero hero;
            Enemy enemy;
            heroCell.stored = 1;
            enemyCell.stored = 2;
            hero.value = 4;
            enemy.value = 7;
            u8 heroRead = ReadCell(heroCell, hero);
            u8 enemyRead = ReadCell<Enemy>(enemyCell, enemy);
            u8 staticHero = Cell<Hero>.ReadValue(hero);
            u8 staticEnemy = Cell<Enemy>.ReadValue(enemy);
            u8 before = heroRead + enemyRead;
            before += staticHero;
            before += staticEnemy;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private protected const string HandwrittenSource = """
        struct Hero { u8 value; pure u8 Value() => value; }
        struct Enemy { u8 value; }
        pure u8 Value(this Enemy enemy) => enemy.value;
        struct HeroCell { u8 stored; }
        struct EnemyCell { u8 stored; }
        inline pure u8 ReadHeroStatic(Hero item) => item.Value();
        inline pure u8 ReadEnemyStatic(Enemy item) => item.Value();
        inline pure u8 ReadHero(Hero item) => item.Value();
        inline pure u8 ReadEnemy(Enemy item) => item.Value();
        inline pure u8 ReadHeroCell(HeroCell cell, Hero item) => cell.stored + ReadHero(item);
        inline pure u8 ReadEnemyCell(EnemyCell cell, Enemy item) => cell.stored + ReadEnemy(item);

        void Main()
        {
            Video.Init();
            HeroCell heroCell;
            EnemyCell enemyCell;
            Hero hero;
            Enemy enemy;
            heroCell.stored = 1;
            enemyCell.stored = 2;
            hero.value = 4;
            enemy.value = 7;
            u8 heroRead = ReadHeroCell(heroCell, hero);
            u8 enemyRead = ReadEnemyCell(enemyCell, enemy);
            u8 staticHero = ReadHeroStatic(hero);
            u8 staticEnemy = ReadEnemyStatic(enemy);
            u8 before = heroRead + enemyRead;
            before += staticHero;
            before += staticEnemy;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private protected const string GenericFieldSource = """
        interface IValue { u8 Value(); }
        struct Holder
        {
            u8 before;
            Squad<Hero> squad;
            Hero leader;
            u8 after;
        }
        struct Squad<T> where T : IValue
        {
            T members[2];
            u8 Sum() => members[0].Value() + members[1].Value();
        }
        struct Hero : IValue { u8 v; u8 Value() => v; }
        void Main()
        {
            Holder holder;
            holder.before = 1;
            holder.squad.members[0].v = 2;
            holder.squad.members[1].v = 3;
            holder.leader.v = 4;
            holder.after = 5;
            u8 total = holder.squad.Sum() + holder.before + holder.leader.Value() + holder.after;
            u8 done = 1;
            while (true) { }
        }
        """;

    private protected const string HandwrittenFieldSource = """
        struct Hero { u8 v; u8 Value() => v; }
        struct HeroSquad
        {
            Hero members[2];
            u8 Sum() => members[0].Value() + members[1].Value();
        }
        struct Holder
        {
            u8 before;
            HeroSquad squad;
            Hero leader;
            u8 after;
        }
        void Main()
        {
            Holder holder;
            holder.before = 1;
            holder.squad.members[0].v = 2;
            holder.squad.members[1].v = 3;
            holder.leader.v = 4;
            holder.after = 5;
            u8 total = holder.squad.Sum() + holder.before + holder.leader.Value() + holder.after;
            u8 done = 1;
            while (true) { }
        }
        """;

    private protected const string ConstantPoolDeclarations = """
        interface IActor { pure u8 Value(); void Update(); }
        struct Crawler : IActor { u8 value; pure u8 Value() => value; void Update() { value += 1; } }
        struct Pool<T, const N> where T : IActor
        {
            T slots[N];
            void UpdateAll()
            {
                for (u8 i in 0..N)
                {
                    slots[i].Update();
                }
            }
            inline u8 Sum()
            {
                u8 total = 0;
                for (u8 i in 0..N)
                {
                    total += slots[i].Value();
                }
                return total;
            }
        }

        """;

    private protected const string ConstantPoolSource = ConstantPoolDeclarations + """
        const u8 Capacity = 4;
        void Main()
        {
            Pool<Crawler, Capacity> big;
            Pool<Crawler, 2> small;
            u8 guard = 0x5A;
            big.UpdateAll();
            big.UpdateAll();
            small.UpdateAll();
            u8 bigSum = big.Sum();
            u8 smallSum = small.Sum();
            u8 bigSize = sizeof(Pool<Crawler, 4>);
            u8 smallSize = sizeof(Pool<Crawler, 2>);
            u8 done = 1;
            while (true) { }
        }
        """;

    private protected const string ConstantPoolGameFieldSource = ConstantPoolDeclarations + """
        struct G : IGame
        {
            Pool<Crawler, 3> enemies;
            u8 frames;
            void Start() { }
            void Update()
            {
                enemies.UpdateAll();
                frames += 1;
            }
            void Draw() { }
        }
        void Main() { G game; Game.Run(ref game); }
        """;

    private protected const string GenericGameFieldSource = """
        interface IValue { u8 Value(); }
        struct Hero : IValue { u8 v; u8 Value() => v; }
        struct Squad<T> where T : IValue { T members[2]; }
        struct G : IGame
        {
            Squad<Hero> squad;
            u8 frames;
            void Start() { }
            void Update() { frames += 1; }
            void Draw() { }
        }
        void Main() { G game; Game.Run(ref game); }
        """;
}
