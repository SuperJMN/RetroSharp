namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

/// <summary>
/// Portable2D's paged sprites on the Game Boy (#4586, #4906): a paged sprite keeps only two frames of tiles in VRAM, a
/// double buffer whose off-screen half the last vertical-blank job fills from ROM while the shown half stays on screen.
/// The draw selects the shown frame; the fixed-bank routines keep each asset's slot state, arm the copy cursor and run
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

    private Portable2DGameBoyRam.SpriteDrawBlock Draw => ram.SpriteDraw.Required();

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

    internal bool TryEmitFrame(
        SpriteDraw draw,
        Z80FamilySprite sprite,
        Action<IReadOnlyList<(SdkByteExpression Expression, SpriteTransform Bit)>, SpriteTransform, Action<SpriteTransform>> emitFlipBranch,
        Func<Z80FamilySprite, SpriteTransform, string> frameTableLabel)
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

        if (State.Wide)
        {
            EmitWideFrameToHl(draw.Frame, compiled.FrameCount, empty);
            builder.Emit(0x44, 0x4D); // LD B,H; LD C,L
            builder.LoadAImmediate(checked((byte)assetIndex));
        }
        else
        {
            if (draw.Frame.IsWord(context.Expressions.IsWordStorage))
            {
                context.Expressions.EmitWordExpressionToA(draw.Frame, highByte: true);
                builder.OrAFromA();
                builder.JumpAbsolute(0xC2, empty); // JP NZ
            }

            context.Expressions.EmitByteExpressionToA(draw.Frame.LowByte);
            builder.Emit(0x06, checked((byte)compiled.FrameCount)); // LD B, frameCount
            builder.Emit(0x0E, checked((byte)assetIndex));          // LD C, assetIndex
        }

        builder.LoadHl(State.SlotAddress(assetIndex));
        builder.Call(SelectLabel);                              // CALL paged_sprite_select (preserves DE)
        builder.JumpAbsolute(0xDA, empty);                      // JP C, empty

        var flips = SpriteDrawPlan.FlipExpressions(draw).ToArray();
        if (compiled.SharesPlaces)
        {
            builder.LoadAFromC(); // A = ShownBufferBit (0 or 1)
        }

        // The index of a sprite of more frames than a byte tells apart stays in HL, and any other in A.
        var wideIndex = !compiled.SharesPlaces && compiled.FrameCount > byte.MaxValue + 1;
        if (wideIndex)
        {
            builder.PushHl();
            emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(frameTableLabel(sprite, flip)));
            builder.PopHl();
        }
        else if (flips.Length == 0)
        {
            builder.LoadDe(frameTableLabel(sprite, draw.StaticTransform));
        }
        else
        {
            builder.StoreA(Draw.DrawPieceX);
            emitFlipBranch(flips, draw.StaticTransform, flip => builder.LoadDe(frameTableLabel(sprite, flip)));
            builder.LoadA(Draw.DrawPieceX);
        }

        if (!wideIndex)
        {
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
        }

        builder.Emit(0x29); // ADD HL, HL
        builder.AddHlDe();
        if (!compiled.SharesPlaces)
        {
            var buf0 = builder.CreateLabel("paged_sprite_fl_buf0");
            builder.LoadA(State.SlotAddress(assetIndex, State.ShownBufferBitOffset));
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
        builder.LoadDe(Z80FamilySpritePieces.EmptyFrameLabel);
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

        if (State.Wide)
        {
            EmitWideSelectRoutine();
            EmitWideCommitHlRoutine();
        }
        else
        {
            EmitSelectRoutine();
            EmitCommitHlRoutine();
        }

        EmitArmCursorRoutine();
        EmitVBlankJob(pagedAssets.Count, usesBankedData, maxSlotTiles);
        EmitTables(pagedAssets, framesByAsset);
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

    // Input:  A = requested frame (0..255), B = frameCount, C = assetIndex, HL = &Slots[assetIndex]
    // Output: Carry = 1 => EmptyFrameLabel (out of range or ShownFrame == 0)
    //         Carry = 0 => A = ShownFrame - 1 (0..254), C = ShownBufferBit (0 or 1)
    // Preserves: DE (required for Z80Family IndexedAddressReuse).
    private void EmitSelectRoutine()
    {
        var builder = Builder;
        var empty = "paged_sprite_select_empty";
        var fromShown = "paged_sprite_select_from_shown";
        var miss = "paged_sprite_select_miss";
        var readShown = "paged_sprite_select_read_shown";

        builder.Label(SelectLabel);
        builder.CompareB();
        builder.JumpRelative(0x30, empty); // JR NC, empty (frame >= frameCount)
        builder.IncrementA(); // requested = frame + 1 (1..255)
        builder.LoadBFromA(); // B = requested (C stays assetIndex)
        builder.LoadAFromHl(); // A = ShownFrame (+0)
        builder.CompareB();
        builder.JumpRelative(0x28, fromShown); // JR Z, fromShown
        builder.IncrementHl(); // +1 (&OtherFrame)
        builder.LoadAFromHl(); // A = OtherFrame
        builder.CompareB();
        builder.JumpRelative(0x20, miss); // JR NZ, miss

        // Hit in OtherFrame: swap ShownFrame <-> OtherFrame and flip ShownBufferBit.
        builder.DecrementHl(); // +0 (&ShownFrame)
        builder.Emit(0x4E); // LD C, (HL) = old ShownFrame
        builder.LoadAFromB();
        builder.StoreAToHl(); // ShownFrame = requested
        builder.IncrementHl(); // +1 (&OtherFrame)
        builder.Emit(0x71); // LD (HL), C = old ShownFrame
        builder.IncrementHl(); // +2 (&LoadingFrame)
        builder.IncrementHl(); // +3 (&ShownBufferBit)
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1 (flips bit and clears Carry)
        builder.StoreAToHl();
        builder.LoadCFromA(); // C = new ShownBufferBit
        builder.LoadAFromB();
        builder.Emit(0x3D); // DEC A (ShownFrame - 1; preserves Carry = 0)
        builder.Return();

        builder.Label(miss);
        // HL = +1 (&OtherFrame), B = requested, C = assetIndex
        builder.IncrementHl(); // +2 (&LoadingFrame)
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x20, readShown); // JR NZ, readShown (in-flight load stays untouched)
        builder.DecrementHl(); // +1 (&OtherFrame)
        builder.XorA();
        builder.StoreAToHlIncrement(); // OtherFrame = 0, HL = +2 (&LoadingFrame)
        builder.LoadAFromB();
        builder.StoreAToHl(); // LoadingFrame = B (requested)
        builder.LoadA(State.CursorRemain);
        builder.OrAFromA();
        builder.JumpRelative(0x20, readShown); // JR NZ, readShown (another asset owns cursor)
        builder.PushHl();
        builder.LoadAFromC(); // A = assetIndex
        builder.Call(ArmCursorLabel); // CALL paged_sprite_arm_cursor (preserves DE)
        builder.PopHl();

        builder.Label(readShown);
        builder.DecrementHl(); // +1
        builder.DecrementHl(); // +0 (&ShownFrame)
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x28, empty); // JR Z, empty

        builder.Label(fromShown);
        // HL = +0 (&ShownFrame), A = ShownFrame (!= 0)
        builder.LoadBFromA();
        builder.IncrementHl(); // +1
        builder.IncrementHl(); // +2
        builder.IncrementHl(); // +3 (&ShownBufferBit)
        builder.Emit(0x4E); // LD C, (HL) = ShownBufferBit
        builder.LoadAFromB();
        builder.Emit(0x3D); // DEC A (ShownFrame - 1)
        builder.Emit(0xA7); // AND A (Carry = 0, A unchanged)
        builder.Return();

        builder.Label(empty);
        builder.Emit(0x37); // SCF (Carry = 1)
        builder.Return();
    }

    // HL = the frame a draw asks for, or a jump to past from the sprite's frames on.
    private void EmitWideFrameToHl(SdkWordExpression frame, int frames, string past)
    {
        var builder = Builder;
        if (frame.IsWord(context.Expressions.IsWordStorage))
        {
            Z80FamilySpritePieces.EmitWideFrameToHl(builder, context.Expressions.EmitWordExpressionToA, frame, frames, past);
            return;
        }

        context.Expressions.EmitByteExpressionToA(frame.LowByte);
        if (frames <= byte.MaxValue)
        {
            builder.CompareImmediate(checked((byte)frames));
            builder.JumpAbsolute(0xD2, past); // JP NC
        }

        builder.LoadLFromA();
        builder.LoadHImmediate(0);
    }

    // The slot of a program whose frames' numbers take a word (Portable2DGameBoyRam.PagedSpritesBlock) keeps them by
    // buffer, so the frame it shows changes with the buffer alone.
    // Input:  BC = requested frame, below the sprite's count, A = assetIndex, HL = &Slots[assetIndex]
    // Output: Carry = 1 => EmptyFrameLabel (no frame shown yet)
    //         Carry = 0 => HL = the shown frame, A = its low byte, C = ShownBufferBit (0 or 1)
    // Preserves: DE.
    private void EmitWideSelectRoutine()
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
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Call(matches);
        builder.JumpRelative(0x28, shown); // JR Z
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.Call(matches);
        builder.JumpRelative(0x20, miss); // JR NZ
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.StoreAToHl();
        builder.JumpRelative(0x18, shown); // JR

        // A load in flight stays untouched.
        builder.Label(miss);
        EmitSlotFieldToHl(State.LoadingFrameOffset);
        builder.LoadAFromHl();
        builder.OrAFromA();
        builder.JumpRelative(0x20, shown); // JR NZ
        builder.Emit(0x70); // LD (HL),B
        builder.DecrementHl();
        builder.Emit(0x71); // LD (HL),C
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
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
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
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
        builder.LoadAFromL();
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

    // Input: HL = &Slots[assetIndex]. The loading frame takes the hidden buffer, which the slot shows.
    private void EmitWideCommitHlRoutine()
    {
        var builder = Builder;
        builder.Label(CommitHlLabel);
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        EmitSlotFieldToHl(State.LoadingFrameOffset);
        builder.Emit(0x46); // LD B,(HL)
        builder.Emit(0x36, 0x00); // LD (HL),0
        builder.DecrementHl();
        builder.Emit(0x4E); // LD C,(HL)
        EmitSlotFieldToHl(State.ShownBufferBitOffset);
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.StoreAToHl();
        builder.Call(BufferLabel);
        builder.Emit(0x71); // LD (HL),C
        builder.IncrementHl();
        builder.Emit(0x70); // LD (HL),B
        builder.Return();
    }

    // Input:  HL = &Slots[assetIndex] (+0 ShownFrame, +1 OtherFrame, +2 LoadingFrame, +3 ShownBufferBit).
    // Atomically promotes LoadingFrame -> ShownFrame, preserves previous ShownFrame in OtherFrame for 0-write
    // ping-pong reuse, clears LoadingFrame, and flips ShownBufferBit. Preserves DE and C.
    private void EmitCommitHlRoutine()
    {
        var builder = Builder;
        builder.Label(CommitHlLabel);
        builder.Emit(0x46); // LD B, (HL) = old ShownFrame
        builder.IncrementHl(); // +1 (&OtherFrame)
        builder.IncrementHl(); // +2 (&LoadingFrame)
        builder.LoadAFromHl(); // A = LoadingFrame
        builder.DecrementHl(); // +1
        builder.DecrementHl(); // +0 (&ShownFrame)
        builder.StoreAToHlIncrement(); // ShownFrame = LoadingFrame, HL = +1 (&OtherFrame)
        builder.LoadAFromB();
        builder.StoreAToHlIncrement(); // OtherFrame = old ShownFrame, HL = +2 (&LoadingFrame)
        builder.XorA();
        builder.StoreAToHlIncrement(); // LoadingFrame = 0, HL = +3 (&ShownBufferBit)
        builder.LoadAFromHl();
        builder.Emit(0xEE, 0x01); // XOR 1
        builder.StoreAToHl(); // ShownBufferBit ^= 1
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
        if (State.Wide) builder.AddAFromA(); // * 8
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(State.Slots);
        builder.AddHlDe(); // HL = &Slots[assetIndex]
        builder.PushHl();
        if (State.Wide)
        {
            builder.LoadDe(checked((ushort)(State.LoadingFrameOffset - 1)));
            builder.AddHlDe();
            builder.LoadEFromHl();
            builder.IncrementHl();
            builder.LoadDFromHl(); // DE = LoadingFrame
            builder.IncrementHl();
            builder.Emit(0x46); // LD B, (HL) = ShownBufferBit
            builder.PushDe();
        }
        else
        {
            builder.IncrementHl(); // +1 (&OtherFrame)
            builder.IncrementHl(); // +2 (&LoadingFrame)
            builder.LoadAFromHlIncrement(); // A = LoadingFrame (1..255), HL = +3 (&ShownBufferBit)
            builder.Emit(0x46); // LD B, (HL) = ShownBufferBit
            builder.PushAf();
        }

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
        if (State.Wide)
        {
            builder.PopHl(); // HL = LoadingFrame
            builder.Emit(0x25); // DEC H
        }
        else
        {
            builder.PopAf(); // A = LoadingFrame (1..255)
            builder.Emit(0x3D); // DEC A (frameIndex 0..254)
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
        }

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
        if (State.Wide) builder.AddAFromA();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.LoadHl(State.Slots);
        builder.AddHlDe();
        builder.Call(CommitHlLabel);

        // Hand off the active VBlank cursor to the next waiting paged asset, if any.
        var scan = "paged_sprite_upload_scan";
        var scanNext = "paged_sprite_upload_scan_next";
        builder.Emit(0x06, 0x00); // LD B, 0
        builder.LoadHl(State.SlotAddress(0, State.LoadingFrameOffset));
        builder.Label(scan);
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
        builder.LoadDe((ushort)State.BytesPerAsset);
        builder.AddHlDe();
        builder.Emit(0x04); // INC B
        builder.LoadAFromB();
        builder.CompareImmediate(assetCount);
        builder.JumpRelative(0x38, scan); // JR C, scan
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
            builder.EmitLabelLowByte(frameTableLabel);
            builder.EmitLabelHighByte(frameTableLabel);
            builder.Emit(checked((byte)paged.BufferFirstTile));
            builder.Emit(checked((byte)paged.SlotTiles));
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
