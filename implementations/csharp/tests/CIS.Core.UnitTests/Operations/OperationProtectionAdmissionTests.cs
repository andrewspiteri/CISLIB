using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Operations;

[TestClass]
public sealed class OperationProtectionAdmissionTests
{
    private static readonly OperationContract RetentionContract = new("reservation-retention", 1);
    private static readonly OperationLookupRequest Lookup = new("Debit", "account-alias", "key");

    [TestMethod]
    public async Task LegacyJournalRefusesProtectionBeforeResolutionOrBusinessWork()
    {
        var kindResolver = new RuntimeResolver();
        using var fixture = new OperationRuntimeFixture(ConfigureOperation,
            services => RegisterKind(services, kindResolver));
        fixture.Caller.Current = Caller();

        OperationProtectionAuthorization authorization = await Service(fixture.Scope).AuthorizeChangeAsync(AttachRequest());

        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Unsupported, authorization.Disposition);
        Assert.IsNull(authorization.Change);
        Assert.AreEqual(0, fixture.Resolver.Calls);
        Assert.AreEqual(0, kindResolver.Calls);
        Assert.AreEqual(0, fixture.Authorizer.Calls);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    public async Task AttachmentRequiresTheSameResolvedOperationResourceAndBothAuthorities()
    {
        var kindResolver = new RuntimeResolver { Scope = new("trusted-account", "account", "different-account") };
        using OperationRuntimeFixture fixture = CreateFixture(kindResolver);
        fixture.Caller.Current = Caller();

        OperationProtectionAuthorization authorization = await Service(fixture.Scope).AuthorizeChangeAsync(AttachRequest());

        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Denied, authorization.Disposition);
        Assert.IsNull(authorization.Change);
        Assert.AreEqual(1, fixture.Resolver.Calls);
        Assert.AreEqual(1, kindResolver.Calls);
        Assert.AreEqual(2, fixture.Authorizer.Calls);
        Assert.AreEqual("different-account", fixture.Authorizer.Target?.ResourceIdentifier);
        CollectionAssert.AreEqual(new[] { "ledger.protection-attach" }, fixture.Authorizer.Capabilities!.ToArray());
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    public async Task AttachmentBatchCannotIncludeClosureOfAnotherResolvedResource()
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RequestedProtectionScope());
        fixture.Caller.Current = Caller();
        var other = new OperationProtectionLocator("Reservation", "other-account", "other-lifecycle", Guid.NewGuid());
        var request = new OperationProtectionChangeRequest(
        [
            OperationProtectionChange.CreateAndAttach(Locator(), RetentionContract),
            OperationProtectionChange.CloseAndRelease(other)
        ], OperationProtectionTarget.Initial(Lookup));

        OperationProtectionAuthorization authorization = await Service(fixture.Scope).AuthorizeChangeAsync(request);

        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Denied, authorization.Disposition);
        Assert.IsNull(authorization.Change);
        Assert.AreEqual(3, fixture.Authorizer.Calls);
        Assert.AreEqual("account-other", fixture.Authorizer.Target?.ResourceIdentifier);
        CollectionAssert.AreEqual(new[] { "ledger.protection-release" }, fixture.Authorizer.Capabilities!.ToArray());
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AuthorizationCannotMoveToAnotherCallerProjectionOrServiceScope(bool otherScope)
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver());
        fixture.Caller.Current = Caller();
        AuthorizedProtectionChange authorization = await AuthorizeAsync(Service(fixture.Scope), CloseRequest());
        using IServiceScope newScope = fixture.Provider.CreateScope();
        if (!otherScope)
        {
            // Equivalent caller data under a newly supplied object cannot stand in for the established caller.
            fixture.Caller.Current = Caller();
        }

        IOperationProtectionService destination = Service(otherScope ? newScope : fixture.Scope);
        var context = new RuntimeContext();
        OperationProtectionChangeResult result = await destination.ApplyAsync(context, authorization);

        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, result.Changes.Single().Disposition);
        Assert.IsFalse(result.RequestedGuaranteeSatisfied);
        Assert.AreEqual("operations.protection_binding", context.RollbackReasonCode);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    public async Task RecreatedInitialReferenceCannotReplaceTheOriginalContextProof()
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver());
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        AuthorizedProtectionChange authorization = await AuthorizeAsync(service, AttachRequest());

        LocalApplicationIdentity application = fixture.Provider.GetRequiredService<LocalApplicationIdentity>();
        var identity = new OperationIdentity(application.Application, application.Environment, "trusted-account", "Debit", "key");
        var reference = new OperationReference(identity, Guid.NewGuid());
        var resource = new CapabilityTarget(application.Application, application.Environment, "account", "actual-account");
        var fingerprint = new OperationFingerprint(new("debit-request", 1), new byte[32]);
        var context = new RuntimeContext();
        OperationAdmission.Enter(context);
        OperationAdmission.RecordExecution(context, reference, "Ledger", resource, fingerprint, prepared: true);
        OperationAdmission.Exit(context);

        OperationProtectionChangeResult result = await service.ApplyAsync(context, authorization,
            initialOperation: new OperationReference(identity, reference.IncarnationId));

        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, result.Changes.Single().Disposition);
        Assert.AreEqual("operations.protection_binding", context.RollbackReasonCode);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    public async Task AFailedOriginalContextBindingConsumesTheAuthorizationAttempt()
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver());
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        AuthorizedProtectionChange authorization = await AuthorizeAsync(service, CloseRequest());
        var wrongDatabase = new RuntimeContext { DatabaseName = "Other" };
        var freshContext = new RuntimeContext();

        OperationProtectionChangeResult first = await service.ApplyAsync(wrongDatabase, authorization);
        OperationProtectionChangeResult attemptedRetry = await service.ApplyAsync(freshContext, authorization);

        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, first.Changes.Single().Disposition);
        Assert.IsTrue(wrongDatabase.IsRollbackOnly);
        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, attemptedRetry.Changes.Single().Disposition);
        Assert.IsTrue(freshContext.IsRollbackOnly);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    public async Task FinalProtectionTierCannotStartBeforeTheAdmittedExecuteHasReturned()
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver());
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        AuthorizedProtectionChange authorization = await AuthorizeAsync(service, CloseRequest());
        var context = new RuntimeContext();

        OperationAdmission.Enter(context);
        OperationProtectionChangeResult result = await service.ApplyAsync(context, authorization);
        OperationAdmission.Exit(context);

        Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, result.Changes.Single().Disposition);
        Assert.AreEqual("operations.protection_binding", context.RollbackReasonCode);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExecuteAfterProtectionAdmissionDoesNotInvokeApplicationCallbacks(bool existingTarget)
    {
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver());
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        var context = new RuntimeContext();
        if (existingTarget)
        {
            AuthorizedProtectionChange authorization = await AuthorizeAsync(service, CloseRequest());
            Assert.IsTrue(OperationAdmission.TryReserveExistingProtection(context, authorization));
        }
        else
        {
            Assert.IsTrue(OperationAdmission.TryEnterProtection(context, null));
        }

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(context,
            OperationRuntimeFixture.Request(), OperationRuntimeFixture.Success));

        Assert.AreEqual(0, fixture.Resolver.Calls);
        Assert.AreEqual(0, fixture.Normalizer.Calls);
        Assert.AreEqual(existingTarget ? 1 : 0, fixture.Authorizer.Calls);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RevokedCallerAfterOwnerAcquisitionCannotAccessTheNativeJournal(bool anchor)
    {
        var caller = new RuntimeCaller { Current = Caller() };
        var owner = new RuntimeReadOwner();
        var factory = new RevokingFactory(owner, caller);
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver(), services =>
        {
            services.AddSingleton<ICallerContextAccessor>(caller);
            services.AddSingleton<ILocalTransactionFactory>(factory);
        });
        if (anchor)
        {
            var maintenance = fixture.Scope.ServiceProvider.GetRequiredService<IOperationProtectionMaintenance>();
            OperationProtectionAnchorResult denied = await maintenance.AnchorReleasedAsync(new("Reservation", "account-alias"));
            Assert.AreEqual(OperationMaintenanceDisposition.Denied, denied.Disposition);
            Assert.IsNull(denied.Completion);
        }
        else
        {
            OperationProtectionInspection denied = await Service(fixture.Scope).InspectAsync(OperationProtectionInspectionRequest.Header(Locator()));
            Assert.AreEqual(OperationProtectionInspectionDisposition.Denied, denied.Disposition);
            Assert.IsNull(denied.ReadScopeCompletion);
        }

        Assert.AreEqual(1, owner.Rollbacks);
        Assert.AreEqual(1, owner.Disposals);
        Assert.AreEqual(0, fixture.Source.OpenCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProductionRejectsASubstituteAdmissionBeforeAccessingTheJournal(bool lockTarget)
    {
        var journal = new ProtectionBoundaryJournal();
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver(),
            services => services.AddSingleton<IOperationJournal>(journal));
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        var context = new RuntimeContext();
        var substitute = new SubstituteAdmission();

        if (lockTarget)
        {
            OperationProtectionLockResult refused = await service.LockTargetAsync(context, substitute);
            Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, refused.Disposition);
            Assert.IsNull(refused.Target);
        }
        else
        {
            OperationProtectionChangeResult refused = await service.ApplyAsync(context, substitute);
            Assert.AreEqual(OperationProtectionChangeDisposition.InvalidBinding, refused.Changes.Single().Disposition);
            Assert.IsFalse(refused.RequestedGuaranteeSatisfied);
        }

        Assert.AreEqual("operations.protection_binding", context.RollbackReasonCode);
        Assert.AreEqual(0, journal.CapabilityChecks);
        Assert.AreEqual(0, journal.LockCalls);
    }

    [TestMethod]
    public async Task ProductionAdmissionCannotUseASubstituteLockedTarget()
    {
        var journal = new ProtectionBoundaryJournal();
        using OperationRuntimeFixture fixture = CreateFixture(new RuntimeResolver(),
            services => services.AddSingleton<IOperationJournal>(journal));
        fixture.Caller.Current = Caller();
        IOperationProtectionService service = Service(fixture.Scope);
        LocalApplicationIdentity application = fixture.Provider.GetRequiredService<LocalApplicationIdentity>();
        var identity = new OperationIdentity(application.Application, application.Environment, "trusted-account", "Debit", "key");
        var reference = new OperationReference(identity, Guid.NewGuid());
        OperationProtectionLocator lifecycle = Locator();
        AuthorizedProtectionChange authorization = await AuthorizeAsync(service, new(
        [
            OperationProtectionChange.Attach(lifecycle, RetentionContract),
            OperationProtectionChange.CloseAndRelease(lifecycle)
        ], OperationProtectionTarget.Existing(Lookup, reference)));
        var context = new RuntimeContext();
        OperationProtectionLockResult locked = await service.LockTargetAsync(context, authorization);
        Assert.AreEqual(OperationProtectionChangeDisposition.Locked, locked.Disposition);
        Assert.IsNotNull(locked.Target);
        Assert.AreEqual(1, journal.LockCalls);
        int capabilityChecksBeforeRefusal = journal.CapabilityChecks;

        OperationProtectionChangeResult refused = await service.ApplyAsync(context, authorization, lockedTarget: new SubstituteLockedTarget());

        CollectionAssert.AreEqual(new[]
        {
            OperationProtectionChangeDisposition.InvalidBinding,
            OperationProtectionChangeDisposition.NotApplied
        }, refused.Changes.Select(change => change.Disposition).ToArray());
        Assert.IsFalse(refused.RequestedGuaranteeSatisfied);
        Assert.AreEqual("operations.protection_binding", context.RollbackReasonCode);
        Assert.AreEqual(capabilityChecksBeforeRefusal, journal.CapabilityChecks);
    }

    private static OperationRuntimeFixture CreateFixture(IOperationScopeResolver kindResolver, Action<IServiceCollection>? configureServices = null)
        => new(ConfigureOperation, services =>
        {
            services.AddSingleton<IOperationJournal>(new PostgreSqlOperationJournal(new()
            {
                SchemaVersion = PostgreSqlOperationSchema.LifecycleVersion
            }));
            RegisterKind(services, kindResolver);
            configureServices?.Invoke(services);
        });

    private static void ConfigureOperation(OperationDefinitionOptions options)
        => options.RetentionCapabilities = ["ledger.retain"];

    private static void RegisterKind(IServiceCollection services, IOperationScopeResolver resolver)
        => services.AddCisOperationProtectionKind(new("Reservation", "Ledger", _ => resolver, new()
        {
            AllowedOperationNames = ["Debit"],
            CreationPolicy = new(RetentionContract, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)),
            AcceptNewProtections = true,
            AttachCapabilities = ["ledger.protection-attach"],
            ReleaseCapabilities = ["ledger.protection-release"],
            InspectCapabilities = ["ledger.protection-inspect"],
            MaintenanceCapabilities = ["ledger.protection-anchor"]
        }));

    private static IOperationProtectionService Service(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<IOperationProtectionService>();

    private static OperationProtectionLocator Locator() => new("Reservation", "account-alias", "reservation", Guid.NewGuid());

    private static OperationProtectionChangeRequest AttachRequest() => new(
        [OperationProtectionChange.CreateAndAttach(Locator(), RetentionContract)], OperationProtectionTarget.Initial(Lookup));

    private static OperationProtectionChangeRequest CloseRequest() => new([OperationProtectionChange.CloseAndRelease(Locator())]);

    private static async Task<AuthorizedProtectionChange> AuthorizeAsync(IOperationProtectionService service, OperationProtectionChangeRequest request)
    {
        OperationProtectionAuthorization result = await service.AuthorizeChangeAsync(request);
        Assert.AreEqual(OperationProtectionAuthorizationDisposition.Authorized, result.Disposition);
        Assert.IsNotNull(result.Change);
        return result.Change;
    }

    private static CallerContext Caller() => new("fixture", "native", new("issuer", "operator"), SecurityActorKind.User,
        null, null, new(DateTimeOffset.UnixEpoch), "policy-v1");

    private sealed class SubstituteAdmission : AuthorizedProtectionChange
    {
    }

    private sealed class SubstituteLockedTarget : LockedOperationTarget
    {
    }

    private sealed class ProtectionBoundaryJournal : IOperationProtectionJournal
    {
        internal int CapabilityChecks;
        internal int LockCalls;

        public bool SupportsLifecycleRetention
        {
            get
            {
                CapabilityChecks++;
                return true;
            }
        }

        public Task<OperationProtectionChangeDisposition> LockTargetAsync(ILocalTransactionContext context,
            ProtectionOperationBinding operation, CancellationToken cancellationToken)
        {
            LockCalls++;
            return Task.FromResult(OperationProtectionChangeDisposition.Locked);
        }

        public Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context,
            IReadOnlyList<BoundProtectionChange> changes, ProtectionOperationBinding? operation, CancellationToken cancellationToken)
            => throw new AssertFailedException("Production must refuse a substitute token before journal mutation.");

        public Task<OperationProtectionInspectionBatch> InspectAsync(ILocalTransactionContext context,
            BoundProtectionInspection inspection, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OperationProtectionAnchorBatch> AnchorReleasedAsync(ILocalTransactionContext context,
            BoundProtectionAnchor request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<OperationClaim> TryClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
            OperationFingerprint fingerprint, OperationScope admittedScope, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<OperationClaim> TryClaimAsync(ILocalTransactionContext context, OperationIdentity identity,
            OperationFingerprint fingerprint, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationJournalRecord?> ReadAsync(ILocalTransactionContext context, OperationIdentity identity,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationJournalTimes> WriteCompletedAsync(ILocalTransactionContext context, OperationIdentity identity,
            OperationFingerprint fingerprint, OperationStoredResult result, OperationRetentionPolicy retention,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RevokingFactory(RuntimeReadOwner owner, RuntimeCaller caller) : ILocalTransactionFactory
    {
        public Task<ILocalTransaction> BeginAsync(string databaseName, CancellationToken cancellationToken = default)
            => throw new AssertFailedException("A protection owner must select an explicit isolation.");

        public Task<ILocalTransaction> BeginAsync(string databaseName, LocalTransactionOptions options,
            CancellationToken cancellationToken = default)
        {
            Assert.AreEqual("Ledger", databaseName);
            Assert.AreEqual(TransactionIsolation.ReadCommitted, options.Isolation);
            caller.Current = null;
            return Task.FromResult<ILocalTransaction>(owner);
        }
    }

    private sealed class RequestedProtectionScope : IOperationScopeResolver
    {
        public ValueTask<OperationScope> ResolveAsync(string operationName, string requestedScope, CallerContext? caller,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(requestedScope == "other-account"
                ? new OperationScope("trusted-other-account", "account", "account-other")
                : new OperationScope("trusted-account", "account", "actual-account"));
    }
}
