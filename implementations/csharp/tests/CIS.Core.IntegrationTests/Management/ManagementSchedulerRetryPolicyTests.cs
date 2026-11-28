using CIS.Management;
using CIS.Management.Service.Persistence;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("ManagementService")]
public sealed class ManagementSchedulerRetryPolicyTests
{
    [TestMethod]
    public void CapturedDefaultRetryStartsAtFiveSecondsForPreentryAndFirstFailureThenDoublesWithinSixtySeconds()
    {
        ManagementSchedulerRetryPolicy retry = ManagementSchedulerRetryPolicy.Automatic(16);
        Assert.AreEqual(5000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 0));
        Assert.AreEqual(5000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 1));
        Assert.AreEqual(10000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 2));
        Assert.AreEqual(20000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 3));
        Assert.AreEqual(40000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 4));
        Assert.AreEqual(60000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 5));
        Assert.AreEqual(60000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 16));
    }

    [TestMethod]
    public void ConfiguredInitialAndMaximumDelaysRemainTheAcceptedPolicy()
    {
        var retry = new ManagementSchedulerRetryPolicy(true, 16, "10000", "20000");
        Assert.AreEqual(10000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 0));
        Assert.AreEqual(10000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 1));
        Assert.AreEqual(20000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 2));
        Assert.AreEqual(20000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 3));
        Assert.AreEqual(20000L, PostgreSqlManagementStore.SchedulerRetryDelayMilliseconds(retry, 16));
    }
}
