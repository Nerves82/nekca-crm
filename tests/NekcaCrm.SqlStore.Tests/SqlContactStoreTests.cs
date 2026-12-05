using Microsoft.Data.SqlClient;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore.Tests;

/// <summary>Contacts in Fuel Intake's crm.Client table (its scripts 001 and 004, copied in FuelIntakeSchema/). Made-up data only.</summary>
public class SqlContactStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly SemaphoreSlim setUp = new(1, 1);
    private static readonly HashSet<string> ready = [];

    private async Task<SqlContactStore> Store()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "NEKCACRM_TEST_SQL isn't set (no SQL Server to test against).");
        await setUp.WaitAsync();
        try
        {
            if (ready.Add(db.ConnectionString))
                foreach (var file in new[] { "001_crm_core.sql", "004_contacts.sql" })
                    await RunScript(Path.Combine(AppContext.BaseDirectory, "FuelIntakeSchema", file));
        }
        finally { setUp.Release(); }
        return new SqlContactStore(db.ConnectionString, testData: true);
    }

    private async Task RunScript(string path)
    {
        await using var conn = new SqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        foreach (var batch in SqlSchema.Batches(await File.ReadAllTextAsync(path)))
        {
            await using var cmd = new SqlCommand(batch, conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static readonly Guid Fuel = Guid.Parse("00000000-0000-0000-0000-0000000000f1");
    private static readonly Guid Housing = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private static Contact Fake(string first, string last, string phone, string town = "Newport") => new()
    {
        FirstName = first, LastName = last, Phone = phone, Email = $"{first}.{last}@example.com".ToLowerInvariant(),
        Address = new Address("1 Pretend Rd", town, "VT", "05855"), GroupIds = new HashSet<Guid> { Fuel },
    };

    [SkippableFact]
    public async Task A_contact_is_saved_as_a_crm_Client_row_without_ssn_or_birth_date()
    {
        var store = await Store();
        var c = Fake("Testy", "Rowsaver", "8025550101") with { Ssn = "000123456", DateOfBirth = new DateOnly(1970, 5, 5), Kind = ContactKind.Client };
        var saved = await store.SaveAsync(c, "Robin Frontdesk");
        Assert.Equal(c.Id, saved.Id);
        Assert.Null(saved.Ssn);
        Assert.Null(saved.DateOfBirth);
        Assert.Equal("Newport", saved.Address.Town);
        Assert.Equal([Fuel], saved.GroupIds);
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.Client WHERE ClientId = '{c.Id}' AND Kind = 'Client' AND IsTestData = 1 AND DateOfBirth IS NULL AND CreatedBy = 'Robin Frontdesk'"));
        Assert.Equal(0, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.HouseholdMember WHERE ClientId = '{c.Id}'"));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.AuditLog WHERE ClientId = '{c.Id}' AND Action = 'CRM Create contact'"));
    }

    [SkippableFact]
    public async Task Saving_again_updates_the_row_and_its_programs_but_keeps_what_Fuel_Intake_wrote()
    {
        var store = await Store();
        var c = await store.SaveAsync(Fake("Testy", "Updater", "8025550102"), "Robin Frontdesk");
        // Fuel Intake has since added the birth date (the CRM never reads or writes it)
        await db.ScalarAsync<int>($"UPDATE crm.Client SET DateOfBirth = '1980-01-01' WHERE ClientId = '{c.Id}'; SELECT 1");
        var again = await store.SaveAsync(c with { Kind = ContactKind.Landlord, Organization = "Pretend Rentals", GroupIds = new HashSet<Guid> { Fuel, Housing } }, "Sam Desk");
        Assert.Equal(ContactKind.Landlord, again.Kind);
        Assert.Equal("Pretend Rentals", again.Organization);
        Assert.Equal(new HashSet<Guid> { Fuel, Housing }, again.GroupIds);
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.Client WHERE ClientId = '{c.Id}' AND DateOfBirth = '1980-01-01' AND UpdatedBy = 'Sam Desk'"));
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT COUNT(*) FROM crm.AuditLog WHERE ClientId = '{c.Id}' AND Action = 'CRM Save contact'"));
    }

    [SkippableFact]
    public async Task Search_finds_by_words_and_phone_including_Fuel_Intake_clients_typed_with_punctuation()
    {
        var store = await Store();
        var mine = await store.SaveAsync(Fake("Morgan", "Wordsearch", "8025550103", "Barton"), "Robin Frontdesk");
        // a Fuel Intake client: phone as typed, no kind given (so Client), no programs
        var fuelClient = Guid.NewGuid();
        await db.ScalarAsync<int>($"""
            INSERT crm.Client (ClientId, FirstName, LastName, Phone, City, IsTestData) VALUES ('{fuelClient}', 'Jamie', 'Wordsearch', '(802) 555-0104', 'Derby', 1);
            SELECT 1
            """);
        Assert.Equal(2, (await store.SearchAsync("wordsearch")).Count);
        Assert.Equal(mine.Id, Assert.Single(await store.SearchAsync("wordsearch barton")).Id);
        var byPhone = Assert.Single(await store.SearchAsync("802-555-0104"));
        Assert.Equal(fuelClient, byPhone.Id);
        Assert.Equal("8025550104", byPhone.Phone);
        Assert.Equal(ContactKind.Client, byPhone.Kind);
        Assert.Empty(byPhone.GroupIds);
        Assert.Equal(fuelClient, Assert.Single(await store.FindByPhoneAsync("5550104")).Id);
        Assert.Empty(await store.SearchAsync("wordsearch 100%_["));
    }

    [SkippableFact]
    public async Task Possible_duplicates_are_by_phone_or_last_name_likely_ones_first()
    {
        var store = await Store();
        var both = await store.SaveAsync(Fake("Alexis", "Dupecheck", "8025550105"), "Robin Frontdesk");
        var phoneOnly = await store.SaveAsync(Fake("Jo", "Elsewise", "8025550105"), "Robin Frontdesk");
        var nameOnly = await store.SaveAsync(Fake("Al", "Dupecheck", "8025550106"), "Robin Frontdesk");
        await store.SaveAsync(Fake("Sam", "Unrelated", "8025550107"), "Robin Frontdesk");

        var found = await store.FindPossibleMatchesAsync(Fake("Alex", "Dupecheck", "(802) 555-0105"));
        Assert.Equal([both.Id, phoneOnly.Id, nameOnly.Id], found.Select(c => c.Id));
        // a contact is never its own duplicate
        Assert.DoesNotContain(await store.FindPossibleMatchesAsync(both), c => c.Id == both.Id);
    }

    [SkippableFact]
    public async Task A_clients_Fuel_Intake_applications_are_read_with_their_status()
    {
        var store = await Store();
        var c = await store.SaveAsync(Fake("Casey", "Hasapp", "8025550110"), "Robin Frontdesk");
        Assert.Empty(await store.GetApplicationsAsync(c.Id));
        await db.ScalarAsync<int>($$$"""
            INSERT crm.ProgramCase (ClientId, Program, CaseNumber, FolderName, FormVersion, Answers, IsTestData)
            VALUES ('{{{c.Id}}}', 'CrisisFuel', 'T555', '_TEST Hasapp, Casey', 1, '{"application":{"status":"Approved"}}', 1),
                   ('{{{c.Id}}}', 'CrisisFuel', NULL, '_TEST Hasapp, Casey (2)', 0, '{}', 1);
            UPDATE crm.ProgramCase SET DeletedAt = SYSDATETIMEOFFSET() WHERE FolderName = '_TEST Hasapp, Casey (2)';
            SELECT 1
            """);
        var a = Assert.Single(await store.GetApplicationsAsync(c.Id));
        Assert.Equal(("CrisisFuel", "Approved", "T555", true), (a.Program, a.Status, a.CaseNumber, a.Started));
    }

    [SkippableFact]
    public async Task GetMany_leaves_out_deleted_and_unknown_contacts()
    {
        var store = await Store();
        var a = await store.SaveAsync(Fake("Kept", "Getmany", "8025550108"), "Robin Frontdesk");
        var b = await store.SaveAsync(Fake("Gone", "Getmany", "8025550109"), "Robin Frontdesk");
        await db.ScalarAsync<int>($"UPDATE crm.Client SET DeletedAt = SYSDATETIMEOFFSET() WHERE ClientId = '{b.Id}'; SELECT 1");
        Assert.Equal([a.Id], (await store.GetManyAsync([a.Id, b.Id, Guid.NewGuid()])).Select(c => c.Id));
        Assert.Empty(await store.GetManyAsync([]));
    }
}

/// <summary>A database whose client tables don't have Fuel Intake's update 4 yet.</summary>
public class SqlContactStoreNotReadyTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    [SkippableFact]
    public async Task Without_Fuel_Intakes_update_4_staff_are_told_what_to_do()
    {
        Skip.If(string.IsNullOrWhiteSpace(TestDatabase.Server), "NEKCACRM_TEST_SQL isn't set (no SQL Server to test against).");
        await using (var conn = new SqlConnection(db.ConnectionString))
        {
            await conn.OpenAsync();
            foreach (var batch in SqlSchema.Batches(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "FuelIntakeSchema", "001_crm_core.sql"))))
            {
                await using var cmd = new SqlCommand(batch, conn);
                await cmd.ExecuteNonQueryAsync();
            }
        }
        var store = new SqlContactStore(db.ConnectionString, testData: true);
        var ex = await Assert.ThrowsAsync<CrmException>(() => store.SearchAsync("anyone"));
        Assert.Equal(SqlContactStore.NotSetUp, ex.Message);

        await SqlSchema.ApplyAsync(db.ConnectionString);
        var check = await new SqlCallExtrasDatabase((_, _) => db.ConnectionString).CheckAsync("x", "y");
        Assert.True(check.Ok, check.Message);
        Assert.False(check.ContactsReady);
        Assert.Contains("update 4", check.Message);
    }
}
