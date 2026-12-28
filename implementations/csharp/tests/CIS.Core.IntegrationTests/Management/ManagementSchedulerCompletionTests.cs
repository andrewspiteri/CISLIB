using CIS.Audit;
using CIS.Hosting;
using CIS.Management;
using CIS.Management.Service;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Metadata;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Operations;
using CIS.Operations.Hosting;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementSchedulerCompletionTests
{
    [TestMethod]
    [DataRow("unknown")]
    [DataRow("cleanup")]
    [DataRow("audit")]
    [DataRow("associations")]
    public async Task OriginalSchedulerEffectResultAndAuditRecoverOrRollbackAtTheActualNativeBoundary(string fault)
    {
        await using ManagementDatabaseFixture database = await ManagementDatabaseFixture.CreateAsync();
        string operationsSchema = database.Options.Schema + "_op";
        string messagingSchema = database.Options.Schema + "_msg";
        try
        {
            await using (ILocalTransaction install = await database.Factory.BeginAsync("management"))
            {
                await install.Context.UseAdoNetAsync(async (connection, transaction, token) =>
                {
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = PostgreSqlOperationSchema.GetInstallationSql(operationsSchema);
                    await command.ExecuteNonQueryAsync(token);
                });
                await PostgreSqlMessagingSchema.InstallAsync(install.Context, messagingSchema);
                Assert.AreEqual(TransactionOutcome.Committed, (await install.CommitAsync()).Outcome);
            }
            var shape = new ManagementConfigurationShape("object", false,
                [new("Greeting", true, new("string", false)), new("Enabled", true, new("boolean", false))]);
            var providerDefinition = new ManagementCapabilityDefinition(new("managed-a", "triggerProvider", "maintenance", "native-source", "1"),
                "Native source", ["inspect", "createConfigured", "configure"], configurationContract: new("shared.settings", "1", shape),
                eventContract: new("native.event", 1), eventShape: new("object", false, []));
            var executionContract = new MessageContract("native.job.execution", 1);
            var jobDefinition = new ManagementCapabilityDefinition(new("managed-b", "job", "maintenance", "native-job", "1"),
                "Native Job", ["inspect", "configure"], configurationContract: new("shared.settings", "1", shape),
                inputContract: new("native.job.input", 1), inputShape: new("object", false, []),
                executionSupport: new(executionContract, [executionContract], [], operationName: "NativeJob"));
            ManagementSchedulerOptions scheduler = ManagementSchedulerPersistenceTests.Deployment([providerDefinition, jobDefinition]);
            await ManagementSchedulerPersistenceTests.Apply(database, database.Store, scheduler);
            ManagementConfigurationOptions deployment = ManagementConfigurationCatalogTests.Deployment();
            var options = new ManagementServiceOptions(database.Source.ConnectionString, new byte[32], database.Options,
                operationsSchema: operationsSchema, messagingSchema: messagingSchema, configuration: deployment, scheduler: scheduler);
            var authority = new PostgreSqlManagementAuthority(database.Factory, options);
            var store = new PostgreSqlManagementStore(database.Factory, database.Options, authority);
            ManagementConfigurationCatalog catalog = (await store.ReadConfigurationCatalogAsync(deployment, CancellationToken.None)).Value!;
            LocalApplicationIdentity local = LocalApplicationIdentity.Capture();
            var caller = new FixedCaller();
            var authorizer = new ExactSchedulerAuthorizer(local, catalog.CatalogId);
            var limits = new AuditLimits();
            var snapshot = new MessagingSnapshot(new()
            {
                StoreAlias = "management"
            },
                [new MessageRouteDefinition<AuditRecord>(ManagementDeliveryOptions.AuditRoute, MessageKind.Event, new AuditRecordCodec(limits))],
                [new("management", "management")]);
            await using var resources = new MessagingResourceBudget(snapshot.Settings);
            await using var engine = new AuditCaptureEngine(local, limits, TimeProvider.System, resources);
            var messages = new PostgreSqlMessagingStore(new()
            {
                Schema = messagingSchema,
                MaximumRetainedEnvelopeBytes = 64L * 1024 * 1024
            });
            var outbox = new MessageOutbox(snapshot, messages, resources, local);
            await using var writer = new AuditWriter(new(ManagementDeliveryOptions.AuditRoute, limits), local, outbox,
                new MessageSubmissionClient(outbox, database.Factory));
            writer.BeginAccepting();
            var armed = new AfterActualAuditStage(writer, database.Boundary);
            try
            {
                var services = new ServiceCollection();
                services.AddSingleton(options);
                services.AddSingleton<ICallerContextAccessor>(caller);
                services.AddSingleton<ICapabilityAuthorizer>(authorizer);
                services.AddSingleton<ILocalTransactionFactory>(database.Factory);
                services.AddSingleton(store);
                services.AddSingleton(authority);
                services.AddSingleton<IAuditCapture>(new AuditCapture(engine, caller));
                services.AddSingleton<IAuditWriter>(armed);
                services.AddSingleton<IOperationJournal>(new PostgreSqlManagementJournal(new PostgreSqlOperationJournal(new()
                {
                    Schema = operationsSchema
                }), authority));
                services.AddCisOperation(ManagementConfigurationOperations.Catalog());
                services.AddCisOperation(ManagementConfigurationOperations.Release());
                services.AddCisOperation(ManagementConfigurationOperations.Assignment());
                services.AddCisOperation(ManagementSchedulerOperationDefinitions.Trigger());
                services.AddCisOperation(ManagementSchedulerOperationDefinitions.Task());
                services.AddCisOperations();
                services.AddScoped<ManagementConfigurationTarget>();
                services.AddScoped<ManagementConfigurationService>();
                services.AddScoped<ManagementSchedulerTarget>();
                services.AddScoped<ManagementSchedulerService>();
                await using ServiceProvider root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
                await using (AsyncServiceScope setup = root.CreateAsyncScope())
                {
                    ManagementConfigurationResponse applied = await setup.ServiceProvider.GetRequiredService<ManagementConfigurationService>()
                        .ApplyCatalogAsync(catalog, "scheduler-catalog", catalog.ETag, new(1, deployment.ManifestDigest, "Scheduler native setup"), CancellationToken.None);
                    Assert.AreEqual(200, applied.Status);
                }
                ManagementConfigurationDefinition definition = (await store.ReadConfigurationDefinitionsAsync(null, 16, CancellationToken.None)).Value!
                    .Single(row => row.HostApplicationName == "FirstHost");
                ManagementConfigurationBindingResource binding = (await store.ReadConfigurationBindingAsync(definition.ApplicationId!, "shared.settings", "1", CancellationToken.None)).Value!;
                authorizer.BindingId = binding.BindingId;
                authorizer.ApplicationId = binding.ApplicationId;
                ManagementConfigurationAssignmentMap map = (await store.ReadConfigurationAssignmentsAsync(binding, CancellationToken.None)).Value!;
                string release;
                await using (AsyncServiceScope setup = root.CreateAsyncScope())
                {
                    ManagementConfigurationResponse created = await setup.ServiceProvider.GetRequiredService<ManagementConfigurationService>()
                        .CreateReleaseAsync(binding, "scheduler-release", map.ETag, new(1, new("absent"), new("absent"), "Pin defaults"), CancellationToken.None);
                    Assert.AreEqual(200, created.Status);
                    release = created.Result!.Result!.ReleaseId!;
                }
                await using (AsyncServiceScope setup = root.CreateAsyncScope())
                {
                    ManagementConfigurationResponse assigned = await setup.ServiceProvider.GetRequiredService<ManagementConfigurationService>()
                        .ReplaceAssignmentsAsync(binding, "scheduler-assignment", map.ETag, new(1, "replace", release, [], "Select exact defaults"), CancellationToken.None);
                    Assert.AreEqual(200, assigned.Status);
                }
                ManagementApplication application = (await store.ReadApplicationAsync(binding.ApplicationId, CancellationToken.None)).Value!;
                string id = Guid.NewGuid().ToString("D");
                authorizer.TriggerId = id;
                var command = new ManagementSchedulerTriggerCommand(1, id, new("Daily reconciliation", providerDefinition.Key,
                    new(binding.ApplicationId, "shared.settings", "1", release, "1")), "Native original trigger");
                var input = new ManagementSchedulerOperationInput(application.ApplicationId, id, "*", "create", Trigger: command);
                if (fault == "associations")
                {
                    await ExerciseAssociationBoundaries(root, database, store, authorizer, options, application, input, jobDefinition.Key);
                    return;
                }
                long priorJournal = await Count(database, operationsSchema, "operation_journal");
                long priorAudit = await Count(database, messagingSchema, "outbox");
                ManagementSchedulerCatalogState before = (await store.ReadSchedulerCatalogAsync(scheduler, CancellationToken.None)).Value!;
                if (fault == "audit")
                {
                    await database.SqlAsync($"UPDATE \"{messagingSchema}\".storage_budget SET retained_bytes=maximum_bytes");
                }
                else
                {
                    armed.Fault = fault;
                }
                ManagementSchedulerResponse submitted;
                await using (AsyncServiceScope attempt = root.CreateAsyncScope())
                {
                    submitted = await attempt.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                        .WriteAsync(application, "native-scheduler-original", input, true, CancellationToken.None);
                }
                Assert.AreEqual(fault == "cleanup" ? 200 : 503, submitted.Status);
                if (fault == "audit")
                {
                    Assert.AreEqual("management.scheduler.audit_unavailable", submitted.Code);
                    Assert.AreEqual(priorJournal, await Count(database, operationsSchema, "operation_journal"));
                    Assert.AreEqual(priorAudit, await Count(database, messagingSchema, "outbox"));
                    Assert.AreEqual(0L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger")}"));
                    Assert.AreEqual(before, (await store.ReadSchedulerCatalogAsync(scheduler, CancellationToken.None)).Value);
                    await using AsyncServiceScope missing = root.CreateAsyncScope();
                    Assert.AreEqual(404, (await missing.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                        .LookupAsync(application, id, "native-scheduler-original", true, CancellationToken.None)).Status);
                    return;
                }
                Assert.AreEqual("native-scheduler-original", submitted.Result!.Operation.Key);
                ManagementSchedulerOperationResult wire = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerOperationResult>(
                    ManagementSchedulerWire.EncodeResponse(submitted.Result))!;
                Assert.AreEqual(fault == "unknown" ? "unknown" : "committed", wire.OriginalCompletion);
                Assert.AreEqual("prepared", wire.ResultSource);
                if (fault == "cleanup")
                {
                    Assert.IsFalse(wire.AttemptCompletion!.CleanupSucceeded);
                }
                Assert.AreEqual(priorJournal + 1, await Count(database, operationsSchema, "operation_journal"));
                Assert.AreEqual(priorAudit + 1, await Count(database, messagingSchema, "outbox"));
                Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger_revision")}"));
                ManagementSchedulerOperationResult recovered;
                database.Boundary.FailAfterNextTransactionDisposal();
                await using (AsyncServiceScope recovery = root.CreateAsyncScope())
                {
                    ManagementSchedulerResponse found = await recovery.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                        .LookupAsync(application, id, "native-scheduler-original", true, CancellationToken.None);
                    Assert.AreEqual(200, found.Status);
                    recovered = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerOperationResult>(ManagementSchedulerWire.EncodeResponse(found.Result!))!;
                    Assert.AreEqual("found", recovered.ResultSource);
                    Assert.AreEqual("committed", recovered.OriginalCompletion);
                    Assert.AreEqual("notCommitted", recovered.AttemptCompletion!.Outcome);
                    Assert.IsFalse(recovered.AttemptCompletion.CleanupSucceeded);
                    Assert.AreEqual(wire.Operation, recovered.Operation);
                    Assert.AreEqual(wire.Result, recovered.Result);
                }
                await using (AsyncServiceScope replay = root.CreateAsyncScope())
                {
                    ManagementSchedulerResponse repeated = await replay.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                        .WriteAsync(application, "native-scheduler-original", input, true, CancellationToken.None);
                    Assert.AreEqual(200, repeated.Status);
                    Assert.AreEqual("replayed", repeated.Result!.ResultSource);
                    Assert.AreEqual(recovered.Result, repeated.Result.Result);
                }
                Assert.AreEqual(priorJournal + 1, await Count(database, operationsSchema, "operation_journal"));
                Assert.AreEqual(priorAudit + 1, await Count(database, messagingSchema, "outbox"));
                Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger_revision")}"));
            }
            finally
            {
                await outbox.StopAsync();
            }
        }
        finally
        {
            await using var cleanup = database.Source.CreateCommand($"DROP SCHEMA IF EXISTS \"{operationsSchema}\" CASCADE; DROP SCHEMA IF EXISTS \"{messagingSchema}\" CASCADE");
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExerciseAssociationBoundaries(ServiceProvider root, ManagementDatabaseFixture database,
        PostgreSqlManagementStore store, ExactSchedulerAuthorizer authorizer, ManagementServiceOptions options,
        ManagementApplication sourceApplication, ManagementSchedulerOperationInput originalInput, ManagementCapabilityKey job)
    {
        await using (AsyncServiceScope original = root.CreateAsyncScope())
        {
            ManagementSchedulerResponse created = await original.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(sourceApplication, "association-original", originalInput, true, CancellationToken.None);
            Assert.AreEqual(200, created.Status);
        }
        ManagementSchedulerTrigger source = (await store.ReadSchedulerTriggerAsync(sourceApplication.ApplicationId,
            originalInput.ObjectId, CancellationToken.None)).Value!;
        ManagementConfigurationDefinition jobDefinition = (await store.ReadConfigurationDefinitionsAsync(null, 16, CancellationToken.None)).Value!
            .Single(row => row.HostApplicationName == "SecondHost");
        ManagementConfigurationBindingResource jobBinding = (await store.ReadConfigurationBindingAsync(jobDefinition.ApplicationId!, "shared.settings", "1", CancellationToken.None)).Value!;
        authorizer.OtherBindingId = jobBinding.BindingId;
        authorizer.TaskApplicationId = jobBinding.ApplicationId;
        ManagementConfigurationAssignmentMap map = (await store.ReadConfigurationAssignmentsAsync(jobBinding, CancellationToken.None)).Value!;
        string release;
        await using (AsyncServiceScope setup = root.CreateAsyncScope())
        {
            ManagementConfigurationResponse created = await setup.ServiceProvider.GetRequiredService<ManagementConfigurationService>()
                .CreateReleaseAsync(jobBinding, "other-binding-release", map.ETag, new(1, new("absent"), new("absent"), "Other native binding"), CancellationToken.None);
            Assert.AreEqual(200, created.Status);
            release = created.Result!.Result!.ReleaseId!;
        }
        await using (AsyncServiceScope setup = root.CreateAsyncScope())
        {
            ManagementConfigurationResponse assigned = await setup.ServiceProvider.GetRequiredService<ManagementConfigurationService>()
                .ReplaceAssignmentsAsync(jobBinding, "other-binding-map", map.ETag, new(1, "replace", release, [], "Other binding assignment"), CancellationToken.None);
            Assert.AreEqual(200, assigned.Status);
        }
        authorizer.DeniedSchedulerBindingId = authorizer.BindingId;
        string deniedId = Guid.NewGuid().ToString("D");
        authorizer.TriggerId = deniedId;
        var create = originalInput with
        {
            ObjectId = deniedId,
            Trigger = originalInput.Trigger! with
            {
                TriggerId = deniedId
            }
        };
        await Denied(sourceApplication, "denied-create", create, true);
        authorizer.TriggerId = source.TriggerId;
        var update = new ManagementSchedulerOperationInput(sourceApplication.ApplicationId, source.TriggerId, source.ETag, "update",
            Trigger: new(1, source.TriggerId, source.Definition with
            {
                Name = "Denied source edit"
            }, "Denied source binding"));
        await Denied(sourceApplication, "denied-update", update, true);
        ManagementApplication jobApplication = (await store.ReadApplicationAsync(jobBinding.ApplicationId, CancellationToken.None)).Value!;
        string task = Guid.NewGuid().ToString("D");
        authorizer.TaskId = task;
        var draft = new ManagementSchedulerTaskDraft("Cross-application fallback", new(sourceApplication.ApplicationId, source.TriggerId),
            job, new("constant", "native-resource"), [], new(jobBinding.ApplicationId, "shared.settings", "1", release, "1"),
            TriggerConfiguration: null, Enabled: false);
        var taskInput = new ManagementSchedulerOperationInput(jobApplication.ApplicationId, task, "*", "create",
            Task: new(1, task, draft, "The stored source supplies its Configuration selection"));
        authorizer.AssociationBindings.Clear();
        await Denied(jobApplication, "denied-fallback", taskInput, false);
        CollectionAssert.AreEquivalent(new[] { jobBinding.BindingId, authorizer.BindingId! }, authorizer.AssociationBindings.ToArray());
        Assert.IsTrue(authorizer.AssociationBindings.Contains(jobBinding.BindingId), "The Job's distinct settings binding must be authorized.");
        Assert.IsTrue(authorizer.AssociationBindings.Contains(authorizer.BindingId!), "An omitted TriggerConfiguration must still authorize the stored source's actual binding.");
        Assert.AreEqual(0L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_task")}"));
        Assert.AreEqual(source.ETag, (await store.ReadSchedulerTriggerAsync(sourceApplication.ApplicationId, source.TriggerId, CancellationToken.None)).Value!.ETag);
        Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger")}"));
        int associations = authorizer.AssociationBindings.Count;
        await using (AsyncServiceScope replay = root.CreateAsyncScope())
        {
            ManagementSchedulerResponse repeated = await replay.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(sourceApplication, "association-original", originalInput, true, CancellationToken.None);
            Assert.AreEqual(200, repeated.Status);
            Assert.AreEqual("replayed", repeated.Result!.ResultSource);
        }
        Assert.AreEqual(associations, authorizer.AssociationBindings.Count, "Original arbitration must precede new association reads and checks.");

        authorizer.DeniedSchedulerBindingId = null;
        string transientId = Guid.NewGuid().ToString("D");
        authorizer.TriggerId = transientId;
        var transient = originalInput with
        {
            ObjectId = transientId,
            Trigger = originalInput.Trigger! with
            {
                TriggerId = transientId
            }
        };
        long journal = await Count(database, options.OperationsSchema, "operation_journal");
        long outgoing = await Count(database, options.MessagingSchema, "outbox");
        // A fixture-owned temporarily unavailable projection causes a real native SQL read failure
        // inside the original owner. No substituted completion or nested read owner is involved.
        await database.SqlAsync($"ALTER TABLE {database.Table("configuration_binding")} RENAME COLUMN predeployment_created TO fixture_unavailable_predeployment_created");
        try
        {
            await using AsyncServiceScope failure = root.CreateAsyncScope();
            ManagementSchedulerResponse unavailable = await failure.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(sourceApplication, "transient-association-read", transient, true, CancellationToken.None);
            Assert.AreEqual(503, unavailable.Status);
        }
        finally
        {
            await database.SqlAsync($"ALTER TABLE {database.Table("configuration_binding")} RENAME COLUMN fixture_unavailable_predeployment_created TO predeployment_created");
        }
        Assert.AreEqual(journal, await Count(database, options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(outgoing, await Count(database, options.MessagingSchema, "outbox"));
        Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_trigger")}"));
        await using (AsyncServiceScope lookup = root.CreateAsyncScope())
        {
            Assert.AreEqual(404, (await lookup.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .LookupAsync(sourceApplication, transientId, "transient-association-read", true, CancellationToken.None)).Status);
        }

        // A successful Task-family original exercises its normalizer, state command, result codec
        // and actual shared Audit owner, independently of the Trigger uncertainty rows above.
        authorizer.TriggerId = source.TriggerId;
        ManagementStoreResult<ManagementSchedulerTaskPreview> assessment = await store.PreviewSchedulerTaskAsync(jobApplication.ApplicationId,
            new(1, draft), options.Scheduler!, CancellationToken.None);
        Assert.IsTrue(assessment.IsKnownCommitted, assessment.Code);
        ManagementSchedulerTaskPreview preview = assessment.Value!;
        ManagementSchedulerOperationInput save = taskInput with
        {
            Task = taskInput.Task! with
            {
                ExpectedTriggerETag = preview.TriggerETag,
                PreviewDigest = preview.DraftDigest
            }
        };
        long beforeTaskJournal = await Count(database, options.OperationsSchema, "operation_journal");
        long beforeTaskAudit = await Count(database, options.MessagingSchema, "outbox");
        ManagementSchedulerOperationResult saved;
        await using (AsyncServiceScope positive = root.CreateAsyncScope())
        {
            ManagementSchedulerResponse applied = await positive.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(jobApplication, "positive-task-save", save, false, CancellationToken.None);
            Assert.AreEqual(200, applied.Status);
            saved = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerOperationResult>(ManagementSchedulerWire.EncodeResponse(applied.Result!))!;
            Assert.AreEqual("taskCreated", saved.Result!.Kind);
            Assert.AreEqual("committed", saved.OriginalCompletion);
        }
        var retire = new ManagementSchedulerOperationInput(jobApplication.ApplicationId, task, saved.Result!.ETag!, "state",
            State: new(1, "retire", "Retain the original Task configuration"));
        ManagementSchedulerOperationResult retired;
        await using (AsyncServiceScope positive = root.CreateAsyncScope())
        {
            ManagementSchedulerResponse applied = await positive.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(jobApplication, "positive-task-retire", retire, false, CancellationToken.None);
            Assert.AreEqual(200, applied.Status);
            retired = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerOperationResult>(ManagementSchedulerWire.EncodeResponse(applied.Result!))!;
            Assert.AreEqual("taskStateChanged", retired.Result!.Kind);
            Assert.AreEqual("committed", retired.OriginalCompletion);
        }
        foreach ((string key, ManagementSchedulerOperationInput intent, ManagementSchedulerOperationResult original) in
            new[] { ("positive-task-save", save, saved), ("positive-task-retire", retire, retired) })
        {
            await using AsyncServiceScope replay = root.CreateAsyncScope();
            ManagementSchedulerResponse repeated = await replay.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(jobApplication, key, intent, false, CancellationToken.None);
            Assert.AreEqual(200, repeated.Status);
            Assert.AreEqual("replayed", repeated.Result!.ResultSource);
            Assert.AreEqual(original.Operation, repeated.Result.Operation);
            Assert.AreEqual(original.Result, repeated.Result.Result);
        }
        Assert.AreEqual(beforeTaskJournal + 2, await Count(database, options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(beforeTaskAudit + 2, await Count(database, options.MessagingSchema, "outbox"));
        Assert.AreEqual("retired", (await store.ReadSchedulerTaskAsync(jobApplication.ApplicationId, task, CancellationToken.None)).Value!.State);
        Assert.AreEqual(1L, await database.ScalarAsync($"SELECT count(*) FROM {database.Table("scheduler_task_revision")}"));
        async Task Denied(ManagementApplication application, string key, ManagementSchedulerOperationInput input, bool trigger)
        {
            await using AsyncServiceScope scope = root.CreateAsyncScope();
            ManagementSchedulerResponse denied = await scope.ServiceProvider.GetRequiredService<ManagementSchedulerService>()
                .WriteAsync(application, key, input, trigger, CancellationToken.None);
            Assert.AreEqual(409, denied.Status);
            Assert.AreEqual("management.scheduler.association_denied", denied.Result!.Rejection!.Code);
        }
    }
    private static async Task<long> Count(ManagementDatabaseFixture database, string schema, string table)
    {
        await using var command = database.Source.CreateCommand($"SELECT count(*) FROM \"{schema}\".\"{table}\"");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // Only the existing native fault boundary is armed, after real Audit staging on the original owner.
    private sealed class AfterActualAuditStage(IAuditWriter inner, NativeCommitBoundarySource boundary) : IAuditWriter
    {
        internal string? Fault
        {
            get; set;
        }

        public async Task<AuditStageResult> StageAsync(ILocalTransactionContext context, CapturedAuditRecord record, CancellationToken cancellationToken = default)
        {
            AuditStageResult result = await inner.StageAsync(context, record, cancellationToken);
            if (result.Disposition == AuditStageDisposition.Staged && Fault is { } fault)
            {
                Fault = null;
                if (fault == "unknown")
                {
                    boundary.FailAfterNextCommit();
                }
                else
                {
                    boundary.FailAfterNextTransactionDisposal();
                }
            }
            return result;
        }

        public Task<AuditSubmissionResult> SubmitAsync(CapturedAuditRecord record, CancellationToken cancellationToken = default)
            => inner.SubmitAsync(record, cancellationToken);
    }

    private sealed class FixedCaller : ICallerContextAccessor
    {
        public CallerContext? Current
        {
            get;
        } = new("scheduler-native", "validated", new("native-test", "application"),
            SecurityActorKind.Application, "native-managed", "Development", new(DateTimeOffset.UtcNow), "scheduler-boundary-v1");
    }

    private sealed class ExactSchedulerAuthorizer(LocalApplicationIdentity local, string catalogId) : ICapabilityAuthorizer
    {
        internal string? BindingId
        {
            get; set;
        }
        internal string? ApplicationId
        {
            get; set;
        }
        internal string? TriggerId
        {
            get; set;
        }

        internal string? OtherBindingId
        {
            get; set;
        }
        internal string? TaskApplicationId
        {
            get; set;
        }
        internal string? TaskId
        {
            get; set;
        }
        internal string? DeniedSchedulerBindingId
        {
            get; set;
        }
        internal List<string> AssociationBindings { get; } = [];
        public ValueTask<AuthorizationDecision> AuthorizeAsync(IReadOnlyList<string> capabilities, CapabilityTarget target,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (target.Application != local.Application || target.Environment != local.Environment)
            {
                throw new InvalidOperationException("Association authority must bind the actual local target application and environment.");
            }
            bool catalog = target.ResourceType == ManagementConfigurationCapabilities.CatalogResource && target.ResourceIdentifier == catalogId
                && capabilities.SequenceEqual([ManagementConfigurationCapabilities.CatalogApply]);
            bool schedulerBindingBundle = capabilities.Count == 2 && capabilities.Contains(ManagementConfigurationCapabilities.DefinitionsRead)
                && capabilities.Contains(ManagementConfigurationCapabilities.Preview);
            bool knownBinding = target.ResourceType == ManagementConfigurationCapabilities.BindingResource
                && target.ResourceIdentifier is not null && (target.ResourceIdentifier == BindingId || target.ResourceIdentifier == OtherBindingId);
            if (knownBinding && schedulerBindingBundle)
            {
                AssociationBindings.Add(target.ResourceIdentifier!);
                return ValueTask.FromResult(target.ResourceIdentifier == DeniedSchedulerBindingId
                    ? AuthorizationDecision.Deny(new(SecurityFailureKind.CapabilityDenied, "Controlled exact binding denial.")) : AuthorizationDecision.Allow);
            }
            if (target.ResourceType == "management.application" && schedulerBindingBundle
                && (target.ResourceIdentifier == ApplicationId || target.ResourceIdentifier == TaskApplicationId))
            {
                return ValueTask.FromResult(AuthorizationDecision.Deny(new(SecurityFailureKind.CapabilityDenied, "No generic Configuration association grant.")));
            }
            bool binding = knownBinding && capabilities.Count == 2 && capabilities.Contains(ManagementConfigurationCapabilities.OperationsRead)
                && capabilities.Any(capability => capability is ManagementConfigurationCapabilities.ReleaseCreate or ManagementConfigurationCapabilities.AssignmentWrite);
            bool parent = target.ResourceType == "management.application"
                && (target.ResourceIdentifier == ApplicationId && capabilities.SequenceEqual([SchedulerAuthority.TriggerWrite])
                    || target.ResourceIdentifier == TaskApplicationId && (capabilities.SequenceEqual([SchedulerAuthority.TaskWrite])
                        || capabilities.SequenceEqual([SchedulerAuthority.DefinitionsRead])));
            bool trigger = target.ResourceType == SchedulerAuthority.TriggerResource && target.ResourceIdentifier == ApplicationId + "/" + TriggerId
                && (capabilities.SequenceEqual([SchedulerAuthority.TriggerRead]) || capabilities.SequenceEqual([SchedulerAuthority.OperationsRead])
                    || capabilities.Count == 2 && capabilities.Contains(SchedulerAuthority.TriggerWrite) && capabilities.Contains(SchedulerAuthority.OperationsRead));
            bool task = target.ResourceType == SchedulerAuthority.TaskResource && target.ResourceIdentifier == TaskApplicationId + "/" + TaskId
                && (capabilities.SequenceEqual([SchedulerAuthority.OperationsRead])
                    || capabilities.Count == 2 && capabilities.Contains(SchedulerAuthority.TaskWrite) && capabilities.Contains(SchedulerAuthority.OperationsRead));
            if (target.Application != local.Application || target.Environment != local.Environment || !catalog && !binding && !parent && !trigger && !task)
            {
                throw new InvalidOperationException("Unexpected actual resource/capability in the bounded Scheduler original-commit proof.");
            }
            return ValueTask.FromResult(AuthorizationDecision.Allow);
        }
    }
}
