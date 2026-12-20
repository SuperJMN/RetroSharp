namespace RetroSharp.FunctionalAcceptance;

/// <summary>
/// The camera's lifecycle as a machine shows it: a camera is requested when the game moves it, and visible
/// once the machine shows that camera or one past it. Resident, committed and visible are one stage.
/// </summary>
public sealed class FunctionalCameraLifecycleTracker
{
    private readonly List<(long Sequence, (int X, int Y) From, (int X, int Y) To)> pending = [];
    private (int X, int Y)? previousRequested;
    private long requestSequence;
    private long visibleSequence;

    /// <param name="requested">The camera the game holds.</param>
    /// <param name="visible">The camera the machine shows, or none while it shows no camera.</param>
    public FunctionalCameraLifecycleObservation Observe((int X, int Y) requested, (int X, int Y)? visible)
    {
        if (previousRequested != requested)
        {
            requestSequence++;
            pending.Add((requestSequence, previousRequested ?? requested, requested));
            previousRequested = requested;
        }

        // The game holds its camera only once a frame, so the screen can show a camera it passed between two
        // frames: a shown camera that has gone as far as a request on every axis the request moved shows it.
        if (visible is { } shown && pending.FindLastIndex(request => Reached(request.From, request.To, shown)) is var reached and >= 0)
        {
            visibleSequence = pending[reached].Sequence;
            pending.RemoveRange(0, reached + 1);
        }

        return new FunctionalCameraLifecycleObservation(requestSequence, visibleSequence, visibleSequence, visibleSequence);
    }

    private static bool Reached((int X, int Y) from, (int X, int Y) to, (int X, int Y) shown) =>
        Reached(from.X, to.X, shown.X) && Reached(from.Y, to.Y, shown.Y);

    private static bool Reached(int from, int to, int shown) =>
        to > from ? shown >= to : to < from ? shown <= to : true;
}
