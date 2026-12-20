namespace RetroSharp.Sdk;

using RetroSharp.Language.Frontend;
using RetroSharp.Sdk.CompilerModel;

public static class SharedBodyCompilation
{
    /// <summary>
    /// Compiles a program with the bodies the decision shares and, while the RAM for locals has no room for all of it,
    /// with fewer, as the program fits: without the functions whose parameters take bytes of that RAM
    /// (<see cref="SharedBodyChoice.NoRoomForParameters"/>), then with no shared body
    /// (<see cref="SharedBodyChoice.NoRoomForBodies"/>), since a body's locals go above every variable that lives as
    /// long as the program, where a copy's go beside its call. <paramref name="compile"/> is given the room, for
    /// <see cref="IFrontendProgram.PlanSharedBodies"/>. A program that fits with no shared body either fails with what it needs then.
    /// </summary>
    public static T WhereTheyFit<T>(Func<SharedBodyRoom, T> compile)
    {
        foreach (var room in new[] { SharedBodyRoom.All, SharedBodyRoom.WithoutParameters })
        {
            try
            {
                return compile(room);
            }
            catch (CapacityExceededException full) when (full.UserStorage is not null)
            {
                continue;
            }
        }

        return compile(SharedBodyRoom.None);
    }

    /// <summary>
    /// The build report's <c>sharedBodies</c>: each function the program would emit two copies or more of, for
    /// each storage its calls give its receiver, ref and aggregate parameters, whether one body is shared, its copies, the estimate of one, what sharing saves and can cost a frame, and why it stays
    /// expanded. A program with no such function writes no section.
    /// </summary>
    public static IEnumerable<BuildReportSection> ReportSection(IReadOnlyList<SharedBodyChoice> choices) =>
        choices.Count > 0 ? [new BuildReportSection("sharedBodies", choices)] : [];
}
