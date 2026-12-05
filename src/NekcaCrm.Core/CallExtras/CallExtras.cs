using NekcaCrm.Core.Model;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.Core.CallExtras;

/// <summary>
/// What the app adds to a call from the phone log List: later follow-up notes, the appointment and reminders. The phone
/// log stays the record of the call itself; these are kept in the app's database (Azure SQL), one per phone log row.
/// <paramref name="ContactId"/> is for later: the contact a call is linked to.
/// </summary>
public sealed record CallExtra(int ItemId, int CallNumber, Appointment? Appointment, IReadOnlyList<CallExtraNote> Notes,
    IReadOnlyList<Reminder> Reminders, DateTimeOffset ModifiedAt, Guid? ContactId = null);

/// <summary>A later follow-up note: who wrote it (name, and email when known), when, and what.</summary>
public sealed record CallExtraNote(Guid Id, DateTimeOffset At, string ByName, string? ByEmail, string Text);

/// <summary>The calls whose extras changed since <c>sinceVersion</c>, and the version to ask from next time.</summary>
public sealed record CallExtrasChanges(IReadOnlyList<CallExtra> Changed, long Version);

/// <summary>
/// Where call extras are kept. Every call is keyed by the phone log (<see cref="Lists.CallListSettings.PhoneLogKey"/>:
/// site and List name, so a test List and the real one never mix) and the phone log row's SharePoint item ID.
/// <see cref="InMemoryCallExtrasStore"/> for the preview and tests; the desktop app uses Azure SQL (NekcaCrm.SqlStore).
/// Failures are <see cref="CrmException"/>s with a message that's safe to show.
/// </summary>
public interface ICallExtrasStore
{
    /// <summary>Extras changed since <paramref name="sinceVersion"/> (0: all of them).</summary>
    Task<CallExtrasChanges> GetChangesAsync(string phoneLog, long sinceVersion, CancellationToken ct = default);
    Task<CallExtra> AddNoteAsync(string phoneLog, int itemId, int callNumber, CallExtraNote note, CancellationToken ct = default);
    /// <summary>Sets or (null) clears the call's appointment.</summary>
    Task<CallExtra> SetAppointmentAsync(string phoneLog, int itemId, int callNumber, Appointment? appointment, string byName, CancellationToken ct = default);
    /// <summary>Sets or (null) clears <paramref name="who"/>'s reminder on the call (one per person).</summary>
    Task<CallExtra> SetReminderAsync(string phoneLog, int itemId, int callNumber, string who, Reminder? reminder, CancellationToken ct = default);
    /// <summary>Links the call to a saved contact (null: unlinks it). The phone log row keeps the caller's name and number as typed.</summary>
    Task<CallExtra> SetContactAsync(string phoneLog, int itemId, int callNumber, Guid? contactId, string byName, CancellationToken ct = default);
}

/// <summary>Testing and setting up the call extras database from Settings (the host provides it; none in plain previews).</summary>
public interface ICallExtrasDatabase
{
    /// <summary>Signs in, connects and says whether the tables are there and up to date. Never throws.</summary>
    Task<CallExtrasDatabaseCheck> CheckAsync(string server, string database, CancellationToken ct = default);
    /// <summary>Creates or upgrades the tables (an admin, once). Never throws.</summary>
    Task<CallExtrasDatabaseCheck> SetUpAsync(string server, string database, CancellationToken ct = default);
}

/// <param name="Connected">Signed in and connected.</param>
/// <param name="TablesVersion">The tables' version in the database (0: not set up).</param>
/// <param name="LatestVersion">The version this app needs.</param>
/// <param name="Message">What happened, in plain words.</param>
/// <param name="ContactsReady">Whether contacts can be saved in this database (Fuel Intake's client tables with contact kinds).</param>
public sealed record CallExtrasDatabaseCheck(bool Connected, int TablesVersion, int LatestVersion, string Message, string? SignedInAs = null,
    bool ContactsReady = false)
{
    public bool Ok => Connected && TablesVersion >= LatestVersion;
}

/// <summary>Call extras in memory (the preview and tests): nothing is saved.</summary>
public sealed class InMemoryCallExtrasStore : ICallExtrasStore
{
    private readonly object gate = new();
    private readonly Dictionary<(string, int), (CallExtra Extra, long Version)> rows = [];
    private readonly TimeProvider clock;
    private long version;

    public InMemoryCallExtrasStore(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;

    /// <summary>Tests: make every call fail, as if the database couldn't be reached.</summary>
    public string? FailWith { get; set; }
    /// <summary>How long each call takes (the preview mimics Azure SQL; tests use none).</summary>
    public TimeSpan Delay { get; set; }

    private async Task Ready(CancellationToken ct)
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (FailWith is { } f) throw new CrmException(f);
    }

    public async Task<CallExtrasChanges> GetChangesAsync(string phoneLog, long sinceVersion, CancellationToken ct = default)
    {
        await Ready(ct);
        lock (gate)
            return new CallExtrasChanges(rows.Where(r => r.Key.Item1 == Key(phoneLog) && r.Value.Version > sinceVersion).Select(r => r.Value.Extra).ToList(), version);
    }

    public async Task<CallExtra> AddNoteAsync(string phoneLog, int itemId, int callNumber, CallExtraNote note, CancellationToken ct = default)
    {
        await Ready(ct);
        if (string.IsNullOrWhiteSpace(note.Text)) throw new CrmException("Write the note first.");
        return Change(phoneLog, itemId, callNumber, x => x with { Notes = [.. x.Notes, note with { Text = note.Text.Trim() }] });
    }

    public async Task<CallExtra> SetAppointmentAsync(string phoneLog, int itemId, int callNumber, Appointment? appointment, string byName, CancellationToken ct = default)
    {
        await Ready(ct);
        return Change(phoneLog, itemId, callNumber, x => x with { Appointment = appointment });
    }

    public async Task<CallExtra> SetReminderAsync(string phoneLog, int itemId, int callNumber, string who, Reminder? reminder, CancellationToken ct = default)
    {
        await Ready(ct);
        return Change(phoneLog, itemId, callNumber, x => x with
        {
            Reminders = [.. x.Reminders.Where(r => !Same(r.For, who)), .. reminder is null ? [] : new[] { reminder with { For = who.Trim() } }],
        });
    }

    public async Task<CallExtra> SetContactAsync(string phoneLog, int itemId, int callNumber, Guid? contactId, string byName, CancellationToken ct = default)
    {
        await Ready(ct);
        return Change(phoneLog, itemId, callNumber, x => x with { ContactId = contactId });
    }

    private CallExtra Change(string phoneLog, int itemId, int callNumber, Func<CallExtra, CallExtra> change)
    {
        lock (gate)
        {
            var key = (Key(phoneLog), itemId);
            var x = rows.TryGetValue(key, out var r) ? r.Extra : new CallExtra(itemId, callNumber, null, [], [], clock.GetUtcNow());
            x = change(x) with { CallNumber = callNumber, ModifiedAt = clock.GetUtcNow() };
            rows[key] = (x, ++version);
            return x;
        }
    }

    private static string Key(string phoneLog) => phoneLog.Trim().ToLowerInvariant();
    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
