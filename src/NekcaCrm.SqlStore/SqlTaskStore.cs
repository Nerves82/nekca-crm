using System.Data;
using Microsoft.Data.SqlClient;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.Tasks;

namespace NekcaCrm.SqlStore;

/// <summary>
/// Tasks in the tasks schema (Schema/002_tasks.sql). Each change reads the task with an update lock, applies
/// <see cref="TaskRules"/> and writes it back in one transaction, so two people changing a task at once don't lose
/// each other's changes. Every failure is a <see cref="CrmException"/> with a plain message.
/// </summary>
public sealed class SqlTaskStore(string connectionString, TimeProvider? clock = null) : TaskStoreBase(clock)
{
    public override bool Saved => true;

    public override Task<IReadOnlyList<WorkTask>> GetBoardAsync(DateTimeOffset doneSince, CancellationToken ct = default) => Run<IReadOnlyList<WorkTask>>(async conn =>
        (await ReadAsync(conn, null, "t.Lane <> 'Done' OR ISNULL(t.DoneAt, t.ModifiedAt) >= @since",
            p => p.Add("@since", SqlDbType.DateTimeOffset).Value = doneSince, ct)).OrderBy(t => t.Number).ToList(), ct);

    public override Task<WorkTask?> GetAsync(Guid id, CancellationToken ct = default) => Run(async conn =>
        (await ReadAsync(conn, null, "t.Id = @id", p => p.Add("@id", SqlDbType.UniqueIdentifier).Value = id, ct)).SingleOrDefault(), ct);

    public override Task<IReadOnlyList<WorkTask>> GetForContactAsync(Guid contactId, CancellationToken ct = default) => Run<IReadOnlyList<WorkTask>>(async conn =>
        (await ReadAsync(conn, null, "t.ContactId = @c", p => p.Add("@c", SqlDbType.UniqueIdentifier).Value = contactId, ct))
            .OrderByDescending(t => t.CreatedAt).ToList(), ct);

    protected override Task<WorkTask> InsertAsync(Func<int, WorkTask> make, CancellationToken ct) => Run(async conn =>
    {
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        int number;
        await using (var cmd = new SqlCommand("SELECT NEXT VALUE FOR tasks.TaskNumber", conn, tx))
            number = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        var t = make(number);
        await WriteAsync(conn, tx, null, t, ct);
        var saved = await ReadOneAsync(conn, tx, t.Id, ct);
        await tx.CommitAsync(ct);
        return saved;
    }, ct);

    protected override Task<WorkTask> ChangeAsync(Guid id, Func<WorkTask, WorkTask> change, CancellationToken ct) => Run(async conn =>
    {
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        // hold the row until the change is written, so a second change waits and applies to this one's result
        await using (var lockCmd = new SqlCommand("SELECT COUNT(*) FROM tasks.Task WITH (UPDLOCK, HOLDLOCK) WHERE Id = @id", conn, tx))
        {
            lockCmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
            if (Convert.ToInt32(await lockCmd.ExecuteScalarAsync(ct)) == 0) throw new CrmException(Gone);
        }
        var before = await ReadOneAsync(conn, tx, id, ct);
        var after = change(before);
        if (!ReferenceEquals(after, before)) await WriteAsync(conn, tx, before, after, ct);
        var saved = ReferenceEquals(after, before) ? before : await ReadOneAsync(conn, tx, id, ct);
        await tx.CommitAsync(ct);
        return saved;
    }, ct);

    protected override Task RemoveAsync(Guid id, CancellationToken ct) => Run(async conn =>
    {
        await using var cmd = new SqlCommand("DELETE tasks.Task WHERE Id = @id", conn);
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        await cmd.ExecuteNonQueryAsync(ct);
        return 0;
    }, ct);

    /// <summary>Writes the task row, its people and subtasks as they are now, and the notes that weren't there <paramref name="before"/>.</summary>
    private static async Task WriteAsync(SqlConnection conn, SqlTransaction tx, WorkTask? before, WorkTask t, CancellationToken ct)
    {
        await using (var cmd = new SqlCommand(before is null
            ? """
              INSERT tasks.Task (Id, Number, Title, Description, Lane, Priority, DepartmentId, DepartmentName, Due, ContactId, ContactName,
                  CallId, CallNumber, CreatedAt, CreatedBy, CreatedByEmail, ModifiedAt, DoneAt)
              VALUES (@id, @number, @title, @desc, @lane, @priority, @dept, @deptName, @due, @contact, @contactName,
                  @call, @callNumber, @createdAt, @createdBy, @createdByEmail, @modifiedAt, @doneAt);
              """
            : """
              UPDATE tasks.Task SET Title = @title, Description = @desc, Lane = @lane, Priority = @priority, DepartmentId = @dept,
                  DepartmentName = @deptName, Due = @due, ContactId = @contact, ContactName = @contactName, CallId = @call,
                  CallNumber = @callNumber, ModifiedAt = @modifiedAt, DoneAt = @doneAt
              WHERE Id = @id;
              DELETE tasks.Assignee WHERE TaskId = @id;
              DELETE tasks.Subtask WHERE TaskId = @id;
              """, conn, tx))
        {
            var p = cmd.Parameters;
            p.Add("@id", SqlDbType.UniqueIdentifier).Value = t.Id;
            p.Add("@number", SqlDbType.Int).Value = t.Number;
            p.Add("@title", SqlDbType.NVarChar, 200).Value = t.Title;
            p.Add("@desc", SqlDbType.NVarChar, 4000).Value = t.Description;
            p.Add("@lane", SqlDbType.NVarChar, 20).Value = t.Lane.ToString();
            p.Add("@priority", SqlDbType.NVarChar, 20).Value = t.Priority.ToString();
            p.Add("@dept", SqlDbType.UniqueIdentifier).Value = t.DepartmentId == Guid.Empty ? DBNull.Value : t.DepartmentId;
            p.Add("@deptName", SqlDbType.NVarChar, 200).Value = Cut(t.DepartmentName, 200);
            p.Add("@due", SqlDbType.Date).Value = t.Due is { } d ? d.ToDateTime(TimeOnly.MinValue) : DBNull.Value;
            p.Add("@contact", SqlDbType.UniqueIdentifier).Value = (object?)t.ContactId ?? DBNull.Value;
            p.Add("@contactName", SqlDbType.NVarChar, 300).Value = t.ContactName is null ? DBNull.Value : Cut(t.ContactName, 300);
            p.Add("@call", SqlDbType.UniqueIdentifier).Value = (object?)t.CallId ?? DBNull.Value;
            p.Add("@callNumber", SqlDbType.Int).Value = (object?)t.CallNumber ?? DBNull.Value;
            p.Add("@createdAt", SqlDbType.DateTimeOffset).Value = t.CreatedAt;
            p.Add("@createdBy", SqlDbType.NVarChar, 200).Value = Cut(t.CreatedBy, 200);
            p.Add("@createdByEmail", SqlDbType.NVarChar, 320).Value = (object?)t.CreatedByEmail ?? DBNull.Value;
            p.Add("@modifiedAt", SqlDbType.DateTimeOffset).Value = t.ModifiedAt;
            p.Add("@doneAt", SqlDbType.DateTimeOffset).Value = (object?)t.DoneAt ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        for (var i = 0; i < t.Assignees.Count; i++)
        {
            var a = t.Assignees[i];
            await using var cmd = new SqlCommand("INSERT tasks.Assignee (TaskId, StaffId, Name, Email, Position) VALUES (@t, @s, @n, @e, @p)", conn, tx);
            cmd.Parameters.Add("@t", SqlDbType.UniqueIdentifier).Value = t.Id;
            cmd.Parameters.Add("@s", SqlDbType.UniqueIdentifier).Value = a.Id;
            cmd.Parameters.Add("@n", SqlDbType.NVarChar, 200).Value = Cut(a.Name, 200);
            cmd.Parameters.Add("@e", SqlDbType.NVarChar, 320).Value = (object?)a.Email ?? DBNull.Value;
            cmd.Parameters.Add("@p", SqlDbType.Int).Value = i;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        for (var i = 0; i < t.Subtasks.Count; i++)
        {
            var s = t.Subtasks[i];
            await using var cmd = new SqlCommand("""
                INSERT tasks.Subtask (Id, TaskId, Position, Title, Done, DoneAt, AssigneeId, AssigneeName, AssigneeEmail)
                VALUES (@id, @t, @p, @title, @done, @doneAt, @aid, @aname, @aemail)
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = s.Id;
            cmd.Parameters.Add("@t", SqlDbType.UniqueIdentifier).Value = t.Id;
            cmd.Parameters.Add("@p", SqlDbType.Int).Value = i;
            cmd.Parameters.Add("@title", SqlDbType.NVarChar, 200).Value = s.Title;
            cmd.Parameters.Add("@done", SqlDbType.Bit).Value = s.Done;
            cmd.Parameters.Add("@doneAt", SqlDbType.DateTimeOffset).Value = (object?)s.DoneAt ?? DBNull.Value;
            cmd.Parameters.Add("@aid", SqlDbType.UniqueIdentifier).Value = (object?)s.AssignedTo?.Id ?? DBNull.Value;
            cmd.Parameters.Add("@aname", SqlDbType.NVarChar, 200).Value = s.AssignedTo is { } a ? Cut(a.Name, 200) : DBNull.Value;
            cmd.Parameters.Add("@aemail", SqlDbType.NVarChar, 320).Value = (object?)s.AssignedTo?.Email ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var had = before?.Notes.Select(n => n.Id).ToHashSet() ?? [];
        foreach (var n in t.Notes.Where(n => !had.Contains(n.Id)))
        {
            await using var cmd = new SqlCommand("INSERT tasks.Note (Id, TaskId, At, ByName, Text, IsChange) VALUES (@id, @t, @at, @by, @text, @change)", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = n.Id;
            cmd.Parameters.Add("@t", SqlDbType.UniqueIdentifier).Value = t.Id;
            cmd.Parameters.Add("@at", SqlDbType.DateTimeOffset).Value = n.At;
            cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = Cut(n.ByName, 200);
            cmd.Parameters.Add("@text", SqlDbType.NVarChar, -1).Value = n.Text;
            cmd.Parameters.Add("@change", SqlDbType.Bit).Value = n.IsChange;
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<WorkTask> ReadOneAsync(SqlConnection conn, SqlTransaction tx, Guid id, CancellationToken ct) =>
        (await ReadAsync(conn, tx, "t.Id = @id", p => p.Add("@id", SqlDbType.UniqueIdentifier).Value = id, ct)).SingleOrDefault()
        ?? throw new CrmException(Gone);

    /// <summary>The tasks matching <paramref name="where"/> (on tasks.Task t), with their people, subtasks and notes.</summary>
    private static async Task<List<WorkTask>> ReadAsync(SqlConnection conn, SqlTransaction? tx, string where, Action<SqlParameterCollection> parameters, CancellationToken ct)
    {
        await using var cmd = new SqlCommand($"""
            SELECT t.Id, t.Number, t.Title, t.Description, t.Lane, t.Priority, t.DepartmentId, t.DepartmentName, t.Due, t.ContactId,
                   t.ContactName, t.CallId, t.CallNumber, t.CreatedAt, t.CreatedBy, t.CreatedByEmail, t.ModifiedAt, t.DoneAt
                FROM tasks.Task t WHERE {where};
            SELECT a.TaskId, a.StaffId, a.Name, a.Email
                FROM tasks.Assignee a JOIN tasks.Task t ON t.Id = a.TaskId WHERE {where} ORDER BY a.TaskId, a.Position;
            SELECT s.TaskId, s.Id, s.Title, s.Done, s.DoneAt, s.AssigneeId, s.AssigneeName, s.AssigneeEmail
                FROM tasks.Subtask s JOIN tasks.Task t ON t.Id = s.TaskId WHERE {where} ORDER BY s.TaskId, s.Position;
            SELECT n.TaskId, n.Id, n.At, n.ByName, n.Text, n.IsChange
                FROM tasks.Note n JOIN tasks.Task t ON t.Id = n.TaskId WHERE {where} ORDER BY n.TaskId, n.Seq;
            """, conn, tx);
        parameters(cmd.Parameters);
        var rows = new Dictionary<Guid, (WorkTask Task, List<TaskPerson> People, List<Subtask> Subtasks, List<TaskNote> Notes)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var t = new WorkTask
            {
                Id = r.GetGuid(0),
                Number = r.GetInt32(1),
                Title = r.GetString(2),
                Description = r.GetString(3),
                Lane = Enum.TryParse<TaskLane>(r.GetString(4), out var lane) ? lane : TaskLane.ToDo,
                Priority = Enum.TryParse<TaskPriority>(r.GetString(5), out var pr) ? pr : TaskPriority.Normal,
                DepartmentId = r.IsDBNull(6) ? Guid.Empty : r.GetGuid(6),
                DepartmentName = r.GetString(7),
                Due = r.IsDBNull(8) ? null : DateOnly.FromDateTime(r.GetDateTime(8)),
                ContactId = r.IsDBNull(9) ? null : r.GetGuid(9),
                ContactName = r.IsDBNull(10) ? null : r.GetString(10),
                CallId = r.IsDBNull(11) ? null : r.GetGuid(11),
                CallNumber = r.IsDBNull(12) ? null : r.GetInt32(12),
                CreatedAt = r.GetDateTimeOffset(13),
                CreatedBy = r.GetString(14),
                CreatedByEmail = r.IsDBNull(15) ? null : r.GetString(15),
                ModifiedAt = r.GetDateTimeOffset(16),
                DoneAt = r.IsDBNull(17) ? null : r.GetDateTimeOffset(17),
            };
            rows[t.Id] = (t, [], [], []);
        }
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            if (rows.TryGetValue(r.GetGuid(0), out var x))
                x.People.Add(new TaskPerson(r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            if (rows.TryGetValue(r.GetGuid(0), out var x))
                x.Subtasks.Add(new Subtask(r.GetGuid(1), r.GetString(2), r.GetBoolean(3),
                    r.IsDBNull(5) ? null : new TaskPerson(r.GetGuid(5), r.IsDBNull(6) ? "" : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)),
                    r.IsDBNull(4) ? null : r.GetDateTimeOffset(4)));
        await r.NextResultAsync(ct);
        while (await r.ReadAsync(ct))
            if (rows.TryGetValue(r.GetGuid(0), out var x))
                x.Notes.Add(new TaskNote(r.GetGuid(1), r.GetDateTimeOffset(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)));
        return rows.Values.Select(x => x.Task with { Assignees = x.People, Subtasks = x.Subtasks, Notes = x.Notes }).ToList();
    }

    private async Task<T> Run<T>(Func<SqlConnection, Task<T>> work, CancellationToken ct)
    {
        await using var conn = await SqlConnections.OpenAsync(connectionString, ct);
        try { return await work(conn); }
        catch (SqlException ex) when (ex.Number == 208) // invalid object name: the tasks tables aren't there yet
        {
            throw new CrmException(TablesMissing);
        }
        catch (SqlException ex) when (SqlConnections.Classify(ex) is { } reason) { throw new CrmException(SqlConnections.Explain(reason)); }
        catch (SqlException ex) { throw new CrmException(SqlConnections.Explain(ex)); }
    }

    public const string TablesMissing = "The task board's tables aren't in this database yet. An admin can press \"Set up the tables\" in Settings, in the \"Call extras database\" box.";

    private static string Cut(string? s, int max) => (s ?? "").Trim() is var t && t.Length > max ? t[..max] : t;
}
