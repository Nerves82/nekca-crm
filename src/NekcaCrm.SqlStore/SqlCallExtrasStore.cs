using System.Data;
using Microsoft.Data.SqlClient;
using NekcaCrm.Core.CallExtras;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore;

/// <summary>
/// Call extras in the calllog tables (see Schema/001_calllog.sql). Changes are found by the CallExtra row's rowversion,
/// which every write bumps (a note or reminder updates its call's row too). Every failure is a <see cref="CrmException"/>
/// with a plain message.
/// </summary>
public sealed class SqlCallExtrasStore(string connectionString, TimeProvider? clock = null) : ICallExtrasStore
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    public Task<CallExtrasChanges> GetChangesAsync(string phoneLog, long sinceVersion, CancellationToken ct = default) => Run(async conn =>
    {
        // rows changed since last time, up to the oldest still-open write (so nothing being written now is skipped)
        long upTo;
        await using (var cmd = new SqlCommand("SELECT CAST(MIN_ACTIVE_ROWVERSION() AS bigint) - 1", conn))
            upTo = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        var changed = await ReadAsync(conn, null, "e.PhoneLog = @k AND e.RowVer > CAST(@since AS binary(8)) AND e.RowVer <= CAST(@upTo AS binary(8))",
            p =>
            {
                p.Add("@k", SqlDbType.NVarChar, 400).Value = Key(phoneLog);
                p.Add("@since", SqlDbType.BigInt).Value = sinceVersion;
                p.Add("@upTo", SqlDbType.BigInt).Value = upTo;
            }, ct);
        return new CallExtrasChanges(changed, Math.Max(sinceVersion, upTo));
    }, ct);

    public Task<CallExtra> AddNoteAsync(string phoneLog, int itemId, int callNumber, CallExtraNote note, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(note.Text)) throw new CrmException("Write the note first.");
        return Write(phoneLog, itemId, callNumber, note.ByName, async (conn, tx, id) =>
        {
            await using var cmd = new SqlCommand(
                "INSERT calllog.CallNote (Id, CallExtraId, At, ByName, ByEmail, Text) VALUES (@id, @x, @at, @by, @email, @text)", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = note.Id;
            cmd.Parameters.Add("@x", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = note.At;
            cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = Cut(note.ByName, 200);
            cmd.Parameters.Add("@email", SqlDbType.NVarChar, 320).Value = (object?)note.ByEmail ?? DBNull.Value;
            cmd.Parameters.Add("@text", SqlDbType.NVarChar, -1).Value = note.Text.Trim();
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    public Task<CallExtra> SetAppointmentAsync(string phoneLog, int itemId, int callNumber, Appointment? appointment, string byName, CancellationToken ct = default) =>
        Write(phoneLog, itemId, callNumber, byName, async (conn, tx, id) =>
        {
            await using var cmd = new SqlCommand(
                "UPDATE calllog.CallExtra SET AppointmentStart = @start, AppointmentMinutes = @min, AppointmentWhere = @where, AppointmentWith = @with WHERE Id = @x", conn, tx);
            cmd.Parameters.Add("@x", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@start", SqlDbType.DateTime2).Value = (object?)appointment?.Start ?? DBNull.Value;
            cmd.Parameters.Add("@min", SqlDbType.Int).Value = (object?)appointment?.Minutes ?? DBNull.Value;
            cmd.Parameters.Add("@where", SqlDbType.NVarChar, 200).Value = appointment is null ? DBNull.Value : Cut(appointment.Where, 200);
            cmd.Parameters.Add("@with", SqlDbType.NVarChar, 1000).Value = appointment is null ? DBNull.Value : Cut(string.Join("\n", appointment.People), 1000);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<CallExtra> SetReminderAsync(string phoneLog, int itemId, int callNumber, string who, Reminder? reminder, CancellationToken ct = default) =>
        Write(phoneLog, itemId, callNumber, who, async (conn, tx, id) =>
        {
            await using var cmd = new SqlCommand(reminder is null
                ? "DELETE calllog.CallReminder WHERE CallExtraId = @x AND ForName = @for"
                : """
                  UPDATE calllog.CallReminder SET Due = @due, Note = @note, SetAt = @at WHERE CallExtraId = @x AND ForName = @for;
                  IF @@ROWCOUNT = 0 INSERT calllog.CallReminder (CallExtraId, ForName, Due, Note, SetAt) VALUES (@x, @for, @due, @note, @at);
                  """, conn, tx);
            cmd.Parameters.Add("@x", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@for", SqlDbType.NVarChar, 200).Value = Cut(who, 200);
            if (reminder is not null)
            {
                cmd.Parameters.Add("@due", SqlDbType.DateTime2).Value = reminder.Due;
                cmd.Parameters.Add("@note", SqlDbType.NVarChar, 1000).Value = Cut(reminder.Note, 1000);
                cmd.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();
            }
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    public Task<CallExtra> SetContactAsync(string phoneLog, int itemId, int callNumber, Guid? contactId, string byName, CancellationToken ct = default) =>
        Write(phoneLog, itemId, callNumber, byName, async (conn, tx, id) =>
        {
            await using var cmd = new SqlCommand("UPDATE calllog.CallExtra SET ContactId = @c WHERE Id = @x", conn, tx);
            cmd.Parameters.Add("@x", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@c", SqlDbType.UniqueIdentifier).Value = (object?)contactId ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    /// <summary>Makes or touches the call's row (bumping its rowversion), runs <paramref name="change"/>, and reads the call back.</summary>
    private Task<CallExtra> Write(string phoneLog, int itemId, int callNumber, string by, Func<SqlConnection, SqlTransaction, long, Task> change, CancellationToken ct) =>
        Run(async conn =>
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            long id;
            await using (var cmd = new SqlCommand("""
                DECLARE @id bigint;
                UPDATE calllog.CallExtra WITH (UPDLOCK, HOLDLOCK) SET CallNumber = @n, ModifiedAt = @now, ModifiedBy = @by, @id = Id
                    WHERE PhoneLog = @k AND ItemId = @i;
                IF @id IS NULL
                BEGIN
                    INSERT calllog.CallExtra (PhoneLog, ItemId, CallNumber, ModifiedAt, ModifiedBy) VALUES (@k, @i, @n, @now, @by);
                    SET @id = SCOPE_IDENTITY();
                END
                SELECT @id;
                """, conn, tx))
            {
                cmd.Parameters.Add("@k", SqlDbType.NVarChar, 400).Value = Key(phoneLog);
                cmd.Parameters.Add("@i", SqlDbType.Int).Value = itemId;
                cmd.Parameters.Add("@n", SqlDbType.Int).Value = callNumber;
                cmd.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();
                cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = Cut(by, 200);
                id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            }
            await change(conn, tx, id);
            var x = (await ReadAsync(conn, tx, "e.Id = @id", p => p.Add("@id", SqlDbType.BigInt).Value = id, ct)).Single();
            await tx.CommitAsync(ct);
            return x;
        }, ct);

    /// <summary>The calls matching <paramref name="where"/> (on calllog.CallExtra e) with their notes and reminders.</summary>
    private static async Task<List<CallExtra>> ReadAsync(SqlConnection conn, SqlTransaction? tx, string where, Action<SqlParameterCollection> parameters, CancellationToken ct)
    {
        await using var cmd = new SqlCommand($"""
            SELECT e.Id, e.ItemId, e.CallNumber, e.ContactId, e.AppointmentStart, e.AppointmentMinutes, e.AppointmentWhere, e.AppointmentWith, e.ModifiedAt
                FROM calllog.CallExtra e WHERE {where};
            SELECT n.CallExtraId, n.Id, n.At, n.ByName, n.ByEmail, n.Text
                FROM calllog.CallNote n JOIN calllog.CallExtra e ON e.Id = n.CallExtraId WHERE {where} ORDER BY n.At, n.Id;
            SELECT r.CallExtraId, r.ForName, r.Due, r.Note
                FROM calllog.CallReminder r JOIN calllog.CallExtra e ON e.Id = r.CallExtraId WHERE {where} ORDER BY r.ForName;
            """, conn, tx);
        parameters(cmd.Parameters);
        var rows = new Dictionary<long, (CallExtra Extra, List<CallExtraNote> Notes, List<Reminder> Reminders)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            Appointment? appt = r.IsDBNull(4) ? null : new Appointment(r.GetDateTime(4), r.IsDBNull(5) ? 30 : r.GetInt32(5),
                r.IsDBNull(6) ? "" : r.GetString(6),
                r.IsDBNull(7) ? [] : r.GetString(7).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var extra = new CallExtra(r.GetInt32(1), r.GetInt32(2), appt, [], [], r.GetDateTimeOffset(8), r.IsDBNull(3) ? null : r.GetGuid(3));
            rows[r.GetInt64(0)] = (extra, [], []);
        }
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            if (rows.TryGetValue(r.GetInt64(0), out var x))
                x.Notes.Add(new CallExtraNote(r.GetGuid(1), r.GetDateTimeOffset(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5)));
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            if (rows.TryGetValue(r.GetInt64(0), out var x))
                x.Reminders.Add(new Reminder(r.GetDateTime(2), r.GetString(1), r.GetString(3)));
        return rows.Values.Select(x => x.Extra with { Notes = x.Notes, Reminders = x.Reminders }).ToList();
    }

    private async Task<T> Run<T>(Func<SqlConnection, Task<T>> work, CancellationToken ct)
    {
        await using var conn = await SqlConnections.OpenAsync(connectionString, ct);
        try { return await work(conn); }
        catch (SqlException ex) when (SqlConnections.Classify(ex) is { } reason) { throw new CrmException(SqlConnections.Explain(reason)); }
        catch (SqlException ex) { throw new CrmException(SqlConnections.Explain(ex)); }
    }

    private static string Key(string phoneLog) => phoneLog.Trim().ToLowerInvariant();
    private static string Cut(string? s, int max) => (s ?? "").Trim() is var t && t.Length > max ? t[..max] : t;
}

/// <summary>Settings' "Test" and "Set up the tables" for the call extras database.</summary>
public sealed class SqlCallExtrasDatabase(Func<string, string, string>? connectionString = null) : ICallExtrasDatabase
{
    private readonly Func<string, string, string> connect = connectionString ?? SqlDatabase.ConnectionString;

    public Task<CallExtrasDatabaseCheck> CheckAsync(string server, string database, CancellationToken ct = default) => Run(server, database, setUp: false, ct);
    public Task<CallExtrasDatabaseCheck> SetUpAsync(string server, string database, CancellationToken ct = default) => Run(server, database, setUp: true, ct);

    private async Task<CallExtrasDatabaseCheck> Run(string server, string database, bool setUp, CancellationToken ct)
    {
        var latest = SqlSchema.LatestVersion;
        try
        {
            var cs = connect(server, database);
            if (setUp) await SqlSchema.ApplyAsync(cs, ct);
            await using var conn = await SqlConnections.OpenAsync(cs, ct);
            string? who;
            await using (var cmd = new SqlCommand("SELECT SUSER_SNAME()", conn)) who = Convert.ToString(await cmd.ExecuteScalarAsync(ct));
            var version = await SqlSchema.CurrentAsync(conn, ct);
            var message = version >= latest ? (setUp ? "The call extras tables are set up." : "Connected; the call extras tables are ready.")
                : version == 0 ? "Connected, but the call extras tables aren't set up in this database yet. An admin can press \"Set up the tables\"."
                : "Connected, but the call extras tables need an upgrade. An admin can press \"Set up the tables\".";
            var contacts = await SqlContactStore.ReadyAsync(conn, ct);
            message += contacts ? " Contacts are saved here too." : " " + SqlContactStore.NotSetUp;
            return new CallExtrasDatabaseCheck(true, version, latest, message, who, contacts);
        }
        catch (CrmException ex) { return new CallExtrasDatabaseCheck(false, 0, latest, ex.Message); }
        catch (SqlException ex) { return new CallExtrasDatabaseCheck(false, 0, latest, SqlConnections.Explain(ex)); }
    }
}
