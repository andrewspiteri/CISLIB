using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Disposition = CIS.Operations.OperationProtectionInspectionDisposition;
using Request = CIS.Operations.OperationProtectionInspectionRequest;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class OperationProtectionObservationTests
{
    private static readonly OperationProtectionPolicy Policy = new(new("reservation", 1),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));

    [TestMethod]
    public async Task MemberPagesAreDetachedAndTheCursorIsBoundToOneResolvedGeneration()
    {
        var journal = new ObservationJournal();
        using var fixture = Create(journal);
        var service = Service(fixture);
        var locator = Locator();
        var reference = Original(fixture);
        var header = Header(fixture, locator);
        OperationProtectionMembership[] members = [new(reference, header, DateTimeOffset.UnixEpoch)];
        journal.ReadPage = query =>
        {
            Assert.AreEqual(header.Reference, query.Protection);
            Assert.AreEqual(1, query.MaximumRows);
            Assert.IsNull(query.AfterIncarnationId);
            return new(Disposition.Found, header, members, AfterIncarnationId: reference.IncarnationId);
        };

        var first = await service.InspectAsync(Request.Members(locator, 1));
        Assert.AreEqual(Disposition.Found, first.Disposition);
        Assert.IsNotNull(first.Continuation);
        Assert.AreEqual(TransactionOutcome.NotCommitted, first.ReadScopeCompletion?.Outcome);
        members[0] = new(Original(fixture), header, DateTimeOffset.UnixEpoch);
        Assert.AreEqual(reference, first.Memberships!.Single().Operation);

        journal.ReadPage = query =>
        {
            Assert.AreEqual(reference.IncarnationId, query.AfterIncarnationId);
            return new(Disposition.Found, header);
        };
        var next = await service.InspectAsync(Request.Members(locator, 1, first.Continuation));
        Assert.IsNull(next.Continuation);
        Assert.AreEqual(0, next.Memberships!.Count);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.InspectAsync(Request.Members(Locator(), 1, first.Continuation)));
        Assert.AreEqual(2, journal.Inspections);
    }

    [TestMethod]
    public async Task MissingHeaderWrongGenerationAndForeignResourceCannotLeakAFoundPage()
    {
        var journal = new ObservationJournal();
        using var fixture = Create(journal);
        var service = Service(fixture);
        var locator = Locator();
        var request = Request.Members(locator, 1);
        var header = Header(fixture, locator);
        var other = Header(fixture, Locator());
        var operation = Original(fixture);
        var member = new OperationProtectionMembership(operation, header, DateTimeOffset.UnixEpoch);

        foreach (var page in new OperationProtectionInspectionBatch[]
        {
            new(Disposition.Found),
            new(Disposition.Found, other),
            new(Disposition.Found, header, [member with { Header = other }]),
            new(Disposition.Found, header, [member with { Operation = Original(fixture, application: "other-app") }]),
            new(Disposition.Found, header, [member with { Operation = Original(fixture, environment: "other-environment") }]),
            new(Disposition.Found, header, [member with { Operation = Original(fixture, scope: "other-account") }])
        })
        {
            journal.ReadPage = _ => page;
            var result = await service.InspectAsync(request);
            Assert.AreEqual(Disposition.Incompatible, result.Disposition);
            Assert.IsNull(result.Header);
            Assert.IsNull(result.Memberships);
            Assert.IsNull(result.Continuation);
        }
        journal.ReadPage = _ => new(Disposition.Found, header, [member, member]);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.InspectAsync(request));
    }

    [TestMethod]
    public async Task OperationRequiresBothTimesAndTheSameResourceDatabaseScopeAndIncarnation()
    {
        var journal = new ObservationJournal();
        using var fixture = Create(journal);
        var service = Service(fixture);
        var reference = Original(fixture);
        var request = Request.Operation(new("Debit", "alias", "key"), reference);
        var locator = Locator();
        var header = Header(fixture, locator);
        var member = new OperationProtectionMembership(reference, header, DateTimeOffset.UnixEpoch);
        var times = new OperationJournalTimes(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1));
        var page = new OperationProtectionInspectionBatch(Disposition.Found, Memberships: [member], BaseTimes: times, EffectiveTimes: times);
        journal.ReadPage = query =>
        {
            Assert.AreEqual(reference, query.Operation?.Reference);
            Assert.AreEqual(ProtectionOperationSource.ExistingLocked, query.Operation?.Source);
            return page;
        };
        var found = await service.InspectAsync(request);
        Assert.AreEqual(Disposition.Found, found.Disposition);
        Assert.AreEqual(times, found.EffectiveTimes);
        Assert.AreEqual(member, found.Memberships!.Single());

        foreach (var invalid in new[]
        {
            page with { BaseTimes = null },
            page with { EffectiveTimes = null },
            page with { Memberships = [member with { Operation = Original(fixture) }] },
            page with { Memberships = [member with { Header = Header(fixture, locator, database: "other") }] },
            page with { Memberships = [member with { Header = Header(fixture, locator, account: "other") }] },
            page with { Memberships = [member with { Header = Header(fixture, locator, scope: "other") }] }
        })
        {
            journal.ReadPage = _ => invalid;
            var result = await service.InspectAsync(request);
            Assert.AreEqual(Disposition.Incompatible, result.Disposition);
            Assert.IsNull(result.Memberships);
            Assert.IsNull(result.EffectiveTimes);
        }
        var mismatched = await service.InspectAsync(Request.Operation(new("Debit", "alias", "different"), reference));
        Assert.AreEqual(Disposition.Denied, mismatched.Disposition);
    }

    [TestMethod]
    public async Task TransientFailuresAndCleanupCannotOverwriteThePrimaryReadFailure()
    {
        var owner = new RuntimeReadOwner();
        var factory = new RuntimeReadFactory(owner) { BeginError = new RuntimeDbException(true) };
        var journal = new ObservationJournal();
        using var fixture = Create(journal, factory);
        var service = Service(fixture);
        var request = Request.Header(Locator());
        Assert.AreEqual(Disposition.Unavailable, (await service.InspectAsync(request)).Disposition);
        Assert.AreEqual(0, owner.Disposals);
        factory.BeginError = null;
        journal.ReadPage = _ => throw new RuntimeDbException(true);
        Assert.AreEqual(Disposition.Unavailable, (await service.InspectAsync(request)).Disposition);
        Assert.AreEqual(1, owner.Disposals);

        var failed = new RuntimeReadOwner { RollbackError = new InvalidOperationException("rollback"), DisposeError = new IOException("dispose") };
        var primary = new RuntimeDbException(false);
        journal.ReadPage = _ => throw primary;
        using var faulted = Create(journal, new RuntimeReadFactory(failed));
        Assert.AreSame(primary, await Assert.ThrowsExactlyAsync<RuntimeDbException>(() => Service(faulted).InspectAsync(request)));
        Assert.AreEqual(1, failed.Rollbacks);
        Assert.AreEqual(1, failed.Disposals);
    }

    [TestMethod]
    public async Task ARevokedObservationDoesNotReturnTheCapturedPageOrOwnerDetails()
    {
        var journal = new ObservationJournal();
        using var fixture = Create(journal);
        var locator = Locator();
        journal.ReadPage = _ =>
        {
            fixture.Caller.Current = null;
            return new(Disposition.Found, Header(fixture, locator));
        };
        var result = await Service(fixture).InspectAsync(Request.Header(locator));
        Assert.AreEqual(Disposition.Denied, result.Disposition);
        Assert.IsNull(result.Header);
        Assert.IsNull(result.ReadScopeCompletion);
        Assert.AreEqual(Disposition.Denied, (await Service(fixture).InspectAsync(Request.Header(locator))).Disposition);
        Assert.AreEqual(OperationMaintenanceDisposition.Denied, (await Maintenance(fixture).AnchorReleasedAsync(new("Reservation", "alias"))).Disposition);
        Assert.AreEqual(1, journal.Inspections);
    }

    [TestMethod]
    public async Task InvalidAnchorCountsCannotBeCommittedOrResumed()
    {
        var journal = new ObservationJournal();
        using var fixture = Create(journal);
        var service = Maintenance(fixture);
        var request = new OperationProtectionAnchorRequest("Reservation", "alias", 3);
        foreach (var batch in new OperationProtectionAnchorBatch[]
        {
            new(0, 0, null, -1), new(0, 0, null, 4), new(-1, 0, null, 1), new(0, -1, null, 1),
            new(0, 0, null, 1, -1), new(1, 1, null, 2, 1), new(int.MaxValue, 1, null, 3)
        })
        {
            journal.Anchors = _ => batch;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.AnchorReleasedAsync(request));
        }
        journal.Anchors = _ => new(1, 1, "last", 3, 1);
        var anchored = await service.AnchorReleasedAsync(request);
        Assert.AreEqual(TransactionOutcome.Committed, anchored.Completion?.Outcome);
        Assert.AreEqual(1, anchored.CandidateAnchors);
        Assert.AreEqual(1, anchored.IncompatibleCandidates);
        Assert.AreEqual(1, anchored.SkippedLocked);
        Assert.IsNotNull(anchored.Continuation);

        journal.Anchors = query =>
        {
            Assert.AreEqual("last", query.AfterLifecycleId);
            return new(0, 0, null);
        };
        var next = await service.AnchorReleasedAsync(new("Reservation", "alias", 3, anchored.Continuation));
        Assert.IsNull(next.Continuation);
        var target = Header(fixture, Locator()).Reference.Resource;
        var bound = new BoundProtectionAnchor("Ledger", "Reservation", "trusted-account", target, ["Debit"], 3, null);
        foreach (var invalid in new[]
        {
            bound with { DatabaseName = "Other" }, bound with { Kind = "Other" }, bound with { Scope = "different" },
            bound with { Resource = new("other", "test") }
        })
        {
            var foreign = new OperationProtectionAnchorContinuation(invalid, "last");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.AnchorReleasedAsync(new("Reservation", "alias", 3, foreign)));
        }
    }

    [TestMethod]
    public async Task DisabledOrUnsupportedInspectionDoesNotOpenAnOwner()
    {
        foreach (bool supportsRetention in new[] { true, false })
        {
            var journal = new ObservationJournal { SupportsLifecycleRetention = supportsRetention };
            using var fixture = Create(journal, enabled: false);
            var expected = supportsRetention ? Disposition.Disabled : Disposition.Unsupported;
            Assert.AreEqual(expected, (await Service(fixture).InspectAsync(Request.Header(Locator()))).Disposition);
            Assert.AreEqual(expected, (await Service(fixture).InspectAsync(
                Request.Operation(new("Debit", "alias", "key"), Original(fixture)))).Disposition);
            Assert.AreEqual(OperationMaintenanceDisposition.Disabled,
                (await Maintenance(fixture).AnchorReleasedAsync(new("Reservation", "alias"))).Disposition);
            Assert.AreEqual(0, fixture.Source.OpenCalls);
        }
    }

    private static OperationRuntimeFixture Create(ObservationJournal journal, ILocalTransactionFactory? factory = null, bool enabled = true)
    {
        var fixture = new OperationRuntimeFixture(options =>
        {
            options.RetentionCapabilities = ["ledger.retain"];
            options.RetentionInspectionCapabilities = enabled ? ["ledger.inspect"] : [];
        }, services =>
        {
            services.AddSingleton<IOperationJournal>(journal);
            services.AddCisOperationProtectionKind(new("Reservation", "Ledger", _ => new RuntimeResolver(), new()
            {
                AllowedOperationNames = ["Debit"],
                InspectCapabilities = enabled ? ["ledger.inspect"] : [],
                MaintenanceCapabilities = enabled ? ["ledger.anchor"] : []
            }));
            if (factory is not null)
            {
                services.AddSingleton(factory);
            }
        });
        fixture.Caller.Current = new("fixture", "native", new("issuer", "operator"), SecurityActorKind.User,
            null, null, new(DateTimeOffset.UnixEpoch), "policy-v1");
        return fixture;
    }

    private static IOperationProtectionService Service(OperationRuntimeFixture fixture) =>
        fixture.Scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();

    private static IOperationProtectionMaintenance Maintenance(OperationRuntimeFixture fixture) =>
        fixture.Scope.ServiceProvider.GetRequiredService<IOperationProtectionMaintenance>();

    private static OperationProtectionLocator Locator() => new("Reservation", "alias", "hold", Guid.NewGuid());

    private static OperationReference Original(OperationRuntimeFixture fixture, string? application = null,
        string? environment = null, string scope = "trusted-account")
    {
        var local = fixture.Provider.GetRequiredService<LocalApplicationIdentity>();
        return new(new(application ?? local.Application, environment ?? local.Environment, scope, "Debit", "key"), Guid.NewGuid());
    }

    private static OperationProtectionHeader Header(OperationRuntimeFixture fixture, OperationProtectionLocator locator,
        string database = "Ledger", string scope = "trusted-account", string account = "actual-account")
    {
        var local = fixture.Provider.GetRequiredService<LocalApplicationIdentity>();
        var resource = new CapabilityTarget(local.Application, local.Environment, "account", account);
        return new(new(database, scope, resource, locator.Kind, locator.LifecycleId, locator.GenerationId), Policy,
            OperationProtectionState.Active);
    }

    private sealed class ObservationJournal : RuntimeJournal, IOperationProtectionJournal
    {
        public bool SupportsLifecycleRetention { get; init; } = true;
        internal int Inspections
        {
            get; private set;
        }
        internal Func<BoundProtectionInspection, OperationProtectionInspectionBatch> ReadPage
        {
            get; set;
        }
            = _ => throw new AssertFailedException("Unexpected inspection.");
        internal Func<BoundProtectionAnchor, OperationProtectionAnchorBatch> Anchors
        {
            get; set;
        }
            = _ => throw new AssertFailedException("Unexpected maintenance.");

        public Task<OperationProtectionInspectionBatch> InspectAsync(ILocalTransactionContext context,
            BoundProtectionInspection inspection, CancellationToken cancellationToken)
        {
            Inspections++;
            return Task.FromResult(ReadPage(inspection));
        }

        public Task<OperationProtectionAnchorBatch> AnchorReleasedAsync(ILocalTransactionContext context,
            BoundProtectionAnchor request, CancellationToken cancellationToken) => Task.FromResult(Anchors(request));

        public Task<OperationClaim> TryClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
            OperationFingerprint fingerprint, OperationScope admittedScope, CancellationToken cancellationToken = default)
            => throw new AssertFailedException("Inspection cannot claim a business operation.");

        public Task<OperationProtectionChangeDisposition> LockTargetAsync(ILocalTransactionContext context,
            ProtectionOperationBinding operation, CancellationToken cancellationToken)
            => throw new AssertFailedException("Inspection cannot lock a mutation target.");

        public Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context,
            IReadOnlyList<BoundProtectionChange> changes, ProtectionOperationBinding? operation, CancellationToken cancellationToken)
            => throw new AssertFailedException("Inspection cannot apply changes.");
    }
}
