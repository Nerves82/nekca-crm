using Microsoft.Data.SqlClient;
using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore.Tests;

/// <summary>
/// Against a real SQL Server: a fresh, throwaway database per test class run, dropped afterwards.
/// Set NEKCACRM_TEST_SQL to a server connection string (e.g. a local SQL Server container) to run them.
/// </summary>
public sealed class TestDatabase : IAsyncLifetime
{
    public static readonly string? Server = Environment.GetEnvironmentVariable("NEKCACRM_TEST_SQL");
    private readonly string name = "NekcaCrmTest_" + Guid.NewGuid().ToString("N")[..12];
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Server)) return;
        // a container that has just started can refuse logins for a few seconds
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var conn = new SqlConnection(Server);
                await conn.OpenAsync();
                await using var cmd = new SqlCommand($"CREATE DATABASE [{name}]", conn);
                await cmd.ExecuteNonQueryAsync();
                break;
            }
            catch (SqlException) when (attempt < 30)
            {
                SqlConnection.ClearAllPools();
                await Task.Delay(2000);
            }
        }
        ConnectionString = new SqlConnectionStringBuilder(Server) { InitialCatalog = name }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        if (ConnectionString.Length == 0) return;
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(Server);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand($"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new SqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        return (T)Convert.ChangeType((await cmd.ExecuteScalarAsync())!, typeof(T));
    }
}

public class CallExtrasDatabaseTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private const string TestLog = "example.sharepoint.com/sites/frontdesk/phone log test";
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    private async Task<SqlCallExtrasStore> Store()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "NEKCACRM_TEST_SQL isn't set (no SQL Server to test against).");
        await SqlSchema.ApplyAsync(db.ConnectionString);
        return new SqlCallExtrasStore(db.ConnectionString);
    }

    private static int nextItem = 1000;
    private static int NewItem() => Interlocked.Increment(ref nextItem);

    [SkippableFact]
    public async Task A_call_is_linked_to_a_contact_and_unlinked()
    {
        var store = await Store();
        var item = NewItem();
        var contact = Guid.NewGuid();
        var linked = await store.SetContactAsync(TestLog, item, 42, contact, "Robin Frontdesk");
        Assert.Equal(contact, linked.ContactId);
        Assert.Equal(contact, (await store.GetChangesAsync(TestLog, 0)).Changed.Single(x => x.ItemId == item).ContactId);
        Assert.Null((await store.SetContactAsync(TestLog, item, 42, null, "Robin Frontdesk")).ContactId);
    }

    [SkippableFact]
    public async Task Tables_are_set_up_once_in_their_own_schema()
    {
        await Store();
        Assert.Equal(0, await SqlSchema.ApplyAsync(db.ConnectionString));
        Assert.Equal(SqlSchema.LatestVersion, await db.ScalarAsync<int>("SELECT MAX(Version) FROM calllog.SchemaVersion"));
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE SCHEMA_NAME(schema_id) = 'crm'"));
        var check = await new SqlCallExtrasDatabase((_, _) => db.ConnectionString).CheckAsync("x", "y");
        Assert.True(check.Ok, check.Message);
    }

    [SkippableFact]
    public async Task Notes_appointments_and_reminders_round_trip()
    {
        var store = await Store();
        var item = NewItem();
        var note = new CallExtraNote(Guid.NewGuid(), Now, "Robin Frontdesk", "robin@example.org", "Called back, left a message. " + new string('x', 400));
        var x = await store.AddNoteAsync(TestLog, item, 1060, note);
        Assert.Equal(note.Text, Assert.Single(x.Notes).Text);
        Assert.Equal(note.Id, x.Notes[0].Id);
        Assert.Equal(Now, x.Notes[0].At);
        Assert.Equal("robin@example.org", x.Notes[0].ByEmail);
        await store.AddNoteAsync(TestLog, item, 1060, note with { Id = Guid.NewGuid(), At = Now.AddMinutes(5), ByEmail = null, Text = "Spoke with caller" });

        var appt = new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 60, "North", ["Sam Placeholder", "Pat Example"]);
        x = await store.SetAppointmentAsync(TestLog, item, 1060, appt, "Robin Frontdesk");
        Assert.Equal(appt.Start, x.Appointment!.Start);
        Assert.Equal(60, x.Appointment.Minutes);
        Assert.Equal("North", x.Appointment.Where);
        Assert.Equal(appt.People, x.Appointment.People);

        x = await store.SetReminderAsync(TestLog, item, 1060, "Robin Frontdesk", new Reminder(new DateTime(2026, 12, 5, 9, 0, 0), "ignored", "Check in"));
        x = await store.SetReminderAsync(TestLog, item, 1060, "Pat Example", new Reminder(new DateTime(2026, 12, 6, 9, 0, 0), "", ""));
        x = await store.SetReminderAsync(TestLog, item, 1060, "Robin Frontdesk", new Reminder(new DateTime(2026, 12, 5, 13, 0, 0), "", "Later"));
        Assert.Equal(2, x.Reminders.Count);
        Assert.Equal("Later", x.Reminders.Single(r => r.For == "Robin Frontdesk").Note);
        x = await store.SetReminderAsync(TestLog, item, 1060, "Pat Example", null);
        Assert.Single(x.Reminders);

        x = await store.SetAppointmentAsync(TestLog, item, 1060, null, "Robin Frontdesk");
        Assert.Null(x.Appointment);
        Assert.Equal(["Called back, left a message. " + new string('x', 400), "Spoke with caller"], x.Notes.Select(n => n.Text));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM calllog.CallExtra WHERE ItemId = {item}"));
    }

    [SkippableFact]
    public async Task Changes_come_once_and_every_write_counts_as_a_change()
    {
        var store = await Store();
        var start = (await store.GetChangesAsync(TestLog, 0)).Version;
        var a = NewItem();
        var b = NewItem();
        await store.AddNoteAsync(TestLog, a, 1, new CallExtraNote(Guid.NewGuid(), Now, "Robin Frontdesk", null, "One"));
        await store.SetAppointmentAsync(TestLog, b, 2, new Appointment(new DateTime(2026, 12, 7, 14, 0, 0), 30), "Robin Frontdesk");
        var changes = await store.GetChangesAsync(TestLog, start);
        Assert.Equal([a, b], changes.Changed.Select(c => c.ItemId).Order());
        Assert.Empty((await store.GetChangesAsync(TestLog, changes.Version)).Changed);

        // a note on an existing call is a change to that call
        await store.AddNoteAsync(TestLog, a, 1, new CallExtraNote(Guid.NewGuid(), Now, "Robin Frontdesk", null, "Two"));
        var again = await store.GetChangesAsync(TestLog, changes.Version);
        Assert.Equal(2, Assert.Single(again.Changed).Notes.Count);
        Assert.True(again.Version > changes.Version);
    }

    [SkippableFact]
    public async Task A_test_List_and_the_real_one_never_mix()
    {
        var store = await Store();
        var item = NewItem();
        await store.AddNoteAsync(TestLog, item, 1, new CallExtraNote(Guid.NewGuid(), Now, "Robin Frontdesk", null, "On the test List"));
        await store.AddNoteAsync("example.sharepoint.com/sites/frontdesk/phone log", item, 1, new CallExtraNote(Guid.NewGuid(), Now, "Robin Frontdesk", null, "On the real one"));
        var test = (await store.GetChangesAsync(TestLog.ToUpperInvariant(), 0)).Changed.Single(c => c.ItemId == item);
        Assert.Equal("On the test List", Assert.Single(test.Notes).Text);
    }

    [SkippableFact]
    public async Task Writes_to_one_call_at_once_make_one_row()
    {
        var store = await Store();
        var item = NewItem();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            store.AddNoteAsync(TestLog, item, 7, new CallExtraNote(Guid.NewGuid(), Now.AddSeconds(i), "Robin Frontdesk", null, $"Note {i}"))));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM calllog.CallExtra WHERE ItemId = {item}"));
        Assert.Equal(8, (await store.GetChangesAsync(TestLog, 0)).Changed.Single(c => c.ItemId == item).Notes.Count);
    }

    [SkippableFact]
    public async Task Tables_not_set_up_say_so()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "NEKCACRM_TEST_SQL isn't set (no SQL Server to test against).");
        var empty = new SqlConnectionStringBuilder(TestDatabase.Server) { InitialCatalog = "master" }.ConnectionString;
        var check = await new SqlCallExtrasDatabase((_, _) => empty).CheckAsync("x", "y");
        Assert.True(check.Connected);
        Assert.Equal(0, check.TablesVersion);
        Assert.False(check.Ok);
        var ex = await Assert.ThrowsAsync<CrmException>(() => new SqlCallExtrasStore(empty).GetChangesAsync(TestLog, 0));
        Assert.Contains("aren't set up", ex.Message);
    }
}

public class ConnectionTests
{
    [Theory]
    [InlineData("nekca-client-server", "nekca-client-server.database.windows.net")]
    [InlineData("tcp:nekca-client-server.database.windows.net,1433", "nekca-client-server.database.windows.net")]
    [InlineData(" NEKCA-client-server.database.windows.net ", "nekca-client-server.database.windows.net")]
    public void Server_names_are_tidied(string typed, string host) => Assert.Equal(host, SqlDatabase.Host(typed));

    [Fact]
    public void The_connection_signs_in_with_Microsoft_never_a_password()
    {
        var cs = new SqlConnectionStringBuilder(SqlDatabase.ConnectionString("nekca-client-server", "nekca_client"));
        Assert.Equal(SqlAuthenticationMethod.ActiveDirectoryInteractive, cs.Authentication);
        Assert.Equal("tcp:nekca-client-server.database.windows.net,1433", cs.DataSource);
        Assert.Equal("nekca_client", cs.InitialCatalog);
        Assert.Empty(cs.Password);
    }

    [Fact]
    public void PROD_is_refused_for_now()
    {
        Assert.Contains("DEV", Assert.Throws<CrmException>(() => SqlDatabase.ConnectionString("nekca-prod-server", "nekca_crm_prod")).Message);
        Assert.Throws<CrmException>(() => SqlDatabase.ConnectionString("", "nekca_client"));
    }

    [Fact]
    public void A_paused_database_is_waited_out_and_the_network_explained()
    {
        Assert.Equal(UnavailableReason.WakingUp, SqlConnections.Classify([40613]));
        Assert.Equal(UnavailableReason.Unreachable, SqlConnections.Classify([53]));
        Assert.Null(SqlConnections.Classify([208]));
        Assert.Contains("waking up", SqlConnections.Explain(UnavailableReason.WakingUp));
    }

    [Fact]
    public void Schema_scripts_are_numbered_and_use_their_own_schema()
    {
        Assert.Equal(1, SqlSchema.Scripts[0].Version);
        Assert.All(SqlSchema.Scripts, s => Assert.All(
            System.Text.RegularExpressions.Regex.Matches(s.Sql, @"CREATE (TABLE|INDEX \w+ ON) (?<name>[\w.]+)").Select(m => m.Groups["name"].Value),
            name => Assert.Matches(@"^(calllog|tasks)\.", name))); // the CRM's own schemas, never Fuel Intake's crm.*
    }
}
