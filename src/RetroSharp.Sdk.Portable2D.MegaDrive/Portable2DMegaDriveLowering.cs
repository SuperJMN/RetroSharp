namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.Language.Frontend;
using RetroSharp.Core;
using RetroSharp.MegaDrive;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.CompilerModel;

public sealed partial class Portable2DMegaDriveLowering : MegaDriveMachineExtension, IPortable2DPreparation
{
    /// <summary>The frontend that plans a map's layers for this console.</summary>
    public static Portable2DFrontend Frontend { get; } = new(new MegaDriveLayers());
    public override string Id => Portable2DLibrary.PluginId;
    private static readonly Target2DCapabilities Capabilities = MegaDriveRomCompiler.Capabilities;
    private static readonly SpriteDrawTarget Target = new("Mega Drive", Capabilities.SpriteCount);
    // Whole, every frame has the rectangles of Pieces, transparent padding included, and Tiles of its own. In parts,
    // each frame has its own pieces, from the front. Its tiles are one run of Block tiles from First either way.
    private sealed record Pattern(string Name, string SourcePath, int Frames, int Tiles, List<VdpPiece> Pieces)
    {
        public IReadOnlyList<IReadOnlyList<VdpPiece>>? Parts { get; init; }
        public int First { get; init; }
        public int Block { get; init; }
        public IEnumerable<int> FramePieces => Parts?.Select(frame => frame.Count) ?? Enumerable.Repeat(Pieces.Count, Frames);

        // Numbered from any one, as each asset is one run of tiles.
        public IEnumerable<int> TilesOf(int frame) =>
            Parts?[frame].SelectMany(piece => Enumerable.Range(piece.Tile, piece.Columns * piece.Rows)) ?? Enumerable.Range(frame * Tiles, Tiles);

        public IReadOnlyList<SdkSpriteBudgetFrame> Budget(SpriteTransform flip) => Portable2DMegaDriveLowering.Budget(Parts ?? [Pieces], flip);
    }

    private readonly Dictionary<string, Pattern> patterns = [];
    private readonly Dictionary<string, int> widths = [];
    private Portable2DPlans plans = null!;
    private Sdk2DCallReader reader = null!;
    private SpritePlacementPlan placement = null!;
    private IFrontendProgram program = null!;

    private SdkTextPrintEmission prints = null!;
    private SdkKeptCells kept = null!;
    private MegaDriveStaticSetup setup = null!;
    private MegaDriveRoom[] rooms = [];
    private MegaDriveRoom? room => rooms.FirstOrDefault();
    private bool Activates => plans.Program.WorldActivation.RequiresTargetAdapter;
    private bool Streams => Activates || HasBands || room is { Resident: false };
    private int TakenBytes => rooms.Select(scene => scene.Items?.StateBytes ?? 0).DefaultIfEmpty().Max();
    private int ChangeSlots => TakenBytes == 0 && !SetsTiles ? 0 : MegaDriveRoom.ChangeCapacity;
    private WorldCollectiblePlan collectibles = null!;
    private IReadOnlyDictionary<string, SpriteAnimationClip> clips = null!;
    private int attributes, hudOffset;
    private PaletteRgb paper;

    public void Prepare(Portable2DPlans plans) => this.plans = plans;

    private VdpArt Build(IFrontendProgram program, SharedBodyPlan bodies)
    {
        this.program = program;
        prints = new(program.ProgramIndex.Functions, program.ResourceDeclarations);
        patterns.Clear();
        tables.Clear();
        widths.Clear();
        var index = program.ProgramIndex;
        var options = new Sdk2DCollectionOptions(program.TargetIntrinsics, program.ResourceDeclarations);
        reader = new(index.Functions, plans.Program.FrameRegions, options);
        var drawn = SpriteDrawPlan.DrawnOrientations(plans.Program.ReachableOperations);
        cellWrites = plans.CellWrites(index.Main!.Block, index.Functions, program.ResourceDeclarations);
        var useArt = plans.Setup.UsesSpriteTilesAsBackground(BuiltinTilePatterns.Count);
        var sheets = new List<SpriteSheet>();
        var art = SpriteArt.Read(plans.Setup, Target.Name, Capabilities.Name, program.BaseDirectory);
        foreach (var (_, sheet) in art.Sprites)
        {
            widths.Add(sheet.Symbol, sheet.Box.Width);
            if (useArt || drawn.ContainsKey(sheet.Symbol)) sheets.Add(sheet);
        }

        var operations = Portable2DAnalysis.CollectProgram(index.Main!.Block, index.Functions, Capabilities, bodies, options, plans.Program.FrameRegions, plans.Setup, plans.Setup.Camera);
        clips = art.ClipsOf(operations);
        setup = new(path => SdkCallReader.ResolveHostPath(path, program.BaseDirectory));
        plans.Setup.ApplyTo(setup);
        kept = plans.KeptCells(Capabilities.ScreenTiles, setup.TextCells);
        var strip = setup.Strip;
        scrollsBoard = TargetIntrinsicResolver.EmitsStatement(index.Main!.Block, index.Functions, bodies,
            program.ResourceDeclarations, program.TargetIntrinsics, TargetIntrinsicOperation.SetScroll);
        if (!plans.Setup.ScreenEffects && !Board && setup.Palettes.Count == 0 && !scrollsBoard && setup.Scenes.Count == 0 && sheets.Count == 0 && strip is null && kept.Cells.Count == 0 && !Covers) return new([], [], 0);
        var sets = sheets.Select(s => new PaletteColorSet(s.Symbol, PaletteKind.Sprite, s.ColorCounts)).ToList();
        if (Board) sets.Add(new("$board", PaletteKind.Background, BoardInk().CountBy(color => color).ToDictionary()));
        SpriteSheet? background = null;
        if (strip != null)
        {
            var path = SdkWorldStrip.ResolveImage(strip.ResolvedPath, Capabilities.Name, strip.Span);
            background = SpriteSheet.Read("$strip", SdkWorldStrip.Declaration, path);
            sets.Add(new(background.Symbol, PaletteKind.Background, background.ColorCounts));
        }
        // Dark ink needs light paper. Keep opaque margins even where a sprite crosses a blank HUD cell.
        var ink = plans.Setup.Fonts.SelectMany(font => font.OpaquePixels).ToArray();
        paper = ink.Any(color => color.Luminance < 64) && ink.All(color => color.Luminance < 192) ? new(255, 255, 255) : default;
        if (kept.Cells.Count != 0)
            sets.Add(new("$window", Activates ? PaletteKind.Sprite : PaletteKind.Background, ink
                .Append(paper).CountBy(color => color).ToDictionary()));
        rooms = setup.Scenes.Select(scene => new MegaDriveRoom(scene,
            setup.Load == null ? plans.Program.WorldActivation.Catalog.OrdinalOf(scene.Handle) : 0,
            setup.Load?.ResolvedPath ?? SdkCallReader.ResolveHostPath(scene.DeclaredPath, program.BaseDirectory),
            plans.Setup, operations, Capabilities, kept.HudTop,
            plans.Setup.LayersOf(setup.Load == null ? scene.Handle.Symbol : null))).ToArray();
        // Sprites are planned first. Include the font in that pass when its cells survive a scene change.
        // The same contacts must guide the choice of distinct tones for resident art in every plan.
        var contacts = rooms.SelectMany(scene => scene.Contacts).Distinct().ToArray();
        var palettes = rooms.Select(Plan).ToArray();
        var palette = palettes.FirstOrDefault() ?? Plan(null);
        PalettePlan Plan(MegaDriveRoom? scene)
        {
            var result = PalettePlan.Create(PalettePlanProfile.From(Capabilities.Color),
                [.. sets, .. scene?.Sets ?? []], contacts: contacts);
            Validate(result, scene);
            return result;
        }

        void Validate(PalettePlan palette, MegaDriveRoom? room)
        {
            foreach (var diagnostic in palette.Diagnostics)
            {
                if (room != null && diagnostic.PaletteKind == PaletteKind.Background && diagnostic.SetId != "$window")
                    throw room.PaletteOverflow(diagnostic);
                if (diagnostic.SetId == "$window" || diagnostic.PaletteKind == PaletteKind.Background && background == null)
                    throw Diagnostics.Error(plans.Setup.Hud.At, DiagnosticCodes.ResourceLimitExceeded,
                        $"Mega Drive window: {diagnostic.Message} Use fewer colors in the fonts or other art.");
                if (diagnostic.SetId == null && diagnostic.PaletteKind == PaletteKind.Sprite)
                    throw Diagnostics.Error(index.Main!.Span, DiagnosticCodes.ResourceLimitExceeded,
                        $"Mega Drive sprites ({string.Join(", ", sheets.Select(sheet => sheet.Name))}) need more than four palettes of 15 opaque colors. Reduce colors or supply .md.png variants.");
                var path = diagnostic.PaletteKind == PaletteKind.Background
                    ? background!.SourcePath : sheets.Single(s => s.Symbol == diagnostic.SetId).SourcePath;
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded,
                    $"Mega Drive art: {diagnostic.Message} Reduce the art to four palettes of 15 opaque colors, one per asset, or supply a .md.png variant.");
            }
        }

        byte[] Colors(PalettePlan palette)
        {
            var colors = Vdp.DefaultColors();
            foreach (var bank in palette.Palettes)
            for (int i = 1; i < bank.HardwareColors.Count; i++)
                MegaDriveRoom.WriteColor(colors, bank.Index * 32 + i * 2, bank.HardwareColors[i]?.Id ?? 0);
            ApplyPalettes(palette, colors);
            return colors;
        }

        var colors = Colors(palette);
        var tiles = new List<byte>();
        var budget = new SdkSpriteBudgetTarget(SpriteSizeMode.None, Capabilities.ScreenPixels.Height);
        var chosen = ChooseForms(sheets, useArt, pieces => drawn.Count == 0 ? (0, 0) : (
            SpritePlacementPlan.SpritesTaken(index.Main!.Block, index.Functions, Capabilities, bodies, options, Target, symbol =>
            {
                var sheet = sheets.Single(sheet => sheet.Symbol == symbol);
                return new SpriteDrawArt(sheet.Name, sheet.SourcePath, _ => [.. pieces(symbol).Select(frame => frame.Count)]);
            }, plans.Program.FrameRegions),
            Portable2DAnalysis.SpritesOnALine(draw => SdkSpriteBudget.Draw(budget, draw, SpriteDrawPlan.Flips(draw).Select(flip => Budget(pieces(draw.SpriteId), flip))),
                options, plans.Program.FrameRegions)));
        forms.Clear();
        variants.Clear();
        forms.AddRange(chosen.Values);
        var window = kept.Cells.Count == 0 ? null : PackWindow(palette.AssignmentFor("$window"), tiles);
        if (Board) PackBoard(palette.AssignmentFor("$board"), tiles);
        foreach (var sheet in sheets)
        {
            var orientations = drawn.GetValueOrDefault(sheet.Symbol)
                ?? new SpriteOrientations(plans.Setup.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>()
                    .Single(sprite => sprite.Handle.Symbol == sheet.Symbol).Span);
            var assignment = palette.AssignmentFor(sheet.Symbol);
            var pattern = chosen.GetValueOrDefault(sheet.Symbol) is { Form: SpriteForm.Parts }
                ? PackParts(sheet, assignment, tiles, orientations) : Pack(sheet, assignment, tiles, orientations);
            patterns.Add(sheet.Symbol, pattern);
            variants.Add(BuildReportSpriteVariants.Of(sheet, pattern.TilesOf));
            if (useArt) AddCells(pattern.First, pattern.Block);
        }
        if (useArt) SdkStaticSetupPlan.RequireSpriteBackgroundTilesFit(Target.Name, BuiltinTilePatterns.Count,
            sheets.Select(sheet => (sheet.Name, sheet.SourcePath, patterns[sheet.Symbol].Block)).ToArray());

        var plane = background == null ? null : PackStrip(operations.CameraProgram, strip!, background, palette.AssignmentFor(background.Symbol), tiles);
        void PackRooms()
        {
            foreach (var (scene, plan) in rooms.Zip(palettes))
                scene.Pack(plan, tiles.Count / 32 + 1, scene == room ? colors : Colors(plan));
        }
        PackRooms();
        PlanEffects(palette, palettes, tiles);
        if (effects.Shows) PackRooms(); // Map patterns now start after the effect copies.
        var redraw = new WorldRedrawTarget("Mega Drive", MegaDriveRoom.ChangeCapacity, null) { ActivatesWorlds = Activates };
        var edits = operations.TileChangeProgram.EachOnce();
        var names = plans.Setup.WorldSetTileNames;
        changeFlags = WorldTileChanges.ProgramFlags(names, rooms.Select(scene => (scene.World.Name!, scene.Edits)), edits);
        changes = WorldTileChangePlan.Create(rooms.Select(scene => scene.Source).OfType<WorldTileChangeSource>(), redraw, edits, names);
        collectibles = WorldCollectiblePlan.Create(rooms.Where(scene => scene.Items != null)
            .Select(scene => new WorldCollectibleSource(scene.Id, scene.Items!, scene.TileAt)),
            redraw);
        foreach (var scene in rooms) scene.EncodeMap(collectibles);
        if (room != null && (!Activates || rooms.Length == 1)) tiles.AddRange(room.Patterns);
        if (setup.Palettes.Count != 0 && tiles.Count == 0) tiles.AddRange(Vdp.BuiltinPatterns([0, 1, 2, 3]));
        if ((room != null || Covers || scrollsBoard || plans.Setup.ScreenEffects) && tiles.Count == 0) tiles.AddRange(new byte[32]);
        if (drawn.Count == 0) return new(tiles.ToArray(), colors, 0, plane, window);
        placement = SpritePlacementPlan.Create(index.Main!.Block, index.Functions, Capabilities, bodies, options, Target,
            symbol =>
            {
                var asset = Target.Asset(patterns, symbol);
                return new SpriteDrawArt(asset.Name, asset.SourcePath, _ => [.. asset.FramePieces]);
            }, plans.Program.FrameRegions);
        Portable2DAnalysis.ValidateFrameBudgets(Capabilities, draw =>
        {
            var asset = Target.Asset(patterns, draw.SpriteId);
            return SdkSpriteBudget.Draw(budget, draw, SpriteDrawPlan.Flips(draw).Select(asset.Budget));
        }, options, plans.Program.FrameRegions);
        return new(tiles.ToArray(), colors, SpriteHidePlan.Create(Target, placement.MaxEnd).End, plane, window);
    }

    private VdpWindow PackWindow(PaletteSetAssignment palette, List<byte> tiles)
    {
        attributes = 0x8000 | palette.Palettes.Single() << 13;
        if (kept.HudFirst != 0) Pack(0);
        hudOffset = tiles.Count / 32;
        if (kept.HudCells != 0) Pack(palette.EntryFor(paper).Entry);
        return new(kept.HudTop, kept.Cells.Count, attributes | (hudOffset + 1));

        void Pack(int blank)
        {
            int Ink(PaletteRgb? color) => color is { } rgb ? palette.EntryFor(rgb).Entry : blank;
            tiles.AddRange(Enumerable.Repeat((byte)(blank * 17), 32));
            foreach (var pixels in plans.Setup.Fonts.SelectMany(font => font.Pixels))
            for (int i = 0; i < 64; i += 2)
                tiles.Add((byte)(Ink(pixels[i]) << 4 | Ink(pixels[i + 1])));
            if (tiles.Count / 32 >= Vdp.PatternCount)
                throw Diagnostics.Error(plans.Setup.Hud.At, DiagnosticCodes.ResourceLimitExceeded,
                    "Mega Drive text and HUD exceed 1,535 patterns. Use fewer glyphs.");
        }
    }

    public override bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit, M68kOperands context)
    {
        prints.Emit(call, emit);
        return true;
    }

    public override bool TryEmitResourceDeclarationCall(FunctionCall call, M68kOperands operands)
    {
        var functions = program.ProgramIndex.Functions;
        var resources = program.ResourceDeclarations;
        if (SdkRuntimeTilemapSets.IsSetOrFill(call, functions, resources))
        {
            WriteCells(call, operands);
            return true;
        }
        if (SdkStaticSetupPlan.IsPalette(call, functions, resources)) return true;
        SdkResourceDeclarationResolver.TryResolve(functions[call.Name], out var declaration, resources);
        prints.Read(call, out var print, out var digit, out var hud);
        if (prints.Begin == null) return setup.Strip?.Descriptor == declaration || setup.Load?.Descriptor == declaration;

        if (Window == null) return true;
        int? row = SdkTextPrint.Position(prints.Begin.Parameters.ElementAt(2));
        if (row is < 0 || row >= kept.Screen.Height) return true;
        int? start = row is int y ? RowStart(y) : null;
        bool borrow = kept.PageHudCells != 0 && !hud && (row == null || row >= kept.HudTop);
        int shift = !borrow && row >= kept.HudTop ? hudOffset : 0;
        int flags = BoardText && !(row >= kept.HudTop) ? attributes & 0x7FFF : attributes;
        int[] Cells(int[] tiles) => tiles.Select(tile => flags | (shift + Math.Max(1, tile))).ToArray();
        if (call == prints.Begin)
        {
            operands.Word(1, 0);
            rom.Instruction(0x31C0, windowRam.Column);
            if (start == null)
            {
                operands.Word(2, 0);
                rom.Instruction(0x31C0, windowRam.Row);
            }
        }
        if (digit is { } number)
        {
            var font = plans.Setup.PrintFont(number.Begin);
            if (number.IsAscii)
            {
                var ascii = setup.Glyphs.AsciiTables.Single(table => table.Font == font);
                WriteIndexed(operands, borrow, start, number.Offset, ascii.FirstCode, Cells(ascii.Tiles));
            }
            else
                WriteIndexed(operands, borrow, start, number.Offset, 0, Cells(setup.Glyphs.NumberTiles.Single(table => table.Font == font).Tiles));
        }
        if (print != null)
        {
            var site = reader.Site(call);
            if (Board && !cellWrites.IsRuntimePrint(print, site, cellWrites.IsSetupWrite(site))) return true;
            var text = plans.Setup.RuntimePrint(print);
            foreach (var (offset, tiles) in setup.Glyphs.Copied(text, kept.Screen))
                WriteRun(borrow, start, text.X, offset, Cells(tiles));
            if (!video.HasWait && !BoardText) video.Publish();
        }
        return true;
    }

    public override bool TryEmitCall(FunctionCall call, M68kOperands operands)
    {
        var function = program.ProgramIndex.Functions[call.Name];
        if (SdkAudioPlayer.TryEmit(function, call, program.TargetIntrinsics, program.ResourceDeclarations, audio)) return true;
        var descriptor = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        if (descriptor.BuiltInOperation == TargetIntrinsicOperation.SetScroll)
        {
            RequireBoard(call);
            operands.Word(0, 0);
            rom.Word(0x4440); // NEG.W D0
            rom.Instruction(0x31C0, boardX);
            operands.Word(1, 0);
            rom.Instruction(0x31C0, boardY);
            if (!video.HasWait) video.Publish();
            return true;
        }
        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effect) && effect == SdkSpriteEffectOperationKind.ShowLevel)
        {
            if (effects.Shows)
            {
                operands.Byte(0, 0);
                rom.Instruction(0x11C0, level);
                rom.Instruction(0x4238, asked);
            }
            return true;
        }
        if (SdkScenePageOperation.Is(descriptor))
        {
            Page(operands);
            return true;
        }
        if (SdkCameraOperations.TryClassify(descriptor, out var kind))
        {
            switch (kind)
            {
                case SdkCameraOperationKind.Init: ResetScroll(); return true;
                case SdkCameraOperationKind.SetPosition:
                    var axes = Portable2DAnalysis.ReadSetCameraPosition(call, program.TargetIntrinsics).Sets;
                    if (axes.HasFlag(ScrollAxes.Horizontal) && room != null)
                    {
                        operands.Word(0, 0);
                        rom.Instruction(0x31C0, scroll.TargetX);
                    }
                    if (axes.HasFlag(ScrollAxes.Vertical))
                    {
                        operands.Word(1, 0);
                        rom.Instruction(0x31C0, scroll.TargetY);
                    }
                    return true;
                case SdkCameraOperationKind.Apply: Apply(); return true;
            }
        }
        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activation))
        {
            if (activation == SdkWorldActivationOperationKind.ScreenLevel)
            {
                operands.Byte(0, 0);
                rom.Instruction(0x11C0, fade);
                if (video.HasPaletteWrites) video.StagePalette(ScreenRow);
                else rom.Instruction(0x50F8, repaint);
                return true;
            }
            if (activation == SdkWorldActivationOperationKind.BeginActivate)
            {
                ClearText();
                rom.Instruction(0x31FC, SceneId(call)); rom.Word(scroll.Request);
                return true;
            }
            if (activation != SdkWorldActivationOperationKind.Show) return false;
            video.Show();
            if (room != null) rom.Instruction(0x50F8, scroll.Visible); // ST
            return true;
        }
        if (!SdkSpriteOperations.IsDraw(descriptor)) return false;
        Draw(call, operands);
        return true;
    }

    private VdpStrip PackStrip(SdkCameraProgram camera, SdkStaticSetupStep.WorldStrip strip, SpriteSheet image, PaletteSetAssignment assignment, List<byte> tiles)
    {
        if (plans.Setup.Camera.StreamsColumns)
            throw Diagnostics.Error(plans.Setup.Camera.ScrollsAt, DiagnosticCodes.SdkOperationTarget, "A vertical strip cannot use horizontal scrolling. Use Camera.SetY.");
        var screen = Capabilities.ScreenTiles;
        var buffer = Capabilities.BackgroundBufferTiles;
        var map = SdkWorldStrip.Compose(Capabilities.Name, image.SourcePath, image.FrameWidth, image.FrameHeight,
            strip.Border, strip.Fill, strip.End, screen.Width, 0, strip.Span);
        int height = map.Geometry.Height;
        var rules = new SdkCameraInitRules(Capabilities.Name, screen.Width, height) { CoversWorldWidth = true };
        if (SdkCameraInit.Setup(camera, SdkCollisionProgram.Empty, () => rules) is { } init)
            SdkCameraInit.Require(rules, SdkVerticalRepeat.Camera(rules, init, strip.Span));
        var stream = SdkCameraStreamPlan.Create(screen.Width, height, Math.Min(height, buffer.Height),
            new(screen.Width, kept.HudTop), buffer, bufferStreamsRows: true, repeatsVertically: true);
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
        if (tiles.Count >= Vdp.PlaneA - 32)
            throw ResourceFiles.Error(sheet.SourcePath, DiagnosticCodes.ResourceLimitExceeded,
                $"Mega Drive art exceeds {Vdp.PatternCount - 1} tiles at '{sheet.Name}'. Use fewer or smaller frames.");
        int Pixel(int col, int row) => col < pixels.GetLength(1) && row < pixels.GetLength(0) && pixels[row, col] is { } color
            ? assignment.EntryFor(color).Entry : 0;
        for (int row = y; row < y + 8; row++)
        for (int col = x; col < x + 8; col += 2)
            tiles.Add((byte)(Pixel(col, row) << 4 | Pixel(col + 1, row)));
    }

    // One contiguous run per frame, in VDP order (columns first within each
    // rectangle). A hardware flip mirrors the padding along with the pixels.
    private static Pattern Pack(SpriteSheet sheet, PaletteSetAssignment assignment, List<byte> tiles,
        SpriteOrientations orientations)
    {
        var box = sheet.Box;
        int bank = assignment.Palettes.SingleOrDefault();
        var pieces = WholePieces(sheet).Select(piece => piece with { Tile = bank << 13 | (tiles.Count / 32 + 1 + piece.Tile) }).ToList();
        int count = pieces.Sum(piece => piece.Columns * piece.Rows);

        orientations.PieceOffsetsAreSigned(sheet.Name, flip => pieces.SelectMany(p => new[]
        {
            flip.HasFlag(SpriteTransform.FlipX) ? p.MirroredX : p.X,
            flip.HasFlag(SpriteTransform.FlipY) ? p.MirroredY : p.Y,
        }));

        foreach (var pixels in sheet.Frames)
        foreach (var piece in pieces)
        for (int col = 0; col < piece.Columns; col++)
        for (int row = 0; row < piece.Rows; row++)
            Tile(sheet, pixels, assignment, piece.X + box.OriginX + col * 8, piece.Y + box.OriginY + row * 8, tiles);
        return new(sheet.Name, sheet.SourcePath, sheet.Frames.Count, count, pieces) { First = pieces[0].Tile, Block = sheet.Frames.Count * count };
    }

    private readonly Dictionary<(string Clip, SdkSpriteOperations.Kind Kind, bool High), CompilerGeneratedRomTable> tables = [];

    public override bool TryEmitValueCall(FunctionCall call, M68kOperands operands)
    {
        var function = program.ProgramIndex.Functions[call.Name];
        var descriptor = TargetIntrinsicResolver.Resolve(function, program.TargetIntrinsics);
        if (effects.Value(descriptor) is int constant)
        {
            operands.Rom.Word(0x7000 | constant);
            return true;
        }
        if (SdkSpriteEffectOperations.TryClassify(descriptor, out var effect) && effect == SdkSpriteEffectOperationKind.Asked)
        {
            operands.Rom.Instruction(0x1038, asked);
            return true;
        }
        if (SdkTileChangeOperations.TryClassify(descriptor, out _))
            return SdkTileChangeOperations.Emit(reader.ReadTileChange(call), take => Collect(take, operands),
                write => SetTile(write, operands), entry => ReadList(entry, operands), _ => ReadChange(operands));
        if (SdkCollisionOperations.TryClassify(descriptor, out _))
        {
            Collision(call, operands);
            return true;
        }
        if (SdkWorldActivationOperations.TryClassify(descriptor, out var activation))
            return ActivationValue(call, activation);
        if (SdkCameraOperations.TryClassify(descriptor, out var camera))
        {
            switch (camera)
            {
                case SdkCameraOperationKind.ReadX:
                    if (room == null) operands.Rom.Word(0x7000);
                    else operands.Rom.Instruction(0x3038, scroll.X);
                    return true;
                case SdkCameraOperationKind.ReadY:
                    if (setup.Strip != null)
                        throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkOperationTarget,
                            "Mega Drive supports Camera.Y and Camera.ScreenY over a Tiled room. Use Scene.Load instead of Scene.Strip.");
                    if (room == null) operands.Rom.Word(0x7000);
                    else operands.Rom.Instruction(0x3038, scroll.Y);
                    return true;
                case SdkCameraOperationKind.VerticalScrollMax:
                case SdkCameraOperationKind.FollowVerticalLimit:
                    if (room == null) throw Diagnostics.Error(call.Span, DiagnosticCodes.SdkOperationTarget, "A vertical limit needs a Tiled scene. Use Scene.Load.");
                    ForActive(scene => operands.Rom.Instruction(0x303C, camera == SdkCameraOperationKind.FollowVerticalLimit
                        ? scene.FollowLimit : SdkCameraInit.VerticalScrollMax(call.Span, scene.Rows, kept.HudTop)));
                    return true;
            }
        }
        if (SdkSpriteOperations.Value(function, descriptor, call, program.TargetIntrinsics, program.ResourceDeclarations) is not { } value)
            return false;
        var rom = operands.Rom;
        if (value.Kind == SdkSpriteOperations.Kind.Width)
        {
            rom.Word(0x7000 | (byte)Target.Asset(widths, value.Asset));
            return true;
        }

        var clip = SpriteAnimationClip.For(clips, value);
        bool advance = value.Advances;
        if (operands.Constant(1) is int tick)
        {
            var known = advance ? clip.NextTick(tick) : clip.FrameAtTick(tick);
            if (value.Word) rom.Instruction(0x303C, known); // MOVE.W #n,D0
            else rom.Word(0x7000 | (byte)known);
        }
        else if (advance)
        {
            operands.Byte(1, 0);
            var step = clip.Advance;
            rom.Instruction(0x0C00, step.Limit); // CMP.B
            var increment = rom.Branch(0x6500);
            rom.Word(0x7000 | step.AtLimit);
            var done = rom.Branch(0x6000);
            rom.Label(increment);
            rom.Word(0x5200); // ADDQ.B #1,D0
            rom.Label(done);
        }
        else
        {
            // A lookup leaves a byte in a clear word, so the high one is read only where a frame has it.
            if (clip.FrameIndices.Any(frame => frame > byte.MaxValue))
            {
                operands.Lookup(1, Table(high: true));
                rom.Word(0xE148); // LSL.W #8,D0
                rom.Word(0x3200); // MOVE.W D0,D1
                operands.Lookup(1, Table(high: false));
                rom.Word(0x8041); // OR.W D1,D0
            }
            else operands.Lookup(1, Table(high: false));
        }
        return true;

        CompilerGeneratedRomTable Table(bool high)
        {
            var key = (value.Asset, value.Kind, high);
            if (!tables.TryGetValue(key, out var table))
                tables[key] = table = new($"$lookup{tables.Count}", [.. Enumerable.Range(0, 256).Select(i => (byte)(clip.FrameAtTick(i) >> (high ? 8 : 0)))]);
            return table;
        }
    }

    public override void EnterForBody(ForSyntax loop) => reader.EnterLoop(loop);
    public override void LeaveForBody() => reader.LeaveLoop();
    public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function) => reader.EnterExpandedCall(call, function);
    public override void LeaveExpandedCall() => reader.LeaveExpandedCall();
}
