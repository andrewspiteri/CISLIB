using CIS.Hosting;
using CIS.Management;
using CIS.RestClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class CentralBootstrapLifetimeTests
{
    private const string Endpoint = "https://management.example.test/";

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("registration")]
    [DataRow("endpoint")]
    [DataRow("managementRetry")]
    [DataRow("configurationRetry")]
    [DataRow("zero")]
    [DataRow("overBudget")]
    [DataRow("environment")]
    [DataRow("clock")]
    [DataRow("cohort")]
    public void InconsistentBootstrapProfilesFailBeforeCredentialAcquisition(string fault)
    {
        CISApplicationCentralConfigurationOptions options = Options(_ => throw new AssertFailedException(), fault);
        Assert.ThrowsExactly<ArgumentException>(() => new CISApplicationCentralConfiguration(options));
    }

    [TestMethod]
    public async Task MissingPreparationIsRejectedAndTheEmptyOwnerCanRetire()
    {
        var bootstrap = new CISApplicationCentralConfiguration(Options(_ =>
            Task.FromResult<CISApplicationCentralConfigurationPreparation>(null!)));
        Assert.AreEqual(TimeSpan.FromMinutes(5), bootstrap.Timeout);
        Assert.AreSame(TimeProvider.System, bootstrap.Clock);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bootstrap.PrepareCredentialsAsync(CancellationToken.None));
        await bootstrap.DisposeAsync();
    }

    [TestMethod]
    [DataRow("wrong", "configuration")]
    [DataRow("management", "wrong")]
    [DataRow("management", "configuration")]
    public async Task InvalidOrUnboundProfilesRetainBothRetirementAndDisposalFailures(string ordinary, string central)
    {
        var owner = new Owner { Failure = new IOException("dispose") };
        var failure = new InvalidOperationException("retire");
        var bootstrap = new CISApplicationCentralConfiguration(Options(_ => Task.FromResult(
            Preparation(owner, ordinary, central, () => Task.FromException(failure)))));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bootstrap.PrepareCredentialsAsync(CancellationToken.None));
        AggregateException cleanup = await Assert.ThrowsExactlyAsync<AggregateException>(bootstrap.DisposeAsync);
        CollectionAssert.AreEquivalent(new Exception[] { failure, owner.Failure }, cleanup.Flatten().InnerExceptions.ToArray());
        Assert.AreEqual(1, owner.Disposals);
    }

    [TestMethod]
    public async Task StopJoinsAcquisitionAndRetiresTheReturnedOwnerBeforeDisposalEvenAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var owner = new Owner();
        var result = new TaskCompletionSource<CISApplicationCentralConfigurationPreparation>(TaskCreationOptions.RunContinuationsAsynchronously);
        int retirements = 0;
        var bootstrap = new CISApplicationCentralConfiguration(Options(_ => result.Task));
        Task preparing = bootstrap.PrepareCredentialsAsync(cancellation.Token);
        bootstrap.BeginStopping();
        Task retiring = bootstrap.RetireBootstrapAsync();
        Assert.IsFalse(retiring.IsCompleted);
        await cancellation.CancelAsync();
        result.SetResult(Preparation(owner, "management", "configuration", () =>
        {
            Assert.AreEqual(0, owner.Disposals);
            retirements++;
            return Task.CompletedTask;
        }));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => preparing);
        await retiring.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => bootstrap.PrepareCredentialsAsync(CancellationToken.None));
        await bootstrap.DisposeAsync();
        Assert.AreEqual(1, retirements);
        Assert.AreEqual(1, owner.Disposals);
    }

    private static CISApplicationCentralConfigurationOptions Options(
        Func<CancellationToken, Task<CISApplicationCentralConfigurationPreparation>> prepare, string? fault = null)
        => new(new ManagementClientOptions("management")
        {
            BaseUrl = Endpoint,
            ReadRetryPolicy = fault == "managementRetry" ? RestRetryPolicy.TransientHttp : null
        }, new ManagementConfigurationClientOptions(fault == "duplicate" ? "management" : "configuration")
        {
            BaseUrl = fault == "endpoint" ? "https://other.example.test/" : Endpoint,
            ReadRetryPolicy = fault == "configurationRetry" ? RestRetryPolicy.TransientHttp : null
        }, new ManagementRegistrationOptions(fault == "registration" ? "different" : "management"), prepare)
        {
            Timeout = TimeSpan.FromSeconds(fault switch
            {
                "zero" => 0,
                "overBudget" => 301,
                _ => 300
            }),
            Environment = fault == "environment" ? EnvironmentOptions.EnvironmentName + "-other" : EnvironmentOptions.EnvironmentName,
            TimeProvider = fault == "clock" ? null! : TimeProvider.System,
            ExpectedCohortId = fault == "cohort" ? "" : "canary"
        };

    private static CISApplicationCentralConfigurationPreparation Preparation(Owner owner, string ordinary, string central, Func<Task> retire)
        => new(owner, new RestClientOptions(ordinary), new RestClientOptions(central), _ => { }, (_, _) => Task.CompletedTask, retire);

    private sealed class Owner : IAsyncDisposable
    {
        internal Exception? Failure
        {
            get; init;
        }
        internal int Disposals
        {
            get; private set;
        }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return Failure is null ? ValueTask.CompletedTask : ValueTask.FromException(Failure);
        }
    }
}
