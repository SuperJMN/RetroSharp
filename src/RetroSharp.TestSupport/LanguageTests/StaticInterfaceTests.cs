namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Static interfaces on every target that runs them: a program written against an interface
/// compiles to the very ROM of its concrete specialization, so no interface state, dispatch or
/// specialized helper is left at run time. Each target project derives a sealed class that names
/// its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class StaticInterfaceTests
{
    // Each program reads both counters through interface helpers: one sums them in a helper, the
    // other reads each through its own helper.
    public static TheoryData<string, string> Programs => new()
    {
        { SumInterfaceSource, SumConcreteSource },
        { PairInterfaceSource, PairConcreteSource },
    };

    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [MemberData(nameof(Programs))]
    public void Static_interfaces_execute_like_concrete_specializations_without_runtime_interface_state(string interfaceSource, string concreteSource)
    {
        var interfaceBuild = Target.Build(interfaceSource);
        var concreteBuild = Target.Build(concreteSource);
        var lowered = Target.Lower(interfaceSource);

        foreach (var build in new[] { interfaceBuild, concreteBuild })
        {
            var run = Target.Run(build);
            run.RunUntil("done", 1);
            run.AssertValues("before=11 after=16 heroValue=7 enemyValue=9");
        }

        Assert.Equal(concreteBuild.Variables, interfaceBuild.Variables);
        Assert.Equal(concreteBuild.CpuWorkUpper, interfaceBuild.CpuWorkUpper);
        Assert.Equal(concreteBuild.Rom, interfaceBuild.Rom);
        Assert.Empty(lowered.Interfaces);
        Assert.DoesNotContain(lowered.Structs, structure => structure.Conformances.Count != 0);
        Assert.DoesNotContain(lowered.Functions, function =>
            function.Parameters.Any(parameter => parameter.Type == "ICounter")
            || function.Name is "Sum" or "ReadLeft" or "ReadRight" or "ReadCounter" or "Bump" or "Observe");
        Assert.DoesNotContain(interfaceBuild.Variables, variable =>
            variable.Name.Contains("interface", StringComparison.OrdinalIgnoreCase)
            || variable.Name.Contains("__rs_spec_", StringComparison.Ordinal));
    }

    // Each program gives members bodies in its interfaces, and its pair writes those members by hand on every type
    // that takes them: a body runs as the member written on the type, so both compile to the same ROM.
    public static TheoryData<string, string, string> Bodies => new()
    {
        { ClassAndStructBodiesSource, ClassAndStructByHandSource, "heroTwice=8 heroQuad=16 enemyTwice=8 doubled=8 heroValue=12 enemyValue=8" },
        { StructOnlyBodiesSource, StructOnlyByHandSource, "twice=10 next=7 plus=7" },
        { UnionAndGenericBodiesSource, UnionAndGenericByHandSource, "slotValue=6 switchedValue=12 holderValue=20" },
    };

    [Theory]
    [MemberData(nameof(Bodies))]
    public void An_interface_member_body_runs_as_the_member_written_on_each_type_that_takes_it(string bodiesSource, string byHandSource, string values)
    {
        var bodiesBuild = Target.Build(bodiesSource);
        var byHandBuild = Target.Build(byHandSource);

        foreach (var build in new[] { bodiesBuild, byHandBuild })
        {
            var run = Target.Run(build);
            run.RunUntil("done", 1);
            run.AssertValues(values);
        }

        Assert.Equal(byHandBuild.Rom, bodiesBuild.Rom);
    }

    // A class and a struct take the bodies of a composed interface: a body calls a requirement, another body and a
    // member that two interfaces declare, and a method of the class calls a body as one of its own; the struct writes
    // one member itself, which wins, also through an interface parameter.
    private const string ClassAndStructBodiesSource = """
        interface IValue
        {
            pure u8 Read();
        }

        interface ICounter : IValue
        {
            pure u8 Read();
            void Add(u8 amount);
            pure u8 Twice() => Read() + Read();
            void Bump() { Add(Twice()); }
        }

        struct Hero : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
            pure u8 Quad() => Twice() + Twice();
        }

        struct Enemy : ICounter
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount) { enemy.value = amount; }
        pure u8 Twice(this Enemy enemy) => enemy.value + 1;

        inline pure u8 Doubled(ICounter source) => source.Twice();

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemy;
            hero.value = 4;
            enemy.value = 7;
            u8 heroTwice = hero.Twice();
            u8 heroQuad = hero.Quad();
            u8 enemyTwice = enemy.Twice();
            u8 doubled = Doubled(hero);
            hero.Bump();
            enemy.Bump();
            u8 heroValue = hero.value;
            u8 enemyValue = enemy.value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string ClassAndStructByHandSource = """
        struct Hero
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
            pure u8 Quad() => Twice() + Twice();
            pure u8 Twice() => Read() + Read();
            void Bump() { Add(Twice()); }
        }

        struct Enemy
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount) { enemy.value = amount; }
        pure u8 Twice(this Enemy enemy) => enemy.value + 1;
        void Bump(this Enemy enemy) { enemy.Add(enemy.Twice()); }

        inline pure u8 Doubled(Hero source) => source.Twice();

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemy;
            hero.value = 4;
            enemy.value = 7;
            u8 heroTwice = hero.Twice();
            u8 heroQuad = hero.Quad();
            u8 enemyTwice = enemy.Twice();
            u8 doubled = Doubled(hero);
            hero.Bump();
            enemy.Bump();
            u8 heroValue = hero.value;
            u8 enemyValue = enemy.value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // A struct conforms through an alias of the interface and writes one member through an
    // alias of itself, which wins over the body; a body's parameter is written with an alias.
    private const string StructOnlyBodiesSource = """
        interface ICounter
        {
            pure u8 Read();
            pure u8 Twice() => Read() + Read();
            pure u8 Next() => Read() + 1;
            pure u8 Plus(Amount amount) => Read() + amount;
        }

        type Amount = u8;
        type Counter = ICounter;
        type Player = Hero;

        struct Hero : Counter
        {
            u8 value;
        }
        pure u8 Read(this Hero hero) => hero.value;
        pure u8 Next(this Player hero) => hero.value + 2;

        void Main()
        {
            Video.Init();
            Hero hero;
            hero.value = 5;
            u8 twice = hero.Twice();
            u8 next = hero.Next();
            u8 plus = hero.Plus(2);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string StructOnlyByHandSource = """
        type Amount = u8;
        type Player = Hero;

        struct Hero
        {
            u8 value;
        }
        pure u8 Read(this Hero hero) => hero.value;
        pure u8 Next(this Player hero) => hero.value + 2;
        pure u8 Twice(this Hero hero) => hero.Read() + hero.Read();
        pure u8 Plus(this Hero hero, Amount amount) => hero.Read() + amount;

        void Main()
        {
            Video.Init();
            Hero hero;
            hero.value = 5;
            u8 twice = hero.Twice();
            u8 next = hero.Next();
            u8 plus = hero.Plus(2);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    // A union projects a member its cases take from a body, also into a switch's designations, and a generic struct
    // takes the body for each closed type, here reached only through an interface parameter.
    private const string UnionAndGenericBodiesSource = """
        interface ICounter
        {
            pure u8 Read();
            void Add(u8 amount);
            void Bump() { Add(Read()); }
        }

        struct Hero : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        struct Enemy : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value = amount; }
        }

        struct Holder<T> : ICounter
        {
            T item;
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        union Slot(Hero, Enemy) : ICounter;

        inline void BumpThrough(ref ICounter target) { target.Bump(); }

        void Main()
        {
            Video.Init();
            Hero hero;
            hero.value = 3;
            Slot slot = hero;
            slot.Bump();
            u8 slotValue = slot.Read();
            switch (slot)
            {
                case Hero caseHero { caseHero.Bump(); }
                case Enemy caseEnemy { caseEnemy.Bump(); }
            }
            u8 switchedValue = slot.Read();
            Holder<Hero> holder;
            holder.value = 5;
            BumpThrough(ref holder);
            BumpThrough(ref holder);
            u8 holderValue = holder.value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string UnionAndGenericByHandSource = """
        interface ICounter
        {
            pure u8 Read();
            void Add(u8 amount);
            void Bump();
        }

        struct Hero : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
            void Bump() { Add(Read()); }
        }

        struct Enemy : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value = amount; }
            void Bump() { Add(Read()); }
        }

        struct Holder<T> : ICounter
        {
            T item;
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
            void Bump() { Add(Read()); }
        }

        union Slot(Hero, Enemy) : ICounter;

        inline void BumpThrough(ref ICounter target) { target.Bump(); }

        void Main()
        {
            Video.Init();
            Hero hero;
            hero.value = 3;
            Slot slot = hero;
            slot.Bump();
            u8 slotValue = slot.Read();
            switch (slot)
            {
                case Hero caseHero { caseHero.Bump(); }
                case Enemy caseEnemy { caseEnemy.Bump(); }
            }
            u8 switchedValue = slot.Read();
            Holder<Hero> holder;
            holder.value = 5;
            BumpThrough(ref holder);
            BumpThrough(ref holder);
            u8 holderValue = holder.value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string SumInterfaceSource = """
        interface ICounter
        {
            pure u8 Read();
            void Add(u8 amount);
        }

        struct Hero : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        struct Enemy : ICounter
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount)
        {
            if (amount == 7) { enemy.value = 9; }
            else { enemy.value = 0; }
        }

        inline pure u8 ReadCounter(ICounter source) => source.Read();
        inline pure u8 Sum(ICounter left, ICounter right) =>
            ReadCounter(left) + ReadCounter(right);
        inline void Bump(ref ICounter target, u8 amount = target.Read()) { target.Add(amount: amount); }
        void Observe(ICounter source) { source.Read(); }
        inline pure u8 NextIndex(u8 index) => index;

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemies[2];
            u8 selectedIndex = 0;
            hero.value = 4;
            enemies[0].value = 7;
            enemies[1].value = 2;
            Observe(hero);
            Observe(hero);
            u8 before = Sum(hero, enemies[0]);
            Bump(ref hero, amount: 3);
            Bump(ref enemies[NextIndex(selectedIndex)]);
            u8 after = Sum(hero, enemies[0]);
            u8 heroValue = hero.value;
            u8 enemyValue = enemies[0].value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string SumConcreteSource = """
        struct Hero
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        struct Enemy
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount)
        {
            if (amount == 7) { enemy.value = 9; }
            else { enemy.value = 0; }
        }

        inline pure u8 ReadHeroConcrete(Hero source) => source.Read();
        inline pure u8 ReadEnemyConcrete(Enemy source) => source.Read();
        inline pure u8 SumConcrete(Hero left, Enemy right) =>
            ReadHeroConcrete(left) + ReadEnemyConcrete(right);
        inline void BumpHero(ref Hero target, u8 amount = target.Read()) { target.Add(amount: amount); }
        inline void BumpEnemy(ref Enemy target, u8 amount = target.Read()) { target.Add(amount: amount); }
        void ObserveConcrete(Hero source) { source.Read(); }
        inline pure u8 NextIndex(u8 index) => index;

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemies[2];
            u8 selectedIndex = 0;
            hero.value = 4;
            enemies[0].value = 7;
            enemies[1].value = 2;
            ObserveConcrete(hero);
            ObserveConcrete(hero);
            u8 before = SumConcrete(hero, enemies[0]);
            BumpHero(ref hero, amount: 3);
            BumpEnemy(ref enemies[NextIndex(selectedIndex)]);
            u8 after = SumConcrete(hero, enemies[0]);
            u8 heroValue = hero.value;
            u8 enemyValue = enemies[0].value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string PairInterfaceSource = """
        interface ICounter
        {
            pure u8 Read();
            void Add(u8 amount);
        }

        struct Hero : ICounter
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        struct Enemy : ICounter
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount)
        {
            if (amount == 7) { enemy.value = 9; }
            else { enemy.value = 0; }
        }

        inline pure u8 ReadCounter(ICounter source) => source.Read();
        inline pure u8 ReadLeft(ICounter left, ICounter right) => ReadCounter(left);
        inline pure u8 ReadRight(ICounter left, ICounter right) => ReadCounter(right);
        inline void Bump(ref ICounter target, u8 amount = target.Read()) { target.Add(amount: amount); }
        void Observe(ICounter source) { source.Read(); }
        inline pure u8 NextIndex(u8 index) => index;

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemies[2];
            u8 selectedIndex = 0;
            hero.value = 4;
            enemies[0].value = 7;
            enemies[1].value = 2;
            Observe(hero);
            Observe(hero);
            u8 beforeLeft = ReadLeft(hero, enemies[0]);
            u8 beforeRight = ReadRight(hero, enemies[0]);
            u8 before = beforeLeft + beforeRight;
            Bump(ref hero, amount: 3);
            Bump(ref enemies[NextIndex(selectedIndex)]);
            u8 afterLeft = ReadLeft(hero, enemies[0]);
            u8 afterRight = ReadRight(hero, enemies[0]);
            u8 after = afterLeft + afterRight;
            u8 heroValue = hero.value;
            u8 enemyValue = enemies[0].value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string PairConcreteSource = """
        struct Hero
        {
            u8 value;
            pure u8 Read() => value;
            void Add(u8 amount) { value += amount; }
        }

        struct Enemy
        {
            u8 value;
        }
        pure u8 Read(this Enemy enemy) => enemy.value;
        void Add(this Enemy enemy, u8 amount)
        {
            if (amount == 7) { enemy.value = 9; }
            else { enemy.value = 0; }
        }

        inline pure u8 ReadHeroConcrete(Hero source) => source.Read();
        inline pure u8 ReadEnemyConcrete(Enemy source) => source.Read();
        inline pure u8 ReadLeftConcrete(Hero left, Enemy right) => ReadHeroConcrete(left);
        inline pure u8 ReadRightConcrete(Hero left, Enemy right) => ReadEnemyConcrete(right);
        inline void BumpHero(ref Hero target, u8 amount = target.Read()) { target.Add(amount: amount); }
        inline void BumpEnemy(ref Enemy target, u8 amount = target.Read()) { target.Add(amount: amount); }
        void ObserveConcrete(Hero source) { source.Read(); }
        inline pure u8 NextIndex(u8 index) => index;

        void Main()
        {
            Video.Init();
            Hero hero;
            Enemy enemies[2];
            u8 selectedIndex = 0;
            hero.value = 4;
            enemies[0].value = 7;
            enemies[1].value = 2;
            ObserveConcrete(hero);
            ObserveConcrete(hero);
            u8 beforeLeft = ReadLeftConcrete(hero, enemies[0]);
            u8 beforeRight = ReadRightConcrete(hero, enemies[0]);
            u8 before = beforeLeft + beforeRight;
            BumpHero(ref hero, amount: 3);
            BumpEnemy(ref enemies[NextIndex(selectedIndex)]);
            u8 afterLeft = ReadLeftConcrete(hero, enemies[0]);
            u8 afterRight = ReadRightConcrete(hero, enemies[0]);
            u8 after = afterLeft + afterRight;
            u8 heroValue = hero.value;
            u8 enemyValue = enemies[0].value;
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;
}
