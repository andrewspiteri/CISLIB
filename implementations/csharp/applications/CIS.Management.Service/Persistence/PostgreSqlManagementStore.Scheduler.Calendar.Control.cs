using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;

namespace CIS.Management.Service.Persistence;

public sealed partial class PostgreSqlManagementStore
{
    private sealed record SchedulerCalendarCursor(string ApplicationId, string TriggerId, long ActiveRevision, long ControlRevision,
        ManagementSchedulerCalendar Calendar, byte[] Body, byte[] Digest, DateTimeOffset Boundary, DateTimeOffset? LastScheduled,
        DateTimeOffset? NextDue, DateTimeOffset LastScan, bool Paused, bool Resumed, string? PauseReason,
        string? DesignatedApplicationId, string? DesignatedTaskId, string? PredecessorRunId, bool PredecessorHandled,
        long? SupersededCount, long LogicalBytes);

    private sealed record SchedulerCalendarControl(SchedulerCalendarCursor? Cursor = null, long PreviousBytes = 0, string? Code = null);

    private async Task<SchedulerCalendarControl> PrepareSchedulerCalendarControlAsync(DbConnection connection, DbTransaction transaction,
        string applicationId, string triggerId, long revision, long change, ManagementCapabilityKey provider, string state,
        string? payload, ManagementSchedulerOptions selected, ManagementSchedulerCatalogState catalog, string now,
        long additionalBytes, CancellationToken token)
    {
        SchedulerCalendarCursor? before = await ReadSchedulerCalendarCursorAsync(connection, transaction, applicationId, triggerId, token);
        if (!ManagementSchedulerCalendarProvider.IsCalendar(provider))
        {
            return before is null ? new() : new(before with
            {
                Paused = true,
                PauseReason = "providerChanged",
                ControlRevision = change
            }, before.LogicalBytes);
        }
        DateTimeOffset instant = ParseCalendarTimestamp(now);
        if (state != "enabled")
        {
            return before is null ? new() : new(before with
            {
                Paused = true,
                PauseReason = state,
                ControlRevision = change,
                LastScan = instant
            }, before.LogicalBytes);
        }
        if (selected.CalendarAuthentication is null)
        {
            return new(Code: "management.scheduler.calendar_authentication_unavailable");
        }
        ManagementSchedulerCalendar calendar;
        try
        {
            calendar = ManagementSchedulerCalendarProvider.ReadSettings(payload ?? "", provider);
        }
        catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new(Code: "management.scheduler.calendar_invalid");
        }
        byte[] body = ManagementSchedulerWire.EncodeRequest(calendar);
        byte[] digest = SHA256.HashData(body);
        bool changed = before is null || !digest.AsSpan().SequenceEqual(before.Digest);
        string? designatedApplication = before?.DesignatedApplicationId;
        string? designatedTask = before?.DesignatedTaskId;
        if (calendar.Form == "fixedDelay")
        {
            var associations = new List<(string Application, string Task)>();
            await using DbCommand tasks = ManagementSql.Command(connection, transaction, $"""
                SELECT t.application_id,t.task_id FROM {Table("scheduler_task")} t
                LEFT JOIN {Table("scheduler_task_revision")} active ON active.application_id=t.application_id
                    AND active.task_id=t.task_id AND active.revision=t.active_revision
                WHERE t.state<>'retired' AND (t.trigger_application_id=@app AND t.trigger_id=@trigger
                    OR active.trigger_application_id=@app AND active.trigger_id=@trigger)
                ORDER BY t.application_id,t.task_id LIMIT 2 FOR UPDATE OF t
                """, ("app", Guid.Parse(applicationId)), ("trigger", Guid.Parse(triggerId)));
            await using DbDataReader reader = await tasks.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                associations.Add((reader.GetGuid(0).ToString("D"), reader.GetGuid(1).ToString("D")));
            }
            if (designatedTask is null && associations.Count != 1
                || designatedTask is not null && associations.Any(item => item.Application != designatedApplication || item.Task != designatedTask))
            {
                return new(Code: "management.scheduler.fixed_delay_task_required");
            }
            if (designatedTask is null)
            {
                designatedApplication = associations[0].Application;
                designatedTask = associations[0].Task;
            }
        }
        else if (before?.PredecessorRunId is not null && before.Calendar.Form == "fixedDelay")
        {
            return new(Code: "management.scheduler.fixed_delay_predecessor_retained");
        }
        DateTimeOffset boundary = before?.Boundary ?? instant;
        DateTimeOffset? last = before?.LastScheduled;
        DateTimeOffset? next = before?.NextDue;
        bool resumed = before?.Paused ?? false;
        string? reason = null;
        if (changed && calendar.Form != "fixedDelay")
        {
            boundary = instant;
            last = null;
            next = ManagementSchedulerCalendarEvaluator.NextAfter(calendar, instant);
        }
        else if (calendar.Form == "fixedDelay")
        {
            if (before is null)
            {
                next = ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, null, false, false, false);
            }
            else if (before.Paused && before.PauseReason is "terminalFailure" or "terminalCancellation")
            {
                boundary = instant;
                next = ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, null, false, false, true);
                resumed = false;
            }
            else if (changed)
            {
                // Established predecessor completion is read by production under the same original locks.
                next = before.PredecessorRunId is null
                    ? ManagementSchedulerCalendarEvaluator.FixedDelayNext(calendar, boundary, null, false, false, false) : null;
            }
        }
        long bytes = body.LongLength + 1024;
        if (bytes - (before?.LogicalBytes ?? 0) + additionalBytes > catalog.QuotaBytes!.Value - catalog.UsedBytes)
        {
            return new(Code: "management.scheduler.capacity_exceeded");
        }
        return new(new(applicationId, triggerId, revision, change, calendar, body, digest, boundary, last, next, instant,
            false, resumed, reason, designatedApplication, designatedTask, before?.PredecessorRunId,
            before?.PredecessorHandled ?? false, changed && before?.NextDue <= instant ? null : 0, bytes), before?.LogicalBytes ?? 0);
    }

    private async Task PersistSchedulerCalendarControlAsync(DbConnection connection, DbTransaction transaction,
        SchedulerCalendarControl prepared, CancellationToken token)
    {
        if (prepared.Cursor is not { } cursor)
        {
            return;
        }
        await ExecuteSchedulerAsync(connection, transaction, $"""
            INSERT INTO {Table("scheduler_calendar")}(application_id,trigger_id,active_revision,control_revision,
                calendar_body,calendar_digest,boundary_utc,last_scheduled_utc,next_due_utc,last_scan_utc,last_scheduled_text,next_due_text,paused,resumed,pause_reason,
                designated_application_id,designated_task_id,predecessor_run_id,predecessor_handled,superseded_count,logical_bytes)
            VALUES(@app,@trigger,@revision,@control,@body,@digest,CAST(@boundary AS timestamptz),CAST(@last AS timestamptz),
                CAST(@next AS timestamptz),CAST(@scan AS timestamptz),@last,@next,@paused,@resumed,@reason,CAST(@task_app AS uuid),
                CAST(@task AS uuid),CAST(@predecessor AS uuid),@handled,CAST(@superseded AS bigint),@bytes)
            ON CONFLICT(application_id,trigger_id) DO UPDATE SET active_revision=EXCLUDED.active_revision,
                control_revision=EXCLUDED.control_revision,calendar_body=EXCLUDED.calendar_body,calendar_digest=EXCLUDED.calendar_digest,
                boundary_utc=EXCLUDED.boundary_utc,last_scheduled_utc=EXCLUDED.last_scheduled_utc,next_due_utc=EXCLUDED.next_due_utc,
                last_scheduled_text=EXCLUDED.last_scheduled_text,next_due_text=EXCLUDED.next_due_text,
                last_scan_utc=EXCLUDED.last_scan_utc,paused=EXCLUDED.paused,resumed=EXCLUDED.resumed,pause_reason=EXCLUDED.pause_reason,
                designated_application_id=EXCLUDED.designated_application_id,designated_task_id=EXCLUDED.designated_task_id,
                predecessor_run_id=EXCLUDED.predecessor_run_id,predecessor_handled=EXCLUDED.predecessor_handled,
                superseded_count=EXCLUDED.superseded_count,logical_bytes=EXCLUDED.logical_bytes
            """, token, ("app", Guid.Parse(cursor.ApplicationId)), ("trigger", Guid.Parse(cursor.TriggerId)),
            ("revision", cursor.ActiveRevision), ("control", cursor.ControlRevision), ("body", cursor.Body), ("digest", cursor.Digest),
            ("boundary", CalendarTimestamp(cursor.Boundary)), ("last", CalendarTimestamp(cursor.LastScheduled)),
            ("next", CalendarTimestamp(cursor.NextDue)), ("scan", CalendarTimestamp(cursor.LastScan)), ("paused", cursor.Paused),
            ("resumed", cursor.Resumed), ("reason", cursor.PauseReason), ("task_app", cursor.DesignatedApplicationId),
            ("task", cursor.DesignatedTaskId), ("predecessor", cursor.PredecessorRunId), ("handled", cursor.PredecessorHandled),
            ("superseded", cursor.SupersededCount), ("bytes", cursor.LogicalBytes));
        if (cursor.LogicalBytes != prepared.PreviousBytes)
        {
            await ChargeSchedulerAsync(connection, transaction, cursor.LogicalBytes - prepared.PreviousBytes, token);
        }
    }

    private async Task<SchedulerCalendarCursor?> ReadSchedulerCalendarCursorAsync(DbConnection connection, DbTransaction transaction,
        string applicationId, string triggerId, CancellationToken token, bool write = true)
    {
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            SELECT active_revision,control_revision,calendar_body,calendar_digest,boundary_utc,last_scheduled_utc,next_due_utc,last_scan_utc,
                paused,resumed,pause_reason,designated_application_id,designated_task_id,predecessor_run_id,predecessor_handled,superseded_count,logical_bytes,
                last_scheduled_text,next_due_text
            FROM {Table("scheduler_calendar")} WHERE application_id=@app AND trigger_id=@trigger
            """ + (write ? " FOR UPDATE" : ""), ("app", Guid.Parse(applicationId)), ("trigger", Guid.Parse(triggerId)));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }
        byte[] body = reader.GetFieldValue<byte[]>(2);
        ManagementSchedulerCalendar calendar = ManagementSchedulerWire.DecodeRequest<ManagementSchedulerCalendar>(body)
            ?? throw new ManagementSchemaException("The retained calendar is unreadable.");
        if (!SHA256.HashData(body).AsSpan().SequenceEqual(reader.GetFieldValue<byte[]>(3)))
        {
            throw new ManagementSchemaException("The retained calendar digest disagrees with its original bytes.");
        }
        return new(applicationId, triggerId, reader.GetInt64(0), reader.GetInt64(1), calendar, body, reader.GetFieldValue<byte[]>(3),
            new(reader.GetDateTime(4)), reader.IsDBNull(17) ? null : ParseExactCalendarTimestamp(reader.GetString(17)),
            reader.IsDBNull(18) ? null : ParseExactCalendarTimestamp(reader.GetString(18)), new(reader.GetDateTime(7)),
            reader.GetBoolean(8), reader.GetBoolean(9), reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetGuid(11).ToString("D"), reader.IsDBNull(12) ? null : reader.GetGuid(12).ToString("D"),
            reader.IsDBNull(13) ? null : reader.GetGuid(13).ToString("D"), reader.GetBoolean(14),
            reader.IsDBNull(15) ? null : reader.GetInt64(15), reader.GetInt64(16));
    }

    private async Task<bool> SchedulerCalendarTaskAssociationAllowedAsync(DbConnection connection, DbTransaction transaction,
        string applicationId, string taskId, ManagementSchedulerTriggerReference source, CancellationToken token)
    {
        SchedulerCalendarCursor? cursor = await ReadSchedulerCalendarCursorAsync(connection, transaction, source.ApplicationId, source.TriggerId, token);
        return cursor is null || cursor.Calendar.Form != "fixedDelay" || cursor.DesignatedTaskId is null
            || cursor.DesignatedApplicationId == applicationId && cursor.DesignatedTaskId == taskId;
    }

    private static DateTimeOffset ParseCalendarTimestamp(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseExactCalendarTimestamp(string value)
        => ManagementWire.IsTimestamp(value)
            ? DateTimeOffset.ParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : throw new ManagementSchemaException("The exact intended calendar instant is unreadable.");
    private static string? CalendarTimestamp(DateTimeOffset? value)
        => value is { } instant ? ManagementSchedulerCalendarProvider.Timestamp(instant) : null;
}
