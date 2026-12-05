using NekcaCrm.Core.Contacts;
using NekcaCrm.Core.Model;

namespace NekcaCrm.Core.Actions;

/// <summary>Where an "I want to..." menu is.</summary>
public enum ActionPlace
{
    Contact,
    Call,
}

/// <summary>What the menu knows about the contact (or call's caller) it's for.</summary>
/// <param name="ContactSaved">The contact is a saved contact (on a call: the caller was saved or picked).</param>
/// <param name="SharedClients">Contacts are in the shared client table (crm.Client), so other apps can open them.</param>
/// <param name="Applications">The contact's program applications, when known (null: not looked up here).</param>
public sealed record ActionContext(
    ActionPlace Place, StaffMember Me, Contact Contact, bool ContactSaved, bool SharedClients,
    IReadOnlyList<ProgramApplication>? Applications = null);

/// <summary>One entry in an "I want to..." menu, ready to show.</summary>
/// <param name="Href">A link another app handles (e.g. nekca-fuel-intake://...).</param>
/// <param name="NotNowWhy">Shown greyed out with this reason (everyone sees every action; some don't fit this contact).</param>
public sealed record OfferedAction(string Id, string Program, string Label, string Hint, string Href, string? NotNowWhy = null)
{
    public bool Available => NotNowWhy is null;
    /// <summary>Done inside the CRM (no link): the menu tells the screen it's on which action was picked.</summary>
    public bool InApp => Href.Length == 0;
}

/// <summary>
/// An action that belongs to one program (or connected app), offered in the "I want to..." menu on calls and contacts.
/// New ones are added to <see cref="ProgramActions.All"/> and ship with an app update.
/// </summary>
/// <param name="Id">Stable id (remembered as a recent pick on each computer).</param>
/// <param name="Program">The heading it's listed under ("Crisis Fuel").</param>
/// <param name="OnlyForGroups">
/// Later, maybe (Steve, Dec 2026: "show all to everyone and we may filter by role later"): the staff groups that see it.
/// Null: everyone.
/// </param>
public sealed record ProgramAction(string Id, string Program, Func<ActionContext, OfferedAction> Offer, IReadOnlySet<Guid>? OnlyForGroups = null);

/// <summary>
/// The "I want to..." menu (Steve, Dec 2026): anything specific to one program lives here instead of as its own button,
/// so more programs and apps can be added as they connect. Built in; everyone sees every action for now.
/// </summary>
public static class ProgramActions
{
    public const string StartFuelApplication = "fuel.application";
    /// <summary>Opens "New task" filled in from the call or contact, linked to it (the task board, Dec 2026).</summary>
    public const string MakeTask = "task.new";

    public static IReadOnlyList<ProgramAction> All { get; } =
    [
        new(StartFuelApplication, "Crisis Fuel", c =>
        {
            var open = c.Applications?.Any(a => a.Program == FuelIntakeLink.Program) == true;
            var why = !c.SharedClients ? "Needs the shared client list (the agency database)."
                : !c.ContactSaved ? "Save the caller as a contact first."
                : c.Contact.Kind != ContactKind.Client ? $"Only for clients (this contact is a {c.Contact.Kind.ToString().ToLowerInvariant()})."
                : null;
            return new OfferedAction(StartFuelApplication, "Crisis Fuel",
                open ? "Open their fuel application" : "Start a fuel application",
                "Opens Fuel Intake with this client filled in", FuelIntakeLink.For(c.Contact.Id), why);
        }),
        new(MakeTask, "Tasks", c => new OfferedAction(MakeTask, "Tasks", "Make a task",
            c.Place == ActionPlace.Call ? "A card on the task board, linked to this call" : "A card on the task board, linked to this contact", "",
            c.Place == ActionPlace.Contact && !c.ContactSaved ? "Save the contact first." : null)),
    ];

    /// <summary>
    /// The menu for <paramref name="context"/>: "Recent" (this computer's last picks that can be used now) first, then
    /// every action under its program, programs in A–Z order. Actions limited to some groups are left out for others.
    /// </summary>
    public static IReadOnlyList<(string Heading, IReadOnlyList<OfferedAction> Actions)> Menu(
        ActionContext context, IReadOnlyList<string> recentIds, IReadOnlyList<ProgramAction>? actions = null)
    {
        var offered = (actions ?? All)
            .Where(a => a.OnlyForGroups is null || context.Me.IsAdmin || a.OnlyForGroups.Overlaps(context.Me.GroupIds))
            .Select(a => a.Offer(context)).ToList();
        var recent = recentIds.Select(id => offered.FirstOrDefault(o => o.Id == id)).OfType<OfferedAction>().Where(o => o.Available).ToList();
        var menu = new List<(string, IReadOnlyList<OfferedAction>)>();
        if (recent.Count > 0 && offered.Count > 3) menu.Add(("Recent", recent));
        menu.AddRange(offered.GroupBy(o => o.Program).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<OfferedAction>)g.OrderBy(o => o.Available ? 0 : 1).ToList())));
        return menu;
    }
}
