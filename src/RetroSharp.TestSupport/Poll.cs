namespace RetroSharp.TestSupport;

/// <summary>
/// How a test waits for what must happen when only looking again shows it (a lock file taken, a process's memory):
/// with no bound of its own. A deadline of the test's own guesses how long a correct run takes, which the load of other
/// sessions' runs overruns; suite.py's --hang-minutes is the one bound, and it names the test that overruns it (#3667).
/// BannedSymbols.txt keeps every other pause and timed wait out of the test projects.
/// </summary>
internal static class Poll
{
    private const int PauseMilliseconds = 20;

    public static void Until(Func<bool> condition)
    {
        while (!condition())
        {
#pragma warning disable RS0030 // The tests' one pause: between two looks at a condition, which no bound cuts short.
            Thread.Sleep(PauseMilliseconds);
#pragma warning restore RS0030
        }
    }
}
