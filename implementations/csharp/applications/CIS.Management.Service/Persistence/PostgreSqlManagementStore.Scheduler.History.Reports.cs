using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Management.Service.Configuration;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    internal Task<SchedulerReportEffect> ReportSchedulerAttemptAsync(ILocalTransactionContext context, string applicationId,
        string runId, string attemptId, SchedulerWorkerAuthority worker, ManagementSchedulerAttemptReport report,
        ManagementSchedulerOptions selected, CancellationToken token, bool historical = false)
    {
        byte[] reportBody = ManagementSchedulerWire.EncodeRequest(report, selected.WireLimits);
        byte[] digest = SHA256.HashData(reportBody);
        return SchedulerHistoryWriteAsync(context, selected, async (connection, transaction, next) =>
        {
            Guid app = Guid.Parse(applicationId);
            Guid run = Guid.Parse(runId);
            SchedulerPendingRunControl? control = await ReadSchedulerRunControlLockedAsync(connection, transaction, app, run, selected, next);
            SchedulerHistoryAttempt? original = control is null ? null
                : await ReadSchedulerHistoryAttemptAsync(connection, transaction, run, Guid.Parse(attemptId), selected, next);
            if (control is null || original is null || !SchedulerOwnerMatches(worker, original.Value.Executor)
                || worker.RegistrationId != original.Value.RegistrationId || worker.Build != original.Value.Build
                || !await SchedulerHistoryWorkerValidAsync(connection, transaction, worker,
                    !historical && report.Phase is ("progress" or "entered"), next))
            {
                return new SchedulerReportEffect(null, "management.scheduler.report_denied");
            }
            long sequence = long.Parse(report.Sequence, CultureInfo.InvariantCulture);
            string now = await SchedulerNowAsync(connection, transaction, next);
            bool committed = report.Phase == "settled" && report.BusinessCompletion == "committed"
                && report.BusinessOutcome is "succeeded" or "failed" or "cancelled";
            bool establishedOriginal = original.Value.BusinessCompletion == "committed"
                && original.Value.BusinessOutcome is "succeeded" or "failed" or "cancelled";
            bool previouslyEntered = original.Value.CallbackEntered == true || original.Value.EnteredAtUtc is not null;
            bool entryEstablished = report.Phase == "entered"
                || report.Phase == "settled" && report.CallbackEntered == true;
            if (report.CallbackEntered == false && (previouslyEntered || establishedOriginal || committed)
                || original.Value.CallbackEntered == false && (entryEstablished || committed))
            {
                return new(null, "management.scheduler.report_invalid");
            }
            if (report.CallbackEntered == false)
            {
                // A typed resolver can establish this original producer without rewriting
                // the old attempt body. Do not let a later no-entry claim contradict it.
                await using DbCommand producer = ManagementSql.Command(connection, transaction, $"""
                    SELECT convert_from(provenance_body,'UTF8')::jsonb->>'attemptId'
                    FROM {Table("scheduler_run")} WHERE run_id=@run
                        AND convert_from(provenance_body,'UTF8')::jsonb->>'state'='established'
                    """, ("run", run));
                if (await producer.ExecuteScalarAsync(next) as string == attemptId)
                {
                    return new(null, "management.scheduler.report_invalid");
                }
            }
            bool originalCleanup = establishedOriginal && report.Phase == "settled" && report.CallbackSettled == true
                && report.BusinessCompletion == "unknown";
            bool entryKnowledgeResolution = !committed && !establishedOriginal && original.Value.State == "settled"
                && original.Value.CallbackSettled == true && original.Value.CallbackEntered is null
                && report.Phase == "settled" && report.CallbackSettled == true && report.CallbackEntered is not null;
            bool currentNoEntryResolution = entryKnowledgeResolution && original.Value.Number == control.Run.AttemptCount
                && control.Run.State == "outcomeUnknown" && report.CallbackEntered == false
                && report.BusinessCompletion == "notCommitted";
            bool plainEntry = report.Phase == "entered" && sequence == 2
                && report.BusinessCompletion is null && report.BusinessOutcome is null && report.CallbackSettled is null
                && report.CleanupSucceeded is null && report.Progress is null && report.SummaryJson is null && report.DurationMs is null;
            bool lateEntry = plainEntry && sequence < original.Sequence;
            bool historicalEntry = historical && plainEntry
                && (lateEntry || sequence == original.Sequence && previouslyEntered
                    || original.Value.Sequence == "1" && original.Sequence == 0 && original.ReportDigest is null && worker.RegistrationClosed);
            bool historicalProgress = historical && report.Phase == "progress" && original.Value.EnteredAtUtc is not null
                && report.Progress is not null && report.BusinessCompletion is null && report.BusinessOutcome is null
                && report.CallbackSettled is null && report.CleanupSucceeded is null && report.SummaryJson is null && report.DurationMs is null;
            if ((historicalEntry || historicalProgress) && original.Value.State is not ("admitted" or "running" or "interrupted" or "settled"))
            {
                return new(null, "management.scheduler.report_invalid");
            }
            if (historical && (report.Phase == "entered" && !historicalEntry || report.Phase == "progress" && !historicalProgress))
            {
                return new(null, "management.scheduler.report_invalid");
            }
            bool lateCleanup = report.Phase == "settled" && sequence == 4 && sequence < original.Sequence
                && report.CallbackSettled == true && report.BusinessCompletion == "unknown";
            if (lateEntry && original.Value.EnteredAtUtc is { } enteredAt)
            {
                return enteredAt == report.ObservedAtUtc
                    ? new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence, original.Value.Sequence, "replayed", original.Value.ReceivedAtUtc!))
                    : new(null, "management.scheduler.sequence_conflict");
            }
            if (committed && original.TerminalSequence == sequence)
            {
                return original.TerminalDigest is not null && CryptographicOperations.FixedTimeEquals(original.TerminalDigest, digest)
                    ? new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence,
                        original.Value.Sequence, "replayed", original.TerminalReceivedAt!))
                    : new(null, "management.scheduler.sequence_conflict");
            }
            if (committed && original.TerminalSequence is { } terminalSequence && sequence < terminalSequence)
            {
                // A small original business intent can arrive after the actual cleanup.
                // Confirm the already established identical business fact without replacing
                // newer observations, summaries, cleanup, digests or accounting.
                if (sequence == 3 && report.CallbackSettled == false && report.CleanupSucceeded is null
                    && report.Progress is null && report.SummaryJson is null && report.DurationMs is null
                    && establishedOriginal && original.Value.BusinessOutcome == report.BusinessOutcome)
                {
                    return new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence,
                        original.Value.Sequence, "replayed", original.TerminalReceivedAt!));
                }
                return new(null, "management.scheduler.sequence_obsolete");
            }
            if (sequence == original.Sequence)
            {
                return original.ReportDigest is not null && CryptographicOperations.FixedTimeEquals(original.ReportDigest, digest)
                    ? new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence, report.Sequence, "replayed", original.Value.ReceivedAtUtc!))
                    : new(null, "management.scheduler.sequence_conflict");
            }
            if (report.Phase == "progress" && sequence < original.Sequence && report.BusinessCompletion is null
                && report.BusinessOutcome is null && report.CallbackSettled is null && report.CleanupSucceeded is null
                && report.SummaryJson is null && report.DurationMs is null)
            {
                // An older optional sample cannot displace a newer accepted observation.
                // Its original entry responsibility is retained separately in the same intent.
                return new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence,
                    original.Value.Sequence, "replayed", original.Value.ReceivedAtUtc ?? original.Value.AdmittedAtUtc));
            }
            if (sequence < original.Sequence && !committed && !lateEntry && !lateCleanup)
            {
                return new(null, "management.scheduler.sequence_obsolete");
            }
            if (original.Sequence == long.MaxValue && !committed)
            {
                return new(null, "management.scheduler.sequence_exhausted");
            }
            if (original.Value.AdmissionKind == "terminalReconciliation"
                || original.Value.State == "settled" && !committed && !originalCleanup && !lateEntry && !lateCleanup && !historicalProgress && !entryKnowledgeResolution
                || report.BusinessCompletion is not (null or "committed" or "notCommitted" or "unknown"))
            {
                return new(null, "management.scheduler.report_invalid");
            }
            ManagementSchedulerRunCapsule? capsule = await ReadSchedulerHistoryCapsuleAsync(connection, transaction, app, run, selected, next);
            if (capsule is null)
            {
                return new(null, "management.scheduler.history_expired");
            }
            ManagementCapabilityDefinition? job = await ReadSchedulerHistoryDefinitionAsync(connection, transaction, capsule.Job, next);
            if (report.SummaryJson is not null)
            {
                using JsonDocument summary = JsonDocument.Parse(report.SummaryJson);
                if (job?.ResultSummaryShape is null || !ManagementConfigurationStructure.ValidateComplete(job.ResultSummaryShape, summary.RootElement).Valid)
                {
                    return new(null, "management.scheduler.summary_invalid");
                }
            }
            if (report.Phase == "progress" && original.Value.State != "running" && !historicalProgress
                || report.Phase == "entered" && original.Value.State != "admitted" && !lateEntry)
            {
                return new(null, "management.scheduler.report_transition_invalid");
            }
            if (report.Phase == "progress" && original.LastProgressAt is { } progress
                && DateTime.Parse(now, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal) - progress < TimeSpan.FromSeconds(5))
            {
                return new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence,
                    original.Value.Sequence, "replayed", original.Value.ReceivedAtUtc ?? original.Value.AdmittedAtUtc));
            }
            if (control.Run.State is "succeeded" or "failed" or "cancelled" && committed
                && control.Run.BusinessOutcome is not null && control.Run.BusinessOutcome != report.BusinessOutcome)
            {
                return new(null, "management.scheduler.original_outcome_conflict");
            }
            long accepted = Math.Max(sequence, original.Sequence);
            ManagementSchedulerAttempt attempt = original.Value with
            {
                Sequence = accepted.ToString(CultureInfo.InvariantCulture),
                State = report.Phase switch
                {
                    "entered" or "progress" => "running",
                    "settled" => "settled",
                    _ => "interrupted"
                },
                EnteredAtUtc = report.Phase == "entered" ? report.ObservedAtUtc : original.Value.EnteredAtUtc,
                SettledAtUtc = report.CallbackSettled == true ? now : original.Value.SettledAtUtc,
                BusinessCompletion = originalCleanup ? original.Value.BusinessCompletion : report.BusinessCompletion ?? original.Value.BusinessCompletion,
                BusinessOutcome = originalCleanup ? original.Value.BusinessOutcome : report.BusinessOutcome ?? original.Value.BusinessOutcome,
                CallbackSettled = original.Value.CallbackSettled == true ? true : report.CallbackSettled ?? original.Value.CallbackSettled,
                CleanupSucceeded = original.Value.CleanupSucceeded == true ? true : report.CleanupSucceeded ?? original.Value.CleanupSucceeded,
                CallbackEntered = entryEstablished ? true : report.CallbackEntered ?? original.Value.CallbackEntered,
                SummaryJson = report.SummaryJson ?? original.Value.SummaryJson,
                DurationMs = report.DurationMs ?? original.Value.DurationMs,
                Progress = report.Phase == "progress" ? report.Progress ?? original.Value.Progress : original.Value.Progress,
                ObservedAtUtc = report.ObservedAtUtc,
                ReceivedAtUtc = now
            };
            if (historicalEntry || historicalProgress)
            {
                attempt = attempt with
                {
                    State = original.Value.State is "admitted" or "running" ? "interrupted" : original.Value.State,
                    BusinessCompletion = original.Value.BusinessCompletion,
                    BusinessOutcome = original.Value.BusinessOutcome
                };
            }
            if (lateEntry)
            {
                attempt = original.Value with
                {
                    EnteredAtUtc = report.ObservedAtUtc,
                    CallbackEntered = true
                };
            }
            else if (lateCleanup)
            {
                attempt = original.Value with
                {
                    State = "settled",
                    BusinessCompletion = establishedOriginal ? original.Value.BusinessCompletion : "unknown",
                    BusinessOutcome = establishedOriginal ? original.Value.BusinessOutcome : report.BusinessOutcome ?? original.Value.BusinessOutcome,
                    CallbackSettled = true,
                    CleanupSucceeded = attempt.CleanupSucceeded,
                    CallbackEntered = attempt.CallbackEntered,
                    SettledAtUtc = original.Value.SettledAtUtc ?? now
                };
            }
            else if (entryKnowledgeResolution)
            {
                // A newer truthful observation may resolve old omitted knowledge without
                // replaying cleanup or replacing a later business/progress observation.
                attempt = original.Value with
                {
                    Sequence = accepted.ToString(CultureInfo.InvariantCulture),
                    CallbackEntered = report.CallbackEntered,
                    BusinessCompletion = report.CallbackEntered == false ? "notCommitted" : original.Value.BusinessCompletion,
                    BusinessOutcome = currentNoEntryResolution ? report.BusinessOutcome ?? original.Value.BusinessOutcome : original.Value.BusinessOutcome,
                    ObservedAtUtc = report.ObservedAtUtc,
                    ReceivedAtUtc = now
                };
            }
            else if (sequence < original.Sequence)
            {
                // An older terminal fact can resolve uncertainty, but cannot replace a newer
                // progress snapshot, summary, worker clock or already established cleanup.
                attempt = original.Value with
                {
                    State = "settled",
                    BusinessCompletion = "committed",
                    BusinessOutcome = report.BusinessOutcome,
                    CallbackSettled = attempt.CallbackSettled,
                    CleanupSucceeded = attempt.CleanupSucceeded,
                    CallbackEntered = attempt.CallbackEntered,
                    SettledAtUtc = original.Value.SettledAtUtc ?? (report.CallbackSettled == true ? now : null)
                };
            }
            byte[] body = ManagementSchedulerWire.EncodeResponse(attempt, selected.WireLimits);
            int retainedReportBytes = sequence >= original.Sequence ? reportBody.Length : original.ReportBytes;
            long charge = checked(body.LongLength + retainedReportBytes + SchedulerAttemptRowBytes);
            long delta = charge - original.LogicalBytes;
            if (body.Length + retainedReportBytes > control.RecordByteLimit || delta > control.OrdinaryReservedBytes)
            {
                return new(null, "management.scheduler.capacity_exceeded");
            }
            await ExecuteSchedulerAsync(connection, transaction, $"""
                UPDATE {Table("scheduler_attempt")} SET body=@body,
                    report_body=CASE WHEN @replace THEN CAST(@report AS bytea) ELSE report_body END,
                    report_digest=CASE WHEN @replace THEN @digest ELSE report_digest END,
                    report_sequence=@sequence,logical_bytes=@bytes,
                    terminal_sequence=CASE WHEN @terminal THEN @submitted ELSE terminal_sequence END,
                    terminal_digest=CASE WHEN @terminal THEN @digest ELSE terminal_digest END,
                    terminal_received_at=CASE WHEN @terminal THEN CAST(@now AS timestamptz) ELSE terminal_received_at END,
                    last_progress_at=CASE WHEN @progress THEN CAST(@now AS timestamptz) ELSE last_progress_at END
                    WHERE run_id=@run AND attempt_id=@attempt;
                UPDATE {Table("scheduler_run")} SET ordinary_reserved_bytes=ordinary_reserved_bytes-@delta,
                    logical_bytes=logical_bytes-@delta,business_attempts_used=business_attempts_used+@business WHERE run_id=@run
                """, next, ("body", body), ("replace", sequence >= original.Sequence), ("report", reportBody), ("digest", digest),
                ("sequence", accepted), ("bytes", charge), ("progress", report.Phase == "progress"), ("now", now),
                ("terminal", committed), ("submitted", sequence),
                ("run", run), ("attempt", Guid.Parse(attemptId)), ("delta", delta),
                ("business", entryEstablished && !previouslyEntered
                    && original.Value.Role is ("execution" or "continuation") ? 1 : 0));

            ManagementSchedulerRun updated = control.Run;
            bool established = false;
            if (committed)
            {
                updated = updated with
                {
                    State = report.BusinessOutcome!,
                    BusinessOutcome = report.BusinessOutcome,
                    CompletedAtUtc = control.Run.CompletedAtUtc ?? now,
                    WaitingReason = null,
                    NextAttemptAtUtc = null
                };
                established = true;
            }
            else if (original.Value.Number == control.Run.AttemptCount
                && control.Run.State is not ("succeeded" or "failed" or "cancelled"))
            {
                if (!historicalEntry && !historicalProgress && !lateEntry && !entryKnowledgeResolution)
                {
                    updated = updated with
                    {
                        State = report.Phase is "entered" or "progress" ? "running" : "outcomeUnknown",
                        WaitingReason = report.Phase is "entered" or "progress" ? null : "management.scheduler.original_outcome_unknown"
                    };
                }
                else if ((historicalEntry || historicalProgress) && original.Value.Number == control.Run.AttemptCount
                    && control.Run.State is "admitted" or "running")
                {
                    updated = updated with
                    {
                        State = "outcomeUnknown",
                        WaitingReason = "management.scheduler.original_outcome_unknown"
                    };
                }
                if ((!entryKnowledgeResolution || currentNoEntryResolution) && report.Phase == "settled"
                    && report.BusinessCompletion == "notCommitted" && report.CallbackSettled == true)
                {
                    ManagementSchedulerRetryPolicy retry = await SchedulerHistoryRetryAsync(connection, transaction, capsule, next);
                    int business;
                    await using (DbCommand count = ManagementSql.Command(connection, transaction,
                        $"SELECT business_attempts_used FROM {Table("scheduler_run")} WHERE run_id=@run", ("run", run)))
                    {
                        business = (int)(await count.ExecuteScalarAsync(next))!;
                    }
                    int possibleStarts = business + await SchedulerUnresolvedBusinessStartsAsync(connection, transaction, run, selected, next);
                    bool confirmedNoEntry = attempt.CallbackEntered == false && attempt.EnteredAtUtc is null;
                    bool retryable = confirmedNoEntry || retry.Enabled && possibleStarts < retry.MaximumAttempts;
                    if (retryable && report.BusinessOutcome is "failed" or "deferred" or "busy")
                    {
                        long delay = SchedulerRetryDelayMilliseconds(retry, possibleStarts);
                        updated = updated with
                        {
                            State = "retryPending",
                            WaitingReason = "management.scheduler.retry_waiting",
                            NextAttemptAtUtc = ManagementSql.Timestamp(DateTime.Parse(now, CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal).AddMilliseconds(delay))
                        };
                    }
                    else if (report.BusinessOutcome is "failed" or "cancelled")
                    {
                        updated = updated with
                        {
                            State = report.BusinessOutcome,
                            BusinessOutcome = report.BusinessOutcome,
                            CompletedAtUtc = now,
                            WaitingReason = null,
                            NextAttemptAtUtc = null
                        };
                        established = true;
                    }
                }
            }
            ManagementSchedulerEffectProvenance? provenance = (committed || entryEstablished && establishedOriginal)
                && attempt.Role is ("execution" or "continuation") && (attempt.CallbackEntered == true || attempt.EnteredAtUtc is not null)
                ? new("established", attempt.AttemptId, attempt.Build, attempt.Executor) : null;
            bool settled = await SchedulerHistoryAllSettledAsync(connection, transaction, run, selected, next);
            await UpdateSchedulerHistoryRunAsync(connection, transaction, run, updated, control, selected, next,
                established: established ? true : null, settled: settled, provenance: provenance);
            return new(new(worker.RegistrationId, "scheduler-attempt", report.Sequence,
                accepted.ToString(CultureInfo.InvariantCulture), "accepted", now));
        }, token);
    }

    internal static long SchedulerRetryDelayMilliseconds(ManagementSchedulerRetryPolicy retry, int businessAttempts)
    {
        if (businessAttempts is < 0 or > ManagementSchedulerLimits.MaximumAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(businessAttempts));
        }
        long initial = long.Parse(retry.InitialDelayMs, NumberStyles.None, CultureInfo.InvariantCulture);
        long maximum = long.Parse(retry.MaximumDelayMs, NumberStyles.None, CultureInfo.InvariantCulture);
        if (initial < 5000 || initial > maximum || maximum > 60000)
        {
            throw new ArgumentException("Preserve the captured finite retry timing profile.", nameof(retry));
        }
        int exponent = Math.Max(0, businessAttempts - 1);
        return Math.Min(maximum, initial * (1L << exponent));
    }

    private async Task<bool> SchedulerHistoryAllSettledAsync(DbConnection connection, DbTransaction transaction,
        Guid run, ManagementSchedulerOptions selected, CancellationToken token)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction,
            $"SELECT body FROM {Table("scheduler_attempt")} WHERE run_id=@run ORDER BY number", ("run", run));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            ManagementSchedulerAttempt? attempt = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(reader.GetFieldValue<byte[]>(0), selected.WireLimits);
            if (attempt is null || attempt.CallbackSettled != true || attempt.CleanupSucceeded != true)
            {
                return false;
            }
        }
        return true;
    }
}
