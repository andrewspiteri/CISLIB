using CIS.Metrics;
using CIS.RestClient;
using CIS.Security;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.RestClient;

[TestClass]
public sealed class RestBoundaryContractTests
{
    [TestMethod]
    public async Task RuntimeRequiresTheExactDeclaredClientsAndExecutablePolicySet()
    {
        await using var transport = CIS.RestClient.Http.RestHttpTransport.Create();
        var composition = new RestClientComposition(new object(), [new("orders", "request")]);
        var profile = RestClientSnapshot.Capture(new("orders"));
        var binding = new RestClientBinding(profile, transport, false);
        var retry = RestRetryPolicy.TransientHttp;
        RestClientRuntime Create(RestClientBinding[] bindings, RestRetryPolicy[]? policies = null)
            => new(composition, bindings, TimeProvider.System, policies);

        Assert.ThrowsExactly<ArgumentException>(() => Create([]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([null!]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding with { Options = null! }]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding with { Transport = null! }]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding, binding]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding with { Options = RestClientSnapshot.Capture(new("other")) }]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding], [null!]));
        Assert.ThrowsExactly<ArgumentException>(() => Create([binding], [retry, retry]));

        var configured = binding with
        {
            Options = RestClientSnapshot.Capture(new("orders")
            {
                RetryPolicy = RestRetrySelection.Named(retry.Name)
            })
        };
        Assert.ThrowsExactly<InvalidOperationException>(() => Create([configured]));
        Assert.ThrowsExactly<InvalidOperationException>(() => Create([configured], [retry]));
        await using var runtime = Create([binding]);
        Assert.AreSame(composition.RegistrationIdentity, runtime.RegistrationIdentity);
    }

    [TestMethod]
    public void ClientAndRequestSnapshotsRejectMalformedDestinationsFormatsHeadersAndAliases()
    {
        foreach (string value in new[] { "local", "ftp://example.test", "https://name@example.test/" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => RestClientSnapshot.Capture(new("test") { BaseUrl = value }));
        }
        foreach (string value in new[] { "local", "ftp://example.test", "https://name@example.test/", "http://example.test/path",
            "http://example.test/?q", "https://example.test/#part", "https://server.TEST" })
        {
            Assert.ThrowsExactly<ArgumentException>(() =>
                RestClientSnapshot.Capture(new("test")
                {
                    AllowedOrigins = { "https://server.test", value }
                }));
        }

        Assert.IsTrue(RestContractRules.Alias(new string('é', 128)));
        foreach (string alias in new[] { "", "a\tb", new string('a', 257), new string('é', 129) })
        {
            Assert.IsFalse(RestContractRules.Alias(alias));
        }

        foreach (string invalid in new[] { null!, "\r", "\n" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => RestClientSnapshot.ValidateHeaders(
                new Dictionary<string, IReadOnlyList<string>> { ["Accept"] = ["valid", invalid] }));
        }
        Assert.ThrowsExactly<ArgumentException>(() => RestClientSnapshot.ValidateHeaders(
            new Dictionary<string, IReadOnlyList<string>> { ["invalid header"] = ["text"] }));

        var client = RestClientSnapshot.Capture(new("test")
        {
            BaseUrl = "http://example.test/path"
        });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RestCallSnapshot.Capture(client, new() { ResponseFormat = (RestResponseFormat)99 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RestCallSnapshot.Capture(client, new() { ReplaySafety = (RestReplaySafety)99 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RestClientSnapshot.Capture(new("test") { ResponseFormat = (RestResponseFormat)99 }));
    }

    [TestMethod]
    public void DeferredBindingsKeepTheirExactOwnerAndOriginSet()
    {
        static RestSecurityBinding Binding() => new("worker", new("issuer", "worker"), "v1",
            RestSecurityCredentialKind.ClientCertificate, ["https://service.test"]);

        var owner = Binding();
        var client = RestClientSnapshot.Capture(new("test")
        {
            BaseUrl = "https://service.test/v1",
            SecurityBinding = owner
        });
        Assert.AreSame(owner, client.WithSecurityBinding(owner, null).SecurityBinding);
        Assert.ThrowsExactly<InvalidOperationException>(() => client.WithSecurityBinding(Binding(), null));
        var ordinary = RestClientSnapshot.Capture(new("test")
        {
            AllowedOrigins = { "https://other.test" }
        });
        Assert.ThrowsExactly<ArgumentException>(() => ordinary.WithSecurityBinding(owner, null));
        Assert.IsNull(ordinary.SecurityBinding);
    }

    [TestMethod]
    public async Task TighterBodyLimitsReuseOnlyCompletedRepresentationsThatFit()
    {
        var request = new RestRequestContext("POST", "https://service.test/", new("test", "request", 0), new(), new(), null);
        int reads = 0;
        var pending = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new RestAuthenticationContext(request, (maximum, _) =>
        {
            Assert.AreEqual(10, maximum);
            reads++;
            return new(pending.Task);
        }, () => "https://service.test/path");
        Assert.AreEqual("https://service.test/path", context.Url);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.GetBodyBytesAsync(0));
        Task<ReadOnlyMemory<byte>> initial = context.GetBodyBytesAsync(10).AsTask();
        Assert.ThrowsExactly<ArgumentException>(() => context.GetBodyBytesAsync(9));
        Task<ReadOnlyMemory<byte>> shared = context.GetBodyBytesAsync(11).AsTask();
        pending.SetResult(new byte[] { 1, 2, 3 });
        ReadOnlyMemory<byte> delivered = await initial;
        Assert.AreEqual(delivered, await shared);
        Assert.AreEqual(delivered, await context.GetBodyBytesAsync(3));
        Assert.ThrowsExactly<ArgumentException>(() => context.GetBodyBytesAsync(2));
        Assert.AreEqual(1, reads);
        await context.CompleteAsync();
        Assert.AreEqual(request.Url, context.Url);
        Assert.AreEqual("https://service.test/path", request.Url);
        Assert.ThrowsExactly<InvalidOperationException>(() => context.GetBodyBytesAsync(10));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ASealedOrCompletedRequestCannotAcceptNewAuthenticationFacts(bool seal)
    {
        var request = new RestRequestContext("GET", "https://service.test/", new("test", "request", 0), new(), new(), null);
        var context = new RestAuthenticationContext(request, (_, _) => throw new AssertFailedException());
        if (seal)
        {
            request.Seal();
        }
        else
        {
            await context.CompleteAsync();
        }

        Assert.ThrowsExactly<InvalidOperationException>(() => context.Fail("late"));
        Assert.ThrowsExactly<InvalidOperationException>(() => context.FailWithSecurity(new(SecurityFailureKind.CredentialUnavailable, "late")));
        Assert.ThrowsExactly<InvalidOperationException>(() => context.GetBodyBytesAsync(1));
        Assert.IsNull(context.Failure);
    }

    [TestMethod]
    public async Task UrlFinalizationPreservesItsOriginalFailureWhileJoiningAnOversizedBody()
    {
        var request = new RestRequestContext("POST", "https://service.test/", new("test", "request", 0), new(), new(), null);
        var failure = new FormatException("render failed");
        var context = new RestAuthenticationContext(request,
            (_, _) => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[2]), () => throw failure);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.GetBodyBytesAsync(1).AsTask());
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<FormatException>(() => context.CompleteAsync().AsTask()));
        Assert.IsTrue(request.IsSealed);
    }

    [TestMethod]
    public void RetryPredicatesRejectDuplicateAndOutOfRangeValues()
    {
        static RestRetryPolicy Make(int[]? statuses = null, string[]? methods = null, RestFailureKind[]? failures = null,
            string[]? codes = null, RestTransportFailureKind[]? transports = null) =>
            new("read", 1, TimeSpan.Zero, TimeSpan.Zero, statuses, methods, failureKinds: failures, errorCodes: codes, transportFailures: transports);

        foreach (int[] invalid in new int[][] { [99], [600], [408, 408] })
        {
            Assert.ThrowsExactly<ArgumentException>(() => Make(invalid));
        }

        Assert.ThrowsExactly<ArgumentException>(() => Make(methods: ["GET", "GET"]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(methods: ["GET "]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(failures: [RestFailureKind.None]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(failures: [RestFailureKind.Http, RestFailureKind.Http]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(failures: [(RestFailureKind)100]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(codes: ["busy", "busy"]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(codes: [" "]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(transports: [(RestTransportFailureKind)100]));
        Assert.ThrowsExactly<ArgumentException>(() => Make(transports: [default, default]));
    }

    [TestMethod]
    public void DiagnosticsKeepTheSafeUriAndOneBoundedLabelPerOutcome()
    {
        Assert.AreEqual("unavailable", RestCallLogging.SafeUri(new Uri("path", UriKind.Relative)));
        Assert.AreEqual("unavailable", RestCallLogging.SafeUri(new Uri("ftp://example.test")));
        Assert.AreEqual("https://[::1]:8443/path", RestCallLogging.SafeUri(new Uri("https://[::1]:8443/path?q=hidden#part")));
        foreach (var (outcome, label) in new[]
        {
            (RestOperationOutcome.HttpError, "Technical Error"), (RestOperationOutcome.TransportError, "Technical Error"),
            (RestOperationOutcome.BusinessError, "Business Error"), (RestOperationOutcome.Timeout, "Timeout"),
            (RestOperationOutcome.Cancelled, "Cancelled"), (RestOperationOutcome.AuthenticationError, "Authentication Error"),
            (RestOperationOutcome.PreparationError, "Preparation Error"), (RestOperationOutcome.InvalidResponse, "Invalid Response"),
            (RestOperationOutcome.LimitExceeded, "Limit Exceeded"), (RestOperationOutcome.Stopping, "Stopping")
        })
        {
            var logger = new RecordingLogger();
            RestCallLogging.Write(logger, "GET", "https://service.test/", outcome, null, TimeSpan.Zero, 0, 3);
            Assert.AreEqual(LogLevel.Error, logger.Level);
            Assert.AreEqual($"[REST] GET https://service.test/ {label} 0ms", logger.Text);
        }
    }

    private sealed class RecordingLogger : ILogger<RestClientRuntime>
    {
        internal LogLevel Level
        {
            get; private set;
        }
        internal string? Text
        {
            get; private set;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Text = formatter(state, exception);
        }
    }
}
