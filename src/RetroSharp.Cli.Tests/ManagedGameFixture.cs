namespace RetroSharp.TestFixtures;

internal static class ManagedGameFixture
{
    public const string InputSource = """
        import RetroSharp.Portable2D;
        struct MyGame : IGame
        {
            u8 ticks;
            u8 presses;
            u8 releases;
            bool down;
            bool pressed;
            bool repeatedPressed;
            bool released;
            bool repeatedReleased;
            i16 held;
            i16 repeatedHeld;
            void Start() { }
            void Draw() { }
            void Update()
            {
                down = Input.IsDown(Button.A);
                pressed = Input.WasPressed(Button.A);
                repeatedPressed = Input.WasPressed(Button.A);
                released = Input.WasReleased(Button.A);
                repeatedReleased = Input.WasReleased(Button.A);
                held = Input.HoldTicks(Button.A);
                repeatedHeld = Input.HoldTicks(Button.A);
                if (pressed) { presses += 1; }
                if (released) { releases += 1; }
                ticks += 1;
            }
        }
        void Main() { MyGame game; Game.Run(ref game); }
        """;

    public static string InstrumentedAudioSource() => File.ReadAllText(Path.Combine(DirectoryPath("audio"), "main.rcs"))
        .Replace("struct AudioGame : IGame\n{", "struct AudioGame : IGame\n{\n    i16 ticks; i16 plays; i16 repeated; i16 starts; i16 draws;", StringComparison.Ordinal)
        .Replace("void Start() {", "void Start() { starts += 1;", StringComparison.Ordinal)
        .Replace("if (Input.WasPressed(Button.A)) { Sfx.Play(Blip); }", "ticks += 1; if (Input.WasPressed(Button.A)) { plays += 1; Sfx.Play(Blip); } if (Input.WasPressed(Button.A)) { repeated += 1; }", StringComparison.Ordinal)
        .Replace("void Draw() {", "void Draw() { draws += 1;", StringComparison.Ordinal);

    public static string TransitionInputSource() => File.ReadAllText(Path.Combine(DirectoryPath("transitions"), "main.rcs"))
        .Replace("Player player;", "Player player; i16 updates; i16 draws; i16 pressesB; i16 pressesSelect; i16 pressesStart; i16 heldB; bool downB; bool activeA;", StringComparison.Ordinal)
        .Replace("if (Input.WasPressed(Button.A))", "updates += 1; downB = Input.IsDown(Button.B); heldB = Input.HoldTicks(Button.B); activeA = Scene.IsActive(RoomA); if (Input.WasPressed(Button.B)) { pressesB += 1; } if (Input.WasPressed(Button.Select)) { pressesSelect += 1; } if (Input.WasPressed(Button.Start)) { pressesStart += 1; } if (Input.WasPressed(Button.A))", StringComparison.Ordinal)
        .Replace("Sprite.DrawWorld(Hero", "draws += 1; Sprite.DrawWorld(Hero", StringComparison.Ordinal);

    public static string DirectoryPath(string scene) =>
        TestRepository.Directory($"validation/fixtures/portable2d-managed-game-v1/{scene}");
}
