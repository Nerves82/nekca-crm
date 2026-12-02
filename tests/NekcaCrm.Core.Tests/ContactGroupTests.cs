using NekcaCrm.Core;
using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;
using NekcaCrm.Core.TestData;

namespace NekcaCrm.Core.Tests;

public class ContactGroupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static (InMemoryCrmStore Store, FakeCrmData Data) Make()
    {
        var data = FakeCrmData.Generate(Now);
        return (new InMemoryCrmStore(new FixedClock(Now), data), data);
    }

    private static StaffMember Named(FakeCrmData d, string name) => d.Staff.First(s => s.Name.StartsWith(name));

    [Fact]
    public async Task Anyone_can_make_a_group_and_add_contacts_they_can_see()
    {
        var (store, d) = Make();
        var pat = Named(d, "Pat");
        var g = await store.CreateContactGroupAsync(pat, "  Coat drive helpers ");
        Assert.Equal("Coat drive helpers", g.Name);
        Assert.Equal(pat.Id, g.CreatedBy);
        await Assert.ThrowsAsync<CrmException>(() => store.CreateContactGroupAsync(Named(d, "Lee"), "coat drive HELPERS"));
        await Assert.ThrowsAsync<CrmException>(() => store.CreateContactGroupAsync(pat, " "));

        var mine = (await store.SearchContactsAsync(pat, null)).Take(3).Select(c => c.Id).ToList();
        Assert.Equal(3, await store.AddToContactGroupAsync(pat, g.Id, mine));
        Assert.Equal(0, await store.AddToContactGroupAsync(pat, g.Id, mine)); // already in it
        Assert.Equal(mine.Order(), (await store.SearchContactsAsync(pat, null, g.Id)).Select(c => c.Id).Order());

        var hidden = d.Contacts.First(c => !c.GroupIds.Overlaps(pat.GroupIds));
        await Assert.ThrowsAsync<CrmException>(() => store.AddToContactGroupAsync(pat, g.Id, [hidden.Id]));
    }

    [Fact]
    public async Task A_contact_can_be_in_many_groups()
    {
        var (store, d) = Make();
        var admin = Named(d, "Admin");
        var c = d.Contacts[0];
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var g = await store.CreateContactGroupAsync(admin, $"List {i}");
            await store.AddToContactGroupAsync(admin, g.Id, [c.Id]);
            ids.Add(g.Id);
        }
        Assert.Superset(ids.ToHashSet(), (await store.GetContactGroupIdsAsync(admin, c.Id)).ToHashSet());
        await store.RemoveFromContactGroupAsync(admin, ids[0], c.Id);
        Assert.DoesNotContain(ids[0], await store.GetContactGroupIdsAsync(admin, c.Id));
        Assert.Contains(ids[1], await store.GetContactGroupIdsAsync(admin, c.Id));
    }

    [Fact]
    public async Task Groups_never_reveal_contacts_outside_your_departments()
    {
        var (store, d) = Make();
        var admin = Named(d, "Admin");
        var pat = Named(d, "Pat");
        var g = await store.CreateContactGroupAsync(admin, "Everyone");
        await store.AddToContactGroupAsync(admin, g.Id, d.Contacts.Select(c => c.Id));
        var patSees = (await store.SearchContactsAsync(pat, null)).Count;
        Assert.Equal(patSees, (await store.SearchContactsAsync(pat, null, g.Id)).Count);
        Assert.True(patSees < d.Contacts.Count);
        var view = (await store.GetContactGroupsAsync(pat)).Single(v => v.Group.Id == g.Id);
        Assert.Equal(patSees, view.Members);
        Assert.Equal(d.Contacts.Count, (await store.GetContactGroupsAsync(admin)).Single(v => v.Group.Id == g.Id).Members);
    }

    [Fact]
    public async Task Only_the_maker_or_an_admin_renames_or_deletes()
    {
        var (store, d) = Make();
        var pat = Named(d, "Pat");
        var lee = Named(d, "Lee");
        var g = await store.CreateContactGroupAsync(pat, "Pat's list");
        await Assert.ThrowsAsync<CrmException>(() => store.RenameContactGroupAsync(lee, g.Id, "Lee's list"));
        await Assert.ThrowsAsync<CrmException>(() => store.DeleteContactGroupAsync(lee, g.Id));
        Assert.Equal("Pat's follow-ups", (await store.RenameContactGroupAsync(pat, g.Id, "Pat's follow-ups")).Name);

        var someone = (await store.SearchContactsAsync(pat, null))[0];
        await store.AddToContactGroupAsync(pat, g.Id, [someone.Id]);
        await store.DeleteContactGroupAsync(Named(d, "Admin"), g.Id);
        Assert.DoesNotContain(await store.GetContactGroupsAsync(pat), v => v.Group.Id == g.Id);
        Assert.DoesNotContain(g.Id, await store.GetContactGroupIdsAsync(pat, someone.Id));
        Assert.NotNull(await store.GetContactAsync(pat, someone.Id)); // the contact stays
    }

    [Fact]
    public void Fake_data_has_groups_with_members()
    {
        var d = FakeCrmData.Generate(Now);
        Assert.Equal(3, d.ContactGroups.Count);
        Assert.All(d.ContactGroups, g => Assert.Contains(d.ContactGroupMembers, m => m.Group == g.Id));
    }
}
