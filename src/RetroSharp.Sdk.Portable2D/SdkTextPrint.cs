namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>A part of a print (#3235): constant text, a number or an icon, its call, and its first cell, counted from the print's first.</summary>
public sealed record SdkTextPrintPart(string Kind, FunctionCall Call, int Offset);

/// <summary>
/// One Text.Print or Hud.Print (#3235), read from the call that passes its text (<see cref="TextSinkCallSyntax"/>, #3404):
/// its start (<see cref="Begin"/>, with the font, column and row), its <see cref="Parts"/>, each the next cells of the
/// print, and the print itself (<see cref="Print"/>), which gives its glyphs. Each
/// is the call of the print resource that the SDK's text sink (TextLine) makes in that child of the call, its helpers
/// expanded; a number's digits, which the sink writes at run time, stand in its part's block.
/// </summary>
public sealed record SdkTextPrint(
    FunctionCall Begin,
    IReadOnlyList<SdkTextPrintPart> Parts,
    FunctionCall Print)
{
    /// <summary>The font argument, a declared font's handle.</summary>
    internal ExpressionSyntax Font => Begin.Parameters.ElementAt(0);

    /// <summary>The column argument.</summary>
    internal ExpressionSyntax X => Begin.Parameters.ElementAt(1);

    /// <summary>The row argument.</summary>
    internal ExpressionSyntax Y => Begin.Parameters.ElementAt(2);

    /// <summary>Whether the print shows a number, whose digits are known only at run time.</summary>
    internal bool HasNumbers => Parts.Any(part => part.Kind == Portable2DIds.TextNumberResourceId);

    /// <summary>The cells the print writes: a character of its text each, each number's width and an icon's one.</summary>
    internal int Length => Parts.Sum(part => Cells(part.Kind, part.Call));

    /// <summary>
    /// The print <paramref name="print"/> makes of the text <paramref name="text"/> passes, the call it stands in: the start
    /// its start child writes and the parts of its text (<see cref="PartsOf"/>). A print stands only in such a call.
    /// </summary>
    internal static SdkTextPrint Read(
        TextSinkCallSyntax? text,
        FunctionCall print,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources)
    {
        if (text is null)
        {
            throw Diagnostics.Error(print.Span, DiagnosticCodes.TextSinkDeclaration,
                $"'{functions.Spell(print.Name)}' has no text to display. Declare a text sink parameter as Text.Print does, or call Text.Print directly.");
        }

        var begin = Calls([text.Begin], functions, resources).Where(item => item.Kind == Portable2DIds.TextBeginResourceId).Select(item => item.Call).FirstOrDefault()
            ?? throw new CompilerDiagnosticException(Diagnostics.At(
                text.Span,
                DiagnosticCodes.TextSinkDeclaration,
                "The Begin of the sink this text is passed to writes no start of it, which a print needs; start the text there, as HudLine's Begin calls TextLine's."));
        return new SdkTextPrint(begin, PartsOf(text, functions, resources), print);
    }

    /// <summary>
    /// The parts of the text <paramref name="text"/> passes, each with its first cell: every part call of the call, in
    /// order, from its start, its part children and the call's own child, where a function that takes the text may add
    /// to it, but those of the texts passed inside it. A sink's member may write more than one (a prefix in its start) or
    /// none; the run-time walk refuses a part that no print can show the same way (<see cref="SdkRuntimeTilemapSets"/>).
    /// </summary>
    internal static IReadOnlyList<SdkTextPrintPart> PartsOf(
        TextSinkCallSyntax text,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources)
    {
        var parts = new List<SdkTextPrintPart>();
        var offset = 0;
        foreach (var (part, kind) in Calls([text.Begin, .. text.Parts, text.Call], functions, resources).Where(item => item.Kind != Portable2DIds.TextBeginResourceId))
        {
            parts.Add(new SdkTextPrintPart(kind, part, offset));
            offset += Cells(kind, part);
        }

        return parts;
    }

    /// <summary>Whether <paramref name="call"/> is a Text.Print or a Hud.Print: a call of a print resource.</summary>
    internal static bool IsPrint(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        Portable2DResources.IdOf(call, functions, resources) is Portable2DIds.TextPrintResourceId or Portable2DIds.HudPrintResourceId;

    /// <summary>
    /// Whether the print the call <paramref name="text"/> passes its text to is a Hud.Print (#4281), which writes the HUD
    /// whatever covers it, rather than a Text.Print, which writes the screen: the call of its print resource, in the
    /// call's own child, is the HUD's.
    /// </summary>
    internal static bool WritesHud(
        TextSinkCallSyntax text,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        SdkDirectCallTraversal.Enumerate(text.Call, functions, resources, texts: false)
            .Any(item => Portable2DResources.Calls(item.Call, Portable2DIds.HudPrintResourceId, functions, resources));

    /// <summary>
    /// Whether <paramref name="call"/> is a call of a print's (#3235): the print itself, its start, a part or a digit,
    /// which stand in the call that passes its text and are read from there (<see cref="Read"/>).
    /// </summary>
    internal static bool IsPrintCall(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        IsPrint(call, functions, resources) || PartOf(call, functions, resources) is not null;

    /// <summary>The part of a print <paramref name="call"/> is; null for any other call.</summary>
    internal static string? PartOf(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources)
    {
        var kind = Portable2DResources.IdOf(call, functions, resources);
        // A custom [resource] function can match its own declaration but supply the wrong layout for a text part.
        var slots = kind switch
        {
            Portable2DIds.TextBeginResourceId or Portable2DIds.TextNumberResourceId => 3,
            Portable2DIds.TextDigitResourceId => 2,
            Portable2DIds.TextCellsResourceId or Portable2DIds.TextIconResourceId => 1,
            _ => 0,
        };
        if (slots == 0) return null;
        var declaration = functions[call.Name];
        if (declaration.Parameters.Count != slots)
            throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                $"Declare '{functions.Spell(call.Name)}' with {slots} {(slots == 1 ? "parameter" : "parameters")} for this text part.");
        return kind;
    }

    /// <summary>The cells a part writes: a character of its text each, a number's width, or an icon's one.</summary>
    internal static int Cells(string kind, FunctionCall call) => kind switch
    {
        Portable2DIds.TextCellsResourceId => Text(call).EnumerateRunes().Count(),
        Portable2DIds.TextNumberResourceId => Constant(call, 0),
        Portable2DIds.TextIconResourceId => 1,
        _ => 0,
    };

    /// <summary>The text of a part of constant text, a compile-time constant string once its helper is expanded.</summary>
    internal static string Text(FunctionCall cells) =>
        SdkCallReader.StringValue(cells.Parameters.ElementAt(0), "The printed text");

    /// <summary>
    /// The value of a print's column or row, <paramref name="position"/>, when it is a constant expression once its
    /// helpers' arguments are substituted, as a Hud.Print's row counted from the HUD's first is (#3236); null when it is
    /// known only at run time.
    /// </summary>
    public static int? Position(ExpressionSyntax position) => LanguageFrontend.ConstantValue(position) as int?;

    /// <summary>The constant argument <paramref name="index"/> of a part.</summary>
    internal static int Constant(FunctionCall part, int index) =>
        SdkCallReader.ConstValue(part.Parameters.ElementAt(index), index switch
        {
            0 => "The printed number's width",
            1 => "The printed number's radix",
            _ => "The printed number's sign flag",
        });

    // The starts and parts blocks write, their helpers expanded, in order, each with its kind, but those of the texts
    // passed inside them; a number's digits stand in a loop, which setup position does not reach.
    private static IEnumerable<(FunctionCall Call, string Kind)> Calls(
        IEnumerable<BlockSyntax> blocks,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        blocks.SelectMany(block => SdkDirectCallTraversal.Enumerate(block, functions, resources, texts: false))
            .Select(item => (item.Call, Kind: PartOf(item.Call, functions, resources)))
            .Where(item => item.Kind is not null)
            .Select(item => (SdkRuntimeTilemapSets.PlanOperands(item.Call, functions), item.Kind!));
}

/// <summary>
/// What a backend reads a program's prints with (#3235): the run-time walk's verdicts, the plan's parse, the glyphs'
/// tiles, and the functions and resource declarations that tell a print's calls.
/// </summary>
public sealed class SdkTextPrinting
{
    public SdkTextPrinting(
        SdkRuntimeTilemapSets sets,
        SdkStaticSetupPlan plan,
        SdkGlyphTiles glyphs,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources)
    {
        Sets = sets;
        Plan = plan;
        Glyphs = glyphs;
        Functions = functions;
        Resources = resources;
    }

    public SdkRuntimeTilemapSets Sets { get; }

    public SdkStaticSetupPlan Plan { get; }

    public SdkGlyphTiles Glyphs { get; }

    public ProgramFunctions Functions { get; }

    public SdkResourceDeclarationRegistry Resources { get; }
}

/// <summary>
/// The print a backend emits (#3404): the shared statement emitter hands it each call that passes text
/// (<see cref="Emit"/>), and while it emits that call's children the backend asks it what each call of the print's is
/// (<see cref="Read"/>): the start it emitted, which places the print's cells at run time, a part, a digit of the number
/// met last, or a print.
/// </summary>
public sealed class SdkTextPrintEmission(
    ProgramFunctions functions,
    SdkResourceDeclarationRegistry resources)
{
    // The text being emitted, with the start its emission made, how many of its parts it met and the first cell of the
    // last; null outside the call that passes it. Its parts are read when one is met, as a sink of the program's own may
    // be no print's.
    private Emitting? open;

    /// <summary>The start read for the current text, where a target may capture its run-time position.</summary>
    public FunctionCall? Begin => open?.Begin;

    private sealed class Emitting(TextSinkCallSyntax text, Func<IReadOnlyList<SdkTextPrintPart>> parts, Func<bool> hud)
    {
        internal TextSinkCallSyntax Text { get; } = text;

        internal Lazy<bool> Hud { get; } = new(hud);

        internal Lazy<IReadOnlyList<SdkTextPrintPart>> Parts { get; } = new(parts);

        internal FunctionCall? Begin { get; set; }

        internal int Met { get; set; }

        internal int? Offset { get; set; }

        internal int Width { get; set; }

        internal bool IsAscii { get; set; }
    }

    /// <summary>
    /// Emits the start, each part and the call of <paramref name="call"/> through <paramref name="emit"/>, in order,
    /// knowing which it emits; the call's own child may hold another such call, emitted inside it.
    /// </summary>
    public void Emit(TextSinkCallSyntax call, Action emit)
    {
        var outer = open;
        var emitting = open = new Emitting(call, () => SdkTextPrint.PartsOf(call, functions, resources), () => SdkTextPrint.WritesHud(call, functions, resources));
        try
        {
            emit();
        }
        finally
        {
            open = outer;
        }
    }

    /// <summary>
    /// Reads <paramref name="call"/> when it is a call of the text being emitted: a print of it, which
    /// <paramref name="print"/> then gives with the start its emission made, or a cell of the dynamic run last met,
    /// which <paramref name="digit"/> gives with that start, the run's first cell, whether it indexes the font's
    /// ASCII table and whether its print is a Hud.Print (<see cref="SdkTextPrint.WritesHud"/>); both are null for any
    /// other call. <paramref name="hud"/> says whether the text being emitted is a Hud.Print's.
    /// </summary>
    public void Read(FunctionCall call, out SdkTextPrint? print, out (FunctionCall Begin, int Offset, int Width, bool IsAscii)? digit, out bool hud)
    {
        print = null;
        digit = null;
        hud = open?.Hud.Value ?? false;

        // Outside a text, a start or a part the program wrote by hand shows nothing, and the run-time walk refused a print
        // there; in one, its start comes first, and the call that is no part is a print of it.
        if (open is not { } emitting || !SdkTextPrint.IsPrintCall(call, functions, resources))
        {
            return;
        }

        switch (SdkTextPrint.PartOf(call, functions, resources))
        {
            case null:
                print = SdkTextPrint.Read(emitting.Text, call, functions, resources) with { Begin = emitting.Begin! };
                break;
            case Portable2DIds.TextBeginResourceId:
                emitting.Begin = SdkRuntimeTilemapSets.PlanOperands(call, functions);
                break;
            case Portable2DIds.TextDigitResourceId:
                digit = (emitting.Begin!, emitting.Offset!.Value, emitting.Width, emitting.IsAscii);
                break;
            default:
                // The parts are met in the order they are read, a dynamic run's cells right after it.
                var part = emitting.Parts.Value[emitting.Met++];
                emitting.Offset = part.Offset;
                emitting.Width = part.Kind == Portable2DIds.TextNumberResourceId ? SdkTextPrint.Constant(part.Call, 0) : 0;
                emitting.IsAscii = part.Kind == Portable2DIds.TextNumberResourceId && SdkTextPrint.Constant(part.Call, 1) == 0;
                break;
        }
    }
}
