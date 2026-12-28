using System.Text.Json.Serialization;

namespace CIS.Management;

/// <summary>One explicit locally installed version/build observation, never a trusted catalog or execution permit.</summary>
public sealed class ManagementCapabilityInventory
{
    /// <summary>Captures an explicit installed key. Missing version or digest agreement remains unknown.</summary>
    public ManagementCapabilityInventory(ManagementCapabilityKey key, string availability, bool draining = false,
        ManagementWorkerBuildReference? build = null, string? definitionDigest = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (definitionDigest is not null && (definitionDigest.Length != 64
            || definitionDigest.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))))
        {
            throw new ArgumentException("Supply the exact lower-case SHA-256 descriptor digest when actually observed.", nameof(definitionDigest));
        }
        Key = key;
        Availability = ManagementCatalogValidation.Token(availability, nameof(availability));
        Draining = draining;
        Build = build;
        DefinitionDigest = definitionDigest;
    }

    /// <summary>Gets the exact explicitly installed version, independent of current catalog names.</summary>
    public ManagementCapabilityKey Key { get; }
    /// <summary>Gets the original reported availability without promoting future values to success.</summary>
    public string Availability { get; }
    /// <summary>Gets the independently reported draining observation.</summary>
    public bool Draining { get; }
    /// <summary>Gets reported registered-type build metadata, never binary attestation.</summary>
    public ManagementWorkerBuildReference? Build { get; }
    /// <summary>Gets a digest only when its explicit local descriptor was actually supplied.</summary>
    public string? DefinitionDigest { get; }

    /// <summary>Preserves unsupported future availability as unknown.</summary>
    [JsonIgnore]
    public ManagementKnownValue KnownAvailability => new(Availability, Availability is "available" or "unavailable" or "unknown");

    internal static IReadOnlyList<ManagementCapabilityInventory>? Capture(IReadOnlyList<ManagementCapabilityInventory>? values)
    {
        if (values is null)
        {
            return null;
        }
        IReadOnlyList<ManagementCapabilityInventory> copied = ManagementCatalogValidation.Copy(values,
            ManagementCapabilityLimits.MaximumDefinitions, nameof(values));
        if (copied.Select(item => item.Key).Distinct().Count() != copied.Count)
        {
            throw new ArgumentException("Report each exact installed capability version once in the complete inventory.", nameof(values));
        }
        return copied;
    }
}
