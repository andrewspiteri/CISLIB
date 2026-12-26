using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    private const int MaximumHeaderChanges = 16;
    private readonly ConditionalWeakTable<ILocalTransactionContext, OperationReference> lockedTargets = new();

    /// <inheritdoc />
    public async Task<OperationProtectionChangeDisposition> LockTargetAsync(ILocalTransactionContext context,
        ProtectionOperationBinding operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Validate(context, operation.Reference.Identity);
        if (!SupportsLifecycleRetention)
        {
            return OperationProtectionChangeDisposition.Disabled;
        }
        if (!OwnsBinding(context, operation) || operation.Source != ProtectionOperationSource.ExistingLocked
            || lockedTargets.TryGetValue(context, out _))
        {
            return OperationProtectionChangeDisposition.InvalidBinding;
        }

        OperationProtectionChangeDisposition result = await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            OperationReference reference = operation.Reference;
            if (!await CheckLifecycleScopeAsync(connection, transaction, reference.Identity.Application,
                reference.Identity.Environment, reference.Identity.Scope, token).ConfigureAwait(false))
            {
                return OperationProtectionChangeDisposition.Disabled;
            }
            Guid? locked = await LockCommittedOperationAsync(connection, transaction, reference.Identity, reference.IncarnationId,
                exclusive: true, token).ConfigureAwait(false);
            if (locked is null)
            {
                return await ClassifyMissingOperationAsync(connection, transaction, operation, token).ConfigureAwait(false);
            }

            ProtectedOperation? row = await ReadProtectedOperationAsync(connection, transaction, reference.Identity,
                reference.IncarnationId, operation.DatabaseName, token).ConfigureAwait(false);
            return CheckOperationBinding(row, operation) ?? OperationProtectionChangeDisposition.Locked;
        }, cancellationToken).ConfigureAwait(false);
        if (result == OperationProtectionChangeDisposition.Locked)
        {
            lockedTargets.Add(context, operation.Reference);
        }
        return result;
    }

    /// <inheritdoc />
    public Task<OperationProtectionChangeResult> ApplyAsync(ILocalTransactionContext context,
        IReadOnlyList<BoundProtectionChange> changes, ProtectionOperationBinding? operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count is < 1 or > MaximumHeaderChanges)
        {
            throw new ArgumentException("Apply one bounded nonempty protection change set.", nameof(changes));
        }
        if (!SupportsLifecycleRetention)
        {
            return Task.FromResult(RefuseBatch(changes.Count, OperationProtectionChangeDisposition.Disabled));
        }
        if (context.Isolation != TransactionIsolation.ReadCommitted
            || changes.Any(change => change.Reference.DatabaseName != context.DatabaseName)
            || (operation is not null && !OwnsBinding(context, operation))
            || (operation?.Source == ProtectionOperationSource.ExistingLocked
                && (!lockedTargets.TryGetValue(context, out OperationReference? locked) || locked != operation.Reference))
            || changes.Any(change => change.Kind != OperationProtectionChangeKind.CloseAndRelease
                && !MatchesOperation(change, operation)))
        {
            return Task.FromResult(RefuseBatch(changes.Count, OperationProtectionChangeDisposition.InvalidBinding));
        }

        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            bool fresh = operation is { Source: ProtectionOperationSource.OwnPrepared }
                && OperationAdmission.FindExecution(context, operation.Reference) is { Prepared: true }
                && changes.Count == 1 && changes[0].Kind != OperationProtectionChangeKind.CloseAndRelease;
            if (fresh && (!settings.UsePreparedSchema
                || fencedClaims.TryGetValue(context, out FencedClaim? claim) && claim.Lifecycle && claim.Identity == operation!.Reference.Identity))
            {
                return await AttachFreshAsync(connection, transaction, changes[0], operation!, token).ConfigureAwait(false);
            }

            foreach (var owner in changes.Select(change =>
                (change.Reference.Resource.Application, change.Reference.Resource.Environment, change.Reference.Scope))
                .Distinct().OrderBy(owner => owner.Application, StringComparer.Ordinal)
                .ThenBy(owner => owner.Environment, StringComparer.Ordinal).ThenBy(owner => owner.Scope, StringComparer.Ordinal))
            {
                if (!await CheckLifecycleScopeAsync(connection, transaction, owner.Application, owner.Environment, owner.Scope, token)
                    .ConfigureAwait(false))
                {
                    return RefuseBatch(changes.Count, OperationProtectionChangeDisposition.Disabled);
                }
            }
            if (fresh)
            {
                return await AttachFreshAsync(connection, transaction, changes[0], operation!, token).ConfigureAwait(false);
            }

            return await ApplyChangesAsync(connection, transaction, changes, operation, token).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task<OperationProtectionChangeResult> ApplyChangesAsync(DbConnection connection, DbTransaction transaction,
        IReadOnlyList<BoundProtectionChange> changes, ProtectionOperationBinding? operation, CancellationToken token)
    {
        BoundProtectionChange[] ordered = changes.OrderBy(change => HeaderKey.From(change.Reference), HeaderKey.Order)
            .ThenBy(change => change.Kind).ToArray();
        ProtectedOperation? row = null;
        if (operation is not null)
        {
            OperationReference target = operation.Reference;
            row = await ReadProtectedOperationAsync(connection, transaction, target.Identity, target.IncarnationId,
                operation.DatabaseName, token).ConfigureAwait(false);
            if (CheckOperationBinding(row, operation) is { } refused)
            {
                return RefuseBatch(ordered.Length, refused);
            }
        }

        bool confirmation = operation?.Source == ProtectionOperationSource.ReplayedConfirmation;
        Dictionary<HeaderKey, HeaderLookup> lockedHeaders = await LockHeaderSetAsync(connection, transaction, ordered,
            row, confirmation, token).ConfigureAwait(false);
        if (operation is not null)
        {
            // The operation row and every relevant parent are fixed through this fresh snapshot and later mutation.
            OperationReference target = operation.Reference;
            row = await ReadProtectedOperationAsync(connection, transaction, target.Identity, target.IncarnationId,
                operation.DatabaseName, token).ConfigureAwait(false);
            if (CheckOperationBinding(row, operation) is { } refused)
            {
                return RefuseBatch(ordered.Length, refused);
            }
        }

        var outcomes = new List<OperationProtectionChangeOutcome>(ordered.Length);
        var attached = new HashSet<Guid>(row?.Memberships.Select(member => member.Header.Id) ?? []);
        foreach (BoundProtectionChange change in ordered)
        {
            HeaderKey key = HeaderKey.From(change.Reference);
            HeaderLookup locked = lockedHeaders[key];
            OperationProtectionChangeOutcome outcome;
            if (ValidateHeader(locked, change) is { } refused)
            {
                outcome = new(refused, false);
            }
            else if (change.Kind == OperationProtectionChangeKind.CloseAndRelease)
            {
                outcome = await CloseAsync(connection, transaction, locked.Header!, confirmation, token).ConfigureAwait(false);
            }
            else
            {
                bool terminalPair = confirmation && ordered.Any(companion => companion.Kind == OperationProtectionChangeKind.CloseAndRelease
                    && companion.Reference == change.Reference);
                outcome = await AttachAsync(connection, transaction, locked.Header!, operation!, row!, attached, terminalPair, token)
                    .ConfigureAwait(false);
            }

            outcomes.Add(outcome);
            if (!outcome.RequestedGuaranteeSatisfied)
            {
                break;
            }
        }
        return CompleteBatch(ordered.Length, outcomes);
    }

    private async Task<Dictionary<HeaderKey, HeaderLookup>> LockHeaderSetAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionChange[] changes, ProtectedOperation? row, bool confirmation, CancellationToken token)
    {
        var requested = new Dictionary<HeaderKey, HeaderLock>();
        if (row is not null)
        {
            foreach (StoredMembership member in row.Memberships)
            {
                requested.Add(HeaderKey.From(member.Header.Header.Reference), new(false, null));
            }
        }
        foreach (BoundProtectionChange change in changes)
        {
            HeaderKey key = HeaderKey.From(change.Reference);
            requested.TryGetValue(key, out HeaderLock? prior);
            bool create = !confirmation && change.Kind == OperationProtectionChangeKind.CreateAndAttach && change.CreationPolicy is not null;
            bool exclusive = !confirmation && (create || change.Kind == OperationProtectionChangeKind.CloseAndRelease);
            requested[key] = new(exclusive || prior?.Exclusive == true, create ? change : prior?.Create);
        }

        var locked = new Dictionary<HeaderKey, HeaderLookup>(requested.Count);
        foreach ((HeaderKey key, HeaderLock plan) in requested.OrderBy(entry => entry.Key, HeaderKey.Order))
        {
            if (plan.Create is { } create)
            {
                HeaderLookup inserted = await InsertHeaderAsync(connection, transaction, create, token).ConfigureAwait(false);
                if (inserted.Exists)
                {
                    locked.Add(key, inserted);
                    continue;
                }
            }

            // A separate statement sees the committed winner of an insert conflict under ReadCommitted.
            string lockClause = plan.Exclusive ? "FOR UPDATE" : "FOR SHARE";
            locked.Add(key, await ReadHeaderAsync(connection, transaction, key, lockClause, token).ConfigureAwait(false));
        }
        return locked;
    }

    private async Task<OperationProtectionChangeOutcome> AttachAsync(DbConnection connection, DbTransaction transaction,
        StoredHeader target, ProtectionOperationBinding operation, ProtectedOperation row, HashSet<Guid> attached,
        bool terminalConfirmation, CancellationToken token)
    {
        OperationProtectionHeader header = target.Header;
        bool exists = attached.Contains(target.Id);
        bool active = header.State == OperationProtectionState.Active;
        if (!active)
        {
            return exists
                ? new(OperationProtectionChangeDisposition.AlreadyAttached, terminalConfirmation, header)
                : new(OperationProtectionChangeDisposition.Closed, false, header);
        }
        if (operation.Source == ProtectionOperationSource.ReplayedConfirmation && (!exists || terminalConfirmation))
        {
            return new(OperationProtectionChangeDisposition.OriginalEvidenceMissing, false, header);
        }

        OperationJournalRecord evidence = row.Record;
        if (evidence.Result is not { } original)
        {
            return exists
                ? new(OperationProtectionChangeDisposition.AlreadyAttached, false, header)
                : new(OperationProtectionChangeDisposition.OriginalEvidenceMissing, false, header);
        }
        if (operation.Source != ProtectionOperationSource.OwnPrepared
            && evidence.Retention!.EffectiveResultUntilUtc is { } expiry && expiry <= evidence.Times.ObservedAtUtc)
        {
            return exists
                ? new(OperationProtectionChangeDisposition.AlreadyAttached, false, header)
                : new(OperationProtectionChangeDisposition.ResultExpired, false, header);
        }
        if (!operation.ReadableResultContracts.Contains(original.Contract) || original.PayloadBytes > operation.MaximumResultBytes
            || !operation.CanReadResult(original))
        {
            return new(OperationProtectionChangeDisposition.Incompatible, false, header);
        }
        if (exists)
        {
            return new(OperationProtectionChangeDisposition.AlreadyAttached, true, header);
        }
        if (!FitsTail(evidence.Times.ObservedAtUtc, header.Policy))
        {
            return new(OperationProtectionChangeDisposition.Incompatible, false, header);
        }
        if (attached.Count >= MaximumMemberships)
        {
            return new(OperationProtectionChangeDisposition.AssociationLimit, false, header);
        }

        await InsertMembershipAsync(connection, transaction, target, operation, evidence.Times.ObservedAtUtc, token).ConfigureAwait(false);
        attached.Add(target.Id);
        return new(OperationProtectionChangeDisposition.Staged, true, header);
    }

    private async Task<OperationProtectionChangeOutcome> CloseAsync(DbConnection connection, DbTransaction transaction,
        StoredHeader target, bool confirmation, CancellationToken token)
    {
        OperationProtectionHeader header = target.Header;
        if (header.State != OperationProtectionState.Active)
        {
            return new(OperationProtectionChangeDisposition.AlreadyClosed, true, header);
        }
        if (confirmation)
        {
            return new(OperationProtectionChangeDisposition.OriginalEvidenceMissing, false, header);
        }

        await using DbCommand command = Command(connection, transaction, $"""
            UPDATE {settings.Protection} SET closed_recorded_at = clock_timestamp()
            WHERE protection_id = @protection AND generation_id = @generation AND closed_recorded_at IS NULL
            RETURNING closed_recorded_at
            """);
        AddHeaderIdentity(command, target);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The locked protection could not stage its terminal closure.");
        }
        return new(OperationProtectionChangeDisposition.Staged, true, header with
        {
            State = OperationProtectionState.ClosedPendingAnchor,
            ClosedRecordedAtUtc = Timestamp(reader, 0)
        });
    }

    private async Task<HeaderLookup> InsertHeaderAsync(DbConnection connection, DbTransaction transaction, BoundProtectionChange change,
        CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            {InsertHeaderSql()}
            RETURNING {HeaderJson("protection")}::text
            """);
        BindHeaderCreation(command, change);
        return await ReadHeaderResultAsync(command, token).ConfigureAwait(false);
    }

    /// <summary>Shares the exact lifecycle uniqueness and creation policy between single and multi-header writes.</summary>
    private string InsertHeaderSql() => $"""
            INSERT INTO {settings.Protection} AS protection
                (application, environment, scope, protection_kind, lifecycle_id, generation_id, authority_database,
                 resource_type, resource_identifier, allowed_operation_names, policy_id, policy_version, retention_format,
                 result_tail_microseconds, duplicate_tail_microseconds)
            VALUES (@application, @environment, @scope, @kind, @lifecycle, @generation, @database, @resource_type,
                @resource_identifier, ARRAY(SELECT jsonb_array_elements_text(CAST(@operations AS jsonb))),
                @policy_id, @policy_version, @format, @result_tail, @duplicate_tail)
            ON CONFLICT (application, environment, scope, protection_kind, lifecycle_id) DO NOTHING
            """;

    /// <summary>Uses the authorized resource, allowed names, generation and retention tails for a new header.</summary>
    private static void BindHeaderCreation(DbCommand command, BoundProtectionChange change)
    {
        ProtectionReference reference = change.Reference;
        OperationProtectionPolicy policy = change.CreationPolicy!;
        AddHeaderKey(command, HeaderKey.From(reference));
        AddResource(command, reference.DatabaseName, reference.Resource.ResourceType, reference.Resource.ResourceIdentifier);
        Parameter(command, "generation", DbType.Guid, reference.GenerationId);
        Parameter(command, "operations", DbType.String, JsonSerializer.Serialize(change.AllowedOperationNames));
        Parameter(command, "policy_id", DbType.String, policy.Contract.Identifier);
        Parameter(command, "policy_version", DbType.Int32, policy.Contract.Version);
        Parameter(command, "format", DbType.Int32, OperationProtectionPolicy.RetentionFormat);
        Parameter(command, "result_tail", DbType.Int64, Microseconds(policy.ResultTail));
        Parameter(command, "duplicate_tail", DbType.Int64, Microseconds(policy.DuplicateTail));
    }

    private async Task InsertMembershipAsync(DbConnection connection, DbTransaction transaction, StoredHeader header,
        ProtectionOperationBinding operation, DateTimeOffset observed, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            WITH bound AS
            (
                UPDATE {settings.Journal}
                SET membership_count = membership_count + 1, authority_database = COALESCE(authority_database, @database),
                    resource_type = COALESCE(resource_type, @resource_type),
                    resource_identifier = COALESCE(resource_identifier, @resource_identifier)
                WHERE incarnation_id = @incarnation AND membership_count < {MaximumMemberships}
                    AND (authority_database IS NULL OR
                        (authority_database = @database AND resource_type = @resource_type AND resource_identifier = @resource_identifier))
                RETURNING incarnation_id
            )
            INSERT INTO {settings.Membership} (incarnation_id, protection_id, generation_id, attached_at)
            SELECT incarnation_id, @protection, @generation, @attached_at FROM bound
            RETURNING true
            """);
        AddHeaderIdentity(command, header);
        AddResource(command, operation.DatabaseName, operation.Resource.ResourceType, operation.Resource.ResourceIdentifier);
        Parameter(command, "incarnation", DbType.Guid, operation.Reference.IncarnationId);
        Parameter(command, "attached_at", DbType.DateTimeOffset, observed);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException("The locked operation could not stage its exact membership and admission count.");
        }
    }

    private async Task<HeaderLookup> ReadHeaderAsync(DbConnection connection, DbTransaction transaction, HeaderKey key,
        string lockClause, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT {HeaderJson("protection")}::text
            FROM {settings.Protection} AS protection
            WHERE application = @application AND environment = @environment AND scope = @scope
                AND protection_kind = @kind AND lifecycle_id = @lifecycle
            {lockClause}
            """);
        AddHeaderKey(command, key);
        return await ReadHeaderResultAsync(command, token).ConfigureAwait(false);
    }

    private static async Task<HeaderLookup> ReadHeaderResultAsync(DbCommand command, CancellationToken token)
    {
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not string json)
        {
            return new(false, null);
        }
        return DecodeHeader(json);
    }

    /// <summary>Decodes the actual persisted header for the same validation on every attachment path.</summary>
    private static HeaderLookup DecodeHeader(string json)
    {
        try
        {
            return new(true, InterpretHeader(JsonSerializer.Deserialize<HeaderData>(json)));
        }
        catch (Exception error) when (error is ArgumentException or OverflowException or JsonException)
        {
            return new(true, null);
        }
    }

    private async Task<OperationProtectionChangeDisposition> ClassifyMissingOperationAsync(DbConnection connection, DbTransaction transaction,
        ProtectionOperationBinding operation, CancellationToken token)
    {
        OperationReference reference = operation.Reference;
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT incarnation_id FROM {settings.Journal}
            WHERE application = @application AND environment = @environment AND scope = @scope
                AND operation_name = @operation AND idempotency_key = @key
                AND (authority_database IS NULL OR
                    (authority_database = @database AND resource_type = @resource_type AND resource_identifier = @resource_identifier))
            """);
        AddIdentity(command, reference.Identity);
        AddResource(command, operation.DatabaseName, operation.Resource.ResourceType, operation.Resource.ResourceIdentifier);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is Guid incarnation && incarnation != reference.IncarnationId
            ? OperationProtectionChangeDisposition.StaleOperation
            : OperationProtectionChangeDisposition.OriginalEvidenceMissing;
    }

    private static OperationProtectionChangeDisposition? ValidateHeader(HeaderLookup locked, BoundProtectionChange change)
    {
        if (!locked.Exists)
        {
            return change.Kind == OperationProtectionChangeKind.CreateAndAttach && change.CreationPolicy is null
                ? OperationProtectionChangeDisposition.Disabled
                : OperationProtectionChangeDisposition.MissingProtection;
        }
        if (locked.Header is not { } target)
        {
            return OperationProtectionChangeDisposition.Incompatible;
        }

        ProtectionReference stored = target.Header.Reference;
        ProtectionReference requested = change.Reference;
        if (stored.DatabaseName != requested.DatabaseName || stored.Resource != requested.Resource
            || stored.Scope != requested.Scope || stored.Kind != requested.Kind || stored.LifecycleId != requested.LifecycleId
            || !SameAllowlist(target.AllowedOperationNames, change.AllowedOperationNames))
        {
            return OperationProtectionChangeDisposition.InvalidBinding;
        }
        if (stored.GenerationId != requested.GenerationId)
        {
            return OperationProtectionChangeDisposition.GenerationMismatch;
        }
        if (change.Kind != OperationProtectionChangeKind.CloseAndRelease
            && (target.Header.Policy.Contract != change.ExpectedPolicy
                || (change.CreationPolicy is { } policy && target.Header.Policy != policy)))
        {
            return OperationProtectionChangeDisposition.PolicyMismatch;
        }
        return null;
    }

    private static OperationProtectionChangeDisposition? CheckOperationBinding(ProtectedOperation? row,
        ProtectionOperationBinding operation)
    {
        if (row is null)
        {
            return OperationProtectionChangeDisposition.OriginalEvidenceMissing;
        }
        OperationJournalRecord record = row.Record;
        bool own = operation.Source == ProtectionOperationSource.OwnPrepared;
        if (record.Reference != operation.Reference || row.OwnClaim != own
            || (record.Resource is { } resource && (resource.ResourceType != operation.Resource.ResourceType
                || resource.ResourceIdentifier != operation.Resource.ResourceIdentifier))
            || (own && (record.Resource is null || operation.Fingerprint is not { } admitted
                || record.Fingerprint is not { } fingerprint || admitted.Contract != fingerprint.Contract
                || !admitted.DigestSpan.SequenceEqual(fingerprint.DigestSpan))))
        {
            return OperationProtectionChangeDisposition.InvalidBinding;
        }
        if (record.IsCorrupt || !record.IsFinalized || record.Retention is not { IsValid: true })
        {
            return OperationProtectionChangeDisposition.Incompatible;
        }
        return null;
    }

    private static bool OwnsBinding(ILocalTransactionContext context, ProtectionOperationBinding operation) =>
        context.DatabaseName == operation.DatabaseName
        && operation.Resource.ResourceType is not null && operation.Resource.ResourceIdentifier is not null
        && operation.Reference.Identity.Application == operation.Resource.Application
        && operation.Reference.Identity.Environment == operation.Resource.Environment
        && Enum.IsDefined(operation.Source);

    private static bool MatchesOperation(BoundProtectionChange change, ProtectionOperationBinding? operation) =>
        operation is not null && change.Reference.DatabaseName == operation.DatabaseName
        && change.Reference.Scope == operation.Reference.Identity.Scope && change.Reference.Resource == operation.Resource
        && change.AllowedOperationNames.Contains(operation.Reference.Identity.OperationName, StringComparer.Ordinal);

    private static bool SameAllowlist(IReadOnlyList<string> captured, IReadOnlyList<string> selected) =>
        captured.Count == selected.Count && captured.All(name => selected.Contains(name, StringComparer.Ordinal));

    private static bool FitsTail(DateTimeOffset observed, OperationProtectionPolicy policy) =>
        policy.DuplicateTail.Ticks <= DateTimeOffset.MaxValue.UtcTicks - observed.UtcTicks;

    private static OperationProtectionChangeResult RefuseBatch(int number, OperationProtectionChangeDisposition first) =>
        CompleteBatch(number, [new(first, false)]);

    private static OperationProtectionChangeResult CompleteBatch(int number, List<OperationProtectionChangeOutcome> outcomes)
    {
        while (outcomes.Count < number)
        {
            outcomes.Add(new(OperationProtectionChangeDisposition.NotApplied, false));
        }
        return new(outcomes);
    }

    private static void AddHeaderKey(DbCommand command, HeaderKey key)
    {
        AddKindScope(command, key.Application, key.Environment, key.Scope, key.Kind);
        Parameter(command, "lifecycle", DbType.String, key.LifecycleId);
    }

    private static void AddKindScope(DbCommand command, string application, string environment, string scope, string kind)
    {
        Parameter(command, "application", DbType.String, application);
        Parameter(command, "environment", DbType.String, environment);
        Parameter(command, "scope", DbType.String, scope);
        Parameter(command, "kind", DbType.String, kind);
    }

    private static void AddHeaderIdentity(DbCommand command, StoredHeader target)
    {
        Parameter(command, "protection", DbType.Guid, target.Id);
        Parameter(command, "generation", DbType.Guid, target.Header.Reference.GenerationId);
    }

    private sealed record HeaderLookup(bool Exists, StoredHeader? Header);

    private sealed record HeaderLock(bool Exclusive, BoundProtectionChange? Create);

    private sealed record HeaderKey(string Application, string Environment, string Scope, string Kind, string LifecycleId)
    {
        internal static readonly IComparer<HeaderKey> Order = Comparer<HeaderKey>.Create((left, right) =>
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            int comparison = CompareUtf8(left.Application, right.Application);
            if (comparison == 0)
            {
                comparison = CompareUtf8(left.Environment, right.Environment);
            }
            if (comparison == 0)
            {
                comparison = CompareUtf8(left.Scope, right.Scope);
            }
            if (comparison == 0)
            {
                comparison = string.CompareOrdinal(left.Kind, right.Kind);
            }
            return comparison == 0 ? string.CompareOrdinal(left.LifecycleId, right.LifecycleId) : comparison;
        });

        internal static HeaderKey From(ProtectionReference reference) => new(
            reference.Resource.Application, reference.Resource.Environment, reference.Scope, reference.Kind, reference.LifecycleId);

        private static int CompareUtf8(string left, string right) =>
            OperationText.Utf8Encoding.GetBytes(left).AsSpan().SequenceCompareTo(OperationText.Utf8Encoding.GetBytes(right));
    }
}
