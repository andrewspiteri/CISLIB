using System.Data;
using System.Data.Common;
using System.Text.Json;
using CIS.Security;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    private const int MaximumMemberships = 16;
    private const int TicksPerMicrosecond = 10;

    /// <summary>Resolves the existing lifecycle contracts in the default serializer cache before the first owner.</summary>
    /// <remarks>Only the three known journal types participate. No sample operation is serialized. Leave
    /// reflection-disabled deployments on their original path and do not change process-wide serializer options.</remarks>
    private static void PrepareProtectionMetadata()
    {
        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            JsonSerializerOptions options = JsonSerializerOptions.Default;
            _ = options.GetTypeInfo(typeof(IReadOnlyList<string>));
            _ = options.GetTypeInfo(typeof(HeaderData));
            _ = options.GetTypeInfo(typeof(MembershipData[]));
        }
    }

    private async Task<OperationJournalTimes> WriteProtectedCompletedAsync(DbConnection connection, DbTransaction transaction,
        OperationIdentity identity, OperationFingerprint fingerprint, OperationStoredResult result, OperationRetentionPolicy retention,
        CancellationToken token)
    {
        long? resultMicroseconds = retention.ResultRetention is { } resultDuration ? Microseconds(resultDuration) : null;
        long? duplicateMicroseconds = retention.DuplicateProtectionRetention is { } duplicateDuration ? Microseconds(duplicateDuration) : null;

        await using DbCommand command = Command(connection, transaction, $"""
            WITH recording AS MATERIALIZED (SELECT clock_timestamp() AS at)
            UPDATE {settings.Journal}
            SET finalized = true, result_contract = @result_contract, result_version = @result_version,
                business_decision = @business_decision, result_payload = @payload,
                error_code = @error_code, error_message = @error_message,
                recorded_at = recording.at,
                result_expires_at = recording.at + {RetentionInterval("@result_microseconds")},
                protection_expires_at = recording.at + {RetentionInterval("@duplicate_microseconds")},
                base_retention_format = @format, base_policy_id = @policy_id, base_policy_version = @policy_version,
                base_result_microseconds = @result_microseconds, base_duplicate_microseconds = @duplicate_microseconds
            FROM recording
            WHERE {FinalizationContract(lifecycle: true)}
                AND application = @application AND environment = @environment AND scope = @scope
                AND operation_name = @operation AND idempotency_key = @key
                AND fingerprint_contract = @fingerprint_contract AND fingerprint_version = @fingerprint_version
                AND fingerprint = @fingerprint AND NOT finalized AND claim_xid = pg_current_xact_id()
            RETURNING clock_timestamp(), recorded_at, result_expires_at, protection_expires_at, incarnation_id
            """);
        AddIdentity(command, identity);
        AddFingerprint(command, fingerprint);
        AddResult(command, result);
        Parameter(command, "format", DbType.Int32, OperationProtectionPolicy.RetentionFormat);
        Parameter(command, "policy_id", DbType.String, retention.Profile?.Identifier);
        Parameter(command, "policy_version", DbType.Int32, retention.Profile?.Version);
        Parameter(command, "result_microseconds", DbType.Int64, resultMicroseconds);
        Parameter(command, "duplicate_microseconds", DbType.Int64, duplicateMicroseconds);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The original transaction must finalize its own incomplete operation claim exactly once.");
        }

        OperationJournalTimes times = ProtectedTimes(reader, reader.GetGuid(4));
        if (times.RecordedAtUtc is not { } recorded || times.ResultExpiresAtUtc != AddMicroseconds(recorded, resultMicroseconds)
            || times.ProtectionExpiresAtUtc != AddMicroseconds(recorded, duplicateMicroseconds))
        {
            throw new InvalidOperationException("The recorded deadlines do not match the captured retention policy.");
        }

        return times;
    }

    // Keep both factors exactly representable. A single bigint * interval loses low bits beyond 2^53.
    // Avoid calendar days, whose length depends on the session time zone.
    private static string RetentionInterval(string parameter) =>
        $"(({parameter} / 1000000) * interval '1 second' + ({parameter} % 1000000) * interval '1 microsecond')";

    private async Task<Guid?> LockCommittedOperationAsync(DbConnection connection, DbTransaction transaction,
        OperationIdentity identity, Guid? incarnationId, bool exclusive, CancellationToken token)
    {
        string lockClause = exclusive ? "FOR UPDATE" : "FOR SHARE";
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT incarnation_id FROM {settings.Journal}
            WHERE application = @application AND environment = @environment AND scope = @scope
                AND operation_name = @operation AND idempotency_key = @key
                AND (@incarnation IS NULL OR incarnation_id = @incarnation)
                AND claim_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            {lockClause}
            """);
        AddIdentity(command, identity);
        Parameter(command, "incarnation", DbType.Guid, incarnationId);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) as Guid?;
    }

    internal async Task<OperationJournalRecord?> ReadProtectedRowAsync(DbConnection connection, DbTransaction transaction,
        OperationIdentity identity, Guid incarnationId, CancellationToken token, string? expectedDatabaseName = null)
    {
        ProtectedOperation? operation = await ReadProtectedOperationAsync(connection, transaction, identity, incarnationId,
            expectedDatabaseName, token).ConfigureAwait(false);
        return operation?.Record;
    }

    private async Task<ProtectedOperation?> ReadProtectedOperationAsync(DbConnection connection, DbTransaction transaction,
        OperationIdentity identity, Guid incarnationId, string? expectedDatabaseName, CancellationToken token)
    {
        // The exact operation row is already locked. One subsequent statement copies all evidence and its observation time.
        // The extra association detects invalid overflow without making integrity checks unbounded.
        await using DbCommand command = Command(connection, transaction, $"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS at)
            SELECT observation.at, journal.recorded_at, journal.result_expires_at, journal.protection_expires_at,
                journal.application, journal.environment, journal.scope, journal.operation_name, journal.idempotency_key,
                journal.fingerprint_contract, journal.fingerprint_version, journal.fingerprint, journal.finalized,
                journal.result_contract, journal.result_version, journal.business_decision, journal.result_payload,
                journal.error_code, journal.error_message, journal.incarnation_id, journal.authority_database,
                journal.resource_type, journal.resource_identifier, journal.membership_count, journal.base_retention_format,
                journal.base_policy_id, journal.base_policy_version, journal.base_result_microseconds, journal.base_duplicate_microseconds,
                COALESCE(journal.claim_xid = pg_current_xact_id_if_assigned(), false),
                COALESCE((SELECT jsonb_agg(item ORDER BY protection_id)
                    FROM
                    (
                        SELECT membership.protection_id,
                            jsonb_build_object('ProtectionId', membership.protection_id, 'GenerationId', membership.generation_id,
                                'AttachedAt', membership.attached_at, 'Header',
                                CASE WHEN protection.protection_id IS NULL THEN NULL ELSE {HeaderJson("protection")} END) AS item
                        FROM {settings.Membership} AS membership
                        LEFT JOIN {settings.Protection} AS protection
                            ON protection.protection_id = membership.protection_id AND protection.generation_id = membership.generation_id
                        WHERE membership.incarnation_id = journal.incarnation_id
                        ORDER BY membership.protection_id
                        LIMIT {MaximumMemberships + 1}
                    ) AS bounded), '[]'::jsonb)::text
            FROM {settings.Journal} AS journal CROSS JOIN observation
            WHERE journal.application = @application AND journal.environment = @environment AND journal.scope = @scope
                AND journal.operation_name = @operation AND journal.idempotency_key = @key AND journal.incarnation_id = @incarnation
            """);
        AddIdentity(command, identity);
        Parameter(command, "incarnation", DbType.Guid, incarnationId);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false)
            ? ReadProtectedOperation(reader, identity, expectedDatabaseName)
            : null;
    }

    private static ProtectedOperation ReadProtectedOperation(DbDataReader reader, OperationIdentity identity, string? expectedDatabaseName)
    {
        DateTimeOffset observed = Timestamp(reader, 0);
        Guid incarnation = reader.GetGuid(19);
        bool finalized = reader.GetBoolean(12);
        OperationJournalTimes times = new(observed)
        {
            IncarnationId = incarnation
        };
        OperationScope? resource = null;
        bool bindingValidated = false;
        string? database = reader.IsDBNull(20) ? null : reader.GetString(20);
        bool ownClaim = reader.GetBoolean(29);
        try
        {
            times = ProtectedTimes(reader, incarnation);
            if (incarnation == Guid.Empty || (database is null) != reader.IsDBNull(21) || (database is null) != reader.IsDBNull(22)
                || (database is not null && expectedDatabaseName is not null && database != expectedDatabaseName))
            {
                throw new ArgumentException("The journal resource binding cannot be established.");
            }
            if (database is not null)
            {
                resource = new OperationScope(identity.Scope, reader.GetString(21), reader.GetString(22));
            }

            bindingValidated = true;
            ValidateBaseRetention(reader, times);
            int expected = reader.GetInt16(23);
            // The fresh proof and a journal with no inherited headers return this exact empty array.
            // Still reconcile it with the stored count. All other representations use the full decoder.
            string evidence = reader.GetString(30);
            MembershipData[] members = evidence == "[]" ? [] : JsonSerializer.Deserialize<MembershipData[]>(evidence) ?? [];
            if (expected is < 0 or > MaximumMemberships || members.Length != expected
                || (expected != 0 && (!finalized || resource is null)))
            {
                throw new ArgumentException("The bounded membership set does not match its journal count or resource.");
            }

            var memberships = new List<StoredMembership>(members.Length);
            DateTimeOffset? effectiveResult = times.ResultExpiresAtUtc;
            DateTimeOffset? effectiveDuplicate = times.ProtectionExpiresAtUtc;
            HashSet<Guid>? seen = null;
            foreach (MembershipData member in members)
            {
                StoredHeader header = InterpretHeader(member.Header);
                ProtectionReference reference = header.Header.Reference;
                seen ??= new(members.Length);
                if (!seen.Add(member.ProtectionId) || header.Id != member.ProtectionId || reference.GenerationId != member.GenerationId
                    || reference.DatabaseName != database || reference.Resource.Application != identity.Application
                    || reference.Resource.Environment != identity.Environment || reference.Scope != identity.Scope
                    || reference.Resource.ResourceType != resource!.ResourceType
                    || reference.Resource.ResourceIdentifier != resource.ResourceIdentifier
                    || !header.AllowedOperationNames.Contains(identity.OperationName, StringComparer.Ordinal))
                {
                    throw new ArgumentException("A stored protection does not match its exact operation binding.");
                }

                memberships.Add(new(header, member.AttachedAt.ToUniversalTime()));
                effectiveResult = MaxHorizon(effectiveResult, header.ResultUntil);
                effectiveDuplicate = MaxHorizon(effectiveDuplicate, header.DuplicateUntil);
            }

            effectiveDuplicate = MaxHorizon(effectiveDuplicate, effectiveResult);
            OperationJournalRecord decoded = ReadRecord(reader, identity, times, effectiveResult <= observed);
            var record = new OperationJournalRecord(decoded.Identity, decoded.Fingerprint, decoded.Result, times, finalized, decoded.IsCorrupt)
            {
                Resource = resource,
                Retention = new(effectiveResult, effectiveDuplicate, !decoded.IsCorrupt, decoded.Result is not null)
            };
            OperationRetainedRepresentation? representation = null;
            if (decoded.Fingerprint is { } fingerprint)
            {
                OperationContract? resultContract = reader.IsDBNull(13) || reader.IsDBNull(14)
                    ? null
                    : new(reader.GetString(13), reader.GetInt32(14));
                representation = new(fingerprint.Contract, resultContract, decoded.Result?.PayloadBytes);
            }
            return new(record, memberships, representation, ownClaim);
        }
        catch (Exception error) when (error is ArgumentException or OverflowException or JsonException)
        {
            // Preserve comparison for valid base records, including expired tombstones.
            OperationJournalRecord decoded = ReadRecord(reader, identity, times);
            var record = new OperationJournalRecord(decoded.Identity, decoded.Fingerprint, decoded.Result, times, finalized,
                isCorrupt: !bindingValidated || decoded.IsCorrupt)
            {
                Resource = resource,
                Retention = new(null, null, isValid: false, hasOriginalPayload: decoded.Result is not null)
            };
            return new(record, [], null, ownClaim);
        }
    }

    private static void ValidateBaseRetention(DbDataReader reader, OperationJournalTimes times)
    {
        bool legacy = reader.IsDBNull(24);
        if (legacy)
        {
            if (!reader.IsDBNull(25) || !reader.IsDBNull(26) || !reader.IsDBNull(27) || !reader.IsDBNull(28))
            {
                throw new ArgumentException("Legacy base deadlines cannot claim newer policy provenance.");
            }
            return;
        }
        if (reader.GetInt32(24) != OperationProtectionPolicy.RetentionFormat || reader.IsDBNull(25) != reader.IsDBNull(26)
            || times.RecordedAtUtc is not DateTimeOffset recorded)
        {
            throw new ArgumentException("The captured base retention format cannot be interpreted.");
        }
        if (!reader.IsDBNull(25))
        {
            _ = new OperationContract(reader.GetString(25), reader.GetInt32(26));
        }
        long? resultMicros = reader.IsDBNull(27) ? null : reader.GetInt64(27);
        long? duplicateMicros = reader.IsDBNull(28) ? null : reader.GetInt64(28);
        if (resultMicros is <= 0 || duplicateMicros is <= 0
            || times.ResultExpiresAtUtc != AddMicroseconds(recorded, resultMicros)
            || times.ProtectionExpiresAtUtc != AddMicroseconds(recorded, duplicateMicros))
        {
            throw new ArgumentException("The original base deadlines differ from their captured durations.");
        }
    }

    private static string HeaderJson(string alias) => $"""
        jsonb_build_object(
            'Id', {alias}.protection_id, 'Application', {alias}.application, 'Environment', {alias}.environment,
            'Scope', {alias}.scope, 'Kind', {alias}.protection_kind, 'LifecycleId', {alias}.lifecycle_id,
            'GenerationId', {alias}.generation_id, 'DatabaseName', {alias}.authority_database,
            'ResourceType', {alias}.resource_type, 'ResourceIdentifier', {alias}.resource_identifier,
            'AllowedOperationNames', {alias}.allowed_operation_names, 'PolicyId', {alias}.policy_id,
            'PolicyVersion', {alias}.policy_version, 'RetentionFormat', {alias}.retention_format,
            'ResultTailMicroseconds', {alias}.result_tail_microseconds,
            'DuplicateTailMicroseconds', {alias}.duplicate_tail_microseconds,
            'ClosedRecordedAt', {alias}.closed_recorded_at, 'ReleaseObservedAt', {alias}.release_observed_at)
        """;

    private static StoredHeader InterpretHeader(HeaderData? data)
    {
        if (data is null || data.Id == Guid.Empty || data.RetentionFormat != OperationProtectionPolicy.RetentionFormat
            || data.ResultTailMicroseconds <= 0 || data.DuplicateTailMicroseconds < data.ResultTailMicroseconds
            || data.AllowedOperationNames is not { Length: >= 1 and <= MaximumMemberships }
            || data.AllowedOperationNames.Distinct(StringComparer.Ordinal).Count() != data.AllowedOperationNames.Length
            || (data.ReleaseObservedAt is not null && data.ClosedRecordedAt is null))
        {
            throw new ArgumentException("A required protection header contains incomplete or incompatible facts.");
        }

        foreach (string name in data.AllowedOperationNames)
        {
            OperationText.Alias(name, nameof(data.AllowedOperationNames));
        }

        var resource = new CapabilityTarget(data.Application, data.Environment, data.ResourceType, data.ResourceIdentifier);
        var reference = new ProtectionReference(data.DatabaseName, data.Scope, resource, data.Kind, data.LifecycleId, data.GenerationId);
        var policy = new OperationProtectionPolicy(new(data.PolicyId, data.PolicyVersion),
            TimeSpan.FromTicks(checked(data.ResultTailMicroseconds * TicksPerMicrosecond)),
            TimeSpan.FromTicks(checked(data.DuplicateTailMicroseconds * TicksPerMicrosecond)));
        OperationProtectionState state = data.ClosedRecordedAt is null
            ? OperationProtectionState.Active
            : data.ReleaseObservedAt is null ? OperationProtectionState.ClosedPendingAnchor : OperationProtectionState.ClosedAnchored;
        DateTimeOffset? resultUntil = data.ReleaseObservedAt is { } anchor
            ? AddMicroseconds(anchor, data.ResultTailMicroseconds)
            : null;
        DateTimeOffset? duplicateUntil = data.ReleaseObservedAt is { } duplicateAnchor
            ? AddMicroseconds(duplicateAnchor, data.DuplicateTailMicroseconds)
            : null;
        var header = new OperationProtectionHeader(reference, policy, state,
            data.ClosedRecordedAt?.ToUniversalTime(), data.ReleaseObservedAt?.ToUniversalTime());
        return new(data.Id, header, data.AllowedOperationNames, resultUntil, duplicateUntil);
    }

    private async Task<DateTimeOffset> ObserveTimeAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, "SELECT clock_timestamp()");
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The authoritative database returned no observation time.");
        }
        return Timestamp(reader, 0);
    }

    private static OperationJournalTimes ProtectedTimes(DbDataReader reader, Guid incarnation) => new(
        Timestamp(reader, 0), OptionalTimestamp(reader, 1), OptionalTimestamp(reader, 2), OptionalTimestamp(reader, 3))
    {
        IncarnationId = incarnation
    };

    private static long Microseconds(TimeSpan duration) => (duration.Ticks - 1) / TicksPerMicrosecond + 1;

    private static DateTimeOffset? AddMicroseconds(DateTimeOffset at, long? microseconds) =>
        microseconds is long finite ? at.AddTicks(checked(finite * TicksPerMicrosecond)) : null;

    private static DateTimeOffset? MaxHorizon(DateTimeOffset? left, DateTimeOffset? right) =>
        left is null || right is null ? null : (left >= right ? left : right);

    private sealed record HeaderData(Guid Id, string Application, string Environment, string Scope, string Kind, string LifecycleId,
        Guid GenerationId, string DatabaseName, string ResourceType, string ResourceIdentifier, string[] AllowedOperationNames,
        string PolicyId, int PolicyVersion, int RetentionFormat, long ResultTailMicroseconds, long DuplicateTailMicroseconds,
        DateTimeOffset? ClosedRecordedAt, DateTimeOffset? ReleaseObservedAt);

    private sealed record MembershipData(Guid ProtectionId, Guid GenerationId, DateTimeOffset AttachedAt, HeaderData? Header);

    private sealed record StoredHeader(Guid Id, OperationProtectionHeader Header, string[] AllowedOperationNames,
        DateTimeOffset? ResultUntil, DateTimeOffset? DuplicateUntil);

    private sealed record StoredMembership(StoredHeader Header, DateTimeOffset AttachedAt);

    private sealed record ProtectedOperation(OperationJournalRecord Record, IReadOnlyList<StoredMembership> Memberships,
        OperationRetainedRepresentation? Representation, bool OwnClaim);
}
