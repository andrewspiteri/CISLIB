using CIS.Management.Wire;

namespace CIS.Management;

/// <summary>Explicit installed Job identities and finite scan limits; no descriptor installs a handler or grants authority.</summary>
public sealed class ManagementSchedulerWorkerOptions
{
    /// <summary>Copies actual startup declarations. Reported version/build values remain observations, not attestation.</summary>
    public ManagementSchedulerWorkerOptions(IReadOnlyList<ManagementCapabilityKey> installedJobs,
        string? applicationVersion = null, string? sourceRevision = null, TimeSpan? scanInterval = null,
        int pageSize = 100, int maximumDispatchesPerWake = 1)
    {
        ArgumentNullException.ThrowIfNull(installedJobs);
        if (installedJobs.Count is < 1 or > 1024 || installedJobs.Distinct().Count() != installedJobs.Count
            || installedJobs.Any(key => key is null || key.Kind != "job" || key.OwnerApplication != EnvironmentOptions.ApplicationName))
        {
            throw new ArgumentException("Select distinct exact installed Jobs owned by this actual application.", nameof(installedJobs));
        }
        if (pageSize is < 1 or > 100 || maximumDispatchesPerWake < 1 || maximumDispatchesPerWake > pageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Each wake scans at most100 and dispatches within that same finite page.");
        }
        TimeSpan interval = scanInterval ?? TimeSpan.FromSeconds(5);
        if (interval < TimeSpan.FromMilliseconds(10) || interval > TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(nameof(scanInterval));
        }
        string version = applicationVersion ?? EnvironmentOptions.ServiceVersion;
        _ = new ManagementWorkerBuildReference(version, "validation", "validation", sourceRevision);
        InstalledJobs = Array.AsReadOnly(installedJobs.ToArray());
        ApplicationVersion = version;
        SourceRevision = sourceRevision;
        ScanInterval = interval;
        PageSize = pageSize;
        MaximumDispatchesPerWake = maximumDispatchesPerWake;
    }

    /// <summary>Gets the explicit exact installed versions; names and current catalog aliases are never substituted.</summary>
    public IReadOnlyList<ManagementCapabilityKey> InstalledJobs { get; }
    /// <summary>Gets the host's immutable reported release observation.</summary>
    public string ApplicationVersion { get; }
    /// <summary>Gets optional immutable reported source provenance.</summary>
    public string? SourceRevision { get; }
    /// <summary>Gets the delay between fully settled Heartbeat callbacks.</summary>
    public TimeSpan ScanInterval { get; }
    /// <summary>Gets the finite maximum native page scanned per wake.</summary>
    public int PageSize { get; }
    /// <summary>Gets the maximum actual Jobs dispatches per wake; unselected runs remain in the authoritative source.</summary>
    public int MaximumDispatchesPerWake { get; }
}

/// <summary>A cached registration-scoped scan observation, never fleet availability, closure proof or execution permission.</summary>
public sealed record ManagementSchedulerWorkerStatus(bool IsReady, bool IsStopping, string? RegistrationId,
    int ScannedRuns, int IncompatibleRuns, int UnknownRuns, string? LastFailure);
