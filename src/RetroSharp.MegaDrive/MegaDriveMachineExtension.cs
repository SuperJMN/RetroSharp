namespace RetroSharp.MegaDrive;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Language.Frontend;

/// <summary>One layout attempt. Code in a blank uses the VDP ports in A0 and A1.</summary>
public abstract class MegaDriveMachineExtension : MachineCallLoweringExtension<M68kOperands>
{
    public virtual void Configure(IFrontendProgram program, SharedBodyPlan bodies, Vdp vdp) { }
    public virtual IReadOnlyList<Core.Diagnostic> Warnings => [];
    public virtual MegaDriveRuntime? Runtime => null;
    public virtual void Initialize() { }
    /// <summary>Returns true if execution falls through into the publication routine.</summary>
    public virtual bool EmitRoutines(bool waits) => false;
    public virtual int ExtraStackBytes => 0;
    public virtual void FlushCells() { }
    public virtual void PrepareBlank(Func<string, int> address) { }
    public virtual void EnterBlank() { }
    public virtual void FinishBlank() { }
    public virtual void EmitData() { }
    /// <summary>The sections the extension adds to the build report.</summary>
    public virtual IEnumerable<BuildReportSection> ReportSections => [];
}

/// <summary>Library code and storage needed even in programs without a display.</summary>
public sealed record MegaDriveRuntime(string Name, RamBlockFields Storage, Action Initialize, Action Emit);
