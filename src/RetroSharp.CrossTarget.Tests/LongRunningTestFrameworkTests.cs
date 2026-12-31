namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

/// <summary>
/// The cases of a <see cref="LongRunningAttribute"/> class (including derived classes that inherit it from an abstract
/// <c>RetroSharp.TestSupport</c> base) run beside each other, so that such a class ends with its slowest case instead of
/// their sum (#4622, #4798). The test runs such a class through the framework on two threads of its own, since suite.py
/// may give this project a single one.
/// </summary>
public sealed class LongRunningTestFrameworkTests
{
    [Fact]
    public async Task The_cases_of_a_long_running_class_run_beside_each_other()
    {
        var assembly = typeof(MeetingCases).Assembly;
        var testClass = Reflector.Wrap(typeof(MeetingCases));
        var collection = new TestCollection(new TestAssembly(Reflector.Wrap(assembly)), null, nameof(MeetingCases));
        var cases = testClass.GetMethods(includePrivateMethods: false)
            .Where(method => method.GetCustomAttributes(typeof(FactAttribute)).Any())
            .Select(method => new XunitTestCase(
                new NullMessageSink(), TestMethodDisplay.ClassAndMethod, TestMethodDisplayOptions.None, new TestMethod(new TestClass(collection, testClass), method)))
            .ToArray();
        var finished = new FinishedSink();

        using var framework = new LongRunningTestFramework(new NullMessageSink());
        using var executor = framework.GetExecutor(assembly.GetName());
        executor.RunTests(cases, finished, new TwoThreads());

        var run = await finished.Run;
        Assert.Equal((2, 0), (run.TestsRun, run.TestsFailed));
    }

    // These classes are private so that the project's own run does not discover their cases.
#pragma warning disable xUnit1000
    [LongRunning]
    private abstract class MeetingCasesBase
    {
        private static readonly CountdownEvent Started = new(2);

        [Fact]
        public void One_case_waits_for_the_other_to_start() => MeetTheOtherCase();

        [Fact]
        public void The_other_case_starts_while_it_waits() => MeetTheOtherCase();

        // Run one after another, the first case waits in vain, until suite.py's --hang-minutes names the test.
        private static void MeetTheOtherCase()
        {
            Started.Signal();
            Started.Wait();
        }
    }

    private sealed class MeetingCases : MeetingCasesBase;
#pragma warning restore xUnit1000

    private sealed class FinishedSink : LongLivedMarshalByRefObject, IMessageSink
    {
        private readonly TaskCompletionSource<ITestAssemblyFinished> run = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ITestAssemblyFinished> Run => run.Task;

        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestAssemblyFinished finished)
            {
                run.SetResult(finished);
            }

            return true;
        }
    }

    private sealed class TwoThreads : ITestFrameworkExecutionOptions
    {
        private readonly Dictionary<string, object?> values = new() { ["xunit.execution.MaxParallelThreads"] = 2 };

        public TValue GetValue<TValue>(string name) => values.TryGetValue(name, out var value) ? (TValue)value! : default!;

        public void SetValue<TValue>(string name, TValue value) => values[name] = value;
    }
}
