namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Language.Frontend;

/// <summary>One layout attempt. Code in a blank uses the VDP ports in A0 and A1.</summary>
public abstract class MegaDriveMachineExtension : MachineCallLoweringExtension<M68kOperands>
{
    public virtual void Configure(IFrontendProgram program, SharedBodyPlan bodies, Vdp vdp) { }
    public virtual void Initialize() { }
    /// <summary>Returns true if execution falls through into the publication routine.</summary>
    public virtual bool EmitRoutines(bool waits) => false;
    public virtual void PrepareBlank() { }
    public virtual void EnterBlank() { }
    public virtual void FinishBlank() { }
    public virtual void EmitData() { }
}
