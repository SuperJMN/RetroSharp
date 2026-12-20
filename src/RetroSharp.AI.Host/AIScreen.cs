using System.Globalization;

namespace RetroSharp.AI.Host;

/// <summary>
/// The player's screen as a picture. On the Game Boy it is rebuilt from the console's video memory (#4459,
/// <see cref="GameBoyScreen"/>); on a target with no such renderer it is the frame the console gives, placed in the scene
/// (#4465, <see cref="AIFrameView"/>).
/// </summary>
public static class AIScreen
{
    /// <summary>
    /// The view of the screen the console shows now, or why there is none. On the Game Boy: built from one read of its
    /// bus (<see cref="AIGameSession.ReadBusAsync"/>) and nothing else; none when the console gives no video memory. On
    /// another target whose manifest says where its screen stands (<see cref="AIManifest.Screen"/>): the console's
    /// frame (<see cref="AIGameSession.ReadFrameAsync"/>), then the camera and the page's band as its RAM holds them;
    /// none when the console gives no frame, or one that is not the screen's. A band of rows the game shows its page
    /// over, a dialogue box, is left out, unless <paramref name="pageBand"/> asks for the screen as the player sees it:
    /// rebuilt from video memory, the view shows the scene under it; from a frame, which does not hold that scene, the
    /// view ends above it.
    /// </summary>
    public static async Task<AIScreenLook> LookAsync(AIGameSession session, bool pageBand = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var manifest = session.Manifest;
        if (manifest.Screen is not { } described)
        {
            return new AIScreenLook(null, $"Nothing says where the screen of a '{manifest.Target}' game stands in its scene, so no picture of it is placed.");
        }

        if (manifest.Target != GameBoyScreen.Target)
        {
            var frame = await session.ReadFrameAsync(cancellationToken).ConfigureAwait(false);
            if (frame.Frame is null)
            {
                return new AIScreenLook(null, $"The console gives no frame: {frame.Refusal}.");
            }

            // Read after the frame, which is newer than the request for it.
            var placed = await session.ReadNodesAsync([.. new[] { described.Camera, described.PageBand }.OfType<AIStorageNode>()], cancellationToken).ConfigureAwait(false);
            return AIFrameView.Place(frame.Frame, manifest.Viewport, (AIStructValue)placed[0], placed.Count > 1 ? (AIStructValue)placed[1] : null, pageBand);
        }

        var screen = new GameBoyScreen(described);
        var read = await session.ReadBusAsync(screen.Ranges, cancellationToken).ConfigureAwait(false);
        return read.Refusal is { } refusal
            ? new AIScreenLook(null, string.Create(
                CultureInfo.InvariantCulture,
                $"The console gives no video memory: asked for {refusal.Range.Length} byte(s) at 0x{refusal.Range.Start:X4}, it answered '{refusal.Answer}'."))
            : new AIScreenLook(screen.Render(read.Ranges, pageBand), null);
    }
}

/// <summary>What a look at the screen got: <see cref="View"/>, or, when it is null, <see cref="Reason"/>, why there is none.</summary>
public sealed record AIScreenLook(AIScreenView? View, string? Reason);
