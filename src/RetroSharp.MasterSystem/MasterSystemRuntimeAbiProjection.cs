namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;

internal sealed record MasterSystemRuntimeUserVariable(
    string Name,
    string Type,
    ushort Address,
    int Size);

// Projects MasterSystemRuntimeMemoryLayout into the cross-target runtime ABI sidecar that the
// Game Boy and NES targets also write, bound to the exact ROM bytes.
internal static class MasterSystemRuntimeAbiProjection
{
    internal static string Serialize(
        byte[] rom,
        IReadOnlyList<MasterSystemRuntimeUserVariable> userVariables,
        IReadOnlyList<ReservedRamBlock> libraryRam,
        IReadOnlyList<RuntimeAbiAddress> libraryRamAddresses)
    {
        ArgumentNullException.ThrowIfNull(rom);
        ArgumentNullException.ThrowIfNull(userVariables);
        foreach (var variable in userVariables)
        {
            MasterSystemRuntimeMemoryLayout.ValidateUserVariable(variable.Name, variable.Address, variable.Size);
        }

        return RuntimeAbiProjection.Serialize(
            "sms",
            MasterSystemRuntimeMemoryLayout.Map,
            RuntimeAbiProjection.Constants("sprites", typeof(MasterSystemRuntimeMemoryLayout.Sprites), typeof(int), typeof(byte))
                .Append(new RuntimeAbiConstant(
                    $"stack.{nameof(MasterSystemRuntimeMemoryLayout.InitialStackPointer)}",
                    MasterSystemRuntimeMemoryLayout.InitialStackPointer)),
            Array.Empty<object>(),
            userVariables,
            rom,
            libraryRam,
            libraryRamAddresses);
    }
}
