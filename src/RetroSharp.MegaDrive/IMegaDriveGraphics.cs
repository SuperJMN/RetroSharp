namespace RetroSharp.MegaDrive;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;

public interface IMegaDriveGraphics : IMachineExtension
{
    VdpArt Build(IFrontendProgram program, SharedBodyPlan bodies);
    VdpDraw? Resolve(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call);
    int? Width(FunctionSyntax function, TargetIntrinsicDescriptor descriptor, FunctionCall call);
    void EnterForBody(ForSyntax loop);
    void LeaveForBody();
    void EnterExpandedCall(FunctionCall call, FunctionSyntax function);
    void LeaveExpandedCall();
}

public sealed record VdpArt(byte[] Tiles, byte[] Colors, int Entries);
public sealed record VdpPiece(int X, int Y, int MirroredX, int MirroredY, int Columns, int Rows, int Tile);
public sealed record VdpDraw(IReadOnlyList<VdpPiece> Pieces, int Frames, int TilesPerFrame, int First,
    int Stride, string? Counter, int Start, bool VerticalFlip);
