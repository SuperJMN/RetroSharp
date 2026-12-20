namespace RetroSharp.FunctionalAcceptance;

using System.Text.Json.Serialization;

[JsonConverter(typeof(JsonStringEnumConverter<FunctionalExecutionSource>))]
public enum FunctionalExecutionSource
{
    [JsonStringEnumMemberName("in-process")]
    InProcess,

    [JsonStringEnumMemberName("zafiro-gameboy-debug-mcp")]
    GameBoyDebugMcp,

    [JsonStringEnumMemberName("zafiro-nes-debug-mcp")]
    NesDebugMcp,

    [JsonStringEnumMemberName("zafiro-mastersystem-debug-mcp")]
    MasterSystemDebugMcp,

    [JsonStringEnumMemberName("external-emulator")]
    ExternalEmulator,
}

public sealed record FunctionalAdapterCapabilities(
    bool GameplayTicks = false,
    bool AudioService = false,
    bool AudioProgress = false,
    bool InputTimeline = false,
    bool CameraLifecycle = false,
    bool Background = false,
    bool SpriteOam = false,
    bool BankRestoration = false,
    bool VideoWriteTiming = false);

public interface IFunctionalRomMachineFactory
{
    IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom);
}

public interface IFunctionalRomMachine : IDisposable
{
    FunctionalFrameObservation ObserveInitial();

    FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs);
}

public interface IFunctionalFrameOracle
{
    FunctionalFrameExpectation ExpectedFrame(int frame);
}

public interface IFunctionalObservationEngine
{
    FunctionalTarget Target { get; }

    FunctionalExecutionSource ExecutionSource { get; }

    FunctionalAdapterCapabilities Capabilities { get; }

    IFunctionalRomMachine CreateMachine(ReadOnlyMemory<byte> exactRom);
}

public interface IFunctionalRomAdapter : IFunctionalObservationEngine
{
}

/// <summary>
/// An observation engine for one target. In-process and external emulators may run any target; an
/// MCP debugger source belongs to the one target it debugs.
/// </summary>
public abstract class FunctionalObservationEngine : IFunctionalRomAdapter
{
    private readonly IFunctionalRomMachineFactory machineFactory;

    protected FunctionalObservationEngine(
        FunctionalTarget target,
        IFunctionalRomMachineFactory machineFactory,
        FunctionalAdapterCapabilities capabilities,
        FunctionalExecutionSource executionSource)
    {
        ArgumentNullException.ThrowIfNull(machineFactory);
        ArgumentNullException.ThrowIfNull(capabilities);
        if (!Accepts(target, executionSource))
        {
            throw new ArgumentException(
                $"A {target.StableId()} adapter cannot use the {executionSource.StableId()} execution source.",
                nameof(executionSource));
        }

        this.machineFactory = machineFactory;
        Target = target;
        Capabilities = capabilities;
        ExecutionSource = executionSource;
    }

    public FunctionalTarget Target { get; }

    public FunctionalExecutionSource ExecutionSource { get; }

    public FunctionalAdapterCapabilities Capabilities { get; }

    public IFunctionalRomMachine CreateMachine(ReadOnlyMemory<byte> exactRom) => machineFactory.Create(exactRom);

    private static bool Accepts(FunctionalTarget target, FunctionalExecutionSource source) => source switch
    {
        FunctionalExecutionSource.InProcess or FunctionalExecutionSource.ExternalEmulator => true,
        FunctionalExecutionSource.GameBoyDebugMcp => target == FunctionalTarget.GameBoy,
        FunctionalExecutionSource.NesDebugMcp => target == FunctionalTarget.Nes,
        FunctionalExecutionSource.MasterSystemDebugMcp => target == FunctionalTarget.MasterSystem,
        _ => false,
    };
}

public class GameBoyFunctionalObservationEngine(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : FunctionalObservationEngine(FunctionalTarget.GameBoy, machineFactory, capabilities, executionSource);

public sealed class GameBoyFunctionalRomAdapter(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : GameBoyFunctionalObservationEngine(machineFactory, capabilities, executionSource);

public class NesFunctionalObservationEngine(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : FunctionalObservationEngine(FunctionalTarget.Nes, machineFactory, capabilities, executionSource);

public sealed class NesFunctionalRomAdapter(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : NesFunctionalObservationEngine(machineFactory, capabilities, executionSource);

public class MasterSystemFunctionalObservationEngine(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : FunctionalObservationEngine(FunctionalTarget.MasterSystem, machineFactory, capabilities, executionSource);

public sealed class MasterSystemFunctionalRomAdapter(
    IFunctionalRomMachineFactory machineFactory,
    FunctionalAdapterCapabilities capabilities,
    FunctionalExecutionSource executionSource = FunctionalExecutionSource.InProcess)
    : MasterSystemFunctionalObservationEngine(machineFactory, capabilities, executionSource);
