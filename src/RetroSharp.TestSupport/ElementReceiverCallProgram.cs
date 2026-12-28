namespace RetroSharp.TestSupport;

using Xunit;

// Games that call methods on elements of array fields whose names the class holding the arrays
// also declares: each call must run the element type's method on that element.
internal static class ElementReceiverCallProgram
{
    internal const int Position = 300;

    internal const int HeroValue = 42;

    // Each case gives the source and the prefix of the fields that observe the calls.
    internal static TheoryData<string, string> Cases => new()
    {
        { Game, "game." },
        { GenericSquad, "squad." },
    };

    private const string Elements = """
                                      interface IValue { pure u8 Value(); }
                                      struct Hero : IValue { u8 v; pure u8 Value() => v; }
                                      struct Walker
                                      {
                                          i16 x;
                                          u8 steps;
                                          void Update(i16 position) { x = position; steps += 1; }
                                      }
                                      """;

    private const string Observations = """
                                        u8 ticks;
                                        i16 firstX;
                                        i16 lastX;
                                        u8 firstSteps;
                                        u8 middleSteps;
                                        u8 lastSteps;
                                        u8 seen;
                                        pure u8 Value() => ticks;
                                        """;

    private static readonly string Steps = $$"""
                                   for (u8 i in 0..countof(walkers)) { walkers[i].Update({{Position}}); }
                                   ticks += 1;
                                   firstX = walkers[0].x;
                                   lastX = walkers[2].x;
                                   firstSteps = walkers[0].steps;
                                   middleSteps = walkers[1].steps;
                                   lastSteps = walkers[2].steps;
                                   seen = heroes[1].Value();
                                   """;

    private static readonly string Game = $$"""
                                  import RetroSharp.Portable2D;
                                  {{Elements}}
                                  struct G : IGame
                                  {
                                      Walker walkers[3];
                                      Hero heroes[2];
                                      {{Observations}}
                                      void Start() { heroes[1].v = {{HeroValue}}; }
                                      void Update() { {{Steps}} }
                                      void Draw() { }
                                  }
                                  void Main() { G game; Game.Run(ref game); }
                                  """;

    // The same calls in a generic struct, where the second array holds the type parameter. The
    // struct is a local of Main: a generic struct cannot yet be a field of an IGame struct.
    private static readonly string GenericSquad = $$"""
                                                   {{Elements}}
                                                   struct Squad<T> where T : IValue
                                                   {
                                                       Walker walkers[3];
                                                       T heroes[2];
                                                       {{Observations}}
                                                       void Update() { {{Steps}} }
                                                   }
                                                   void Main()
                                                   {
                                                       Squad<Hero> squad;
                                                       squad.heroes[1].v = {{HeroValue}};
                                                       for (u8 tick in 0..3) { squad.Update(); }
                                                       while (true) { }
                                                   }
                                                   """;
}
