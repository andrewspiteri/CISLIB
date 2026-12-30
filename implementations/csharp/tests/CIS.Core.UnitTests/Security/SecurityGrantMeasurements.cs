using System.Diagnostics;
using System.Text.Json;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Security;

/// <summary>Reports the cost of a large detached policy and repeated authorization at different enrollment positions.</summary>
/// <remarks>Use the same fixture on both revisions. Heap deltas include process noise and can be negative.
/// The test checks decisions, without treating machine-dependent timings or memory samples as pass criteria.</remarks>
[TestClass]
[TestCategory("PerformanceObservation")]
[DoNotParallelize]
public sealed class SecurityGrantMeasurements
{
    private const int Members = 10_208;
    private const int Samples = 180;
    private const string Tenant = "6a322af6-6bbd-4c7a-b20f-3f65378967ec";
    private static readonly CapabilityTarget Service = new("target-a", "Development", "tenant", Tenant);

    public TestContext TestContext { get; set; } = null!;

    /// <summary>Measures startup separately from four repeated service and exact-member authorization pairs.</summary>
    /// <example>Reverse only enrollment order, leaving the same requested member in each measured band.</example>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ObserveGrantCaptureAndLiveAuthorization(bool reverse)
    {
        SecurityOptions options = Policy(reverse);
        WarmCapture(options);
        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        SecurityPolicySnapshot snapshot = SecurityPolicySnapshot.Create(options);
        double captureMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        long retained = GC.GetTotalMemory(forceFullCollection: true) - heapBefore;
        GC.KeepAlive(options);
        Assert.HasCount(2 * Members + 1, snapshot.Grants);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCisSecurity(snapshot);
        services.AddCisSecurityProjection(SecurityTestSupport.Profile, _ => new SecurityTestSupport.FixtureProjector(null, null));
        await using var root = services.BuildServiceProvider();
        await using var owner = await SecurityHostContextScope.CreateAsync(root,
            SecurityTestSupport.Profile, SecurityTestSupport.NativeAuthentication());
        var authorizer = owner.Services.GetRequiredService<ICapabilityAuthorizer>();
        for (int i = 0; i < 80; i++)
        {
            await MeasureAsync(authorizer, i * 193 % Members);
        }

        int[] starts = [64, Members / 2, Members - Samples];
        double[][] elapsed = [new double[Samples], new double[Samples], new double[Samples]];
        for (int sample = 0; sample < Samples; sample++)
        {
            for (int step = 0; step < starts.Length; step++)
            {
                int band = (sample + step) % starts.Length;
                elapsed[band][sample] = await MeasureAsync(authorizer, starts[band] + sample);
            }
        }

        foreach (var band in elapsed)
        {
            Array.Sort(band);
        }

        TestContext.WriteLine("GRANT_PROFILE " + JsonSerializer.Serialize(new
        {
            Reverse = reverse,
            Grants = snapshot.Grants.Count,
            CaptureMs = captureMs,
            CaptureAllocatedBytes = allocated,
            CaptureRetainedHeapDeltaBytes = retained,
            ChecksPerSample = 8,
            SamplesPerBand = Samples,
            Bands = elapsed.Select((values, i) => new
            {
                FirstMemberIndex = starts[i],
                MedianMs = (values[Samples / 2 - 1] + values[Samples / 2]) / 2,
                P95Ms = values[Samples * 95 / 100 - 1]
            })
        }));
    }

    /// <summary>Keeps the preliminary snapshot outside the measured capture's lifetime.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void WarmCapture(SecurityOptions options)
    {
        _ = SecurityPolicySnapshot.Create(options);
    }

    private static SecurityOptions Policy(bool reverse)
    {
        SecurityOptions options = SecurityTestSupport.Options();
        options.MaximumGrants = 2 * Members + 1;
        options.Capabilities.Add("service.use");
        options.Grants.Add(Grant("service.use", Service));
        for (int i = 0; i < Members; i++)
        {
            var target = Member(reverse ? Members - 1 - i : i);
            options.Grants.Add(Grant("rules.publish", target));
            options.Grants.Add(Grant("rules.read", target));
        }

        return options;
    }

    private static CapabilityGrant Grant(string capability, CapabilityTarget target) =>
        new(SecurityTestSupport.Profile, capability, target.Application, target.Environment,
            SecurityTestSupport.Subject, resourceSelection: CapabilityResourceSelection.ExactResource,
            resourceType: target.ResourceType, resourceIdentifier: target.ResourceIdentifier);

    private static CapabilityTarget Member(int i) =>
        new("target-a", "Development", "member", $"{Tenant}/{i + 1:x8}-0001-0001-0000-000000000000/{i + 1:x8}-0001-0002-0000-000000000000");

    private static async Task<double> MeasureAsync(ICapabilityAuthorizer authorizer, int member)
    {
        var target = Member(member);
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 4; i++)
        {
            if (!(await authorizer.AuthorizeAsync("service.use", Service)).IsAllowed
                || !(await authorizer.AuthorizeAsync("rules.publish", target)).IsAllowed)
            {
                Assert.Fail("Every sample requires all eight live authorizations.");
            }
        }

        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
