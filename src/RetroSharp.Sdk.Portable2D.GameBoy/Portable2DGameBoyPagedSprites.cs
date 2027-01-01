namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;
using Slot = RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyRam.PagedSpritesBlock;

/// <summary>
/// Portable2D's paged sprites on the Game Boy (#4586, #4906): a paged sprite keeps only two frames of tiles in VRAM, a
/// double buffer whose off-screen half the last vertical-blank job fills from ROM while the shown half stays on screen.
/// The draw selects the shown frame; the fixed-bank routines keep each instance's slot state, arm the copy cursor and run
/// the job; the frames' tiles are read-only chunks of at most one 16 KiB bank.
/// </summary>
internal sealed class Portable2DGameBoyPagedSprites(GameBoyLoweringContext context, Portable2DGameBoyRam ram)
{
    internal const string JobLabel = "paged_sprite_job";
    internal const string UploadLabel = "paged_sprite_upload";
    private const string SelectLabel = "paged_sprite_select";
    private const string ArmCursorLabel = "paged_sprite_arm_cursor";
    private const string CommitHlLabel = "paged_sprite_commit_hl";
    private const string BufferLabel = "paged_sprite_buffer";
    private const string DescriptorsLabel = "paged_sprite_descriptors";
    private const int BankSize = 16 * 1024;

    // Measured DMG T-cycles from paged_sprite_upload entry (OR A; RET Z after LY room read) to first VRAM write,
    // per 8x8 tile (16 bytes unrolled via IGameBoyHardwarePrimitives.EmitCopyTileFromDe), and from a tile's
    // first VRAM write to its last. Bounded by GameBoyVBlankPriceTests.
    internal const int BankedSetupTCycles = 224;
    internal const int InlineSetupTCycles = 152;
    internal const int LastWriteTCycles = 360;
    internal const int TileTCycles = 400;

    internal static int JobSetupTCycles(bool banked) =>
        (banked ? BankedSetupTCycles : InlineSetupTCycles)
        + LastWriteTCycles
        - TileTCycles;

    internal static string ChunkLabel(int pagedIndex, int chunkIndex) => $"paged_sprite_{pagedIndex}_chunk_{chunkIndex}";

    private static string FrameLabel(int pagedIndex, int frameIndex) => $"paged_sprite_{pagedIndex}_frame_{frameIndex}";

    private static string FrameTableLabel(int assetIndex) => $"paged_sprite_{assetIndex}_frame_table";

    private GameBoySpriteDrawBridge Bridge => context.Video.Sprites;

    private IZ80FamilyCodeBuilder Builder => context.Builder;

    private Portable2DGameBoySpritePatterns Patterns => Portable2DGameBoySpritePatterns.Of(Bridge.Patterns);

    private Portable2DGameBoyRam.PagedSpritesBlock State => ram.PagedSprites.Required();

    private Portable2DGameBoyRam.SpriteTableBlock Table => ram.SpriteTable.Required();

    /// <summary>The program has paged sprites, whose tiles the last vertical-blank job copies.</summary>
    internal bool HasAssets => Patterns.PagedAssets.Count > 0;

    /// <summary>
    /// Adds each paged sprite's frame chunks as read-only data, at the place the Game Boy keeps extension data, and
    /// asks for banked read-only data, since the vertical-blank job selects the chunks' banks.
    /// </summary>
    internal static void CollectRomData(GameBoyRomDataContext context)
    {
        var patterns = Portable2DGameBoySpritePatterns.Of(context.ObjectPatterns);
        if (patterns.PagedAssets.Count == 0)
        {
            return;
        }

        context.BankReadOnlyData();
        foreach (var chunk in BuildChunks(patterns.PagedAssets, patterns.Assets).Chunks)
        {
            context.RomData.Add(new Z80FamilyRomDataBlob(chunk.Label, chunk.Bytes, chunk.Labels) { Owner = chunk.Owner });
        }
    }

    /// <summary>
    /// Last job of ADR 0017's vertical-blank order: resumes copying queued paged sprite tiles into the off-screen
    /// double buffer within the remaining VBlank room measured from a fresh LY read (#4586).
    /// </summary>
    internal void EmitJobCall() => Builder.Call(JobLabel);

    private readonly Dictionary<string, int> nextPreference = new(StringComparer.Ordinal);

    private bool HasSharedSlots => Patterns.PagedSlotCount > Patterns.PagedAssets.Count;

    internal Action? ClearClaims => HasSharedSlots ? () =>
    {
        Builder.XorA();
        Builder.StoreA(State.Claims);
    } : null;

    // The piece lists describe instance zero. Only the tile number changes for another instance.
    internal void EmitTileOffset()
    {
        if (!HasSharedSlots) return;
        Builder.StoreAToHl();
        Builder.LoadA(State.DrawTileOffset);
        Builder.AddAFromHl();
    }

    internal void EmitAfterDraw(SpriteDraw draw)
    {
        var index = AssetIndex(draw.SpriteId);
        if (index >= 0 && Patterns.PagedAssets[index].InstanceCount > 1)
        {
            Builder.XorA();
            Builder.StoreA(State.DrawTileOffset);
        }
    }

    internal bool TryEmitFrame(
        SpriteDraw draw,
        Z80FamilySprite sprite,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch,
        Func<Z80FamilySprite, SpriteTransform, string> frameTableLabel,
        Z80FamilySpritePieces pieces)
    {
        var assetIndex = AssetIndex(draw.SpriteId);
        if (assetIndex < 0)
        {
            return false;
        }

        var builder = Builder;
        var compiled = Patterns.Assets[draw.SpriteId];
        var empty = builder.CreateLabel("paged_sprite_empty");
        var done = builder.CreateLabel("paged_sprite_done");

        Z80FamilySpritePieces.EmitFrameToHl(
            builder, context.Expressions.EmitWordExpressionToA, draw.Frame, draw.Frame.IsWord(context.Expressions.IsWordStorage), compiled.FrameCount, empty);
        builder.Emit(0x44, 0x4D); // LD B,H; LD C,L
        var asset = Patterns.PagedAssets[assetIndex];
        var firstSlot = Patterns.PagedAssets.Take(assetIndex).Sum(a => a.InstanceCount);
        if (asset.InstanceCount == 1)
        {
            builder.LoadAImmediate(checked((byte)firstSlot));
            builder.LoadHl(State.SlotAddress(firstSlot));
        }
        else
        {
            EmitClaim(draw, asset, firstSlot);
        }
        builder.Call(SelectLabel);                              // CALL paged_sprite_select (preserves DE)
        builder.JumpAbsolute(0xDA, empty);                      // JP C, empty

        var flips = SpriteDrawPlan.FlipExpressions(draw).ToArray();
        if (compiled.SharesPlaces)
        {
            builder.Emit(0x69); // LD L, C: ShownBufferBit (0 or 1)
            builder.LoadHImmediate(0);
        }
        else if (asset.InstanceCount > 1)
        {
            // C is the selected buffer. Consume it before evaluating a dynamic flip.
            var first = builder.CreateLabel("paged_sprite_first_buffer");
            builder.LoadAFromC();
            builder.OrAFromA();
            builder.JumpRelative(0x28, first);
            builder.LoadDe(checked((ushort)compiled.FrameCount));
            builder.AddHlDe();
            builder.Label(first);
        }

        if (flips.Length != 0) builder.PushHl();
        emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(frameTableLabel(sprite, flip)));
        if (flips.Length != 0) builder.PopHl();
        builder.Emit(0x29); // ADD HL, HL
        builder.AddHlDe();
        if (!compiled.SharesPlaces && asset.InstanceCount == 1)
        {
            var buf0 = builder.CreateLabel("paged_sprite_fl_buf0");
            builder.LoadA(State.SlotAddress(firstSlot, Slot.ShownBufferBitOffset));
            builder.OrAFromA();
            builder.JumpRelative(0x28, buf0); // JR Z, buf0
            builder.LoadDe(checked((ushort)(compiled.FrameCount * 2)));
            builder.AddHlDe();
            builder.Label(buf0);
        }

        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl();
        builder.JumpAbsolute(done);
        builder.Label(empty);
        pieces.LoadFrame(Z80FamilySpritePieces.EmptyFrameLabel);
        builder.Label(done);
        return true;
    }

    /// <summary>
    /// Emits fixed-bank paged sprite state selection, cursor arming, VBlank tile copy job, and per-frame ROM lookup
    /// tables (#4586). Must run in fixed bank 0 because the VBlank copy switches MBC1 banks.
    /// </summary>
    internal void EmitRoutines()
    {
        var pagedAssets = Patterns.PagedAssets;
        var framesByAsset = BuildChunks(pagedAssets, Patterns.Assets).FramesByAsset;
        var usesBankedData = framesByAsset.Any(frames => frames.Any(frame => IsBanked(frame.ChunkLabel, out _, out _)));
        var maxSlotTiles = Math.Min(byte.MaxValue, pagedAssets.Max(asset => asset.SlotTiles));

        EmitSelectRoutine();
        EmitCommitHlRoutine();
        EmitArmCursorRoutine();
        EmitClaimRoutines();
        EmitVBlankJob(Patterns.PagedSlotCount, usesBankedData, maxSlotTiles);
        EmitTables(pagedAssets, framesByAsset);
    }

    private static string ClaimLabel(int slot) => $"paged_sprite_claim_{slot}";

    // As on SMS, give each site a stable preference even when another draw is skipped.
    // Repeated calls to one site fall back to another unclaimed slot in this asset's range.
    private void EmitClaim(SpriteDraw draw, PlannedPagedSpriteAsset asset, int firstSlot)
    {
        var preferred = nextPreference.GetValueOrDefault(asset.Symbol);
        nextPreference[asset.Symbol] = (preferred + (draw.Band?.Count ?? 1)) % asset.InstanceCount;
        if (draw.Band is { } band)
        {
            Builder.PushBc();
            context.Expressions.PushTemporaryDe();
            context.Expressions.EmitByteExpressionToA(band.Owner ?? band.Index);
            context.Expressions.PopTemporaryDe();
            Builder.PopBc();
            if (band.Start != 0) Builder.SubtractAImmediate(band.Start);
            if (preferred != 0) Builder.AddAImmediate(preferred);
        }
        else
        {
            Builder.LoadAImmediate(preferred);
        }
        Builder.Call(ClaimLabel(firstSlot));
    }

    private void EmitClaimRoutines()
    {
        var first = 0;
        foreach (var asset in Patterns.PagedAssets)
        {
            if (asset.InstanceCount > 1) EmitClaimRoutine(asset, first);
            first += asset.InstanceCount;
        }
    }

    // A = preferred instance. Return A = absolute slot, HL = slot address, preserving BC and DE.
    private void EmitClaimRoutine(PlannedPagedSpriteAsset asset, int first)
    {
        var count = asset.InstanceCount;
        var labels = Enumerable.Range(0, count).Select(i => ClaimLabel(first) + "_" + i).ToArray();
        Builder.Label(ClaimLabel(first));
        Builder.LoadHFromA();
        Builder.LoadA(State.Claims);
        Builder.LoadLFromA();
        Builder.LoadAFromH();
        for (var i = 0; i < count; i++)
        {
            Builder.CompareImmediate(i);
            var next = Builder.CreateLabel("paged_sprite_next");
            Builder.JumpRelative(0x20, next);
            JumpIfFree(i);
            Builder.Label(next);
        }
        // The plan bounds the number of draws, so at least one slot is free.
        for (var i = 0; i < count - 1; i++)
        {
            JumpIfFree(i);
        }
        for (var i = count - 1; i >= 0; i--)
        {
            var slot = first + i;
            Builder.Label(labels[i]);
            Builder.Emit(0xCB, (byte)(0xC5 + 8 * slot)); // SET slot,L
            Builder.Emit(0x7D); // LD A,L
            Builder.StoreA(State.Claims);
            Builder.LoadAImmediate(checked((byte)(i * 2 * asset.SlotTiles)));
            Builder.StoreA(State.DrawTileOffset);
            Builder.LoadAImmediate(slot);
            Builder.LoadHl(State.SlotAddress(slot));
            Builder.Return();
        }

        void JumpIfFree(int i)
        {
            Builder.Emit(0xCB, (byte)(0x45 + 8 * (first + i))); // BIT slot,L
            Builder.JumpAbsolute(0xCA, labels[i]);
        }
    }

    private int AssetIndex(string symbol)
    {
        var paged = Patterns.PagedAssets;
        for (var i = 0; i < paged.Count; i++)
        {
            if (string.Equals(paged[i].Symbol, symbol, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    // A chunk the ROM layout places in a switchable bank; the others sit in the fixed bank under their own labels.
    private bool IsBanked(string chunkLabel, out int bank, out ushort address) =>
        context.RomData.TryGetPlacement(chunkLabel, out bank, out address) && bank != 0;

    // A slot (Portable2DGameBoyRam.PagedSpritesBlock) keeps its frames by buffer, so the frame it shows changes with the
    // buffer alone.
    // Input:  BC = requested frame, below the sprite's count, A = assetIndex, HL = &Slots[assetIndex]
    // Output: Carry = 1 => EmptyFrameLabel (no frame shown yet)
    //         Carry = 0 => HL = the shown frame, C = ShownBufferBit (0 or 1)
    // Preserves: DE.
    private void EmitSelectRoutine()
    {
        var builder = Builder;
        var shown = "paged_sprite_select_shown";
        var miss = "paged_sprite_select_miss";
        var none = "paged_sprite_select_none";
        var matches = "paged_sprite_buffer_matches";

        builder.Label(SelectLabel);
        builder.PushDe();
        builder.PushAf();
        builder.Emit(0x04); // INC B: the number the slot keeps
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L: DE = the slot
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Call(matches);
        builder.JumpRelative(0x28, shown); // JR Z
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.Call(matches);
        builder.JumpRelative(0x20, miss); // JR NZ
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.StoreAToHl();
        builder.JumpRelative(0x18, shown); // JR

        // A load in flight stays untouched.
        builder.Label(miss);
        EmitSlotFieldToHl(Slot.LoadingFrameOffset);
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x20, shown); // JR NZ
        builder.Emit(0x70); // LD (HL),B
        builder.DecrementHl();
        builder.Emit(0x71); // LD (HL),C
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.Call(BufferLabel);
        builder.IncrementHl();
        builder.Emit(0x36, 0x00); // LD (HL),0: the hidden buffer has no frame
        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.JumpRelative(0x20, shown); // JR NZ (another asset owns the cursor)
        builder.PopAf();
        builder.PushAf();
        builder.Call(ArmCursorLabel); // preserves DE

        builder.Label(shown);
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.LoadCFromA();
        builder.Call(BufferLabel);
        builder.LoadAFromHlIncrement();
        builder.Emit(0x66); // LD H,(HL)
        builder.LoadLFromA();
        builder.LoadAFromH();
        builder.OrAFromA(); // Carry = 0
        builder.JumpRelative(0x28, none); // JR Z
        builder.Emit(0x25); // DEC H
        builder.PopDe(); // the asset
        builder.PopDe();
        builder.Return();
        builder.Label(none);
        builder.PopDe();
        builder.PopDe();
        builder.Emit(0x37); // SCF
        builder.Return();

        // Z when the buffer A of the slot DE holds BC.
        builder.Label(matches);
        builder.Call(BufferLabel);
        builder.LoadAFromHlIncrement();
        builder.CompareC();
        builder.Emit(0xC0); // RET NZ
        builder.LoadAFromHl();
        builder.CompareB();
        builder.Return();

        // HL = the frame of the buffer A of the slot DE.
        builder.Label(BufferLabel);
        builder.AddAFromA();
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.AddHlDe();
        builder.Return();
    }

    // HL = a field of the slot DE.
    private void EmitSlotFieldToHl(int offset)
    {
        Builder.LoadHl(checked((ushort)offset));
        Builder.AddHlDe();
    }

    // Input: HL = &Slots[assetIndex]. Returns the same slot in DE after showing its hidden buffer.
    private void EmitCommitHlRoutine()
    {
        var builder = Builder;
        builder.Label(CommitHlLabel);
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        EmitSlotFieldToHl(Slot.LoadingFrameOffset);
        builder.Emit(0x46); // LD B,(HL)
        builder.Emit(0x36, 0x00); // LD (HL),0
        builder.DecrementHl();
        builder.Emit(0x4E); // LD C,(HL)
        EmitSlotFieldToHl(Slot.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.StoreAToHl();
        builder.Call(BufferLabel);
        builder.Emit(0x71); // LD (HL),C
        builder.IncrementHl();
        builder.Emit(0x70); // LD (HL),B
        builder.Return();
    }

    // Input: A = assetIndex (0..5) whose LoadingFrame != 0.
    // Populates CursorActive, CursorRemain, CursorBank, CursorSrc, CursorDest for the off-screen buffer;
    // commits 0-tile frame-local frames immediately without leaving CursorRemain nonzero.
    // Preserves: DE.
    private void EmitArmCursorRoutine()
    {
        var builder = Builder;
        var destBuf0 = "paged_sprite_arm_dest_buf0";
        var emptyFrame = "paged_sprite_arm_empty";

        builder.Label(ArmCursorLabel);
        builder.PushDe();
        builder.StoreA(State.CursorActive);
        builder.AddAFromA(); // * 2
        builder.AddAFromA(); // * 4
        builder.LoadCFromA(); // C = assetIndex * 4
        builder.AddAFromA(); // * 8
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(State.Slots);
        builder.AddHlDe(); // HL = &Slots[assetIndex]
        builder.PushHl();
        builder.LoadDe(Slot.LoadingFrameOffset - 1);
        builder.AddHlDe();
        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl(); // DE = LoadingFrame
        builder.IncrementHl();
        builder.Emit(0x46); // LD B, (HL) = ShownBufferBit
        builder.PushDe();

        // Descriptor entry: +0 framesTableLo, +1 framesTableHi, +2 bufferFirstTile, +3 slotTiles
        builder.LoadHl(DescriptorsLabel);
        builder.LoadAFromC();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl(); // DE = framesTable
        builder.IncrementHl();
        builder.LoadAFromHlIncrement(); // A = bufferFirstTile, HL = &slotTiles
        builder.Emit(0x05); // DEC B: 1 -> 0 (Z, load into buffer 0), 0 -> 0xFF (NZ, load into buffer 1)
        builder.JumpRelative(0x28, destBuf0); // JR Z, destBuf0
        builder.AddAFromHl(); // A = bufferFirstTile + slotTiles

        builder.Label(destBuf0);
        builder.Emit(0xCB, 0x37); // SWAP A
        builder.LoadCFromA();
        builder.AndImmediate(0x0F);
        builder.Emit(0xF6, 0x80); // OR $80
        builder.StoreA(State.CursorDestHigh);
        builder.LoadAFromC();
        builder.AndImmediate(0xF0);
        builder.StoreA(State.CursorDestLow);

        // Frame table entry (4 bytes): +0 bank, +1 addrLo, +2 addrHi, +3 tileCount
        builder.PopHl(); // HL = LoadingFrame
        builder.Emit(0x25); // DEC H
        builder.Emit(0x29); // ADD HL, HL (* 2)
        builder.Emit(0x29); // ADD HL, HL (* 4)
        builder.AddHlDe();
        builder.LoadAFromHlIncrement(); // bank
        builder.StoreA(State.CursorBank);
        builder.LoadAFromHlIncrement(); // addrLo
        builder.StoreA(State.CursorSrcLow);
        builder.LoadAFromHlIncrement(); // addrHi
        builder.StoreA(State.CursorSrcHigh);
        builder.LoadAFromHl(); // tileCount
        builder.OrAFromA();
        builder.JumpRelative(0x28, emptyFrame); // JR Z, emptyFrame
        builder.StoreA(State.CursorRemain);
        builder.LoadA(Table.Mark); // LDH A, (mark): arming period mark (1..255)
        builder.StoreA(State.CursorArmMark);
        builder.PopHl();
        builder.PopDe();
        builder.Return();

        builder.Label(emptyFrame);
        builder.PopHl(); // &Slots[assetIndex]
        builder.Call(CommitHlLabel);
        builder.PopDe();
        builder.Return();
    }

    private void EmitVBlankJob(int assetCount, bool usesBankedData, int maxSlotTiles)
    {
        var builder = Builder;
        var useRemaining = "paged_sprite_upload_use_remaining";
        var copyTile = "paged_sprite_upload_copy_tile";
        var finished = "paged_sprite_upload_finished";

        var ready = "paged_sprite_job_ready";
        builder.Label(JobLabel);
        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z (idle fast path: 36 T)
        builder.LoadA(State.CursorArmMark);
        builder.OrAFromA();
        builder.JumpRelative(0x28, ready); // JR Z, ready (already passed a publication)
        builder.LoadBFromA();
        builder.LoadA(Table.Mark); // LDH A, (mark)
        builder.CompareB();
        builder.Emit(0xC8); // RET Z (still in arming period before OAM DMA takes this buffer off screen)
        builder.XorA();
        builder.StoreA(State.CursorArmMark);
        builder.Label(ready);
        context.Hardware.EmitWritesWithRoomToA(JobSetupTCycles(usesBankedData), TileTCycles, maxSlotTiles);

        // Entry measured by GameBoyVBlankPriceTests (starts with OR A; RET Z so tests can substitute room).
        builder.Label(UploadLabel);
        builder.OrAFromA(); // 4 T
        builder.Emit(0xC8); // RET Z: 8 T (not taken)
        builder.LoadBFromA(); // 4 T (B = room)
        builder.LoadA(State.CursorRemain); // 16 T
        builder.CompareB(); // 4 T (remaining < room => Carry = 1)
        builder.JumpRelative(0x38, useRemaining); // JR C: 12 T / 8 T
        builder.LoadAFromB(); // 4 T (count = room)

        builder.Label(useRemaining);
        builder.LoadBFromA(); // 4 T (B = copy loop counter)
        builder.LoadCFromA(); // 4 T (C = tiles copied, preserved across tile copy loop)
        builder.LoadA(State.CursorSrcLow); // 16 T
        builder.LoadEFromA(); // 4 T
        builder.LoadA(State.CursorSrcHigh); // 16 T
        builder.LoadDFromA(); // 4 T
        builder.LoadA(State.CursorDestLow); // 16 T
        builder.LoadLFromA(); // 4 T
        builder.LoadA(State.CursorDestHigh); // 16 T
        builder.LoadHFromA(); // 4 T

        if (usesBankedData)
        {
            builder.LoadA(GameBoyLoweringMemory.Banking.ActualVisibleBank); // 12 T (LDH)
            builder.PushAf(); // 16 T
            builder.LoadA(State.CursorBank); // 16 T
            context.Hardware.EmitSelectRomBankFromA(); // 28 T (LDH + LD ($2000),A)
        }

        builder.Label(copyTile);
        context.Hardware.EmitCopyTileFromDe(); // 384 T
        builder.Emit(0x05); // DEC B: 4 T
        builder.JumpRelative(0x20, copyTile); // JR NZ: 12 T / 8 T

        if (usesBankedData)
        {
            builder.PopAf();
            context.Hardware.EmitSelectRomBankFromA();
        }

        builder.LoadA(State.CursorRemain);
        builder.Emit(0x91); // SUB C
        builder.StoreA(State.CursorRemain);
        builder.JumpRelative(0x28, finished); // JR Z, finished

        builder.LoadAFromE();
        builder.StoreA(State.CursorSrcLow);
        builder.LoadAFromD();
        builder.StoreA(State.CursorSrcHigh);
        builder.LoadAFromL();
        builder.StoreA(State.CursorDestLow);
        builder.LoadAFromH();
        builder.StoreA(State.CursorDestHigh);
        builder.Return();

        builder.Label(finished);
        if (assetCount == 1)
        {
            builder.LoadHl(State.Slots);
            builder.JumpAbsolute(CommitHlLabel);
            return;
        }

        builder.LoadA(State.CursorActive);
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(State.Slots);
        builder.AddHlDe();
        builder.Call(CommitHlLabel);

        // Visit each other slot once, starting after the one just committed. Continuous
        // requests in the first slots must leave upload turns for the later ones.
        var scan = "paged_sprite_upload_scan";
        var scanNext = "paged_sprite_upload_scan_next";
        var inspect = "paged_sprite_upload_inspect";
        EmitSlotFieldToHl(Slot.LoadingFrameOffset);
        builder.LoadA(State.CursorActive);
        builder.LoadBFromA();
        builder.Emit(0x0E, (byte)(assetCount - 1)); // LD C, slots left
        builder.Label(scan);
        builder.LoadDe(Slot.BytesPerSlot);
        builder.AddHlDe();
        builder.Emit(0x04); // INC B
        builder.LoadAFromB();
        builder.CompareImmediate(assetCount);
        builder.JumpRelative(0x38, inspect); // JR C, inspect
        builder.Emit(0x06, 0x00); // LD B, 0
        builder.LoadHl(State.SlotAddress(0, Slot.LoadingFrameOffset));
        builder.Label(inspect);
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x28, scanNext); // JR Z, scanNext
        builder.PushBc();
        builder.PushHl();
        builder.LoadAFromB();
        builder.Call(ArmCursorLabel);
        builder.PopHl();
        builder.PopBc();
        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.Emit(0xC0); // RET NZ (cursor armed for next VBlank)

        builder.Label(scanNext);
        builder.Emit(0x0D); // DEC C
        builder.JumpRelative(0x20, scan); // JR NZ, scan
        builder.Return();
    }

    private void EmitTables(IReadOnlyList<PlannedPagedSpriteAsset> pagedAssets, IReadOnlyList<IReadOnlyList<FrameLocation>> framesByAsset)
    {
        var builder = Builder;
        builder.Label(DescriptorsLabel);
        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var paged = pagedAssets[p];
            var frameTableLabel = FrameTableLabel(p);
            for (var i = 0; i < paged.InstanceCount; i++)
            {
                builder.EmitLabelLowByte(frameTableLabel);
                builder.EmitLabelHighByte(frameTableLabel);
                builder.Emit(checked((byte)(paged.BufferFirstTile + i * 2 * paged.SlotTiles)));
                builder.Emit(checked((byte)paged.SlotTiles));
            }
        }

        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var frames = framesByAsset[p];
            builder.Label(FrameTableLabel(p));
            foreach (var frame in frames)
            {
                if (IsBanked(frame.ChunkLabel, out var bank, out var chunkAddress))
                {
                    var address = checked((ushort)(chunkAddress + frame.ByteOffsetInChunk));
                    builder.Emit(
                        checked((byte)bank),
                        (byte)(address & 0xFF),
                        (byte)(address >> 8),
                        checked((byte)frame.TileCount));
                }
                else
                {
                    builder.Emit(0x00); // bank 0 (ROM-only inline)
                    builder.EmitLabelLowByte(frame.FrameLabel);
                    builder.EmitLabelHighByte(frame.FrameLabel);
                    builder.Emit(checked((byte)frame.TileCount));
                }
            }
        }
    }

    /// <summary>
    /// Packs each paged sprite asset's frame tiles into whole-frame chunks of at most 16 KiB (one MBC1 bank)
    /// and returns both the ROM chunks and each frame's location for fixed-bank lookup tables (#4586).
    /// </summary>
    private static (IReadOnlyList<Chunk> Chunks, IReadOnlyList<IReadOnlyList<FrameLocation>> FramesByAsset) BuildChunks(
        IReadOnlyList<PlannedPagedSpriteAsset> pagedAssets,
        IReadOnlyDictionary<string, GameBoyCompiledSpriteAsset> assets)
    {
        var chunks = new List<Chunk>();
        var framesByAsset = new List<IReadOnlyList<FrameLocation>>(pagedAssets.Count);
        for (var p = 0; p < pagedAssets.Count; p++)
        {
            var paged = pagedAssets[p];
            var asset = assets[paged.Symbol];
            var slices = asset.FrameTileSlices();
            var frameLocations = new FrameLocation[slices.Count];

            var chunkBytes = new List<byte>();
            var chunkLabels = new Dictionary<string, int>(StringComparer.Ordinal);
            var chunkIndex = 0;

            void FlushChunk()
            {
                var owner = chunkIndex == 0 ? $"paged-sprite:{paged.Name}" : $"paged-sprite:{paged.Name}:{chunkIndex}";
                chunks.Add(new Chunk(ChunkLabel(p, chunkIndex), owner, chunkBytes.ToArray(), chunkLabels));
                chunkBytes.Clear();
                chunkLabels = new Dictionary<string, int>(StringComparer.Ordinal);
                chunkIndex++;
            }

            for (var f = 0; f < slices.Count; f++)
            {
                var slice = slices[f];
                var byteLength = slice.TileCount * 16;
                if (byteLength > BankSize)
                {
                    throw new InternalCompilerError(
                        $"Game Boy paged sprite '{paged.Name}' frame {f} is {byteLength} bytes, exceeding one 16 KiB bank.");
                }

                if (chunkBytes.Count > 0 && chunkBytes.Count + byteLength > BankSize)
                {
                    FlushChunk();
                }

                var chunkLabel = ChunkLabel(p, chunkIndex);
                var frameLabel = FrameLabel(p, f);
                var offset = chunkBytes.Count;
                chunkLabels.TryAdd(chunkLabel, 0);
                chunkLabels.Add(frameLabel, offset);
                if (byteLength > 0)
                {
                    chunkBytes.AddRange(asset.TileData.AsSpan(slice.FirstTile * 16, byteLength));
                }

                frameLocations[f] = new FrameLocation(chunkLabel, frameLabel, offset, slice.TileCount);
            }

            if (chunkBytes.Count > 0 || chunkLabels.Count > 0)
            {
                FlushChunk();
            }

            framesByAsset.Add(frameLocations);
        }

        return (chunks, framesByAsset);
    }

    private sealed record FrameLocation(string ChunkLabel, string FrameLabel, int ByteOffsetInChunk, int TileCount);

    private sealed record Chunk(string Label, string Owner, byte[] Bytes, IReadOnlyDictionary<string, int> Labels);
}
