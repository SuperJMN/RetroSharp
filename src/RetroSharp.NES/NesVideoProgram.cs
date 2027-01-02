namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A NES program ready to build: its lowered syntax, the tenant of its object pattern table
/// (<see cref="ObjectPatterns"/>), the background a library's static setup leaves it (<see cref="BackgroundImage"/>).
/// </summary>
internal sealed partial class NesVideoProgram : ILocalProgram
{
    public const int FirstSpriteTile = NesObjectPatternTable.FirstTile;

    private string BaseDirectory { get; init; } = Directory.GetCurrentDirectory();

    /// <summary>The background the static setup leaves the boot to load, as plain data.</summary>
    internal NesBackgroundImage BackgroundImage { get; private set; } = null!;

    public MachineExtensionSet<NesMachineExtension> MachineExtensions { get; private init; } = MachineExtensionSet<NesMachineExtension>.Empty;

    public bool BootHoldsRendering => BackgroundImage.BootHoldsRendering;
    public bool StreamsColumnsAtRuntime { get; set; }

    /// <summary>The language warnings of the program, which the build report lists with its performance warnings.</summary>
    internal IReadOnlyList<Diagnostic> LanguageWarnings { get; private set; } = [];

    internal ProgramLocations Locations { get; set; } = ProgramLocations.None;

    internal bool WritesCellPalettes => BackgroundImage.WritesCellPalettes;

    internal CellWriteUsage CellWrites { get; private set; }

    /// <summary>
    /// Whether the program calls the cartridge RAM's hardware work, as <c>Save</c> does (<see cref="BatteryRamWork.IsCalledBy"/>),
    /// and so gets the MMC3 board with battery-backed PRG-RAM (<see cref="NesBatteryRam"/>).
    /// </summary>
    internal bool SavesProgress => savesProgress ??= BatteryRamWork.IsCalledBy(Functions, TargetIntrinsics);

    private bool? savesProgress;

    /// <summary>Whether the program writes shadow OAM entries directly through <c>sprite_entry_set</c> (#4823).</summary>
    internal bool WritesSpriteEntries => writesSpriteEntries ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.SetSpriteEntry);

    private bool? writesSpriteEntries;

    /// <summary>Whether the program writes palette bytes through <c>vblank_palette_write</c> (#4825).</summary>
    internal bool WritesPalette => writesPalette ??= TargetIntrinsicResolver.UsesPalette(Functions, TargetIntrinsics);

    private bool? writesPalette;

    /// <summary>Whether the program writes background scroll through <c>vblank_scroll_set</c> (#4818).</summary>
    internal bool SetsVBlankScroll => setsVBlankScroll ??=
        TargetIntrinsicResolver.Calls(Functions, TargetIntrinsics, TargetIntrinsicOperation.SetScroll);

    private bool? setsVBlankScroll;

    /// <summary>The tenant of the object pattern table, which compiles and places the program's object art.</summary>
    internal INesObjectPatterns ObjectPatterns { get; private init; } = new NesNoObjectPatterns();

    /// <summary>The 2 KiB CHR banks MMC3 R1 shows from tile 128 of the object pattern table (even 1 KiB page base, #4570).</summary>
    internal IReadOnlyList<(int ChrPage, byte[] TileData)> ObjectWindowBanks => objectWindowBanks;

    /// <summary>The 2 KiB CHR banks MMC3 R0 shows from tile 0 of the object pattern table (even 1 KiB page base, #4571).</summary>
    internal IReadOnlyList<(int ChrPage, byte[] TileData)> ObjectBanks => objectBanks;

    /// <summary>Whether frames switch MMC3 R0 among <see cref="ObjectBanks"/> (#4571).</summary>
    internal bool SwitchesObjectBanks => objectBanks.Count > 0;

    private readonly List<(int ChrPage, byte[] TileData)> objectWindowBanks = [];
    private readonly List<(int ChrPage, byte[] TileData)> objectBanks = [];

    /// <summary>Total power-of-two CHR-ROM size required for the resident object patterns, background tile sets, and the R1 and R0 object banks.</summary>
    internal int RequiredChrRomSize
    {
        get
        {
            var bgEndPages = BackgroundImage.ChrPagesEnd;
            var spriteEndPages = 4;
            foreach (var bank in objectWindowBanks.Concat(objectBanks))
            {
                spriteEndPages = Math.Max(spriteEndPages, bank.ChrPage + 2);
            }

            var requiredBytes = Math.Max(bgEndPages, spriteEndPages) * 1_024;
            var cartridgeBytes = 8 * 1_024;
            while (cartridgeBytes < requiredBytes)
            {
                cartridgeBytes *= 2;
            }

            return cartridgeBytes;
        }
    }

    public required ProgramFunctions Functions { get; set; }

    public required IReadOnlyDictionary<string, EnumSyntax> Enums { get; init; }

    public required IReadOnlyDictionary<string, StructSyntax> Structs { get; init; }

    /// <summary>What the program's declarations are, which a message spells them by.</summary>
    public required IReadOnlyList<DeclarationSymbol> Declarations { get; init; }

    /// <summary>The group of the storage report each type is in (<see cref="SdkProgramIndex.StorageGroupTypes"/>).</summary>
    public required IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes { get; init; }

    public required IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; init; }

    public BankReadWork BankReadWork { get; private set; } = BankReadWork.Empty;

    public required BlockSyntax MainBlock { get; set; }

    public required TargetIntrinsicCatalog TargetIntrinsics { get; init; }

    public required SdkResourceDeclarationRegistry ResourceDeclarations { get; init; }

    /// <summary>The bodies emitted once and the calls that enter them.</summary>
    public SharedBodyPlan SharedBodyPlan { get; set; } = SharedBodyPlan.None;

    /// <summary>What the decision chose for each void function with two copies or more, for the build report.</summary>
    public IReadOnlyList<SharedBodyChoice> SharedBodies { get; set; } = [];

    /// <summary>The per-call cycle price <see cref="SharedBodyPlan"/> was planned with (<see cref="LanguageFrontend.PlainCallCycles"/> for fixed builds, <see cref="NesPrgLinker.FarCallCycles"/> for code-banked builds).</summary>
    public int SharedBodyCallCycles { get; private set; } = LanguageFrontend.PlainCallCycles;

    /// <summary>The shared-body RAM room <see cref="SharedBodyPlan"/> was planned with.</summary>
    internal SharedBodyRoom SharedBodyRoom { get; private set; } = SharedBodyRoom.All;

    /// <summary>The battery-RAM partition size (<see cref="NesBatteryRam.Bytes"/> or <see cref="NesBatteryRam.PartitionedSaveBytes"/>) that <see cref="Functions"/> and <see cref="SharedBodyPlan"/> were resolved against.</summary>
    internal int BatteryRamBytes { get; private set; } = NesBatteryRam.Bytes;

    private sealed record PlannedSharedBodies(
        SharedBodyPlan Plan,
        IReadOnlyList<SharedBodyChoice> Choices);

    private readonly HashSet<string> validatedExtensionIds = new(StringComparer.Ordinal);
    internal required IFrontendProgram Frontend { get; init; }
    private SdkProgramIndex? activeProgramIndex;
    private IReadOnlyList<Diagnostic> baseLanguageWarnings = [];
    private Dictionary<int, SdkProgramIndex>? resolvedByBatteryRamBytes;
    private Dictionary<(SharedBodyRoom Room, int CallCycles, SdkProgramIndex Index), PlannedSharedBodies>? plannedSharedBodies;

    internal static NesVideoProgram FromPreparedProgram(
        IFrontendProgram prepared,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable> generatedRomTables,
        SharedBodyRoom sharedBodyRoom = SharedBodyRoom.All,
        int sharedBodyCallCycles = LanguageFrontend.PlainCallCycles,
        MachineExtensionSet<NesMachineExtension>? machineExtensions = null)
    {
        var programIndex = prepared.ProgramIndex;
        var targetIntrinsics = prepared.TargetIntrinsics;
        var resourceDeclarations = prepared.ResourceDeclarations;
        ValidateReservedAttributes(prepared.LoweredProgram.Functions);
        programIndex.Require();
        var main = programIndex.Main!;
        var functions = programIndex.Functions;
        var enums = programIndex.Enums;
        var structs = programIndex.Structs;
        var fullBaseDirectory = Path.GetFullPath(prepared.BaseDirectory ?? Directory.GetCurrentDirectory());
        var initialWarnings = prepared.Warnings;

        var validatedRomTables = CompilerGeneratedRomTable.Validate(generatedRomTables, functions, enums);
        var result = new NesVideoProgram
        {
            BaseDirectory = fullBaseDirectory,
            LanguageWarnings = initialWarnings,
            baseLanguageWarnings = initialWarnings,
            Frontend = prepared,
            Functions = functions,
            Enums = enums,
            Structs = structs,
            Declarations = programIndex.Declarations,
            StorageGroupTypes = programIndex.StorageGroupTypes,
            GeneratedRomTables = validatedRomTables,
            MainBlock = main.Block,
            TargetIntrinsics = targetIntrinsics,
            ResourceDeclarations = resourceDeclarations,
            MachineExtensions = machineExtensions ?? MachineExtensionSet<NesMachineExtension>.Empty,
            ObjectPatterns = CreateObjectPatterns(
                machineExtensions,
                new NesObjectPatternSetup(main.Block, functions, targetIntrinsics, resourceDeclarations, fullBaseDirectory)),
        };

        var backgroundSetup = new NesBackgroundSetup(fullBaseDirectory, result.ObjectPatterns);
        result.BackgroundImage = result.MachineExtensions.SelectSingleOrDefault(
            extension => extension.CreateBackgroundImage(backgroundSetup), "NES background image") ?? NesBackgroundImage.Blank();
        // Setup reports malformed resource calls by their public names before the bank walk expands helpers.
        result.BankReadWork = BankReadWork.Find(functions, targetIntrinsics, resourceDeclarations, validatedRomTables, prepared.ImportedRomTables);
        result.ScrollSchedule = result.BackgroundImage.PrepareSchedule();
        result.ValidatePreparedProgram();

        // The placed palettes determine the constants that ResolveProgramIndex substitutes.
        result.PlaceObjectPatterns();
        result.ReplanSharedBodies(sharedBodyRoom, sharedBodyCallCycles, NesBatteryRam.Bytes);

        return result;
    }

    /// <summary>
    /// Resolves <c>battery_ram_bytes</c> against <paramref name="batteryRamBytes"/> and replans shared user bodies
    /// and the dependent SDK program/frame-boundary state in place when linking promotes to banked R6
    /// (<see cref="NesPrgLinker.FarCallCycles"/>), changes the Save partition, or shrinks <see cref="SharedBodyRoom"/>,
    /// preserving all already-loaded scenes, sprites, palettes and validated operations.
    /// </summary>
    internal void ReplanSharedBodies(SharedBodyRoom sharedBodyRoom, int sharedBodyCallCycles, int batteryRamBytes)
    {
        if (activeProgramIndex is not null
            && SharedBodyRoom == sharedBodyRoom
            && SharedBodyCallCycles == sharedBodyCallCycles
            && BatteryRamBytes == batteryRamBytes)
        {
            return;
        }

        var resolvedIndex = ResolveProgramIndex(batteryRamBytes);
        if (activeProgramIndex is not null
            && ReferenceEquals(resolvedIndex, activeProgramIndex)
            && SharedBodyPlan.Choices.Count == 0)
        {
            SharedBodyRoom = sharedBodyRoom;
            SharedBodyCallCycles = sharedBodyCallCycles;
            BatteryRamBytes = batteryRamBytes;
            return;
        }

        var planKey = (sharedBodyRoom, sharedBodyCallCycles, resolvedIndex);
        if (plannedSharedBodies is null || !plannedSharedBodies.TryGetValue(planKey, out var planned))
        {
            var (sharedBodyPlan, sharedBodies) = Frontend.PlanSharedBodies(
                resolvedIndex,
                new(sharedBodyCallCycles),
                sharedBodyRoom,
                GeneratedRomTables.Keys);
            planned = new PlannedSharedBodies(sharedBodyPlan, sharedBodies);
            (plannedSharedBodies ??= [])[planKey] = planned;
        }

        activeProgramIndex = resolvedIndex;
        Functions = resolvedIndex.Functions;
        MainBlock = resolvedIndex.Main!.Block;
        SharedBodyPlan = planned.Plan;
        SharedBodies = planned.Choices;
        SharedBodyCallCycles = sharedBodyCallCycles;
        SharedBodyRoom = sharedBodyRoom;
        BatteryRamBytes = batteryRamBytes;
        var transfers = MachineExtensions.SelectSingleOrDefault(
            extension => extension.SelectProgram(resolvedIndex, SharedBodyPlan, BackgroundImage.MapCount != 0),
            "NES name-table transfers");
        CellWrites = transfers ?? CellWriteUsage.FromIntrinsics(
            MainBlock, Functions, SharedBodyPlan, ResourceDeclarations, TargetIntrinsics);

        ApplySharedBodyDependentState();
    }

    // The program with the values the NES decided before lowering it: battery_ram_bytes, against batteryRamBytes, and
    // those of the sprite effects' palette (ObjectPatterns.Value), so a program whose Flash and Glow blink
    // compiles none of the source that writes their colors, and keeps no palette upload in its vertical blanks.
    private SdkProgramIndex ResolveProgramIndex(int batteryRamBytes)
    {
        if (resolvedByBatteryRamBytes is not null && resolvedByBatteryRamBytes.TryGetValue(batteryRamBytes, out var cached))
        {
            return cached;
        }

        var resolvedProgram = TargetIntrinsicResolver.SubstituteValues(
            Frontend.LoweredProgram,
            TargetIntrinsics,
            intrinsic => BatteryRamWork.Size(intrinsic, batteryRamBytes) ?? ObjectPatterns.Value(intrinsic));
        var resolvedIndex = ReferenceEquals(resolvedProgram, Frontend.LoweredProgram)
            ? Frontend.ProgramIndex
            : Frontend.ProgramIndex.WithProgram(resolvedProgram);
        (resolvedByBatteryRamBytes ??= [])[batteryRamBytes] = resolvedIndex;
        return resolvedIndex;
    }

    private void ApplySharedBodyDependentState()
    {
        LanguageWarnings = [.. baseLanguageWarnings, .. ObjectPatterns.PaletteWarnings];

        WaitsForFrames = TargetIntrinsicResolver.EmitsStatement(
            MainBlock, Functions, SharedBodyPlan, ResourceDeclarations, TargetIntrinsics, TargetIntrinsicOperation.WaitVBlank);
        if (ScrollSchedule is { Split: not null } schedule && BackgroundImage.CoversSplit)
        {
            ScrollSchedule = schedule with { PageMayCoverRows = true };
        }
    }

    // The __rs_nes_ attribute prefix is the compiler's, so user source cannot use it.
    private static void ValidateReservedAttributes(IEnumerable<FunctionSyntax> functions)
    {
        foreach (var function in functions.Where(function => !function.IsCompilerGenerated))
        {
            var reserved = function.Attributes.FirstOrDefault(attribute =>
                attribute.Name.StartsWith("__rs_nes_", StringComparison.Ordinal));
            if (reserved is not null)
            {
                throw Diagnostics.Error(reserved.Span, DiagnosticCodes.ReservedName,
                    $"The NES compiler reserves '[{reserved.Name}]'. Remove this attribute from the function.");
            }
        }
    }

    internal bool WaitsForFrames { get; private set; }
    // Validates the program against its machine extensions, given the scenes it activates: the setup's, or the run time's.
    internal void ValidatePreparedProgram(MachineExtensionSet<NesMachineExtension>? extensions = null)
    {
        var activeExtensions = extensions ?? MachineExtensions;
        if (activeExtensions.IsEmpty)
        {
            return;
        }

        var validationContext = new NesProgramValidationContext(
            BackgroundImage.MapCount,
            BackgroundImage.RequiresR6,
            NesFramePlan.NtscCpuCyclesPerVideoSafeWindow,
            NesFramePlan.OamDmaCycles,
            ScrollSchedule?.VideoSafeCycles ?? 0);
        foreach (var extension in activeExtensions.Extensions)
        {
            if (validatedExtensionIds.Add(extension.Id))
            {
                extension.ValidateProgram(validationContext);
            }
        }
    }

    internal NesScrollSchedule? ScrollSchedule { get; private set; }

    /// <summary>The whole rows kept in the name tables, across the split or at the foot of the first table.</summary>
    internal IReadOnlyList<(ushort Address, int Offset, int Count)> SplitRuns => ScrollSchedule?.Split is { } split
        ? split.SplitRuns()
        : [((ushort)(0x2000 + BackgroundImage.PlayfieldRows * 32), 0, (NesTarget.Capabilities.ScreenTiles.Height - BackgroundImage.PlayfieldRows) * 32)];

    /// <summary>Activation skips these 32-byte runs to keep the rows visible from the first picture.</summary>
    internal IReadOnlyList<(int First, int Count)> SplitChunks =>
        [.. SplitRuns.Where(run => run.Count != 0).OrderBy(run => run.Address).Select(run => ((run.Address - 0x2000) / 32, run.Count / 32))];

    // The tenant of the object pattern table the program's machine extensions create, or none.
    private static INesObjectPatterns CreateObjectPatterns(
        MachineExtensionSet<NesMachineExtension>? machineExtensions,
        NesObjectPatternSetup setup) =>
        machineExtensions?.SelectSingleOrDefault(extension => extension.CreateObjectPatterns(setup), "NES object patterns")
        ?? new NesNoObjectPatterns();

    // Places the object patterns once the palettes recoloured them, then gives CHR pages to the sets MMC3 R1 shows per
    // map, after the background tile sets' pages with the first on page 2, and to the banks MMC3 R0 shows: the first
    // on page 0, the rest on the next even pages.
    private void PlaceObjectPatterns()
    {
        ObjectPatterns.Place(BackgroundImage);
        objectWindowBanks.Clear();
        objectBanks.Clear();

        var nextExtraEvenPage = (BackgroundImage.ChrPagesEnd + 1) & ~1;

        if (BackgroundImage.MapCount != 0)
        {
            var windowPages = new Dictionary<string, int>(StringComparer.Ordinal);
            if (ObjectPatterns.WindowSets.Count != 0)
            {
                var pageBySet = new Dictionary<int, int>();
                foreach (var key in BackgroundImage.WindowKeys)
                {
                    if (ObjectPatterns.WindowSetOf(key) is not { } set)
                    {
                        windowPages[key] = 2;
                        continue;
                    }

                    if (!pageBySet.TryGetValue(set, out var page))
                    {
                        if (objectWindowBanks.Count == 0)
                        {
                            page = 2;
                        }
                        else
                        {
                            page = nextExtraEvenPage;
                            nextExtraEvenPage += 2;
                        }

                        pageBySet[set] = page;
                        objectWindowBanks.Add((page, ObjectPatterns.WindowSets[set]));
                    }

                    windowPages[key] = page;
                }
            }

            BackgroundImage.PlaceWindows(windowPages);
        }

        if (ObjectPatterns.SpillPatterns.Length > 0)
        {
            objectWindowBanks.Add((2, ObjectPatterns.SpillPatterns));
        }

        for (var index = 0; index < ObjectPatterns.BankedPatterns.Count; index++)
        {
            var banks = ObjectPatterns.BankedPatterns[index].Banks;
            var pages = new int[banks.Count];
            for (var bank = 0; bank < banks.Count; bank++)
            {
                pages[bank] = bank == 0 ? 0 : nextExtraEvenPage;
                if (bank > 0)
                {
                    nextExtraEvenPage += 2;
                }
            }

            ObjectPatterns.PlaceBanks(index, pages);
            for (var bank = 0; bank < banks.Count; bank++)
            {
                objectBanks.Add((pages[bank], banks[bank]));
            }
        }
    }
}
