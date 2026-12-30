using CIS.CommonTesting;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Security;

/// <summary>Compares resource selection with an independent scan and the real native authorization pipeline.</summary>
[TestClass]
public sealed class SecurityGrantIndexTests
{
    private static readonly SecuritySubject SecondSubject = new("issuer-b", SecurityTestSupport.Subject.Identifier);

    /// <summary>Checks absent buckets, duplicate grants and overlapping exact and all-of-type chains in both orders.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CandidateChainsFollowOriginalOrdinalResourceSelection(bool reverse)
    {
        SecurityOptions options = SecurityTestSupport.Options();
        var exact = Grant("country", "MT");
        options.Grants.Add(exact);
        options.Grants.Add(Grant("country", null));
        options.Grants.Add(Grant("Country", "MT"));
        options.Grants.Add(Grant("country", "mt"));
        options.Grants.Add(Grant(null, null));
        options.Grants.Add(Grant("country", "é"));
        options.Grants.Add(Grant("country", "e\u0301"));
        options.Grants.Add(exact);
        options.Grants.Add(Grant("country", null));
        Pad(options, SecurityGrantIndex.MinimumIndexedGrants);
        if (reverse)
        {
            Reverse(options);
        }

        SecurityPolicySnapshot policy = SecurityPolicySnapshot.Create(options);
        CapabilityGrant[] enrolled = options.Grants.ToArray();
        options.Grants.Clear();
        CollectionAssert.AreEqual(enrolled, policy.Grants.ToArray());
        foreach (var target in new CapabilityTarget[]
        {
            SecurityTestSupport.Target, Target("country", "MT"), Target("Country", "MT"), Target("country", "mt"),
            Target("country", "JP"), Target("country", "é"), Target("country", "e\u0301"), Target("unknown", "MT")
        })
        {
            var expected = enrolled.Where(grant => grant.ResourceSelection switch
            {
                CapabilityResourceSelection.TargetOnly => target.ResourceType is null,
                CapabilityResourceSelection.AllOfType => grant.ResourceType == target.ResourceType,
                CapabilityResourceSelection.ExactResource => grant.ResourceType == target.ResourceType
                    && grant.ResourceIdentifier == target.ResourceIdentifier,
                _ => throw new AssertFailedException()
            }).ToArray();

            CollectionAssert.AreEqual(expected, Candidates(policy, target));
            CollectionAssert.AreEqual(expected, Candidates(policy, target));
        }
    }

    /// <summary>Small catalogs and large catalogs without exact resources retain the ordinary complete scan.</summary>
    [TestMethod]
    public void LinearFallbackIncludesAllEntriesAndStopsAtTheBoundary()
    {
        SecurityOptions options = SecurityTestSupport.Options();
        CollectionAssert.AreEqual(Array.Empty<CapabilityGrant>(), Candidates(SecurityPolicySnapshot.Create(options), SecurityTestSupport.Target));
        Pad(options, SecurityGrantIndex.MinimumIndexedGrants - 1);
        CollectionAssert.AreEqual(options.Grants.ToArray(), Candidates(SecurityPolicySnapshot.Create(options), SecurityTestSupport.Target));
        options.Grants.Clear();
        for (int i = 0; i < SecurityGrantIndex.MinimumIndexedGrants; i++)
        {
            options.Grants.Add(Grant("country", null));
        }

        CollectionAssert.AreEqual(options.Grants.ToArray(), Candidates(SecurityPolicySnapshot.Create(options), SecurityTestSupport.Target));
    }

    /// <summary>Exercises the same active policy under both lookup paths, including changes in issuer and provider role.</summary>
    /// <example>The second principal has the first principal's identifier but a different issuer.</example>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task IndexedDecisionsMatchLinearAuthorizationAndAudit(bool reverse, bool providerRole)
    {
        var linearAudit = new SecurityTestSupport.RecordingAudit();
        var indexedAudit = new SecurityTestSupport.RecordingAudit();
        string[] roles = providerRole ? ["reader", "approved"] : ["reader", "Approved"];
        await using ServiceProvider linear = SecurityTestSupport.Services(Policy(false, reverse), linearAudit, roles).BuildServiceProvider();
        await using ServiceProvider indexed = SecurityTestSupport.Services(Policy(true, reverse), indexedAudit, roles).BuildServiceProvider();

        int checks = 0;
        foreach (SecuritySubject subject in new[] { SecurityTestSupport.Subject, SecondSubject, SecurityTestSupport.Subject })
        {
            await using var control = await SecurityHostContextScope.CreateAsync(linear,
                SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication(subject));
            await using var candidate = await SecurityHostContextScope.CreateAsync(indexed,
                SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication(subject));
            var first = control.Services.GetRequiredService<ICapabilityAuthorizer>();
            var second = candidate.Services.GetRequiredService<ICapabilityAuthorizer>();
            bool primary = subject == SecurityTestSupport.Subject;
            await CompareAsync(["rules.read"], SecurityTestSupport.Target, primary);
            await CompareAsync(["rules.read"], Target("country", "MT"), primary);
            await CompareAsync(["rules.read"], Target("country", "mt"), false);
            await CompareAsync(["rules.read"], Target("Country", "MT"), false);
            await CompareAsync(["rules.read"], new("Target-a", "Development", "country", "MT"), false);
            await CompareAsync(["rules.read"], new("target-a", "development", "country", "MT"), false);
            await CompareAsync(["rules.publish"], Target("country", "JP"), primary && providerRole);
            await CompareAsync(["rules.publish"], Target("country", "MT"), !primary || providerRole);
            await CompareAsync(["rules.read", "rules.publish"], Target("country", "MT"), primary && providerRole);
            await CompareAsync(["rules.read", "rules.publish"], Target("country", "JP"), false);
            await CompareAsync(["unregistered"], Target("country", "MT"), false);

            async Task CompareAsync(string[] capabilities, CapabilityTarget target, bool expected)
            {
                AuthorizationDecision reference = await first.AuthorizeAsync(capabilities, target);
                AuthorizationDecision result = await second.AuthorizeAsync(capabilities, target);
                Assert.AreEqual(expected, reference.IsAllowed);
                Assert.AreEqual(reference.IsAllowed, result.IsAllowed);
                Assert.AreEqual(reference.Code, result.Code);
                checks++;
                Assert.HasCount(checks, linearAudit.Decisions);
                Assert.HasCount(checks, indexedAudit.Decisions);
                Assert.AreEqual(target, indexedAudit.Decisions[^1].Target);
                Assert.AreEqual(expected, indexedAudit.Decisions[^1].Decision.IsAllowed);
            }
        }
    }

    /// <summary>Reusing a version label cannot reuse an old grant or a previous allow decision.</summary>
    [TestMethod]
    public async Task AReplacementPolicyWithTheSameLabelRecomputesItsOwnCandidates()
    {
        SecurityOptions options = Policy(true, false);
        await using ServiceProvider original = SecurityTestSupport.Services(options).BuildServiceProvider();
        options.Grants.Clear();
        Pad(options, SecurityGrantIndex.MinimumIndexedGrants);
        await using ServiceProvider replacement = SecurityTestSupport.Services(options).BuildServiceProvider();
        await using var owner = await SecurityHostContextScope.CreateAsync(original,
            SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication());
        await using var other = await SecurityHostContextScope.CreateAsync(replacement,
            SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication());
        var first = owner.Services.GetRequiredService<ICapabilityAuthorizer>();
        var second = other.Services.GetRequiredService<ICapabilityAuthorizer>();
        var target = Target("country", "MT");
        Assert.IsTrue((await first.AuthorizeAsync("rules.read", target)).IsAllowed);
        Assert.IsFalse((await second.AuthorizeAsync("rules.read", target)).IsAllowed);
        Assert.IsTrue((await first.AuthorizeAsync("rules.read", target)).IsAllowed);
    }

    /// <summary>An earlier certificate authorization cannot bypass a later expiry or cancellation check.</summary>
    [TestMethod]
    public async Task IndexedChecksStillRequireLiveCredentialsAndCancellation()
    {
        SecurityOptions options = SecurityTestSupport.Options(SecurityProfileKind.ClientCertificate);
        options.Grants.Add(Grant("country", "MT"));
        Pad(options, SecurityGrantIndex.MinimumIndexedGrants);
        await using var root = SecurityTestSupport.Services(options, expiry: SecurityTestSupport.Now.AddSeconds(5)).BuildServiceProvider();
        await using var owner = await SecurityHostContextScope.CreateAsync(root,
            SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication());
        var authorizer = owner.Services.GetRequiredService<ICapabilityAuthorizer>();
        var target = Target("country", "MT");
        Assert.IsTrue((await authorizer.AuthorizeAsync("rules.read", target)).IsAllowed);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await authorizer.AuthorizeAsync("rules.read", target, cancelled.Token));

        ((ManualTimeProvider)root.GetRequiredService<TimeProvider>()).Advance(TimeSpan.FromSeconds(6));
        var expired = await authorizer.AuthorizeAsync("rules.read", target);
        Assert.AreEqual(SecurityFailureKind.CredentialExpired, expired.Failure!.Kind);
    }

    private static SecurityOptions Policy(bool indexed, bool reverse)
    {
        var options = SecurityTestSupport.Options();
        options.Profiles[0] = new(SecurityTestSupport.Profile, SecurityProfileKind.Native, SecurityProfileRoles.Inbound,
            SecurityTestSupport.Profile, [new(SecurityTestSupport.Subject, "caller-a", "Development", ["reader"]),
                new(SecondSubject, "caller-b", "Development")]);
        options.Grants.Add(Grant(null, null));
        options.Grants.Add(Grant("country", "MT"));
        options.Grants.Add(new(SecurityTestSupport.Profile, "rules.publish", "target-a", "Development",
            mappedRole: "reader", resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: "country",
            requiredProviderRole: "approved"));
        options.Grants.Add(new(SecurityTestSupport.Profile, "rules.publish", "target-a", "Development",
            SecondSubject, resourceSelection: CapabilityResourceSelection.ExactResource, resourceType: "country", resourceIdentifier: "MT"));
        if (indexed)
        {
            Pad(options, SecurityGrantIndex.MinimumIndexedGrants);
        }

        if (reverse)
        {
            Reverse(options);
        }

        return options;
    }

    private static void Reverse(SecurityOptions options)
    {
        CapabilityGrant[] reversed = options.Grants.Reverse().ToArray();
        options.Grants.Clear();
        foreach (var grant in reversed)
        {
            options.Grants.Add(grant);
        }
    }

    private static void Pad(SecurityOptions options, int count)
    {
        while (options.Grants.Count < count)
        {
            options.Grants.Add(Grant("country", $"other-{options.Grants.Count}"));
        }
    }

    private static CapabilityTarget Target(string type, string id) => new("target-a", "Development", type, id);

    private static CapabilityGrant Grant(string? type, string? id) =>
        new(SecurityTestSupport.Profile, "rules.read", "target-a", "Development", SecurityTestSupport.Subject,
            resourceSelection: type is null ? CapabilityResourceSelection.TargetOnly
                : id is null ? CapabilityResourceSelection.AllOfType : CapabilityResourceSelection.ExactResource,
            resourceType: type, resourceIdentifier: id);

    private static CapabilityGrant[] Candidates(SecurityPolicySnapshot policy, CapabilityTarget target)
    {
        var cursor = policy.GrantIndex.Candidates(target);
        var result = new List<CapabilityGrant>();
        while (cursor.TryTake(out CapabilityGrant? grant))
        {
            result.Add(grant);
        }

        Assert.IsFalse(cursor.TryTake(out var exhausted));
        Assert.IsNull(exhausted);
        return result.ToArray();
    }
}
