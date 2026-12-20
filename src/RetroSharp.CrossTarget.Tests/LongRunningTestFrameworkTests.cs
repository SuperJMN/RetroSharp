namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The cases of a <see cref="LongRunningAttribute"/> class (including derived classes that inherit it from an abstract
/// <c>RetroSharp.TestSupport</c> base) run beside each other, so that such a class ends with its slowest case instead of
/// their sum (#4622, #4798). Each case waits for the other to start: run one after another, the first waits in vain,
/// until suite.py's --hang-minutes names it. The two run together: a filter that selects one alone hangs too.
/// </summary>
[LongRunning]
public abstract class LongRunningTestFrameworkBaseTests
{
    private static readonly CountdownEvent Started = new(2);

    [Fact]
    public void One_case_waits_for_the_other_to_start() => MeetTheOtherCase();

    [Fact]
    public void The_other_case_starts_while_it_waits() => MeetTheOtherCase();

    private static void MeetTheOtherCase()
    {
        Started.Signal();
        Started.Wait();
    }
}

public sealed class LongRunningTestFrameworkTests : LongRunningTestFrameworkBaseTests;
