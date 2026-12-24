namespace RetroSharp.TestSupport;

using Xunit;

// Expressions and their handwritten locals should deliver the same coordinates
// and collision results. The optimizer can remove a private capture or put it in a register.
public abstract class InPlaceOperandTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData(
        "Camera.SetPosition(px + py, 0);",
        "i16 x = px + py; Camera.SetPosition(x, 0);")]
    [InlineData(
        "Camera.SetPosition((u8)(px + py), py * 2);",
        "i16 x = px + py; i16 y = py * 2; Camera.SetPosition((u8)x, y);", 14)]
    [InlineData(
        "if (Scene.AabbTiles(px * 2, py - 1, 8, 8, 1)) { hits = hits + 1; }",
        "i16 x = px * 2; if (Scene.AabbTiles(x, py - 1, 8, 8, 1)) { hits = hits + 1; }")]
    [InlineData(
        "hits = Scene.AabbHitTop(px + 1, py * 2, 8, 8, 1);",
        "i16 y = py * 2; hits = Scene.AabbHitTop(px + 1, y, 8, 8, 1);", 3)]
    [InlineData(
        "if (Camera.AabbOverlaps(px + py, py + 8, 8, 8, 1)) { hits = hits + 1; }",
        "i16 x = px + py; if (Camera.AabbOverlaps(x, py + 8, 8, 8, 1)) { hits = hits + 1; }")]
    [InlineData(
        "hits = Camera.AabbHitTop(px - py, py * 2, 8, 8, 1);",
        "i16 x = px - py; i16 y = py * 2; hits = Camera.AabbHitTop(x, y, 8, 8, 1);")]
    [InlineData(
        "if (Blocked(px + py, py + 2)) { hits = hits + 1; }",
        "i16 x = px + py; i16 y = py + 2; if (Blocked(x, y)) { hits = hits + 1; }")]
    public void An_expression_operand_matches_the_result_of_its_handwritten_local(string expression, string handwritten, int gameBoyExtraBytes = 0) =>
        CheckOperands(expression, handwritten, Target.Id == "gb" ? gameBoyExtraBytes : Target.Id == "nes" ? 27 : 0);

    protected void CheckOperands(string expression, string handwritten, int extraBytes = 0)
    {
        var manual = Target.Build(Program(handwritten));
        var direct = Target.Build(Program(expression));
        var expected = Target.Run(manual);
        var actual = Target.Run(direct);
        expected.RunUntil("frames", 8);
        actual.RunUntil("frames", 8);
        Assert.Equal(expected.Unsigned("hits"), actual.Unsigned("hits"));
        Assert.Equal(expected.Unsigned("cameraX"), actual.Unsigned("cameraX"));
        Assert.Equal(expected.Unsigned("cameraY"), actual.Unsigned("cameraY"));
        Assert.True(direct.CodeBytes <= manual.CodeBytes + extraBytes, $"{direct.CodeBytes} vs {manual.CodeBytes} bytes");
    }

    [Theory]
    [InlineData("if (Scene.AabbTiles(px, py - 1, 8, 8, 1)) { hits = hits + 1; }", "i16 y = py - 1; if (Scene.AabbTiles(px, y, 8, 8, 1)) { hits = hits + 1; }")]
    [InlineData("hits = Camera.AabbHitTop(px, py + 8, 8, 8, 1);", "i16 y = py + 8; hits = Camera.AabbHitTop(px, y, 8, 8, 1);")]
    [InlineData("if (Blocked(px, py)) { hits = hits + 1; }", "i16 y = py; if (Blocked(px, y)) { hits = hits + 1; }")]
    public void An_operand_read_in_place_is_not_stored_in_a_local(string inPlace, string handwritten)
    {
        Assert.NotEqual(Target.Compile(Program(handwritten)), Target.Compile(Program(inPlace)));
    }

    protected static string Program(string statement) => $$"""
                                                          inline bool Blocked(i16 x, i16 y) => Scene.AabbTiles(x, y - 1, 8, 8, 1);

                                                          void Main() {
                                                              Video.Init();
                                                              Scene.Column(0, 0, 4, 0);
                                                              Scene.Column(1, 3, 5, 0);
                                                              Scene.Column(2, 0, 0, 6);
                                                              Scene.Flags(0, 0, 1, 0);
                                                              Scene.Flags(1, 2, 1, 0);
                                                              Scene.Flags(2, 0, 0, 4);
                                                              Scene.Map(3, 11, 3);
                                                              Camera.Init(3, 11, 3);
                                                              i16 px = 3;
                                                              i16 py = 5;
                                                              u8 frames = 0;
                                                              i16 hits = 0;
                                                              i16 cameraX = 0;
                                                              i16 cameraY = 0;
                                                              while (true) {
                                                                  {{statement}}
                                                                  cameraX = Camera.X();
                                                                  cameraY = Camera.Y();
                                                                  frames = frames + 1;
                                                                  Video.WaitVBlank();
                                                                  Camera.Apply();
                                                              }
                                                          }
                                                          """;
}
