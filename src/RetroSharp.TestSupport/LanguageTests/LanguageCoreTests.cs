namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The language's core constructs compile and run alike on every target: initializers, constants,
/// literals, <c>sizeof</c>, <c>offsetof</c>, enums, ranges, bool flags, struct array addressing,
/// word arithmetic and target intrinsic selection. Where a construct names what a simpler program
/// spells out, both build the same ROM. Each target project derives a sealed class that names its
/// <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class LanguageCoreTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Compiles_struct_initializer_like_explicit_member_assignments()
    {
        const string explicitSource = """
                                      struct Vec2 {
                                          u8 x;
                                          u8 y;
                                      }

                                      void Main() {
                                          Video.Init();
                                          u8 seed = 4;
                                          Vec2 position;
                                          position.x = 2;
                                          position.y = seed + 1;
                                          return;
                                      }
                                      """;

        const string initializerSource = """
                                         struct Vec2 {
                                             u8 x;
                                             u8 y;
                                         }

                                         void Main() {
                                             Video.Init();
                                             u8 seed = 4;
                                             Vec2 position = { y: seed + 1, x: 2 };
                                             return;
                                         }
                                         """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(initializerSource));
    }

    [Fact]
    public void Compiles_struct_initializer_shorthand_like_explicit_member_assignments()
    {
        const string explicitSource = """
                                      struct Vec2 {
                                          u8 x;
                                          u8 y;
                                      }

                                      void Main() {
                                          Video.Init();
                                          u8 x = 2;
                                          u8 y = 4;
                                          Vec2 position;
                                          position.x = x;
                                          position.y = y + 1;
                                          return;
                                      }
                                      """;

        const string initializerSource = """
                                         struct Vec2 {
                                             u8 x;
                                             u8 y;
                                         }

                                         void Main() {
                                             Video.Init();
                                             u8 x = 2;
                                             u8 y = 4;
                                             Vec2 position = { x, y: y + 1 };
                                             return;
                                         }
                                         """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(initializerSource));
    }

    // A constant takes no storage and no code: the program builds the ROM its literals build.
    [Fact]
    public void Compiles_const_identifiers_as_the_literals_they_name()
    {
        const string source = """
                              const u8 StartX = 40;
                              const u8 Copy = StartX - 39;

                              void Main() {
                                  Video.Init();
                                  i16 x = StartX;
                                  i16 y = Copy;
                                  i16 z = y;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("x=40 y=1 z=1");
        AssertBuildsLike(build.Rom, source, ("const u8 StartX = 40;", ""), ("const u8 Copy = StartX - 39;", ""), ("= StartX;", "= 40;"), ("= Copy;", "= 1;"));
    }

    [Fact]
    public void Compiles_local_const_identifiers_as_the_literals_they_name()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  const u8 StartX = 40;
                                  const u8 Copy = StartX + 1;
                                  i16 x = Copy;
                                  i16 y = 1;
                                  i16 z = x;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("x=41 y=1 z=41");
        AssertBuildsLike(build.Rom, source, ("const u8 StartX = 40;", ""), ("const u8 Copy = StartX + 1;", ""), ("= Copy;", "= 41;"));
    }

    [Fact]
    public void Compiles_hex_binary_and_separated_literals_like_decimal_immediates()
    {
        const string decimalSource = """
                                     const Mask = 160;
                                     const Tile = 42;

                                     void Main() {
                                         Video.Init();
                                         u8 flags = Mask | 15;
                                         u8 tile = Tile;
                                         u16 distance = 128;
                                         return;
                                     }
                                     """;

        const string literalSource = """
                                     const Mask = 0b1010_0000;
                                     const Tile = 0x2A;

                                     void Main() {
                                         Video.Init();
                                         u8 flags = Mask | 0x0F;
                                         u8 tile = Tile;
                                         u16 distance = 1_28u16;
                                         return;
                                     }
                                     """;

        Assert.Equal(Target.Compile(decimalSource), Target.Compile(literalSource));
    }

    [Fact]
    public void Compiles_sizeof_type_as_the_size_literal()
    {
        const string source = """
                              struct Actor {
                                  u8 x;
                                  u16 y;
                                  bool active;
                              }

                              void Main() {
                                  Video.Init();
                                  u8 actorSize = sizeof(Actor);
                                  u8 pointerSize = sizeof(ptr<u8>);
                                  u8 copy = actorSize;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("actorSize=4 pointerSize=2 copy=4");
        AssertBuildsLike(build.Rom, source, ("sizeof(Actor)", "4"), ("sizeof(ptr<u8>)", "2"));
    }

    [Fact]
    public void Compiles_offsetof_field_as_the_offset_literal()
    {
        const string source = """
                              struct Actor {
                                  u8 x;
                                  u16 y;
                                  bool active;
                              }

                              void Main() {
                                  Video.Init();
                                  u8 yOffset = offsetof(Actor, y);
                                  u8 activeOffset = offsetof(Actor, active);
                                  u8 copy = yOffset;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("yOffset=1 activeOffset=3 copy=1");
        AssertBuildsLike(build.Rom, source, ("offsetof(Actor, y)", "1"), ("offsetof(Actor, active)", "3"));
    }

    [Fact]
    public void Compiles_fixed_size_array_initializer_like_explicit_assignments()
    {
        const string explicitSource = """
                                      void Main() {
                                          Video.Init();
                                          u8 seed = 3;
                                          u8 values[4];
                                          values[0] = 1;
                                          values[1] = seed;
                                          values[2] = seed + 1;
                                          u8 copy = values[3];
                                          return;
                                      }
                                      """;

        const string initializerSource = """
                                         void Main() {
                                             Video.Init();
                                             u8 seed = 3;
                                             u8 values[4] = [1, seed, seed + 1];
                                             u8 copy = values[3];
                                             return;
                                         }
                                         """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(initializerSource));
    }

    [Fact]
    public void Compiles_struct_array_initializer_like_explicit_field_assignments()
    {
        const string explicitSource = """
                                      struct Actor {
                                          u8 x;
                                          u8 y;
                                          bool active;
                                      }

                                      void Main() {
                                          Video.Init();
                                          u8 seed = 3;
                                          Actor actors[3];
                                          actors[0].x = 1;
                                          actors[0].active = 1;
                                          actors[1].y = seed + 1;
                                          u8 copy = actors[2].active;
                                          return;
                                      }
                                      """;

        const string initializerSource = """
                                         struct Actor {
                                             u8 x;
                                             u8 y;
                                             bool active;
                                         }

                                         void Main() {
                                             Video.Init();
                                             u8 seed = 3;
                                             Actor actors[3] = [{ x: 1, active: 1 }, { y: seed + 1 }];
                                             u8 copy = actors[2].active;
                                             return;
                                         }
                                         """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(initializerSource));
    }

    [Fact]
    public void Compiles_array_initializer_with_inferred_length_like_explicit_length()
    {
        const string explicitLengthSource = """
                                            void Main() {
                                                Video.Init();
                                                u8 seed = 3;
                                                u8 values[3] = [1, seed, seed + 1];
                                                u8 size = countof(values);
                                                return;
                                            }
                                            """;

        const string inferredLengthSource = """
                                            void Main() {
                                                Video.Init();
                                                u8 seed = 3;
                                                u8 values[] = [1, seed, seed + 1];
                                                u8 size = countof(values);
                                                return;
                                            }
                                            """;

        Assert.Equal(Target.Compile(explicitLengthSource), Target.Compile(inferredLengthSource));
    }

    [Fact]
    public void Compiles_enum_members_as_the_values_they_name()
    {
        const string source = """
                              enum Tile {
                                  Empty,
                                  Brick = 40,
                                  Bonus
                              }

                              void Main() {
                                  Tile tile = Tile.Brick;
                                  Tile bonus = Tile.Bonus;
                                  Tile copy = tile;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("tile=40 bonus=41 copy=40");
        AssertBuildsLike(build.Rom, source, ("enum Tile {\n    Empty,\n    Brick = 40,\n    Bonus\n}\n", ""), ("Tile.Brick", "40"), ("Tile.Bonus", "41"), ("Tile tile", "u8 tile"), ("Tile bonus", "u8 bonus"), ("Tile copy", "u8 copy"));
    }

    [Fact]
    public void Compiles_range_membership_condition_like_explicit_bounds_checks()
    {
        const string explicitSource = """
                                      void Main() {
                                          u8 tile = 2;
                                          u8 hit = 0;
                                          if (tile >= 1 && tile < 4) {
                                              hit = 1;
                                          }
                                          return;
                                      }
                                      """;

        const string membershipSource = """
                                        void Main() {
                                            u8 tile = 2;
                                            u8 hit = 0;
                                            if (tile in 1..4) {
                                                hit = 1;
                                            }
                                            return;
                                        }
                                        """;

        Assert.Equal(Target.Compile(explicitSource), Target.Compile(membershipSource));
    }

    [Fact]
    public void Compiles_untyped_constants_as_folded_literals()
    {
        const string source = """
                              const BaseValue = 4;
                              void Main() {
                                  u8 value = BaseValue;
                                  u8 first = value;
                                  const NextValue = BaseValue + 1;
                                  value = NextValue;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("first=4 value=5");
        AssertBuildsLike(build.Rom, source, ("const BaseValue = 4;", ""), ("const NextValue = BaseValue + 1;", ""), ("= BaseValue;", "= 4;"), ("= NextValue;", "= 5;"));
    }

    // The C# names of the fixed-width integers are those types wherever a type is written, so the program builds the
    // same ROM as with u8, i8, u16 and i16.
    [Fact]
    public void Byte_sbyte_ushort_and_short_compile_as_u8_i8_u16_and_i16()
    {
        const string source = """
                              const byte Base = 3;
                              struct Pair { byte low; sbyte delta; }
                              struct Mover { ushort x; short dx; }
                              byte Twice(byte value) => value + value;
                              short Back(sbyte step, ushort from) => (short)from + step;
                              void Main() {
                                  byte steps = Twice(Base);
                                  Pair pair;
                                  pair.delta = -2;
                                  Mover mover;
                                  mover.x = 300;
                                  mover.dx = Back(pair.delta, mover.x);
                                  sbyte cells[2];
                                  cells[1] = (sbyte)sizeof(ushort);
                                  short back = mover.dx;
                                  sbyte cell = cells[1];
                                  short neg = back - 300;
                                  u8 below = 0;
                                  if (neg < 0) { below = 1; }
                                  ushort big = mover.x - 400;
                                  u8 high = 0;
                                  if (big > 1000) { high = 1; }
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("steps=6 back=298 cell=2 below=1 high=1");
        AssertBuildsLike(build.Rom, source, ("sbyte", "i8"), ("byte", "u8"), ("ushort", "u16"), ("short", "i16"));
    }

    [Fact]
    public void Bool_flags_lower_like_int_flags_with_explicit_comparisons()
    {
        const string intSource = """
                                 type Pixel = i16;
                                 struct S { u8 grounded; u8 moving; Pixel x; }
                                 inline void step(this S s, u8 grounded) {
                                     if (grounded != 0) { s.x += 1; }
                                     if (s.grounded == 0) { s.x += 1; }
                                 }
                                 void Main() {
                                     Video.Init();
                                     S s; s.grounded = 1; s.moving = 0; s.x = 0;
                                     s.step(s.grounded);
                                     Pixel frame = s.grounded switch { 0 => 4, _ => s.moving switch { 0 => 0, _ => 7 } };
                                     i16 sink = frame + s.x;
                                     if (sink != 0) { Video.Present(); }
                                     u8 done = 1; while (true) { }
                                 }
                                 """;

        const string boolSource = """
                                  type Pixel = i16;
                                  struct S { bool grounded; bool moving; Pixel x; }
                                  inline void step(this S s, bool grounded) {
                                      if (grounded) { s.x += 1; }
                                      if (!s.grounded) { s.x += 1; }
                                  }
                                  void Main() {
                                      Video.Init();
                                      S s; s.grounded = true; s.moving = false; s.x = 0;
                                      s.step(s.grounded);
                                      Pixel frame = s.grounded switch { false => 4, _ => s.moving switch { false => 0, _ => 7 } };
                                      i16 sink = frame + s.x;
                                      if (sink != 0) { Video.Present(); }
                                      u8 done = 1; while (true) { }
                                  }
                                  """;

        Target.RunToDone(intSource).AssertValues("sink=1 frame=0 s.x=1");
        Target.RunToDone(boolSource).AssertValues("sink=1 frame=0 s.x=1");
    }

    [Fact]
    public void Direct_legacy_resource_declarations_are_rejected()
    {
        const string source = """
                              void Main() {
                                  world_column(0, 1, 2);
                                  world_map(1, 10, 2);
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.UndeclaredCall);
        Assert.Contains("world_column", exception.Message, StringComparison.Ordinal);
    }

    // A struct array element's address is computed at run time from its index, whatever the
    // element's stride and the width and offset of the field.
    [Theory]
    [MemberData(nameof(StructArrayPrograms))]
    public void Runtime_struct_array_addressing_preserves_mixed_width_values_and_mutations(string source, string expected)
    {
        Target.RunToDone(source).AssertValues(expected);
    }

    public static TheoryData<string, string> StructArrayPrograms => new()
    {
        {
            """
            struct Actor {
                u16 worldX;
                u8 y;
                u8 active;
                u8 state0;
                u8 state1;
                u8 state2;
                u8 state3;
                u8 state4;
                u8 state5;
                u8 state6;
                u8 state7;
                u8 kind;
            }

            void Main() {
                Video.Init();
                Actor actors[3];
                u8 i = 2;
                actors[i].worldX = 0x1234u16;
                actors[i].active = 7;
                actors[i].active += 5;
                u16 wordCopy = actors[i].worldX;
                u8 byteCopy = actors[i].active;
                u8 done = 1;
                while (true) { }
            }
            """,
            "actors[2].worldX=4660 actors[2].active=12 wordCopy=4660 byteCopy=12"
        },
        {
            """
            struct Entry {
                u8 tag;
                u16 worldX;
                u8 y;
                bool active;
            }

            void Main() {
                Entry entries[4];
                u8 i = 3;
                entries[i].tag = 0xA5;
                entries[i].worldX = 0x1234u16;
                entries[i].y = 7;
                entries[i].y += 2;
                entries[i].active = true;
                u8 tagCopy = entries[i].tag;
                u16 worldXCopy = entries[i].worldX;
                u8 yCopy = entries[i].y;
                bool activeCopy = entries[i].active;
                u8 done = 1;
                while (true) { }
            }
            """,
            "tagCopy=165 worldXCopy=4660 yCopy=9 activeCopy=1"
        },
    };

    // A local declared without an initializer starts at zero each time its declaration runs, even
    // where an earlier run of the same declaration left a value in its storage: an array, a struct, an
    // array of structs, a union, an array of unions and a union inside a struct that a struct holds.
    [Fact]
    public void A_local_declared_without_an_initializer_starts_at_zero_each_time_it_is_declared()
    {
        const string source = """
                              struct A { u8 value; }
                              struct B { u8 value; }
                              union U(A, B);
                              struct Holder { U inner; }
                              struct Outer { u8 before; Holder held; }

                              void Main() {
                                  u8 seen = 0;
                                  for (u8 round in 0..2) {
                                      u8 values[2];
                                      U slot;
                                      A plain;
                                      A pairs[2];
                                      U slots[2];
                                      Outer outer;
                                      seen += values[1] + plain.value + pairs[1].value;
                                      switch (slot)
                                      {
                                          case A first { seen += first.value; }
                                          case B second { seen += 100; }
                                      }
                                      switch (slots[1])
                                      {
                                          case A third { seen += third.value; }
                                          case B fourth { seen += 100; }
                                      }
                                      switch (outer.held.inner)
                                      {
                                          case A fifth { seen += fifth.value; }
                                          case B sixth { seen += 100; }
                                      }
                                      values[1] = 9;
                                      plain.value = 5;
                                      pairs[1].value = 6;
                                      A written = { value: 7 };
                                      slot = written;
                                      slots[1] = written;
                                      outer.held.inner = written;
                                  }
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        Target.RunToDone(source).AssertValues("seen=0");
    }

    // A local the target cannot lay out fails its build, saying why, alike on every target.
    [Theory]
    [MemberData(nameof(RejectedLocalDeclarations))]
    public void Rejects_a_local_declaration_that_cannot_be_laid_out(string body, string expectedMessage)
    {
        var source = $$"""
                       void Main() {
                           {{body}}
                       }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.TargetConstructUnsupported);
        Assert.EndsWith($" target {expectedMessage}", exception.Message, StringComparison.Ordinal);
    }

    // A local initialized with a value of the wrong form fails, saying what to write, alike on every target.
    [Fact]
    public void Rejects_a_local_initializer_of_the_wrong_form()
    {
        const string source = """
                              struct Vec2 {
                                  u8 x;
                                  u8 y;
                              }

                              void Main() {
                                  Vec2 a; a.x = 1; Vec2 b = a;
                              }
                              """;

        DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.InvalidLocalInitializer);
    }

    public static TheoryData<string, string> RejectedLocalDeclarations => new()
    {
        { "u8 x = (SpriteAsset)1;", "only supports explicit casts to byte-backed local types; 'SpriteAsset' is not supported yet." },
        { "u16 w = (SpriteAsset)1;", "only supports explicit casts to byte-backed local types; 'SpriteAsset' is not supported yet." },
    };

    // A type the program declares cannot take the name of a built-in alias, whatever kind of type it declares.
    [Theory]
    [InlineData("struct short { u8 a; }", "Cannot declare 'struct short': 'short' is a built-in name for i16; rename the type.")]
    [InlineData("type byte = u8;", "Cannot declare 'type byte': 'byte' is a built-in name for u8; rename the type.")]
    public void Rejects_a_type_named_like_a_built_in_alias(string declaration, string expectedMessage)
    {
        var source = $$"""
                       {{declaration}}

                       void Main() { }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.TypeAliasViolation);
        Assert.Equal(expectedMessage, exception.Message);
    }

    // An alias names its target wherever the target is declared (#2819), so an alias of an alias declared after it builds
    // the same ROM as the type at the end of the chain.
    [Fact]
    public void An_alias_names_an_alias_declared_after_it()
    {
        const string source = """
                              type A = B;
                              type B = u8;
                              static class Shared { static u8 total; }
                              void Main()
                              {
                                  A a = 7;
                                  Shared.total = a;
                                  u8 seen = Shared.total;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        var build = Target.Build(source);
        Target.RunToDone(build).AssertValues("seen=7");
        AssertBuildsLike(build.Rom, source, ("type A = B;", ""), ("type B = u8;", ""), ("A a", "u8 a"));
    }

    // An alias of a generic type names it with each argument an alias names as that alias's type, the alias declared after
    // it too (#3069).
    [Fact]
    public void An_alias_names_a_generic_type_with_an_argument_aliased_after_it()
    {
        const string source = """
                              type Pack = Box<Item>;
                              type Item = Coin;
                              struct Coin { u8 value; }
                              struct Box<T> { T item; }
                              static class Shared { static u8 total; }
                              void Main()
                              {
                                  Pack pack;
                                  pack.item.value = 7;
                                  Shared.total = pack.item.value;
                                  u8 seen = Shared.total;
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        Target.RunToDone(Target.Build(source)).AssertValues("seen=7");
    }

    // A conformance or a composition written through an alias of an alias declared after it names the interface at the end
    // of the chain, in the bind as in the lowered program (#3069).
    [Theory]
    [InlineData("struct Hero : A { u8 value; }")]
    [InlineData("interface ICounted : A { } struct Hero : ICounted { u8 value; }")]
    public void A_conformance_names_an_interface_through_an_alias_declared_after_it(string hero)
    {
        var source = $$"""
                       interface ICounter { pure u8 Read(); }
                       type A = B;
                       type B = ICounter;
                       {{hero}}
                       pure u8 Read(this Hero hero) => hero.value;
                       static class Shared { static u8 total; }
                       void Main()
                       {
                           Hero hero;
                           hero.value = 7;
                           Shared.total = hero.Read();
                           u8 seen = Shared.total;
                           u8 done = 1;
                           while (true) { }
                       }
                       """;

        Target.RunToDone(Target.Build(source)).AssertValues("seen=7");
    }

    // Aliases that name each other, by name or in a type argument, name no type: the compile stops with one error, at the
    // first of them, naming them.
    [Theory]
    [InlineData("type A = B;\ntype B = A;", "type A = B;", "Type aliases 'A' and 'B' name each other")]
    [InlineData("type A = A;", "type A = A;", "Type alias 'A' names itself")]
    [InlineData("type C = u8;\ntype A = B;\ntype B = Box<A>;\nstruct Box<T> { T item; }", "type A = B;", "Type aliases 'A' and 'B' name each other")]
    [InlineData("type A = Pair<C, B>;\ntype C = u8;\ntype B = A;\nstruct Pair<T, U> { T first; U second; }", "type A = Pair<C, B>;", "Type aliases 'A' and 'B' name each other")]
    public void Rejects_aliases_that_name_each_other(string declarations, string located, string cycle)
    {
        var source = $$"""
                       {{declarations}}

                       void Main()
                       {
                           A a;
                       }
                       """;

        var exception = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.TypeAliasViolation, source, located);
        Assert.Single(exception.Diagnostics);
        Assert.Contains(cycle, exception.Message, StringComparison.Ordinal);
    }

    // A type name is declared once, whatever the kinds: the compile stops and asks for another name.
    [Theory]
    [InlineData("struct Foo { u8 a; } struct Foo { u8 b; }", "struct Foo")]
    [InlineData("struct Foo { u8 a; } enum Foo { A }", "Foo")]
    public void Rejects_a_type_name_declared_twice(string declarations, string quoted)
    {
        var source = $$"""
                       {{declarations}}

                       void Main() { }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.DuplicateTypeDeclaration);
        Assert.Contains(quoted, exception.Message, StringComparison.Ordinal);
        Assert.Contains("choose another name", exception.Message, StringComparison.Ordinal);
    }

    // A scope declares a name once, whatever declares it (#3083): the second declaration is the error, at the bind.
    [Theory]
    [InlineData("u8 x = 1; u8 x = 2;", "u8 x = 2;")]
    [InlineData("u8 x = 1; { u8 x = 2; u8 x = 3; }", "u8 x = 3;")]
    [InlineData("const u8 k = 1; u8 k = 2;", "u8 k = 2;")]
    [InlineData("u8 k = 2; const u8 k = 1;", "const u8 k = 1;")]
    [InlineData("const u8 k = 2; const u8 k = 1;", "const u8 k = 1;")]
    [InlineData("u8 a[2]; u8 a[3];", "u8 a[3];")]
    [InlineData("SpriteAsset marker = Sprite.Asset(\"marker.png\"); SpriteAsset marker = Sprite.Asset(\"other.png\");", "SpriteAsset marker = Sprite.Asset(\"other.png\");")]
    [InlineData("u8 x = 1; ref u8 a = ref x; u8 a = 2;", "u8 a = 2;")]
    [InlineData("u8 x = 1; u8 a = 1; ref u8 a = ref x;", "ref u8 a = ref x;")]
    [InlineData("u8 counter = 1; ref u8 c = ref counter; u8 counter = 7; c = 5;", "u8 counter = 7;")]
    [InlineData("i16 x = 1; { i16 x = x + 1; i16 x = 2; }", "i16 x = 2;")]
    [InlineData("i16 x = 1; i16 x = x + 1;", "i16 x = x + 1;")]
    public void Rejects_a_name_its_scope_declares_twice(string body, string redeclaration)
    {
        var exception = DiagnosticAssert.ThrowsAt(() => Target.Compile($"void Main() {{ {body} while (true) {{ }} }}"), DiagnosticCodes.LocalAlreadyDeclared, redeclaration);
        Assert.Contains("give this declaration another name", exception.Message, StringComparison.Ordinal);
    }

    // A block's locals are dead once it ends, so Main may declare their names again after it, of the same type or
    // another, and each is a variable of its own (#3806): a class, a scalar, an array, a ref local and a loop's
    // variable, read from Main and from a later block, beside a later block that declares the name once more. The
    // names the compiler gives them meet none an author writes, such as a local spelled like a scope's prefix.
    [Fact]
    public void Main_declares_again_a_name_a_block_declared_before_it()
    {
        const string source = """
                              struct Game { u8 score; void Bump() { score += 1; } }

                              void Main() {
                                  u8 seen = 0;
                                  {
                                      Game g;
                                      g.Bump();
                                      u8 v = 3;
                                      u8 a[2] = [1, 2];
                                      ref u8 r = ref seen;
                                      r += g.score + v + a[1];
                                  }
                                  for (u8 i in 0..2) { seen += 10; }
                                  u8 __retrosharp_main_g = 30;
                                  Game g;
                                  g.Bump();
                                  g.Bump();
                                  i16 v = -40;
                                  u8 a[3];
                                  u8 i = 7;
                                  u8 r = 5;
                                  { seen += g.score; }
                                  { u8 v = 100; seen += v; }
                                  seen += a[2] + i + r + __retrosharp_main_g;
                                  if (v == -40) { seen += 1; }
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        Target.RunToDone(source).AssertValues("seen=171");
    }

    // A program the language rules out fails its build with the language's message, the same on every target.
    [Theory]
    [MemberData(nameof(LanguageRuleViolations))]
    public void Rejects_a_program_the_language_rules_out(string body, string expectedMessage, string code)
    {
        var source = LanguageRuleViolationSource(body);
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), code);
        Assert.Equal(expectedMessage, exception.Message);
    }

    private static string LanguageRuleViolationSource(string body)
    {
        return $$"""
                       struct Vec2 {
                           u8 x;
                           u8 y;
                       }

                       struct Segment {
                           Vec2 from;
                           u8 width;
                       }

                       struct Strip {
                           u8 cells[2];
                           u8 count;
                       }

                       struct Cell {
                           u8 z;
                       }

                       union Slot(Vec2, Cell);

                       struct Holder {
                           Slot slot;
                           u8 n;
                       }

                       interface IValue { }

                       struct Hero : IValue {
                           u8 hp;
                       }

                       struct Box<T> where T : IValue {
                           T field;
                           u8 k;
                       }

                       void Bounce() { Main(); }

                       void Main() {
                           {{body}}
                       }
                       """;
    }

    [Fact]
    public void An_uncalled_function_does_not_need_storage_for_its_struct_array()
    {
        const string source = """
            struct S { u8 vals[2]; }
            void Ignore() { S a[2]; }
            void Main() { while (true) { } }
            """;

        Assert.NotEmpty(Target.Compile(source));
    }

    public static TheoryData<string, string> RejectedElements => new()
    {
        {
            """
            struct Shot { u8 age; u8 trail[3]; }
            void Main() { Shot shots[2]; shots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "trail"
        },
        {
            """
            struct Motion { i16 x; u8 trail[2]; }
            struct Shot { u8 age; Motion motion; }
            struct Pool { Shot slots[2]; }
            void Main() { Pool pool; pool.slots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "trail"
        },
        {
            """
            struct A { u8 a; }
            struct B { i16 b; }
            union Mode(A, B);
            struct Inner { Mode mode; u8 count; }
            struct Shot { u8 age; Inner inner; }
            void Main() { Shot shots[2]; shots[1].age = 2; u8 done = 1; while (true) { } }
            """,
            "inner"
        },
        { LanguageRuleViolationSource("Strip strips[100];"), "cells" },
    };

    [Theory]
    [MemberData(nameof(RejectedElements))]
    public void An_element_layout_that_cannot_be_flattened_is_refused_at_its_field(string source, string field)
    {
        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source), "RS1152", field);
        Assert.Contains($"'{field}'", error.Message);
        Assert.Contains("separate", error.Message);
    }

    public static TheoryData<string, string, string> LanguageRuleViolations => new()
    {
        { "Vec2 p = { x: 1, x: 2 };", "Struct initializer for 'p' in function 'Main' supplies field 'x' more than once; give each field one value.", DiagnosticCodes.InvalidStructInitializer },
        { "Vec2 p = { x: 1, z: 2 };", "Struct initializer for 'p' in function 'Main' has no field named 'z'; the initializer can set 'x' and 'y'.", DiagnosticCodes.InvalidStructInitializer },
        { "Vec2 p; Segment s = { from: p };", "Struct initializer for 's' in function 'Main' gives the aggregate field 'from' a whole value, which an initializer cannot set yet; assign its fields after the declaration.", DiagnosticCodes.InvalidStructInitializer },
        { "Segment s = { width: 1, z: 2 };", "Struct initializer for 's' in function 'Main' has no field named 'z'; the initializer can set 'width', and 'from' is assigned after the declaration.", DiagnosticCodes.InvalidStructInitializer },
        { "Holder h = { n: 1, q: 2 };", "Struct initializer for 'h' in function 'Main' has no field named 'q'; the initializer can set 'slot' and 'n'.", DiagnosticCodes.InvalidStructInitializer },
        { "Box<Hero> b = { q: 2 };", "Struct initializer for 'b' in function 'Main' has no field named 'q'; the initializer can set 'k', and 'field' is assigned after the declaration.", DiagnosticCodes.InvalidStructInitializer },
        { "Strip s = { cells: 1 };", "Struct initializer for 's' in function 'Main' sets the array field 'cells', which an initializer cannot set; assign its elements after the declaration.", DiagnosticCodes.InvalidStructInitializer },
        { "Vec2 p; Vec2 ps[1] = [p];", "Element 0 of the struct array 'ps' must be a struct initializer; write 'Vec2 { ... }'.", DiagnosticCodes.InvalidLocalInitializer },
        { "Vec2 ps[2] = [{ x: 1, x: 2 }];", "Element 0 of the initializer for struct array 'ps' in function 'Main' supplies field 'x' more than once; give each field one value.", DiagnosticCodes.InvalidStructInitializer },
        { "u8 values[2] = [1, 2, 3];", "Array initializer for 'values' in function 'Main' has 3 element(s), but the array length is 2; remove elements or lengthen the array.", DiagnosticCodes.ArrayInitializerTooLong },
        { "Vec2 ps[130];", "Struct array 'ps' in function 'Main' takes 260 bytes, but an element of an array of structs is reached through a one-byte offset, so the array holds at most 255 bytes; shorten it or split it into smaller arrays.", DiagnosticCodes.StructArrayTooLarge },
        { "break;", "'break' in function 'Main' is not inside a loop; 'break' leaves the innermost while, do or for loop, so move it into one, or use 'return' to leave the function.", DiagnosticCodes.JumpOutsideLoop },
        { "continue;", "'continue' in function 'Main' is not inside a loop; 'continue' starts the next pass of the innermost while, do or for loop, so move it into one, or use 'return' to leave the function.", DiagnosticCodes.JumpOutsideLoop },
        { "Bounce();", "Function 'Bounce' calls itself through 'Main'; a function keeps its locals and parameters in fixed storage, which a call that has not returned would lose, so write the repetition as a loop.", DiagnosticCodes.RecursiveFunction },
    };

    // A default value runs where a call leaves its argument out, so a cycle through one is recursion of the function
    // that runs again, and a default that needs itself never finishes; a cycle that no call leaving the argument out
    // takes is no recursion. Main comes first, so the check meets the cycle at the default and still names the function.
    [Theory]
    [InlineData("inline u8 B(u8 x = C()) => x; inline u8 C() => B();", "Function 'C' calls itself through the default value of 'x' of 'B'; a function keeps its locals and parameters in fixed storage, which a call that has not returned would lose, so write the repetition as a loop.")]
    [InlineData("inline u8 B(u8 x = B()) => x;", "The default value of 'x' of 'B' needs itself; a default value is evaluated where a call leaves its argument out, so pass the argument in the call that leaves it out.")]
    public void Rejects_a_cycle_through_a_default_value(string helpers, string expectedMessage)
    {
        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile($"void Main() {{ u8 v = B(); }}\n{helpers}"), DiagnosticCodes.RecursiveFunction);
        Assert.Equal(expectedMessage, exception.Message);
    }

    // A default value a call leaves out compiles to what the call that writes it after its other arguments compiles
    // to (#3199): read in place on the right of &&, stored once, or run for its effects alone, whether its value is
    // computed by statements or not.
    [Theory]
    [InlineData("if (x == 0 && Odd()) { Tally.x = 3; }", "if (x == 0 && Odd(Pad())) { Tally.x = 3; }")]
    [InlineData("Twice();", "Twice(Count());")]
    [InlineData("Show(4);", "Show(4, Count());")]
    [InlineData("Tally.x = Pair();", "Tally.x = Pair(Pad());")]
    [InlineData("Glance();", "Glance(Pad());")]
    [InlineData("Tally.x = Ahead(b: 1);", "Tally.x = Ahead(b: 1, a: Pad());")]
    public void Compiles_an_omitted_default_as_the_argument_written_in_its_place(string omitted, string written)
    {
        const string declarations = """
                                    [intrinsic("pad_read")]
                                    extern u8 Pad();
                                    static class Tally { static u8 x; static u8 hits; }
                                    u8 Count() { Tally.hits = Tally.hits + 1; return Tally.hits; }
                                    bool Odd(u8 n = Pad()) => (n & 1) == 1;
                                    void Twice(u8 n = Count()) { Tally.x = Tally.x + n; Tally.x = Tally.x + n; }
                                    void Show(u8 frames, u8 effect = Count()) { Tally.x = frames; }
                                    u8 Pair(u8 n = Pad()) => n * 16 + n;
                                    void Glance(u8 n = Pad()) { Tally.x = 1; }
                                    u8 Ahead(u8 a = Pad(), u8 b = 0) => a * 16 + a + b;
                                    """;
        string Program(string statement) => $"{declarations}\nvoid Main() {{ u8 x = Tally.x; {statement} while (true) {{ }} }}";

        Assert.Equal(Target.Compile(Program(written)), Target.Compile(Program(omitted)));
    }

    [Fact]
    public void Compiles_a_cycle_through_a_default_value_that_every_call_in_it_passes()
    {
        Assert.NotEmpty(Target.Compile("inline u8 B(u8 x = C()) => x; inline u8 C() => B(1);\nvoid Main() { u8 v = B(); }"));
    }

    [Fact]
    public void Word_compound_assignments_compute_both_bytes()
    {
        // Regression for the fall-through bug: adding/subtracting an i8 operand to a 16-bit local
        // must sign-extend the operand without clobbering the carry between the low and high byte
        // arithmetic. Covers a positive addend with no low-byte overflow (a += da), a positive
        // addend that overflows the low byte (b += db), a negative addend (c += dc), and a
        // subtraction that borrows into the high byte (e -= de). The bitwise forms combine both
        // bytes, with a constant or a word variable, as their written-out `w = w op x` does.
        const string source = """
                              void Main() {
                                  Video.Init();
                                  i16 a = 10;   i8 da = 5;    a += da;
                                  i16 b = 200;  i8 db = 100;  b += db;
                                  i16 c = 300;  i8 dc = -50;  c += dc;
                                  i16 e = 40;   i8 de = 100;  e -= de;
                                  u16 f = 0x1234; f &= 0x0FF0;
                                  u16 g = 0x1200; u16 mask = 0x0F0F; g ^= mask;
                                  u16 k = 0x00F0; k |= 0x1200;
                                  u8 done = 1;
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        Target.RunToDone(source).AssertValues("a=15 b=300 c=250 e=-60 f=560 g=7439 k=4848");
    }

    [Fact]
    public void Selects_the_matching_target_intrinsic_variant_for_a_portable_helper()
    {
        const string sdkSource = """
                                 void Main() {
                                     Video.WaitVBlank();
                                 }
                                 """;

        const string source = """
                              [target("gb")]
                              [intrinsic("vblank_wait")]
                              extern void target_vblank_wait();

                              [target("nes")]
                              [intrinsic("vblank_wait")]
                              extern void target_vblank_wait();

                              [target("sms")]
                              [intrinsic("vblank_wait")]
                              extern void target_vblank_wait();

                              inline void vblank_wait() {
                                  target_vblank_wait();
                              }

                              void Main() {
                                  vblank_wait();
                              }
                              """;

        Assert.Equal(Target.Compile(sdkSource), Target.Compile(source));
    }

    [Fact]
    public void Unknown_intrinsic_reports_the_target_catalog_error()
    {
        var source = $$"""
                       [target("{{Target.Id}}")]
                       [intrinsic("read_magic")]
                       extern void {{Target.Id}}_read_magic();

                       void Main() {
                           {{Target.Id}}_read_magic();
                       }
                       """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal($"Target '{Target.Id}' does not support intrinsic 'read_magic' on extern function '{Target.Id}_read_magic'.", exception.Message);
    }

    [Fact]
    public void A_struct_passed_to_an_extern_whose_intrinsic_takes_a_number_is_a_diagnostic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              struct Head { u8 mark; u8 sum; }

                              [intrinsic("vblank_scroll_set")]
                              extern void probe_scroll(Head state);

                              void Main()
                              {
                                  Video.Init();
                                  Head head;
                                  probe_scroll(head);
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var exception = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.ExternIntrinsicDeclaration, source, "Head state");

        Assert.Equal(
            "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Head', but intrinsic 'vblank_scroll_set' takes a number there.",
            exception.Message);
    }

    [Theory]
    [InlineData(
        "struct Ship { u8 x; u8 y; }",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll(Ship state, u8 row);",
        "Ship ship; probe_scroll(ship, 0);",
        "Ship state",
        "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Ship', but intrinsic 'vblank_scroll_set' takes a number there.")]
    [InlineData(
        "struct A { u8 x; }\nstruct B { u8 y; }\nunion Choice(A, B);",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll(Choice state, u8 row);",
        "Choice choice; probe_scroll(choice, 0);",
        "Choice state",
        "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Choice', but intrinsic 'vblank_scroll_set' takes a number there.")]
    [InlineData(
        "struct Head { u8 mark; u8 sum; }\nstruct Box<T> { T value; }",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll(Box<Head> state, u8 row);",
        "Box<Head> box; probe_scroll(box, 0);",
        "Box<Head> state",
        "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Box<Head>', but intrinsic 'vblank_scroll_set' takes a number there.")]
    [InlineData(
        "struct Head { u8 mark; u8 sum; }",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll<T>(T state, u8 row);",
        "Head head; probe_scroll(head, 0);",
        "T state",
        "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Head', but intrinsic 'vblank_scroll_set' takes a number there.")]
    [InlineData(
        "struct Head { u8 mark; u8 sum; }",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll(Head state, u8 row);",
        "",
        "Head state",
        "Extern intrinsic 'probe_scroll' declares parameter 'state' of type 'Head', but intrinsic 'vblank_scroll_set' takes a number there.")]
    [InlineData(
        "",
        "[intrinsic(\"vblank_scroll_set\")]\nextern void probe_scroll(u8 cols[4], u8 row);",
        "u8 cols[4] = [1, 2, 3, 4]; probe_scroll(cols, 0);",
        "u8 cols[4]",
        "Extern intrinsic 'probe_scroll' declares array parameter 'cols'; extern intrinsics do not take array parameters.")]
    [InlineData(
        "",
        "[intrinsic(\"battery_ram_out\")]\nextern void save_out(u8 at, u8 cols[4]);",
        "u8 cols[4] = [1, 2, 3, 4]; save_out(0, cols);",
        "u8 cols[4]",
        "Extern intrinsic 'save_out' declares array parameter 'cols'; extern intrinsics do not take array parameters.")]
    public void An_extern_aggregate_parameter_for_an_intrinsic_without_a_storage_operand_is_a_diagnostic(
        string types,
        string declaration,
        string call,
        string located,
        string expected)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;

                       {{types}}

                       {{declaration}}

                       void Main()
                       {
                           Video.Init();
                           {{call}}
                           while (true) { Video.WaitVBlank(); }
                       }
                       """;

        var exception = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.ExternIntrinsicDeclaration, source, located);

        Assert.Equal(expected, exception.Message);
    }

    [Fact]
    public void An_extern_compiles_for_an_enum_parameter_an_uncalled_generic_template_and_an_uncalled_unknown_intrinsic()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              enum PageFlag { Off = 0, On = 1 }

                              [intrinsic("vblank_scroll_set")]
                              extern void probe_enum(PageFlag state, u8 row);

                              [intrinsic("vblank_scroll_set")]
                              extern void probe_unused<T>(T state, u8 row);

                              [intrinsic("no_such_work")]
                              extern void probe_other_target(u8 x);

                              void Main()
                              {
                                  Video.Init();
                                  probe_enum(PageFlag.Off, 0);
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        Assert.NotEmpty(Target.Compile(source));
    }

    [Fact]
    public void An_extra_aggregate_parameter_past_an_intrinsics_arity_reports_arity_mismatch()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              struct Head { u8 mark; u8 sum; }

                              [intrinsic("vblank_wait")]
                              extern void extra_wait(Head state);

                              void Main()
                              {
                                  Video.Init();
                                  Head head;
                                  extra_wait(head);
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), DiagnosticCodes.ExternIntrinsicCall);

        Assert.Equal("extra_wait expects 0 arguments, got 1.", exception.Message);
    }


    // The two programs build the same ROM: what the first names costs nothing over the literals
    // the second spells out.
    private void AssertBuildsLike(byte[] rom, string source, params (string Named, string Literal)[] replacements)
    {
        var literal = source.ReplaceLineEndings("\n");
        foreach (var (named, value) in replacements)
        {
            Assert.True(literal.Contains(named, StringComparison.Ordinal), $"The program no longer contains '{named}': the test no longer compares it with its literal.");
            literal = literal.Replace(named, value, StringComparison.Ordinal);
        }

        Assert.Equal(Target.Compile(literal), rom);
    }
}
