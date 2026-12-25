using System.Text.Json;
using CIS.Management;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Wire = CIS.Management.ManagementRuleEngineWire;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed partial class ManagementRuleEngineWireTests
{
    private const string App = "b69a6004-a9cc-4317-b9ed-57577d0af111";
    private const string Version = "4ec52cf1-b7ec-410d-8bc0-9c269655aaaa";
    private const string Instance = "5ca447cc-3834-4328-9471-59c12c6dabcd";
    private const string Execution = "04fa6307-7046-44f2-9dc8-194936690944";
    private const string At = "2026-12-01T04:05:06.0000000Z";
    private const string Next = "2026-12-01T04:05:06.0000001Z";
    private const string Tag = "\"exact-v4\"";
    private const string Maximum = "9223372036854775807";
    private static readonly ManagementOperationReference Save = new(Wire.SaveOperationName, App, "save.4");
    private static readonly ManagementOperationReference Deploy = new(Wire.DeploymentOperationName, App, "deploy.4");
    private static readonly ManagementOperationReference Reset = new(Wire.CounterResetOperationName, App, "reset.4");

    private static T RoundTrip<T>(T value) where T : class
    {
        byte[] bytes = Wire.EncodeResponse(value);
        var decoded = Wire.DecodeResponse<T>(bytes);
        Assert.IsNotNull(decoded);
        CollectionAssert.AreEqual(bytes, Wire.EncodeResponse(decoded));
        return decoded;
    }

    private static void Reject<T>(T value) where T : class
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
        Assert.IsNull(Wire.DecodeResponse<T>(bytes), $"Accepted {JsonSerializer.Serialize(value)}");
        Assert.Throws<ArgumentException>(() => Wire.EncodeResponse(value));
    }

    [TestMethod]
    public void RecoveryKeepsOriginalDecisionSeparateFromReadCompletion()
    {
        var decision = new ManagementRuleVersionDecision(Version, "r1", Tag, At);
        var result = new ManagementRuleVersionSaveResult(App, "prod", "pricing", Save, "found", "committed", decision);
        var attempt = new ManagementTransactionFacts("notCommitted", false, ["cleanup.failed"]);
        foreach (string source in new[] { "prepared", "replayed", "found" })
        {
            var recovered = RoundTrip(result with
            {
                ResultSource = source,
                AttemptCompletion = attempt
            });
            Assert.AreEqual(decision, recovered.Result);
            Assert.AreEqual("notCommitted", recovered.AttemptCompletion!.Outcome);
            Assert.AreEqual("committed", recovered.OriginalCompletion);
            Reject(result with
            {
                ResultSource = source,
                Result = null
            });
        }

        var rejection = new ManagementOperationRejection("rule.stale", "Version changed.");
        Assert.AreEqual(rejection, RoundTrip(result with
        {
            Result = null,
            Rejection = rejection
        }).Rejection);
        Reject(result with
        {
            Rejection = rejection
        });
        Reject(result with
        {
            OriginalCompletion = "unknown"
        });
        Reject(result with
        {
            OriginalCompletion = "notCommitted"
        });
        Reject(result with
        {
            OriginalCompletion = ""
        });
        Reject(result with
        {
            ResultSource = ""
        });
        Reject(result with
        {
            ResultSource = "future",
            Result = null
        });
        Reject(result with
        {
            Result = decision with
            {
                EditETag = "W/" + Tag
            }
        });
        Reject(result with
        {
            AttemptCompletion = attempt with
            {
                Outcome = ""
            }
        });
        Reject(result with
        {
            AttemptCompletion = attempt with
            {
                CleanupCodes = ["bad code"]
            }
        });
        Reject(result with
        {
            AttemptCompletion = attempt with
            {
                CleanupCodes = Enumerable.Repeat("failed", 17).ToArray()
            }
        });
        RoundTrip(result with
        {
            AttemptCompletion = attempt with
            {
                CleanupCodes = Enumerable.Repeat("a.b_c-d", 16).ToArray()
            }
        });
        RoundTrip(result with
        {
            AttemptCompletion = attempt with
            {
                CleanupCodes = null
            }
        });
        RoundTrip(result with
        {
            ResultSource = "future",
            OriginalCompletion = "unknown",
            Result = null
        });

        Reject(result with
        {
            Operation = Deploy
        });
        Reject(result with
        {
            Operation = null!
        });
        Reject(result with
        {
            Operation = Save with
            {
                Name = "unregistered"
            }
        });
        Reject(result with
        {
            Operation = Save with
            {
                Scope = new string('a', 257)
            }
        });
        Reject(result with
        {
            Operation = Save with
            {
                Key = ".."
            }
        });
    }

    [TestMethod]
    public void ProblemDetailsAttachAtMostOneExactOriginal()
    {
        var problem = new ManagementRuleEngineProblem("urn:cis:rejected", "Rejected", 400, "rule.error-1_a");
        var save = new ManagementRuleVersionSaveResult(App, "prod", "pricing", Save, "replayed", "committed",
            Rejection: new("rule.stale", "Version changed."));
        var deployment = new ManagementRuleDeploymentOperationResult(App, "prod", "pricing", Deploy, "found", "committed",
            Rejection: save.Rejection);
        var reset = new ManagementRuleCounterResetOperationResult(App, "prod", "pricing", Reset, "found", "committed",
            Rejection: save.Rejection);
        RoundTrip(problem);
        RoundTrip(problem with
        {
            Status = 599,
            Detail = "",
            CorrelationId = "r1"
        });
        RoundTrip(problem with
        {
            Operation = Save,
            Result = save
        });
        RoundTrip(problem with
        {
            Operation = Deploy,
            DeploymentResult = deployment
        });
        RoundTrip(problem with
        {
            Operation = Reset,
            CounterResetResult = reset
        });
        Reject(problem with
        {
            Operation = Save,
            Result = save,
            CounterResetResult = reset
        });
        Reject(problem with
        {
            Operation = Deploy,
            Result = save
        });
        Reject(problem with
        {
            Operation = Save,
            DeploymentResult = deployment
        });
        Reject(problem with
        {
            CounterResetResult = reset
        });

        Reject(problem with
        {
            Type = ""
        });
        Reject(problem with
        {
            Type = "relative"
        });
        Reject(problem with
        {
            Title = new string('a', 257)
        });
        Reject(problem with
        {
            Status = 399
        });
        Reject(problem with
        {
            Status = 600
        });
        Reject(problem with
        {
            Code = ""
        });
        Reject(problem with
        {
            Code = new string('a', 129)
        });
        Reject(problem with
        {
            Code = "error/"
        });
        Reject(problem with
        {
            Detail = new string('d', 1025)
        });
        Reject(problem with
        {
            CorrelationId = new string('c', 129)
        });
    }

    [TestMethod]
    public void AssignmentRequiresExactVersionReleaseAndPositiveGeneration()
    {
        var selected = new ManagementRuleDeploymentSelection(Version, "r1", Instance, Maximum);
        var assignment = new ManagementRuleDeployment(App, "prod", "pricing", Tag, selected) { RequestedAtUtc = At };
        RoundTrip(assignment);
        RoundTrip(assignment with
        {
            Desired = null,
            RequestedAtUtc = null
        });
        Reject(assignment with
        {
            Desired = null
        });
        Reject(assignment with
        {
            AssignmentETag = "*"
        });
        Reject(assignment with
        {
            RequestedAtUtc = "2026-12-01T04:05:06Z"
        });
        Reject(assignment with
        {
            Desired = selected with
            {
                Generation = "0"
            }
        });
        Reject(assignment with
        {
            Desired = selected with
            {
                ReleaseId = Instance.ToUpperInvariant()
            }
        });
        Reject(assignment with
        {
            Desired = selected with
            {
                Version = "bad-id"
            }
        });
        Reject(assignment with
        {
            Desired = selected with
            {
                SchemaRevision = ""
            }
        });

        var decision = new ManagementRuleDeploymentDecision("deploy", Tag, At, selected);
        var result = new ManagementRuleDeploymentOperationResult(App, "prod", "pricing", Deploy, "found", "committed", decision);
        RoundTrip(result);
        RoundTrip(result with
        {
            Result = decision with
            {
                Intent = "rollback"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                Intent = "rewrite"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                RequestedAtUtc = "yesterday"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                AssignmentETag = "bad"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                Desired = null!
            }
        });
    }

    [TestMethod]
    public void ExecutionFiltersUseExactIdentitiesAndInclusiveUtcBounds()
    {
        var row = Summary();
        var exact = new ManagementRuleExecutionQuery(Execution, Version, Instance, "Completed", At, At);
        Wire.ValidateExecutionQuery(exact);
        Assert.IsTrue(Wire.MatchesExecutionQuery(row, exact));
        Assert.IsTrue(Wire.MatchesExecutionQuery(row, null));
        Assert.IsTrue(Wire.MatchesExecutionQuery(row, new()));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row, exact with
        {
            ExecutionId = Version
        }));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row, exact with
        {
            Version = App
        }));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row, exact with
        {
            InstanceId = App
        }));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row, exact with
        {
            Status = "Incomplete"
        }));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row, new(StartedFromUtc: Next)));
        Assert.IsFalse(Wire.MatchesExecutionQuery(row with
        {
            StartedAtUtc = Next
        }, new(StartedThroughUtc: At)));

        foreach (var invalid in new[]
        {
            exact with { ExecutionId = "" }, exact with { Version = "" }, exact with { InstanceId = "" },
            exact with { Status = "Pending" }, exact with { StartedFromUtc = "invalid" },
            exact with { StartedThroughUtc = "invalid" }, exact with { StartedFromUtc = Next }
        })
        {
            Assert.Throws<ArgumentException>(() => Wire.ValidateExecutionQuery(invalid));
        }
    }

    private static ManagementRuleExecutionSummary Summary() =>
        new(App, "prod", "pricing", Execution, Version, "r1", "store", Instance, App, "2026.1", At,
            "Completed", true, true, Next)
        {
            ReturnedMatchCount = 0
        };

    [TestMethod]
    public void IncompleteExecutionsAndTerminalEvidenceStayDistinct()
    {
        static ManagementPage<ManagementRuleExecutionSummary> Page(ManagementRuleExecutionSummary summary) => new([summary]);
        var row = Summary();
        var start = row with
        {
            CompletionReceived = false,
            Status = "Incomplete",
            FinishedAtUtc = null,
            ReturnedMatchCount = null
        };
        RoundTrip(Page(row));
        RoundTrip(Page(start));
        RoundTrip(Page(row with
        {
            StartReceived = false,
            Status = "Incomplete",
            ReturnedMatchCount = null
        }));
        foreach (string terminal in new[] { "Failed", "Cancelled" })
        {
            RoundTrip(Page(row with
            {
                Status = terminal,
                ReturnedMatchCount = null
            }));
            Reject(Page(row with
            {
                Status = terminal
            }));
        }

        foreach (var invalid in new[]
        {
            row with { ExecutionId = "" }, row with { Version = "" }, row with { SchemaRevision = "" },
            row with { ProducerApplication = "" }, row with { InstanceId = "" }, row with { RegistrationId = "" },
            row with { ApplicationBuild = "" }, row with { StartedAtUtc = "invalid" }, row with { Status = "pending" },
            row with { Status = "Incomplete" }, row with { StartReceived = false }, row with { FinishedAtUtc = null },
            row with { ReturnedMatchCount = -1 }, row with { ReturnedMatchCount = int.MaxValue },
            start with { FinishedAtUtc = Next }, start with { StartReceived = false }, start with { ReturnedMatchCount = 0 }
        })
        {
            Reject(Page(invalid));
        }
    }

    [TestMethod]
    public void VersionPagesCheckTheWholeScopeCursorAndByteBound()
    {
        var item = new ManagementRuleVersionSummary(App, "prod", "pricing", Version, "r1", At);
        static ManagementPage<ManagementRuleVersionSummary> Page(params ManagementRuleVersionSummary[] versions) => new(versions);
        RoundTrip(Page());
        RoundTrip(Page(item, item with
        {
            Version = Execution,
            VersionNote = new string('é', 512)
        }));
        Reject(Page(item) with
        {
            NextCursor = "not valid"
        });
        Reject(Page(item) with
        {
            Items = null!
        });
        Reject(Page(item, item));
        Reject(Page(item, null!));
        Reject(Page(item, item with
        {
            Version = Execution,
            Environment = "stage"
        }));
        Reject(Page(item with
        {
            ApplicationId = "abc"
        }));
        Reject(Page(item with
        {
            Environment = ""
        }));
        Reject(Page(item with
        {
            RulesetId = ""
        }));
        Reject(Page(item with
        {
            Version = ""
        }));
        Reject(Page(item with
        {
            SchemaRevision = ""
        }));
        Reject(Page(item with
        {
            SavedAtUtc = "invalid"
        }));
        Reject(Page(item with
        {
            VersionNote = new string('é', 512) + "."
        }));
    }

    [TestMethod]
    public void FreshStaleAndUnavailableCountersPreserveCountEvidence()
    {
        var item = new ManagementRuleCounterItem("r1", "0", At);
        var page = new ManagementRuleCounterPage(App, "prod", "pricing", "fresh", [item], Next);
        RoundTrip(page);
        RoundTrip(page with
        {
            Availability = "stale",
            Items = [item with { Count = Maximum }]
        });
        RoundTrip(page with
        {
            Availability = "unavailable",
            Items = [new("r1")],
            ObservedAtUtc = null
        });
        Reject(page with
        {
            Availability = "cached"
        });
        Reject(page with
        {
            Availability = "unavailable"
        });
        Reject(page with
        {
            Availability = "stale",
            ObservedAtUtc = null
        });
        Reject(page with
        {
            ObservedAtUtc = null
        });
        Reject(page with
        {
            ObservedAtUtc = "invalid"
        });
        Reject(page with
        {
            Items = [item, item]
        });
        Reject(page with
        {
            Items = [item with { RuleId = "" }]
        });
        Reject(page with
        {
            Items = [item with { LastResetAtUtc = "invalid" }]
        });
        foreach (string? count in new[] { null, "01", "-1", "9223372036854775808" })
        {
            Reject(page with
            {
                Items = [item with { Count = count }]
            });
        }
    }

    [TestMethod]
    public void CounterResetAccountsForEveryExplicitIdentityOnce()
    {
        string[] ids = Enumerable.Range(1, 48).Select(index => "rule-" + index).ToArray();
        var request = new ManagementRuleCounterResetCommand("selected", ids, "Quarterly reset");
        var bounded = Wire.DecodeCounterResetRequest(Wire.EncodeRequest(request));
        Assert.IsNotNull(bounded);
        ids[0] = "changed";
        Assert.AreEqual("rule-1", bounded.RuleIds[0]);

        foreach (var invalid in new[]
        {
            request with { Selection = "other" }, request with { Selection = "all" }, request with { Selection = "one" },
            request with { RuleIds = [] }, request with { RuleIds = ["r", "r"] }, request with { RuleIds = [""] },
            request with { RuleIds = [.. ids, "extra"] }, request with { Reason = "" }
        })
        {
            Assert.Throws<ArgumentException>(() => Wire.EncodeRequest(invalid));
            Assert.IsNull(Wire.DecodeCounterResetRequest(JsonSerializer.SerializeToUtf8Bytes(invalid, JsonSerializerOptions.Web)));
        }

        var decision = new ManagementRuleCounterResetDecision("selected", At, "47", "1");
        Assert.IsTrue(Wire.MatchesCounterResetDecision(decision, bounded));
        Assert.IsFalse(Wire.MatchesCounterResetDecision(decision with
        {
            AppliedCount = "46"
        }, bounded));
        Assert.IsFalse(Wire.MatchesCounterResetDecision(decision with
        {
            AppliedCount = "49"
        }, bounded));
        Assert.IsFalse(Wire.MatchesCounterResetDecision(decision with
        {
            AppliedCount = "bad"
        }, bounded));
        Assert.IsFalse(Wire.MatchesCounterResetDecision(decision with
        {
            RejectedCount = "bad"
        }, bounded));
        Assert.IsFalse(Wire.MatchesCounterResetDecision(decision with
        {
            Selection = "all"
        }, bounded));
        Assert.IsTrue(Wire.MatchesCounterResetDecision(decision with
        {
            Selection = "all"
        }, new("all", [], "Reset")));

        var result = new ManagementRuleCounterResetOperationResult(App, "prod", "pricing", Reset, "found", "committed", decision);
        RoundTrip(result);
        RoundTrip(result with
        {
            Result = decision with
            {
                Selection = "one",
                AppliedCount = "0"
            }
        });
        RoundTrip(result with
        {
            Result = decision with
            {
                Selection = "all",
                AppliedCount = Maximum
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                Selection = "unknown"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                ResetAtUtc = "bad"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                AppliedCount = "01"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                RejectedCount = "-1"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                AppliedCount = "49"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                RejectedCount = "2"
            }
        });
        Reject(result with
        {
            Result = decision with
            {
                AppliedCount = "0",
                RejectedCount = "0"
            }
        });

        var page = new ManagementRuleCounterResetOutcomesPage(App, "prod", "pricing", Reset,
            [new("r1", "reset"), new("r2", "notFound")]);
        RoundTrip(page);
        Reject(page with
        {
            Items = [new("r1", "applied")]
        });
        Reject(page with
        {
            Items = [new("", "reset")]
        });
    }
}
