namespace RetroSharp.NES;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>One frame along a statically bounded 6502 call chain, with the bytes it keeps on the stack at peak.</summary>
internal sealed record NesStackFrame(string Name, int Bytes, int TransientBytes);

/// <summary>
/// Build-time upper bound of the NES 6502 hardware stack (<see cref="NesRuntimeMemoryLayout.Stack"/>), proved over
/// the linked PRG image: the deepest mainline path (return addresses, expression transients, bank veneers and linked
/// runtime subroutines) plus the enabled interrupt handlers' hardware frames and bodies.
/// </summary>
internal sealed record NesStackUsage(
    int MainBytes,
    int NmiBytes,
    int IrqBytes,
    int TotalBytes,
    int CapacityBytes,
    IReadOnlyList<NesStackFrame> DeepestMainChain,
    IReadOnlyList<NesStackFrame> DeepestNmiChain,
    IReadOnlyList<NesStackFrame> DeepestIrqChain)
{
    internal static NesStackUsage Empty { get; } = new(
        MainBytes: 0,
        NmiBytes: 0,
        IrqBytes: 0,
        TotalBytes: 0,
        CapacityBytes: NesRuntimeMemoryLayout.Stack.Length,
        DeepestMainChain: [],
        DeepestNmiChain: [],
        DeepestIrqChain: []);

    internal IReadOnlyList<string> DeepestCallChain =>
        DeepestMainChain.Select(frame => frame.Name).ToArray();

    internal string FormatCallChainDetail()
    {
        var mainPath = DeepestMainChain.Count > 0
            ? string.Join(" -> ", DeepestMainChain.Select(frame => frame.Name))
            : "Main";
        var parts = new List<string>
        {
            $"{mainPath} ({CapacityResources.Quantity(MainBytes, CapacityResources.ByteUnit)})",
        };
        if (NmiBytes > 0)
        {
            var nmiLabel = DeepestNmiChain.Count > 1
                ? $"NMI handler ({string.Join(" -> ", DeepestNmiChain.Select(frame => frame.Name))}, {CapacityResources.Quantity(NmiBytes, CapacityResources.ByteUnit)})"
                : $"NMI handler ({CapacityResources.Quantity(NmiBytes, CapacityResources.ByteUnit)})";
            parts.Add(nmiLabel);
        }

        if (IrqBytes > 0)
        {
            var irqLabel = DeepestIrqChain.Count > 1
                ? $"IRQ handler ({string.Join(" -> ", DeepestIrqChain.Select(frame => frame.Name))}, {CapacityResources.Quantity(IrqBytes, CapacityResources.ByteUnit)})"
                : $"IRQ handler ({CapacityResources.Quantity(IrqBytes, CapacityResources.ByteUnit)})";
            parts.Add(irqLabel);
        }

        return $"Deepest call chain: {string.Join(" + ", parts)}.";
    }
}

/// <summary>
/// Proves a static upper bound on 6502 hardware stack usage across the linked PRG image (fixed PRG and banked R6
/// segments). Walks only reachable instructions from the hardware entry vectors (Reset, NMI when enabled, MMC3 IRQ
/// when a scroll split arms it), follows linker-supplied bank veneer transitions, tracks exact stack depth across
/// <c>PHA</c>/<c>PLA</c>/<c>PHP</c>/<c>PLP</c>/<c>JSR</c>/<c>RTS</c>/<c>RTI</c>, and rejects programs whose bound
/// exceeds <see cref="NesRuntimeMemoryLayout.Stack"/>.
/// </summary>
internal static class NesStackDepthAnalyzer
{
    private const int CallReturnBytes = 2;
    private const int InterruptHardwareFrameBytes = 3;

    private enum RoutineKind
    {
        Reset,
        Subroutine,
        Interrupt,
    }

    private enum OpcodeKind : byte
    {
        Illegal = 0,
        Normal,
        Push,
        Pull,
        ResetStack,
        Branch,
        JumpAbsolute,
        CallSubroutine,
        ReturnSubroutine,
        ReturnInterrupt,
        Unsupported,
    }

    private readonly record struct InstructionInfo(OpcodeKind Kind, byte Length);

    private sealed record RoutineResult(
        int MaxDepth,
        bool Returns,
        bool EnablesInterrupts,
        IReadOnlyList<NesStackFrame> DeepestChain)
    {
        /// <summary>The routine and non-fixed window this routine or a callee runs in, if any.</summary>
        public (string Routine, string Window)? RunsOutsideFixedPrg { get; init; }
    }

    private static readonly InstructionInfo[] Opcodes = BuildOpcodeTable();

    internal static NesStackUsage Analyze(
        NesPrgLinkResult linkedPrg,
        NesCartridgeLayout layout,
        bool usesNmiHandler,
        bool usesIrqHandler,
        IReadOnlyDictionary<string, string> sharedUserBodyNames,
        ushort? trackedFlag)
    {
        ArgumentNullException.ThrowIfNull(linkedPrg);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(sharedUserBodyNames);

        var image = new LinkedPrgImage(
            layout.FixedRuntimeCpuBaseAddress,
            linkedPrg.FixedBytes,
            linkedPrg.PinnedR7Code,
            linkedPrg.ProgramSegments,
            linkedPrg.VeneerJumpTargets,
            linkedPrg.VeneerCallTargets,
            BuildRoutineNames(linkedPrg.Symbols, sharedUserBodyNames),
            trackedFlag);

        var resetLabel = layout.EmitMmc3Foundation
            ? NesFixedRuntimeEmitter.Mmc3ResetLabel
            : NesFixedRuntimeEmitter.FixedRuntimeEntryLabel;
        var resetEntry = LocationOf(linkedPrg.Symbols, resetLabel);
        var main = image.AnalyzeRoutine(resetEntry, RoutineKind.Reset, "Main");

        RoutineResult? nmi = null;
        if (usesNmiHandler)
        {
            var nmiEntry = LocationOf(linkedPrg.Symbols, NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel);
            nmi = image.AnalyzeRoutine(nmiEntry, RoutineKind.Interrupt, NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel);
            if (nmi.EnablesInterrupts)
            {
                throw new InternalCompilerError(
                    $"NES stack analyzer forbids CLI inside NMI handler '{NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel}' or its callees.");
            }

            RequireFixedResidence(nmi, NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel);
        }

        RoutineResult? irq = null;
        if (usesIrqHandler)
        {
            var irqEntry = LocationOf(linkedPrg.Symbols, NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel);
            irq = image.AnalyzeRoutine(irqEntry, RoutineKind.Interrupt, NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel);
            if (irq.EnablesInterrupts)
            {
                throw new InternalCompilerError(
                    $"NES stack analyzer forbids CLI inside IRQ handler '{NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel}' or its callees.");
            }

            RequireFixedResidence(irq, NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel);
        }

        var mainBytes = main.MaxDepth;
        var nmiBytes = nmi is null ? 0 : InterruptHardwareFrameBytes + nmi.MaxDepth;
        var irqBytes = irq is null ? 0 : InterruptHardwareFrameBytes + irq.MaxDepth;
        var totalBytes = checked(mainBytes + nmiBytes + irqBytes);
        var capacityBytes = NesRuntimeMemoryLayout.Stack.Length;

        var usage = new NesStackUsage(
            mainBytes,
            nmiBytes,
            irqBytes,
            totalBytes,
            capacityBytes,
            main.DeepestChain,
            nmi is null ? [] : PrependInterruptFrame(nmi.DeepestChain),
            irq is null ? [] : PrependInterruptFrame(irq.DeepestChain));

        if (usage.TotalBytes > usage.CapacityBytes)
        {
            throw CapacityExceededException.Stack(
                NesRuntimeMemoryLayout.Map.Target,
                usage.TotalBytes,
                usage.CapacityBytes,
                usage.FormatCallChainDetail());
        }

        return usage;
    }

    // An interrupt may land while R6 holds any program/world bank or R7 holds a music bank, so a handler and its callees
    // must run exclusively from fixed PRG ($C000-$FFFF).
    private static void RequireFixedResidence(RoutineResult handler, string handlerLabel)
    {
        if (handler.RunsOutsideFixedPrg is var (routine, window))
        {
            throw new InternalCompilerError(
                $"NES interrupt handler '{handlerLabel}' reaches '{routine}' in {window}; an interrupt may land while that window holds another bank.");
        }
    }

    private static IReadOnlyList<NesStackFrame> PrependInterruptFrame(IReadOnlyList<NesStackFrame> chain)
    {
        if (chain.Count == 0)
        {
            return [];
        }

        var first = chain[0];
        var updated = new NesStackFrame[chain.Count];
        updated[0] = first with { Bytes = first.Bytes + InterruptHardwareFrameBytes };
        for (var index = 1; index < chain.Count; index++)
        {
            updated[index] = chain[index];
        }

        return updated;
    }

    private static NesCodeLocation LocationOf(IReadOnlyDictionary<string, NesPrgSymbol> symbols, string label)
    {
        if (!symbols.TryGetValue(label, out var symbol))
        {
            throw new InternalCompilerError($"NES stack analyzer could not find entry label '{label}'.");
        }

        return symbol.Location;
    }

    private static Dictionary<NesCodeLocation, string> BuildRoutineNames(
        IReadOnlyDictionary<string, NesPrgSymbol> symbols,
        IReadOnlyDictionary<string, string> sharedUserBodyNames)
    {
        var names = new Dictionary<NesCodeLocation, string>();
        // Register runtime labels first in deterministic order, then let authored user-function names win on shared addresses.
        foreach (var (label, symbol) in symbols.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var location = symbol.Location;
            names.TryAdd(location, label);
        }

        foreach (var (label, displayName) in sharedUserBodyNames)
        {
            if (symbols.TryGetValue(label, out var symbol))
            {
                var location = symbol.Location;
                names[location] = displayName;
            }
        }

        return names;
    }

    private sealed class LinkedPrgImage
    {
        private readonly ushort fixedBaseAddress;
        private readonly byte[] fixedBytes;
        private readonly NesLinkedProgramSegment? pinnedR7Code;
        private readonly Dictionary<int, NesLinkedProgramSegment> segmentsByBank;
        private readonly IReadOnlyDictionary<NesCodeLocation, NesCodeLocation> veneerJumpTargets;
        private readonly IReadOnlyDictionary<NesCodeLocation, NesCallVeneerTarget> veneerCallTargets;
        private readonly HashSet<NesCodeLocation> veneerCallEntries;
        private readonly Dictionary<NesCodeLocation, string> routineNames;
        private readonly ushort? trackedFlag;
        private readonly Dictionary<NesCodeLocation, RoutineResult> cache = [];
        private readonly HashSet<NesCodeLocation> active = [];
        private readonly List<string> activeNames = [];

        internal LinkedPrgImage(
            ushort fixedBaseAddress,
            byte[] fixedBytes,
            NesLinkedProgramSegment? pinnedR7Code,
            IReadOnlyList<NesLinkedProgramSegment> programSegments,
            IReadOnlyDictionary<NesCodeLocation, NesCodeLocation> veneerJumpTargets,
            IReadOnlyDictionary<NesCodeLocation, NesCallVeneerTarget> veneerCallTargets,
            Dictionary<NesCodeLocation, string> routineNames,
            ushort? trackedFlag)
        {
            this.fixedBaseAddress = fixedBaseAddress;
            this.fixedBytes = fixedBytes;
            this.pinnedR7Code = pinnedR7Code;
            segmentsByBank = programSegments.ToDictionary(segment => segment.PhysicalBank);
            this.veneerJumpTargets = veneerJumpTargets;
            this.veneerCallTargets = veneerCallTargets;
            veneerCallEntries = veneerCallTargets.Values.Select(veneer => veneer.Entry).ToHashSet();
            this.routineNames = routineNames;
            this.trackedFlag = trackedFlag;
        }

        internal RoutineResult AnalyzeRoutine(NesCodeLocation entry, RoutineKind kind, string displayName)
        {
            if (kind is RoutineKind.Subroutine && cache.TryGetValue(entry, out var cached))
            {
                return cached;
            }

            if (!active.Add(entry))
            {
                var cycle = string.Join(" -> ", activeNames.Append(displayName));
                throw new InternalCompilerError($"NES stack analyzer encountered a recursive call cycle: {cycle}.");
            }

            activeNames.Add(displayName);
            try
            {
                var result = WalkRoutine(entry, kind, displayName);
                if (kind is RoutineKind.Subroutine)
                {
                    cache[entry] = result;
                }

                return result;
            }
            finally
            {
                activeNames.RemoveAt(activeNames.Count - 1);
                active.Remove(entry);
            }
        }

        // Tracks only the flag a machine extension names (NesMachineExtension.StackTrackedFlag): a RAM byte the
        // main thread tests for zero again after a PHA so it pulls only on the branch that pushed; never written by NMI/IRQ.
        private readonly record struct WalkState(
            NesCodeLocation Location,
            byte TrackedFlagState,
            byte AccumulatorState,
            byte ZeroFlag);

        private const byte StateUnknown = 0;
        private const byte StateZero = 1;
        private const byte StateNonZero = 2;

        private RoutineResult WalkRoutine(NesCodeLocation entry, RoutineKind kind, string displayName)
        {
            var initialState = new WalkState(entry, StateUnknown, StateUnknown, StateUnknown);
            var visitedHeight = new Dictionary<WalkState, int> { [initialState] = 0 };
            var worklist = new Queue<WalkState>();
            worklist.Enqueue(initialState);

            var isCallVeneer = kind is RoutineKind.Subroutine && veneerCallEntries.Contains(entry);
            var maxDepth = 0;
            IReadOnlyList<NesStackFrame> deepestChain = [new NesStackFrame(displayName, 0, 0)];
            var returns = false;
            var enablesInterrupts = false;
            (string Routine, string Window)? runsOutsideFixedPrg = null;

            void Enqueue(WalkState target, int height)
            {
                if (height < 0)
                {
                    throw new InternalCompilerError(
                        $"NES stack analyzer detected stack underflow ({height} bytes) at {FormatLocation(target.Location)} in '{displayName}'.");
                }

                if (visitedHeight.TryGetValue(target, out var existing))
                {
                    if (existing != height)
                    {
                        throw new InternalCompilerError(
                            $"NES stack analyzer found inconsistent stack depth at {FormatLocation(target.Location)} in '{displayName}' ({existing} vs {height} bytes).");
                    }

                    return;
                }

                visitedHeight[target] = height;
                worklist.Enqueue(target);
            }

            while (worklist.Count > 0)
            {
                var state = worklist.Dequeue();
                var location = state.Location;
                var height = visitedHeight[state];
                if (height > maxDepth)
                {
                    maxDepth = height;
                    deepestChain = [new NesStackFrame(displayName, height, height)];
                }

                var (buffer, offset) = ResolveBuffer(location, displayName);
                if (location.PhysicalBank is { } r6Bank)
                {
                    runsOutsideFixedPrg ??= (displayName, $"switchable R6 bank {r6Bank}");
                }
                else if (pinnedR7Code is { } room && location.CpuAddress >= room.CpuAddress && location.CpuAddress < NesPinnedR7Room.End)
                {
                    runsOutsideFixedPrg ??= (displayName, "the pinned R7 room");
                }

                var opcode = buffer[offset];
                var info = Opcodes[opcode];
                if (info.Kind is OpcodeKind.Illegal or OpcodeKind.Unsupported)
                {
                    throw new InternalCompilerError(
                        $"NES stack analyzer encountered unsupported opcode ${opcode:X2} at {FormatLocation(location)} in '{displayName}'.");
                }

                if (offset + info.Length > buffer.Length)
                {
                    throw new InternalCompilerError(
                        $"NES stack analyzer ran past the end of its PRG section at {FormatLocation(location)} in '{displayName}'.");
                }

                var nextAddress = checked((ushort)(location.CpuAddress + info.Length));
                var nextLocation = location with { CpuAddress = nextAddress };

                switch (info.Kind)
                {
                    case OpcodeKind.Normal:
                        if (opcode == 0x58) // CLI
                        {
                            enablesInterrupts = true;
                        }

                        Enqueue(AdvanceNormalState(state, nextLocation, opcode, buffer, offset), height);
                        break;

                    case OpcodeKind.Push:
                        Enqueue(state with { Location = nextLocation }, height + 1);
                        break;

                    case OpcodeKind.Pull:
                        Enqueue(
                            state with
                            {
                                Location = nextLocation,
                                AccumulatorState = StateUnknown,
                                ZeroFlag = StateUnknown,
                            },
                            height - 1);
                        break;

                    case OpcodeKind.ResetStack:
                        if (kind is not RoutineKind.Reset
                            || offset < 2
                            || buffer[offset - 2] != 0xA2
                            || buffer[offset - 1] != 0xFF)
                        {
                            throw new InternalCompilerError(
                                $"NES stack analyzer encountered unexpected TXS at {FormatLocation(location)} in '{displayName}'.");
                        }

                        Enqueue(new WalkState(nextLocation, StateUnknown, StateUnknown, StateUnknown), 0);
                        break;

                    case OpcodeKind.Branch:
                    {
                        var displacement = unchecked((sbyte)buffer[offset + 1]);
                        var branchTarget = checked((ushort)(nextAddress + displacement));
                        var (takeBranch, takeFallthrough) = EvaluateBranch(opcode, state.ZeroFlag);
                        if (takeBranch)
                        {
                            Enqueue(state with { Location = location with { CpuAddress = branchTarget } }, height);
                        }

                        if (takeFallthrough)
                        {
                            Enqueue(state with { Location = nextLocation }, height);
                        }

                        break;
                    }

                    case OpcodeKind.JumpAbsolute:
                    {
                        if (veneerJumpTargets.TryGetValue(location, out var veneerTarget))
                        {
                            Enqueue(state with { Location = veneerTarget }, height);
                        }
                        else
                        {
                            var targetAddress = ReadWord(buffer, offset + 1);
                            Enqueue(state with { Location = ResolveControlTarget(location, targetAddress) }, height);
                        }

                        break;
                    }

                    case OpcodeKind.CallSubroutine:
                    {
                        var targetAddress = ReadWord(buffer, offset + 1);
                        var isVeneerTargetCall = veneerCallTargets.TryGetValue(location, out var veneerCall);
                        var calleeLocation = isVeneerTargetCall
                            ? veneerCall.Target
                            : ResolveControlTarget(location, targetAddress);
                        var calleeName = routineNames.TryGetValue(calleeLocation, out var named)
                            ? named
                            : $"${calleeLocation.CpuAddress:X4}";
                        var callee = AnalyzeRoutine(calleeLocation, RoutineKind.Subroutine, calleeName);
                        enablesInterrupts |= callee.EnablesInterrupts;
                        runsOutsideFixedPrg ??= callee.RunsOutsideFixedPrg;
                        var callPeak = checked(height + CallReturnBytes + callee.MaxDepth);
                        if (callPeak > maxDepth || (isCallVeneer && isVeneerTargetCall && callPeak == maxDepth))
                        {
                            maxDepth = callPeak;
                            deepestChain = isCallVeneer
                                ? PrependBytes(callee.DeepestChain, checked(height + CallReturnBytes))
                                : CombineChain(displayName, height, callee.DeepestChain);
                        }

                        if (callee.Returns)
                        {
                            Enqueue(
                                new WalkState(nextLocation, StateUnknown, StateUnknown, StateUnknown),
                                height);
                        }

                        break;
                    }

                    case OpcodeKind.ReturnSubroutine:
                        if (kind is not RoutineKind.Subroutine)
                        {
                            throw new InternalCompilerError(
                                $"NES stack analyzer encountered RTS outside a subroutine at {FormatLocation(location)} in '{displayName}'.");
                        }

                        if (height != 0)
                        {
                            throw new InternalCompilerError(
                                $"NES subroutine '{displayName}' returns with unbalanced stack depth ({height} bytes).");
                        }

                        returns = true;
                        break;

                    case OpcodeKind.ReturnInterrupt:
                        if (kind is not RoutineKind.Interrupt)
                        {
                            throw new InternalCompilerError(
                                $"NES stack analyzer encountered RTI outside an interrupt handler at {FormatLocation(location)} in '{displayName}'.");
                        }

                        if (height != 0)
                        {
                            throw new InternalCompilerError(
                                $"NES interrupt handler '{displayName}' returns with unbalanced stack depth ({height} bytes).");
                        }

                        returns = true;
                        break;
                }
            }

            return new RoutineResult(
                maxDepth,
                returns,
                enablesInterrupts,
                deepestChain)
            {
                RunsOutsideFixedPrg = runsOutsideFixedPrg,
            };
        }

        private static (bool TakeBranch, bool TakeFallthrough) EvaluateBranch(byte opcode, byte zeroFlag) =>
            opcode switch
            {
                0xF0 when zeroFlag == StateZero => (true, false),     // BEQ when Z=1
                0xF0 when zeroFlag == StateNonZero => (false, true),  // BEQ when Z=0
                0xD0 when zeroFlag == StateNonZero => (true, false),  // BNE when Z=0
                0xD0 when zeroFlag == StateZero => (false, true),     // BNE when Z=1
                _ => (true, true),
            };

        private WalkState AdvanceNormalState(
            WalkState state,
            NesCodeLocation nextLocation,
            byte opcode,
            byte[] buffer,
            int offset)
        {
            switch (opcode)
            {
                // LDA #imm: tracks known zero/non-zero accumulator for a later STA to the tracked flag.
                // ZeroFlag stays StateUnknown so branches on arbitrary immediate loads are never pruned.
                case 0xA9:
                {
                    var immState = buffer[offset + 1] == 0 ? StateZero : StateNonZero;
                    return state with
                    {
                        Location = nextLocation,
                        AccumulatorState = immState,
                        ZeroFlag = StateUnknown,
                    };
                }

                // STA abs: updates TrackedFlagState only when writing the tracked flag; other stores leave it intact.
                case 0x8D:
                {
                    var target = ReadWord(buffer, offset + 1);
                    return target == trackedFlag
                        ? state with { Location = nextLocation, TrackedFlagState = state.AccumulatorState }
                        : state with { Location = nextLocation };
                }

                // STA zp: the tracked flag is work RAM outside zero page, so a zero-page store never writes it.
                case 0x85:
                    return state with { Location = nextLocation };

                // LDA abs: restores Z flag only when reading the tracked flag.
                case 0xAD:
                {
                    var source = ReadWord(buffer, offset + 1);
                    var loadedState = source == trackedFlag ? state.TrackedFlagState : StateUnknown;
                    return state with
                    {
                        Location = nextLocation,
                        AccumulatorState = loadedState,
                        ZeroFlag = loadedState,
                    };
                }

                // Direct STX/STY writes invalidate TrackedFlagState only if they target the tracked flag.
                case 0x84: // STY zp
                case 0x86: // STX zp
                    return state with { Location = nextLocation };

                case 0x8C: // STY abs
                case 0x8E: // STX abs
                {
                    var target = ReadWord(buffer, offset + 1);
                    return target == trackedFlag
                        ? state with { Location = nextLocation, TrackedFlagState = StateUnknown }
                        : state with { Location = nextLocation };
                }

                // Indexed/indirect stores may modify any RAM address, including the tracked flag.
                case 0x81:
                case 0x91:
                case 0x94:
                case 0x95:
                case 0x96:
                case 0x99:
                case 0x9D:
                    return state with
                    {
                        Location = nextLocation,
                        TrackedFlagState = StateUnknown,
                    };

                // Memory RMW instructions clobber Z and may modify the tracked flag.
                case 0x06:
                case 0x0E:
                case 0x16:
                case 0x1E:
                case 0x26:
                case 0x2E:
                case 0x36:
                case 0x3E:
                case 0x46:
                case 0x4E:
                case 0x56:
                case 0x5E:
                case 0x66:
                case 0x6E:
                case 0x76:
                case 0x7E:
                case 0xC6:
                case 0xCE:
                case 0xD6:
                case 0xDE:
                case 0xE6:
                case 0xEE:
                case 0xF6:
                case 0xFE:
                    return new WalkState(nextLocation, StateUnknown, StateUnknown, StateUnknown);

                // Flag/NOP instructions preserve accumulator, Z flag, and TrackedFlagState.
                case 0x18: // CLC
                case 0x38: // SEC
                case 0x58: // CLI
                case 0x78: // SEI
                case 0xB8: // CLV
                case 0xD8: // CLD
                case 0xEA: // NOP
                case 0xF8: // SED
                    return state with { Location = nextLocation };

                // All other ALU/load/transfer/compare instructions leave RAM intact but clobber A/Z.
                default:
                    return state with
                    {
                        Location = nextLocation,
                        AccumulatorState = StateUnknown,
                        ZeroFlag = StateUnknown,
                    };
            }
        }

        private static IReadOnlyList<NesStackFrame> PrependBytes(
            IReadOnlyList<NesStackFrame> chain,
            int bytes)
        {
            if (chain.Count == 0)
            {
                return [];
            }

            var updated = new NesStackFrame[chain.Count];
            updated[0] = chain[0] with { Bytes = checked(chain[0].Bytes + bytes) };
            for (var index = 1; index < chain.Count; index++)
            {
                updated[index] = chain[index];
            }

            return updated;
        }

        private static IReadOnlyList<NesStackFrame> CombineChain(
            string callerName,
            int callerTransients,
            IReadOnlyList<NesStackFrame> calleeChain)
        {
            var combined = new NesStackFrame[calleeChain.Count + 1];
            combined[0] = new NesStackFrame(callerName, callerTransients, callerTransients);
            for (var index = 0; index < calleeChain.Count; index++)
            {
                var frame = calleeChain[index];
                combined[index + 1] = index == 0
                    ? frame with { Bytes = frame.Bytes + CallReturnBytes }
                    : frame;
            }

            return combined;
        }

        // Fixed PRG and the routines in the pinned R7 room are always mapped; below them is the caller's R6 bank.
        private NesCodeLocation ResolveControlTarget(NesCodeLocation from, ushort targetAddress) =>
            targetAddress >= (pinnedR7Code?.CpuAddress ?? fixedBaseAddress)
                ? new NesCodeLocation(null, targetAddress)
                : new NesCodeLocation(from.PhysicalBank, targetAddress);

        private (byte[] Buffer, int Offset) ResolveBuffer(NesCodeLocation location, string displayName)
        {
            if (location.PhysicalBank is null
                && pinnedR7Code is { } code
                && location.CpuAddress >= code.CpuAddress
                && location.CpuAddress < code.CpuAddress + code.Bytes.Length)
            {
                return (code.Bytes, location.CpuAddress - code.CpuAddress);
            }

            if (location.PhysicalBank is null)
            {
                var offset = location.CpuAddress - fixedBaseAddress;
                if (offset < 0 || offset >= fixedBytes.Length)
                {
                    throw new InternalCompilerError(
                        $"NES stack analyzer reached out-of-range fixed PRG address ${location.CpuAddress:X4} in '{displayName}'.");
                }

                return (fixedBytes, offset);
            }

            if (!segmentsByBank.TryGetValue(location.PhysicalBank.Value, out var segment))
            {
                throw new InternalCompilerError(
                    $"NES stack analyzer referenced unknown R6 bank {location.PhysicalBank.Value} at ${location.CpuAddress:X4} in '{displayName}'.");
            }

            var bankOffset = location.CpuAddress - segment.CpuAddress;
            if (bankOffset < 0 || bankOffset >= segment.Bytes.Length)
            {
                throw new InternalCompilerError(
                    $"NES stack analyzer reached out-of-range banked address ${location.CpuAddress:X4} in R6 bank {location.PhysicalBank.Value} in '{displayName}'.");
            }

            return (segment.Bytes, bankOffset);
        }

        private static ushort ReadWord(byte[] buffer, int offset) =>
            (ushort)(buffer[offset] | (buffer[offset + 1] << 8));

        private static string FormatLocation(NesCodeLocation location) =>
            location.PhysicalBank is { } bank
                ? $"bank {bank}:${location.CpuAddress:X4}"
                : $"${location.CpuAddress:X4}";
    }

    private static InstructionInfo[] BuildOpcodeTable()
    {
        var table = new InstructionInfo[256];

        void Set(OpcodeKind kind, byte length, params byte[] opcodes)
        {
            foreach (var opcode in opcodes)
            {
                table[opcode] = new InstructionInfo(kind, length);
            }
        }

        // Control and stack opcodes.
        Set(OpcodeKind.Unsupported, 1, 0x00); // BRK
        Set(OpcodeKind.Push, 1, 0x08, 0x48); // PHP, PHA
        Set(OpcodeKind.Pull, 1, 0x28, 0x68); // PLP, PLA
        Set(OpcodeKind.ResetStack, 1, 0x9A); // TXS
        Set(OpcodeKind.ReturnInterrupt, 1, 0x40); // RTI
        Set(OpcodeKind.ReturnSubroutine, 1, 0x60); // RTS
        Set(OpcodeKind.Branch, 2, 0x10, 0x30, 0x50, 0x70, 0x90, 0xB0, 0xD0, 0xF0);
        Set(OpcodeKind.CallSubroutine, 3, 0x20); // JSR abs
        Set(OpcodeKind.JumpAbsolute, 3, 0x4C); // JMP abs
        Set(OpcodeKind.Unsupported, 3, 0x6C); // JMP (abs)

        // Implied / accumulator 1-byte opcodes.
        Set(OpcodeKind.Normal, 1,
            0x0A, 0x18, 0x2A, 0x38, 0x4A, 0x58, 0x6A, 0x78,
            0x88, 0x8A, 0x98, 0xA8, 0xAA, 0xB8, 0xBA, 0xC8,
            0xCA, 0xD8, 0xE8, 0xEA, 0xF8);

        // Immediate, zero-page, zero-page indexed, and indirect-indexed 2-byte opcodes.
        Set(OpcodeKind.Normal, 2,
            0x01, 0x05, 0x06, 0x09, 0x11, 0x15, 0x16,
            0x21, 0x24, 0x25, 0x26, 0x29, 0x31, 0x35, 0x36,
            0x41, 0x45, 0x46, 0x49, 0x51, 0x55, 0x56,
            0x61, 0x65, 0x66, 0x69, 0x71, 0x75, 0x76,
            0x81, 0x84, 0x85, 0x86, 0x91, 0x94, 0x95, 0x96,
            0xA0, 0xA1, 0xA2, 0xA4, 0xA5, 0xA6, 0xA9,
            0xB1, 0xB4, 0xB5, 0xB6,
            0xC0, 0xC1, 0xC4, 0xC5, 0xC6, 0xC9, 0xD1, 0xD5, 0xD6,
            0xE0, 0xE1, 0xE4, 0xE5, 0xE6, 0xE9, 0xF1, 0xF5, 0xF6);

        // Absolute and absolute-indexed 3-byte opcodes.
        Set(OpcodeKind.Normal, 3,
            0x0D, 0x0E, 0x19, 0x1D, 0x1E,
            0x2C, 0x2D, 0x2E, 0x39, 0x3D, 0x3E,
            0x4D, 0x4E, 0x59, 0x5D, 0x5E,
            0x6D, 0x6E, 0x79, 0x7D, 0x7E,
            0x8C, 0x8D, 0x8E, 0x99, 0x9D,
            0xAC, 0xAD, 0xAE, 0xB9, 0xBC, 0xBD, 0xBE,
            0xCC, 0xCD, 0xCE, 0xD9, 0xDD, 0xDE,
            0xEC, 0xED, 0xEE, 0xF9, 0xFD, 0xFE);

        return table;
    }
}
