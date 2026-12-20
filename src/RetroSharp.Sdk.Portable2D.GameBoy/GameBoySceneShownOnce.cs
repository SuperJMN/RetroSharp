namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The scene the screen shows once, narrower than the screen, with the blank tile in the columns outside it and nothing
/// for a box probe there (SdkCameraStreamPlan.BlanksColumnsPastWorld): one scene of a constant width from column 0
/// (#3523), or, in a program that activates scenes, the active one, from the origin and width its activation stores,
/// while it is narrower than the screen (#3596). A column counted round a repeating active scene always lies inside it,
/// so a test against the active scene answers "outside" only while that scene shows once.
/// </summary>
internal sealed record GameBoySceneShownOnce(int? Width)
{
    /// <summary>HL = a map column: carry set when it lies outside the active scene. Keeps BC and HL; changes A and DE.</summary>
    internal const string ActiveOutsideLabel = "camera_active_world_outside";

    /// <summary>The active scene of a program that activates scenes.</summary>
    public static GameBoySceneShownOnce Active { get; } = new((int?)null);

    /// <summary>The single scene of <paramref name="width"/> columns.</summary>
    public static GameBoySceneShownOnce Single(int width) => new(width);

    /// <summary>
    /// Jumps to <paramref name="outside"/> when the column word at the addresses lies outside the scene. Changes A, and
    /// over the active scene DE and HL.
    /// </summary>
    public void EmitJumpIfWordOutside(IZ80FamilyCodeBuilder builder, ushort low, ushort high, string outside)
    {
        if (Width is { } width)
        {
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast(builder, low, high, width, outside);
            return;
        }

        builder.LoadA(low);
        builder.LoadLFromA();
        builder.LoadA(high);
        builder.LoadHFromA();
        EmitJumpIfHlOutside(builder, outside);
    }

    /// <summary>
    /// Jumps to <paramref name="outside"/> when the column in HL lies outside the scene. Keeps BC and HL; changes A, and
    /// over the active scene DE.
    /// </summary>
    public void EmitJumpIfHlOutside(IZ80FamilyCodeBuilder builder, string outside)
    {
        if (Width is { } width)
        {
            if (width <= byte.MaxValue)
            {
                builder.LoadAFromH();
                builder.OrAFromA();
                builder.JumpAbsolute(0xC2, outside); // JP NZ
                builder.LoadAFromL();
                builder.CompareImmediate(width);
                builder.JumpAbsolute(0xD2, outside); // JP NC
                return;
            }

            var inside = builder.CreateLabel("scene_hl_inside");
            builder.LoadAFromH();
            builder.CompareImmediate(width >> 8);
            builder.JumpRelative(0x38, inside); // JR C: H < width high -> inside
            builder.JumpAbsolute(0xC2, outside); // JP NZ: H > width high (or negative HL) -> outside
            builder.LoadAFromL();
            builder.CompareImmediate(width & 0xFF);
            builder.JumpAbsolute(0xD2, outside); // JP NC: L >= width low -> outside
            builder.Label(inside);
            return;
        }

        builder.JumpAbsolute(0xCD, ActiveOutsideLabel); // CALL
        builder.JumpAbsolute(0xDA, outside); // JP C
    }

    /// <summary>
    /// Jumps to <paramref name="showsOnce"/> while the active scene does not declare horizontal repeat
    /// (Scene.RepeatHorizontally, #3901, #4016), and before any activation, when RepeatsHorizontally is 0. Changes A.
    /// Only emitted when the program mixes repeating and non-repeating scenes.
    /// </summary>
    public static void EmitJumpIfActiveSceneShowsOnce(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldActivationBlock activation,
        string showsOnce)
    {
        builder.LoadA(activation.RepeatsHorizontally);
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, showsOnce); // JP Z
    }

    /// <summary>
    /// camera_active_world_outside: HL - origin, unsigned, not below the active scene's width (or the composite map's
    /// width before any activation, when Width is 0), so a column left of the scene too. Keeps BC and HL; changes A and DE.
    /// </summary>
    public static void EmitActiveOutsideRoutine(
        IZ80FamilyCodeBuilder builder,
        Portable2DGameBoyRam.WorldActivationBlock activation,
        int compositeMapWidth)
    {
        var hasWidth = builder.CreateLabel("camera_active_world_outside_has_width");
        var useComposite = builder.CreateLabel("camera_active_world_outside_composite");
        builder.Label(ActiveOutsideLabel);
        builder.LoadA(activation.OriginTileXLow);
        builder.LoadEFromA();
        builder.LoadAFromL();
        builder.Emit(0x93); // SUB E
        builder.LoadEFromA();
        builder.LoadA(activation.OriginTileXHigh);
        builder.LoadDFromA();
        builder.LoadAFromH();
        builder.Emit(0x9A); // SBC A,D
        builder.LoadDFromA(); // DE = the column from the origin
        builder.LoadA(activation.WidthLow);
        builder.OrAFromA();
        builder.JumpRelative(0x20, hasWidth); // JR NZ: active width low != 0
        builder.LoadA(activation.WidthHigh);
        builder.OrAFromA();
        builder.JumpRelative(0x28, useComposite); // JR Z: before any activation -> use composite width
        builder.LoadA(activation.WidthLow);
        builder.Label(hasWidth);
        builder.Emit(0x37); // SCF
        builder.Emit(0x9B); // SBC A,E
        builder.LoadA(activation.WidthHigh);
        builder.Emit(0x9A); // SBC A,D: carry when width - 1 - column borrows
        builder.Emit(0xC9); // RET
        builder.Label(useComposite);
        builder.LoadAImmediate(compositeMapWidth & 0xFF);
        builder.Emit(0x37); // SCF
        builder.Emit(0x9B); // SBC A,E
        builder.LoadAImmediate(compositeMapWidth >> 8);
        builder.Emit(0x9A); // SBC A,D
        builder.Emit(0xC9); // RET
    }
}
