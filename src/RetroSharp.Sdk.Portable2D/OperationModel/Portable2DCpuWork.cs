using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The CPU-work contributors Portable2D's runtime adds to a frame (<see cref="SdkFrameBoundaryPlan"/>),
/// by id, and the coverage a CPU-work report lists as unknown for them until a target calibrates them.
/// </summary>
public static class Portable2DCpuWork
{
    public const string CameraPosition = "camera.position";
    public const string CameraApply = "camera.apply";
    public const string WorldPrepare = "world.prepare";
    public const string WorldCommit = "world.commit";

    public const string CollisionAabb = "collision.aabb";
    public const string CollisionHitTop = "collision.hit-top";
    public const string AudioUpdate = "audio.update";
    public const string SpriteDraw = "sprite.draw";

    public static IReadOnlyList<SdkCpuWorkUnknown> Unknowns { get; } =
    [
        new(CameraPosition, "Camera request and logical-position work is not yet calibrated."),
        new(CameraApply, "Camera application work is not yet calibrated independently from scene phases."),
        new(WorldPrepare, "Selected raw or packed edge preparation paths are not yet calibrated for this profile."),
        new(WorldCommit, "Selected visible-edge commit paths are not yet calibrated for this profile."),
        new(CollisionAabb, "Camera-relative AABB query paths are not yet calibrated for this profile."),
        new(CollisionHitTop, "Camera-relative hit-top query paths are not yet calibrated for this profile."),
        new(AudioUpdate, "Selected audio service paths do not yet have an accepted finite descriptor."),
        new(SpriteDraw, "Logical/metasprite draw preparation work is not yet calibrated."),
    ];
}
