using System.Diagnostics;
using System.Globalization;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

string credentials = Environment.GetEnvironmentVariable("CISLIB_HISTORICAL_CONNECTION_FILE")
    ?? throw new InvalidOperationException("The historical probe requires an owner-provided connection file.");
string connectionString = await File.ReadAllTextAsync(credentials);
return args[0] switch
{
    "messaging" => await MessagingAsync(args, connectionString),
    "operations" => await LegacyOperation.RunAsync(args, connectionString),
    _ => 2
};

static async Task<int> MessagingAsync(string[] args, string connectionString)
{
    string mode = args[1];
    string schema = args[2];
    string application = args[3];
    string environment = args[4];
    string route = args[5];
    await using NpgsqlDataSource data = NpgsqlDataSource.Create(connectionString);
    var registration = new ServiceCollection();
    registration.AddCisAdoNetDatabase("Messaging", _ => data, new AdoNetDatabaseOptions
        {
            SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
        });
    await using ServiceProvider services = registration.BuildServiceProvider();
    ILocalTransactionFactory factory = services.GetRequiredService<ILocalTransactionFactory>();
    if (mode == "destructive-maintenance")
    {
        return await DestructiveMaintenanceAsync(factory, schema, application, environment,
            long.Parse(args[6], CultureInfo.InvariantCulture));
    }
    var store = new PostgreSqlMessagingStore(new() { Schema = schema });
    var request = new MessageReservationRequest(application, environment, Guid.NewGuid());
    if (mode == "reserve")
    {
        await using ILocalTransaction admitted = await factory.BeginAsync("Messaging");
        MessageReservation selected = (await store.ReserveAsync(admitted.Context,
            request with { Owner = Guid.Parse(args[6]), Duration = TimeSpan.FromMinutes(2) })).Single();
        EncodedMessage? retained = await store.ReadReservedMessageAsync(admitted.Context, selected);
        if (retained is null || selected.RecordId != Guid.Parse(args[7]))
        {
            return 9;
        }
        return (await admitted.CommitAsync()).Outcome == TransactionOutcome.Committed ? 0 : 10;
    }
    if (mode == "fenced")
    {
        await using ILocalTransaction attempt = await factory.BeginAsync("Messaging");
        var candidates = await store.ReserveAsync(attempt.Context, request);
        return candidates.Count == 0 ? 0 : 3;
    }
    if (mode == "denied")
    {
        try
        {
            await using NpgsqlConnection denied = await data.OpenConnectionAsync();
            return 4;
        }
        catch (PostgresException rejected) when (rejected.SqlState is "28000" or "28P01")
        {
            return 0;
        }
    }
    if (mode == "watch")
    {
        return await WatchAsync(factory, store, request, route, args[6], args[7]);
    }
    return mode == "round-trip" ? await RoundTripAsync(factory, store, request, route) : 2;
}

static async Task<int> DestructiveMaintenanceAsync(ILocalTransactionFactory factory, string schema, string application,
    string environment, long capacity)
{
    TimeSpan horizon = TimeSpan.FromSeconds(1);
    var policy = new MessageRetentionPolicy(publishedPayloadRetention: horizon, inboxProtectionRetention: horizon,
        terminalRetention: horizon, supportedRedriveHorizon: horizon, maximumDeliveryAge: horizon);
    var store = new PostgreSqlMessagingStore(new() { Schema = schema, Retention = policy, MaximumRetainedEnvelopeBytes = capacity });
    await using ILocalTransaction maintenance = await factory.BeginAsync("Messaging");
    try
    {
        MessageMaintenanceCounts counts = await store.MaintainAsync(maintenance.Context, new(application, environment, policy));
        return (await maintenance.CommitAsync()).Outcome == TransactionOutcome.Committed
            && counts.PayloadsCleared == 0 && counts.ProcessingDeleted == 0 && counts.TerminalDeleted == 0 ? 0 : 12;
    }
    catch (PostgresException rejected) when (rejected.SqlState == "42501")
    {
        return 0;
    }
}

static async Task<int> WatchAsync(ILocalTransactionFactory factory, PostgreSqlMessagingStore store, MessageReservationRequest request,
    string route, string readyPath, string stopPath)
{
    int samples = 0;
    TimeSpan longest = TimeSpan.Zero;
    DateTimeOffset first = DateTimeOffset.UtcNow;
    DateTimeOffset last;
    do
    {
        long started = Stopwatch.GetTimestamp();
        int result = await RoundTripAsync(factory, store, request, route);
        if (result != 0)
        {
            return result;
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed > longest)
        {
            longest = elapsed;
        }
        last = DateTimeOffset.UtcNow;
        samples++;
        if (samples == 1)
        {
            await File.WriteAllTextAsync(readyPath, string.Empty);
        }
        else
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }
    while ((samples < 2 || !File.Exists(stopPath)) && samples < 500);

    Console.WriteLine(FormattableString.Invariant(
        $"HistoricalWatch samples={samples} started={first:O} ended={last:O} maximumRoundTripMilliseconds={longest.TotalMilliseconds:F1}"));
    return samples >= 2 && File.Exists(stopPath) ? 0 : 11;
}

static async Task<int> RoundTripAsync(ILocalTransactionFactory factory, PostgreSqlMessagingStore store,
    MessageReservationRequest request, string route)
{
    string application = request.Application;
    string environment = request.Environment;
    Guid recordId = Guid.NewGuid();
    EncodedMessage message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Event, new("country.updated", 1),
        "producer", environment, DateTimeOffset.UnixEpoch, "{}"u8.ToArray()));
    await using (ILocalTransaction stage = await factory.BeginAsync("Messaging"))
    {
        await store.StageAsync(stage.Context, new(recordId, application, environment, new(route), message));
        if ((await stage.CommitAsync()).Outcome != TransactionOutcome.Committed)
        {
            return 5;
        }
    }
    await using (ILocalTransaction publish = await factory.BeginAsync("Messaging"))
    {
        MessageReservation selected = (await store.ReserveAsync(publish.Context, request)).Single();
        EncodedMessage? retained = await store.ReadReservedMessageAsync(publish.Context, selected);
        if (selected.RecordId != recordId || retained is null || !retained.Digest.Equals(message.Digest)
            || !await store.RecordPublicationAsync(publish.Context, new(selected, new(MessagePublicationDisposition.Confirmed))))
        {
            return 6;
        }
        if ((await publish.CommitAsync()).Outcome != TransactionOutcome.Committed)
        {
            return 7;
        }
    }
    await using ILocalTransaction maintenance = await factory.BeginAsync("Messaging");
    await store.MaintainAsync(maintenance.Context, new(application, environment, new()));
    return (await maintenance.CommitAsync()).Outcome == TransactionOutcome.Committed ? 0 : 8;
}
