namespace RetroSharp.TestFixtures;

using System.Reflection;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

/// <summary>
/// Marks a test class whose tests take long in total. <see cref="LongRunningTestFramework"/> starts its test cases
/// first and runs them beside each other, so that it ends with its slowest case instead of extending the end of the run.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
internal sealed class LongRunningAttribute : Attribute;

/// <summary>
/// xUnit's framework, but each test case of a <see cref="LongRunningAttribute"/> class that joins no named collection
/// is a test collection of its own, where xUnit makes a class one collection and runs its cases one after another;
/// those collections start first. xUnit runs them as it runs any collection: beside the others, within its parallel
/// threads. Register it with
/// <c>[assembly: TestFramework(LongRunningTestFramework.TypeName, "&lt;test assembly&gt;")]</c>.
/// </summary>
internal sealed class LongRunningTestFramework(IMessageSink messageSink) : XunitTestFramework(messageSink)
{
    public const string TypeName = "RetroSharp.TestFixtures.LongRunningTestFramework";

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(AssemblyName assemblyName, ISourceInformationProvider sourceInformationProvider, IMessageSink diagnosticMessageSink)
        : XunitTestFrameworkExecutor(assemblyName, sourceInformationProvider, diagnosticMessageSink)
    {
        protected override async void RunTestCases(
            IEnumerable<IXunitTestCase> testCases, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions)
        {
            using var runner = new AssemblyRunner(TestAssembly, testCases, DiagnosticMessageSink, executionMessageSink, executionOptions);
            await runner.RunAsync();
        }
    }

    private sealed class AssemblyRunner : XunitTestAssemblyRunner
    {
        public AssemblyRunner(
            ITestAssembly testAssembly,
            IEnumerable<IXunitTestCase> testCases,
            IMessageSink diagnosticMessageSink,
            IMessageSink executionMessageSink,
            ITestFrameworkExecutionOptions executionOptions)
            : base(testAssembly, testCases, diagnosticMessageSink, executionMessageSink, executionOptions)
        {
            TestCases = TestCases.Select(testCase => IsLongRunning(testCase.TestMethod.TestClass.Class) ? new OwnCollectionCase(testCase) : testCase).ToList();
            TestCollectionOrderer = new LongRunningFirst();
        }

        // A class that joins a named collection keeps it: the collection says its tests must not run apart.
        private static bool IsLongRunning(ITypeInfo testClass) =>
            testClass.GetCustomAttributes(typeof(LongRunningAttribute)).Any() && !testClass.GetCustomAttributes(typeof(CollectionAttribute)).Any();
    }

    // The runner makes these two from the case it was given to run, so they are never deserialized and need no
    // constructor for that.
#pragma warning disable xUnit3001
    // The collection of one case of a long-running class.
    private sealed class CaseCollection(ITestCollection classCollection, string caseName)
        : TestCollection(classCollection.TestAssembly, classCollection.CollectionDefinition, $"{classCollection.DisplayName}: {caseName}");

    // A case of a long-running class, in a collection of its own; it runs as the case it wraps.
    private sealed class OwnCollectionCase(IXunitTestCase testCase) : LongLivedMarshalByRefObject, IXunitTestCase
#pragma warning restore xUnit3001
    {
        public ITestMethod TestMethod { get; } = new TestMethod(
            new TestClass(new CaseCollection(testCase.TestMethod.TestClass.TestCollection, testCase.DisplayName), testCase.TestMethod.TestClass.Class),
            testCase.TestMethod.Method);

        public string DisplayName => testCase.DisplayName;

        public string SkipReason => testCase.SkipReason;

        public ISourceInformation SourceInformation
        {
            get => testCase.SourceInformation;
            set => testCase.SourceInformation = value;
        }

        public object[] TestMethodArguments => testCase.TestMethodArguments;

        public Dictionary<string, List<string>> Traits => testCase.Traits;

        public string UniqueID => testCase.UniqueID;

        public Exception InitializationException => testCase.InitializationException;

        public IMethodInfo Method => testCase.Method;

        public int Timeout => testCase.Timeout;

        public Task<RunSummary> RunAsync(
            IMessageSink diagnosticMessageSink,
            IMessageBus messageBus,
            object[] constructorArguments,
            ExceptionAggregator aggregator,
            CancellationTokenSource cancellationTokenSource) =>
            testCase.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource);

        public void Serialize(IXunitSerializationInfo info) => testCase.Serialize(info);

        public void Deserialize(IXunitSerializationInfo info) =>
            throw new NotSupportedException("A long-running case is made by the runner from the case it runs, never deserialized.");
    }

    // The collections of long-running cases first, in xUnit's default order otherwise.
    private sealed class LongRunningFirst : ITestCollectionOrderer
    {
        private readonly DefaultTestCollectionOrderer defaultOrderer = new();

        public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
            defaultOrderer.OrderTestCollections(testCollections).OrderBy(collection => collection is CaseCollection ? 0 : 1);
    }
}
