using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Rules;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore;

/// <summary>
/// Contacts in crm.Client, the table Fuel Intake keeps its clients in (Fuel Intake owns that schema: its script 004 adds
/// Kind, Organization and crm.ClientStaffGroup). This store reads and writes only the shared columns: it never touches
/// date of birth, households, SSNs or program cases, and never deletes. Every save is written to crm.AuditLog.
/// </summary>
/// <param name="testData">Marks contacts this store creates as test data (crm.Client.IsTestData); true on the DEV database.</param>
public sealed class SqlContactStore(string connectionString, bool testData) : IContactStore
{
    private const string Columns = "c.ClientId, c.Kind, c.FirstName, c.LastName, c.Organization, c.Phone, c.Email, c.Address, c.City, c.State, c.Zip, c.CreatedAt, c.UpdatedAt";

    /// <summary>The phone column with the usual punctuation taken out (Fuel Intake keeps it as typed).</summary>
    private const string PhoneDigits = "REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(ISNULL(c.Phone, ''), '(', ''), ')', ''), '-', ''), ' ', ''), '.', ''), '+', '')";

    public Task<IReadOnlyList<Contact>> SearchAsync(string? query, int max = 200, CancellationToken ct = default) => Run(async conn =>
    {
        var where = new StringBuilder("c.DeletedAt IS NULL");
        var ps = new List<SqlParameter> { new("@max", SqlDbType.Int) { Value = Math.Clamp(max, 1, 1000) } };
        string order;
        if (string.IsNullOrWhiteSpace(query)) order = "c.UpdatedAt DESC";
        else
        {
            order = "c.LastName, c.FirstName, c.Organization";
            if (Phone.Normalize(query) is { } phone)
            {
                where.Append($" AND ({PhoneDigits} = @p OR {PhoneDigits} = '1' + @p)");
                ps.Add(new SqlParameter("@p", SqlDbType.NVarChar, 30) { Value = phone });
            }
            else
            {
                var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8).ToList();
                for (var i = 0; i < words.Count; i++)
                {
                    var w = $"@w{i}";
                    where.Append(words[i].All(char.IsAsciiDigit)
                        ? $" AND ({PhoneDigits} LIKE {w} OR c.Zip LIKE {w})"
                        : $" AND (c.FirstName LIKE {w} OR c.LastName LIKE {w} OR c.Organization LIKE {w} OR c.Email LIKE {w} OR c.City LIKE {w} OR c.Address LIKE {w})");
                    ps.Add(new SqlParameter(w, SqlDbType.NVarChar, 210) { Value = $"%{Like(words[i])}%" });
                }
            }
        }
        return await ReadAsync(conn, $"SELECT TOP (@max) {Columns} FROM crm.Client c WHERE {where} ORDER BY {order}", ps, ct);
    }, ct);

    public Task<IReadOnlyList<Contact>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return Task.FromResult<IReadOnlyList<Contact>>([]);
        return Run(conn => ReadAsync(conn,
            $"SELECT {Columns} FROM crm.Client c WHERE c.DeletedAt IS NULL AND c.ClientId IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON(@ids))",
            [new SqlParameter("@ids", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(ids.Distinct()) }], ct), ct);
    }

    public Task<IReadOnlyList<Contact>> FindByPhoneAsync(string digits, int max = 8, CancellationToken ct = default)
    {
        var d = new string((digits ?? "").Where(char.IsAsciiDigit).ToArray());
        if (d.Length == 11 && d[0] == '1') d = d[1..];
        if (d.Length < 3) return Task.FromResult<IReadOnlyList<Contact>>([]);
        return Run(conn => ReadAsync(conn, $"""
            SELECT TOP (@max) {Columns} FROM crm.Client c
            WHERE c.DeletedAt IS NULL AND {PhoneDigits} LIKE @like
            ORDER BY CASE WHEN {PhoneDigits} LIKE @starts THEN 0 ELSE 1 END, c.LastName, c.FirstName, c.Organization
            """,
            [
                new SqlParameter("@max", SqlDbType.Int) { Value = Math.Clamp(max, 1, 100) },
                new SqlParameter("@like", SqlDbType.NVarChar, 40) { Value = $"%{d}%" },
                new SqlParameter("@starts", SqlDbType.NVarChar, 40) { Value = $"{d}%" },
            ], ct), ct);
    }

    public Task<IReadOnlyList<Contact>> FindPossibleMatchesAsync(Contact draft, CancellationToken ct = default)
    {
        var d = ContactRules.Clean(draft);
        var phone = Phone.Normalize(d.Phone);
        var last = d.LastName.Length > 0 ? d.LastName : null;
        var org = last is null ? d.Organization : null;
        if (phone is null && last is null && org is null) return Task.FromResult<IReadOnlyList<Contact>>([]);
        return Run(async conn =>
        {
            var found = await ReadAsync(conn, $"""
                SELECT TOP (50) {Columns} FROM crm.Client c
                WHERE c.DeletedAt IS NULL AND c.ClientId <> @id
                  AND ((@phone IS NOT NULL AND ({PhoneDigits} = @phone OR {PhoneDigits} = '1' + @phone))
                    OR (@last IS NOT NULL AND c.LastName = @last)
                    OR (@org IS NOT NULL AND (c.LastName IS NULL OR c.LastName = '') AND c.Organization = @org))
                """,
                [
                    new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = d.Id },
                    new SqlParameter("@phone", SqlDbType.NVarChar, 30) { Value = (object?)phone ?? DBNull.Value },
                    new SqlParameter("@last", SqlDbType.NVarChar, 100) { Value = (object?)last ?? DBNull.Value },
                    new SqlParameter("@org", SqlDbType.NVarChar, 200) { Value = (object?)org ?? DBNull.Value },
                ], ct);
            return ContactMatching.Rank(d, found);
        }, ct);
    }

    public Task<Contact> SaveAsync(Contact contact, string byName, CancellationToken ct = default)
    {
        var c = ContactMatching.Shareable(contact);
        return Run(async conn =>
        {
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            bool exists;
            await using (var cmd = new SqlCommand("SELECT COUNT(*) FROM crm.Client WITH (UPDLOCK, HOLDLOCK) WHERE ClientId = @id AND DeletedAt IS NULL", conn, tx))
            {
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = c.Id;
                exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
            }
            await using (var cmd = new SqlCommand(exists
                ? """
                  UPDATE crm.Client SET Kind = @kind, FirstName = @first, LastName = @last, Organization = @org, Phone = @phone,
                      Email = @email, Address = @street, City = @town, State = @state, Zip = @zip,
                      UpdatedAt = SYSDATETIMEOFFSET(), UpdatedBy = @who
                  WHERE ClientId = @id
                  """
                : """
                  INSERT crm.Client (ClientId, Kind, FirstName, LastName, Organization, Phone, Email, Address, City, State, Zip, IsTestData, CreatedBy, UpdatedBy)
                  VALUES (@id, @kind, @first, @last, @org, @phone, @email, @street, @town, @state, @zip, @test, @who, @who)
                  """, conn, tx))
            {
                var p = cmd.Parameters;
                p.Add("@id", SqlDbType.UniqueIdentifier).Value = c.Id;
                p.Add("@kind", SqlDbType.VarChar, 20).Value = c.Kind.ToString();
                p.Add("@first", SqlDbType.NVarChar, 100).Value = Text(c.FirstName, 100);
                p.Add("@last", SqlDbType.NVarChar, 100).Value = Text(c.LastName, 100);
                p.Add("@org", SqlDbType.NVarChar, 200).Value = Text(c.Organization, 200);
                p.Add("@phone", SqlDbType.NVarChar, 30).Value = Text(c.Phone, 30);
                p.Add("@email", SqlDbType.NVarChar, 254).Value = Text(c.Email, 254);
                p.Add("@street", SqlDbType.NVarChar, 200).Value = Text(c.Address.Street, 200);
                p.Add("@town", SqlDbType.NVarChar, 100).Value = Text(c.Address.Town, 100);
                p.Add("@state", SqlDbType.NVarChar, 20).Value = Text(c.Address.State, 20);
                p.Add("@zip", SqlDbType.NVarChar, 10).Value = Text(c.Address.Zip, 10);
                p.Add("@test", SqlDbType.Bit).Value = testData;
                p.Add("@who", SqlDbType.NVarChar, 200).Value = Text(byName, 200);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = new SqlCommand("""
                DELETE crm.ClientStaffGroup WHERE ClientId = @id;
                INSERT crm.ClientStaffGroup (ClientId, GroupId) SELECT @id, CAST([value] AS uniqueidentifier) FROM OPENJSON(@groups);
                INSERT crm.AuditLog (Who, Action, ClientId) VALUES (@who, @action, @id);
                """, conn, tx))
            {
                cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = c.Id;
                cmd.Parameters.Add("@groups", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(c.GroupIds.Distinct());
                cmd.Parameters.Add("@who", SqlDbType.NVarChar, 200).Value = Text(byName, 200);
                cmd.Parameters.Add("@action", SqlDbType.VarChar, 40).Value = exists ? "CRM Save contact" : "CRM Create contact";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            var saved = (await ReadAsync(conn, $"SELECT {Columns} FROM crm.Client c WHERE c.ClientId = @id",
                [new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = c.Id }], ct, tx)).Single();
            await tx.CommitAsync(ct);
            return saved;
        }, ct);
    }

    public Task<IReadOnlyList<ProgramApplication>> GetApplicationsAsync(Guid contactId, CancellationToken ct = default) => Run(async conn =>
    {
        var list = new List<ProgramApplication>();
        await using var cmd = new SqlCommand("""
            SELECT CaseId, Program, JSON_VALUE(Answers, '$.application.status'), CaseNumber, CreatedAt, UpdatedAt, FormVersion
            FROM crm.ProgramCase WHERE ClientId = @id AND DeletedAt IS NULL ORDER BY UpdatedAt DESC
            """, conn);
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = contactId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new ProgramApplication(r.GetGuid(0), r.GetString(1), Str(r, 2), Str(r, 3), r.GetDateTimeOffset(4), r.GetDateTimeOffset(5), r.GetInt32(6) > 0));
        return (IReadOnlyList<ProgramApplication>)list;
    }, ct);

    /// <summary>Runs <paramref name="select"/> (columns as <see cref="Columns"/>, crm.Client as c) and adds each contact's staff groups.</summary>
    private static async Task<IReadOnlyList<Contact>> ReadAsync(SqlConnection conn, string select, IEnumerable<SqlParameter> parameters, CancellationToken ct, SqlTransaction? tx = null)
    {
        var list = new List<Contact>();
        await using (var cmd = new SqlCommand(select, conn, tx))
        {
            foreach (var p in parameters) cmd.Parameters.Add(p);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                list.Add(new Contact
                {
                    Id = r.GetGuid(0),
                    Kind = Enum.TryParse<ContactKind>(r.GetString(1), out var k) ? k : ContactKind.Other,
                    FirstName = Str(r, 2) ?? "",
                    LastName = Str(r, 3) ?? "",
                    Organization = Str(r, 4),
                    Phone = Str(r, 5) is { } phone ? Phone.Normalize(phone) ?? phone : null,
                    Email = Str(r, 6),
                    Address = new Address(Str(r, 7) ?? "", Str(r, 8) ?? "", Str(r, 9) ?? "VT", Str(r, 10) ?? ""),
                    CreatedAt = r.GetDateTimeOffset(11),
                    UpdatedAt = r.GetDateTimeOffset(12),
                });
            }
        }
        if (list.Count == 0) return list;
        var groups = new Dictionary<Guid, HashSet<Guid>>();
        await using (var cmd = new SqlCommand(
            "SELECT ClientId, GroupId FROM crm.ClientStaffGroup WHERE ClientId IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON(@ids))", conn, tx))
        {
            cmd.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(list.Select(c => c.Id));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                if (!groups.TryGetValue(r.GetGuid(0), out var set)) groups[r.GetGuid(0)] = set = [];
                set.Add(r.GetGuid(1));
            }
        }
        return list.Select(c => groups.TryGetValue(c.Id, out var g) ? c with { GroupIds = g } : c).ToList();
    }

    private async Task<T> Run<T>(Func<SqlConnection, Task<T>> work, CancellationToken ct)
    {
        await using var conn = await SqlConnections.OpenAsync(connectionString, ct);
        try { return await work(conn); }
        catch (SqlException ex) when (Missing(ex)) { throw new CrmException(NotSetUp); }
        catch (SqlException ex) when (SqlConnections.Classify(ex) is { } reason) { throw new CrmException(SqlConnections.Explain(reason)); }
        catch (SqlException ex) { throw new CrmException(SqlConnections.Explain(ex)); }
    }

    /// <summary>Shown when crm.Client is missing, or doesn't have Fuel Intake's update 4 yet.</summary>
    public const string NotSetUp =
        "Contacts can't be saved in this database yet: its client tables need Fuel Intake's update that adds contact kinds (update 4). Ask Steve to run it.";

    // 207: invalid column (Kind / Organization not there yet); 208: invalid object (crm.Client / crm.ClientStaffGroup missing)
    private static bool Missing(SqlException ex) => ex.Errors.Cast<SqlError>().Any(e => e.Number is 207 or 208);

    private static string? Str(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static object Text(string? s, int max) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s.Trim() is var t && t.Length > max ? t[..max] : t;
    private static string Like(string w) => w.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

    /// <summary>True when the database has crm.Client with Fuel Intake's update 4 (contact kinds).</summary>
    public static async Task<bool> ReadyAsync(SqlConnection conn, CancellationToken ct = default)
    {
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN COL_LENGTH('crm.Client', 'Kind') IS NOT NULL AND OBJECT_ID('crm.ClientStaffGroup') IS NOT NULL THEN 1 ELSE 0 END", conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }
}
