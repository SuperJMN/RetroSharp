namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D.Tiled;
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

        var operations = Portable2DAnalysis.CollectProgram(index.Main!.Block, index.Functions, Capabilities, bodies, options, plans.Program.FrameRegions);
        var strip = plans.Setup.LegacySteps.OfType<SdkStaticSetupStep.WorldStrip>().SingleOrDefault();
        if (strip is null && SdkCameraInit.HasCamera(operations.CameraProgram, operations.CollisionProgram))
            throw Diagnostics.Error(index.Main!.Span, DiagnosticCodes.SdkOperationTarget, "Mega Drive camera movement needs a Scene.Strip.");
        if (sheets.Count == 0 && strip is null) return new([], [], 0);
        var sets = sheets.Select(s => new PaletteColorSet(s.Symbol, PaletteKind.Sprite, s.ColorCounts)).ToList();
        SpriteSheet? background = null;
        if (strip != null)
        {
            var path = PlatformAssetPathResolver.ResolvePngVariant(strip.ResolvedPath, Capabilities.Name);
            background = SpriteSheet.Read(Target.Name, "$strip", SdkWorldStrip.Declaration, path, null, null);
            sets.Add(new(background.Symbol, PaletteKind.Background, background.ColorCounts));
        }
        var palette = PalettePlan.Create(PalettePlanProfile.From(Capabilities.Color), sets);
        foreach (var diagnostic in palette.Diagnostics)
        {
            var path = sheets.SingleOrDefault(s => s.Symbol == diagnostic.SetId)?.SourcePath
                ?? background?.SourcePath ?? sheets[0].SourcePath;
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded,
                $"Mega Drive art: {diagnostic.Message} Reduce the art to four palettes of 15 opaque colors, one per asset, or supply a .md.png variant.");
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

        var plane = background == null ? null : PackStrip(operations.CameraProgram, strip!, background, palette.AssignmentFor(background.Symbol), tiles);
        if (sheets.Count == 0) return new(tiles.ToArray(), colors, 0, plane);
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
        return new(tiles.ToArray(), colors, SpriteHidePlan.Create(Target, placement.MaxEnd).End, plane);
    }

    public bool Prepared(SdkResourceDeclarationDescriptor resource) =>
        plans.Setup.LegacySteps.OfType<SdkStaticSetupStep.WorldStrip>().Any(strip => strip.Descriptor == resource);

    public VdpScroll? Scroll(TargetIntrinsicDescriptor descriptor) =>
        SdkCameraOperations.TryClassify(descriptor, out var kind) ? kind switch
        {
            SdkCameraOperationKind.Init => VdpScroll.Init,
            SdkCameraOperationKind.SetPosition => VdpScroll.Position,
            SdkCameraOperationKind.Apply => VdpScroll.Apply,
            _ => null,
        } : null;

    private VdpStrip PackStrip(SdkCameraProgram camera, SdkStaticSetupStep.WorldStrip strip, SpriteSheet image, PaletteSetAssignment assignment, List<byte> tiles)
    {
        var screen = Capabilities.ScreenTiles;
        var buffer = Capabilities.BackgroundBufferTiles;
        var map = SdkWorldStrip.Compose(Capabilities.Name, image.SourcePath, image.FrameWidth, image.FrameHeight,
            strip.Border, strip.Fill, strip.End, screen.Width, 0, strip.Span);
        int height = map.Geometry.Height;
        var rules = new SdkCameraInitRules(Capabilities.Name, screen.Width, height) { CoversWorldWidth = true };
        if (SdkCameraInit.Setup(camera, SdkCollisionProgram.Empty, () => rules) is { } init)
            SdkCameraInit.Require(rules, SdkVerticalRepeat.Camera(rules, init));
        var stream = SdkCameraStreamPlan.Create(screen.Width, height, Math.Min(height, buffer.Height),
            screen, buffer, bufferStreamsRows: true, repeatsVertically: true);
        var step = SdkCameraStepPlan.Create(stream, 0, plans.Setup.Camera,
            new() { HorizontalEdgesPerFrame = 1, VerticalEdgesPerFrame = 1 });

        var cells = new List<byte>();
        var numbers = new Dictionary<(int, int), int>();
        foreach (var gid in map.WorldGids)
        {
            var set = LogicalTileset.FindTileset(map.Tilesets, gid);
            int local = (int)gid - set.FirstGid;
            int x = local % set.Columns, y = local / set.Columns;
            if (set.MirrorsImageX) x = set.Columns - 1 - x;
            if (!numbers.TryGetValue((x, y), out int number))
            {
                number = tiles.Count / 32 + 1;
                numbers.Add((x, y), number);
                Tile(image, image.Frames[0], assignment, x * 8, y * 8, tiles);
            }
            int cell = number | assignment.Palettes.SingleOrDefault() << 13 | (set.MirrorsImageX ? 0x800 : 0);
            cells.Add((byte)(cell >> 8));
            cells.Add((byte)cell);
        }
        return new(cells.ToArray(), stream.Rows.SourceCells, stream.Rows.LeadingEdge, step.Vertical.MaxPixels);
    }

    private static void Tile(SpriteSheet sheet, PaletteRgb?[,] pixels, PaletteSetAssignment assignment, int x, int y, List<byte> tiles)
    {
        if (tiles.Count >= 0xC000 - 32)
            throw ResourceFiles.Error(sheet.SourcePath, DiagnosticCodes.ResourceLimitExceeded,
                $"Mega Drive art exceeds 1535 tiles at '{sheet.Name}'. Use fewer or smaller frames.");
        int Pixel(int col, int row) => col < sheet.FrameWidth && row < sheet.FrameHeight && pixels[row, col] is { } color
            ? assignment.EntryFor(color).Entry : 0;
        for (int row = y; row < y + 8; row++)
        for (int col = x; col < x + 8; col += 2)
            tiles.Add((byte)(Pixel(col, row) << 4 | Pixel(col + 1, row)));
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

        foreach (var pixels in sheet.Frames)
        foreach (var piece in pieces)
        for (int col = 0; col < piece.Columns; col++)
        for (int row = 0; row < piece.Rows; row++)
            Tile(sheet, pixels, assignment, piece.X + box.OriginX + col * 8, piece.Y + box.OriginY + row * 8, tiles);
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
