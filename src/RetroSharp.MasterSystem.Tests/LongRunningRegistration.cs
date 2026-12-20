using RetroSharp.TestFixtures;

// The test cases of classes marked [LongRunning] start first and run beside each other.
[assembly: Xunit.TestFramework(LongRunningTestFramework.TypeName, "RetroSharp.MasterSystem.Tests")]
