using System.Text;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Service.Security;
using CIS.Security;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.Extensions.Configuration;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("ManagementService")]
public sealed class ManagementSchedulerDeploymentTests
{
    private const string Application = "managed-a";
    private const string Environment = "Development";
    private const string Manifest = "{\"manifestVersion\":1,\"definitions\":[],\"workloadBindings\":[]}";

    [TestMethod]
    public void PassiveDeploymentOwnsItsInputsAndQuotaIsPartOfTheExactManifestIdentity()
    {
        var definitions = new List<ManagementCapabilityDefinition>
        {
            new(new(Application, "job", "maintenance", "reconcile", "1"), "Reconcile customers", ["inspect"])
        };
        var bindings = new List<ManagementSchedulerWorkloadBinding> { Binding() };
        var selected = new ManagementSchedulerOptions(definitions, 1_048_576, bindings);
        string digest = selected.ManifestDigest;
        var anotherQuota = new ManagementSchedulerOptions(definitions, 1_048_577, bindings);

        definitions.Clear();
        bindings.Clear();

        Assert.HasCount(1, selected.Definitions);
        Assert.HasCount(1, selected.WorkloadBindings);
        Assert.AreEqual("Reconcile customers", selected.Definitions[0].DisplayName);
        Assert.AreEqual(digest, selected.ManifestDigest);
        Assert.AreNotEqual(digest, anotherQuota.ManifestDigest);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ManagementCapabilityDefinition>)selected.Definitions).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ManagementSchedulerWorkloadBinding>)selected.WorkloadBindings).Clear());
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-1L)]
    [DataRow(9_007_199_254_740_992L)]
    public void SelectedDeploymentRequiresAnExplicitPositiveLosslessQuota(long quota)
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerOptions([], quota, []));
    }

    [TestMethod]
    public void DuplicateOrAlternateWorkloadBindingsCannotSelectAnotherExecutionIdentity()
    {
        ManagementSchedulerWorkloadBinding original = Binding();
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerOptions([], 1024, [original, original]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerOptions([], 1024,
            [original with { Application = "another-application" }]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerOptions([], 1024,
            [original with { Identity = original.Identity with { ProfileId = "delegated" } }]));
    }

    [TestMethod]
    [DataRow("issuer")]
    [DataRow("subject")]
    [DataRow("application")]
    [DataRow("environment")]
    [DataRow("actor")]
    public void CapturedNativeMappingMustMatchTheInheritedApplicationBinding(string changed)
    {
        var selected = new ManagementSchedulerOptions([], 1024, [Binding()]);
        SecurityIdentityMapping matching = Mapping();
        selected.ValidateNativeBindings(new()
        {
            IdentityMappings = [matching]
        });
        SecurityIdentityMapping other = changed switch
        {
            "issuer" => Mapping(issuer: "https://other.example.invalid"),
            "subject" => Mapping(subject: "another-workload"),
            "application" => Mapping(application: "another-application"),
            "environment" => Mapping(environment: "Production"),
            _ => new(new(ManagementHostFixture.Issuer, "workload-a"), null, null, actorKind: SecurityActorKind.User)
        };
        Assert.ThrowsExactly<ArgumentException>(() => selected.ValidateNativeBindings(new() { IdentityMappings = [other] }));
    }

    [TestMethod]
    [DataRow("{\"manifestVersion\":1,\"manifestVersion\":1,\"definitions\":[],\"workloadBindings\":[]}")]
    [DataRow("{\"manifestVersion\":1,\"\\u006danifestVersion\":1,\"definitions\":[],\"workloadBindings\":[]}")]
    [DataRow("{\"ManifestVersion\":1,\"definitions\":[],\"workloadBindings\":[]}")]
    [DataRow("{\"manifestVersion\":2,\"definitions\":[],\"workloadBindings\":[]}")]
    [DataRow("{\"manifestVersion\":1,\"definitions\":[],\"workloadBindings\":[],\"callback\":\"unsupported\"}")]
    public void TrustedFileAdmissionRejectsAmbiguousOrUnsupportedManifestObjects(string manifest)
    {
        using var files = new PrivateContainerDirectory();
        string path = Path.Combine(files.Path, "scheduler.json");
        File.WriteAllText(path, manifest, new UTF8Encoding(false, true));
        IConfiguration selected = Configuration(path, "1024");
        Assert.Throws<ArgumentException>(() => ManagementSchedulerOptions.FromConfiguration(selected));
    }

    [TestMethod]
    public void UnselectedConfigurationIsPassiveAndASelectedFileDoesNotInferItsQuota()
    {
        Assert.IsNull(ManagementSchedulerOptions.FromConfiguration(Configuration(null, "0")));
        using var files = new PrivateContainerDirectory();
        string path = Path.Combine(files.Path, "scheduler.json");
        File.WriteAllText(path, Manifest, new UTF8Encoding(false, true));
        Assert.Throws<ArgumentException>(() => ManagementSchedulerOptions.FromConfiguration(Configuration(path, null)));
        Assert.Throws<ArgumentException>(() => ManagementSchedulerOptions.FromConfiguration(Configuration("relative-scheduler.json", "1024")));
        ManagementSchedulerOptions selected = ManagementSchedulerOptions.FromConfiguration(Configuration(path, "1024"))!;
        Assert.AreEqual(1024L, selected.QuotaBytes);
        Assert.IsEmpty(selected.Definitions);
        Assert.IsEmpty(selected.WorkloadBindings);
    }

    private static IConfiguration Configuration(string? path, string? quota)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ManifestFile"] = path,
            ["QuotaBytes"] = quota
        }).Build();

    private static ManagementSchedulerWorkloadBinding Binding()
        => new(Application, Environment, new(Application, Environment, ManagementHostFixture.Issuer, "workload-a", "fixture-workload-binding", "app-default"));

    private static SecurityIdentityMapping Mapping(string? issuer = null, string subject = "workload-a",
        string application = Application, string environment = Environment)
        => new(new(issuer ?? ManagementHostFixture.Issuer, subject), application, environment);
}
