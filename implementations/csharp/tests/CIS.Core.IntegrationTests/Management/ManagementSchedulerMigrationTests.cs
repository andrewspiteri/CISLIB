using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CIS.Management;
using CIS.Management.Service;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.RuleEngine;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using static CIS.Tests.IntegrationTests.Management.ManagementConfigurationCatalogTests;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed class ManagementSchedulerMigrationTests
{
    private static readonly string[] SchedulerTables = ["scheduler_registration_reference", "scheduler_run_capsule",
        "scheduler_settings_reference", "scheduler_task_revision", "scheduler_task", "scheduler_trigger_revision",
        "scheduler_trigger", "scheduler_definition", "scheduler_catalog"];

    private static readonly string[] RuleEngineTables = ["rule_engine_counter_reset", "rule_engine_counter_execution",
        "rule_engine_counter", "rule_engine_counter_scope", "rule_engine_execution_event", "rule_engine_execution_rejection",
        "rule_engine_execution", "rule_engine_release_history", "rule_engine_deployment_release", "rule_engine_deployed_version",
        "rule_engine_identity", "rule_engine_version", "rule_engine_schema", "rule_engine_ruleset"];

    // Fixed v4 column inventories. Lowering a version marker with v5 structures still installed is not an upgrade test.
    private static readonly IReadOnlyDictionary<string, string> VersionFourColumns = new Dictionary<string, string>
    {
        ["management_schema_version"] = "version",
        ["management_authority"] = "singleton,namespace_name,authority_id,control_revision,recovery_epoch,recovery_hold",
        ["management_capacity"] = "singleton,application_count,registration_count,inventory_bytes",
        ["management_application"] = "application_id,application,environment,display_name,description,metadata_revision",
        ["management_registration"] = "registration_id,application_id,issuer,subject,registration_digest,registration_body,application_version,instance_evidence,registered_at,observation_sequence,observation_digest,observation_body,observation_received_at,inventory_sequence,inventory_digest,inventory_body,inventory_bytes,inventory_received_at,closed_at",
        ["configuration_catalog"] = "singleton,catalog_id,revision,manifest_digest,quota_bytes,used_bytes,retained_releases,pins_body,metadata_bytes",
        ["configuration_definition"] = "definition_id,configuration_id,schema_version,definition_body,definition_digest,logical_bytes,enabled,manifest_managed",
        ["configuration_binding"] = "binding_id,application_id,definition_id,host_scope,enabled,logical_bytes,manifest_managed,predeployment_created",
        ["configuration_source"] = "source_id,definition_id,environment,application_id,binding_id,revision,enabled,logical_bytes",
        ["configuration_publication"] = "publication_id,source_id,payload,sha256,actor,created_at,reason,logical_bytes",
        ["configuration_release"] = "release_id,binding_id,common_publication_id,application_publication_id,actor,created_at,reason,encoded_bytes,logical_bytes,pinned",
        ["configuration_assignment"] = "binding_id,revision,generation,default_release_id,logical_bytes",
        ["configuration_override"] = "binding_id,cohort_id,release_id,logical_bytes",
        ["configuration_cohort"] = "application_id,issuer,subject,cohort_id,logical_bytes",
        ["configuration_session"] = "registration_id,application_id,cohort_id,catalog_revision,supported_body,logical_bytes",
        ["configuration_adoption"] = "registration_id,sequence,digest,body,observed_at,received_at,logical_bytes"
    };

    [TestMethod]
    public async Task ActualVersionFourLayoutRequiresExplicitUpgradeAndRetainsAuthorityConfigurationOriginalResultsAndAudit()
    {
        ManagementSchedulerOptions scheduler = ManagementSchedulerPersistenceTests.Deployment(
            [ManagementSchedulerPersistenceTests.Definition("managed-a", "maintenance", "reconcile")]);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: Deployment(), scheduler: scheduler);
        HttpClient actor = fixture.Client("operator-a");
        await Apply(actor, await Catalog(actor), "catalog-before-v5");
        ManagementConfigurationDefinition definition = (await Definitions(actor)).Items.Single(row => row.Kind == "common");
        using (HttpResponseMessage publication = await Publish(actor, await Source(actor, definition.SourceId),
            "publication-before-v5", "{\"Greeting\":\"Retained exact v4 content\",\"Enabled\":false}"))
        {
            Assert.AreEqual(HttpStatusCode.OK, publication.StatusCode);
        }
        using HttpResponseMessage applicationRead = await actor.GetAsync("applications/" + fixture.ApplicationA);
        ManagementApplication application = await ManagementServiceTests.Decode<ManagementApplication>(applicationRead);
        using HttpResponseMessage metadata = await Replace(actor, fixture.ApplicationA, application.MetadataETag);
        ManagementMetadataResult original = await ManagementServiceTests.Decode<ManagementMetadataResult>(metadata);
        Assert.AreEqual(HttpStatusCode.OK, metadata.StatusCode);
        await fixture.StopReplicasAsync();

        string retainedRows = await RetainedRows(fixture);
        string constraints = await Constraints(fixture);
        long originals = await Count(fixture, fixture.Options.OperationsSchema, "operation_journal");
        long outgoing = await Count(fixture, fixture.Options.MessagingSchema, "outbox");
        Assert.IsGreaterThanOrEqualTo(3L, originals);
        Assert.AreEqual(originals, outgoing);
        await Sql(fixture, RemoveLaterDependenciesForLegacyLayoutSql(fixture.Options.Persistence.Schema)
            + string.Join(";", SchedulerTables.Select(table => "DROP TABLE " + Table(fixture, table))) + $"""
            ; ALTER TABLE {Table(fixture, "management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {Table(fixture, "management_schema_version")} SET version=4;
            ALTER TABLE {Table(fixture, "management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=4)
            """);
        await AssertVersionFourLayout(fixture);
        Assert.AreEqual(constraints, await Constraints(fixture), "All prior v4 constraints must still be present before migration.");
        Assert.AreEqual(retainedRows, await RetainedRows(fixture));

        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("management", _ => fixture.Source, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        ILocalTransactionFactory transactions = provider.GetRequiredService<ILocalTransactionFactory>();
        await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.ValidateAsync(transactions,
            fixture.Options, CancellationToken.None));
        await AssertVersionFourLayout(fixture);
        Assert.AreEqual(retainedRows, await RetainedRows(fixture), "Ordinary readiness must neither migrate nor mutate retained content.");

        await ManagementDatabase.InstallAsync(transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual((long)ManagementSchema.Version, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(retainedRows, await RetainedRows(fixture));
        Assert.AreEqual(constraints, await Constraints(fixture));
        ManagementSchedulerCatalogState installed = (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(scheduler, CancellationToken.None)).Value!;
        Assert.IsTrue(installed.Ready);
        Assert.AreEqual(scheduler.ManifestDigest, installed.ManifestDigest);
        await ManagementDatabase.InstallAsync(transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual(installed, (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(scheduler, CancellationToken.None)).Value);
        await fixture.StartReplicaAsync();
        HttpClient reconstructed = fixture.Client("operator-a", fixture.Origins.Count - 1);
        using HttpResponseMessage recovery = await reconstructed.GetAsync("applications/" + fixture.ApplicationA + "/metadata-operations/metadata-before-v5");
        ManagementMetadataResult recovered = await ManagementServiceTests.Decode<ManagementMetadataResult>(recovery);
        Assert.AreEqual(HttpStatusCode.OK, recovery.StatusCode);
        Assert.AreEqual(original.Operation, recovered.Operation);
        Assert.AreEqual(original.Result, recovered.Result);
        Assert.AreEqual("committed", recovered.OriginalCompletion);
        using HttpResponseMessage replay = await Replace(reconstructed, fixture.ApplicationA, application.MetadataETag);
        Assert.AreEqual("replayed", (await ManagementServiceTests.Decode<ManagementMetadataResult>(replay)).ResultSource);
        Assert.AreEqual(originals, await Count(fixture, fixture.Options.OperationsSchema, "operation_journal"));
        Assert.AreEqual(outgoing, await Count(fixture, fixture.Options.MessagingSchema, "outbox"));
        Assert.AreEqual(retainedRows, await RetainedRows(fixture));
        Assert.AreEqual(installed, (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(scheduler, CancellationToken.None)).Value);
    }

    [TestMethod]
    [DataRow("absent")]
    [DataRow("catalogOnly")]
    [DataRow("orphanView")]
    public async Task MainVersionElevenLayoutInstallsOnlyAbsentSchedulerAndPreservesExistingProductData(string schedulerLayout)
    {
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1,
            configuration: MainVersionElevenConfiguration());
        HttpClient actor = fixture.Client("operator-a");
        await Apply(actor, await Catalog(actor), "catalog-before-main-v11");
        ManagementConfigurationDefinition definition = (await Definitions(actor)).Items.Single(row => row.Kind == "common");
        using (HttpResponseMessage publication = await Publish(actor, await Source(actor, definition.SourceId),
            "publication-before-main-v11", "{\"Greeting\":\"Retained main v11 content\",\"Enabled\":false}"))
        {
            Assert.AreEqual(HttpStatusCode.OK, publication.StatusCode);
        }
        using HttpResponseMessage applicationRead = await actor.GetAsync("applications/" + fixture.ApplicationA);
        ManagementApplication application = await ManagementServiceTests.Decode<ManagementApplication>(applicationRead);
        using HttpResponseMessage metadata = await Replace(actor, fixture.ApplicationA, application.MetadataETag);
        ManagementMetadataResult original = await ManagementServiceTests.Decode<ManagementMetadataResult>(metadata);
        Assert.AreEqual(HttpStatusCode.OK, metadata.StatusCode);
        await fixture.StopReplicasAsync();

        Assert.AreEqual(1L, await Count(fixture, fixture.Options.Persistence.Schema, "rule_engine_ruleset"));
        Assert.AreEqual(1L, await Count(fixture, fixture.Options.Persistence.Schema, "rule_engine_schema"));
        Assert.IsGreaterThanOrEqualTo(3L, await Count(fixture, fixture.Options.OperationsSchema, "operation_journal"));
        Assert.IsGreaterThanOrEqualTo(3L, await Count(fixture, fixture.Options.MessagingSchema, "outbox"));
        MainVersionElevenState retained = await CaptureMainVersionElevenStateAsync(fixture);
        await Sql(fixture, MainVersionElevenWithoutSchedulerSql(fixture));
        Assert.AreEqual("", await SchedulerRelationsAsync(fixture), "The actual merged-main v11 layout has no Scheduler relations.");
        Assert.AreEqual(retained, await CaptureMainVersionElevenStateAsync(fixture));

        if (schedulerLayout == "catalogOnly")
        {
            await Sql(fixture, $"""
                CREATE TABLE {Table(fixture, "scheduler_catalog")} (
                    singleton boolean PRIMARY KEY CHECK(singleton), catalog_id uuid NOT NULL, revision bigint NOT NULL);
                INSERT INTO {Table(fixture, "scheduler_catalog")} VALUES(true,'{Guid.NewGuid()}',1)
                """);
        }
        else if (schedulerLayout == "orphanView")
        {
            await Sql(fixture, $"CREATE VIEW {Table(fixture, "scheduler_orphan")} AS SELECT 1 AS marker");
        }
        string relations = await SchedulerRelationsAsync(fixture);
        await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.ValidateAsync(
            fixture.Transactions, fixture.Options, CancellationToken.None));
        Assert.AreEqual(11L, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(relations, await SchedulerRelationsAsync(fixture), "Readiness must not install Scheduler storage.");
        Assert.AreEqual(retained, await CaptureMainVersionElevenStateAsync(fixture));

        if (schedulerLayout != "absent")
        {
            await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.InstallAsync(
                fixture.Transactions, fixture.Options, CancellationToken.None));
            Assert.AreEqual(11L, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
            Assert.AreEqual(relations, await SchedulerRelationsAsync(fixture), "A partial layout must remain available for explicit recovery.");
            Assert.AreEqual(retained, await CaptureMainVersionElevenStateAsync(fixture));
            return;
        }

        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        await ManagementDatabase.ValidateAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual((long)ManagementSchema.Version, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(15L, await Scalar(fixture, $"SELECT count(*) FROM information_schema.tables WHERE table_schema='{fixture.Options.Persistence.Schema}' AND left(table_name,10)='scheduler_'"));
        Assert.AreEqual(retained, await CaptureMainVersionElevenStateAsync(fixture));
        string catalog = await Text(fixture, $"SELECT catalog_id::text FROM {Table(fixture, "scheduler_catalog")} WHERE singleton=true");
        relations = await SchedulerRelationsAsync(fixture);
        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual(catalog, await Text(fixture, $"SELECT catalog_id::text FROM {Table(fixture, "scheduler_catalog")} WHERE singleton=true"));
        Assert.AreEqual(relations, await SchedulerRelationsAsync(fixture));
        Assert.AreEqual(retained, await CaptureMainVersionElevenStateAsync(fixture));

        await fixture.StartReplicaAsync();
        HttpClient reconstructed = fixture.Client("operator-a", fixture.Origins.Count - 1);
        using HttpResponseMessage recovery = await reconstructed.GetAsync("applications/" + fixture.ApplicationA + "/metadata-operations/metadata-before-v5");
        Assert.AreEqual(HttpStatusCode.OK, recovery.StatusCode);
        ManagementMetadataResult recovered = await ManagementServiceTests.Decode<ManagementMetadataResult>(recovery);
        Assert.AreEqual(original.Operation, recovered.Operation);
        Assert.AreEqual(original.Result, recovered.Result);
        Assert.AreEqual("committed", recovered.OriginalCompletion);
    }

    [TestMethod]
    public async Task SelectedManifestMismatchRefusesReadOnlyStartupUntilExplicitApplyWithoutReplacingCatalogIdentity()
    {
        ManagementSchedulerOptions original = ManagementSchedulerPersistenceTests.Deployment([]);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1, start: false, scheduler: original);
        ManagementSchedulerOptions changed = ManagementSchedulerPersistenceTests.Deployment(
            [ManagementSchedulerPersistenceTests.Definition("managed-a", "maintenance", "new-job")]);
        var options = new ManagementServiceOptions(fixture.Options.ConnectionString, fixture.Options.CopyCursorSigningKey(),
            fixture.Options.Persistence, basePath: fixture.Options.BasePath, operationsSchema: fixture.Options.OperationsSchema,
            messagingSchema: fixture.Options.MessagingSchema, delivery: fixture.Options.Delivery,
            backend: fixture.Options.Backend, scheduler: changed);
        var services = new ServiceCollection();
        services.AddCisAdoNetDatabase("management", _ => fixture.Source, new()
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        ILocalTransactionFactory transactions = provider.GetRequiredService<ILocalTransactionFactory>();
        ManagementSchedulerCatalogState before = (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(original, CancellationToken.None)).Value!;
        await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.ValidateAsync(transactions, options, CancellationToken.None));
        Assert.AreEqual(before, (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(original, CancellationToken.None)).Value);
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_definition")}"));
        await ManagementDatabase.InstallAsync(transactions, options, CancellationToken.None);
        await ManagementDatabase.ValidateAsync(transactions, options, CancellationToken.None);
        ManagementSchedulerCatalogState after = (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(changed, CancellationToken.None)).Value!;
        Assert.AreEqual(before.CatalogId, after.CatalogId);
        Assert.AreEqual(before.Revision + 1, after.Revision);
        Assert.AreEqual(changed.ManifestDigest, after.ManifestDigest);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task VersionElevenUpgradeKeepsEachImmutableSourceWhenActiveAndDesiredTasksDiffer(bool compatibleReferencesExist)
    {
        var deployment = LegacySchedulerDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1, scheduler: deployment.Selected);
        await fixture.StopReplicasAsync();
        await Sql(fixture, VersionElevenSchedulerLayoutSql(fixture));
        LegacySchedulerReferences retained = await SeedLegacySchedulerRevisions(fixture, deployment.Provider, deployment.Job);
        if (compatibleReferencesExist)
        {
            await Sql(fixture, $"""
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ADD COLUMN trigger_application_id uuid;
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ADD COLUMN trigger_id uuid;
                UPDATE {Table(fixture, "scheduler_task_revision")} SET trigger_application_id='{retained.ApplicationId}',
                    trigger_id=CASE WHEN revision=1 THEN '{retained.ActiveTriggerId}'::uuid ELSE '{retained.DesiredTriggerId}'::uuid END;
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ALTER COLUMN trigger_application_id SET NOT NULL;
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ALTER COLUMN trigger_id SET NOT NULL;
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ALTER COLUMN trigger_revision SET NOT NULL;
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ADD CONSTRAINT legacy_compatible_task_source
                    FOREIGN KEY(trigger_application_id,trigger_id,trigger_revision)
                    REFERENCES {Table(fixture, "scheduler_trigger_revision")}(application_id,trigger_id,revision);
                CREATE INDEX scheduler_task_revision_source ON {Table(fixture, "scheduler_task_revision")}(trigger_application_id,trigger_id)
                """);
        }
        string metadata = await RetainedRows(fixture);
        string revisions = await LegacySchedulerRevisionRows(fixture);
        string ruleEngine = await RuleEngineRows(fixture);
        string constraints = await Constraints(fixture, includeRuleEngine: true);
        ManagementSchedulerCatalogState catalog = (await fixture.CreateSetupStore()
            .ReadSchedulerCatalogAsync(deployment.Selected, CancellationToken.None)).Value!;
        await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.ValidateAsync(
            fixture.Transactions, fixture.Options, CancellationToken.None));
        Assert.AreEqual(11L, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(revisions, await LegacySchedulerRevisionRows(fixture), "Readiness must not backfill a retained source.");

        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        await ManagementDatabase.ValidateAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual((long)ManagementSchema.Version, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(metadata, await RetainedRows(fixture));
        Assert.AreEqual(revisions, await LegacySchedulerRevisionRows(fixture), "Migration must preserve every old column and immutable body byte.");
        Assert.AreEqual(ruleEngine, await RuleEngineRows(fixture));
        Assert.AreEqual(constraints, await Constraints(fixture, includeRuleEngine: true));
        Assert.AreEqual(catalog, (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(deployment.Selected, CancellationToken.None)).Value);
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task_revision")} WHERE revision=1 AND trigger_application_id='{retained.ApplicationId}' AND trigger_id='{retained.ActiveTriggerId}' AND trigger_revision=1"));
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM {Table(fixture, "scheduler_task_revision")} WHERE revision=2 AND trigger_application_id='{retained.ApplicationId}' AND trigger_id='{retained.DesiredTriggerId}' AND trigger_revision=1"));
        Assert.AreEqual(3L, await Scalar(fixture, $"SELECT count(*) FROM information_schema.columns WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name='scheduler_task_revision' AND column_name IN ('trigger_application_id','trigger_id','trigger_revision') AND is_nullable='NO'"));
        string constraintName = compatibleReferencesExist ? "legacy_compatible_task_source" : "scheduler_task_revision_trigger_source";
        Assert.AreEqual(1L, await Scalar(fixture, $"SELECT count(*) FROM pg_constraint WHERE conrelid='{Table(fixture, "scheduler_task_revision")}'::regclass AND conname='{constraintName}' AND convalidated"));
        if (compatibleReferencesExist)
        {
            Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM pg_constraint WHERE conrelid='{Table(fixture, "scheduler_task_revision")}'::regclass AND conname='scheduler_task_revision_trigger_source'"));
        }
        ManagementSchedulerTask task = (await fixture.CreateSetupStore().ReadSchedulerTaskAsync(
            retained.ApplicationId, retained.TaskId, CancellationToken.None)).Value!;
        Assert.AreEqual("1", task.ActiveRevision);
        Assert.AreEqual("2", task.DesiredRevision);
        Assert.AreEqual(retained.ActiveTriggerId, task.ActiveSnapshot!.Definition.Trigger.TriggerId);
        Assert.AreEqual(retained.DesiredTriggerId, task.Definition.Trigger.TriggerId);
        await ManagementDatabase.InstallAsync(fixture.Transactions, fixture.Options, CancellationToken.None);
        Assert.AreEqual(revisions, await LegacySchedulerRevisionRows(fixture));
        Assert.AreEqual(catalog, (await fixture.CreateSetupStore().ReadSchedulerCatalogAsync(deployment.Selected, CancellationToken.None)).Value);
    }

    [TestMethod]
    [DataRow("conflictingSource")]
    [DataRow("missingRevision")]
    [DataRow("incompatibleType")]
    [DataRow("malformedSnapshot")]
    [DataRow("duplicateDefinition")]
    [DataRow("duplicateTrigger")]
    [DataRow("duplicateApplicationId")]
    [DataRow("missingRequiredSnapshotMember")]
    [DataRow("snapshotRevisionMismatch")]
    [DataRow("nonexistentSource")]
    public async Task VersionElevenUpgradeRefusesConflictingOrUnprovableSourceWithoutRewritingHistory(string fault)
    {
        var deployment = LegacySchedulerDeployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(replicas: 1, scheduler: deployment.Selected);
        await fixture.StopReplicasAsync();
        await Sql(fixture, VersionElevenSchedulerLayoutSql(fixture));
        LegacySchedulerReferences retained = await SeedLegacySchedulerRevisions(fixture, deployment.Provider, deployment.Job);
        if (fault == "missingRevision")
        {
            await Sql(fixture, $"UPDATE {Table(fixture, "scheduler_task_revision")} SET trigger_revision=NULL WHERE revision=1");
        }
        else if (fault is "conflictingSource" or "incompatibleType")
        {
            string type = fault == "incompatibleType" ? "text" : "uuid";
            await Sql(fixture, $"""
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ADD COLUMN trigger_application_id {type};
                ALTER TABLE {Table(fixture, "scheduler_task_revision")} ADD COLUMN trigger_id uuid;
                UPDATE {Table(fixture, "scheduler_task_revision")} SET trigger_application_id='{retained.ApplicationId}',
                    trigger_id='{retained.DesiredTriggerId}'
                """);
        }
        else
        {
            await using var query = fixture.Source.CreateCommand($"SELECT body FROM {Table(fixture, "scheduler_task_revision")} WHERE revision=1");
            byte[] body = (byte[])(await query.ExecuteScalarAsync())!;
            byte[] corrupt = CorruptLegacySnapshot(body, fault);
            await Sql(fixture, $"UPDATE {Table(fixture, "scheduler_task_revision")} SET body=decode('{Convert.ToHexStringLower(corrupt)}','hex') WHERE revision=1");
        }
        string metadata = await RetainedRows(fixture);
        string revisions = await AllRows(fixture, "scheduler_task_revision");
        string ruleEngine = await RuleEngineRows(fixture);
        long sourceColumns = await Scalar(fixture, $"SELECT count(*) FROM information_schema.columns WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name='scheduler_task_revision' AND column_name IN ('trigger_application_id','trigger_id')");
        await Assert.ThrowsExactlyAsync<ManagementSchemaException>(() => ManagementDatabase.InstallAsync(
            fixture.Transactions, fixture.Options, CancellationToken.None));
        Assert.AreEqual(11L, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(metadata, await RetainedRows(fixture));
        Assert.AreEqual(revisions, await AllRows(fixture, "scheduler_task_revision"));
        Assert.AreEqual(ruleEngine, await RuleEngineRows(fixture));
        Assert.AreEqual(sourceColumns, await Scalar(fixture, $"SELECT count(*) FROM information_schema.columns WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name='scheduler_task_revision' AND column_name IN ('trigger_application_id','trigger_id')"), "Failed migration must roll back its added columns as well as row effects.");
    }

    private static ManagementConfigurationOptions MainVersionElevenConfiguration()
    {
        ManagementConfigurationOptions original = Deployment();
        var definition = new RuleDefinition("migration-rules", "schema-1", "draft", RuleExecutionMode.FirstMatch,
            [new("enabled", "Enabled", RuleValueKind.Boolean, [RulePresetKind.Boolean])], []);
        var carrier = new ManagementConfigurationShape("object", false,
            [new("definitionChunks", true, new("array", false, Element: new("string", false)))]);
        ManagementConfigurationManifest manifest = original.Manifest with
        {
            Definitions = [.. original.Manifest.Definitions, new("migration.rules", "1", carrier, "{\"definitionChunks\":[]}")],
            Bindings = [.. original.Manifest.Bindings, new("managed-a", "Development", "FirstHost", "migration.rules", "1")],
            RuleEngine = [new("managed-a", "Development", "migration.rules", Encoding.UTF8.GetString(RuleDefinitionCodec.Encode(definition)))]
        };
        return new(JsonSerializer.Serialize(manifest, ManagementConfigurationOptions.Json), original.QuotaBytes);
    }

    private static string MainVersionElevenWithoutSchedulerSql(ManagementHostFixture fixture)
        => RemovePostVersionElevenSchedulerTablesSql(fixture.Options.Persistence.Schema) + $"""
            ALTER TABLE {Table(fixture, "scheduler_task")} DROP CONSTRAINT scheduler_task_active_revision;
            ALTER TABLE {Table(fixture, "scheduler_task")} DROP CONSTRAINT scheduler_task_desired_revision;
            ALTER TABLE {Table(fixture, "scheduler_trigger")} DROP CONSTRAINT scheduler_trigger_current_revision;
            {string.Join(";", SchedulerTables.Select(table => "DROP TABLE " + Table(fixture, table)))};
            ALTER TABLE {Table(fixture, "management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {Table(fixture, "management_schema_version")} SET version=11;
            ALTER TABLE {Table(fixture, "management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=11)
            """;

    private static async Task<MainVersionElevenState> CaptureMainVersionElevenStateAsync(ManagementHostFixture fixture)
        => new(await RetainedRows(fixture), await RuleEngineRows(fixture),
            await RowsInSchemaAsync(fixture, fixture.Options.OperationsSchema, "operation_journal"),
            await RowsInSchemaAsync(fixture, fixture.Options.MessagingSchema, "outbox"),
            await Constraints(fixture, includeRuleEngine: true));

    private static Task<string> RowsInSchemaAsync(ManagementHostFixture fixture, string schema, string table)
        => Text(fixture, $"SELECT COALESCE(string_agg(body,E'\\n' ORDER BY body),'') FROM (SELECT row_to_json(t)::text AS body FROM {ManagementSql.Table(schema, table)} t) rows");

    private static Task<string> SchedulerRelationsAsync(ManagementHostFixture fixture)
        => Text(fixture, $"SELECT COALESCE(string_agg(c.relname||':'||c.relkind::text,',' ORDER BY c.relname),'') FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='{fixture.Options.Persistence.Schema}' AND left(c.relname,10)='scheduler_'");

    private sealed record MainVersionElevenState(string Metadata, string RuleEngine, string Journal, string Audit, string Constraints);

    private static byte[] CorruptLegacySnapshot(byte[] body, string fault)
    {
        if (fault == "malformedSnapshot")
        {
            return Encoding.UTF8.GetBytes("{");
        }
        using JsonDocument document = JsonDocument.Parse(body);
        string text = Encoding.UTF8.GetString(body);
        JsonElement definition = document.RootElement.GetProperty("definition");
        if (fault is "duplicateDefinition" or "duplicateTrigger" or "duplicateApplicationId")
        {
            string property = fault == "duplicateDefinition" ? "definition" : fault == "duplicateTrigger" ? "trigger" : "applicationId";
            JsonElement container = fault == "duplicateDefinition" ? document.RootElement
                : fault == "duplicateTrigger" ? definition : definition.GetProperty("trigger");
            string original = "\"" + property + "\":" + container.GetProperty(property).GetRawText();
            Assert.IsTrue(text.Contains(original, StringComparison.Ordinal));
            int position = text.IndexOf(original, StringComparison.Ordinal);
            // Insert exactly one repeated member without normalizing it through a JSON object.
            return Encoding.UTF8.GetBytes(text.Insert(position, original + ","));
        }
        JsonObject snapshot = JsonNode.Parse(body)!.AsObject();
        switch (fault)
        {
            case "missingRequiredSnapshotMember":
                Assert.IsTrue(snapshot.Remove("configuredBy"));
                break;
            case "snapshotRevisionMismatch":
                snapshot["revision"] = "2";
                break;
            case "nonexistentSource":
                snapshot["definition"]!["trigger"]!["triggerId"] = Guid.NewGuid().ToString("D");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault));
        }
        return Encoding.UTF8.GetBytes(snapshot.ToJsonString());
    }

    private static (ManagementSchedulerOptions Selected, ManagementCapabilityDefinition Provider, ManagementCapabilityDefinition Job) LegacySchedulerDeployment()
    {
        var provider = new ManagementCapabilityDefinition(new("managed-a", "triggerProvider", "migration", "legacy-source", "1"),
            "Retained passive source", ["inspect"], eventContract: new("legacy.event", 1), eventShape: new("object", false, []));
        ManagementCapabilityDefinition job = ManagementSchedulerPersistenceTests.Definition("managed-a", "migration", "legacy-job");
        return (ManagementSchedulerPersistenceTests.Deployment([provider, job]), provider, job);
    }

    private static string VersionElevenSchedulerLayoutSql(ManagementHostFixture fixture)
        => RemovePostVersionElevenSchedulerTablesSql(fixture.Options.Persistence.Schema) + $"""
            ALTER TABLE {Table(fixture, "scheduler_task_revision")} DROP CONSTRAINT scheduler_task_revision_trigger_source;
            DROP INDEX {Table(fixture, "scheduler_task_revision_source")};
            ALTER TABLE {Table(fixture, "scheduler_task_revision")} DROP COLUMN trigger_application_id;
            ALTER TABLE {Table(fixture, "scheduler_task_revision")} DROP COLUMN trigger_id;
            ALTER TABLE {Table(fixture, "scheduler_task_revision")} ALTER COLUMN trigger_revision DROP NOT NULL;
            ALTER TABLE {Table(fixture, "management_schema_version")} DROP CONSTRAINT management_schema_version_version_check;
            UPDATE {Table(fixture, "management_schema_version")} SET version=11;
            ALTER TABLE {Table(fixture, "management_schema_version")} ADD CONSTRAINT management_schema_version_version_check CHECK(version=11)
            """;

    private static async Task<LegacySchedulerReferences> SeedLegacySchedulerRevisions(ManagementHostFixture fixture,
        ManagementCapabilityDefinition provider, ManagementCapabilityDefinition job)
    {
        string application = fixture.ApplicationA;
        string activeSource = Guid.NewGuid().ToString("D");
        string desiredSource = Guid.NewGuid().ToString("D");
        string task = Guid.NewGuid().ToString("D");
        var actor = new ManagementSchedulerActor("user", "migration-test", "original-operator");
        const string observed = "2026-01-02T03:04:05.0000000Z";
        var original = new ManagementSchedulerTrigger(application, activeSource, "1", "\"scheduler.trigger.1\"",
            new("Original source", provider.Key, Enabled: true), "enabled", actor, observed);
        byte[] activeTriggerBody = ManagementSchedulerWire.EncodeResponse(original);
        byte[] desiredTriggerBody = ManagementSchedulerWire.EncodeResponse(original with
        {
            TriggerId = desiredSource,
            Definition = original.Definition with
            {
                Name = "Desired source"
            }
        });
        var active = new ManagementSchedulerTaskDraft("Retained active task", new(application, activeSource), job.Key,
            new("constant", "legacy-resource"), [], new(application, "legacy.settings", "1", Guid.NewGuid().ToString("D"), "1"), Enabled: true);
        byte[] activeTaskBody = ManagementSchedulerWire.EncodeResponse(new ManagementSchedulerTaskSnapshot("1", active, actor, observed));
        byte[] desiredTaskBody = ManagementSchedulerWire.EncodeResponse(new ManagementSchedulerTaskSnapshot("2", active with
        {
            Name = "New desired task",
            Trigger = new(application, desiredSource)
        }, actor, observed));
        long bytes = activeTriggerBody.LongLength + desiredTriggerBody.LongLength + activeTaskBody.LongLength + desiredTaskBody.LongLength + 1408;
        await using ILocalTransaction owner = await fixture.Transactions.BeginAsync("management");
        await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = ManagementSql.Command(connection, transaction, $"""
                INSERT INTO {Table(fixture, "scheduler_trigger")}(application_id,trigger_id,revision,change_revision,state)
                    VALUES(@app,@active,1,1,'enabled'),(@app,@desired,1,1,'enabled');
                INSERT INTO {Table(fixture, "scheduler_trigger_revision")}(application_id,trigger_id,revision,definition_key,
                    body,identity_body,adoption_body,adoption_finalized,logical_bytes)
                    VALUES(@app,@active,1,@provider,@active_trigger,NULL,@adoption,false,@active_trigger_bytes),
                        (@app,@desired,1,@provider,@desired_trigger,NULL,@adoption,false,@desired_trigger_bytes);
                INSERT INTO {Table(fixture, "scheduler_task")}(application_id,task_id,desired_revision,active_revision,
                    change_revision,state,trigger_application_id,trigger_id,revalidation_required)
                    VALUES(@app,@task,2,1,2,'pending',@app,@desired,true);
                INSERT INTO {Table(fixture, "scheduler_task_revision")}(application_id,task_id,revision,definition_key,
                    body,identity_body,trigger_revision,validation_digest,adoption_body,adoption_finalized,logical_bytes)
                    VALUES(@app,@task,1,@job,@active_task,NULL,1,NULL,@adoption,false,@active_task_bytes),
                        (@app,@task,2,@job,@desired_task,NULL,1,NULL,@adoption,false,@desired_task_bytes);
                UPDATE {Table(fixture, "scheduler_catalog")} SET used_bytes=used_bytes+@bytes WHERE singleton=true
                """, ("app", Guid.Parse(application)), ("active", Guid.Parse(activeSource)), ("desired", Guid.Parse(desiredSource)),
                ("task", Guid.Parse(task)), ("provider", PostgreSqlManagementStore.SchedulerDefinitionPosition(provider.Key)),
                ("job", PostgreSqlManagementStore.SchedulerDefinitionPosition(job.Key)), ("active_trigger", activeTriggerBody),
                ("desired_trigger", desiredTriggerBody), ("active_task", activeTaskBody), ("desired_task", desiredTaskBody),
                ("adoption", Encoding.UTF8.GetBytes("[]")), ("active_trigger_bytes", activeTriggerBody.LongLength + 256),
                ("desired_trigger_bytes", desiredTriggerBody.LongLength + 256), ("active_task_bytes", activeTaskBody.LongLength + 256),
                ("desired_task_bytes", desiredTaskBody.LongLength + 256), ("bytes", bytes));
            await command.ExecuteNonQueryAsync(token);
            return true;
        }, CancellationToken.None);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return new(application, task, activeSource, desiredSource);
    }

    private static Task<string> LegacySchedulerRevisionRows(ManagementHostFixture fixture)
        => Text(fixture, $"""
            SELECT COALESCE(string_agg(row_to_json(r)::text,E'\n' ORDER BY application_id,task_id,revision),'') FROM (
                SELECT application_id,task_id,revision,definition_key,body,identity_body,trigger_revision,validation_digest,
                    adoption_body,adoption_finalized,logical_bytes FROM {Table(fixture, "scheduler_task_revision")}) r
            """);

    private static Task<string> AllRows(ManagementHostFixture fixture, string table)
        => Text(fixture, $"SELECT COALESCE(string_agg(body,E'\\n' ORDER BY body),'') FROM (SELECT row_to_json(t)::text AS body FROM {Table(fixture, table)} t) rows");

    private static async Task<string> RuleEngineRows(ManagementHostFixture fixture)
    {
        var rows = new List<string>();
        foreach (string table in RuleEngineTables.Order(StringComparer.Ordinal))
        {
            rows.Add(table + ":" + await AllRows(fixture, table));
        }
        return string.Join("\n", rows);
    }

    private sealed record LegacySchedulerReferences(string ApplicationId, string TaskId, string ActiveTriggerId, string DesiredTriggerId);

    private static async Task AssertVersionFourLayout(ManagementHostFixture fixture)
    {
        Assert.AreEqual(4L, await Scalar(fixture, $"SELECT version::bigint FROM {Table(fixture, "management_schema_version")}"));
        Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM information_schema.tables WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name LIKE 'rule_engine_%'"));
        foreach (string table in SchedulerTables)
        {
            Assert.AreEqual(0L, await Scalar(fixture, $"SELECT count(*) FROM information_schema.tables WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name='{table}'"), table);
        }
        foreach ((string table, string columns) in VersionFourColumns)
        {
            Assert.AreEqual(columns, await Text(fixture, $"SELECT string_agg(column_name,',' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema='{fixture.Options.Persistence.Schema}' AND table_name='{table}'"), table);
        }
    }

    private static async Task<string> RetainedRows(ManagementHostFixture fixture)
    {
        var values = new List<string>();
        foreach (string table in VersionFourColumns.Keys.Where(table => table != "management_schema_version").Order(StringComparer.Ordinal))
        {
            values.Add(table + ":" + await Text(fixture, $"SELECT COALESCE(string_agg(body,E'\\n' ORDER BY body),'') FROM (SELECT row_to_json(t)::text AS body FROM {Table(fixture, table)} t) rows"));
        }
        return string.Join("\n", values);
    }

    private static Task<string> Constraints(ManagementHostFixture fixture, bool includeRuleEngine = false)
        => Text(fixture, $"SELECT string_agg(t.relname||':'||c.conname||':'||pg_get_constraintdef(c.oid),E'\\n' ORDER BY t.relname,c.conname) FROM pg_constraint c JOIN pg_class t ON t.oid=c.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE n.nspname='{fixture.Options.Persistence.Schema}' AND t.relname NOT LIKE 'scheduler_%' "
            + (includeRuleEngine ? "" : "AND t.relname NOT LIKE 'rule_engine_%' ")
            + "AND c.conname<>'management_schema_version_version_check'");

    internal static string RemoveLaterDependenciesForLegacyLayoutSql(string schema)
    {
        string table(string name) => ManagementSql.Table(schema, name);
        // These are exact fixture-owned structures, never a production cleanup or CASCADE.
        return RemovePostVersionElevenSchedulerTablesSql(schema)
            + string.Join(";", RuleEngineTables.Select(name => "DROP TABLE " + table(name))) + $"""
            ; ALTER TABLE {table("scheduler_task")} DROP CONSTRAINT scheduler_task_active_revision;
            ALTER TABLE {table("scheduler_task")} DROP CONSTRAINT scheduler_task_desired_revision;
            ALTER TABLE {table("scheduler_trigger")} DROP CONSTRAINT scheduler_trigger_current_revision;
            """;
    }

    private static string RemovePostVersionElevenSchedulerTablesSql(string schema)
    {
        string table(string name) => ManagementSql.Table(schema, name);
        return $"""
            DROP TABLE {table("scheduler_calendar")};
            DROP TABLE {table("scheduler_attempt")};
            DROP TABLE {table("scheduler_manual_event")};
            DROP TABLE {table("scheduler_run")};
            DROP TABLE {table("scheduler_event")};
            DROP TABLE {table("scheduler_daily_aggregate")};
            """;
    }

    private static async Task<HttpResponseMessage> Replace(HttpClient actor, string application, string etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "applications/" + application + "/metadata");
        request.Headers.Add("Idempotency-Key", "metadata-before-v5");
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.Content = new ByteArrayContent(ManagementWire.EncodeRequest(new ManagementMetadataCommand(1, "Before scheduler upgrade")));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await actor.SendAsync(request);
    }

    private static string Table(ManagementHostFixture fixture, string table) => $"\"{fixture.Options.Persistence.Schema}\".\"{table}\"";

    private static async Task Sql(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> Text(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> Scalar(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
