namespace RetroSharp.Language.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>
/// An <c>[opaque]</c> enum is a type whose values are no numbers (#429): a number or a value of another enum converts to
/// it with no cast, and a value of it is stored, passed, chosen, compared for equality, switched on and cast; any other
/// use is one error at the value, which says what to write to use its number.
/// </summary>
public sealed class OpaqueEnumTests
{
    private const string Prelude = """
        [opaque] enum Frame { }
        [opaque] enum Pose { Stand, Sit }
        [opaque] enum Far { Near, Last = 600 }
        enum Dir { Left, Right }
        struct Box<T> { T held; }
        struct Walker { u8 hp; Frame frame; }
        type Shown = Frame;
        const Frame Hurt = 2;
        Frame Next(u8 tick) => tick;
        void Draw(Frame frame) { }
        void Take(u8 n) { }
        void TakeWord(u16 n) { }
        static class Rules { const Frame Rest = 4; }

        """;

    private const string NoNumber = "an opaque enum is no number or bool. Compare it with == or !=, or cast it, as in (u8)value, to use its number.";

    [Theory]
    [InlineData("Frame f = 2; f = Dir.Right; f = Next(1); f = Hurt; Shown s = f; f = s;")]
    [InlineData("u8 n = 3; Frame f = n; Walker w; w.frame = n; w.frame = f; Walker built = Walker { hp: 1, frame: 2 }; f = built.frame;")]
    [InlineData("u8 n = 3; Draw(2); Draw(n); Draw(n + 1); Draw(Next(n)); i16 far = 9; if (far >= 0 && far < 200) { Draw(far); }")]
    [InlineData("Frame kept[2]; kept[0] = 2; kept[1] = kept[0]; Draw(kept[1]); const Frame Steps[] = [0, 1, 2]; Draw(Steps[1]);")]
    [InlineData("Box<Walker> box; box.held.frame = Next(1); Draw(box.held.frame); ref Frame f = ref box.held.frame; f = 3;")]
    [InlineData("Far far = 500; far = Far.Last; far = 3; u16 n = (u16)far; Pose p = Pose.Sit; p = 1;")]
    [InlineData("bool hurt = true; Frame f = hurt ? 2 : Next(1); f = hurt ? Next(1) : 2; Draw(hurt ? 2 : f); let g = hurt ? 2 : f; Draw(g); bool same = g == f; let h = hurt ? Dir.Left : f; Draw(h);")]
    [InlineData("u8 n = 1; Frame f = n switch { 0 => 4, 1 => Dir.Left, _ => Next(n) }; let g = n switch { 0 => 4, _ => f }; Draw(g);")]
    [InlineData("Frame f = 2; bool same = f == Hurt; same = f != 3; switch (f) { case 3 { } case Hurt { } default { } } u8 n = f switch { 1 => 2, _ => 3 }; Pose p = 1; switch (p) { case Pose.Sit { } default { } }")]
    [InlineData("Frame f = 2; u8 n = (u8)f + 1; i16 w = (i16)f; f = (Frame)(n + 1); n = (u8)Hurt + 1; f = Rules.Rest; let kept = Hurt; f = kept; Pose p = (Pose)f; Dir d = (Dir)p; bool b = (u8)f > 1;")]
    public void Its_values_are_stored_passed_chosen_compared_switched_on_and_cast(string statement)
    {
        var prepare = () => Prepare(Source(statement));

        prepare.Should().NotThrow();
    }

    [Theory]

    // Used as a number.
    [InlineData("Frame f = 1; f = f + 1;", "f", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'f', a value of type 'Frame': {NoNumber}")]
    [InlineData("Frame f = 1; f++;", "f", DiagnosticCodes.AggregateOperand, $"Cannot apply '++' to 'f', a value of type 'Frame': {NoNumber}")]
    [InlineData("Frame f = 1; f += 1;", "f", DiagnosticCodes.AggregateOperand, $"Cannot apply '+=' to 'f', a value of type 'Frame': {NoNumber}")]
    [InlineData("u8 n = 1; n += Next(1);", "Next(1)", DiagnosticCodes.AggregateOperand, $"Cannot apply '+=' to 'Next(1)', a value of type 'Frame': {NoNumber}")]
    [InlineData("Walker w; bool b = w.frame < 3;", "w.frame", DiagnosticCodes.AggregateOperand, $"Cannot apply '<' to 'w.frame', a value of type 'Frame': {NoNumber}")]
    [InlineData("u8 n = Pose.Sit | 1;", "Pose.Sit", DiagnosticCodes.AggregateOperand, $"Cannot apply '|' to 'Pose.Sit', a value of type 'Pose': {NoNumber}")]
    [InlineData("Shown f = 1; u8 n = -f;", "f", DiagnosticCodes.AggregateOperand, $"Cannot apply '-' to 'f', a value of type 'Shown': {NoNumber}")]
    [InlineData("u8 cells[4]; Frame f = 1; u8 n = cells[f];", "f", DiagnosticCodes.AggregateOperand, $"Cannot use 'f', a value of type 'Frame', as an index: {NoNumber}")]
    [InlineData("Frame f = 1; if (f) { }", "f", DiagnosticCodes.AggregateOperand, $"Cannot use 'f', a value of type 'Frame', as a condition: {NoNumber}")]
    [InlineData("Frame f = 1; for (u8 i in 0..f) { }", "f", DiagnosticCodes.AggregateOperand, $"Cannot use 'f', a value of type 'Frame', as a range bound: {NoNumber}")]
    [InlineData("bool b = true; Frame f = 1; u8 n = (b ? 2 : f) + 1;", "b ? 2 : f", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'b ? 2 : f', a value of type 'Frame': {NoNumber}")]
    [InlineData("for (Frame i in 0..3) { }", "for (Frame i in 0..3) { }", DiagnosticCodes.EnumConversion, "Cannot count with 'i' in a range for: its type 'Frame' is an opaque enum, which is no number. Count with an integer such as a u8 and store it in a 'Frame'.")]

    [InlineData("u8 n = Hurt + 1;", "Hurt", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'Hurt', a value of type 'Frame': {NoNumber}")]
    [InlineData("bool b = Rules.Rest < 4;", "Rules.Rest", DiagnosticCodes.AggregateOperand, $"Cannot apply '<' to 'Rules.Rest', a value of type 'Frame': {NoNumber}")]
    [InlineData("const Frame Here = 3; u8 n = Here + 1;", "Here", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'Here', a value of type 'Frame': {NoNumber}")]
    [InlineData("const Frame Steps[] = [0, 1]; u8 n = Steps[1] + 1;", "Steps[1]", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'Steps[1]', a value of type 'Frame': {NoNumber}")]
    [InlineData("let kept = Hurt; u8 n = kept + 1;", "kept", DiagnosticCodes.AggregateOperand, $"Cannot apply '+' to 'kept', a value of type 'Frame': {NoNumber}")]
    [InlineData("Frame f = 1; switch (f) { case 1..3 { } }", "f", DiagnosticCodes.AggregateOperand, "Cannot switch on 'f', a value of type 'Frame', by a range of values: an opaque enum has no order. Write each value as a case, or switch on its number with a cast, as in (u8)f.")]
    [InlineData("Frame f = 1; u8 n = f switch { 1..3 => 2, _ => 4 };", "f", DiagnosticCodes.AggregateOperand, "Cannot switch on 'f', a value of type 'Frame', by a range of values: an opaque enum has no order. Write each value as a case, or switch on its number with a cast, as in (u8)f.")]
    [InlineData("u8 n = 1; switch (n) { case 0..Pose.Sit { } }", "Pose.Sit", DiagnosticCodes.AggregateOperand, $"Cannot use 'Pose.Sit', a value of type 'Pose', as a case value: {NoNumber}")]

    // Stored in another type, or named by a ref local of one.
    [InlineData("u8 n = Hurt;", "Hurt", DiagnosticCodes.StructCopyMismatch, "Cannot store 'Hurt', a value of type 'Frame', in u8 'n': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (u8)Hurt, to use its number.")]
    [InlineData("const Frame Steps[] = [0, 1]; u8 n = Steps[1];", "Steps[1]", DiagnosticCodes.StructCopyMismatch, "Cannot store 'Steps[1]', a value of type 'Frame', in u8 'n': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (u8)Steps[1], to use its number.")]
    [InlineData("Take(Hurt);", "Hurt", DiagnosticCodes.CallArgumentMismatch, null)]
    [InlineData("Far far = 500; TakeWord(far);", "far", DiagnosticCodes.CallArgumentMismatch, null)]
    [InlineData("Frame f = 1; ref u8 r = ref f;", "f", DiagnosticCodes.FixedAggregateRefViolation, "The ref local 'r' aliases 'f', which has type 'Frame', not 'u8'; declare it as 'ref Frame r = ref f;'.")]
    [InlineData("Far far = 500; ref u16 r = ref far;", "far", DiagnosticCodes.FixedAggregateRefViolation, "The ref local 'r' aliases 'far', which has type 'Far', not 'u16'; declare it as 'ref Far r = ref far;'.")]
    [InlineData("Frame f = 1; u8 n = f;", "f", DiagnosticCodes.StructCopyMismatch, "Cannot store 'f', a value of type 'Frame', in u8 'n': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (u8)f, to use its number.")]
    [InlineData("i16 n = 0; n = Next(1);", "Next(1)", DiagnosticCodes.StructCopyMismatch, "Cannot store 'Next(1)', a value of type 'Frame', in i16 'n': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (i16)Next(1), to use its number.")]
    [InlineData("bool b = true; Frame f = 1; u8 n = b ? 2 : f;", "b ? 2 : f", DiagnosticCodes.StructCopyMismatch, "Cannot store 'b ? 2 : f', a value of type 'Frame', in u8 'n': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (u8)(b ? 2 : f), to use its number.")]
    [InlineData("Far far = 500; u16 n = far;", "far", DiagnosticCodes.StructCopyMismatch, "Cannot store 'far', a value of type 'Far', in u16 'n': an opaque enum converts to no other type. Store it in a 'Far', or cast it, as in (u16)far, to use its number.")]
    [InlineData("Frame f = 1; bool b = f;", "f", DiagnosticCodes.StructCopyMismatch, "Cannot store 'f', a value of type 'Frame', in bool 'b': an opaque enum converts to no other type. Store it in a 'Frame'.")]
    [InlineData("Frame f = 1; Dir d = f;", "f", DiagnosticCodes.StructCopyMismatch, "Cannot store 'f', a value of type 'Frame', in enum Dir 'd': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (Dir)f, to use its number.")]
    [InlineData("Frame f = 1; Pose p = f;", "f", DiagnosticCodes.StructCopyMismatch, "Cannot store 'f', a value of type 'Frame', in Pose 'p': an opaque enum converts to no other type. Store it in a 'Frame', or cast it, as in (Pose)f, to use its number.")]

    // A number that does not fit the byte, or no number at all.
    [InlineData("bool b = true; Frame f = 1; let g = b ? 300 : f;", "300", DiagnosticCodes.ConstantOutOfRange, "Constant 300 does not fit Frame 'g' (allowed 0..255). Use a value in that range.")]
    [InlineData("u8 n = 1; Frame f = 1; let g = n switch { 0 => 300, _ => f };", "300", DiagnosticCodes.ConstantOutOfRange, "Constant 300 does not fit Frame 'g' (allowed 0..255). Use a value in that range.")]
    [InlineData("bool b = true; Frame f = 1; i16 n = 9; n += 300; let g = b ? n : f;", "n", DiagnosticCodes.ValueMayNotFit, "Cannot store 'n', a value of type i16 (-32768..32767), in Frame 'g' (0..255): nothing in function 'Main' proves it fits. Write (u8)n to keep the bits u8 holds, or check its range in an enclosing if.")]
    [InlineData("Frame f = 300;", "300", DiagnosticCodes.ConstantOutOfRange, "Constant 300 does not fit Frame 'f' (allowed 0..255). Use a value in that range.")]
    [InlineData("i16 n = 9; n += 300; Frame f = n;", "n", DiagnosticCodes.ValueMayNotFit, "Cannot store 'n', a value of type i16 (-32768..32767), in Frame 'f' (0..255): nothing in function 'Main' proves it fits. Write (u8)n to keep the bits u8 holds, or check its range in an enclosing if.")]
    [InlineData("Walker w; Frame f = w;", "w", DiagnosticCodes.StructCopyMismatch, "Cannot store 'w', a value of type 'Walker', in Frame 'f': it converts to no number or enum. Store one of its fields instead.")]
    [InlineData("bool b = true; Frame f = 1; Pose p = 1; let c = b ? f : p;", "b ? f : p", DiagnosticCodes.AggregateOperand, "Cannot select 'f', a value of type 'Frame', alongside a value of type 'Pose' with '?:': every value of a selection of 'Frame' must have type 'Frame'. Use values of one type, or assign each value in an 'if'/'else' instead.")]
    [InlineData("Draw(-1);", "-1", DiagnosticCodes.ConstantOutOfRange, "Constant -1 does not fit Frame parameter 'frame' of 'Draw' (allowed 0..255). Write (u8)-1 to store its bit pattern.")]
    public void Any_other_use_is_one_error_at_the_value(string statement, string located, string code, string? message)
    {
        var source = Source(statement);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        var diagnostic = error.Diagnostics.Single();
        (diagnostic.Code, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length), diagnostic.Message).Should().Be((code, located, message ?? diagnostic.Message));
    }

    private static string Source(string statement) => $"{Prelude}void Main() {{ {statement} }}";

    private static ProgramSyntax Prepare(string source)
    {
        var file = new SourceFile("game.rs", source);
        var parsed = new RetroSharpParser().Parse(file);
        parsed.Should().Succeed();
        return Prepared.Of(parsed.Value, whole: new WholeProgram([]) { Documents = [file], Target = "gb" }).Program;
    }
}
