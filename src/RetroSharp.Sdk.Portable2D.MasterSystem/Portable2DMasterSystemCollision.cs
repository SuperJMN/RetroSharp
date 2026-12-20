namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Master System / Game Gear AABB collision queries and tile-kind scan routines over
/// <see cref="SdkAabbQueryPlan"/> and <see cref="SdkAabbBoxCoordinates"/>.
/// </summary>
public sealed class Portable2DMasterSystemCollision
{
    internal const string FlagRowsLabel = "collision_flag_rows";

    internal static readonly string WorldBoxLabel = new ProbeMode(FromCameraColumn: false).Label;

    internal static readonly string KindProbeLabel = new ProbeMode(FromCameraColumn: false, ReadsKind: true).Label;

    internal static readonly string RowsProbeLabel = new ProbeMode(FromCameraColumn: false, ReadsKind: true, Rows: true).Label;

    private const int TileSize = 8;

    private readonly SdkCollisionProgram collisionProgram;
    private readonly Portable2DMasterSystemBackgroundSetup background;
    private Portable2DMasterSystemTileChanges? attachedTileChanges;
    private readonly Portable2DMasterSystemRam ram;
    private readonly SdkAabbQueryTarget queryTarget;
    private readonly SdkAabbActiveWorld activeWorld;
    private readonly IReadOnlySet<ProbeMode> usedModes;
    private readonly int wrappedColumns;
    private readonly bool? flagsSplit;

    internal Portable2DMasterSystemCollision(
        IZ80FamilyRamAllocator allocator,
        SdkCollisionProgram collisionProgram,
        Portable2DMasterSystemBackgroundSetup background,
        Portable2DMasterSystemCamera camera,
        Portable2DMasterSystemRam ram)
    {
        this.collisionProgram = collisionProgram;
        this.background = background;
        this.ram = ram;
        var horizontalRepeat = SdkAabbQueryPlan.HorizontalRepeatOf(
            camera.MixesHorizontalRepeat,
            camera.Features.RepeatsAnySceneHorizontally);
        queryTarget = new SdkAabbQueryTarget(background.Profile.Id, background.Profile.Capabilities.ScreenPixels.Width, background.Video.ObjectPatterns.LogicalWidth)
        {
            RepeatsVertically = background.World is { RepeatsVertically: true },
            HorizontalRepeat = horizontalRepeat,
            MaxBoxPixels = byte.MaxValue + 1,
            StartsWithoutWorld = background.Video.ActivatesWorlds && !background.Video.StartsWithActiveWorld,
        };
        activeWorld = SdkAabbActiveWorld.Of(queryTarget, background.FlagMaps);

        var operations = collisionProgram.EachOnce();
        var queries = ProbingQueries(operations, background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth);
        var scans = operations.OfType<SdkWorldTileKindScanCall>().ToArray();
        var modes = ProbingQueries(operations.Where(operation => operation is SdkWorldAabbCall or SdkCameraAabbCall), background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth)
            .Select(query => Query.Of(query, query.Coordinates(queryTarget)).Mode)
            .ToHashSet();

        WalksCells = ProbingQueries(scans.Where(scan => !scan.IsOneCell), background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth).Count != 0;
        ReadsCells = ProbingQueries(scans.Where(scan => scan.IsOneCell), background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth).Count != 0;
        if (WalksCells)
        {
            modes.Add(new ProbeMode(FromCameraColumn: false, ReadsKind: true, Rows: true));
        }

        if (ReadsCells)
        {
            modes.Add(new ProbeMode(FromCameraColumn: false, ReadsKind: true));
        }

        // A cell's kind is read through the tile-change routines' pixel and located cell, whatever else the program does.
        if (WalksCells || ReadsCells)
        {
            ram.ReserveTileChangeScratch(allocator);
        }

        if (ReadsFlags(queries, background.Video.Collects) && (background.Video.Collects || background.SetTileNames.Count != 0))
        {
            modes.Add(new ProbeMode(FromCameraColumn: false, ReadsKind: true));
        }

        AsksBoxQueries = collisionProgram.AsksBoxQueries;
        if (ReadsFlags(queries, background.Video.Collects) && background.SetTileNames.Count != 0 && (AsksBoxQueries || WalksCells))
        {
            modes.Add(new ProbeMode(FromCameraColumn: false));
        }

        BoxColumnWrap = ProbingQueries(operations.OfType<SdkCameraAabbCall>(), background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth)
            .Select(query => query.Coordinates(queryTarget).ColumnWrap)
            .FirstOrDefault(SdkAabbColumnWrap.Bounded);
        usedModes = modes;
        if (modes.Count != 0)
        {
            ram.ReserveCollision(allocator, originX: modes.Any(mode => mode.ReadsOriginX), rowEnd: modes.Any(mode => mode.StoresRowEnd));
        }

        if (WalksCells)
        {
            ram.ReserveTileTouch(allocator);
        }

        wrappedColumns = WrappedColumns(queries, background.Video.ObjectPatterns.LogicalWidth, horizontalRepeat != SdkAabbHorizontalRepeat.ShowOnce);
        flagsSplit = background.Video.ActivatesWorlds ? FlagsSplit(background.ActivatedWorlds, wrappedColumns) : null;
    }

    /// <summary>The program's collected and changed cells, which the queries read too, prepared after them.</summary>
    internal void AttachTileChanges(Portable2DMasterSystemTileChanges value) => attachedTileChanges = value;

    private Portable2DMasterSystemTileChanges TileChanges =>
        attachedTileChanges ?? throw new InternalCompilerError("Portable2D's Master System queries were emitted before the tile changes were prepared.");

    private Portable2DMasterSystemRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    private Portable2DMasterSystemRam.TileTouchBlock Touch => ram.TileTouch.Required();

    // The active world's width and height at run time, when the worlds differ in size (#2271).
    private ushort? ActiveWidth => background.WorldSizes is not null ? Activation.WidthLow : null;

    private ushort? ActiveHeight => background.WorldSizes is not null ? Activation.HeightLow : null;

    internal bool IsUsed => usedModes.Count != 0;

    internal bool AsksBoxQueries { get; }

    internal bool WalksCells { get; }

    internal bool ReadsCells { get; }

    internal SdkAabbColumnWrap BoxColumnWrap { get; }

    internal static string FlagTableLabel(int mapId) => mapId == 1 ? FlagRowsLabel : $"{FlagRowsLabel}_world{mapId}";

    internal static void CollectRomData(MasterSystemRomDataContext context, SdkCollisionProgram collisionProgram, Portable2DMasterSystemBackgroundSetup background)
    {
        var queries = ProbingQueries(collisionProgram.EachOnce(), background.FlagMaps, background.Video.ObjectPatterns.LogicalWidth);
        if (!ReadsFlags(queries, background.Video.Collects))
        {
            return;
        }

        var wrapped = WrappedColumns(queries, background.Video.ObjectPatterns.LogicalWidth, background.StaticSetup.Camera.RepeatsAnySceneHorizontally);
        if (background.Video.ActivatesWorlds)
        {
            var split = FlagsSplit(background.ActivatedWorlds, wrapped);
            foreach (var scene in background.Video.ActivatedWorlds)
            {
                var world = scene.Tiled.World;
                var sceneWrapped = world.RepeatsHorizontally ? wrapped : 0;
                foreach (var blob in FlagTable(world, sceneWrapped, scene.Id, split).RomDataBlobs())
                {
                    context.RomData.Add(blob);
                }
            }

            return;
        }

        if (background.World is { } single)
        {
            foreach (var blob in FlagTable(single, wrapped).RomDataBlobs())
            {
                context.RomData.Add(blob);
            }
        }
    }

    internal static bool FlagsSplit(IReadOnlyList<MasterSystemWorld> maps, int wrappedColumns) =>
        maps.Any(map => FlagTable(map, map.RepeatsHorizontally ? wrappedColumns : 0).IsSplit);

    public static MasterSystemLineTable FlagTable(MasterSystemWorld map, int wrappedColumns = 0, int? activatedId = null, bool? split = null, ushort? activeStart = null) =>
        new(FlagTableLabel(activatedId ?? 1), $"{FlagTableLabel(activatedId ?? 1)}_end", map.Height, map.Width + wrappedColumns,
            row => Enumerable.Range(0, map.Width + wrappedColumns).Select(column => (byte)map.FlagsAt(column % map.Width, row)).ToArray(),
            split, activeStart);

    internal bool MayFindKind(SdkWorldTileKindScanCall operation) =>
        !SdkAabbQueryPlan.Create(operation, queryTarget, background.FlagMaps).AlwaysMisses;

    internal void EmitQuery(SdkCollisionOperation operation, MasterSystemLoweringContext context)
    {
        var neutral = SdkAabbQuery.Of(operation);
        var queryPlan = SdkAabbQueryPlan.Create(neutral, queryTarget, background.FlagMaps);
        if (queryPlan.AlwaysMisses)
        {
            EmitNoHit(context.Builder, neutral);
            return;
        }

        var query = Query.Of(neutral, queryPlan.Coordinates);
        var plan = queryPlan.Probes;
        var wordScreenX = operation is SdkCameraAabbCall cameraCall && cameraCall.ScreenX.IsWord(context.Expressions.IsWordStorage);

        TileChanges.EmitBoxGuard(
            operation,
            queryPlan,
            () => EmitOrigin(operation, wordScreenX, context),
            () => EmitCall(context, plan, query, wordScreenX));
    }

    internal void EmitKindScan(SdkWorldTileKindScanCall operation, MasterSystemLoweringContext context)
    {
        if (!MayFindKind(operation))
        {
            context.Builder.LoadHl(0);
            return;
        }

        TileTouch(context).EmitScan(operation);
    }

    internal void EmitRoutinesAndData(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera)
    {
        if (IsUsed)
        {
            var map = background.World ?? throw new InternalCompilerError("Master System query routines are emitted only for a program with a Scene.Map scene.");
            var wordModes = WordScreenXModes();
            foreach (var mode in usedModes.OrderBy(mode => mode.Label, StringComparer.Ordinal))
            {
                EmitQueryRoutine(context, camera, map, mode, wordModes.Contains(mode));
            }

            if (!background.Video.ActivatesWorlds)
            {
                foreach (var flags in FlagTable(map, wrappedColumns).RomDataBlobs())
                {
                    context.Hardware.EmitRomDataBlobIfFixed(flags);
                }
            }
        }

        if (WalksCells || ReadsCells)
        {
            TileTouch(context).EmitRoutines(ReadsCells, WalksCells);
        }
    }

    private Portable2DZ80FamilyTileTouch TileTouch(MasterSystemLoweringContext context)
    {
        return new(new MasterSystemTileTouchPrimitives(context, TileChanges, ram));
    }

    private static bool ReadsFlags(IReadOnlyList<SdkAabbQuery> queries, bool collects) =>
        queries.Count != 0 || collects;

    private static IReadOnlyList<SdkAabbQuery> ProbingQueries(
        IEnumerable<SdkCollisionOperation> operations,
        IReadOnlyList<SdkCollisionWorld> worlds,
        Func<string, int> spriteWidth) =>
        operations
            .Select(SdkAabbQuery.Of)
            .Where(query => !SdkAabbQueryPlan.AlwaysMiss(query.Probes(spriteWidth), query.Flags, worlds))
            .ToArray();

    private static int WrappedColumns(IEnumerable<SdkAabbQuery> queries, Func<string, int> spriteWidth, bool repeatsAnyHorizontally) =>
        !repeatsAnyHorizontally ? 0 : queries
            .Where(query => query.Columns == SdkAabbColumns.Camera)
            .Select(query => (TileSize - 2 + query.Probes(spriteWidth).Width) / TileSize)
            .DefaultIfEmpty(0)
            .Max();

    private IReadOnlySet<ProbeMode> WordScreenXModes() =>
        collisionProgram.EachOnce()
            .OfType<SdkCameraAabbCall>()
            .Where(call => call.ScreenX.MayBeWord)
            .Select(call => (Neutral: SdkAabbQuery.Of(call), Plan: SdkAabbQueryPlan.Create(call, queryTarget, background.FlagMaps)))
            .Where(query => !query.Plan.AlwaysMisses)
            .Select(query => Query.Of(query.Neutral, query.Plan.Coordinates).Mode)
            .ToHashSet();

    private void EmitOrigin(SdkCollisionOperation operation, bool wordScreenX, MasterSystemLoweringContext context)
    {
        var builder = context.Builder;
        var expressions = context.Expressions;
        var box = ram.Collision.Required();
        switch (operation)
        {
            case SdkWorldAabbCall query:
                expressions.EmitWordExpressionToHl(query.WorldY, query.WorldYOffset);
                builder.StoreHlAbsolute(box.OriginYLow);
                expressions.EmitWordExpressionToHl(query.WorldX, query.WorldXOffset);
                break;
            case SdkCameraAabbCall query:
                if (wordScreenX)
                {
                    expressions.EmitWordExpressionToHl(query.ScreenX, 0);
                    builder.StoreHlAbsolute(box.OriginXLow);
                }
                else
                {
                    expressions.EmitByteExpressionToA(query.ScreenX.LowByte);
                    builder.StoreA(box.OriginXLow);
                }

                expressions.EmitWordExpressionToHl(query.WorldY, query.WorldYOffset);
                builder.StoreHlAbsolute(box.OriginYLow);
                break;
        }
    }

    private void EmitCall(MasterSystemLoweringContext context, SdkAabbProbePlan plan, Query query, bool wordScreenX)
    {
        var builder = context.Builder;
        var none = builder.CreateLabel("collision_none");
        var end = builder.CreateLabel("collision_end");
        builder.LoadDe((ushort)(((plan.Height - 1) << 8) | (plan.Width - 1)));
        builder.LoadAImmediate((byte)(int)query.Flags);
        builder.Call(wordScreenX ? query.Mode.WordLabel : query.Mode.Label);
        builder.JumpAbsolute(0xD2, none); // JP NC
        EmitHit(builder, query.Neutral.Answer);
        builder.JumpAbsolute(end);
        builder.Label(none);
        EmitNoHit(builder, query.Neutral);
        builder.Label(end);
    }

    private static void EmitNoHit(IZ80FamilyCodeBuilder builder, SdkAabbQuery query)
    {
        if (query.Answer == SdkAabbAnswer.Hit)
        {
            builder.XorA();
            return;
        }

        builder.LoadHl((ushort)query.NoHit);
    }

    private void EmitHit(IZ80FamilyCodeBuilder builder, SdkAabbAnswer answer)
    {
        switch (answer)
        {
            case SdkAabbAnswer.Hit:
                builder.LoadAImmediate(1);
                break;
            case SdkAabbAnswer.WorldTop:
                builder.LoadLFromA();
                builder.LoadHImmediate(0);
                builder.AddHlHl();
                builder.AddHlHl();
                builder.AddHlHl();
                builder.LoadA(ram.Collision.Required().OriginYLow);
                builder.AndImmediate(0xF8);
                builder.LoadEFromA();
                builder.LoadA((ushort)(ram.Collision.Required().OriginYLow + 1));
                builder.LoadDFromA();
                builder.AddHlDe();
                break;
        }
    }

    // One query routine per mode, with ONE unified preamble and ONE column step driven by SdkAabbColumnWrap;
    // the byte entry stays only as the measured shortcut (runner-lift / runner-hud on GG).
    private void EmitQueryRoutine(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemCamera camera,
        MasterSystemWorld map,
        ProbeMode mode,
        bool wordEntry)
    {
        var builder = context.Builder;
        var box = ram.Collision.Required();
        var none = builder.CreateLabel("collision_query_none");
        var row = builder.CreateLabel("collision_query_row");
        var probe = builder.CreateLabel("collision_query_probe");
        var hit = builder.CreateLabel("collision_query_hit");
        var rowEnd = builder.CreateLabel("collision_query_row_end");
        var table = FlagTable(
            map,
            wrappedColumns,
            split: flagsSplit,
            activeStart: background.Video.ActivatesWorlds ? Activation.FlagsStart : null);
        var coldBlocks = new List<Action>();

        EmitUnifiedEntry(context, camera, map, mode, none, wordEntry, coldBlocks);

        builder.LoadHlAbsolute(box.OriginYLow);
        if (mode.Rows)
        {
            builder.LoadAFromB();
        }
        else
        {
            builder.LoadAFromL();
            builder.AndImmediate(TileSize - 1);
            builder.AddAFromB();
            EmitTilesCoveredFromSum(builder);
        }

        if (mode.RowsFromCamera)
        {
            builder.LoadBFromA();
            builder.StoreA(box.RowEnd);
            EmitRowFromCamera(builder, camera.Ram.Camera.Required(), activeWorld.RepeatingRows!);
        }
        else
        {
            EmitBoundedSpan(builder, activeWorld.Height, none, ActiveHeight, coldBlocks);
            builder.LoadBFromA();
            if (!mode.ReadsKind)
            {
                builder.Emit(0x82); // ADD A,D
                builder.StoreA(box.RowEnd);
            }

            if (mode.Rows)
            {
                var shift = builder.CreateLabel("collision_query_row_bit");
                var shifted = builder.CreateLabel("collision_query_row_bit_done");
                builder.LoadAImmediate(1);
                builder.Emit(0x14); // INC D
                builder.Label(shift);
                builder.Emit(0x15); // DEC D
                builder.JumpRelative(0x28, shifted); // JR Z
                builder.AddAFromA();
                builder.JumpRelative(0x18, shift); // JR
                builder.Label(shifted);
                builder.StoreA(Touch.RowBit);
            }
        }

        table.EmitEntryAddressToHl(builder);
        if (background.Video.ActivatesWorlds)
        {
            context.Hardware.EmitSelectStoredSlot2Bank(Activation.FlagsBank);
        }
        else
        {
            context.Hardware.EmitSelectDataBank(FlagRowsLabel);
        }

        var contiguousRows = !table.IsSplit && !mode.RowsFromCamera && (!mode.ReadsKind || mode.Rows) && (wrappedColumns == 0 || queryTarget.HorizontalRepeat != SdkAabbHorizontalRepeat.PerActiveScene);
        if (contiguousRows)
        {
            table.EmitReadEntryToDe(builder);
            builder.LoadHlAbsolute(box.ColumnLow);
            builder.AddHlDe();
            if (mode.Rows)
            {
                if (background.WorldSizes is null)
                {
                    builder.LoadDe(checked((ushort)(map.Width + wrappedColumns)));
                }
                else
                {
                    builder.LoadDeAbsolute(Activation.WidthLow);
                    if (wrappedColumns != 0)
                    {
                        builder.PushHl();
                        builder.LoadHl(checked((ushort)wrappedColumns));
                        builder.AddHlDe();
                        builder.Emit(0xEB); // EX DE,HL
                        builder.PopHl();
                    }
                }
            }
            else if (wrappedColumns == 0 && activeWorld.Width <= byte.MaxValue)
            {
                builder.LoadA(box.ColumnCount);
                builder.LoadEFromA();
                EmitTilesByteToA(builder, map.Width, ActiveWidth, high: false);
                builder.Emit(0x93); // SUB E
                builder.LoadEFromA();
                builder.LoadDImmediate(0);
            }
            else
            {
                builder.PushHl();
                if (background.WorldSizes is null)
                {
                    builder.LoadHl(checked((ushort)(map.Width + wrappedColumns)));
                }
                else
                {
                    builder.LoadHlAbsolute(Activation.WidthLow);
                    if (wrappedColumns != 0)
                    {
                        builder.LoadDe(checked((ushort)wrappedColumns));
                        builder.AddHlDe();
                    }
                }

                builder.LoadA(box.ColumnCount);
                builder.LoadEFromA();
                builder.LoadDImmediate(0);
                builder.Emit(0xB7); // OR A
                builder.Emit(0xED, 0x52); // SBC HL,DE
                builder.Emit(0xEB); // EX DE,HL
                builder.PopHl();
            }

            builder.Label(row);
            builder.PushBc();
            if (mode.Rows)
            {
                builder.PushHl();
            }

            builder.LoadA(box.ColumnCount);
            builder.LoadBFromA();
            builder.Label(probe);
            builder.LoadAFromHl();
            builder.Emit(0xA1); // AND C
            builder.JumpRelative(0x20, hit); // JR NZ
            builder.IncrementHl();
            builder.DecrementBJumpIfNotZero(probe);
            builder.Label(rowEnd);
            if (mode.Rows)
            {
                builder.PopHl();
            }

            builder.AddHlDe();
            builder.PopBc();
            if (mode.Rows)
            {
                builder.LoadA(Touch.RowBit);
                builder.AddAFromA();
                builder.StoreA(Touch.RowBit);
                builder.Emit(0x05); // DEC B
                builder.JumpAbsolute(0xC2, row); // JP NZ
                EmitRestoreBank(context);
                builder.Label(none);
                EmitRowsAnswer(builder);
                EmitRowsHit(builder, hit, rowEnd);
                foreach (var cold in coldBlocks)
                {
                    cold();
                }

                return;
            }

            builder.DecrementBJumpIfNotZero(row);
            EmitRestoreBank(context);
            builder.Label(none);
            builder.Emit(0xB7); // OR A: no carry, no hit
            builder.Return();

            builder.Label(hit);
            builder.PopBc();
            EmitRestoreBank(context);
            builder.LoadA(box.RowEnd);
            builder.Emit(0x90); // SUB B
            builder.Emit(0x37); // SCF
            builder.Return();
            foreach (var cold in coldBlocks)
            {
                cold();
            }

            return;
        }

        builder.Label(row);
        builder.PushBc();
        table.EmitReadEntryToDe(builder);
        builder.IncrementHl();
        builder.PushHl();
        builder.LoadHlAbsolute(box.ColumnLow);
        builder.AddHlDe();
        builder.LoadA(box.ColumnCount);
        builder.LoadBFromA();
        builder.Label(probe);
        builder.LoadAFromHl();
        builder.Emit(0xA1); // AND C
        builder.JumpRelative(0x20, hit); // JR NZ
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(probe);
        builder.Label(rowEnd);
        builder.PopHl();
        if (mode.RowsFromCamera)
        {
            table.EmitWrapEntry(builder);
        }

        builder.PopBc();
        if (mode.Rows)
        {
            builder.LoadA(Touch.RowBit);
            builder.AddAFromA();
            builder.StoreA(Touch.RowBit);
            builder.Emit(0x05); // DEC B
            builder.JumpAbsolute(0xC2, row); // JP NZ
            EmitRestoreBank(context);
            builder.Label(none);
            EmitRowsAnswer(builder);
            EmitRowsHit(builder, hit, rowEnd);
            foreach (var cold in coldBlocks)
            {
                cold();
            }

            return;
        }

        builder.DecrementBJumpIfNotZero(row);
        EmitRestoreBank(context);
        builder.Label(none);
        builder.Emit(0xB7); // OR A: no carry, no hit
        builder.Return();

        builder.Label(hit);
        builder.PopHl();
        builder.PopBc();
        if (mode.ReadsKind)
        {
            builder.LoadEFromA();
            EmitRestoreBank(context);
            builder.LoadAFromE();
        }
        else
        {
            EmitRestoreBank(context);
            builder.LoadA(box.RowEnd);
            builder.Emit(0x90); // SUB B
        }

        builder.Emit(0x37); // SCF
        builder.Return();
        foreach (var cold in coldBlocks)
        {
            cold();
        }
    }

    // Single unified entry and column step per mode, driven by SdkAabbColumnWrap.
    // When wordEntry is true on a camera mode, mode.Label zero-extends OriginXHigh and joins mode.WordLabel so
    // preamble, active-world check, PerActiveScene dispatch, and bounded/repeating column steps are emitted ONCE;
    // when wordEntry is false (e.g. runner-lift / runner-hud on GG), mode.Label takes the fast byte shortcut directly.
    private void EmitUnifiedEntry(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemCamera camera,
        MasterSystemWorld map,
        ProbeMode mode,
        string none,
        bool wordEntry,
        List<Action> coldBlocks)
    {
        var builder = context.Builder;
        var box = ram.Collision.Required();

        if (wordEntry)
        {
            var common = builder.CreateLabel("collision_entry_common");
            builder.Label(mode.Label);
            builder.LoadCFromA();
            builder.XorA();
            builder.StoreA((ushort)(box.OriginXLow + 1));
            builder.JumpRelative(0x18, common); // JR
            builder.Label(mode.WordLabel);
            builder.LoadCFromA();
            builder.Label(common);
        }
        else
        {
            builder.Label(mode.Label);
            builder.LoadCFromA();
        }

        builder.Emit(0x42); // LD B,D: height - 1
        if (mode.Rows)
        {
            var capped = builder.CreateLabel("collision_query_rows_capped");
            builder.XorA();
            builder.StoreA(Touch.Mask);
            builder.Emit(0x3D); // DEC A: 0xFF
            builder.StoreA(Touch.FirstColumn);
            builder.LoadAFromB();
            builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
            builder.JumpRelative(0x38, capped); // JR C
            builder.Emit(0x06, SdkWorldTileKindScanCall.RowsAnswered); // LD B,n
            builder.Label(capped);
        }

        if (activeWorld.MayBeNone)
        {
            builder.LoadA(Activation.ActiveWorld);
            builder.Emit(0xB7); // OR A
            if (mode.Rows)
            {
                builder.JumpAbsolute(0xCA, none); // JP Z
            }
            else
            {
                builder.Emit(0xC8); // RET Z
            }
        }

        var columnWrap = !mode.FromCameraColumn
            ? SdkAabbColumnWrap.Bounded
            : queryTarget.HorizontalRepeat switch
            {
                SdkAabbHorizontalRepeat.Repeat => SdkAabbColumnWrap.CountedRound,
                SdkAabbHorizontalRepeat.PerActiveScene => SdkAabbColumnWrap.PerActiveScene,
                _ => SdkAabbColumnWrap.Bounded,
            };

        if (columnWrap == SdkAabbColumnWrap.CountedRound)
        {
            EmitRepeatingCameraColumns(context, camera, map, wordEntry);
            return;
        }

        var columnsKnown = columnWrap == SdkAabbColumnWrap.PerActiveScene ? builder.CreateLabel("collision_query_columns_known") : string.Empty;
        var repeatColumns = columnWrap == SdkAabbColumnWrap.PerActiveScene ? builder.CreateLabel("collision_query_camera_columns") : string.Empty;
        if (columnWrap == SdkAabbColumnWrap.PerActiveScene)
        {
            camera.EmitCarryWhenActiveSceneRepeats();
            builder.JumpAbsolute(0xDA, repeatColumns); // JP C
        }

        // Bounded column step: world X = camera X + signed screen X (or world X directly for Scene.Aabb*).
        if (mode.FromCameraColumn)
        {
            builder.PushDe();
            if (wordEntry)
            {
                builder.LoadDeAbsolute(box.OriginXLow);
            }
            else
            {
                builder.LoadA(box.OriginXLow);
                builder.LoadEFromA();
                builder.LoadDImmediate(0);
            }

            camera.EmitPositionToHl(isX: true);

            builder.AddHlDe();
            builder.PopDe();
        }
        else if (mode.Rows || mode.ReadsKind)
        {
            builder.LoadHlAbsolute(box.OriginXLow);
        }

        if (mode.Rows)
        {
            builder.LoadAFromE();
        }
        else
        {
            EmitTilesCovered(builder);
        }

        EmitBoundedSpan(builder, activeWorld.Width, none, ActiveWidth, coldBlocks);
        builder.StoreHlAbsolute(box.ColumnLow);
        builder.StoreA(box.ColumnCount);

        if (columnWrap == SdkAabbColumnWrap.PerActiveScene)
        {
            builder.JumpAbsolute(columnsKnown);
            builder.Label(repeatColumns);
            EmitRepeatingCameraColumns(context, camera, map, wordEntry);
            builder.Label(columnsKnown);
        }
    }

    // One repeating camera column step: takes byte shortcut directly when OriginXHigh == 0 (or when wordEntry is false),
    // and signed word modulo only when OriginXHigh != 0.
    private void EmitRepeatingCameraColumns(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemCamera camera,
        MasterSystemWorld map,
        bool wordEntry)
    {
        var builder = context.Builder;
        var box = ram.Collision.Required();
        var byteShortcut = wordEntry ? builder.CreateLabel("collision_query_byte_columns") : string.Empty;
        var done = wordEntry ? builder.CreateLabel("collision_query_repeat_done") : string.Empty;
        if (wordEntry)
        {
            builder.LoadA((ushort)(box.OriginXLow + 1));
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, byteShortcut); // JP Z: on-screen byte shortcut
            EmitSignedCameraColumns(context, camera, map);
            builder.JumpAbsolute(done);
            builder.Label(byteShortcut);
        }

        camera.EmitXLowToA();
        builder.AndImmediate(TileSize - 1);
        builder.LoadLFromA();
        builder.LoadA(box.OriginXLow);
        builder.Emit(0x85); // ADD A,L
        builder.LoadLFromA();
        builder.Emit(0x1F); // RRA
        builder.Emit(0xCB, 0x3F); // SRL A
        builder.Emit(0xCB, 0x3F); // SRL A
        builder.LoadHFromA(); // H = tile offset
        builder.LoadAFromL();
        builder.AndImmediate(TileSize - 1);
        builder.Emit(0x83); // ADD A,E
        EmitTilesCoveredFromSum(builder);
        builder.StoreA(box.ColumnCount);
        builder.Emit(0x5C); // LD E,H
        builder.LoadDImmediate(0);
        if (!camera.IsUsed)
        {
            builder.Emit(0xEB); // EX DE,HL
        }
        else
        {
            builder.LoadHlAbsolute(camera.Ram.CameraEdges.Required().LeftSource);
            builder.AddHlDe();
            if (camera.LeftSourceOffset != 0)
            {
                var inside = builder.CreateLabel("collision_column_inside");
                builder.LoadDe((ushort)-camera.LeftSourceOffset);
                builder.AddHlDe();
                builder.JumpRelative(0x38, inside); // JR C
                if (background.WorldSizes is null)
                {
                    builder.LoadDe((ushort)map.Width);
                }
                else
                {
                    builder.LoadDeAbsolute(Activation.WidthLow);
                }

                builder.AddHlDe();
                builder.Label(inside);
            }
        }

        EmitWrapToActive(context, map.Width, map.Width - 1 + SdkCameraBoxColumn.MaxTileOffset);
        builder.StoreHlAbsolute(box.ColumnLow);
        if (wordEntry)
        {
            builder.Label(done);
        }
    }

    private void EmitSignedCameraColumns(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemCamera camera,
        MasterSystemWorld map)
    {
        var builder = context.Builder;
        var box = ram.Collision.Required();
        camera.EmitXLowToA();
        builder.AndImmediate(TileSize - 1);
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.PushDe();
        builder.LoadDeAbsolute(box.OriginXLow);
        builder.AddHlDe();
        builder.PopDe();
        builder.LoadAFromL();
        builder.AndImmediate(TileSize - 1);
        builder.Emit(0x83); // ADD A,E
        EmitTilesCoveredFromSum(builder);
        builder.StoreA(box.ColumnCount);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        if (camera.IsUsed)
        {
            builder.LoadDeAbsolute(camera.Ram.CameraEdges.Required().LeftSource);
            builder.AddHlDe();
            if (camera.LeftSourceOffset != 0)
            {
                builder.LoadDe((ushort)-camera.LeftSourceOffset);
                builder.AddHlDe();
            }
        }

        context.Hardware.EmitHlModulo(map.Width, ActiveWidth, signed: true);
        builder.StoreHlAbsolute(box.ColumnLow);
    }

    private void EmitRowsAnswer(IZ80FamilyCodeBuilder builder)
    {
        builder.LoadA(Touch.Mask);
        builder.LoadHFromA();
        builder.LoadA(Touch.FirstColumn);
        builder.LoadLFromA();
        builder.Return();
    }

    private void EmitRowsHit(IZ80FamilyCodeBuilder builder, string hit, string rowEnd)
    {
        builder.Label(hit);
        builder.PushHl();
        builder.LoadHl(Touch.Mask);
        builder.LoadA(Touch.RowBit);
        builder.Emit(0xB6); // OR (HL)
        builder.Emit(0x77); // LD (HL),A
        Portable2DZ80FamilyTileTouch.EmitFirstColumn(builder, ram.Collision.Required().ColumnCount, 0x90, Touch.FirstColumn); // SUB B
        builder.PopHl();
        builder.JumpAbsolute(rowEnd);
    }

    private static void EmitRestoreBank(MasterSystemLoweringContext context)
    {
        if (context.Hardware.IsDataBanked(FlagRowsLabel))
        {
            context.Hardware.EmitRestoreFlowBank();
        }
    }

    private static void EmitTilesCovered(IZ80FamilyCodeBuilder builder)
    {
        builder.LoadAFromL();
        builder.AndImmediate(TileSize - 1);
        builder.Emit(0x83); // ADD A,E
        EmitTilesCoveredFromSum(builder);
    }

    private static void EmitTilesCoveredFromSum(IZ80FamilyCodeBuilder builder)
    {
        builder.Emit(0x1F); // RRA
        builder.Emit(0xCB, 0x3F); // SRL A
        builder.Emit(0xCB, 0x3F); // SRL A
        builder.IncrementA();
    }

    private static void EmitBoundedSpan(IZ80FamilyCodeBuilder builder, int tiles, string none, ushort? size, List<Action> coldBlocks)
    {
        var clamp = builder.CreateLabel("collision_span_clamp");
        var fits = builder.CreateLabel("collision_span_fits");
        var outside = builder.CreateLabel("collision_span_outside");
        var done = builder.CreateLabel("collision_span_done");
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        for (var shift = 0; shift < SdkAabbWorldTiles.Shift; shift++)
        {
            builder.Emit(0xCB, 0x3C); // SRL H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        if (tiles <= byte.MaxValue)
        {
            builder.LoadAFromH();
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xC2, outside); // JP NZ
        }

        builder.Label(clamp);
        if (tiles <= byte.MaxValue)
        {
            EmitTilesByteToA(builder, tiles, size, high: false);
            builder.Emit(0x95); // SUB L
            builder.JumpAbsolute(0xDA, none); // JP C
            builder.JumpAbsolute(0xCA, none); // JP Z
        }
        else
        {
            builder.PushHl();
            EmitTilesByteToA(builder, tiles, size, high: false);
            builder.Emit(0x95); // SUB L
            builder.LoadLFromA();
            EmitTilesByteToA(builder, tiles, size, high: true);
            builder.Emit(0x9C); // SBC A,H
            builder.LoadAFromL();
            builder.PopHl();
            builder.JumpAbsolute(0xDA, outside); // JP C
            builder.JumpRelative(0x20, fits); // JR NZ
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, outside); // JP Z
        }

        builder.Emit(0xBB); // CP E
        builder.JumpRelative(0x38, done); // JR C
        builder.Label(fits);
        builder.LoadAFromE();
        builder.Label(done);

        coldBlocks.Add(() =>
        {
            builder.Label(outside);
            builder.LoadAFromH();
            builder.CompareImmediate(0x1F);
            builder.JumpAbsolute(0xC2, none); // JP NZ
            builder.LoadAFromL();
            builder.Emit(0xED, 0x44); // NEG
            builder.JumpAbsolute(0xCA, none); // JP Z
            builder.Emit(0xBB); // CP E
            builder.JumpAbsolute(0xD2, none); // JP NC
            builder.LoadDFromA();
            builder.LoadAFromE();
            builder.Emit(0x92); // SUB D
            builder.LoadEFromA();
            builder.LoadHl(0);
            builder.JumpAbsolute(clamp);
        });
    }

    private static void EmitTilesByteToA(IZ80FamilyCodeBuilder builder, int tiles, ushort? size, bool high)
    {
        if (size is { } address)
        {
            builder.LoadA((ushort)(high ? address + 1 : address));
            return;
        }

        builder.LoadAImmediate((byte)(high ? tiles >> 8 : tiles & 0xFF));
    }

    private void EmitWrapToActive(MasterSystemLoweringContext context, int count, int max)
    {
        if (ActiveWidth is not { } width)
        {
            EmitWrap(context.Builder, count, max);
            return;
        }

        context.Hardware.EmitHlModulo(count, width);
    }

    private static void EmitRowFromCamera(IZ80FamilyCodeBuilder builder, Portable2DMasterSystemRam.CameraBlock cam, SdkAabbRepeatingRows rows)
    {
        builder.LoadDeAbsolute(cam.YLow);
        builder.Emit(0x7B); // LD A,E
        builder.AndImmediate(0xF8);
        builder.LoadEFromA();
        builder.Emit(0xB7); // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        builder.LoadA(cam.TopSource);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        if (rows.WrapsByMask)
        {
            builder.LoadAFromL();
            builder.AndImmediate((byte)(rows.Height - 1));
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
            return;
        }

        builder.LoadDe((ushort)rows.Bias);
        builder.AddHlDe();
        EmitWrap(builder, rows.Height, rows.Maximum);
    }

    private static void EmitWrap(IZ80FamilyCodeBuilder builder, int count, int max)
    {
        var step = 0;
        while ((count << (step + 1)) <= max)
        {
            step++;
        }

        for (; step >= 0; step--)
        {
            builder.LoadDe((ushort)(count << step));
            builder.Emit(0xB7); // OR A
            builder.Emit(0xED, 0x52); // SBC HL,DE
            builder.Emit(0x30, 0x01); // JR NC,+1
            builder.AddHlDe();
        }
    }

    private readonly record struct ProbeMode(bool FromCameraColumn, bool RowsFromCamera = false, bool ReadsKind = false, bool Rows = false)
    {
        internal string Label => $"collision_probe{(FromCameraColumn ? "_camera" : "")}{(RowsFromCamera ? "_camera_rows" : "")}{(ReadsKind ? "_kind" : "")}{(Rows ? "_rows" : "")}";

        internal string WordLabel => $"{Label}_word";

        // A query of a world's box takes its X in HL; a camera's and a read of a kind find theirs in RAM.
        internal bool ReadsOriginX => FromCameraColumn || ReadsKind;

        // The last row, from which a hit counts the row it answers, unless it answers the kind.
        internal bool StoresRowEnd => RowsFromCamera || !ReadsKind;
    }

    private sealed record Query(SdkAabbQuery Neutral, ProbeMode Mode)
    {
        internal WorldTileFlags Flags => Neutral.Flags;

        internal static Query Of(SdkAabbQuery neutral, SdkAabbBoxCoordinates coordinates) =>
            new(neutral, new ProbeMode(
                FromCameraColumn: coordinates.IsCameraRelative,
                RowsFromCamera: coordinates.Rows == SdkAabbRows.Camera,
                ReadsKind: neutral.ReadsKind));
    }

    private sealed class MasterSystemTileTouchPrimitives(
        MasterSystemLoweringContext context,
        Portable2DMasterSystemTileChanges tileChanges,
        Portable2DMasterSystemRam ram) : IPortable2DZ80FamilyTileTouchPrimitives
    {
        private Portable2DMasterSystemRam.CollisionBlock Box => ram.Collision.Required();

        private Portable2DMasterSystemRam.TileChangeScratchBlock Scratch => ram.TileChangeScratch.Required();

        public IZ80FamilyCodeBuilder Builder => context.Builder;

        public bool ReadsChangedCells => tileChanges.ReadsChangedCells;

        public string? KindFixupLabel => tileChanges.KindFixupLabel;

        public ushort CountAddress => ram.TileChanges.Required().Count;

        public ushort XLowAddress => Scratch.XLow;

        public ushort YLowAddress => Scratch.YLow;

        public ushort WidthLess1Address => Scratch.WidthLess1;

        public ushort HeightLess1Address => Scratch.HeightLess1;

        public ushort CornerXLowAddress => Scratch.CornerXLow;

        public ushort CornerYLowAddress => Scratch.CornerYLow;

        public ushort EndXLowAddress => Scratch.EndXLow;

        public ushort EndYLowAddress => Scratch.EndYLow;

        public ushort MaskAddress => Scratch.Mask;

        public ushort ModeAddress => Scratch.Mode;

        public void EmitWordToAddress(SdkWordExpression value, ushort address)
        {
            context.Expressions.EmitWordExpressionToHl(value, 0);
            Builder.StoreHlAbsolute(address);
        }

        public void EmitByteToA(SdkByteExpression value) => context.Expressions.EmitByteExpressionToA(value);

        public void EmitJumpUnlessChangeOnRows(int heightLess1, string none) =>
            tileChanges.EmitJumpUnlessChangeOnRows(heightLess1, none);

        public void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap) =>
            tileChanges.EmitJumpUnlessRangeOverlapsChangeColumns(none, overlap);

        public void EmitLocateAndWorldFlagsRoutines() =>
            tileChanges.EmitLocateAndFlagRoutines();

        public void EmitKindRowsRoutine()
        {
            Builder.LoadHlAbsolute(Scratch.XLow);
            Builder.StoreHlAbsolute(Box.OriginXLow);
            Builder.LoadHlAbsolute(Scratch.YLow);
            Builder.StoreHlAbsolute(Box.OriginYLow);
            Builder.LoadAImmediate(WorldTileKinds.Mask);
            Builder.JumpAbsolute(RowsProbeLabel);
        }

        public void EmitJumpWhileNoWorldActive(string none)
        {
        }
    }
}
