namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public sealed class MegaDriveSprites : IMegaDriveGraphics, IPortable2DPreparation
{
    public string Id => Portable2DLibrary.PluginId;
    private static readonly Target2DCapabilities Capabilities = MegaDriveRomCompiler.Capabilities;
    private static readonly SpriteDrawTarget Target = new("Mega Drive", Capabilities.SpriteCount);
    private sealed record Pattern(string Name, int Frames, int Tiles, List<VdpPiece> Pieces)
    {
        // Every frame has the same rectangles, including transparent padding.
        public IReadOnlyList<SdkSpriteBudgetFrame> Budget(SpriteTransform flip)
        {
            var pieces = Pieces.Select(piece => new SdkSpriteBudgetPiece(
                flip.HasFlag(SpriteTransform.FlipY) ? piece.MirroredY : piece.Y, Height: piece.Rows * 8));
            return [new(pieces.ToArray())];
        }
    }

    private readonly Dictionary<string, Pattern> patterns = [];
    private readonly Dictionary<string, int> widths = [];
    private Portable2DPlans plans = null!;
    private Sdk2DCallReader reader = null!;
    private SpritePlacementPlan placement = null!;
    private IFrontendProgram program = null!;

    public void Prepare(Portable2DPlans plans) => this.plans = plans;

    public VdpArt Build(IFrontendProgram program, SharedBodyPlan bodies)
    {
        this.program = program;
        patterns.Clear();
        widths.Clear();
        var index = program.ProgramIndex;
        var options = new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations);
        reader = new(index.Functions, plans.Program.FrameRegions, options);
        var drawn = SpriteDrawPlan.DrawnOrientations(plans.Program.ReachableOperations);
        var sheets = new List<SpriteSheet>();
        foreach (var sprite in plans.Setup.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>())
        {
            var path = PlatformAssetPathResolver.ResolvePngVariant(
                SdkCallReader.ResolveHostPath(sprite.Descriptor.DeclaredPath, program.BaseDirectory), Capabilities.Name);
            var metadata = sprite.Interpret(Target.Name, path);
            widths.Add(sprite.Handle.Symbol, metadata.LogicalWidth);
            if (drawn.ContainsKey(sprite.Handle.Symbol)) sheets.Add(SpriteSheet.Read(Target.Name, sprite, path, metadata));
        }

        if (sheets.Count == 0) return new([], [], 0);
        var palette = PalettePlan.Create(PalettePlanProfile.From(Capabilities.Color),
            [.. sheets.Select(s => new PaletteColorSet(s.Symbol, PaletteKind.Sprite, s.ColorCounts))]);
        foreach (var diagnostic in palette.Diagnostics)
        {
            var path = diagnostic.SetId is { } id ? sheets.Single(s => s.Symbol == id).SourcePath : sheets[0].SourcePath;
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded,
                $"Mega Drive sprite art: {diagnostic.Message} Reduce the art to four palettes of 15 opaque colors, one per asset, or supply a .md.png variant.");
        }

        var colors = new byte[128];
        foreach (var bank in palette.Palettes)
        for (int i = 1; i < bank.HardwareColors.Count; i++)
        {
            int rgb = bank.HardwareColors[i]?.Id ?? 0;
            int at = bank.Index * 32 + i * 2;
            colors[at] = (byte)((rgb & 7) << 1);
            colors[at + 1] = (byte)(((rgb >> 3) & 7) << 5 | (rgb >> 6) << 1);
        }

        var tiles = new List<byte>();
        foreach (var sheet in sheets)
            patterns.Add(sheet.Symbol, Pack(sheet, palette.AssignmentFor(sheet.Symbol), tiles, drawn[sheet.Symbol]));

        placement = SpritePlacementPlan.Create(index.Main!.Block, index.Functions, Capabilities, bodies, options, Target,
            symbol =>
            {
                var asset = Target.Asset(patterns, symbol);
                return (asset.Name, _ => Enumerable.Repeat(asset.Pieces.Count, asset.Frames).ToArray());
            }, plans.Program.FrameRegions);
        var budget = new SdkSpriteBudgetTarget(SpriteSizeMode.None, Capabilities.ScreenPixels.Height);
        Portable2DAnalysis.ValidateFrameBudgets(Capabilities, draw =>
        {
            var asset = Target.Asset(patterns, draw.SpriteId);
            return SdkSpriteBudget.Draw(budget, draw, SpriteDrawPlan.Flips(draw).Select(asset.Budget));
        }, options, plans.Program.FrameRegions);
        return new(tiles.ToArray(), colors, SpriteHidePlan.Create(Target, placement.MaxEnd).End);
    }

    // One contiguous run per frame, in VDP order (columns first within each
    // rectangle). A hardware flip mirrors the padding along with the pixels.
    private static Pattern Pack(SpriteSheet sheet, PaletteSetAssignment assignment, List<byte> tiles,
        IReadOnlyList<SpriteTransform> orientations)
    {
        var pieces = new List<VdpPiece>();
        var box = sheet.Layout;
        int bank = assignment.Palettes.SingleOrDefault();
        int count = 0;
        for (int y = 0; y < sheet.FrameHeight; y += 32)
        for (int x = 0; x < sheet.FrameWidth; x += 32)
        {
            int w = Math.Min(4, (sheet.FrameWidth - x + 7) / 8);
            int h = Math.Min(4, (sheet.FrameHeight - y + 7) / 8);
            int dx = x - box.OriginX, dy = y - box.OriginY;
            pieces.Add(new(dx, dy, SpriteDrawPlan.Mirror(box.Width, w * 8, dx), SpriteDrawPlan.Mirror(box.Height, h * 8, dy), w, h,
                bank << 13 | (tiles.Count / 32 + 1 + count)));
            count += w * h;
        }

        SpriteDrawPlan.PieceOffsetsAreSigned(sheet.Name, orientations.SelectMany(flip => pieces.SelectMany(p => new[]
        {
            flip.HasFlag(SpriteTransform.FlipX) ? p.MirroredX : p.X,
            flip.HasFlag(SpriteTransform.FlipY) ? p.MirroredY : p.Y,
        })));

        if (tiles.Count + (long)count * 32 * sheet.Frames.Count > 0xC000 - 32)
            throw ResourceFiles.Error(sheet.SourcePath, DiagnosticCodes.ResourceLimitExceeded,
                $"Mega Drive sprite tiles exceed 1535 tiles at '{sheet.Name}'. Use fewer or smaller frames.");

        foreach (var pixels in sheet.Frames)
        {
            int Pixel(int x, int y) => x < sheet.FrameWidth && y < sheet.FrameHeight && pixels[y, x] is { } color
                ? assignment.EntryFor(color).Entry : 0;
            foreach (var piece in pieces)
            for (int col = 0; col < piece.Columns; col++)
            for (int row = 0; row < piece.Rows * 8; row++)
            for (int pair = 0; pair < 8; pair += 2)
            {
                int x = piece.X + box.OriginX + col * 8 + pair;
                int y = piece.Y + box.OriginY + row;
                tiles.Add((byte)(Pixel(x, y) << 4 | Pixel(x + 1, y)));
            }
        }
        return new(sheet.Name, sheet.Frames.Count, count, pieces);
    }

    public VdpDraw? Resolve(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call)
    {
        if (!SdkSpriteOperations.IsDraw(descriptor)) return null;
        var draw = reader.ReadDraw(call);
        var plan = placement.ForDraw(draw.Site);
        var pattern = Target.Asset(patterns, draw.SpriteId);
        var counter = draw.Band?.Index switch
        {
            null => null,
            SdkByteExpression.Variable { Location: SdkStorageLocation.Local local } => local.Name,
            _ => throw new InternalCompilerError("A counted draw needs a loop variable."),
        };
        return new(pattern.Pieces, pattern.Frames, pattern.Tiles, plan.FirstSprite, plan.Stride, counter,
            draw.Band?.Start ?? 0, draw.FlipY is not null);
    }

    public int? Width(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call) =>
        SdkSpriteOperations.WidthAsset(function, descriptor, call, program.TargetIntrinsics, program.ResourceDeclarations) is { } symbol
            ? Target.Asset(widths, symbol) : null;

    public void EnterForBody(ForSyntax loop) => reader.EnterLoop(loop);
    public void LeaveForBody() => reader.LeaveLoop();
    public void EnterExpandedCall(FunctionCall call, FunctionSyntax function) => reader.EnterExpandedCall(call, function);
    public void LeaveExpandedCall() => reader.LeaveExpandedCall();
}
