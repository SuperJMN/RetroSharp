namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using PagedBlock = RetroSharp.Sdk.Portable2D.MasterSystem.Portable2DMasterSystemRam.PagedSpritesBlock;

/// <summary>
/// Portable2D's paged sprites on the Master System and Game Gear (#4587, #4917, superseding ADR 0011): a paged sprite
/// keeps only two frames of tiles in VRAM per instance, a double buffer whose off-screen half the frame end fills from
/// ROM while the shown half stays on screen.
/// <para>
/// Only assets promoted to <see cref="SpriteResidency.Paged"/> by <see cref="SpriteTilePlan"/> pay VBlank tile uploads;
/// static resident and per-scene sprites stay in VRAM at zero per-frame streaming cost. Each paged asset's raw 4bpp
/// frame slices pack into read-only chunks of at most 16 KiB (one Sega mapper bank, lifting ADR 0011's 512-tile
/// single-bank cap), addressed by fixed-region 6-byte <c>(bank, src, tileCount, piecePtr)</c> tables and 4-byte
/// per-instance slot descriptors.
/// </para>
/// </summary>
internal sealed class Portable2DMasterSystemPagedSprites
{
    private const string SelectLabel = "paged_sprite_select";
    private const string LookupFrameLabel = "paged_sprite_lookup_frame";
    private const string ClaimSlotLabel = "paged_sprite_claim_slot";
    private const string SlotDescriptorsLabel = "paged_sprite_slot_descriptors";
    private const string StreamTileLabel = "sprite_stream_tile";
    private const string UploadLabel = "paged_sprite_upload";

    // Budget per VBlank (NTSC 70-line / 15,960 T-state VBlank; each contiguous 32-byte tile via sprite_stream_tile
    // takes ~555 T-states = 2.43 scanlines):
    // - >= 2 pending camera/scene-row edges (e.g. diagonal scroll): 0 tiles (yields to edges + SAT).
    // - 1 pending edge: 4 tiles when no other VBlank writer shares the blank (finishes a 16x16 hero frame in 1 VBlank),
    //   or 2 tiles when Tilemap.Set / TileAnimation / Scene.Collect / Scene.SetTile shares the blank (leaving room for
    //   64-sprite SAT + full column edge + collectible/tile-change column redraw inside VBlank).
    // - 0 pending edges: 6 tiles when no other VBlank writer shares the blank, else 4 tiles.
    private const int TilesWithOneEdge = 4;
    private const int TilesWithOneEdgeAndSharedVBlank = 2;
    private const int TilesWithoutEdge = 6;
    private const int TilesWithSharedVBlank = 4;
    private const int MaxVisitsPerVBlank = 3;

    private readonly MasterSystemLoweringContext context;
    private readonly Portable2DMasterSystemRam ram;
    private readonly IZ80FamilyCodeBuilder builder;
    private readonly IReadOnlyList<MasterSystemPagedSpriteData> pagedAssets;
    private readonly IReadOnlyList<IReadOnlyList<FrameLocation>> framesByAsset;
    private readonly IReadOnlyDictionary<string, AssetSlotLayout> layoutBySymbol;
    private readonly Dictionary<string, int> nextSitePref = new(StringComparer.Ordinal);

    private PagedBlock State => ram.PagedSprites.Required();

    internal Portable2DMasterSystemPagedSprites(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemRam ram,
        Portable2DMasterSystemSpritePatterns patterns)
    {
        this.context = context;
        this.ram = ram;
        builder = context.Builder;
        pagedAssets = patterns.PagedAssets;
        framesByAsset = BuildChunks(pagedAssets, context.Hardware.TileBytes, context.Hardware.BankSize).FramesByAsset;

        var map = new Dictionary<string, AssetSlotLayout>(pagedAssets.Count, StringComparer.Ordinal);
        var nextSlot = 0;
        for (var i = 0; i < pagedAssets.Count; i++)
        {
            var asset = pagedAssets[i];
            var instances = asset.Plan.InstanceCount;
            if (nextSlot + instances > PagedBlock.MaxSlots)
            {
                throw new InternalCompilerError(
                    $"Master System paged sprites require {nextSlot + instances} runtime slots, exceeding the {PagedBlock.MaxSlots}-slot table.");
            }

            var orientationIndex = new Dictionary<SpriteTransform, int>(asset.Orientations.Count);
            for (var o = 0; o < asset.Orientations.Count; o++)
            {
                orientationIndex[asset.Orientations[o]] = o;
            }

            map[asset.Symbol] = new AssetSlotLayout(i, asset, nextSlot, instances, orientationIndex);
            nextSlot += instances;
        }

        layoutBySymbol = map;
        TotalSlots = nextSlot;
        HasMultiInstance = pagedAssets.Any(asset => asset.Plan.InstanceCount > 1);
    }

    /// <summary>The program has paged sprites, whose tiles the frame end uploads.</summary>
    internal bool HasAssets => pagedAssets.Count > 0;

    private int TotalSlots { get; }

    private bool HasMultiInstance { get; }

    internal bool IsPaged(string symbol) => layoutBySymbol.ContainsKey(symbol);

    private static string ChunkLabel(int assetIndex, int chunkIndex) => $"paged_sprite_{assetIndex}_chunk_{chunkIndex}";

    private static string FrameDataLabel(int assetIndex, int sliceIndex) => $"paged_sprite_{assetIndex}_data_{sliceIndex}";

    private static string FrameTableLabel(int assetIndex) => $"paged_sprite_{assetIndex}_frame_table";

    /// <summary>
    /// Adds each paged sprite's frame chunks as read-only data, at the place the Master System keeps extension data,
    /// which banks the chunks of a program larger than the fixed region.
    /// </summary>
    internal static void CollectRomData(MasterSystemRomDataContext context, Portable2DMasterSystemSpritePatterns patterns)
    {
        foreach (var chunk in BuildChunks(patterns.PagedAssets, context.TileBytes, context.BankSize).Chunks)
        {
            context.RomData.Add(new Z80FamilyRomDataBlob(chunk.Label, chunk.Bytes, chunk.Labels));
        }
    }

    /// <summary>
    /// Packs every paged asset's raw 4bpp <c>(orientation, frame)</c> tile slices into whole-frame chunks of at most
    /// one Sega mapper bank and returns both the chunks and each slice's frame-table location.
    /// </summary>
    private static Pack BuildChunks(IReadOnlyList<MasterSystemPagedSpriteData> pagedAssets, int tileBytes, int bankSize)
    {
        var chunks = new List<Chunk>();
        var framesByAsset = new List<IReadOnlyList<FrameLocation>>(pagedAssets.Count);

        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var asset = pagedAssets[p];
            var slices = asset.FrameSlices;
            var locations = new FrameLocation[slices.Count];
            var chunkBytes = new List<byte>();
            var subLabels = new Dictionary<string, int>(StringComparer.Ordinal);
            var chunkIndex = 0;

            void FlushChunk()
            {
                var label = ChunkLabel(p, chunkIndex);
                var labels = new Dictionary<string, int>(subLabels, StringComparer.Ordinal) { [label] = 0 };
                chunks.Add(new Chunk(label, chunkBytes.ToArray(), labels));
                chunkBytes.Clear();
                subLabels.Clear();
                chunkIndex++;
            }

            for (var s = 0; s < slices.Count; s++)
            {
                var slice = slices[s];
                var byteLength = slice.TileCount * tileBytes;
                if (byteLength > bankSize)
                {
                    throw new InternalCompilerError(
                        $"Master System paged sprite '{asset.Name}' frame slice {s} is {byteLength} bytes, exceeding one {bankSize}-byte bank.");
                }

                if (byteLength == 0)
                {
                    locations[s] = new FrameLocation(string.Empty, string.Empty, 0);
                    continue;
                }

                if (chunkBytes.Count > 0 && chunkBytes.Count + byteLength > bankSize)
                {
                    FlushChunk();
                }

                var chunkLabel = ChunkLabel(p, chunkIndex);
                var frameLabel = FrameDataLabel(p, s);
                subLabels[frameLabel] = chunkBytes.Count;
                chunkBytes.AddRange(asset.RawTileData.AsSpan(slice.FirstTile * tileBytes, byteLength));
                locations[s] = new FrameLocation(chunkLabel, frameLabel, slice.TileCount);
            }

            if (chunkBytes.Count > 0)
            {
                FlushChunk();
            }

            framesByAsset.Add(locations);
        }

        return new Pack(chunks, framesByAsset);
    }

    private int BankOf(string chunkLabel) =>
        context.RomData.TryGetPlacement(chunkLabel, out var bank, out _) ? bank : 0;

    /// <summary>
    /// Emits frame selection for a <see cref="SpriteResidency.Paged"/> draw: sets <c>DE</c> to the shown frame's
    /// piece block (or <see cref="Z80FamilySpritePieces.EmptyFrameLabel"/>) and sets
    /// <see cref="State.DrawTileBase"/> to the shown buffer's first VRAM tile.
    /// </summary>
    internal bool TryEmitFrame(
        SpriteDraw draw,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch)
    {
        if (!layoutBySymbol.TryGetValue(draw.SpriteId, out var info))
        {
            return false;
        }

        var flips = SpriteDrawPlan.FlipExpressions(draw).ToArray();
        var frameCount = info.Asset.FrameCount;
        string? emptyLabel = null;
        string? doneLabel = null;

        if (draw.Frame is SdkWordExpression.Constant constant)
        {
            if (constant.Value >= frameCount)
            {
                builder.LoadDe(Z80FamilySpritePieces.EmptyFrameLabel);
                return true;
            }

            if (flips.Length == 0)
            {
                var orientationIndex = OrientationIndexOf(info, draw.StaticTransform);
                builder.LoadDe(checked((ushort)((orientationIndex * frameCount) + constant.Value + 1)));
            }
            else
            {
                emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(checked((ushort)((OrientationIndexOf(info, flip) * frameCount) + constant.Value + 1))));
            }
        }
        else if (draw.Frame.IsWord(context.Expressions.IsWordStorage))
        {
            emptyLabel = builder.CreateLabel("paged_sprite_empty");
            doneLabel = builder.CreateLabel("paged_sprite_done");
            Z80FamilySpritePieces.EmitWideFrameToHl(builder, context.Expressions.EmitWordExpressionToA, draw.Frame, frameCount, emptyLabel);
            builder.PushHl();
            emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(checked((ushort)((OrientationIndexOf(info, flip) * frameCount) + 1))));
            builder.PopHl();
            builder.AddHlDe();
            builder.Emit(0xEB); // EX DE,HL
        }
        else
        {
            context.Expressions.EmitByteExpressionToA(draw.Frame.LowByte);
            if (frameCount <= byte.MaxValue)
            {
                emptyLabel = builder.CreateLabel("paged_sprite_empty");
                doneLabel = builder.CreateLabel("paged_sprite_done");
                builder.CompareImmediate(frameCount);
                builder.JumpAbsolute(0xD2, emptyLabel); // JP NC, empty
            }

            if (flips.Length == 0)
            {
                var orientationIndex = OrientationIndexOf(info, draw.StaticTransform);
                builder.LoadLFromA();
                builder.LoadHImmediate(0);
                builder.LoadDe(checked((ushort)((orientationIndex * frameCount) + 1)));
                builder.AddHlDe();
                builder.Emit(0xEB); // EX DE,HL
            }
            else
            {
                builder.StoreA(State.SelectScratch);
                emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(checked((ushort)((OrientationIndexOf(info, flip) * frameCount) + 1))));
                builder.LoadA(State.SelectScratch);
                builder.LoadLFromA();
                builder.LoadHImmediate(0);
                builder.AddHlDe();
                builder.Emit(0xEB); // EX DE,HL
            }
        }

        // DE = requested 1-based frameId (1..O*F). Choose runtime slot index in A.
        if (info.InstanceCount == 1)
        {
            builder.LoadAImmediate(info.BaseSlot);
        }
        else
        {
            var sitePref = nextSitePref.GetValueOrDefault(info.Asset.Symbol);
            nextSitePref[info.Asset.Symbol] = (sitePref + (draw.Band?.Count ?? 1)) % info.InstanceCount;
            if (draw.Band is { } band)
            {
                context.Expressions.PushTemporaryDe();
                context.Expressions.EmitByteExpressionToA(band.Owner ?? band.Index);
                if (band.Start != 0)
                {
                    builder.SubtractAImmediate(band.Start);
                }

                if (sitePref != 0)
                {
                    builder.AddAImmediate(sitePref);
                }

                context.Expressions.PopTemporaryDe();
            }
            else
            {
                builder.LoadAImmediate(sitePref);
            }

            builder.Emit(0x06, checked((byte)info.BaseSlot));      // LD B, baseSlot
            builder.Emit(0x0E, checked((byte)info.InstanceCount)); // LD C, instanceCount
            builder.JumpAbsolute(0xCD, ClaimSlotLabel);            // CALL paged_sprite_claim_slot (preserves DE)
        }

        builder.JumpAbsolute(0xCD, SelectLabel); // CALL paged_sprite_select

        if (emptyLabel is not null)
        {
            builder.JumpAbsolute(doneLabel!);
            builder.Label(emptyLabel);
            builder.LoadDe(Z80FamilySpritePieces.EmptyFrameLabel);
            builder.Label(doneLabel!);
        }

        return true;
    }

    /// <summary>Resets <see cref="State.DrawTileBase"/> to 0 after a paged sprite draw so static draws read 0.</summary>
    internal void EmitAfterDraw(SpriteDraw draw)
    {
        if (IsPaged(draw.SpriteId))
        {
            builder.XorA();
            builder.StoreA(State.DrawTileBase);
        }
    }

    /// <summary>The claims the sprites period's end clears, when a paged asset has several instances.</summary>
    internal Action? ClearClaims => HasMultiInstance ? EmitClearClaims : null;

    /// <summary>
    /// Clears all runtime slot <c>ClaimFlag</c> bytes at the end of a sprites period (<see cref="Z80FamilySpriteTable.PeriodEndLabel"/>)
    /// when any paged asset uses multiple concurrent instances.
    /// </summary>
    private void EmitClearClaims()
    {
        if (!HasMultiInstance)
        {
            return;
        }

        var loop = "paged_sprite_clear_claims";
        builder.LoadHl(State.SlotAddress(0, PagedBlock.ClaimFlagOffset));
        builder.LoadDe((ushort)PagedBlock.BytesPerSlot);
        builder.Emit(0x06, checked((byte)TotalSlots)); // LD B, totalSlots
        builder.XorA();
        builder.Label(loop);
        builder.StoreAToHl();
        builder.AddHlDe();
        builder.DecrementBJumpIfNotZero(loop);
    }

    /// <summary>Emits fixed-region routines, unrolled tile copy helper, slot descriptors, and per-frame lookup tables.</summary>
    internal void EmitRoutinesAndTables()
    {
        if (!HasAssets)
        {
            return;
        }

        EmitLookupFrameRoutine();
        if (HasMultiInstance)
        {
            EmitClaimSlotRoutine();
        }

        EmitSelectRoutine();
        EmitStreamTileRoutine();
        EmitTables();
    }

    /// <summary>
    /// Emits the VBlank tile upload routine inline at the head of the sprite frame end
    /// before SAT publication: uploads contiguous tiles via <see cref="StreamTileLabel"/> within the VBlank budget,
    /// yielding completely when two or more camera/scene-row edges are pending.
    /// </summary>
    internal void EmitVBlankUpload(
        IReadOnlyList<ushort> pendingEdges,
        bool hasSharedVBlankWork)
    {
        if (!HasAssets)
        {
            return;
        }

        var usesBankedPagedData = framesByAsset.Any(frames =>
            frames.Any(frame => frame.TileCount > 0 && context.Hardware.IsDataBanked(frame.ChunkLabel)));

        var done = $"{UploadLabel}_done";
        var finish = $"{UploadLabel}_finish";
        var budgetSet = $"{UploadLabel}_budget_set";
        var nextSlot = $"{UploadLabel}_next_slot";
        var destReady = $"{UploadLabel}_dest_ready";
        var haveCursor = $"{UploadLabel}_have_cursor";
        var useRemain = $"{UploadLabel}_use_remain";
        var copyLoop = $"{UploadLabel}_copy_loop";
        var commitSlot = $"{UploadLabel}_commit_slot";

        builder.XorA();
        builder.StoreA(State.Uploaded);
        builder.LoadA(State.CursorRemain);
        builder.LoadHl(State.QueueCount);
        builder.OrAFromHl();
        builder.JumpAbsolute(0xCA, done); // JP Z: idle fast path (~26 T)

        var edgeSources = pendingEdges.Count;
        var tilesOneEdge = hasSharedVBlankWork ? TilesWithOneEdgeAndSharedVBlank : TilesWithOneEdge;
        var tilesNoEdge = hasSharedVBlankWork ? TilesWithSharedVBlank : TilesWithoutEdge;
        if (edgeSources == 0)
        {
            builder.LoadAImmediate(tilesNoEdge);
        }
        else
        {
            builder.Emit(0x06, 0x00); // LD B, 0
            foreach (var pending in pendingEdges)
            {
                EmitCountEdgeToB(pending);
            }

            builder.LoadAFromB();
            if (edgeSources >= 2)
            {
                builder.CompareImmediate(2);
                builder.JumpAbsolute(0xD2, done); // JP NC, done: >= 2 pending edges -> yield
            }

            builder.OrAFromA();
            builder.LoadAImmediate(tilesOneEdge);
            builder.JumpRelative(0x20, budgetSet); // JR NZ: 1 pending edge -> 4 tiles (or 2 with shared VBlank work)
            builder.LoadAImmediate(tilesNoEdge);
            builder.Label(budgetSet);
        }

        builder.StoreA(State.UploadBudget);
        builder.LoadAImmediate(MaxVisitsPerVBlank);
        builder.StoreA(State.UploadVisits);

        builder.Label(nextSlot);
        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.JumpRelative(0x20, haveCursor); // JR NZ: resume in-flight cursor

        // Pop next waiting slot from the FIFO ring queue.
        builder.LoadA(State.QueueCount);
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, finish); // JP Z, finish
        builder.LoadA(State.QueueHead);
        builder.LoadLFromA();
        builder.LoadHImmediate(State.QueuePage);
        builder.Emit(0x46); // LD B, (HL) = slotIndex
        builder.IncrementA();
        builder.AndImmediate(PagedBlock.QueueEntries - 1);
        builder.StoreA(State.QueueHead);
        builder.LoadHl(State.QueueCount);
        builder.Emit(0x35); // DEC (HL)
        builder.LoadAFromB();
        builder.StoreA(State.CursorSlot);

        // Read LoadingFrame and ShownBufferBit from Slots[slotIndex].
        EmitSlotAddressFromA();
        builder.LoadAFromL();
        builder.OrImmediate(PagedBlock.LoadingFrameLoOffset);
        builder.LoadLFromA();
        builder.LoadEFromHl();
        builder.Emit(0x2C); // INC L (+5 LoadingHi)
        builder.LoadDFromHl();
        builder.Emit(0x2C); // INC L (+6 ShownBufferBit)
        builder.LoadAFromD();
        builder.Emit(0xB3); // OR E
        builder.JumpRelative(0x28, nextSlot); // JR Z: defensive skip if nothing loading
        builder.LoadAFromHl();                // ShownBufferBit (0 or 1)
        builder.PushAf();
        builder.LoadA(State.CursorSlot);
        builder.JumpAbsolute(0xCD, LookupFrameLabel); // HL = &entry[LoadingFrame - 1], B = buffer0Tile, C = slotTiles
        builder.PopAf();
        builder.OrAFromA();
        builder.LoadAFromB();                 // buffer0Tile
        builder.JumpRelative(0x20, destReady); // JR NZ: ShownBuf == 1 -> upload into buffer 0
        builder.Emit(0x81);                   // ADD A, C: ShownBuf == 0 -> upload into buffer 1

        builder.Label(destReady);
        // Convert VRAM tile index A (0..191) to VDP VRAM write command word 0x6000 + A * 32.
        builder.Emit(0x0F, 0x0F, 0x0F); // RRCA x3
        builder.LoadCFromA();
        builder.AndImmediate(0xE0);
        builder.StoreA(State.CursorVramLo);
        builder.LoadAFromC();
        builder.AndImmediate(0x1F);
        builder.OrImmediate(context.Hardware.VramWriteCommand(context.Hardware.SpritePatternsVramAddress) >> 8);
        builder.StoreA(State.CursorVramHi);

        // Load entry: +0 bank, +1 srcLo, +2 srcHi, +3 tileCount.
        builder.LoadAFromHl();
        builder.StoreA(State.CursorBank);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.StoreA(State.CursorSrcLo);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.StoreA(State.CursorSrcHi);
        builder.IncrementHl();
        builder.LoadAFromHl();
        builder.StoreA(State.CursorRemain);
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, commitSlot); // JP Z: 0-tile frame commits immediately

        builder.Label(haveCursor);
        // count = min(CursorRemain, UploadBudget)
        builder.LoadA(State.UploadBudget);
        builder.LoadBFromA();
        builder.LoadA(State.CursorRemain);
        builder.CompareB();
        builder.JumpRelative(0x38, useRemain); // JR C: remain < budget
        builder.LoadAFromB();

        builder.Label(useRemain);
        builder.LoadDFromA(); // D = tile loop counter (1..6)
        builder.LoadEFromA(); // E = tiles copied (preserved across sprite_stream_tile)
        builder.LoadAFromB();
        builder.Emit(0x92);   // SUB D
        builder.StoreA(State.UploadBudget);
        builder.LoadA(State.CursorRemain);
        builder.Emit(0x92);   // SUB D
        builder.StoreA(State.CursorRemain);
        builder.LoadAImmediate(1);
        builder.StoreA(State.Uploaded);

        // Set VDP VRAM write address once for the contiguous tile run.
        builder.LoadA(State.CursorVramLo);
        context.Hardware.EmitVdpControlByteFromA();
        builder.LoadA(State.CursorVramHi);
        context.Hardware.EmitVdpControlByteFromA();

        if (usesBankedPagedData)
        {
            builder.LoadA(State.CursorBank);
            context.Hardware.EmitSelectSlot2BankFromA();
        }

        builder.LoadHlAbsolute(State.CursorSrcLo);
        context.Hardware.EmitLoadVdpDataPortToC();
        builder.Label(copyLoop);
        builder.JumpAbsolute(0xCD, StreamTileLabel); // CALL sprite_stream_tile: 32x OUTI, HL += 32, preserves C, D, E
        builder.Emit(0x15);                          // DEC D
        builder.JumpRelative(0x20, copyLoop);        // JR NZ

        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.JumpRelative(0x28, commitSlot); // JR Z: frame finished

        // Paused mid-frame: save advanced source pointer and advance CursorVram by E * 32 (E in 1..6 => 32..192).
        builder.StoreHlAbsolute(State.CursorSrcLo);
        builder.LoadAFromE();
        builder.Emit(0x0F, 0x0F, 0x0F); // RRCA x3 => E * 32
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHlAbsolute(State.CursorVramLo);
        builder.AddHlDe();
        builder.StoreHlAbsolute(State.CursorVramLo);
        builder.JumpAbsolute(finish);

        builder.Label(commitSlot);
        // Atomically promote LoadingFrame -> ShownFrame, preserve old ShownFrame in OtherFrame, clear LoadingFrame, flip ShownBufferBit.
        builder.LoadA(State.CursorSlot);
        EmitSlotAddressFromA();
        builder.Emit(0x4E); // LD C, (HL) = old ShownLo
        builder.Emit(0x2C); // INC L (+1)
        builder.Emit(0x46); // LD B, (HL) = old ShownHi
        builder.Emit(0x2C); // +2
        builder.Emit(0x2C); // +3
        builder.Emit(0x2C); // +4 LoadingLo
        builder.LoadEFromHl();
        builder.Emit(0x36, 0x00); // LoadingLo = 0
        builder.Emit(0x2C);       // +5 LoadingHi
        builder.LoadDFromHl();
        builder.Emit(0x36, 0x00); // LoadingHi = 0
        builder.Emit(0x2C);       // +6 ShownBufferBit
        builder.LoadAFromHl();
        builder.XorImmediate(1);
        builder.StoreAToHl();
        builder.LoadAFromL();
        builder.AndImmediate(0xF8);
        builder.LoadLFromA();     // +0 ShownLo
        builder.Emit(0x73);       // LD (HL), E = new ShownLo
        builder.Emit(0x2C);       // +1 ShownHi
        builder.Emit(0x72);       // LD (HL), D = new ShownHi
        builder.Emit(0x2C);       // +2 OtherLo
        builder.Emit(0x71);       // LD (HL), C = old ShownLo
        builder.Emit(0x2C);       // +3 OtherHi
        builder.Emit(0x70);       // LD (HL), B = old ShownHi

        // Continue draining next queued slot if budget and visit count remain.
        builder.LoadA(State.UploadBudget);
        builder.OrAFromA();
        builder.JumpRelative(0x28, finish); // JR Z
        builder.LoadA(State.QueueCount);
        builder.OrAFromA();
        builder.JumpRelative(0x28, finish); // JR Z
        builder.LoadHl(State.UploadVisits);
        builder.Emit(0x35);                 // DEC (HL)
        builder.JumpAbsolute(0xC2, nextSlot); // JP NZ, nextSlot

        builder.Label(finish);
        if (usesBankedPagedData)
        {
            context.Hardware.EmitRestoreFlowBank();
        }

        builder.Label(done);
    }

    // Input:  A = slotIndex (0..63), DE = 1-based frameId (1..1024)
    // Output: HL = &frameTable[frameId - 1], B = buffer0Tile, C = slotTiles
    // Clobbers: A, DE.
    private void EmitLookupFrameRoutine()
    {
        builder.Label(LookupFrameLabel);
        builder.PushDe(); // save frameId
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.Emit(0x29); // ADD HL, HL (*2)
        builder.Emit(0x29); // ADD HL, HL (*4)
        builder.LoadDe(SlotDescriptorsLabel);
        builder.AddHlDe();
        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl(); // DE = frameTable
        builder.IncrementHl();
        builder.Emit(0x46);    // LD B, (HL) = buffer0Tile
        builder.IncrementHl();
        builder.Emit(0x4E);    // LD C, (HL) = slotTiles
        builder.PopHl();       // HL = frameId
        builder.DecrementHl(); // HL = frameId - 1
        builder.PushDe();      // save frameTable
        builder.Emit(0x29);    // ADD HL, HL (*2)
        builder.Emit(0x54);    // LD D, H
        builder.Emit(0x5D);    // LD E, L (*2)
        builder.Emit(0x29);    // ADD HL, HL (*4)
        builder.AddHlDe();     // (*6)
        builder.PopDe();       // DE = frameTable
        builder.AddHlDe();     // HL = &frameTable[frameId - 1]
        builder.Emit(0xC9);    // RET
    }

    // Input:  A = preferredOffset (0..255), B = baseSlot (0..63), C = instanceCount (2..64)
    // Output: A = claimed slotIndex in [B, B + C)
    // Preserves: DE (frameId).
    private void EmitClaimSlotRoutine()
    {
        var tryPref = $"{ClaimSlotLabel}_try_pref";
        var scan = $"{ClaimSlotLabel}_scan";
        var scanLoop = $"{ClaimSlotLabel}_scan_loop";
        var found = $"{ClaimSlotLabel}_found";

        builder.Label(ClaimSlotLabel);
        builder.Emit(0xB9); // CP C
        builder.JumpRelative(0x38, tryPref); // JR C: pref < instanceCount
        builder.XorA();
        builder.Label(tryPref);
        builder.Emit(0x80); // ADD A, B
        builder.StoreA(State.SelectScratch);
        EmitSlotAddressFromA();
        builder.LoadAFromL();
        builder.OrImmediate(PagedBlock.ClaimFlagOffset);
        builder.LoadLFromA();
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x20, scan); // JR NZ: already claimed this period
        builder.Emit(0x36, 0x01);         // LD (HL), 1
        builder.LoadA(State.SelectScratch);
        builder.Emit(0xC9);               // RET

        builder.Label(scan);
        builder.LoadAFromB();
        EmitSlotAddressFromA();
        builder.LoadAFromL();
        builder.OrImmediate(PagedBlock.ClaimFlagOffset);
        builder.LoadLFromA();
        builder.PushDe(); // preserve frameId
        builder.LoadDe((ushort)PagedBlock.BytesPerSlot);
        builder.Label(scanLoop);
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x28, found); // JR Z: free slot found
        builder.AddHlDe();
        builder.Emit(0x04);                // INC B
        builder.Emit(0x0D);                // DEC C
        builder.JumpRelative(0x20, scanLoop); // JR NZ
        builder.Emit(0x05);                // DEC B (defensive fallback)
        builder.PopDe();
        builder.LoadAFromB();
        builder.Emit(0xC9);                // RET

        builder.Label(found);
        builder.Emit(0x36, 0x01); // LD (HL), 1
        builder.PopDe();
        builder.LoadAFromB();
        builder.Emit(0xC9);       // RET
    }

    // Input:  A = slotIndex (0..63), DE = requested 1-based frameId (1..1024)
    // Output: DE = piece block pointer (or EmptyFrameLabel), DrawTileBase set when non-empty.
    private void EmitSelectRoutine()
    {
        var differs = $"{SelectLabel}_differs";
        var checkLoadingFrom3 = $"{SelectLabel}_check_load3";
        var checkLoading = $"{SelectLabel}_check_load";
        var readShownFrom5 = $"{SelectLabel}_read_shown5";
        var readShownFrom0 = $"{SelectLabel}_read_shown0";
        var showShown = $"{SelectLabel}_show_shown";
        var baseReady = $"{SelectLabel}_base_ready";
        var returnEmpty = $"{SelectLabel}_empty";

        builder.Label(SelectLabel);
        builder.StoreA(State.SelectScratch);
        EmitSlotAddressFromA(); // HL = &Slots[slotIndex] (+0 ShownLo)
        builder.LoadAFromHl();
        builder.Emit(0xBB); // CP E
        builder.JumpRelative(0x20, differs); // JR NZ
        builder.Emit(0x2C); // INC L (+1 ShownHi)
        builder.LoadAFromHl();
        builder.Emit(0x2D); // DEC L (+0 ShownLo)
        builder.Emit(0xBA); // CP D
        builder.JumpAbsolute(0xCA, showShown); // JP Z: fast path hit

        builder.Label(differs);
        // Empty frame (0 tiles): draw nothing and disturb neither buffers nor any in-flight load.
        builder.PushHl();
        builder.PushDe();
        builder.LoadA(State.SelectScratch);
        builder.JumpAbsolute(0xCD, LookupFrameLabel);
        builder.IncrementHl();
        builder.IncrementHl();
        builder.IncrementHl(); // +3 tileCount
        builder.LoadAFromHl();
        builder.PopDe();
        builder.PopHl();
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, returnEmpty); // JP Z: empty frame

        // Check OtherFrame (+2/+3) for 0-write ping-pong reuse.
        builder.Emit(0x2C); // +1
        builder.Emit(0x2C); // +2 OtherLo
        builder.LoadAFromHl();
        builder.Emit(0xBB); // CP E
        builder.JumpRelative(0x20, checkLoading); // JR NZ
        builder.Emit(0x2C); // +3 OtherHi
        builder.LoadAFromHl();
        builder.Emit(0xBA); // CP D
        builder.JumpRelative(0x20, checkLoadingFrom3); // JR NZ

        // Ping-pong hit: swap ShownFrame <-> OtherFrame and flip ShownBufferBit.
        builder.Emit(0x2D); // +2
        builder.Emit(0x2D); // +1
        builder.Emit(0x2D); // +0 ShownLo
        builder.Emit(0x4E); // LD C, (HL) = old ShownLo
        builder.Emit(0x73); // LD (HL), E
        builder.Emit(0x2C); // +1 ShownHi
        builder.Emit(0x46); // LD B, (HL) = old ShownHi
        builder.Emit(0x72); // LD (HL), D
        builder.Emit(0x2C); // +2 OtherLo
        builder.Emit(0x71); // LD (HL), C
        builder.Emit(0x2C); // +3 OtherHi
        builder.Emit(0x70); // LD (HL), B
        builder.Emit(0x2C); // +4
        builder.Emit(0x2C); // +5
        builder.Emit(0x2C); // +6 ShownBufferBit
        builder.LoadAFromHl();
        builder.XorImmediate(1);
        builder.StoreAToHl();
        builder.LoadAFromL();
        builder.AndImmediate(0xF8);
        builder.LoadLFromA(); // +0
        builder.JumpRelative(0x18, showShown); // JR

        builder.Label(checkLoadingFrom3);
        builder.Emit(0x2D); // +2 OtherLo
        builder.Label(checkLoading);
        builder.Emit(0x2C); // +3
        builder.Emit(0x2C); // +4 LoadingLo
        builder.LoadAFromHl();
        builder.Emit(0x2C); // +5 LoadingHi
        builder.OrAFromHl();
        builder.JumpRelative(0x20, readShownFrom5); // JR NZ: in-flight load finishes first

        // Queue new load into inactive buffer: LoadingFrame = DE, OtherFrame = 0, push slotIndex onto FIFO queue.
        builder.Emit(0x72); // +5 LoadingHi = D
        builder.Emit(0x2D); // +4 LoadingLo
        builder.Emit(0x73); // +4 LoadingLo = E
        builder.Emit(0x2D); // +3 OtherHi
        builder.XorA();
        builder.StoreAToHl(); // OtherHi = 0
        builder.Emit(0x2D); // +2 OtherLo
        builder.StoreAToHl(); // OtherLo = 0
        builder.Emit(0x2D); // +1
        builder.Emit(0x2D); // +0 ShownLo
        builder.PushHl();
        builder.LoadA(State.QueueTail);
        builder.LoadLFromA();
        builder.LoadHImmediate(State.QueuePage);
        builder.LoadA(State.SelectScratch);
        builder.StoreAToHl();
        builder.LoadAFromL();
        builder.IncrementA();
        builder.AndImmediate(PagedBlock.QueueEntries - 1);
        builder.StoreA(State.QueueTail);
        builder.LoadHl(State.QueueCount);
        builder.Emit(0x34); // INC (HL)
        builder.PopHl();
        builder.JumpRelative(0x18, readShownFrom0); // JR

        builder.Label(readShownFrom5);
        builder.LoadAFromL();
        builder.AndImmediate(0xF8);
        builder.LoadLFromA(); // +0 ShownLo

        builder.Label(readShownFrom0);
        builder.LoadEFromHl();
        builder.Emit(0x2C); // +1 ShownHi
        builder.LoadDFromHl();
        builder.Emit(0x2D); // +0 ShownLo
        builder.LoadAFromD();
        builder.Emit(0xB3); // OR E
        builder.JumpRelative(0x28, returnEmpty); // JR Z: first frame still loading

        builder.Label(showShown);
        builder.LoadAFromL();
        builder.OrImmediate(PagedBlock.ShownBufferBitOffset);
        builder.LoadLFromA();
        builder.LoadAFromHl(); // ShownBufferBit
        builder.PushAf();
        builder.LoadA(State.SelectScratch);
        builder.JumpAbsolute(0xCD, LookupFrameLabel); // HL = &entry[ShownFrame - 1], B = buffer0Tile, C = slotTiles
        builder.PopAf();
        builder.OrAFromA();
        builder.LoadAFromB();
        builder.JumpRelative(0x28, baseReady); // JR Z: buffer 0
        builder.Emit(0x81);                    // ADD A, C: buffer 1
        builder.Label(baseReady);
        builder.StoreA(State.DrawTileBase);
        builder.LoadDe(4);
        builder.AddHlDe();
        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl();
        builder.Emit(0xC9); // RET

        builder.Label(returnEmpty);
        builder.LoadDe(Z80FamilySpritePieces.EmptyFrameLabel);
        builder.Emit(0xC9); // RET
    }

    // HL = tile source in ROM, C = VDP data port ($BE): copies 32 bytes unrolled (512 T + CALL/RET = 539 T),
    // advancing HL by 32 and preserving C, D, E.
    private void EmitStreamTileRoutine()
    {
        builder.Label(StreamTileLabel);
        context.Hardware.EmitVdpDataTileFromHlViaC();

        builder.Emit(0xC9); // RET
    }

    private void EmitTables()
    {
        // 4 bytes per runtime slot: [frameTableLo, frameTableHi, buffer0Tile, slotTiles].
        builder.Label(SlotDescriptorsLabel);
        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var asset = pagedAssets[p];
            var plan = asset.Plan;
            var frameTable = FrameTableLabel(p);
            for (var instance = 0; instance < plan.InstanceCount; instance++)
            {
                var buffer0Tile = plan.BufferFirstTile + (instance * 2 * plan.SlotTiles);
                builder.EmitLabelLowByte(frameTable);
                builder.EmitLabelHighByte(frameTable);
                builder.Emit(checked((byte)buffer0Tile), checked((byte)plan.SlotTiles));
            }
        }

        // 6 bytes per (orientation, frame) slice: [bank, srcLo, srcHi, tileCount, piecePtrLo, piecePtrHi].
        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var asset = pagedAssets[p];
            var locations = framesByAsset[p];
            builder.Label(FrameTableLabel(p));
            var sliceIndex = 0;
            for (var o = 0; o < asset.Orientations.Count; o++)
            {
                var orientation = asset.Orientations[o];
                for (var f = 0; f < asset.FrameCount; f++)
                {
                    var loc = locations[sliceIndex++];
                    var pieceLabel = Z80FamilySpritePieces.FrameLabel(asset.Symbol, orientation, f);
                    if (loc.TileCount == 0)
                    {
                        builder.Emit(0x00, 0x00, 0x00, 0x00);
                    }
                    else
                    {
                        var bank = BankOf(loc.ChunkLabel);
                        builder.Emit(checked((byte)bank));
                        builder.EmitLabelLowByte(loc.FrameLabel);
                        builder.EmitLabelHighByte(loc.FrameLabel);
                        builder.Emit(checked((byte)loc.TileCount));
                    }

                    builder.EmitLabelLowByte(pieceLabel);
                    builder.EmitLabelHighByte(pieceLabel);
                }
            }
        }
    }

    // Input: A = slotIndex (0..63). Output: HL = the slot's record, slotIndex * 8 above the page-aligned records. Clobbers A.
    private void EmitSlotAddressFromA()
    {
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.Emit(0x29); // ADD HL, HL (*2)
        builder.Emit(0x29); // ADD HL, HL (*4)
        builder.Emit(0x29); // ADD HL, HL (*8)
        builder.LoadAFromH();
        builder.AddAImmediate(State.SlotsPage);
        builder.LoadHFromA();
    }

    private void EmitCountEdgeToB(ushort flagAddress)
    {
        var skip = builder.CreateLabel("paged_upload_no_edge");
        builder.LoadA(flagAddress);
        builder.OrAFromA();
        builder.JumpRelative(0x28, skip); // JR Z
        builder.Emit(0x04);               // INC B
        builder.Label(skip);
    }

    private static int OrientationIndexOf(AssetSlotLayout info, SpriteTransform flip) =>
        info.OrientationIndex.TryGetValue(flip, out var index)
            ? index
            : throw new InternalCompilerError(
                $"Master System paged sprite '{info.Asset.Name}' has no compiled orientation '{flip}'.");

    private sealed record AssetSlotLayout(
        int AssetIndex,
        MasterSystemPagedSpriteData Asset,
        int BaseSlot,
        int InstanceCount,
        IReadOnlyDictionary<SpriteTransform, int> OrientationIndex);

    private sealed record Chunk(string Label, byte[] Bytes, IReadOnlyDictionary<string, int> Labels);

    private readonly record struct FrameLocation(string ChunkLabel, string FrameLabel, int TileCount);

    private sealed record Pack(IReadOnlyList<Chunk> Chunks, IReadOnlyList<IReadOnlyList<FrameLocation>> FramesByAsset);
}
