using System.Data.Common;
using System.Globalization;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Management.Service.Persistence;

internal sealed record SchedulerCalendarSource(string ApplicationId, string TriggerId);
internal sealed record SchedulerCalendarProduction(SchedulerAdmissionEffect? Admission = null, string? Code = null, bool Changed = false);

public sealed partial class PostgreSqlManagementStore
{
    internal Task<ManagementStoreResult<IReadOnlyList<SchedulerCalendarSource>>> ReadSchedulerCalendarSourcesAsync(
        string application, string environment, string? after, CancellationToken token)
        => RunCoreAsync(async (context, _, cancellation) => await context.UseAdoNetAsync(async (connection, transaction, native) =>
        {
            var sources = new List<SchedulerCalendarSource>();
            await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
                SELECT c.application_id,c.trigger_id FROM {Table("scheduler_calendar")} c
                JOIN {Table("scheduler_trigger")} t USING(application_id,trigger_id)
                JOIN {Table("management_application")} a USING(application_id)
                WHERE a.application=@application AND a.environment=@environment AND t.state='enabled' AND NOT c.paused
                    AND (CAST(@after AS uuid) IS NULL OR c.trigger_id>CAST(@after AS uuid))
                ORDER BY c.trigger_id LIMIT 100
                """, ("application", application), ("environment", environment), ("after", after));
            await using DbDataReader reader = await command.ExecuteReaderAsync(native);
            while (await reader.ReadAsync(native))
            {
                sources.Add(new(reader.GetGuid(0).ToString("D"), reader.GetGuid(1).ToString("D")));
            }
            return Candidate<IReadOnlyList<SchedulerCalendarSource>>.Existing(sources.AsReadOnly());
        }, cancellation), token, requireReady: true, requireCleanRead: true);

    internal async Task<SchedulerCalendarProduction> ProduceSchedulerCalendarAsync(ILocalTransactionContext context,
        SchedulerCalendarSource source, ManagementSchedulerActor producer, ManagementSchedulerOptions selected,
        Func<IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<bool>> authorize,
        Func<ManagementSchedulerEventReceipt, IReadOnlyList<ManagementSchedulerRunCapsule>, CancellationToken, Task<long>> outgoing,
        CancellationToken token)
    {
        ManagementSql.RequireContext(context);
        if (authority is not null)
        {
            await authority.ReadAsync(context, true, token);
        }
        SchedulerCalendarCursor? cursor = await context.UseAdoNetAsync(async (connection, transaction, cancellation) =>
        {
            ManagementSchedulerCatalogState catalog = await LockSchedulerCatalogAsync(connection, transaction, cancellation);
            RequireSchedulerCatalog(catalog, selected);
            SchedulerCalendarCursor? current = await ReadSchedulerCalendarCursorAsync(connection, transaction,
                source.ApplicationId, source.TriggerId, cancellation);
            ManagementApplication? actual = await ReadSchedulerApplicationRowAsync(connection, transaction, Guid.Parse(source.ApplicationId), cancellation);
            SchedulerSourceCapture? captured = await ReadSchedulerAdmissionSourceAsync(connection, transaction,
                Guid.Parse(source.ApplicationId), Guid.Parse(source.TriggerId), null, cancellation);
            if (current is null || current.Paused || actual is null || captured is null || captured.CurrentState != "enabled"
                || !ManagementSchedulerCalendarProvider.IsCalendar(captured.Trigger.Definition.Provider)
                || captured.Trigger.Revision != current.ActiveRevision.ToString(CultureInfo.InvariantCulture)
                || producer.Kind != "application" || producer.Application != actual.Application || producer.Environment != actual.Environment
                || actual.Application != EnvironmentOptions.ApplicationName || actual.Environment != EnvironmentOptions.EnvironmentName)
            {
                return null;
            }
            // This is authoritative database time after the original source/cursor locks.
            string now = await SchedulerNowAsync(connection, transaction, cancellation);
            DateTimeOffset databaseNow = ParseCalendarTimestamp(now);
            return current with
            {
                LastScan = databaseNow,
                Resumed = current.Resumed || ManagementSchedulerCalendarEvaluator.HasProductionGap(current.LastScan, databaseNow)
            };
        }, token);
        if (cursor is null)
        {
            return new(Code: "management.scheduler.calendar_unavailable");
        }
        if (cursor.Calendar.Form == "fixedDelay" && cursor.PredecessorRunId is { } predecessor
            && (!cursor.PredecessorHandled || cursor.NextDue is null))
        {
            SchedulerRunPredecessor? settled = await ReadSchedulerPredecessorAsync(context,
                cursor.DesignatedApplicationId!, predecessor, selected, token);
            if (settled is null || settled.IsManual || settled.Run.RunId != predecessor || settled.Run.TaskId != cursor.DesignatedTaskId
                || settled.Run.Trigger.ApplicationId != source.ApplicationId || settled.Run.Trigger.TriggerId != source.TriggerId)
            {
                return new(Code: "management.scheduler.calendar_predecessor_unavailable");
            }
            if (!settled.EstablishedTerminal || settled.Run.CompletedAtUtc is null)
            {
                await SaveSchedulerCalendarCursorAsync(context, cursor with
                {
                    NextDue = null
                }, token);
                return new(Changed: true);
            }
            DateTimeOffset completed = ParseCalendarTimestamp(settled.Run.CompletedAtUtc);
            bool resumedCycle = cursor.Boundary > completed;
            bool failed = settled.Run.State is "failed" or "cancelled";
            DateTimeOffset? next = ManagementSchedulerCalendarEvaluator.FixedDelayNext(cursor.Calendar, cursor.Boundary,
                resumedCycle ? null : completed, failed, false, resumedCycle);
            cursor = cursor with
            {
                NextDue = next,
                PredecessorHandled = true,
                Paused = next is null,
                PauseReason = next is null ? settled.Run.State == "cancelled" ? "terminalCancellation" : "terminalFailure" : null
            };
        }
        if (cursor.Paused || cursor.NextDue is null || cursor.NextDue > cursor.LastScan)
        {
            await SaveSchedulerCalendarCursorAsync(context, cursor with
            {
                Resumed = false
            }, token);
            return new(Changed: true);
        }
        DateTimeOffset due;
        if (cursor.Calendar.Form == "fixedDelay")
        {
            IReadOnlyList<SchedulerActiveTaskCapture> tasks = await context.UseAdoNetAsync((connection, transaction, cancellation)
                => ReadSchedulerAdmissionTasksAsync(connection, transaction, Guid.Parse(source.ApplicationId),
                    Guid.Parse(source.TriggerId), null, cancellation), token);
            if (tasks.Count != 1 || tasks[0].ApplicationId.ToString("D") != cursor.DesignatedApplicationId
                || tasks[0].TaskId.ToString("D") != cursor.DesignatedTaskId)
            {
                await SaveSchedulerCalendarCursorAsync(context, cursor, token);
                return new(Code: "management.scheduler.fixed_delay_task_unavailable", Changed: true);
            }
            due = cursor.NextDue.Value;
        }
        else
        {
            DateTimeOffset after = cursor.NextDue.Value == DateTimeOffset.MinValue ? cursor.NextDue.Value : cursor.NextDue.Value.AddTicks(-1);
            ManagementSchedulerCalendarBatch batch = ManagementSchedulerCalendarEvaluator.EvaluateDue(cursor.Calendar,
                after, cursor.LastScan, cursor.Resumed, 1);
            if (batch.Instants.Count == 0)
            {
                await SaveSchedulerCalendarCursorAsync(context, cursor with
                {
                    NextDue = batch.NextUtc,
                    Resumed = false,
                    SupersededCount = batch.SkippedCount
                }, token);
                return new(Changed: true);
            }
            due = batch.Instants[0];
        }
        string authorityId = authority is null ? throw new InvalidOperationException("Calendar production requires the actual Management authority.")
            : (await authority.ReadAsync(context, true, token)).AuthorityId;
        string eventId = ManagementSchedulerCalendarProvider.EventId(authorityId, producer.Environment!, source.ApplicationId, source.TriggerId, due);
        string timestamp = ManagementSchedulerCalendarProvider.Timestamp(due);
        var input = new SchedulerEventAdmissionInput(source.ApplicationId, source.TriggerId,
            new(1, eventId, timestamp, ManagementSchedulerCalendarProvider.EventContract,
                ManagementSchedulerCalendarProvider.Payload(cursor.Calendar, due), ScheduledAtUtc: timestamp), producer);
        SchedulerAdmissionPreparation prepared = await context.UseAdoNetAsync(async (connection, transaction, cancellation) =>
        {
            ManagementSchedulerCatalogState catalog = await ReadSchedulerCatalogRowAsync(connection, transaction, true, cancellation);
            return await PrepareSchedulerEventLockedAsync(connection, transaction, catalog, input, selected, cancellation);
        }, token);
        SchedulerAdmissionEffect effect = await CompleteSchedulerAdmissionAsync(context, prepared, authorize,
            (capsules, cancellation) => outgoing(prepared.Effect.Receipt!, capsules, cancellation), token);
        if (effect.Receipt is null)
        {
            return new(Code: effect.RejectionCode);
        }
        if (cursor.Calendar.Form == "fixedDelay" && (effect.AuthorityTargets.Count != 1
            || effect.AuthorityTargets[0].ApplicationId != cursor.DesignatedApplicationId
            || effect.AuthorityTargets[0].TaskId != cursor.DesignatedTaskId))
        {
            context.MarkRollbackOnly("management.scheduler.fixed_delay_selection_changed");
            return new(Code: "management.scheduler.fixed_delay_selection_changed");
        }
        await SaveSchedulerCalendarCursorAsync(context, cursor with
        {
            LastScheduled = due,
            NextDue = cursor.Calendar.Form == "fixedDelay" ? null : ManagementSchedulerCalendarEvaluator.NextAfter(cursor.Calendar, due),
            Resumed = false,
            PredecessorRunId = cursor.Calendar.Form == "fixedDelay" ? effect.AuthorityTargets[0].RunId : null,
            PredecessorHandled = false
        }, token);
        return new(effect, Changed: true);
    }

    private Task SaveSchedulerCalendarCursorAsync(ILocalTransactionContext context, SchedulerCalendarCursor cursor, CancellationToken token)
        => context.UseAdoNetAsync((connection, transaction, cancellation)
            => PersistSchedulerCalendarControlAsync(connection, transaction, new(cursor, cursor.LogicalBytes), cancellation), token);
}
