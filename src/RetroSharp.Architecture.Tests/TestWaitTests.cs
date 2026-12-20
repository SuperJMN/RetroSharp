namespace RetroSharp.Architecture.Tests;

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using RetroSharp.TestSupport;

/// <summary>
/// No test project bounds by wall clock a wait for what must happen, nor reads the clock to assert seconds (#3667):
/// Directory.Build.targets gives every test project Microsoft.CodeAnalysis.BannedApiAnalyzers with
/// src/RetroSharp.TestSupport/BannedSymbols.txt, which fails its build on each such call, found by its symbol. These
/// tests run that analyzer and that list on each form. tools/test/tests/test_waits.py holds the Python tests of tools/
/// to the same rule (#3594).
/// </summary>
public sealed class TestWaitTests
{
    private const string BannedSymbols = "src/RetroSharp.TestSupport/BannedSymbols.txt";

    [Theory]
    [InlineData("var watch = Stopwatch.StartNew();")]
    [InlineData("var started = DateTime.UtcNow;")]
    [InlineData("var started = DateTimeOffset.Now;")]
    [InlineData("var started = Environment.TickCount64;")]
    [InlineData("var clock = TimeProvider.System;")]
    [InlineData("for (var poll = 0; poll < 600; poll++) { Thread.Sleep(50); }")]
    [InlineData("var tries = 0; while (tries++ < 600) { await Task.Delay(TimeSpan.FromMilliseconds(50)); }")]
    [InlineData("await Task.WhenAny(task, Task.Delay(5000));")]
    [InlineData("process.WaitForExit(30000);")]
    [InlineData("var exited = process.WaitForExit(TimeSpan.FromMinutes(10));")]
    [InlineData("var ended = task.Wait(5000);")]
    [InlineData("Task.WaitAll([task], 5000);")]
    [InlineData("var index = Task.WaitAny([task], TimeSpan.FromSeconds(5));")]
    [InlineData("await task.WaitAsync(TimeSpan.FromSeconds(5));")]
    [InlineData("var value = await answer.WaitAsync(TimeSpan.FromSeconds(5));")]
    [InlineData("var joined = thread.Join(5000);")]
    [InlineData("var signalled = handle.WaitOne(5000);")]
    [InlineData("var entered = await gate.WaitAsync(5000);")]
    [InlineData("var set = signal.Wait(5000);")]
    [InlineData("var taken = Monitor.TryEnter(gate, 5000);")]
    [InlineData("var done = SpinWait.SpinUntil(() => task.IsCompleted, 5000);")]
    [InlineData("var item = queue.TryTake(out var next, 5000);")]
    [InlineData("using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));")]
    [InlineData("using var source = new CancellationTokenSource(); source.CancelAfter(5000);")]
    [InlineData("var cpu = process.TotalProcessorTime;")]
    [InlineData("using var timer = new System.Threading.Timer(_ => { }, null, 5000, Timeout.Infinite);")]
    [InlineData("using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50)); await timer.WaitForNextTickAsync();")]
    [InlineData("using var timer = new System.Timers.Timer(5000);")]
    [InlineData("var signalled = Monitor.Wait(gate, 5000);")]
    [InlineData("var all = WaitHandle.WaitAll([handle], 5000);")]
    [InlineData("var any = WaitHandle.WaitAny([handle], TimeSpan.FromSeconds(5));")]
    [InlineData("var counted = countdown.Wait(5000);")]
    [InlineData("var met = barrier.SignalAndWait(5000);")]
    [InlineData("var read = locks.TryEnterReadLock(5000);")]
    public async Task A_clock_read_or_a_timed_wait_fails_the_build_of_a_test_project(string statement) =>
        Assert.NotEmpty(await Banned(statement));

    [Theory]
    [InlineData("process.WaitForExit();")]
    [InlineData("await process.WaitForExitAsync();")]
    [InlineData("task.Wait();")]
    [InlineData("task.Wait(CancellationToken.None);")]
    [InlineData("thread.Join(); handle.WaitOne(); signal.Wait(); await gate.WaitAsync();")]
    [InlineData("var limit = TimeSpan.FromMinutes(10); var never = Timeout.InfiniteTimeSpan;")]
    [InlineData("var joined = string.Join(\", \", \"a\", \"b\");")]
    public async Task A_wait_with_no_bound_of_its_own_builds(string statement) =>
        Assert.Empty(await Banned(statement));

    [Fact]
    public void Poll_looks_again_until_the_condition_holds()
    {
        var looks = 0;

        Poll.Until(() => ++looks == 3);

        Assert.Equal(3, looks);
    }

    // The statement in a method whose locals give each form its receiver, compiled against the runtime's assemblies.
    private static Task<ImmutableArray<Diagnostic>> Banned(string statement) =>
        BannedSymbolsProbe.Banned(
            $$"""
            using System;
            using System.Collections.Concurrent;
            using System.Diagnostics;
            using System.Threading;
            using System.Threading.Tasks;

            class C
            {
                async Task M(Process process, Task task, Task<int> answer, Thread thread, WaitHandle handle, SemaphoreSlim gate,
                    ManualResetEventSlim signal, BlockingCollection<int> queue, CountdownEvent countdown, Barrier barrier,
                    ReaderWriterLockSlim locks)
                {
                    {{statement}}
                }
            }
            """,
            BannedSymbols);
}
