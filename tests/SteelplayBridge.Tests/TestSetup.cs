using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SteelplayBridge.Tests;

[TestClass]
public static class TestSetup
{
    /// <summary>Tests must never write into the user's real event log.</summary>
    [AssemblyInitialize]
    public static void RedirectEventLog(TestContext context) =>
        BridgeEventLog.Path = Path.Combine(Path.GetTempPath(), "nito-tests-events.log");
}
