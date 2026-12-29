namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

// The readers that turn the arguments of an SDK 2D call into the operands of its SpriteDraw, and the forms
// in which they read an argument where it is stored. The traversal and the target lowerings share them, so an
// operation is read the same way wherever it is emitted.
public static partial class Portable2DAnalysis
{
    // camera_init: the map's width and the streamed band's top and height, constants its descriptor declares.
    public static SdkCameraInitCall ReadCameraInit(ResolvedTargetIntrinsicCall resolved, SourceSpan span = default, Sdk2DCallSite? site = null)
    {
        int Constant(int slot)
        {
            var operand = resolved.CompileTimeOperands.Single(operand => operand.Slot == slot);
            return operand.Constant ?? throw new InternalCompilerError($"{resolved.Descriptor.Name} argument {slot + 1} was not folded by the intrinsic resolver.");
        }

        return new SdkCameraInitCall(Constant(0), Constant(1), Constant(2)) { Span = span == default ? resolved.Location : span, Site = site ?? Sdk2DCallSite.None };
    }

    // Shared reader so Portable2D machine extensions lowering a camera position drive emission from the same
    // representation the collector produces. The third operand is the constant ScrollAxes of the axes the call sets
    // (#3609), the fourth those it keeps the camera within the scene on (#3654).
    public static SdkCameraSetPositionCall ReadSetCameraPosition(FunctionCall call, SourceSpan span = default, Sdk2DCallSite? site = null, string? displayName = null)
    {
        SdkCallReader.RequireArity(call, 4);
        var args = call.Parameters.ToList();
        var name = displayName ?? call.Name;
        var x = ReadWordExpression(args[0], $"{name} argument 1");
        var y = ReadWordExpression(args[1], $"{name} argument 2");
        var sets = (ScrollAxes)SdkCallReader.ConstRange(args[2], 1, 3, $"{name} argument 3");
        var within = (ScrollAxes)SdkCallReader.ConstRange(args[3], 0, 3, $"{name} argument 4");
        return new SdkCameraSetPositionCall(x, y, sets, within) { Span = span == default ? call.Span : span, Site = site ?? Sdk2DCallSite.None };
    }

    // A call of a plugin sprite draw, which IsPluginSpriteDrawDescriptor recognises by its shape. A draw passes the
    // sprite's effect last.
    private static SpriteDraw ReadSpriteDraw(ResolvedTargetIntrinsicCall resolved)
    {
        var effectArg = resolved.RuntimeOperands[^1];
        var runtimeOperands = resolved.RuntimeOperands.SkipLast(1).ToList();

        var xArg = runtimeOperands[0];
        var yArg = runtimeOperands[1];
        var frameArg = runtimeOperands[2];
        var flipXArg = runtimeOperands[3];

        var spriteId = resolved.CompileTimeOperands
            .FirstOrDefault(operand => operand.Role == TargetIntrinsicOperandRole.AssetRef)
            ?.Identifier
            ?? throw new InternalCompilerError($"{resolved.Descriptor.Name} requires a compile-time sprite asset operand.");
        var paletteSlot = resolved.CompileTimeOperands
            .FirstOrDefault(operand => operand.Role == TargetIntrinsicOperandRole.ConstPaletteSlot)
            ?.Constant ?? 0;
        var fullWordCoordinates = IsPluginWorldSpriteDraw(resolved.Descriptor);
        var x = fullWordCoordinates
            ? ReadWordExpression(xArg.Expression, $"{resolved.Descriptor.Name} argument {xArg.Slot + 1}")
            : ReadScreenSpriteCoordinate(xArg.Expression, $"{resolved.Descriptor.Name} argument {xArg.Slot + 1}");
        var y = fullWordCoordinates
            ? ReadWordExpression(yArg.Expression, $"{resolved.Descriptor.Name} argument {yArg.Slot + 1}")
            : ReadScreenSpriteCoordinate(yArg.Expression, $"{resolved.Descriptor.Name} argument {yArg.Slot + 1}");
        var frame = ReadByteExpression(frameArg.Expression, $"{resolved.Descriptor.Name} argument {frameArg.Slot + 1}");
        var flipX = ReadFlipXExpression(flipXArg.Expression, $"{resolved.Descriptor.Name} argument {flipXArg.Slot + 1}");
        var flipY = runtimeOperands.Count == 5
            ? ReadFlipXExpression(runtimeOperands[4].Expression, $"{resolved.Descriptor.Name} argument {runtimeOperands[4].Slot + 1}")
            : null;
        var effect = ReadByteExpression(effectArg.Expression, $"{resolved.Descriptor.Name} argument {effectArg.Slot + 1}");

        return new SpriteDraw(
            spriteId,
            x,
            y,
            frame,
            flipX,
            paletteSlot,
            SpriteTransform.None,
            flipY,
            fullWordCoordinates,
            Effect: effect);
    }

    private static SdkCameraApplyCall ReadApplyCamera(FunctionCall call, ScrollAxes axes)
    {
        SdkCallReader.RequireArity(call, 0);
        return new SdkCameraApplyCall(axes);
    }

    private static SdkWorldTileFlagsCall ReadWorldTileFlags(ResolvedTargetIntrinsicCall resolved)
    {
        if (resolved.RuntimeOperands is not [var worldXArg, var worldYArg])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 2 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        var worldId = SdkAabbQuery.DefaultWorldId;
        var worldX = ReadByteExpression(worldXArg.Expression, $"{resolved.Descriptor.Name} argument {worldXArg.Slot + 1}");
        var worldY = ReadByteExpression(worldYArg.Expression, $"{resolved.Descriptor.Name} argument {worldYArg.Slot + 1}");
        return new SdkWorldTileFlagsCall(worldId, worldX, worldY);
    }

    // world_tile_kind_scan: the world pixel of the box's first cell, then its columns and rows, bytes.
    private static SdkWorldTileKindScanCall ReadScanWorldTileKinds(ResolvedTargetIntrinsicCall resolved)
    {
        if (resolved.RuntimeOperands is not [var left, var top, var columns, var rows])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 4 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        return new SdkWorldTileKindScanCall(
            SdkAabbQuery.DefaultWorldId,
            ReadWordExpression(left.Expression, $"{resolved.Descriptor.Name} argument 1"),
            ReadWordExpression(top.Expression, $"{resolved.Descriptor.Name} argument 2"),
            ReadByteExpression(columns.Expression, $"{resolved.Descriptor.Name} argument 3"),
            ReadByteExpression(rows.Expression, $"{resolved.Descriptor.Name} argument 4"));
    }

    // Scene.Collect: a world pixel, each coordinate with a constant offset, as a world box takes its origin, then the
    // box's width and height and the kind's code,
    // constants.
    private static SdkCollectWorldTilesCall ReadCollectWorldTiles(ResolvedTargetIntrinsicCall resolved)
    {
        if (resolved.RuntimeOperands is not [var worldXArg, var worldYArg])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 2 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        TargetIntrinsicCompileTimeValue Operand(int slot) => resolved.CompileTimeOperands.Single(operand => operand.Slot == slot);
        int Constant(int slot) => Operand(slot).Constant ?? throw SdkCallReader.NotConstant(Operand(slot).Span, $"Scene.Collect argument {slot + 1}", "integer");
        var width = Constant(2);
        var height = Constant(3);
        if (width is < 1 or > SdkCollectWorldTilesCall.MaxExtent || height is < 1 or > SdkCollectWorldTilesCall.MaxExtent)
        {
            throw Diagnostics.Error(resolved.Location, DiagnosticCodes.SdkArgumentOutOfRange,
                $"Scene.Collect takes a box of 1 to {SdkCollectWorldTilesCall.MaxExtent} pixels each way, and this one is {width}x{height}.");
        }

        var worldId = SdkAabbQuery.DefaultWorldId;
        var (worldX, worldXOffset) = ReadWorldAabbCoordinate(worldXArg.Expression, $"{resolved.Descriptor.Name} argument 1");
        var (worldY, worldYOffset) = ReadWorldAabbCoordinate(worldYArg.Expression, $"{resolved.Descriptor.Name} argument 2");
        return new SdkCollectWorldTilesCall(worldId, worldX, worldXOffset, worldY, worldYOffset, width, height, Constant(4)) { KindSpan = Operand(4).Span };
    }

    // SetTile: a world pixel as Scene.Collect takes it, then the tile's number, a constant the SDK source
    // stage wrote for the name the game gives the tile.
    private static SdkSetWorldTileCall ReadSetWorldTile(ResolvedTargetIntrinsicCall resolved)
    {
        if (resolved.RuntimeOperands is not [var worldXArg, var worldYArg, var tileArg])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 3 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        var worldId = SdkAabbQuery.DefaultWorldId;
        var (worldX, worldXOffset) = ReadWorldAabbCoordinate(worldXArg.Expression, $"{resolved.Descriptor.Name} argument 1");
        var (worldY, worldYOffset) = ReadWorldAabbCoordinate(worldYArg.Expression, $"{resolved.Descriptor.Name} argument 2");

        // The number [tile_name] binds is a constant; one the SDK's source computes, a run-time value (#3329).
        return SdkCallReader.TryConstValue(tileArg.Expression, out var tile)
            ? new SdkSetWorldTileCall(worldId, worldX, worldXOffset, worldY, worldYOffset, tile)
            : new SdkSetWorldTileCall(worldId, worldX, worldXOffset, worldY, worldYOffset, TileIndex: 0,
                RuntimeTile: ReadWordExpression(tileArg.Expression, $"{resolved.Descriptor.Name} argument 3"));
    }

    // WorldTileChange: a world pixel as SetTile takes it, answering the cell's current entry in the change list (#4074).
    private static SdkReadWorldTileChangeCall ReadWorldTileChange(ResolvedTargetIntrinsicCall resolved)
    {
        if (resolved.RuntimeOperands is not [var worldXArg, var worldYArg])
        {
            throw new InternalCompilerError(
                $"{resolved.Descriptor.Name} expects 2 runtime arguments, got {resolved.RuntimeOperands.Count}.");
        }

        var (worldX, worldXOffset) = ReadWorldAabbCoordinate(worldXArg.Expression, $"{resolved.Descriptor.Name} argument 1");
        var (worldY, worldYOffset) = ReadWorldAabbCoordinate(worldYArg.Expression, $"{resolved.Descriptor.Name} argument 2");
        return new SdkReadWorldTileChangeCall(SdkAabbQuery.DefaultWorldId, worldX, worldXOffset, worldY, worldYOffset);
    }

    /// <summary>The palette index or level of an effect operation.</summary>
    public static SdkByteExpression ReadEffectByte(FunctionCall call)
    {
        SdkCallReader.RequireArity(call, 1);
        return ReadByteExpression(call.Parameters.Single(), $"{call.Name} argument 1");
    }

    /// <summary>
    /// The forms in which a 2D operation reads argument <paramref name="slot"/> of a call of
    /// <paramref name="declaration"/> where it is stored, as its reader takes them, or null when the operation does
    /// not read that argument in place. The extern function is resolved through <paramref name="targetIntrinsics"/>.
    /// The language frontend gives any other expression passed there a local of its own before the call.
    /// </summary>
    public static Func<ExpressionSyntax, bool>? InPlaceOperandForm(
        FunctionSyntax declaration,
        TargetIntrinsicCatalog targetIntrinsics,
        int slot) =>
        TargetAttributeReader.StringArgument(declaration, "intrinsic") is { } intrinsic
        && targetIntrinsics.TryResolve(intrinsic, out var descriptor)
            ? InPlaceOperandForm(descriptor, slot)
            : null;

    /// <summary>
    /// The forms in which <paramref name="descriptor"/> reads argument <paramref name="slot"/> where it is stored, or
    /// null when it does not: an operand it reads at compile time, or a runtime operand its reader evaluates as any
    /// other value.
    /// </summary>
    public static Func<ExpressionSyntax, bool>? InPlaceOperandForm(TargetIntrinsicDescriptor descriptor, int slot) =>
        RuntimeOperandForm(descriptor, slot) switch
        {
            OperandForm.InPlace => IsInPlaceOperand,
            OperandForm.InPlaceWithOffset => IsInPlaceOperandWithConstantOffset,
            _ => null,
        };

    /// <summary>
    /// The arguments of a call of <paramref name="descriptor"/> that are read when the program is compiled, by slot:
    /// the compile-time operands the descriptor declares, and the runtime operands the operation's reader takes as a
    /// constant (<see cref="OperandForm.CompileTime"/>), such as a box query's width and height. A function that
    /// passes its parameter there is expanded at each call (<see cref="ParameterSyntax.IsCompileTime"/>).
    /// </summary>
    public static IReadOnlySet<int> CompileTimeOperandSlots(TargetIntrinsicDescriptor descriptor) =>
        Enumerable.Range(0, descriptor.Arity)
            .Where(slot => descriptor.CompileTimeOperands.Any(operand => operand.Slot == slot)
                           || RuntimeOperandForm(descriptor, slot) == OperandForm.CompileTime)
            .ToHashSet();

    public static IEnumerable<string> CompileTimeOperandNames(
        FunctionSyntax function,
        TargetIntrinsicCatalog targetIntrinsics) =>
        function.IsExtern
        && TargetAttributeReader.StringArgument(function, "intrinsic") is { } intrinsic
        && targetIntrinsics.TryResolve(intrinsic, out var descriptor)
            ? function.Parameters.Where((_, slot) => CompileTimeOperandSlots(descriptor).Contains(slot)).Select(parameter => parameter.Name)
            : [];

    // The form in which the reader of the operation takes argument slot, when the descriptor calls it a runtime operand
    // and the reader does not evaluate it as any other value.
    private static OperandForm? RuntimeOperandForm(TargetIntrinsicDescriptor descriptor, int slot)
    {
        if (slot < 0 || slot >= descriptor.Arity || descriptor.CompileTimeOperands.Any(operand => operand.Slot == slot))
        {
            return null;
        }

        var runtimeIndex = slot - descriptor.CompileTimeOperands.Count(operand => operand.Slot < slot);
        var forms = RuntimeOperandForms(descriptor);
        return runtimeIndex < forms.Count ? forms[runtimeIndex] : null;
    }

    // The forms of each runtime operand, in order, in which the reader of the operation takes it: ReadByteExpression,
    // ReadWordExpression and ReadFlipXExpression take an in-place operand; the readers with a constant offset take one
    // with an offset; CompileTimeRange and ReadAabbExtent take a constant.
    private static IReadOnlyList<OperandForm> RuntimeOperandForms(TargetIntrinsicDescriptor descriptor)
    {
        if (descriptor.IsPluginOperation)
        {
            if (IsPluginSpriteDrawDescriptor(descriptor))
            {
                return Enumerable.Repeat(InPlace, descriptor.RuntimeArity).ToList();
            }

            if (SdkCameraOperations.TryClassify(descriptor, out var cameraKind) && cameraKind == SdkCameraOperationKind.SetPosition)
            {
                return [InPlace, InPlace];
            }

            if (SdkCollisionOperations.TryClassify(descriptor, out var collisionKind))
            {
                return collisionKind switch
                {
                    SdkCollisionOperationKind.WorldRun
                        => [InPlaceWithOffset, InPlaceWithOffset, InPlace, InPlace],
                    SdkCollisionOperationKind.WorldAabbTiles or SdkCollisionOperationKind.WorldAabbHitTop => [InPlaceWithOffset, InPlaceWithOffset, CompileTime, CompileTime],
                    SdkCollisionOperationKind.CameraAabbTiles or SdkCollisionOperationKind.CameraAabbHitTop => [InPlace, InPlaceWithOffset, CompileTime, CompileTime],
                    SdkCollisionOperationKind.WorldTileKindScan => [InPlace, InPlace, InPlace, InPlace],
                    SdkCollisionOperationKind.WorldTileFlagsAt => [InPlace, InPlace],
                    _ => [],
                };
            }

            if (SdkWorldActivationOperations.TryClassify(descriptor, out var operation)
                && operation is SdkWorldActivationOperationKind.SceneColor or SdkWorldActivationOperationKind.ScreenLevel)
            {
                return [InPlace];
            }

            if (SdkSpriteEffectOperations.TryClassify(descriptor, out var spriteEffectKind))
            {
                return spriteEffectKind == SdkSpriteEffectOperationKind.ShowLevel ? [InPlace] : [];
            }

            if (SdkTileChangeOperations.TryClassify(descriptor, out var tileChangeKind))
            {
                return tileChangeKind switch
                {
                    SdkTileChangeOperationKind.WorldCollect or SdkTileChangeOperationKind.WorldTileChange => [InPlaceWithOffset, InPlaceWithOffset],
                    SdkTileChangeOperationKind.ChangeCell or SdkTileChangeOperationKind.ChangeFlags or SdkTileChangeOperationKind.ChangeRow => [InPlace],
                    SdkTileChangeOperationKind.WorldSetTile => [InPlaceWithOffset, InPlaceWithOffset, InPlace],
                    _ => [],
                };
            }
        }

        return [];
    }

    // The value of a runtime operand the reader takes as a constant, within a range. Its entry declares the operand
    // CompileTime, which is what keeps a function that passes its parameter there expanded: an operand read as a
    // constant without that declaration is the reader's defect.
    private static int CompileTimeRange(ResolvedTargetIntrinsicCall resolved, TargetIntrinsicRuntimeOperand operand, int min, int max, string context) =>
        SdkCallReader.ConstRange(DeclaredCompileTime(resolved, operand), min, max, context);

    private static ExpressionSyntax DeclaredCompileTime(ResolvedTargetIntrinsicCall resolved, TargetIntrinsicRuntimeOperand operand) =>
        RuntimeOperandForm(resolved.Descriptor, operand.Slot) == OperandForm.CompileTime
            ? operand.Expression
            : throw new InternalCompilerError($"{resolved.Descriptor.Name} reads argument {operand.Slot + 1} as a constant, but does not declare it a compile-time operand.");

    /// <summary>
    /// Whether an operand is one the readers take in place: a constant, a variable, a field path or an element
    /// with a constant index, or a cast of one. It names nothing about the operand's range.
    /// </summary>
    public static bool IsInPlaceOperand(ExpressionSyntax expression) => expression switch
    {
        ConstantSyntax or IdentifierSyntax => true,
        MemberAccessSyntax memberAccess => IsStoragePath(memberAccess),
        IndexExpressionSyntax indexExpression => SdkCallReader.TryConstValue(indexExpression.Index, out _),
        CastSyntax cast => IsInPlaceOperand(cast.Expression),
        _ => false,
    };

    // The member paths ReadStorageLocation reads, a runtime element index included.
    private static bool IsStoragePath(ExpressionSyntax expression) => expression switch
    {
        IdentifierSyntax => true,
        MemberAccessSyntax { Target: IndexExpressionSyntax indexExpression } => IsInPlaceOperand(indexExpression.Index),
        MemberAccessSyntax memberAccess => IsStoragePath(memberAccess.Target),
        _ => false,
    };

    private static bool IsPluginSpriteDrawDescriptor(TargetIntrinsicDescriptor descriptor) =>
        descriptor.PluginOperation.CallKind == SdkPluginOperationCallKind.Statement
        && descriptor.PluginOperation.RuntimeArity is 5 or 6
        && descriptor.PluginOperation.CompileTimeOperands.Any(operand => operand.Role == SdkPluginOperandRole.AssetRef);

    // A rejected operand is quoted as the caller spells it, and the diagnostic is placed on that expression.
    private static CompilerDiagnosticException NotInPlace(ExpressionSyntax expression, string context, string kind) =>
        Diagnostics.Error(expression.Span, DiagnosticCodes.SdkArgumentForm, $"{context} must be {kind} constant or variable, not '{LanguageFrontend.SourceText(expression)}'; store it in a local first.");

    public static SdkByteExpression ReadByteExpression(ExpressionSyntax expression, string context) =>
        ReadByteExpression(expression, context, "a byte");

    private static SdkByteExpression ReadByteExpression(ExpressionSyntax expression, string context, string kind)
    {
        switch (expression)
        {
            case EvaluatedArgument operand:
                return new SdkByteExpression.Variable(operand.Location);
            case ConstantSyntax:
                return new SdkByteExpression.Constant(SdkCallReader.ConstRange(expression, 0, 255, context));
            case IdentifierSyntax { Identifier: "true" }:
                return new SdkByteExpression.Constant(1);
            case IdentifierSyntax { Identifier: "false" }:
                return new SdkByteExpression.Constant(0);
            case IdentifierSyntax identifier:
                return new SdkByteExpression.Variable(new SdkStorageLocation.Local(identifier.Identifier));
            case MemberAccessSyntax memberAccess:
                return new SdkByteExpression.Variable(ReadStorageLocation(memberAccess, context));
            case IndexExpressionSyntax indexExpression when SdkCallReader.TryConstValue(indexExpression.Index, out _):
                return new SdkByteExpression.Variable(IndexedElementLocation(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index, context));
            case CastSyntax cast:
                return ReadByteExpression(cast.Expression, context, kind);
            default:
                throw NotInPlace(expression, context, kind);
        }
    }

    // The screen coordinate of the screen-space sprite draws, as the sprite draw row of
    // docs/Portable2DSdk.md describes it; Sprite.DrawWorld reads full words instead. An explicit byte cast keeps
    // its extension, so a target that places pieces with word arithmetic reads (u8)-6 as 250, as byte targets do.
    // A constant is the i16 it spells, so -12 is 12 px past the top or left edge and 300 is past the other one. The
    // language frontend spells an i8 operand as an (i8) cast of it (LanguageFrontend.CaptureInPlaceOperands).
    private static SdkWordExpression ReadScreenSpriteCoordinate(ExpressionSyntax expression, string context) =>
        expression switch
        {
            EvaluatedArgument argument => argument.Word,
            ConstantSyntax => new SdkWordExpression.Constant(SdkCallReader.ConstRange(expression, short.MinValue, short.MaxValue, context)),
            CastSyntax { Type: "u8" or "i8" } cast => ApplyByteCast(
                cast.Type,
                SdkCallReader.TryConstValue(cast.Expression, out var constant)
                    ? new SdkWordExpression.Constant(SdkArgumentRange.Checked(constant, short.MinValue, short.MaxValue, context, cast.Expression.Span))
                    : ReadScreenSpriteCoordinate(cast.Expression, context)),
            CastSyntax cast => ReadScreenSpriteCoordinate(cast.Expression, context),
            _ => ReadByteExpression(expression, context, "an i16") switch
            {
                SdkByteExpression.Constant constant => new SdkWordExpression.Constant(constant.Value),
                SdkByteExpression.Variable variable => new SdkWordExpression.Variable(variable.Location),
                var other => throw new InternalCompilerError($"Unsupported sprite coordinate '{other.GetType().Name}'."),
            },
        };

    // A u8 cast zero-extends its byte and an i8 cast sign-extends it.
    private static SdkWordExpression ApplyByteCast(string type, SdkWordExpression value) =>
        (type, value) switch
        {
            ("u8", SdkWordExpression.Constant constant) => new SdkWordExpression.Constant((byte)constant.Value),
            ("u8", SdkWordExpression.Variable variable) => variable with { ByteExtension = SdkWordByteExtension.Zero },
            ("i8", SdkWordExpression.Constant constant) => new SdkWordExpression.Constant((sbyte)constant.Value),
            ("i8", SdkWordExpression.Variable variable) => variable with { ByteExtension = SdkWordByteExtension.Sign },
            _ => value,
        };

    public static SdkWordExpression ReadWordExpression(ExpressionSyntax expression, string context)
    {
        switch (expression)
        {
            case EvaluatedArgument operand:
                return operand.Word;
            case ConstantSyntax:
                return new SdkWordExpression.Constant(SdkCallReader.ConstRange(expression, short.MinValue, short.MaxValue, context));
            case IdentifierSyntax { Identifier: "true" }:
                return new SdkWordExpression.Constant(1);
            case IdentifierSyntax { Identifier: "false" }:
                return new SdkWordExpression.Constant(0);
            case IdentifierSyntax identifier:
                return new SdkWordExpression.Variable(new SdkStorageLocation.Local(identifier.Identifier));
            case MemberAccessSyntax memberAccess:
                return new SdkWordExpression.Variable(ReadStorageLocation(memberAccess, context));
            case IndexExpressionSyntax indexExpression when SdkCallReader.TryConstValue(indexExpression.Index, out _):
                return new SdkWordExpression.Variable(IndexedElementLocation(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index, context));
            case CastSyntax { Type: "u8" or "i8" } cast:
                return ApplyByteCast(cast.Type, ReadWordExpression(cast.Expression, context));
            case CastSyntax cast:
                return ReadWordExpression(cast.Expression, context);
            default:
                throw NotInPlace(expression, context, "an i16");
        }
    }

    private static SdkStorageLocation ReadStorageLocation(ExpressionSyntax expression, string context)
    {
        return expression switch
        {
            IdentifierSyntax identifier => new SdkStorageLocation.Local(identifier.Identifier),
            MemberAccessSyntax { Target: IndexExpressionSyntax indexExpression } memberAccess =>
                RuntimeIndexedFieldLocation(indexExpression, memberAccess.Member, context),
            MemberAccessSyntax memberAccess => new SdkStorageLocation.Field(
                ReadStorageLocation(memberAccess.Target, context),
                memberAccess.Member),
            _ => throw Diagnostics.Error(expression.Span, DiagnosticCodes.SdkArgumentForm,
                $"{context} reads a field of '{LanguageFrontend.SourceText(expression)}', which must be a variable, field or element; store it in a local first."),
        };
    }

    private static SdkStorageLocation RuntimeIndexedFieldLocation(IndexExpressionSyntax indexExpression, string fieldName, string context)
    {
        if (SdkCallReader.TryConstValue(indexExpression.Index, out var index))
        {
            return new SdkStorageLocation.Field(
                new SdkStorageLocation.IndexedElement(LocalDeclarations.StorageName(indexExpression.Base), SdkArgumentRange.Checked(index, 0, 255, context, indexExpression.Index.Span)),
                fieldName);
        }

        return new SdkStorageLocation.RuntimeIndexedField(
            LocalDeclarations.StorageName(indexExpression.Base),
            ReadByteExpression(indexExpression.Index, context),
            fieldName);
    }

    private static SdkStorageLocation IndexedElementLocation(string baseIdentifier, ExpressionSyntax index, string context)
    {
        var value = SdkCallReader.ConstRange(index, 0, 255, context);
        return new SdkStorageLocation.IndexedElement(baseIdentifier, value);
    }

    private static string? CompileTimeIdentifier(ResolvedTargetIntrinsicCall resolved, TargetIntrinsicOperandRole role)
    {
        return resolved.CompileTimeOperands
            .FirstOrDefault(operand => operand.Role == role)
            ?.Identifier;
    }

    private static int? CompileTimeConstant(ResolvedTargetIntrinsicCall resolved, TargetIntrinsicOperandRole role)
    {
        return resolved.CompileTimeOperands
            .FirstOrDefault(operand => operand.Role == role)
            ?.Constant;
    }

    // A box's width: a sprite asset's, or a constant.
    private static SdkAabbExtent ReadAabbExtent(
        ResolvedTargetIntrinsicCall resolved,
        TargetIntrinsicRuntimeOperand operand,
        string context,
        PluginOperandScope scope)
    {
        var expression = DeclaredCompileTime(resolved, operand);
        if (TryReadSpriteWidth(expression, scope.Functions, scope.TargetIntrinsics, scope.ResourceDeclarations, scope.RuntimeLocals, out var spriteId))
        {
            return new SdkAabbExtent.SpriteWidth(spriteId);
        }

        return new SdkAabbExtent.Constant(SdkCallReader.ConstRange(expression, 0, 255, context));
    }

    private static bool TryReadSpriteWidth(
        ExpressionSyntax expression,
        ProgramFunctions? functions,
        TargetIntrinsicCatalog? targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyDictionary<string, string>? runtimeLocals,
        out string spriteId)
    {
        spriteId = string.Empty;
        if (expression is CastSyntax cast)
        {
            return TryReadSpriteWidth(cast.Expression, functions, targetIntrinsics, resourceDeclarations, runtimeLocals, out spriteId);
        }

        if (expression is not FunctionCall call)
        {
            return false;
        }

        if (functions is null || !functions.TryGetValue(call.Name, out var function))
        {
            return false;
        }

        if (function.IsExtern)
        {
            if (targetIntrinsics is null || TargetAttributeReader.StringArgument(function, "intrinsic") is null)
            {
                return false;
            }

            var resolved = TargetIntrinsicResolver.ResolveCall(
                function,
                call,
                targetIntrinsics,
                resourceDeclarations,
                runtimeLocals);
            if (!IsPluginSpriteWidth(resolved.Descriptor))
            {
                return false;
            }

            spriteId = CompileTimeIdentifier(resolved, TargetIntrinsicOperandRole.AssetRef)
                       ?? throw new InternalCompilerError($"{resolved.Descriptor.Name} requires a compile-time sprite asset operand.");
            return true;
        }

        if (function.Block.Statements is not [ReturnSyntax { Expression.HasValue: true }])
        {
            return false;
        }

        var returned = LanguageFrontend.ExpandValueHelper(function, call, functions);
        return TryReadSpriteWidth(returned, functions, targetIntrinsics, resourceDeclarations, runtimeLocals, out spriteId);
    }

    /// <summary>
    /// Whether an operand is one the readers with a constant offset take in place: one <see cref="IsInPlaceOperand"/>
    /// takes, or such an operand plus or minus a constant, as in <c>y + 8</c> or <c>enemy.y - 1</c>.
    /// </summary>
    public static bool IsInPlaceOperandWithConstantOffset(ExpressionSyntax expression) =>
        TrySplitConstantOffset(expression, out var operand, out _)
            ? IsInPlaceOperand(operand)
            : IsInPlaceOperand(expression);

    // An operand plus or minus a constant, as the readers with a constant offset take it.
    private static bool TrySplitConstantOffset(ExpressionSyntax expression, out ExpressionSyntax operand, out int offset)
    {
        if (expression is BinaryExpressionSyntax { Operator.Symbol: "+" } plus)
        {
            if (SdkCallReader.TryConstValue(plus.Right, out offset))
            {
                operand = plus.Left;
                return true;
            }

            if (SdkCallReader.TryConstValue(plus.Left, out offset))
            {
                operand = plus.Right;
                return true;
            }
        }

        if (expression is BinaryExpressionSyntax { Operator.Symbol: "-" } minus
            && SdkCallReader.TryConstValue(minus.Right, out var subtracted))
        {
            (operand, offset) = (minus.Left, -subtracted);
            return true;
        }

        (operand, offset) = (expression, 0);
        return false;
    }

    private static (SdkWordExpression Expression, int Offset) ReadWordExpressionWithConstantOffset(ExpressionSyntax expression, string context)
    {
        TrySplitConstantOffset(expression, out var operand, out var offset);
        return (ReadWordExpression(operand, context), offset);
    }

    private static (SdkWordExpression Expression, int Offset) ReadWorldAabbCoordinate(ExpressionSyntax expression, string context)
    {
        if (SdkCallReader.TryConstValue(expression, out var value) && value is >= short.MinValue and <= short.MaxValue)
            return (new SdkWordExpression.Constant(value), 0);
        return ReadWordExpressionWithConstantOffset(expression, context);
    }

    // The language keeps a bool 0 or 1, so a flip reads as any byte does.
    private static SdkByteExpression ReadFlipXExpression(ExpressionSyntax flipX, string context) =>
        ReadByteExpression(flipX, context, "a bool");
}
