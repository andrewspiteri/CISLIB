using System.Text.Json;
using System.Security.Cryptography;
using CIS.Management;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Security;
using CIS.Management.Service.Scheduler;
using CIS.Security;
using CIS.Tests.IntegrationTests.Operations;
using Npgsql;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementPortalHostTests
{
    internal const string SchedulerWorkloadA = "aaaaaaaa-1111-4111-8111-111111111111";
    internal const string SchedulerWorkloadB = "bbbbbbbb-1111-4111-8111-111111111111";
    private const string SchedulerClientA = "aaaaaaaa-2222-4222-8222-222222222222";
    private const string SchedulerClientB = "bbbbbbbb-2222-4222-8222-222222222222";
    private const string SchedulerRole = "management.scheduler.fixture";

    internal static IReadOnlyList<SecurityIdentityMapping> PortalSchedulerWorkloadMappings(string issuer)
        => [new(new(issuer, SchedulerWorkloadA), "managed-a", "Development", clientApplicationId: SchedulerClientA),
            new(new(issuer, SchedulerWorkloadB), "managed-b", "Development", clientApplicationId: SchedulerClientB)];

    internal static IReadOnlyList<ManagementSchedulerWorkloadBinding> PortalSchedulerBindings(string issuer)
        => [new("managed-a", "Development", new("managed-a", "Development", issuer, SchedulerWorkloadA, "scheduler-entra-a", "app-default")),
            new("managed-b", "Development", new("managed-b", "Development", issuer, SchedulerWorkloadB, "scheduler-entra-b", "app-default"))];

    private static string PortalSchedulerWorkloadToken(RSA signing, string issuer, bool source = false)
        => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object>
            {
                ["tid"] = Tenant,
                ["oid"] = source ? SchedulerWorkloadB : SchedulerWorkloadA,
                ["azp"] = source ? SchedulerClientB : SchedulerClientA,
                ["sub"] = "scheduler-workload",
                ["ver"] = "2.0",
                ["idtyp"] = "app",
                ["roles"] = new[] { SchedulerRole }
            },
            IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new(new RsaSecurityKey(signing) { KeyId = "rm09-portal-owned-key" }, SecurityAlgorithms.RsaSha256)
        });

    private static IReadOnlyList<CapabilityGrant> PortalSchedulerWorkloadGrants(string issuer)
    {
        var grants = new List<CapabilityGrant>();
        foreach (string subject in new[] { SchedulerWorkloadA, SchedulerWorkloadB })
        {
            grants.Add(new(ManagementHostFixture.Profile, "management.registrations.write", EnvironmentOptions.ApplicationName,
                EnvironmentOptions.EnvironmentName, subject: new(issuer, subject), requiredProviderRole: SchedulerRole));
        }
        foreach (string capability in new[] { SchedulerAuthority.WorkerAdmit, SchedulerAuthority.WorkerReport, SchedulerAuthority.WorkerReconcile })
        {
            grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                subject: new(issuer, SchedulerWorkloadA), requiredProviderRole: SchedulerRole,
                resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.RunResource));
        }
        grants.Add(new(ManagementHostFixture.Profile, SchedulerAuthority.EventSubmit, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(issuer, SchedulerWorkloadB), requiredProviderRole: SchedulerRole,
            resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: SchedulerAuthority.TriggerResource));
        return grants;
    }

    private static IReadOnlyList<CapabilityGrant> PortalSchedulerHistorySeedGrants(string issuer, string applicationB)
    {
        var grants = new List<CapabilityGrant> { ReadGrant(issuer, OperatorA, applicationB) };
        foreach (string capability in SchedulerAuthority.Capabilities)
        {
            foreach (string type in new[] { SchedulerAuthority.TriggerResource, SchedulerAuthority.TaskResource, SchedulerAuthority.RunResource, SchedulerAuthority.JobResource })
            {
                grants.Add(ResourceGrant(issuer, OperatorA, capability, type, null));
            }
        }
        foreach (string capability in ManagementConfigurationCapabilities.All)
        {
            foreach (string type in new[] { ManagementConfigurationCapabilities.CatalogResource, ManagementConfigurationCapabilities.SourceResource,
                ManagementConfigurationCapabilities.BindingResource, ManagementConfigurationCapabilities.ReleaseResource })
            {
                grants.Add(ResourceGrant(issuer, OperatorA, capability, type, null));
            }
        }
        return grants;
    }
    [TestMethod]
    public async Task ActualSchedulerHistoryPreservesOriginalAndResolverFactsIndependentPagesAndCapturedContentPermissions()
        => await RunFixtureAsync(browser: true, schedulerHistory: true);

    private static IReadOnlyList<CapabilityGrant> PortalSchedulerEditorGrants(string issuer, params string[] applicationIds)
    {
        var grants = new List<CapabilityGrant>();
        // Generic application API hints use the application resource. The actual
        // create/preview below independently requires its Scheduler object grants.
        foreach (string applicationId in applicationIds.Distinct(StringComparer.Ordinal))
        {
            grants.Add(MetadataGrant(issuer, OperatorA, applicationId, SchedulerAuthority.DefinitionsRead));
            foreach (string capability in new[] { SchedulerAuthority.TaskWrite, SchedulerAuthority.TriggerWrite,
                SchedulerAuthority.OperationsRead, SchedulerAuthority.Preview })
            {
                grants.Add(MetadataGrant(issuer, OperatorA, applicationId, capability));
            }
        }

        foreach (string capability in new[] { SchedulerAuthority.TriggerRead, SchedulerAuthority.TriggerWrite, SchedulerAuthority.TaskRead,
            SchedulerAuthority.TaskWrite, SchedulerAuthority.Preview, SchedulerAuthority.OperationsRead, SchedulerAuthority.ManualRun,
            SchedulerAuthority.RunRead, SchedulerAuthority.RunCancel })
        {
            foreach (string type in new[] { SchedulerAuthority.TriggerResource, SchedulerAuthority.TaskResource, SchedulerAuthority.RunResource })
            {
                grants.Add(new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                    subject: new(issuer, OperatorA), resourceSelection: CapabilityResourceSelection.AllOfType, resourceType: type));
            }
        }
        return grants;
    }

    private static IReadOnlyList<CapabilityGrant> PortalSchedulerHistoryGrants(string issuer, string applicationId,
        ManagementSchedulerAdmissionTests.PortalHistorySeed seed)
    {
        var grants = new List<CapabilityGrant> { MetadataGrant(issuer, OperatorA, applicationId, SchedulerAuthority.DefinitionsRead) };
        foreach (string task in new[] { seed.TaskId, seed.PrivateTaskId })
        {
            foreach (string capability in new[] { SchedulerAuthority.TaskRead, SchedulerAuthority.RunRead })
            {
                grants.Add(ResourceGrant(issuer, OperatorA, capability, SchedulerAuthority.TaskResource, SchedulerAuthority.Resource(applicationId, task)));
            }
        }
        foreach (string capability in new[] { SchedulerAuthority.RunCapturedRead, SchedulerAuthority.RunCancel, SchedulerAuthority.OperationsRead })
        {
            grants.Add(ResourceGrant(issuer, OperatorA, capability, SchedulerAuthority.TaskResource, SchedulerAuthority.Resource(applicationId, seed.TaskId)));
        }
        grants.Add(ResourceGrant(issuer, OperatorA, SchedulerAuthority.RunRead, SchedulerAuthority.JobResource,
            SchedulerAuthority.JobResourceId(applicationId, seed.Job.ExecutionScope, seed.Job.DefinitionId)));
        foreach (string capability in new[] { SchedulerAuthority.EventRead, SchedulerAuthority.RunRead })
        {
            grants.Add(ResourceGrant(issuer, OperatorA, capability, SchedulerAuthority.TriggerResource,
                SchedulerAuthority.Resource(seed.TriggerApplicationId, seed.TriggerId)));
        }
        return grants;
    }

    private static async Task VerifyPortalSchedulerHistoryAsync(ManagementHostFixture fixture, PostgresOperationFixture business,
        ManagementSchedulerAdmissionTests.PortalHistorySeed seed, JsonElement proof)
    {
        Assert.IsTrue(proof.GetProperty("originalAndResolverSeparated").GetBoolean());
        Assert.IsTrue(proof.GetProperty("independentPaging").GetBoolean());
        Assert.IsTrue(proof.GetProperty("capturedContentDenied").GetBoolean());
        Assert.AreEqual(seed.MainRunId, proof.GetProperty("mainRunId").GetString());
        await using NpgsqlCommand counts = fixture.Source.CreateCommand($"SELECT (SELECT count(*) FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run),(SELECT count(*) FROM \"{fixture.Options.Persistence.Schema}\".scheduler_attempt),(SELECT count(*) FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run_capsule)");
        await using NpgsqlDataReader rows = await counts.ExecuteReaderAsync();
        Assert.IsTrue(await rows.ReadAsync());
        Assert.AreEqual(26L, rows.GetInt64(0));
        Assert.AreEqual(14L, rows.GetInt64(1));
        Assert.AreEqual(26L, rows.GetInt64(2));
        await using var observer = await business.Source.OpenConnectionAsync();
        Assert.AreEqual(new OperationTableCounts(1, 1, 1), await business.CountsAsync(observer));
        // Reported A/B build labels in this component fixture are observations. The
        // actual original SQL/typed lookup above is not a worker/process A/B execution claim.
    }
}
