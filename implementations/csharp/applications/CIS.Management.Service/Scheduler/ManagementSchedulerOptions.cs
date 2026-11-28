using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CIS.Management.Service.Security;
using CIS.Management.Wire;
using CIS.Security;
using Microsoft.AspNetCore.Authentication;

namespace CIS.Management.Service.Scheduler;

/// <summary>Trusted inherited workload binding metadata; contains no credential or delegation authority.</summary>
public sealed record ManagementSchedulerWorkloadBinding(string Application, string Environment,
    ManagementSchedulerExecutionIdentity Identity);

/// <summary>Operator-owned passive deployment data. An HTTP caller cannot supply this catalog.</summary>
public sealed record ManagementSchedulerManifest(int ManifestVersion,
    IReadOnlyList<ManagementCapabilityDefinition> Definitions,
    IReadOnlyList<ManagementSchedulerWorkloadBinding> WorkloadBindings);

/// <summary>Captures bounded immutable scheduler deployment inputs without starting work or accessing resources.</summary>
public sealed class ManagementSchedulerOptions
{
    private const int MaximumManifestBytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth
    };

    public ManagementSchedulerOptions(IReadOnlyList<ManagementCapabilityDefinition> definitions, long quotaBytes,
        IReadOnlyList<ManagementSchedulerWorkloadBinding> workloadBindings)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(workloadBindings);
        if (quotaBytes is < 1 or > 9_007_199_254_740_991 || workloadBindings.Count > ManagementCapabilityLimits.MaximumDefinitions)
        {
            throw new ArgumentOutOfRangeException(nameof(quotaBytes), "Select an explicit positive finite scheduler quota and bounded bindings.");
        }
        var catalog = new ManagementCapabilityCatalog(definitions);
        Definitions = Array.AsReadOnly(catalog.Definitions.Values
            .OrderBy(item => Key(item.Key), StringComparer.Ordinal).ToArray());
        var bindings = new List<ManagementSchedulerWorkloadBinding>();
        var identities = new HashSet<(string, string)>();
        foreach (ManagementSchedulerWorkloadBinding binding in workloadBindings)
        {
            if (binding is null || !ManagementWire.IsScalarText(binding.Application, 255)
                || !ManagementWire.IsScalarText(binding.Environment, 255) || binding.Identity is null
                || binding.Identity.Application != binding.Application || binding.Identity.Environment != binding.Environment
                || binding.Identity.ProfileId != "app-default" || !identities.Add((binding.Application, binding.Environment)))
            {
                throw new ArgumentException("Supply one exact inherited application workload binding per application/environment.", nameof(workloadBindings));
            }
            ManagementSchedulerExecutionIdentity identity = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerExecutionIdentity>(
                ManagementSchedulerWire.EncodeResponse(binding.Identity))
                ?? throw new ArgumentException("The inherited workload binding is invalid.", nameof(workloadBindings));
            bindings.Add(new(binding.Application, binding.Environment, identity));
        }
        WorkloadBindings = Array.AsReadOnly(bindings.OrderBy(item => item.Application, StringComparer.Ordinal)
            .ThenBy(item => item.Environment, StringComparer.Ordinal).ToArray());
        QuotaBytes = quotaBytes;
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new ManagementSchedulerManifest(1, Definitions, WorkloadBindings), Json);
        if (body.Length > MaximumManifestBytes)
        {
            throw new ArgumentException("The complete trusted scheduler manifest exceeds its bounded deployment profile.", nameof(definitions));
        }
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        foreach (byte[] part in new[] { Utf8.GetBytes("cis.management.scheduler.deployment.v1"), body,
            Utf8.GetBytes(quotaBytes.ToString(CultureInfo.InvariantCulture)) })
        {
            BinaryPrimitives.WriteInt32BigEndian(length, part.Length);
            digest.AppendData(length);
            digest.AppendData(part);
        }
        ManifestDigest = Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    public IReadOnlyList<ManagementCapabilityDefinition> Definitions
    {
        get;
    }
    public IReadOnlyList<ManagementSchedulerWorkloadBinding> WorkloadBindings
    {
        get;
    }
    public long QuotaBytes
    {
        get;
    }
    public string ManifestDigest
    {
        get;
    }
    public ManagementSchedulerWireLimits WireLimits { get; } = new();

    /// <summary>Optional code-only native host authentication for the selected built-in calendar producer.</summary>
    /// <remarks>The supplier performs genuine provider validation. A stored caller or constructed ticket is not authentication.</remarks>
    [JsonIgnore]
    public Func<IServiceProvider, CancellationToken, ValueTask<AuthenticateResult>>? CalendarAuthentication
    {
        get; init;
    }

    internal ManagementSchedulerExecutionIdentity? FindBinding(string application, string environment)
        => WorkloadBindings.FirstOrDefault(item => item.Application == application && item.Environment == environment)?.Identity;

    internal void ValidateNativeBindings(ManagementSecurityOptions security)
    {
        foreach (ManagementSchedulerWorkloadBinding binding in WorkloadBindings)
        {
            if (!security.IdentityMappings.Any(mapping => mapping.ActorKind == SecurityActorKind.Application
                && mapping.Application == binding.Application && mapping.Environment == binding.Environment
                && mapping.Subject.Issuer == binding.Identity.Issuer && mapping.Subject.Identifier == binding.Identity.Subject))
            {
                throw new ArgumentException("A scheduler binding must match an actual captured native application identity mapping.", nameof(security));
            }
        }
    }

    private static string Key(ManagementCapabilityKey key)
        => JsonSerializer.Serialize(new[] { key.OwnerApplication, key.Kind, key.ExecutionScope, key.DefinitionId, key.DefinitionVersion });

    public static ManagementSchedulerOptions? FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? file = configuration["ManifestFile"];
        if (file is null)
        {
            return null;
        }
        if (!Path.IsPathFullyQualified(file) || new FileInfo(file).Length > MaximumManifestBytes)
        {
            throw new ArgumentException("Select one absolute bounded operator-owned scheduler manifest file.");
        }
        long quota = configuration.GetValue<long?>("QuotaBytes")
            ?? throw new ArgumentException("Scheduler selection requires an explicit positive logical byte quota.");
        using FileStream source = File.OpenRead(file);
        using var content = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            if (content.Length > MaximumManifestBytes - count)
            {
                throw new ArgumentException("The scheduler manifest exceeds its bounded deployment profile.");
            }
            content.Write(buffer, 0, count);
        }
        byte[] bytes = content.ToArray();
        try
        {
            _ = Utf8.GetString(bytes);
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = ManagementSchedulerLimits.MaximumJsonDepth });
            if (!Unique(document.RootElement))
            {
                throw new JsonException();
            }
            ManagementSchedulerManifest manifest = JsonSerializer.Deserialize<ManagementSchedulerManifest>(bytes, Json)
                ?? throw new JsonException();
            if (manifest.ManifestVersion != 1 || manifest.Definitions is null || manifest.WorkloadBindings is null)
            {
                throw new JsonException();
            }
            return new(manifest.Definitions, quota, manifest.WorkloadBindings);
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException)
        {
            throw new ArgumentException("Supply a closed supported strict scheduler manifest.", nameof(configuration), error);
        }
    }

    private static bool Unique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                _ = Utf8.GetByteCount(property.Name);
                if (!names.Add(property.Name) || !Unique(property.Value))
                {
                    return false;
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (!Unique(item))
                {
                    return false;
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            _ = Utf8.GetByteCount(value.GetString()!);
        }
        return true;
    }
}
