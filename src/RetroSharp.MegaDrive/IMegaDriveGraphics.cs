namespace RetroSharp.MegaDrive;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public interface IMegaDriveGraphics : IMachineExtension
{
    VdpArt Build(IFrontendProgram program, SharedBodyPlan bodies);
    void EmitSink(TextSinkCallSyntax call, Action emit);
    bool Resource(SdkResourceDeclarationDescriptor resource, FunctionCall call, Action<VdpWrite> write);
    VdpScroll? Scroll(TargetIntrinsicDescriptor descriptor);
    VdpDraw? Resolve(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call);
    int? Width(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call);
    void EnterForBody(ForSyntax loop);
    void LeaveForBody();
    void EnterExpandedCall(FunctionCall call, FunctionSyntax function);
    void LeaveExpandedCall();
}

public enum VdpScroll { Init, Position, Apply }
public sealed record VdpStrip(byte[] Map, int Rows, int Bottom, int Step);
public sealed record VdpArt(byte[] Tiles, byte[] Colors, int Entries, VdpStrip? Strip = null, VdpWindow? Window = null);
public sealed record VdpWindow(int Top, int Cells, int Blank);
public abstract record VdpWrite
{
    public sealed record Column : VdpWrite;
    public sealed record Run(int RowStart, int? X, int Offset, int[] Cells) : VdpWrite;
    public sealed record Indexed(int RowStart, int Offset, int First, int[] Table) : VdpWrite;
    public sealed record Publish : VdpWrite;
}
public sealed record VdpPiece(int X, int Y, int MirroredX, int MirroredY, int Columns, int Rows, int Tile);
public sealed record VdpDraw(IReadOnlyList<VdpPiece> Pieces, int Frames, int TilesPerFrame, int First,
    int Stride, string? Counter, int Start, bool VerticalFlip);
