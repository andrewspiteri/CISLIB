using System.Data;
using System.Data.Common;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    private const int MaximumProtectionPage = 256;

    /// <inheritdoc />
    public Task<OperationProtectionInspectionBatch> InspectAsync(ILocalTransactionContext context,
        BoundProtectionInspection inspection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(inspection);
        if (!SupportsLifecycleRetention)
        {
            return Task.FromResult(new OperationProtectionInspectionBatch(OperationProtectionInspectionDisposition.Unsupported));
        }
        ValidateProtectionRead(context, inspection.Protection?.DatabaseName ?? inspection.Operation?.DatabaseName,
            inspection.MaximumRows);

        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            if (inspection.Kind == OperationProtectionInspectionKind.Operation && inspection.Operation is { } operation
                && OwnsBinding(context, operation))
            {
                if (!await CheckLifecycleScopeAsync(connection, transaction, operation.Reference.Identity.Application,
                    operation.Reference.Identity.Environment, operation.Reference.Identity.Scope, token).ConfigureAwait(false))
                {
                    return new(OperationProtectionInspectionDisposition.Unsupported);
                }
                return await InspectOperationAsync(connection, transaction, operation, token).ConfigureAwait(false);
            }
            if (inspection.Protection is not { } reference || inspection.AllowedOperationNames is not { } allowed
                || inspection.Kind is not (OperationProtectionInspectionKind.Header or OperationProtectionInspectionKind.Members))
            {
                return new(OperationProtectionInspectionDisposition.Incompatible);
            }
            if (!await CheckLifecycleScopeAsync(connection, transaction, reference.Resource.Application,
                reference.Resource.Environment, reference.Scope, token).ConfigureAwait(false))
            {
                return new(OperationProtectionInspectionDisposition.Unsupported);
            }

            bool members = inspection.Kind == OperationProtectionInspectionKind.Members;
            HeaderLookup observed = await ReadHeaderAsync(connection, transaction, HeaderKey.From(reference),
                members ? "FOR SHARE" : "", token).ConfigureAwait(false);
            if (!observed.Exists)
            {
                return new(OperationProtectionInspectionDisposition.Missing);
            }
            if (observed.Header is not { } target || target.Header.Reference != reference
                || !SameAllowlist(target.AllowedOperationNames, allowed))
            {
                return new(OperationProtectionInspectionDisposition.Incompatible);
            }

            return members
                ? await ReadMembersAsync(connection, transaction, target, inspection.MaximumRows, inspection.AfterIncarnationId,
                    token).ConfigureAwait(false)
                : new(OperationProtectionInspectionDisposition.Found, target.Header);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<OperationProtectionAnchorBatch> AnchorReleasedAsync(ILocalTransactionContext context,
        BoundProtectionAnchor request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!SupportsLifecycleRetention)
        {
            throw new NotSupportedException("Select the lifecycle-aware PostgreSQL operation schema before anchoring releases.");
        }
        ValidateProtectionRead(context, request.DatabaseName, request.MaximumRows);

        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            if (!await CheckLifecycleScopeAsync(connection, transaction, request.Resource.Application,
                request.Resource.Environment, request.Scope, token).ConfigureAwait(false))
            {
                return new OperationProtectionAnchorBatch(0, 0, null);
            }
            return await AnchorPageAsync(connection, transaction, request, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task<OperationProtectionInspectionBatch> InspectOperationAsync(DbConnection connection, DbTransaction transaction,
        ProtectionOperationBinding operation, CancellationToken token)
    {
        OperationReference reference = operation.Reference;
        Guid? bound = await LockCommittedOperationAsync(connection, transaction, reference.Identity, reference.IncarnationId,
            exclusive: false, token).ConfigureAwait(false);
        if (bound is null)
        {
            OperationProtectionChangeDisposition missing = await ClassifyMissingOperationAsync(connection, transaction, operation,
                token).ConfigureAwait(false);
            return new(missing == OperationProtectionChangeDisposition.StaleOperation
                ? OperationProtectionInspectionDisposition.StaleOperation
                : OperationProtectionInspectionDisposition.Missing);
        }

        ProtectedOperation? row = await ReadProtectedOperationAsync(connection, transaction, reference.Identity,
            reference.IncarnationId, operation.DatabaseName, token).ConfigureAwait(false);
        if (row is null || CheckOperationBinding(row, operation) is not null)
        {
            return new(OperationProtectionInspectionDisposition.Incompatible);
        }

        OperationJournalRecord record = row.Record;
        OperationJournalTimes baseTimes = record.Times;
        OperationRetentionObservation retention = record.Retention!;
        var effective = new OperationJournalTimes(baseTimes.ObservedAtUtc, baseTimes.RecordedAtUtc,
            retention.EffectiveResultUntilUtc, retention.EffectiveDuplicateUntilUtc)
        {
            IncarnationId = baseTimes.IncarnationId
        };
        OperationProtectionMembership[] members = row.Memberships.Select(member =>
            new OperationProtectionMembership(reference, member.Header.Header, member.AttachedAt, row.Representation)).ToArray();
        return new(OperationProtectionInspectionDisposition.Found, Memberships: members, BaseTimes: baseTimes,
            EffectiveTimes: effective, Representation: row.Representation);
    }

    private async Task<OperationProtectionInspectionBatch> ReadMembersAsync(DbConnection connection, DbTransaction transaction,
        StoredHeader target, int maximum, Guid? after, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT membership.incarnation_id, membership.attached_at, journal.application, journal.environment,
                journal.scope, journal.operation_name, journal.idempotency_key, journal.authority_database,
                journal.resource_type, journal.resource_identifier, journal.finalized,
                journal.fingerprint_contract, journal.fingerprint_version, journal.result_contract, journal.result_version,
                CASE WHEN journal.result_payload IS NOT NULL THEN octet_length(journal.result_payload)
                    WHEN journal.error_code IS NOT NULL AND journal.error_message IS NOT NULL
                    THEN octet_length(journal.error_code) + octet_length(journal.error_message) ELSE NULL END
            FROM {settings.Membership} AS membership
            LEFT JOIN {settings.Journal} AS journal ON journal.incarnation_id = membership.incarnation_id
            WHERE membership.protection_id = @protection AND membership.generation_id = @generation
                AND (@after IS NULL OR membership.incarnation_id > @after)
            ORDER BY membership.incarnation_id
            LIMIT @maximum
            """);
        AddHeaderIdentity(command, target);
        Parameter(command, "after", DbType.Guid, after);
        Parameter(command, "maximum", DbType.Int32, maximum);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var members = new List<OperationProtectionMembership>(maximum);
        try
        {
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                if (reader.IsDBNull(2) || reader.IsDBNull(7) || reader.IsDBNull(8) || reader.IsDBNull(9)
                    || !reader.GetBoolean(10) || reader.IsDBNull(13) || reader.IsDBNull(14))
                {
                    return new(OperationProtectionInspectionDisposition.Incompatible);
                }
                var identity = new OperationIdentity(reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.GetString(5), reader.GetString(6));
                ProtectionReference reference = target.Header.Reference;
                if (identity.Application != reference.Resource.Application || identity.Environment != reference.Resource.Environment
                    || identity.Scope != reference.Scope || reader.GetString(7) != reference.DatabaseName
                    || reader.GetString(8) != reference.Resource.ResourceType || reader.GetString(9) != reference.Resource.ResourceIdentifier
                    || !target.AllowedOperationNames.Contains(identity.OperationName, StringComparer.Ordinal))
                {
                    return new(OperationProtectionInspectionDisposition.Incompatible);
                }

                var representation = new OperationRetainedRepresentation(new(reader.GetString(11), reader.GetInt32(12)),
                    new(reader.GetString(13), reader.GetInt32(14)), reader.IsDBNull(15) ? null : reader.GetInt32(15));
                members.Add(new(new(identity, reader.GetGuid(0)), target.Header, Timestamp(reader, 1), representation));
            }
        }
        catch (ArgumentException)
        {
            return new(OperationProtectionInspectionDisposition.Incompatible);
        }
        Guid? continuation = members.Count == maximum ? members[^1].Operation.IncarnationId : null;
        return new(OperationProtectionInspectionDisposition.Found, target.Header, members, AfterIncarnationId: continuation);
    }

    private async Task<OperationProtectionAnchorBatch> AnchorPageAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionAnchor request, CancellationToken token)
    {
        List<string> lifecycleIds = await SelectAnchorPageAsync(connection, transaction, request, token).ConfigureAwait(false);
        int anchors = 0;
        int incompatible = 0;
        int skipped = 0;
        foreach (string lifecycleId in lifecycleIds)
        {
            var key = new HeaderKey(request.Resource.Application, request.Resource.Environment, request.Scope, request.Kind, lifecycleId);
            if (!await TryLockAnchorHeaderAsync(connection, transaction, key, token).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            HeaderLookup current = await ReadHeaderAsync(connection, transaction, key, "", token).ConfigureAwait(false);
            if (current.Header is not { } target || target.Header.Reference.DatabaseName != request.DatabaseName
                || target.Header.Reference.Resource != request.Resource
                || !SameAllowlist(target.AllowedOperationNames, request.AllowedOperationNames))
            {
                incompatible++;
                continue;
            }
            if (target.Header.State != OperationProtectionState.ClosedPendingAnchor)
            {
                continue;
            }

            DateTimeOffset observed = await ObserveTimeAsync(connection, transaction, token).ConfigureAwait(false);
            if (!FitsTail(observed, target.Header.Policy))
            {
                incompatible++;
                continue;
            }
            await WriteAnchorAsync(connection, transaction, target, observed, token).ConfigureAwait(false);
            anchors++;
        }

        string? continuation = lifecycleIds.Count == request.MaximumRows ? lifecycleIds[^1] : null;
        return new(anchors, incompatible, continuation, lifecycleIds.Count, skipped);
    }

    private async Task<List<string>> SelectAnchorPageAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionAnchor request, CancellationToken token)
    {
        // Select exactly the candidate window before touching locks so occupied rows do not turn this into a table-wide hunt.
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT lifecycle_id FROM {settings.Protection}
            WHERE application = @application AND environment = @environment AND scope = @scope AND protection_kind = @kind
                AND authority_database = @database AND resource_type = @resource_type AND resource_identifier = @resource_identifier
                AND closed_recorded_at IS NOT NULL AND release_observed_at IS NULL
                AND (@after IS NULL OR lifecycle_id > @after)
            ORDER BY lifecycle_id
            LIMIT @maximum
            """);
        AddKindScope(command, request.Resource.Application, request.Resource.Environment, request.Scope, request.Kind);
        AddResource(command, request.DatabaseName, request.Resource.ResourceType, request.Resource.ResourceIdentifier);
        Parameter(command, "after", DbType.String, request.AfterLifecycleId);
        Parameter(command, "maximum", DbType.Int32, request.MaximumRows);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var candidates = new List<string>(request.MaximumRows);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            candidates.Add(reader.GetString(0));
        }
        return candidates;
    }

    private async Task<bool> TryLockAnchorHeaderAsync(DbConnection connection, DbTransaction transaction, HeaderKey key,
        CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT true FROM {settings.Protection}
            WHERE application = @application AND environment = @environment AND scope = @scope
                AND protection_kind = @kind AND lifecycle_id = @lifecycle
            FOR UPDATE SKIP LOCKED
            """);
        AddHeaderKey(command, key);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
    }

    private async Task WriteAnchorAsync(DbConnection connection, DbTransaction transaction, StoredHeader target,
        DateTimeOffset observed, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            UPDATE {settings.Protection} SET release_observed_at = @observed
            WHERE protection_id = @protection AND generation_id = @generation
                AND closed_recorded_at IS NOT NULL AND release_observed_at IS NULL
            RETURNING true
            """);
        AddHeaderIdentity(command, target);
        Parameter(command, "observed", DbType.DateTimeOffset, observed);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException("The locked terminal protection could not record its first release observation.");
        }
    }

    private static void ValidateProtectionRead(ILocalTransactionContext context, string? database, int maximum)
    {
        if (database != context.DatabaseName || context.Isolation != TransactionIsolation.ReadCommitted)
        {
            throw new InvalidOperationException("Use the exact authoritative ReadCommitted protection context.");
        }
        if (maximum is < 1 or > MaximumProtectionPage)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), "Use a bounded protection page of one to 256 rows.");
        }
    }
}
