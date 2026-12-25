using CIS.RestClient;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Security;

[TestClass]
public sealed class SecurityPolicyBoundaryTests
{
    private static readonly SecuritySubject Subject = new("issuer", "worker");

    [TestMethod]
    public void IdentityMappingsRequireCompleteApplicationPairsAndDeclaredRoles()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new SecurityIdentityMapping(Subject, "worker", null));
        Assert.ThrowsExactly<ArgumentException>(() => new SecurityIdentityMapping(Subject, null, "Development"));
        Assert.ThrowsExactly<ArgumentException>(() => new SecurityIdentityMapping(Subject, null, null));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityIdentityMapping(Subject, "worker", "Development",
            actorKind: (SecurityActorKind)99));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityProfile("host", (SecurityProfileKind)99, SecurityProfileRoles.Inbound));
        foreach (var role in new[] { SecurityProfileRoles.None, (SecurityProfileRoles)4 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityProfile("host", SecurityProfileKind.Native, role));
        }

        Assert.ThrowsExactly<ArgumentException>(() => Inbound([null!]));
        Assert.ThrowsExactly<ArgumentException>(() => Inbound(new SecurityIdentityMapping[4097]));
        var identity = new SecurityIdentityMapping(Subject, "worker", "Development");
        Assert.ThrowsExactly<ArgumentException>(() => SecurityPolicySnapshot.Create(new() { Profiles = { Inbound([identity, identity]) } }));
        Assert.ThrowsExactly<ArgumentException>(() => SecurityPolicySnapshot.Create(new() { Profiles = { Inbound(), Inbound() } }));
        Assert.ThrowsExactly<ArgumentException>(() => SecurityPolicySnapshot.Create(new() { Profiles = { Inbound(), Inbound(alias: "other") } }));
        Assert.ThrowsExactly<ArgumentException>(() => SecurityPolicySnapshot.Create(new() { Capabilities = { "jobs.run", "jobs.run" } }));
    }

    [TestMethod]
    public void CapacityValidationPrecedesEntryValidationAndRejectsNullEntries()
    {
        foreach (int value in new[] { 0, 4097 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SecurityPolicySnapshot.Create(new(), value));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityComposition(value));
        }
        foreach (int value in new[] { 0, 65537 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SecurityPolicySnapshot.Create(new() { MaximumCapabilities = value }));
        }
        foreach (int value in new[] { 0, 1048577 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SecurityPolicySnapshot.Create(new() { MaximumGrants = value }));
        }

        var maximum = SecurityPolicySnapshot.Create(new()
        {
            MaximumGrants = 1048576,
            MaximumCapabilities = 65536
        }, 4096);
        Assert.AreEqual(4096, maximum.ProfileCapacity);
        foreach (var invalid in new SecurityOptions[]
        {
            new() { Grants = { null! } }, new() { Profiles = { null! } },
            new() { MaximumGrants = 1, Grants = { null!, null! } },
            new() { MaximumCapabilities = 1, Capabilities = { "jobs.run", "jobs.read" } },
            new() { Profiles = { Inbound(), Inbound(alias: "other") } }
        })
        {
            Assert.AreEqual("options", Assert.ThrowsExactly<ArgumentException>(() => SecurityPolicySnapshot.Create(invalid, 1)).ParamName);
        }

        var capabilities = Enumerable.Repeat("jobs.run", 256).ToArray();
        var copy = SecurityAuthorizationAudit.CopyCapabilities(capabilities);
        capabilities[0] = "jobs.read";
        Assert.AreEqual("jobs.run", copy[0]);
        Assert.ThrowsExactly<ArgumentException>(() => SecurityAuthorizationAudit.CopyCapabilities([]));
        Assert.ThrowsExactly<ArgumentException>(() => SecurityAuthorizationAudit.CopyCapabilities([.. capabilities, "jobs.read"]));
    }

    [TestMethod]
    public void StartupPolicyAndNativeRequirementsCannotBeReboundToEquivalentReplacements()
    {
        var owner = new SecurityComposition(1);
        var original = new AuthorizationPolicyBuilder().AddRequirements(new DenyAnonymousAuthorizationRequirement()).Build();
        var replacement = new AuthorizationPolicyBuilder().AddRequirements(new DenyAnonymousAuthorizationRequirement()).Build();
        owner.CaptureNativeRequirements("host", original);
        owner.CaptureNativeRequirements("host", original);
        Assert.IsTrue(owner.RetainsNativeRequirements("host", original));
        Assert.IsFalse(owner.RetainsNativeRequirements("other", original));
        Assert.IsFalse(owner.RetainsNativeRequirements("host", replacement));
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.CaptureNativeRequirements("host", replacement));

        using var root = new ServiceCollection().BuildServiceProvider();
        using var foreign = new ServiceCollection().BuildServiceProvider();
        var options = new SecurityOptions { Profiles = { Inbound() } };
        var snapshot = SecurityPolicySnapshot.Create(options, 1);
        var outcome = Enum.GetValues<SecurityCertificateReloadOutcome>()[0];
        Assert.ThrowsExactly<ArgumentException>(() => owner.RecordCertificateReload("host", outcome));
        owner.Bind(snapshot, root, TimeProvider.System);
        owner.Bind(snapshot, root, TimeProvider.System);
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.Bind(snapshot, foreign, TimeProvider.System));
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.Bind(SecurityPolicySnapshot.Create(options, 1), root, TimeProvider.System));
        Assert.ThrowsExactly<ArgumentException>(() => owner.RecordCertificateReload("missing", outcome));
        Assert.ThrowsExactly<ArgumentException>(() => owner.RecordCertificateReload("host", outcome));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => owner.RecordCertificateReload("host", (SecurityCertificateReloadOutcome)100));
        Assert.AreEqual("host", owner.CaptureStatus().Single().Profile);
    }

    [TestMethod]
    public void SecurityProfilesAndRestBindingsShareOriginSyntaxAndRetainSeparateLimits()
    {
        static SecurityProfile Profile(string[] origins) => new("host", SecurityProfileKind.Native, SecurityProfileRoles.Outbound,
            outboundIdentity: new("worker", "Development", Subject), allowedOrigins: origins);
        static RestSecurityBinding Binding(string[] origins) => new("host", Subject, "version",
            RestSecurityCredentialKind.ClientCertificate, origins);

        foreach (string invalid in new[] { "relative", "http://example.test", "https://name@example.test",
            "https://example.test/path", "https://example.test/?q", "https://example.test/#part" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => Profile([invalid]));
            Assert.ThrowsExactly<ArgumentException>(() => Binding([invalid]));
        }

        string[] origins = Enumerable.Range(1, 65).Select(index => $"https://server{index}.example.test").ToArray();
        Assert.ThrowsExactly<ArgumentException>(() => Profile(origins));
        Assert.ThrowsExactly<ArgumentException>(() => Profile([]));
        Assert.HasCount(64, Profile(origins[..64]).AllowedOrigins);
        Assert.ThrowsExactly<ArgumentException>(() => Binding(origins[..33]));
        Assert.ThrowsExactly<ArgumentException>(() => Binding([]));
        var selected = Binding(origins[..32]);
        Assert.HasCount(32, selected.AllowedOrigins);
        Assert.IsTrue(selected.Allows(new Uri(origins[0] + "/path?query")));
        Assert.IsFalse(selected.Allows(new Uri("/path", UriKind.Relative)));
        Assert.IsFalse(selected.Allows(new Uri("http://server1.example.test/")));
        Assert.IsFalse(selected.Allows(new Uri("https://name@server1.example.test/")));
        Assert.IsFalse(selected.Allows(new Uri(origins[32])));
        Assert.IsTrue(selected.HasExactOrigins(origins[..32].Reverse().ToArray()));
        Assert.IsFalse(selected.HasExactOrigins(origins[1..33]));
        Assert.IsFalse(selected.HasExactOrigins(origins[..31]));
        string[] duplicate = ["https://example.test", "https://EXAMPLE.test:443/"];
        Assert.HasCount(1, Profile(duplicate).AllowedOrigins);
        Assert.ThrowsExactly<ArgumentException>(() => Binding(duplicate));
    }

    [TestMethod]
    public void LocalAndHttpFailuresKeepStatusWithinTheTransportRange()
    {
        const SecurityFailureKind unavailable = SecurityFailureKind.CredentialUnavailable;
        foreach (int status in new[] { 99, 600 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityFailure(unavailable, "unavailable", httpStatusCode: status));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RestResultContext(status));
        }
        foreach (int status in new[] { 100, 599 })
        {
            Assert.AreEqual(status, new SecurityFailure(unavailable, "unavailable", httpStatusCode: status).HttpStatusCode);
            Assert.AreEqual(status, new RestResultContext(status).HttpStatusCode);
        }

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityFailure((SecurityFailureKind)99, "invalid"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SecurityFailure(unavailable, "invalid", (SecurityFailureSource)99));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RestResultContext(failureKind: (RestFailureKind)99));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RestResultContext(retryStopReason: (RestRetryStopReason)99));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RestResultContext(attemptCount: -1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RestResultContext(duration: TimeSpan.FromTicks(-1)));
        Assert.ThrowsExactly<ArgumentException>(() => new RestResultContext(hasValue: true, failureKind: RestFailureKind.Http));
    }

    private static SecurityProfile Inbound(IReadOnlyList<SecurityIdentityMapping>? mappings = null, string alias = "host")
        => new(alias, SecurityProfileKind.Native, SecurityProfileRoles.Inbound, "native", mappings);
}
