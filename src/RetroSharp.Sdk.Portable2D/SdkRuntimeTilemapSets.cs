namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The tilemap writes a program makes at run time, and the one rule that finds them. A tilemap_set with an argument
/// that is not a constant, or outside setup position (inside an if or a loop, or in a value helper), is written by the
/// frame boundary in the vertical blank (<see cref="SdkFrameBoundaryJob.TilemapWrites"/>, #1806). A write of constants
/// in setup position, which is Main's top level reached through blocks, scopes and statement helpers, is static setup,
/// drawn when the program starts, unless a run-time write that may set the same cell comes before it in source order:
/// that write would overwrite it, so the write of constants, and every later write of that cell, runs in the queue,
/// which keeps source order (#2369, #2350). A write is one copy of its call, named by its site
/// (<see cref="Sdk2DCallSite"/>), so the writes of a cell that setup draws are those before the first that runs in the
/// queue (#2410). Every write of a cell of the HUD's rows runs in the queue too (#3236): the frame boundary writes
/// those rows whole once the program starts. A constant tilemap_fill is static setup too, and each cell of its rectangle that
/// is such a cell is set at run time at the fill's place (<see cref="RuntimeSets"/>). Found before any code is emitted,
/// by walking Main and the helpers it calls expanded with their arguments, as the compilers expand them; a target never
/// compiles a helper that writes the tilemap as a subroutine. A Text.Print is a tilemap write too (#3233): one where a
/// tilemap_set would run at run time writes its cells at run time (<see cref="RuntimePrints"/>), through the cells the
/// build keeps for it (<see cref="SdkKeptCells"/>). The same walk finds the other resource declarations outside setup
/// position, which static setup refuses (<see cref="OutOfSetup"/>). A library's vblank_cell_write (#3346) is a run-time write
/// that may set any cell (<see cref="WritesCells"/>).
/// </summary>
public sealed class SdkRuntimeTilemapSets
{
    /// <summary>The name every target's diagnostics give the call.</summary>
    public const string Call = "Tilemap.Set";

    // From this many run-time fill cells (a kilobyte or more of code on some targets) a build warns.
    private const int WarnFromFillCells = 48;

    // The writes of constants in setup position that run at run time, and every such write the walk met.
    private readonly IReadOnlySet<SetupWrite> late;
    private readonly IReadOnlySet<SetupWrite> met;

    // The setup fills with cells that run at run time (#2350).
    private readonly IReadOnlyList<SetupFill> lateFills;

    private SdkRuntimeTilemapSets(
        bool isUsed,
        TilemapPlacedTiles placedTiles,
        IReadOnlySet<SetupWrite> late,
        IReadOnlySet<SetupWrite> met,
        IReadOnlyList<SetupCallOutOfSetup> outOfSetup,
        IReadOnlyList<SetupFill> lateFills,
        IReadOnlyList<SdkTextPrint> runtimePrints,
        bool writesCells,
        SourceSpan? pageCall,
        SourceSpan? pageBandCall)
    {
        PageBandCall = pageBandCall;
        IsUsed = isUsed;
        WritesCells = writesCells;
        PageCall = pageCall;
        RuntimePrints = runtimePrints;
        PlacedTiles = placedTiles;
        this.late = late;
        this.met = met;
        OutOfSetup = outOfSetup;
        this.lateFills = lateFills;
    }

    /// <summary>
    /// The build warning for the setup fills with cells that run at run time: one with the total, when they are many,
    /// none otherwise. <paramref name="quote"/> gives a fill as its author wrote it, in quotes, with the place it is written at, from the call as the
    /// walk expanded it, the function holding it and its place among that function's resource-declaration statements,
    /// and <paramref name="spell"/> a function's name as its author wrote it, quoted.
    /// </summary>
    public IEnumerable<Diagnostic> FillWarnings(Func<FunctionCall, string, int, (string Text, SourceSpan Span)> quote, Func<string, string> spell)
    {
        var total = lateFills.Sum(fill => fill.Cells.Count);
        if (total < WarnFromFillCells)
        {
            yield break;
        }

        // The fill the developer can move: the first that a run-time write before it may cover, not one that only
        // joins the queue after an earlier write of its cells that does, such as a print.
        var first = lateFills.FirstOrDefault(fill => fill.Covered) ?? lateFills[0];
        var others = lateFills.Select(fill => (fill.Function, fill.Ordinal)).Distinct()
            .Count(place => place != (first.Function, first.Ordinal));
        var (quoted, span) = quote(first.Call, first.Function, first.Ordinal);
        var where = $"{quoted} in function {spell(first.Function)}";
        var who = others == 0
            ? $"{where} writes {total} cells"
            : $"{where} and {others} other {(others == 1 ? "fill" : "fills")} write {total} cells in all";
        yield return Diagnostics.Warning(
            span,
            Portable2DDiagnosticCodes.RuntimeTilemapFill,
            $"{who} at run time, after a run-time {Call} that may write them: each is code of its own and the queue takes several frames to show them. "
            + $"Put it before the run-time {Call}, which draws them with the setup.");
    }

    /// <summary>Whether the program sets a tile-map cell at run time, with a tilemap_set, a Text.Print or a vblank_cell_write, reads the queue's room with a vblank_cell_room, or has a HUD, whose rows the frame boundary writes.</summary>
    public bool IsUsed { get; }

    public bool IsSetupWrite(Sdk2DCallSite site) => met.Any(write => write.Site.Equals(site));

    public CellWriteUsage Queue => new(IsUsed, WritesCells);

    /// <summary>
    /// Whether the program writes cells through the target's vblank_cell_write (#3346): the machine's own tile at a
    /// column and row of the background map, with no scene's tileset numbering it.
    /// </summary>
    public bool WritesCells { get; }

    /// <summary>
    /// Whether the program covers its scene with a page (<see cref="SdkScenePageOperation"/>, #3705): its screen
    /// cells' run-time writes then land on the page or the scene, as the call says.
    /// </summary>
    public bool ShowsPage => PageCall is not null;

    /// <summary>The first call, in walk order, that sets the background's page; null in a program that never does.</summary>
    public SourceSpan? PageCall { get; }

    /// <summary>
    /// The first call, in walk order, that sets the background's page with a first screen row that is not the
    /// constant 0 (#3704): the page then shows from a row down, over a band of the screen; null in a program whose
    /// page always covers the whole screen above the HUD.
    /// </summary>
    public SourceSpan? PageBandCall { get; }

    /// <summary>Whether the program shows its page over a band of the screen's rows (<see cref="PageBandCall"/>).</summary>
    public bool ShowsPageBand => PageBandCall is not null;

    /// <summary>
    /// The error, at <see cref="PageBandCall"/>, of a target whose page over a band of rows (<c>Scene.Cover(rows)</c>)
    /// draws in the scrolled background nametable without a hardware window: raw <c>vblank_scroll_set</c> /
    /// <c>Tilemap.SetScroll</c> would scroll the box with the background (#4818).
    /// </summary>
    public static string VBlankScrollUnderBox(string target) =>
        $"On {target} a program that scrolls with vblank_scroll_set (Tilemap.SetScroll) cannot also cover a band of rows with Scene.Cover(rows): "
        + "the box lives in the scrolled background nametable and would move with the raw scroll. "
        + "Use whole-page Scene.Cover(), or scroll a Scene with Camera instead.";

    /// <summary>The Text.Print calls that write their cells at run time, as the walk expanded them, in walk order.</summary>
    internal IReadOnlyList<SdkTextPrint> RuntimePrints { get; }

    /// <summary>
    /// The tiles every tilemap_set and tilemap_fill of the program may place, at run time or in its setup (#2368): the
    /// same walk finds them.
    /// </summary>
    public TilemapPlacedTiles PlacedTiles { get; }

    /// <summary>
    /// The resource declarations other than the run-time sets that stand outside setup position as statements of
    /// their own, in walk order: static setup never draws them, and they have no run-time form (#2380).
    /// </summary>
    public IReadOnlyList<SetupCallOutOfSetup> OutOfSetup { get; }

    /// <summary>
    /// The run-time writes of the program whose Main is <paramref name="main"/>, which has <paramref name="hud"/> on the
    /// target's screen, or none.
    /// </summary>
    internal static SdkRuntimeTilemapSets Find(
        BlockSyntax main,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources,
        SdkHud? hud = null)
    {
        hud ??= SdkHud.None;
        var finder = new Finder(functions, resources, new RelevantCalls(functions, resources));
        finder.Visit(main);

        var late = Late(finder.Writes, hud);
        var lateFills = finder.Fills
            .Select(fill => fill with { Cells = [.. fill.Cells.Where(cell => late.Contains(new(fill.Site, cell.X, cell.Y)))] })
            .Where(fill => fill.Cells.Count > 0)
            .ToList();
        return new SdkRuntimeTilemapSets(
            finder.Found || hud.Rows != 0,
            finder.PlacesEveryTile
                ? TilemapPlacedTiles.All(finder.FirstPlacedCall!.Value, finder.DynamicPlacedCall!.Value)
                : TilemapPlacedTiles.Of(finder.PlacedTiles, finder.FirstPlacedCall ?? default),
            late,
            finder.Writes.SelectMany(unit => unit).Select(write => write.Write).ToHashSet(),
            finder.OutOfSetup,
            lateFills,
            [.. finder.Prints.Where(print => print.SetupCells?.Any(cell => late.Contains(new(print.Site, cell.X, cell.Y))) ?? true).Select(print => print.Print)],
            finder.WritesCells,
            finder.PageCall,
            finder.PageBandCall);
    }

    // The writes of constants that run at run time, from the units the walk met in source order, each written as one: a
    // unit runs at run time when a run-time write before it may set one of its cells, when one is in the HUD's rows, which
    // the frame boundary writes whole once the program starts and after each scene activation (SdkKeptCells), when a
    // write of one of its cells before it runs at run time, as a print's other cells do, or when one of its writes shares
    // its site with one that runs at run time, as spanless calls of a helper do, which share a verdict. Repeated until
    // nothing changes, so the writes of a cell that setup draws come before every one of that cell the queue writes, and
    // setup and the queue keep source order between them.
    private static HashSet<SetupWrite> Late(IReadOnlyList<IReadOnlyList<(SetupWrite Write, bool Covered)>> units, SdkHud hud)
    {
        var late = new HashSet<SetupWrite>();
        for (var grew = true; grew;)
        {
            grew = false;
            var queued = new HashSet<(int X, int Y)>();
            foreach (var unit in units.Where(unit => unit.Any(item =>
                         item.Covered || hud.Holds(item.Write.Y) || late.Contains(item.Write) || queued.Contains((item.Write.X, item.Write.Y)))))
            {
                foreach (var (write, _) in unit)
                {
                    grew |= late.Add(write);
                    queued.Add((write.X, write.Y));
                }
            }
        }

        return late;
    }

    /// <summary>
    /// Whether <paramref name="call"/> is a tilemap_set the frame boundary writes: one with an argument that is not a
    /// constant, one outside setup position (<paramref name="inSetupPosition"/> false), whose static setup never
    /// reaches, or a constant one in setup position, the copy of its call at <paramref name="site"/>, that runs in the
    /// queue (see the class summary). A call to the built-in name that no function declares is one too.
    /// </summary>
    public bool IsRuntimeSet(
        FunctionCall call,
        Sdk2DCallSite site,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources,
        bool inSetupPosition) =>
        TilemapKind(call, functions, resources) == Portable2DIds.TilemapSetResourceId
        && RunsAtRunTime(PlanOperands(call, functions), site, inSetupPosition);

    /// <summary>
    /// The tilemap_set calls a target emits where it meets <paramref name="call"/> in Main, the copy of it at
    /// <paramref name="site"/>: the call itself when it is a run-time set, and for a constant tilemap_fill in setup
    /// position one constant set for each cell of its rectangle that runs at run time, in row-major order; none otherwise.
    /// </summary>
    public IEnumerable<FunctionCall> RuntimeSets(
        FunctionCall call,
        Sdk2DCallSite site,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources,
        bool inSetupPosition)
    {
        switch (TilemapKind(call, functions, resources))
        {
            case Portable2DIds.TilemapSetResourceId when RunsAtRunTime(PlanOperands(call, functions), site, inSetupPosition):
                return [call];
            case Portable2DIds.TilemapFillResourceId when inSetupPosition:
                return FillCells(PlanOperands(call, functions)).Where(cell => IsLate(new(site, cell.X, cell.Y))).Select(cell => new FunctionCall(
                    Portable2DIds.TilemapSetResourceId,
                    [new ConstantSyntax(cell.X.ToString()), new ConstantSyntax(cell.Y.ToString()), new ConstantSyntax(cell.Tile.ToString())]));
            default:
                return [];
        }
    }

    /// <summary>
    /// Whether <paramref name="print"/>, the copy of its call at <paramref name="site"/>, writes its cells at run time: one outside setup position
    /// (<paramref name="inSetupPosition"/> false), one whose column or row is not a constant, one that shows a number
    /// (#3235), whose digits are known only then, or one in setup position with a cell that a run-time write may set
    /// before it, or in the HUD's rows, as a tilemap_set (see the class summary), which takes in every Hud.Print.
    /// </summary>
    public bool IsRuntimePrint(SdkTextPrint print, Sdk2DCallSite site, bool inSetupPosition)
    {
        if (print.Begin is EvaluatedCall begin)
        {
            print = print with { Begin = begin.Bound };
        }
        return !inSetupPosition || print.HasNumbers || PrintCells(print) is not { } cells || cells.Any(cell => IsLate(new(site, cell.X, cell.Y)));
    }

    // The cells of a Text.Print whose column and row are constants, one a character of its text or a cell of its
    // numbers from the column along the row; null for one whose column or row is not.
    private static (int X, int Y)[]? PrintCells(SdkTextPrint print) =>
        SdkTextPrint.Position(print.X) is { } column && SdkTextPrint.Position(print.Y) is { } row
            ? [.. Enumerable.Range(0, print.Length).Select(index => (column + index, row))]
            : null;

    // Whether the call is a Text.Print: a call of the plugin resource that binds a print.
    private static bool IsTextPrint(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        SdkTextPrint.IsPrint(call, functions, resources);

    // The x, y and tile of every cell of a fill whose five arguments are constants, in row-major order.
    private static IEnumerable<(int X, int Y, int Tile)> FillCells(FunctionCall call)
    {
        if (call.Parameters.ToList() is not [var x, var y, var width, var height, var tile]
            || SdkCallReader.IntegerValue(x) is not { } column || SdkCallReader.IntegerValue(y) is not { } row
            || SdkCallReader.IntegerValue(width) is not { } columns || SdkCallReader.IntegerValue(height) is not { } rows || SdkCallReader.IntegerValue(tile) is not { } number)
        {
            yield break;
        }

        for (var dy = 0; dy < rows; dy++)
        {
            for (var dx = 0; dx < columns; dx++)
            {
                yield return (column + dx, row + dy, number);
            }
        }
    }

    private bool RunsAtRunTime(FunctionCall call, Sdk2DCallSite site, bool inSetupPosition) =>
        !inSetupPosition || Cell(call) is not { } cell ||
        IsLate(new(site, cell.X, cell.Y));

    // Tile selection, placement and range checks read slots. Runtime lowering
    // still visits the original arguments in source order before binding them.
    internal static FunctionCall PlanOperands(FunctionCall call, ProgramFunctions functions)
    {
        if (call is EvaluatedCall evaluated)
        {
            return evaluated.Bound;
        }
        if (!functions.TryGetValue(call.Name, out var function) ||
            call.Parameters.Count() == function.Parameters.Count && !call.Parameters.Any(argument => argument is NamedArgumentSyntax))
        {
            return call;
        }
        var bound = LanguageFrontend.BindHelperArguments(function, call);
        return call.WithParameters(function.Parameters.Select(parameter => bound[parameter.Name])).From(call);
    }

    // Whether a write of constants in setup position runs at run time. Every walk that asks follows the expansions this
    // one does, so one it never met is a walk that disagrees, which would draw the cell twice or never.
    private bool IsLate(SetupWrite write) =>
        met.Contains(write)
            ? late.Contains(write)
            : throw new InternalCompilerError($"The {Call} walk never met the setup write of cell {write.X}, {write.Y}.");

    // The x, y and tile of a set whose three arguments are constants, or null.
    private static (int X, int Y, int Tile)? Cell(FunctionCall call) =>
        call.Parameters.ToList() is [var x, var y, var tile]
        && SdkCallReader.IntegerValue(x) is { } column && SdkCallReader.IntegerValue(y) is { } row && SdkCallReader.IntegerValue(tile) is { } number
            ? (column, row, number)
            : null;

    /// <summary>Whether <paramref name="call"/> is a tilemap_set, a tilemap_fill or a Text.Print.</summary>
    public static bool IsTilemapWrite(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        IsSetOrFill(call, functions, resources) || IsTextPrint(call, functions, resources);

    public static bool IsSetOrFill(FunctionCall call, ProgramFunctions functions, SdkResourceDeclarationRegistry resources) =>
        TilemapKind(call, functions, resources) is not null;

    /// <summary>
    /// Checks a run-time set's three arguments, x, y and tile: a constant x past the 32 columns, y past the
    /// <paramref name="rows"/> of the tilemap, both counted in tiles of <paramref name="scale"/> x
    /// <paramref name="scale"/> cells (the smallest of the scenes' tilesets, a scene without one counting as 1), or tile past 255 fails with a diagnostic
    /// naming <paramref name="targetName"/>.
    /// </summary>
    public static void Validate(FunctionCall call, int rows, string targetName, int scale)
    {
        if (call is EvaluatedCall evaluated)
        {
            call = evaluated.Bound;
        }
        SdkCallReader.RequireArity(call, 3);
        (string Name, int Max)[] arguments = [("x", SceneTileTable.GridCells(32, scale) - 1), ("y", SceneTileTable.GridCells(rows, scale) - 1), ("tile", 255)];
        foreach (var (argument, (name, max)) in call.Parameters.Zip(arguments))
        {
            if (SdkCallReader.IntegerValue(argument) is { } value && (value < 0 || value > max))
            {
                throw new InvalidOperationException($"{targetName} runtime {Call} {name} must be between 0 and {max}, got {value}.");
            }
        }
    }

    // Whether the call is a tilemap_set or a tilemap_fill, or neither (null), as its declaration says.
    private static string? TilemapKind(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        Portable2DResources.IdOf(call, functions, resources) is { } kind && kind is Portable2DIds.TilemapSetResourceId or Portable2DIds.TilemapFillResourceId
            ? kind
            : null;

    /// <summary>Whether a call is a call of a resource declaration, a run-time tile-map set included.</summary>
    internal static bool IsResourceStatement(
        FunctionCall call,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) =>
        functions.TryGetValue(call.Name, out var function) && SdkResourceDeclarationResolver.TryResolve(function, out _, resources);

    // The function whose block the walk starts from.
    private const string Root = "Main";

    // A write of constants in setup position: the copy of its call and the cell it writes.
    private readonly record struct SetupWrite(Sdk2DCallSite Site, int X, int Y);

    // Expansion is only needed for helpers that can reach a setup
    // declaration, a print or a run-time operation on the tilemap.
    // Inspect defaults too. VisitFunctionCall still visits the actual
    // arguments at each site before consulting this summary.
    private sealed class RelevantCalls(ProgramFunctions functions, SdkResourceDeclarationRegistry resources) : SyntaxWalker
    {
        private readonly Dictionary<string, bool> reaches = [];
        private bool found;

        internal bool In(FunctionSyntax function)
        {
            if (reaches.TryGetValue(function.Name, out var known)) return known;
            reaches.Add(function.Name, true);
            var caller = found;
            found = false;
            Visit(function);
            var result = found;
            found = caller;
            return reaches[function.Name] = result;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            if (found) return;
            if (!functions.TryGetValue(node.Name, out var callee) ||
                SdkResourceDeclarationResolver.TryResolve(callee, out _, resources) ||
                SdkScenePageOperation.IsDeclaredBy(callee) || Finder.QueueOperation(callee) is not null ||
                !callee.IsExtern && In(callee))
            {
                found = true;
                return;
            }
            base.VisitFunctionCall(node);
        }
    }

    private sealed class Finder(
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources, RelevantCalls relevant) : SyntaxWalker
    {
        // The cells the run-time writes before the node being visited may set, in the order the static setup walks;
        // null is an x or a y that is not a constant. Only the writes that run at run time whatever the verdict: a
        // constant write that joins the queue makes every later write of its cell late all the same (Late).
        private readonly List<(int? X, int? Y)> runtimeWrites = [];

        private FunctionCall? statementCall;

        // The statement helpers expanded around the node, which name the copy of each call.
        private Sdk2DCallSites sites = new();

        // The call that passes the text of a print met in the node, or null outside one.
        private OpenText? text;

        // A call that passes text, with the nesting it stands at and whether a print of its text was met in it.
        private sealed class OpenText(TextSinkCallSyntax call, int nested)
        {
            internal TextSinkCallSyntax Call { get; } = call;

            internal int Nested { get; } = nested;

            internal bool Printed { get; set; }
        }

        // How many loop, value-helper and undecided if bodies enclose the node: setup position is depth 0, as
        // SdkDirectCallTraversal walks it.
        private int nested;

        // The function whose body holds the node; the if or loop where the walk last left setup position, or null for
        // a value-helper call; the function holding it; and the outermost function the walk entered since, or null.
        // With text, nested and ordinal, they are where the walk stands, which Unrun seeds its walk with.
        private string holder = Root;
        private StatementSyntax? leftAt;
        private string leftIn = Root;
        private string? entered;

        // How many resource-declaration statements the walk has met so far in the body of the function it is in.
        private int ordinal;

        // Whether a write runs at run time whatever the verdict.
        internal bool Found { get; private set; }

        // The writes of constants in setup position in walk order, in units written as one (a set, a cell of a fill, a
        // print), each with whether a run-time write before it may set its cell.
        internal List<IReadOnlyList<(SetupWrite Write, bool Covered)>> Writes { get; } = [];

        // The constant setup fills, with all their cells.
        internal List<SetupFill> Fills { get; } = [];

        internal Dictionary<int, SourceSpan> PlacedTiles { get; } = [];

        internal SourceSpan? FirstPlacedCall { get; private set; }

        internal SourceSpan? DynamicPlacedCall { get; private set; }

        internal bool PlacesEveryTile { get; private set; }

        // Whether a call writes a cell through vblank_cell_write.
        internal bool WritesCells { get; private set; }

        // The first call that sets the page that covers the scene (SdkScenePageOperation).
        internal SourceSpan? PageCall { get; private set; }

        // The first of those calls whose first screen row is not the constant 0.
        internal SourceSpan? PageBandCall { get; private set; }

        internal List<SetupCallOutOfSetup> OutOfSetup { get; } = [];

        // The prints in walk order, each with its cells when it stands in setup position at a constant position and
        // shows no number, and the copy of its call, which runs at run time only when its writes do.
        internal List<(SdkTextPrint Print, (int X, int Y)[]? SetupCells, Sdk2DCallSite Site)> Prints { get; } = [];

        // An if a constant decides is no branch (#2391): the arm it takes stands where the if does, as static setup and the
        // targets walk it, and the arm it excludes, which never runs, writes nothing (Unrun).
        protected override void VisitIfElse(IfElseSyntax node)
        {
            if (LanguageFrontend.ConstantCondition(node.Condition) is not { } taken)
            {
                Nested(node, () => base.VisitIfElse(node));
                return;
            }

            Arm(node.ThenBlock, runs: taken);
            if (node.ElseBlock.HasValue)
            {
                Arm(node.ElseBlock.Value, runs: !taken);
            }
        }

        // The arms are walked in source order, as the ordinals of resource statements count them.
        private void Arm(BlockSyntax arm, bool runs)
        {
            if (runs)
            {
                Visit(arm);
            }
            else
            {
                Unrun(arm);
            }
        }

        // An arm that never runs is still checked where it stands, as every arm is (#2880): a walk of its own, which starts
        // where this one is, reports the setup calls out of setup position in it, and counts its resource statements, as
        // the function's body holds them; what it writes is left out.
        private void Unrun(BlockSyntax arm)
        {
            var unrun = new Finder(functions, resources, relevant)
            {
                text = text,
                nested = nested,
                holder = holder,
                sites = sites,
                leftAt = leftAt,
                leftIn = leftIn,
                entered = entered,
                ordinal = ordinal,
            };
            unrun.Visit(arm);
            OutOfSetup.AddRange(unrun.OutOfSetup);
            ordinal = unrun.ordinal;
        }

        protected override void VisitWhile(WhileSyntax node) => Nested(node, () => base.VisitWhile(node));

        // The call that passes the text a print met in it prints (#3404).
        protected override void VisitBlock(BlockSyntax node)
        {
            var outer = text;
            text = node is TextSinkCallSyntax call ? new OpenText(call, nested) : text;
            base.VisitBlock(node);
            text = outer;
        }

        protected override void VisitDoWhile(DoWhileSyntax node) => Nested(node, () => base.VisitDoWhile(node));

        protected override void VisitRangeFor(RangeForSyntax node) => Nested(node, () => base.VisitRangeFor(node));

        protected override void VisitFor(ForSyntax node) => Nested(node, () => base.VisitFor(node));

        protected override void VisitSwitch(SwitchSyntax node) => Nested(node, () => base.VisitSwitch(node));

        // Whether a run-time write before the node may set a cell.
        private bool Covered((int X, int Y) cell) =>
            runtimeWrites.Any(write => (write.X is null || write.X == cell.X) && (write.Y is null || write.Y == cell.Y));

        // A write of a cell of setup position by the copy of call there.
        private (SetupWrite, bool) Write(FunctionCall call, (int X, int Y) cell) =>
            (new(sites.Of(call), cell.X, cell.Y), Covered(cell));

        private void Nested(StatementSyntax? branch, Action visit)
        {
            if (nested == 0)
            {
                (leftAt, leftIn) = (branch, holder);
            }

            nested++;
            visit();
            nested--;
        }

        private void Enter(FunctionSyntax function, Action visit)
        {
            var (caller, outermost, callerOrdinal) = (holder, entered, ordinal);
            (holder, ordinal) = (function.Name, 0);
            entered ??= nested > 0 ? function.Name : null;
            visit();
            (holder, entered, ordinal) = (caller, outermost, callerOrdinal);
        }

        protected override void VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            var previous = statementCall;
            statementCall = node.Expression as FunctionCall;
            base.VisitExpressionStatement(node);
            statementCall = previous;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            var isStatement = ReferenceEquals(statementCall, node);
            var previous = statementCall;
            statementCall = null;
            base.VisitFunctionCall(node);
            var kind = TilemapKind(node, functions, resources);
            if (kind is not null)
            {
                node = PlanOperands(node, functions);
            }
            if (kind is { } placedKind
                && node.Parameters.ElementAtOrDefault(placedKind == Portable2DIds.TilemapSetResourceId ? 2 : 4) is { } placed)
            {
                FirstPlacedCall ??= node.Span;
                if (SdkCallReader.IntegerValue(placed) is { } number)
                {
                    PlacedTiles.TryAdd(number, node.Span);
                }
                else
                {
                    PlacesEveryTile = true;
                    DynamicPlacedCall ??= node.Span;
                }
            }

            var statementOrdinal = isStatement && IsResourceStatement(node, functions, resources) ? ordinal++ : -1;
            var runsAtRunTime = kind == Portable2DIds.TilemapSetResourceId && (nested > 0 || Cell(node) is null);
            if (kind == Portable2DIds.TilemapSetResourceId && Cell(node) is { } setupCell && !runsAtRunTime)
            {
                Writes.Add([Write(node, (setupCell.X, setupCell.Y))]);
            }

            if (nested == 0 && kind == Portable2DIds.TilemapFillResourceId)
            {
                var cells = FillCells(node).ToList();
                var writes = cells.Select(cell => Write(node, (cell.X, cell.Y))).ToList();
                Writes.AddRange(writes.Select(write => (IReadOnlyList<(SetupWrite, bool)>)[write]));
                Fills.Add(new SetupFill(node, sites.Of(node), holder, statementOrdinal, cells, writes.Any(write => write.Item2)));
            }

            if (SdkTextPrint.IsPrintCall(node, functions, resources))
            {
                // A print, where its call stands, reads its text from the call that passed it, which it stands in: the bind
                // refuses a sink no call wrote text to (InterpolatedText).
                if (SdkTextPrint.IsPrint(node, functions, resources))
                {
                    VisitPrint(SdkTextPrint.Read(text?.Call, node, functions, resources));
                    text!.Printed = true;
                }

                // Every print of the text shows every part of it, so each is written on every path and before any print;
                // a number's digits, in a loop, are the number's.
                else if (text is not null && SdkTextPrint.PartOf(node, functions, resources) != Portable2DIds.TextDigitResourceId && (nested > text.Nested || text.Printed))
                {
                    throw new CompilerDiagnosticException(Diagnostics.At(
                        text.Call.Span,
                        DiagnosticCodes.TextSinkDeclaration,
                        text.Printed
                            ? "This text gets a part after a print of it, which that print cannot show; write every part of the text before printing it."
                            : "This text gets a part in an if or a loop, so its prints cannot know their cells; write each part of it on every path, and choose between texts at the call instead."));
                }
            }
            else if (runsAtRunTime)
            {
                runtimeWrites.Add(node.Parameters.ToList() is [var x, var y, ..] ? (SdkCallReader.IntegerValue(x), SdkCallReader.IntegerValue(y)) : (null, null));
                Found = true;
            }
            else if (functions.TryGetValue(node.Name, out var function))
            {
                // A cell write a library makes through the target's hardware work (#3346) may set any cell at run time;
                // a read of the queue's room uses the queue too, whose count the target keeps for it.
                if (SdkScenePageOperation.IsDeclaredBy(function))
                {
                    PageCall ??= node.Span;
                    if (node.Parameters.ElementAtOrDefault(1) is { } row && SdkCallReader.IntegerValue(row) is not 0)
                    {
                        PageBandCall ??= node.Span;
                    }
                }
                else if (QueueOperation(function) is { } operation)
                {
                    Found = true;
                    if (operation == TargetIntrinsicOperation.QueueCellWrite)
                    {
                        runtimeWrites.Add((null, null));
                        WritesCells = true;
                    }
                }

                // A resource declaration that is no run-time set has no run-time form: outside setup position, which
                // static setup never draws, it is refused.
                else if (SdkResourceDeclarationResolver.TryResolve(function, out _, resources))
                {
                    if (nested > 0 && isStatement)
                    {
                        OutOfSetup.Add(new SetupCallOutOfSetup(node, holder, statementOrdinal, leftAt, leftIn, entered));
                    }
                }
                else if (!function.IsExtern && relevant.In(function))
                {
                    WalkHelper(function, node, isStatement);
                }
            }

            statementCall = previous;
        }

        // The operation of the queue of cell writes that function declares, when it is an extern of the intrinsic every
        // target lowers as a cell write or as a read of the queue's room: its declared id names that operation among the
        // intrinsics every target's catalog holds. Null for any other function.
        internal static TargetIntrinsicOperation? QueueOperation(FunctionSyntax function) =>
            function.IsExtern && TargetAttributeReader.StringArgument(function, "intrinsic") is { } id
                ? TargetIntrinsicCatalog.PortableIntrinsics
                    .Where(intrinsic => intrinsic.IntrinsicId == id)
                    .Select(intrinsic => intrinsic.BuiltInOperation)
                    .FirstOrDefault(operation => operation is TargetIntrinsicOperation.QueueCellWrite or TargetIntrinsicOperation.ReadCellWriteRoom)
                : null;

        // A print in setup position with a constant position and no number is a unit of writes of constants, its cells,
        // which runs at run time as one; any other print runs at run time, and its
        // cells, all of the screen when its position is not a constant, join the run-time writes.
        private void VisitPrint(SdkTextPrint print)
        {
            var cells = PrintCells(print);
            if (nested == 0 && cells is not null && !print.HasNumbers)
            {
                Writes.Add([.. cells.Select(cell => Write(print.Print, cell))]);
                Prints.Add((print, cells, sites.Of(print.Print)));
                return;
            }

            Prints.Add((print, null, Sdk2DCallSite.None));
            runtimeWrites.AddRange(cells?.Select(cell => ((int?)cell.X, (int?)cell.Y)) ?? [(null, null)]);
            Found = true;
        }

        private void WalkHelper(FunctionSyntax function, FunctionCall call, bool isStatement)
        {
            if (isStatement)
            {
                sites.EnterExpandedCall(call);
                Enter(function, () => Visit(LanguageFrontend.ExpandStatementHelper(function, call, functions: functions)));
                sites.Leave();
            }
            else
            {
                Nested(null, () => Enter(function, () => Visit(LanguageFrontend.ExpandValueHelper(function, call, functions))));
            }
        }
    }
}

/// <summary>
/// A resource declaration static setup never reaches (<see cref="SdkRuntimeTilemapSets.OutOfSetup"/>): the call, as the
/// walk expanded it; the function that holds it; its place among the resource-declaration statements of that
/// function's own body, which finds the call as the author wrote it
/// (<see cref="SdkRuntimeTilemapSets.IsResourceStatement"/>); the if or loop where the walk left setup position, or null for a call used as a value; the
/// function holding that if, loop or call; and the outermost function the walk entered after leaving it, or null
/// when the call stands right in that if or loop.
/// </summary>
public sealed record SetupCallOutOfSetup(FunctionCall Call, string Function, int Ordinal, StatementSyntax? LeftAt, string LeftIn, string? Entered);

/// <summary>
/// A constant setup fill: the call, as the walk expanded it; the copy of it (<see cref="Sdk2DCallSite"/>); the function
/// that holds it; its place among the resource-declaration statements of that function's own body (as
/// <see cref="SetupCallOutOfSetup"/>); and its cells, all of them until <see cref="SdkRuntimeTilemapSets.Find"/> keeps
/// those that run at run time; and whether a run-time write before it may set one of them, which is what moving the
/// fill earlier mends.
/// </summary>
internal sealed record SetupFill(FunctionCall Call, Sdk2DCallSite Site, string Function, int Ordinal, IReadOnlyList<(int X, int Y, int Tile)> Cells, bool Covered);
