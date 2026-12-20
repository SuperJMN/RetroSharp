namespace RetroSharp.TestSupport;

using Xunit;

// #1358: every 2D operation that reads an operand where it is stored, not only a sprite draw, takes an expression
// there: it is stored once, before its statement, in a local of the type let gives it, so the program is the one
// with that local written by hand. Operands an operation already reads in place, such as `py - 1` for a box's top,
// keep being read there: the handwritten twin passes them as they are, so capturing them would change the ROM. Each
// target project derives a sealed class that names its ITargetUnderTest.
public abstract class InPlaceOperandTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData(
        "Camera.SetPosition(px + py, 0);",
        "i16 x = px + py; Camera.SetPosition(x, 0);")]
    [InlineData(
        "Camera.SetPosition((u8)(px + py), py * 2);",
        "i16 x = px + py; i16 y = py * 2; Camera.SetPosition((u8)x, y);")]
    [InlineData(
        "if (Scene.AabbTiles(px * 2, py - 1, 8, 8, 1)) { hits = hits + 1; }",
        "i16 x = px * 2; if (Scene.AabbTiles(x, py - 1, 8, 8, 1)) { hits = hits + 1; }")]
    [InlineData(
        "hits = Scene.AabbHitTop(px + 1, py * 2, 8, 8, 1);",
        "i16 y = py * 2; hits = Scene.AabbHitTop(px + 1, y, 8, 8, 1);")]
    [InlineData(
        "if (Camera.AabbOverlaps(px + py, py + 8, 8, 8, 1)) { hits = hits + 1; }",
        "i16 x = px + py; if (Camera.AabbOverlaps(x, py + 8, 8, 8, 1)) { hits = hits + 1; }")]
    [InlineData(
        "hits = Camera.AabbHitTop(px - py, py * 2, 8, 8, 1);",
        "i16 x = px - py; i16 y = py * 2; hits = Camera.AabbHitTop(x, y, 8, 8, 1);")]
    [InlineData(
        "if (Blocked(px + py, py + 2)) { hits = hits + 1; }",
        "i16 x = px + py; i16 y = py + 2; if (Blocked(x, y)) { hits = hits + 1; }")]
    public void An_expression_operand_builds_the_program_of_its_handwritten_local(string expression, string handwritten)
    {
        Assert.Equal(Target.Compile(Program(handwritten)), Target.Compile(Program(expression)));
    }

    // The twins above match only because each stores the same locals: the handwritten program goes through the same
    // capture, so a capture of an operand the operation already reads in place would be stored in both. Here such an
    // operand is passed as it is and as a handwritten local, and the local, a store the operation does not need,
    // must change the program: the operand was not stored.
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
                                                              while (true) {
                                                                  {{statement}}
                                                                  frames = frames + 1;
                                                                  Video.WaitVBlank();
                                                                  Camera.Apply();
                                                              }
                                                          }
                                                          """;
}
