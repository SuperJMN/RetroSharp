namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The rule that a sprite not drawn since the last publication is not seen (#1684), for a target whose draws write
/// the hardware sprites they reserve (NES and Mega Drive): each publication of the sprites hides every hardware sprite the
/// program's draws reserve right after it, so the next publication shows only the sprites drawn since. A frame
/// boundary that skips its publication hides none, so the sprites drawn before it join the next publication. A sprite
/// is hidden by its Y alone; its other bytes keep what the last draw wrote. Such a target emits the hide right after
/// each publication from this plan; it decides none of it. The Z80-family targets keep the rule by taking the table's
/// entries as the draws run instead (#4516), and hide nothing a draw reserves.
/// </summary>
/// <param name="End">The end of the last draw's reservation (<see cref="SpriteDrawPlan.End"/>): the hide hides the hardware sprites before it.</param>
public sealed record SpriteHidePlan(int End)
{
    /// <summary>
    /// The plan of a program whose draws reserve the hardware sprites of <paramref name="target"/> up to
    /// <paramref name="reservationEnd"/>, which <see cref="SpriteDrawPlan.Create"/> already keeps within the target's.
    /// </summary>
    public static SpriteHidePlan Create(SpriteDrawTarget target, int reservationEnd)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(reservationEnd);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reservationEnd, target.HardwareSprites);
        return new SpriteHidePlan(reservationEnd);
    }
}
