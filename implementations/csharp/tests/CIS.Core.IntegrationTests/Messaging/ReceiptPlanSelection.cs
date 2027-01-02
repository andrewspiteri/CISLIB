using CIS.Messaging.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Exercise the optional startup capability as the measured role on supported builds only.</summary>
/// <remarks>The same diagnostic sources compile against the two earlier control revisions.
/// Neither control has this method. The ordinary candidate permission tests bind directly to the API.</remarks>
internal static class ReceiptPlanSelection
{
    internal static async Task ConfigureAsync(PostgreSqlMessagingStore store, NpgsqlConnection admin,
        string writer, CancellationToken token)
    {
        var configure = typeof(PostgreSqlMessagingStore).GetMethod("ConfigureReceiptPlansAsync");
        if (configure is null)
        {
            return;
        }

        await using var role = new NpgsqlCommand("SET ROLE " + new NpgsqlCommandBuilder().QuoteIdentifier(writer), admin);
        await role.ExecuteNonQueryAsync(token);
        try
        {
            var pending = (Task<bool>)configure.Invoke(store, [admin, token])!;
            Assert.IsTrue(await pending);
        }
        finally
        {
            await using var reset = new NpgsqlCommand("RESET ROLE", admin);
            await reset.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
