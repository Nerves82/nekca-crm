using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.UI.Services;

public enum Screen { Contacts, Contact, EditContact, FollowUps }

/// <summary>Which screen is showing and who is using the app. One per window.</summary>
public sealed class CrmSession(ICrmStore store, TimeProvider clock)
{
    public ICrmStore Store { get; } = store;
    public TimeProvider Clock { get; } = clock;
    public Screen Screen { get; private set; } = Screen.Contacts;
    public Guid? ContactId { get; private set; }
    public string Query { get; set; } = "";
    public StaffMember Me { get; private set; } = new();
    public IReadOnlyList<StaffMember> Staff { get; private set; } = [];
    public IReadOnlyList<StaffGroup> Groups { get; private set; } = [];
    public bool Ready { get; private set; }

    public event Action? Changed;

    public DateTimeOffset Now => Clock.GetLocalNow();
    public DateOnly Today => DateOnly.FromDateTime(Now.DateTime);

    public async Task InitializeAsync()
    {
        if (Ready) return;
        Staff = await Store.GetStaffAsync();
        Groups = await Store.GetGroupsAsync();
        Me = Staff.FirstOrDefault() ?? new StaffMember { Name = "Nobody" };
        Ready = true;
    }

    /// <summary>Until sign-in exists, the preview lets you act as any fake staff member to see what they'd see.</summary>
    public void ActAs(Guid staffId)
    {
        Me = Staff.FirstOrDefault(s => s.Id == staffId) ?? Me;
        if (Screen is Screen.Contact or Screen.EditContact) Show(Screen.Contacts);
        else Notify();
    }

    public void Show(Screen screen, Guid? contactId = null)
    {
        Screen = screen;
        ContactId = contactId;
        Notify();
    }

    public string StaffName(Guid id) => Staff.FirstOrDefault(s => s.Id == id)?.Name ?? "Unknown";
    public string GroupName(Guid id) => Groups.FirstOrDefault(g => g.Id == id)?.Name ?? "Unknown group";

    public void Notify() => Changed?.Invoke();
}
