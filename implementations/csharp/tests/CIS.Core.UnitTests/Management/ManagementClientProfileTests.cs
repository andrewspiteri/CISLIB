using CIS.CommonTesting;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.RestClient;
using CIS.RestClient.Hosting;
using CIS.RestClient.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementClientProfileTests
{
    private const string Endpoint = "https://service.invalid/tenant";

    private sealed record Profile(Func<RestClientOptions, RestClientOptions> Configure, Action<IServiceCollection> Register);

    private static Profile Create(string family)
    {
        var management = new ManagementClientOptions("owner") { BaseUrl = Endpoint };
        var settings = new ManagementConfigurationClientOptions("owner") { BaseUrl = Endpoint };
        var scheduler = new ManagementSchedulerClientOptions("owner") { BaseUrl = Endpoint };
        return family switch
        {
            "management" => new(rest => rest.ConfigureCisManagementRestClient(management),
                services => services.AddCisManagementClient(management)),
            "configuration" => new(rest => rest.ConfigureCisManagementConfigurationRestClient(settings),
                services => services.AddCisManagementConfigurationClient(settings)),
            "scheduler" => new(rest => rest.ConfigureCisManagementSchedulerRestClient(scheduler),
                services => services.AddCisManagementSchedulerClient(scheduler)),
            _ => throw new ArgumentOutOfRangeException(nameof(family))
        };
    }

    [TestMethod]
    [DataRow("management")]
    [DataRow("configuration")]
    [DataRow("scheduler")]
    public void DedicatedProfilesRejectConflictingIdentityTransportAndRetryPolicy(string family)
    {
        var profile = Create(family);
        Assert.ThrowsExactly<ArgumentException>(() => profile.Configure(new("other")));
        foreach (var competing in new RestClientOptions[]
        {
            new("owner") { ConfigureRequest = (_, _) => Task.CompletedTask },
            new("owner") { ResponseMapper = new UnusedMapper() },
            new("owner") { Codec = RestDefaultContentCodec.Instance },
            new("owner") { RetryPolicy = RestRetrySelection.Named("read") },
            new("owner") { BaseUrl = "relative" },
            new("owner") { BaseUrl = "https://service.invalid/other" }
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => profile.Configure(competing));
        }

        var rest = profile.Configure(new("owner")
        {
            BaseUrl = Endpoint + "/"
        });
        string[] aliases = rest.Operations.ToArray();
        Assert.AreSame(rest, profile.Configure(rest));
        CollectionAssert.AreEqual(aliases, rest.Operations.ToArray());
        var services = new ServiceCollection();
        Assert.ThrowsExactly<InvalidOperationException>(() => profile.Register(services));
        services.AddCisRestClient(rest);
        profile.Register(services);
        Assert.ThrowsExactly<InvalidOperationException>(() => profile.Register(services));
    }

    [TestMethod]
    [DataRow("configuration")]
    [DataRow("scheduler")]
    public void ConfigurationAndSchedulerPreserveTighterLimitsAndRefuseUnrelatedOperations(string family)
    {
        var profile = Create(family);
        var rest = new RestClientOptions("owner");
        rest.Operations.Add("unrelated");
        Assert.ThrowsExactly<ArgumentException>(() => profile.Configure(rest));
        rest = new("owner");
        rest.Limits.MaxErrorBodyBytes = 0;
        Assert.ThrowsExactly<ArgumentException>(() => profile.Configure(rest));
        rest.Limits.MaxErrorBodyBytes = 512;
        rest.Limits.MaxErrorMessageScalars = 128;
        rest.Limits.MaxResponseBytes = 65536;
        profile.Configure(rest);
        Assert.AreEqual(512, rest.Limits.MaxErrorBodyBytes);
        Assert.AreEqual(128, rest.Limits.MaxErrorMessageScalars);
        Assert.AreEqual(65536L, rest.Limits.MaxResponseBytes);
    }

    [TestMethod]
    [DataRow("management")]
    [DataRow("configuration")]
    [DataRow("scheduler")]
    public void AnUnpreparedOrInconsistentOwnerDoesNotAcquireTypedPorts(string family)
    {
        var profile = Create(family);
        void Refuse(RestClientOptions options)
        {
            var services = new ServiceCollection();
            services.AddCisRestClient(options);
            int before = services.Count;
            Assert.ThrowsExactly<InvalidOperationException>(() => profile.Register(services));
            Assert.AreEqual(before, services.Count);
        }

        Refuse(new("owner"));
        var changed = profile.Configure(new("owner"));
        changed.BaseUrl = "https://other.invalid/tenant";
        Refuse(changed);
        changed = profile.Configure(new("owner"));
        changed.Limits.MaxErrorBodyBytes = 0;
        Refuse(changed);
        changed = profile.Configure(new("owner"));
        changed.ConfigureRequest = (_, _) => Task.CompletedTask;
        Refuse(changed);
        if (family == "management")
        {
            changed = profile.Configure(new("owner"));
            changed.Limits.MaxResponseBytes = 8192;
            Refuse(changed);
            return;
        }

        changed = profile.Configure(new("owner"));
        changed.Limits.MaxErrorMessageScalars = 1025;
        Refuse(changed);
        changed = profile.Configure(new("owner"));
        changed.Operations.Add("unrelated");
        Refuse(changed);
        changed = profile.Configure(new("owner"));
        changed.ResponseMapper = new UnusedMapper();
        Refuse(changed);
    }

    [TestMethod]
    public void SchedulerReadPoliciesMustBeUniqueFiniteAndActuallyRegistered()
    {
        var options = new ManagementSchedulerClientOptions("owner") { BaseUrl = Endpoint };
        var rest = new ScriptedRestClient();
        var policy = RestRetryPolicy.TransientHttp;
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerClient(rest, options, [null!]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerClient(rest, options, [policy, policy]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerClient(rest, options, Enumerable.Repeat(policy, 33)));
        options.ReadRetryPolicy = policy;
        Assert.ThrowsExactly<InvalidOperationException>(() => new ManagementSchedulerClient(rest, options));
        Assert.IsNotNull(new ManagementSchedulerClient(rest, options, [policy]));
    }

    private sealed class UnusedMapper : IRestResponseMapper
    {
        public ValueTask<RestResponseDecision> MapAsync<T>(RestResponseContext<T> response, CancellationToken token)
            => throw new AssertFailedException("Registration must be passive.");
    }
}
