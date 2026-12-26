namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public static partial class Portable2DAnalysis
{
    // What a reader needs besides the call: the program's functions and catalog, to see through a sprite width
    // helper, the runtime locals a compile-time operand may not name, and the site of the call being read.
    private sealed record PluginOperandScope(
        ProgramFunctions Functions,
        TargetIntrinsicCatalog TargetIntrinsics,
        SdkResourceDeclarationRegistry ResourceDeclarations,
        IReadOnlyDictionary<string, string> RuntimeLocals,
        Sdk2DCallSite Site);

    // How a reader takes an operand its descriptor calls runtime. The frontend stores any other expression passed to
    // an in-place operand in a local first; an operand read at compile time must be a constant where the call is
    // compiled, so a function that passes its parameter there is expanded at each call (CompileTimeOperandSlots).
    private enum OperandForm
    {
        // A constant, a variable, a field path or an element with a constant index: IsInPlaceOperand.
        InPlace,

        // An in-place operand, or one plus or minus a constant: IsInPlaceOperandWithConstantOffset.
        InPlaceWithOffset,

        // A constant the reader needs when the program is compiled, though no descriptor role describes it.
        CompileTime,
    }

    private const OperandForm InPlace = OperandForm.InPlace;
    private const OperandForm InPlaceWithOffset = OperandForm.InPlaceWithOffset;
    private const OperandForm CompileTime = OperandForm.CompileTime;

    // A world draw takes full word coordinates; the other draws take screen coordinates.
    private static bool IsPluginWorldSpriteDraw(TargetIntrinsicDescriptor descriptor) =>
        descriptor.IsPluginOperation && descriptor.PluginOperation.OperationId == Portable2DIds.SpriteDrawWorldOperationId;

    private static bool IsPluginSpriteWidth(TargetIntrinsicDescriptor descriptor) =>
        descriptor.IsPluginOperation
        && string.Equals(descriptor.PluginOperation.OperationId, Portable2DIds.SpriteWidthOperationId, StringComparison.Ordinal);

    private const WorldTileFlags AnyWorldTileFlag = WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform;

    // A world box: its world origin, each coordinate with a constant offset, then its size and flags.
    private static SdkWorldAabbCall ReadWorldAabb(
        ResolvedTargetIntrinsicCall resolved, PluginOperandScope scope, SdkCollisionOperationKind kind)
    {
        if (resolved.RuntimeOperands is not [var xArg, var yArg, var widthArg, var heightArg])
            throw new InternalCompilerError($"Intrinsic '{resolved.Descriptor.Name}' is not a valid Portable2D scene AABB query.");

        var worldId = SdkAabbQuery.DefaultWorldId;
        var (x, xOffset) = ReadWorldAabbCoordinate(xArg.Expression, "scene AABB argument 1");
        var (y, yOffset) = ReadWorldAabbCoordinate(yArg.Expression, "scene AABB argument 2");
        if (kind == SdkCollisionOperationKind.WorldRun)
        {
            // Reserve for the largest run. Its actual width and mask come from the SDK walk.
            return new SdkWorldAabbCall(worldId, x, xOffset, y, yOffset, new SdkAabbExtent.Constant(256), 1, (WorldTileFlags)255, false)
            {
                Run = new SdkWorldRun(ReadByteExpression(widthArg.Expression, "last pixel offset"),
                    ReadByteExpression(heightArg.Expression, "run flags")),
            };
        }

        var width = ReadAabbExtent(resolved, widthArg, "scene AABB argument 3", scope);
        var height = CompileTimeRange(resolved, heightArg, 0, 255, "scene AABB argument 4");
        var flags = (WorldTileFlags)SdkArgumentRange.Checked(
            CompileTimeConstant(resolved, TargetIntrinsicOperandRole.EnumFlags) ?? 0, 0, (int)AnyWorldTileFlag, "scene AABB argument 5", resolved.Location);
        return new SdkWorldAabbCall(worldId, x, xOffset, y, yOffset, width, height, flags, kind == SdkCollisionOperationKind.WorldAabbHitTop);
    }

    // A camera box: a signed screen X, a word as the parameter's i16 is, a world Y with a constant offset, then its
    // size; its flags come in <paramref name="flagsRole"/>. <paramref name="name"/> names its arguments in messages.
    private static SdkCameraAabbCall ReadCameraAabb(
        ResolvedTargetIntrinsicCall resolved,
        PluginOperandScope scope,
        string name,
        TargetIntrinsicOperandRole flagsRole,
        bool hitTop)
    {
        if (resolved.RuntimeOperands is not [var screenXArg, var worldYArg, var widthArg, var heightArg])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 4 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        var worldId = SdkAabbQuery.DefaultWorldId;
        var flags = (WorldTileFlags)SdkArgumentRange.Checked(
            CompileTimeConstant(resolved, flagsRole) ?? 0, 0, (int)AnyWorldTileFlag, $"{name} argument 5", resolved.Location);
        var screenX = ReadWordExpression(screenXArg.Expression, $"{name} argument 1");
        var (worldY, worldYOffset) = ReadWordExpressionWithConstantOffset(worldYArg.Expression, $"{name} argument 2");
        var width = ReadAabbExtent(resolved, widthArg, $"{name} argument 3", scope);
        var height = CompileTimeRange(resolved, heightArg, 0, 255, $"{name} argument 4");
        return new SdkCameraAabbCall(worldId, screenX, worldY, worldYOffset, width, height, flags, hitTop);
    }
}
