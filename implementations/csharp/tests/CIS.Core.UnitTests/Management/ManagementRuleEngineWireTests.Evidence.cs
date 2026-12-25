using System.Text.Json.Nodes;
using CIS.Management;
using CIS.RuleEngine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementRuleEngineWireTests
{
    private const string CompletionId = "2daf99d7-ccb6-4d46-ad16-cc734a047392";
    private const string StartId = "7e38712e-abb6-482f-a133-46f2da143eab";
    private const string Definition = $$$"""
        {"rulesetId":"pricing","schemaRevision":"r1","version":"{{{Version}}}","mode":"allMatching",
         "columns":[{"id":"amount","displayName":"Amount","inputKind":"decimal","allowedPresetKinds":["decimal"]}],
         "rows":[{"ruleId":"standard","ordinal":0,"state":"enabled","weight":"1",
          "conditions":[{"columnId":"amount","presetKind":"decimal","operator":"greaterThan",
          "preset":{"kind":"decimal","value":"1"}}]},
          {"ruleId":"preferred","ordinal":1,"state":"enabled","weight":"2",
          "conditions":[{"columnId":"amount","presetKind":"decimal","operator":"greaterThan",
          "preset":{"kind":"decimal","value":"20"}}]}]}
        """;

    private static string AuditEvidence(bool complete, Action<JsonObject, JsonObject>? change = null)
    {
        var summary = Summary();
        var facts = new JsonObject
        {
            ["executionId"] = Execution,
            ["authorityId"] = App,
            ["applicationId"] = App,
            ["application"] = summary.ProducerApplication,
            ["environment"] = summary.Environment,
            ["instanceId"] = Instance,
            ["registrationId"] = summary.RegistrationId,
            ["applicationBuild"] = summary.ApplicationBuild,
            ["engineContractVersion"] = RuleEngineAuditEvents.Version,
            ["rulesetId"] = summary.RulesetId,
            ["schemaRevision"] = summary.SchemaRevision,
            ["version"] = Version,
            ["startedAtUtc"] = At,
            ["correlationId"] = "run.1"
        };

        var audit = new JsonObject
        {
            ["auditVersion"] = 1,
            ["auditId"] = complete ? CompletionId : StartId,
            ["eventType"] = complete ? RuleEngineAuditEvents.ExecutionCompleted : RuleEngineAuditEvents.ExecutionStarted,
            ["eventVersion"] = RuleEngineAuditEvents.Version,
            ["category"] = "business",
            ["occurredAtUtc"] = complete ? Next : At,
            ["recordedAtUtc"] = Next,
            ["domainEventId"] = Execution + (complete ? ":complete" : ":start"),
            ["producer"] = new JsonObject
            {
                ["application"] = summary.ProducerApplication,
                ["environment"] = summary.Environment,
                ["instance"] = new JsonObject { ["kind"] = "reported", ["reportedIdentifier"] = Instance }
            },
            ["actor"] = new JsonObject { ["kind"] = "unknown" },
            ["outcome"] = complete ? "succeeded" : "accepted",
            ["correlationId"] = "run.1",
            ["details"] = facts
        };
        if (complete)
        {
            audit["causationAuditId"] = StartId;
            facts["status"] = "Completed";
            facts["finishedAtUtc"] = Next;
            facts["rows"] = new JsonArray(new JsonObject(), new JsonObject());
            facts["selectedRowIndices"] = new JsonArray();
        }
        else
        {
            facts["inputs"] = new JsonArray();
        }

        change?.Invoke(audit, facts);
        return audit.ToJsonString();
    }

    [TestMethod]
    public void StartEvidenceMustIdentifyTheExactProducerExecutionAndSelectedVersion()
    {
        var detail = new ManagementRuleExecutionDetail(Summary(), Definition, AuditEvidence(false), AuditEvidence(true));
        Assert.AreEqual(detail, RoundTrip(detail));
        Reject(detail with
        {
            StartAuditJson = null
        });
        Reject(detail with
        {
            CompletionAuditJson = null
        });
        Reject(detail with
        {
            StartAuditJson = "{}"
        });

        foreach (var field in new[] { "authorityId", "executionId", "applicationId", "application", "environment",
            "instanceId", "registrationId", "applicationBuild", "rulesetId", "schemaRevision", "version", "startedAtUtc",
            "correlationId", "engineContractVersion", "inputs" })
        {
            Reject(detail with
            {
                StartAuditJson = AuditEvidence(false, (_, facts) => facts[field] = "different")
            });
        }

        foreach (Action<JsonObject, JsonObject> change in new Action<JsonObject, JsonObject>[]
        {
            (audit, _) => audit["eventType"] = RuleEngineAuditEvents.ExecutionCompleted,
            (audit, _) => audit["eventVersion"] = 2,
            (audit, _) => audit["domainEventId"] = Execution + ":complete",
            (audit, _) => audit["producer"]!["application"] = "other",
            (audit, _) => audit["producer"]!["environment"] = "test",
            (audit, _) => audit["producer"]!.AsObject().Remove("instance"),
            (audit, _) => audit["producer"]!["instance"]!["reportedIdentifier"] = App,
            (audit, _) => audit["causationAuditId"] = CompletionId,
            (audit, _) => audit["occurredAtUtc"] = Next,
            (audit, _) => audit["outcome"] = "failed",
            (_, facts) => facts.Remove("inputs"),
            (_, facts) => facts.Remove("version"),
            (_, facts) => facts["version"] = 2,
            (_, facts) => facts.Remove("engineContractVersion"),
            (_, facts) => facts["engineContractVersion"] = 1.5,
            (_, facts) => facts["engineContractVersion"] = 2,
            (_, facts) => facts["startedAtUtc"] = "2026-12-01T05:05:06+01:00"
        })
        {
            Reject(detail with
            {
                StartAuditJson = AuditEvidence(false, change)
            });
        }
    }

    [TestMethod]
    public void CompletionBindsCausationAndUniqueInRangeSelectionsToTheOriginalReport()
    {
        var summary = Summary() with
        {
            ReturnedMatchCount = 2
        };
        var detail = new ManagementRuleExecutionDetail(summary, Definition, AuditEvidence(false),
            AuditEvidence(true, (_, facts) => facts["selectedRowIndices"] = new JsonArray(0, 1)));
        Assert.AreEqual(detail, RoundTrip(detail));

        foreach (var indices in new[] { "[1]", "[0,1,2]", "[0,0]", "[-1,0]", "[0,2]", "[0,1.2]", "[0,\"1\"]", "{}" })
        {
            Reject(detail with
            {
                CompletionAuditJson = AuditEvidence(true, (_, facts) => facts["selectedRowIndices"] = JsonNode.Parse(indices))
            });
        }

        var original = detail with
        {
            Execution = Summary(),
            CompletionAuditJson = AuditEvidence(true)
        };
        foreach (Action<JsonObject, JsonObject> change in new Action<JsonObject, JsonObject>[]
        {
            (audit, _) => audit["causationAuditId"] = Version,
            (audit, _) => audit["auditId"] = StartId,
            (_, facts) => facts["authorityId"] = Instance,
            (audit, facts) =>
            {
                audit["correlationId"] = "run.2";
                facts["correlationId"] = "run.2";
            },
            (audit, _) => audit["outcome"] = "failed",
            (_, facts) => facts["status"] = "Failed",
            (_, facts) => facts["status"] = "Pending",
            (_, facts) => facts["finishedAtUtc"] = At,
            (_, facts) => facts.Remove("rows"),
            (_, facts) => facts["rows"] = new JsonObject(),
            (_, facts) => facts["rows"] = new JsonArray(),
            (_, facts) => facts.Remove("selectedRowIndices")
        })
        {
            Reject(original with
            {
                CompletionAuditJson = AuditEvidence(true, change)
            });
        }

        foreach (var (status, outcome) in new[] { ("Cancelled", "canceled"), ("Failed", "failed") })
        {
            var terminal = original with
            {
                Execution = Summary() with
                {
                    Status = status,
                    ReturnedMatchCount = null
                },
                CompletionAuditJson = AuditEvidence(true, (audit, facts) =>
                {
                    facts["status"] = status;
                    audit["outcome"] = outcome;
                })
            };
            Assert.AreEqual(terminal, RoundTrip(terminal));
            Reject(terminal with
            {
                CompletionAuditJson = AuditEvidence(true, (audit, facts) =>
                {
                    facts["status"] = status;
                    audit["outcome"] = outcome;
                    facts["selectedRowIndices"] = new JsonArray(1);
                })
            });
        }
    }

    [TestMethod]
    public void DeploymentVersionsRequireTheirOwnDesiredOrReportedConfigurationEvidence()
    {
        var applied = new ManagementConfigurationAppliedVersion(Version, "2", "7");
        var desired = new ManagementConfigurationVersion(Version, "2");
        var status = new ManagementConfigurationStatusEntry("pricing", "1", "HotReload", "Applied", true, desired, applied, applied);
        var configuration = new ManagementConfigurationAdoptionEntry(App, "prod", "pricing", "1", "fresh", "fresh", "applied",
            RegistrationId: Instance, Desired: desired, Reported: status, ObservedAtUtc: At, ReceivedAtUtc: Next);
        var item = new ManagementRuleDeploymentInstance("pricing", configuration, Version, Version, Version, Version);
        var absent = new ManagementRuleDeploymentInstance("pricing", new(App, "prod", "pricing", "1", "noInstances", "noInstances", "noInstances"));

        static ManagementPage<ManagementRuleDeploymentInstance> Page(params ManagementRuleDeploymentInstance[] rows) => new(rows);
        RoundTrip(Page(item));
        RoundTrip(Page(absent));
        Reject(Page(item, absent with
        {
            RulesetId = "other"
        }));
        Reject(Page(item, absent with
        {
            Configuration = absent.Configuration with
            {
                SchemaVersion = "2"
            }
        }));
        foreach (var invalid in new[]
        {
            item with { RequestedVersion = "" }, item with { ReportedDesiredVersion = "" },
            item with { AppliedVersion = "" }, item with { LastSuccessfulVersion = "" },
            absent with { RequestedVersion = Version }, absent with { ReportedDesiredVersion = Version },
            absent with { AppliedVersion = Version }, absent with { LastSuccessfulVersion = Version },
            absent with { RulesetId = "" }, absent with { Configuration = null! }
        })
        {
            Reject(Page(invalid));
        }
    }
}
