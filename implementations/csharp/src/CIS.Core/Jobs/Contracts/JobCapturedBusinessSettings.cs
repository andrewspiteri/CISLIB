using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CIS.Configuration;

namespace CIS.Jobs;

/// <summary>Bounded immutable effective business values and their exact captured schema version.</summary>
public sealed class JobCapturedBusinessSettings
{
    /// <summary>Checks the original UTF-8 payload digest without reading or replacing live Configuration.</summary>
    public JobCapturedBusinessSettings(string schemaVersion, string payloadJson, string sha256)
    {
        ArgumentNullException.ThrowIfNull(payloadJson);
        if (!long.TryParse(schemaVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long version) || version < 1
            || version.ToString(CultureInfo.InvariantCulture) != schemaVersion)
        {
            throw new ArgumentException("Supply the exact positive captured schema version.", nameof(schemaVersion));
        }

        byte[] bytes = new UTF8Encoding(false, true).GetBytes(payloadJson);
        if (bytes.Length > 64 * 1024 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha256)
        {
            throw new ArgumentException("Captured settings require their exact bounded UTF-8 payload and digest.", nameof(payloadJson));
        }

        using JsonDocument document = JsonDocument.Parse(bytes, new() { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Captured business settings require an object.", nameof(payloadJson));
        }

        SchemaVersion = schemaVersion;
        PayloadJson = payloadJson;
        Sha256 = sha256;
    }

    /// <summary>Gets the captured schema version, independent of release aliases.</summary>
    public string SchemaVersion { get; }
    /// <summary>Gets the immutable complete effective JSON.</summary>
    public string PayloadJson { get; }
    /// <summary>Gets the exact original UTF-8 SHA-256 digest.</summary>
    public string Sha256 { get; }

    internal T Map<T>(Func<T>? factory, Action<T>? validator) where T : class, IConfigurationObject
    {
        var options = new ConfigurationOptions("jobs.captured-settings")
        {
            Factories = factory is null ? new Dictionary<Type, Func<IConfigurationObject>>()
                : new Dictionary<Type, Func<IConfigurationObject>> { [typeof(T)] = () => factory() },
            Validators = validator is null ? new Dictionary<Type, Action<IConfigurationObject>>()
                : new Dictionary<Type, Action<IConfigurationObject>> { [typeof(T)] = value => validator((T)value) }
        };
        ConfigurationEntry entry = ConfigurationCatalog.Create([typeof(T)], options).Entries[0];
        using JsonDocument document = JsonDocument.Parse(PayloadJson, new() { MaxDepth = 16 });
        ConfigurationPreparedValues prepared = new ConfigurationValuePipeline().Prepare(entry, null, document.RootElement);
        try
        {
            foreach (ConfigurationAssignment assignment in prepared.Assignments)
            {
                assignment.Property.SetValue(entry.Instance, assignment.Value);
            }

            return (T)entry.Instance;
        }
        finally
        {
            prepared.Ownership?.Dispose();
        }
    }
}
