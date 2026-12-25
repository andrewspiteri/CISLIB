using CIS.CommonTesting;
using CIS.Management;
using CIS.RestClient;
using CIS.RestClient.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Handler = CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport.Handler;
using Response = CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport.Response;
using Wire = CIS.Management.ManagementRuleEngineWire;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed class ManagementRuleEngineClientTests
{
    [TestMethod]
    public void AuthoringRequiresAnExactSchemaAndHonorsUtf8ReasonAndDefinitionLimits()
    {
        var boundary = Edit with
        {
            Reason = new string('é', 512),
            BaseVersion = "v1"
        };
        byte[] valid = Wire.EncodeRequest(boundary);
        Assert.AreEqual(boundary, Wire.DecodeRequest(valid, "pricing"));
        Assert.IsNull(Wire.DecodeRequest(valid, "offers"));
        foreach (var invalid in new[]
        {
            Edit with { SchemaRevision = "" }, Edit with { SchemaRevision = "r2" }, Edit with { BaseVersion = "" },
            boundary with { Reason = boundary.Reason + "x" }, Edit with { DefinitionJson = "" },
            Edit with { DefinitionJson = new string('x', CIS.RuleEngine.RuleBounds.MaximumDefinitionBytes + 1) },
            Edit with { DefinitionJson = new string('é', CIS.RuleEngine.RuleBounds.MaximumDefinitionBytes) }
        })
        {
            Assert.Throws<ArgumentException>(() => Wire.EncodeRequest(invalid));
        }
        foreach (var invalid in new[]
        {
            Publish with { Version = "latest" }, Publish with { Intent = "Deploy" },
            Publish with { Reason = boundary.Reason + "x" }
        })
        {
            Assert.Throws<ArgumentException>(() => Wire.EncodeRequest(invalid));
        }
        var rollback = Publish with
        {
            Intent = "rollback",
            Reason = boundary.Reason
        };
        Assert.AreEqual(rollback, Wire.DecodeDeploymentRequest(Wire.EncodeRequest(rollback)));
    }

    private const string App = "b69a6004-a9cc-4317-b9ed-57577d0af111";
    private const string Other = "5ca447cc-3834-4328-9471-59c12c6dabcd";
    private const string Version = "4ec52cf1-b7ec-410d-8bc0-9c269655aaaa";
    private const string At = "2026-12-01T04:05:06.0000000Z";
    private const string Tag = "\"exact-v4\"";
    private const string Definition = """
        {"rulesetId":"pricing","schemaRevision":"r1","version":"v1","mode":"allMatching",
         "columns":[{"id":"amount","displayName":"Amount","inputKind":"decimal","allowedPresetKinds":["decimal"]}],
         "rows":[]}
        """;
    private static readonly ManagementOperationReference Save = new(Wire.SaveOperationName, App, "save.4");
    private static readonly ManagementOperationReference Deploy = new(Wire.DeploymentOperationName, App, "deploy.4");
    private static readonly ManagementOperationReference Reset = new(Wire.CounterResetOperationName, App, "reset.4");
    private static readonly ManagementRuleDeploymentSelection Selected = new(Version, "r1", Other, "4");
    private static readonly ManagementSaveRuleVersionCommand Edit = new("r1", Definition, "Updated schema");
    private static readonly ManagementRequestRuleDeploymentCommand Publish = new(Version, "deploy", "Version one");
    private static readonly ManagementRuleCounterResetCommand Clear = new("selected", ["r1"], "Quarterly reset");

    private static ManagementClientOptions Options() => new("rules") { BaseUrl = "https://service.invalid/tenant/" };

    private sealed class Endpoint : IAsyncDisposable
    {
        private readonly HttpRestClient rest;

        public Endpoint()
        {
            var native = new RestClientOptions("rules") { LogCalls = false };
            ManagementRuleEngineClient.ConfigureNativeRestClient(native);
            ManagementRuleEngineClient.ConfigureNativeRestClient(native);
            native.Handlers.Add(new Handler(async (request, token) =>
            {
                Calls++;
                Target = new(request.Url);
                Headers = request.Headers.Snapshot();
                Query = request.Query.Snapshot().ToDictionary(pair => pair.Key, pair => pair.Value);
                using var encoded = new MemoryStream();
                if (request.Body is { } body)
                {
                    await native.Codec!.EncodeAsync(body, encoded, token);
                }
                RequestBytes = encoded.ToArray();
                return new Response(Status, new MemoryStream(Body), ETag, Media);
            }));
            rest = new(native);
            Client = new(rest, Options());
        }

        public ManagementRuleEngineClient Client
        {
            get;
        }
        public Uri Target { get; private set; } = null!;
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; private set; } = null!;
        public IReadOnlyDictionary<string, string?> Query { get; private set; } = null!;
        public int Calls
        {
            get; private set;
        }
        public int Status { get; set; } = 200;
        public string? ETag
        {
            get; set;
        }
        public string? Media { get; set; } = "application/json; charset=utf-8";
        public byte[] RequestBytes { get; private set; } = [];
        public byte[] Body { get; set; } = [];
        public void Reply<T>(T value) where T : class => Body = Wire.EncodeResponse(value);
        public ValueTask DisposeAsync() => rest.DisposeAsync();
    }

    private static void Accept<T>(ManagementRuleEngineCallResult<T> result) where T : class
    {
        Assert.IsTrue(result.Exchange.Success, result.Exchange.Context.FailureKind.ToString());
        Assert.IsNull(result.Problem);
    }

    private static void Reject<T>(ManagementRuleEngineCallResult<T> result) where T : class
    {
        Assert.IsFalse(result.Exchange.Success);
        Assert.AreEqual(200, result.Exchange.Context.HttpStatusCode);
        Assert.IsNull(result.Problem);
    }

    [TestMethod]
    public async Task PageScopeSizeAndRequestedSchemaMustSurviveTheNativeExchange()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        var rule = new ManagementRuleSetSummary(App, "prod", "pricing", "Pricing", "r1", Tag);
        endpoint.Reply(new ManagementPage<ManagementRuleSetSummary>([rule]));
        Accept(await client.ListRulesetsAsync(App, new(1, "cursor_4")));
        Assert.AreEqual("/tenant/management/v1/applications/" + App + "/rule-engine/rulesets", endpoint.Target.AbsolutePath);
        Assert.AreEqual("cursor_4", endpoint.Query["cursor"]);
        endpoint.Reply(new ManagementPage<ManagementRuleSetSummary>([rule, rule with { RulesetId = "offers" }]));
        Reject(await client.ListRulesetsAsync(App, new(1)));
        Reject(await client.ListRulesetsAsync(Other));

        var version = new ManagementRuleVersionSummary(App, "prod", "pricing", "v1", "r1", At);
        endpoint.Reply(new ManagementPage<ManagementRuleVersionSummary>([version]));
        Accept(await client.ListVersionsAsync(App, "pricing"));
        Reject(await client.ListVersionsAsync(App, "offers"));
        endpoint.Reply(new ManagementPage<ManagementRuleVersionSummary>([version, version with { Version = "v2" }]));
        Reject(await client.ListVersionsAsync(App, "pricing", new(1)));

        endpoint.Reply(new ManagementRuleSchema(App, "prod", "pricing", "r1", Definition));
        Accept(await client.GetSchemaAsync(App, "pricing", "r1"));
        Assert.AreEqual("r1", endpoint.Query["schemaRevision"]);
        Reject(await client.GetSchemaAsync(App, "pricing", "r2"));
        Reject(await client.GetSchemaAsync(Other, "pricing", "r1"));
        endpoint.Reply(new ManagementRuleVersion(App, "prod", "pricing", "v1", "r1", At, Definition));
        Accept(await client.GetVersionAsync(App, "pricing", "v1"));
        Assert.AreEqual("v1", endpoint.Query["version"]);
        Reject(await client.GetVersionAsync(App, "pricing", "v2"));
        Reject(await client.GetVersionAsync(App, "offers", "v1"));
    }

    [TestMethod]
    public async Task SaveUsesStrongTagAndRecoveryRequiresTheExactOriginal()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        var decision = new ManagementRuleVersionDecision("v1", "r1", Tag, At);
        var saved = new ManagementRuleVersionSaveResult(App, "prod", "pricing", Save, "prepared", "committed", decision);
        Task<ManagementRuleEngineCallResult<ManagementRuleVersionSaveResult>> Write() =>
            client.SaveVersionAsync(App, "pricing", Save.Key, "\"before\"", Edit);
        endpoint.Reply(saved);
        endpoint.ETag = Tag;
        var result = await Write();
        Accept(result);
        CollectionAssert.AreEqual(Wire.EncodeRequest(Edit), endpoint.RequestBytes);
        Assert.AreEqual(Save.Key, result.OperationKey);
        Assert.AreEqual(Save.Key, endpoint.Headers["Idempotency-Key"].Single());
        Assert.AreEqual("\"before\"", endpoint.Headers["If-Match"].Single());
        Reject(await client.GetSaveOperationAsync(App, "pricing", Save.Key));
        endpoint.ETag = "\"other\"";
        Reject(await Write());
        endpoint.ETag = null;
        endpoint.Reply(saved with
        {
            ResultSource = "replayed"
        });
        Accept(await Write());
        endpoint.Reply(saved with
        {
            Result = decision with
            {
                SchemaRevision = "other"
            }
        });
        Reject(await Write());
        endpoint.Reply(saved with
        {
            ResultSource = "found"
        });
        Reject(await Write());
        Accept(await client.GetSaveOperationAsync(App, "pricing", Save.Key));
        StringAssert.EndsWith(endpoint.Target.AbsolutePath, "/version-operations/save.4");
        Assert.IsFalse(endpoint.Headers.ContainsKey("Idempotency-Key"));
        Reject(await client.GetSaveOperationAsync(App, "pricing", "other"));
        Reject(await client.GetSaveOperationAsync(Other, "pricing", Save.Key));
        endpoint.Reply(saved with
        {
            Result = null,
            Rejection = new("rule.stale", "Version changed")
        });
        Reject(await Write());
        endpoint.Reply(saved with
        {
            OriginalCompletion = "unknown",
            ResultSource = "pending",
            Result = null
        });
        Reject(await Write());
    }

    [TestMethod]
    public async Task DeploymentRequiresAnExactAssignmentTagIntentVersionAndOperation()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        endpoint.Reply(new ManagementRuleDeployment(App, "prod", "pricing", Tag, Selected) { RequestedAtUtc = At });
        endpoint.ETag = Tag;
        Accept(await client.GetDeploymentAsync(App, "pricing"));
        Reject(await client.GetDeploymentAsync(Other, "pricing"));
        endpoint.ETag = "\"changed\"";
        Reject(await client.GetDeploymentAsync(App, "pricing"));
        var decision = new ManagementRuleDeploymentDecision("deploy", Tag, At, Selected);
        var deployed = new ManagementRuleDeploymentOperationResult(App, "prod", "pricing", Deploy, "prepared", "committed", decision);
        Task<ManagementRuleEngineCallResult<ManagementRuleDeploymentOperationResult>> Write() =>
            client.RequestDeploymentAsync(App, "pricing", Deploy.Key, Tag, Publish);
        endpoint.Reply(deployed);
        Reject(await Write());
        CollectionAssert.AreEqual(Wire.EncodeRequest(Publish), endpoint.RequestBytes);
        endpoint.ETag = Tag;
        Accept(await Write());
        Assert.AreEqual(Tag, endpoint.Headers["If-Match"].Single());
        Assert.AreEqual(Deploy.Key, endpoint.Headers["Idempotency-Key"].Single());
        Reject(await client.GetDeploymentOperationAsync(App, "pricing", Deploy.Key));
        endpoint.Reply(deployed with
        {
            Result = decision with
            {
                Desired = Selected with
                {
                    Version = Other
                }
            }
        });
        Reject(await Write());
        endpoint.Reply(deployed with
        {
            Result = decision with
            {
                Intent = "rollback"
            }
        });
        Reject(await Write());
        endpoint.Reply(deployed with
        {
            ResultSource = "found"
        });
        Reject(await Write());
        Accept(await client.GetDeploymentOperationAsync(App, "pricing", Deploy.Key));
        StringAssert.EndsWith(endpoint.Target.AbsolutePath, "/deployment-operations/deploy.4");
        Reject(await client.GetDeploymentOperationAsync(App, "pricing", "other"));
        Reject(await client.GetDeploymentOperationAsync(App, "offers", Deploy.Key));
    }

    [TestMethod]
    public async Task ResetsHaveNoPreconditionAndRequireTheRequestedSelectionAndBoundedOutcomes()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        var page = new ManagementRuleCounterPage(App, "prod", "pricing", "fresh", [new("r1", "0", At)], At);
        endpoint.Reply(page);
        Accept(await client.ListCountersAsync(App, "pricing"));
        Reject(await client.ListCountersAsync(App, "offers"));
        endpoint.Reply(page with
        {
            Items = [new("r1", "0", At), new("r2", "1", At)]
        });
        Reject(await client.ListCountersAsync(App, "pricing", new(1)));
        var decision = new ManagementRuleCounterResetDecision("selected", At, "1", "0");
        var reset = new ManagementRuleCounterResetOperationResult(App, "prod", "pricing", Reset, "replayed", "committed", decision);
        Task<ManagementRuleEngineCallResult<ManagementRuleCounterResetOperationResult>> Write() =>
            client.ResetCountersAsync(App, "pricing", Reset.Key, Clear);
        endpoint.Reply(reset);
        Accept(await Write());
        Assert.IsFalse(endpoint.Headers.ContainsKey("If-Match"));
        CollectionAssert.AreEqual(Wire.EncodeRequest(Clear), endpoint.RequestBytes);
        Assert.AreEqual(Reset.Key, endpoint.Headers["Idempotency-Key"].Single());
        Reject(await client.GetCounterResetOperationAsync(App, "pricing", Reset.Key));
        endpoint.Reply(reset with
        {
            ResultSource = "prepared"
        });
        Accept(await Write());
        endpoint.Reply(reset with
        {
            Result = new("selected", At, "1", "1")
        });
        Reject(await Write());
        endpoint.Reply(reset with
        {
            Result = null,
            Rejection = new("rule.stale", "Scope changed")
        });
        Reject(await Write());
        endpoint.Reply(reset with
        {
            ResultSource = "pending",
            OriginalCompletion = "unknown",
            Result = null
        });
        Reject(await Write());
        endpoint.Reply(reset with
        {
            ResultSource = "found"
        });
        Reject(await Write());
        Accept(await client.GetCounterResetOperationAsync(App, "pricing", Reset.Key));
        Reject(await client.GetCounterResetOperationAsync(App, "offers", Reset.Key));
        Reject(await client.GetCounterResetOperationAsync(App, "pricing", "other"));

        endpoint.Reply(new ManagementRuleCounterResetOutcomesPage(App, "prod", "pricing", Reset,
            [new("r1", "reset"), new("r2", "notFound")]));
        Accept(await client.ListCounterResetOutcomesAsync(App, "pricing", Reset.Key));
        StringAssert.EndsWith(endpoint.Target.AbsolutePath, "/counter-reset-operations/reset.4/outcomes");
        Reject(await client.ListCounterResetOutcomesAsync(App, "pricing", Reset.Key, new(1)));
        Reject(await client.ListCounterResetOutcomesAsync(App, "pricing", "other"));
        Reject(await client.ListCounterResetOutcomesAsync(Other, "pricing", Reset.Key));
    }

    [TestMethod]
    public async Task ExecutionSearchChecksReturnedIdentitiesFiltersAndPageSize()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        const string execution = "04fa6307-7046-44f2-9dc8-194936690944";
        var row = new ManagementRuleExecutionSummary(App, "prod", "pricing", execution, Version, "r1", "store",
            Other, App, "2026.1", At, "Completed", true, true, At)
        {
            ReturnedMatchCount = 0
        };
        var query = new ManagementRuleExecutionQuery(execution, Version, Other, "Completed", At, At);
        endpoint.Reply(new ManagementPage<ManagementRuleExecutionSummary>([row]));
        Accept(await client.ListExecutionsAsync(App, "pricing", query));
        Assert.AreEqual(execution, endpoint.Query["executionId"]);
        Assert.AreEqual(Version, endpoint.Query["version"]);
        Assert.AreEqual(Other, endpoint.Query["instanceId"]);
        Assert.AreEqual("Completed", endpoint.Query["status"]);
        Accept(await client.ListExecutionsAsync(App, "pricing"));
        Reject(await client.ListExecutionsAsync(Other, "pricing"));
        Reject(await client.ListExecutionsAsync(App, "pricing", query with
        {
            Version = Other
        }));
        endpoint.Reply(new ManagementPage<ManagementRuleExecutionSummary>([row, row with { ExecutionId = App }]));
        Reject(await client.ListExecutionsAsync(App, "pricing", page: new(1)));
        endpoint.Body = "{}"u8.ToArray();
        Reject(await client.GetExecutionAsync(App, "pricing", execution));
        StringAssert.EndsWith(endpoint.Target.AbsolutePath, "/executions/" + execution);
    }

    [TestMethod]
    public async Task OnlyAnUntruncatedMatchingProblemBelongsToTheFailedExchange()
    {
        await using var endpoint = new Endpoint { Status = 400, Media = "application/problem+json" };
        var client = endpoint.Client;
        var problem = new ManagementRuleEngineProblem("urn:cis:rejected", "Rejected", 400, "rule.error");
        var failure = new ManagementOperationRejection("rule.stale", "Version changed.");
        var saved = new ManagementRuleVersionSaveResult(App, "prod", "pricing", Save, "replayed", "committed", Rejection: failure);
        var deployment = new ManagementRuleDeploymentOperationResult(App, "prod", "pricing", Deploy, "found", "committed", Rejection: failure);
        var reset = new ManagementRuleCounterResetOperationResult(App, "prod", "pricing", Reset, "found", "committed", Rejection: failure);
        endpoint.Reply(problem with
        {
            Operation = Save,
            Result = saved
        });
        var result = await client.GetSaveOperationAsync(App, "pricing", Save.Key);
        Assert.IsFalse(result.Exchange.Success);
        Assert.AreEqual(saved, result.Problem?.Result);
        Assert.IsNull((await client.GetSaveOperationAsync(App, "pricing", "other")).Problem);
        Assert.IsNull((await client.GetSaveOperationAsync(App, "offers", Save.Key)).Problem);
        Assert.IsNull((await client.ListRulesetsAsync(App)).Problem);
        Assert.IsNull((await client.GetDeploymentOperationAsync(App, "pricing", Save.Key)).Problem);
        endpoint.Reply(problem with
        {
            Operation = Deploy,
            DeploymentResult = deployment,
            Detail = "stale"
        });
        Assert.AreEqual(deployment, (await client.GetDeploymentOperationAsync(App, "pricing", Deploy.Key)).Problem?.DeploymentResult);
        Assert.IsNull((await client.GetDeploymentOperationAsync(Other, "pricing", Deploy.Key)).Problem);
        endpoint.Reply(problem with
        {
            Operation = Reset,
            CounterResetResult = reset
        });
        Assert.AreEqual(reset, (await client.GetCounterResetOperationAsync(App, "pricing", Reset.Key)).Problem?.CounterResetResult);
        Assert.IsNull((await client.GetCounterResetOperationAsync(Other, "pricing", Reset.Key)).Problem);
        endpoint.Reply(problem);
        Assert.AreEqual(problem.Code, (await client.ListRulesetsAsync(App)).Problem?.Code);
        endpoint.Status = 404;
        Assert.IsNull((await client.ListRulesetsAsync(App)).Problem);
        endpoint.Status = 400;
        endpoint.Media = "text/plain";
        Assert.IsNull((await client.ListRulesetsAsync(App)).Problem);
        endpoint.Media = "application/problem+json";
        endpoint.Body = new byte[Wire.MaximumBodyBytes + 1];
        Assert.IsNull((await client.ListRulesetsAsync(App)).Problem);
    }

    [TestMethod]
    public async Task WrongMissingOrOversizedRepresentationsCannotMasqueradeAsEmptyPages()
    {
        await using var endpoint = new Endpoint();
        endpoint.Reply(new ManagementPage<ManagementRuleSetSummary>([]));
        foreach (string? media in new[] { "application/problem+json", "unparseable", null })
        {
            endpoint.Media = media;
            Reject(await endpoint.Client.ListRulesetsAsync(App));
        }
        endpoint.Media = "application/json";
        endpoint.Body = new byte[Wire.MaximumBodyBytes + 1];
        Reject(await endpoint.Client.ListRulesetsAsync(App));
    }

    [TestMethod]
    public async Task InvalidIdentityQueryPreconditionCancellationAndExpiredBudgetPreventDispatch()
    {
        await using var endpoint = new Endpoint();
        var client = endpoint.Client;
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.ListRulesetsAsync("bad"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetDeploymentAsync(App, ""));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetSchemaAsync(App, "pricing", ""));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetVersionAsync(App, "pricing", ""));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetExecutionAsync(App, "pricing", "bad"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.ListVersionsAsync(App, "pricing", new(0)));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetSaveOperationAsync(App, "pricing", ".."));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SaveVersionAsync(App, "pricing", Save.Key, "W/" + Tag, Edit));
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.ListRulesetsAsync(App, cancellationToken: new(true)));
        Assert.AreEqual(0, endpoint.Calls);
        var expired = new ManagementRuleEngineClient(new ScriptedRestClient(), Options(), clock: new ExpiredClock());
        var result = await expired.GetSaveOperationAsync(App, "pricing", Save.Key);
        Assert.AreEqual(RestFailureKind.Timeout, result.Exchange.Context.FailureKind);
        Assert.IsEmpty(endpoint.RequestBytes);
        Assert.AreEqual(Save.Key, result.OperationKey);
    }

    [TestMethod]
    public void ReadPoliciesMustBeRegisteredByIdentityExactlyOnce()
    {
        var native = new ScriptedRestClient();
        var options = Options();
        var policy = new RestRetryPolicy("read", 2, TimeSpan.Zero, TimeSpan.Zero, [503]);
        options.ReadRetryPolicy = policy;
        Assert.ThrowsExactly<InvalidOperationException>(() => new ManagementRuleEngineClient(native, options));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementRuleEngineClient(native, options, [policy, policy]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementRuleEngineClient(native, options, [null!]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementRuleEngineClient(native, options, Enumerable.Repeat(policy, 33)));
        Assert.IsNotNull(new ManagementRuleEngineClient(native, options, [policy]));
    }

    private sealed class ExpiredClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Add(ref ticks, TimeSpan.FromDays(1).Ticks);
    }
}
