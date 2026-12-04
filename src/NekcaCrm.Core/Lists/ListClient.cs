namespace NekcaCrm.Core.Lists;

/// <summary>Column kinds the call log cares about (SharePoint has more; they count as <see cref="Other"/>).</summary>
public enum ListColumnType { Text, Note, Choice, Person, Boolean, DateTime, Number, Other }

/// <summary>A List column: its internal name (what Graph uses in fields), the name people see, and its choices.</summary>
/// <param name="Multi">A person or choice column that holds several values (people picker with "allow multiple", or choice checkboxes).</param>
/// <param name="MaxLength">A single line of text's limit (SharePoint's is 255 unless set lower).</param>
/// <param name="AppendOnly">A multi-line text column with "Append changes to existing text" on.</param>
public sealed record ListColumn(string Name, string DisplayName, ListColumnType Type, IReadOnlyList<string> Choices, bool AllowsFillIn = false, bool ReadOnly = false, bool Multi = false,
    int? MaxLength = null, bool AppendOnly = false)
{
    /// <summary>What kind of column this is, in the words Lists uses.</summary>
    public string Kind => Type switch
    {
        ListColumnType.Text => $"single line of text, {MaxLength ?? 255} characters",
        ListColumnType.Note => AppendOnly ? "multiple lines of text, append changes on" : "multiple lines of text",
        ListColumnType.Choice => Multi ? "choice, several allowed" : "choice",
        ListColumnType.Person => Multi ? "person, several allowed" : "person",
        ListColumnType.Boolean => "yes/no",
        ListColumnType.DateTime => "date and time",
        ListColumnType.Number => "number",
        _ => "a type the app doesn't write",
    };

    public ListColumn(string name, string displayName, ListColumnType type) : this(name, displayName, type, []) { }
}

/// <summary>
/// One List row. Field values are normalized: text and choices are strings, yes/no is bool, numbers are double,
/// dates are <see cref="DateTimeOffset"/>, and a person column's value is under "{Name}LookupId" as an int.
/// </summary>
public sealed record ListItem(int Id, IReadOnlyDictionary<string, object?> Fields, DateTimeOffset Modified)
{
    public object? this[string name] => Fields.GetValueOrDefault(name);
}

/// <summary>Someone the List's site knows (for person columns): the site's number for them, their name and email.</summary>
public sealed record ListUser(int LookupId, string Name, string? Email);

/// <summary>What changed since the last call. <see cref="Reset"/>: this is everything; forget what you had.</summary>
public sealed record ListChanges(IReadOnlyList<ListItem> Changed, IReadOnlyList<int> Deleted, bool Reset);

/// <summary>
/// Reads and writes one Microsoft List as the signed-in person (so it can only do what they could do in Lists).
/// <see cref="GraphListClient"/> talks to Microsoft Graph; <see cref="TestData.FakeListClient"/> is a pretend List.
/// </summary>
public interface IListClient
{
    Task<IReadOnlyList<ListColumn>> GetColumnsAsync(CancellationToken ct = default);
    /// <summary>The first call returns every row (Reset); later calls return what changed since the previous call.</summary>
    Task<ListChanges> GetChangesAsync(CancellationToken ct = default);
    /// <summary>
    /// Just the rows created since <paramref name="since"/>, for a quick first look (the full read follows in the
    /// background). Null when the List can't answer that quickly; then everything is read first.
    /// </summary>
    Task<IReadOnlyList<ListItem>?> GetRecentAsync(DateTimeOffset since, CancellationToken ct = default);
    Task<ListItem> CreateItemAsync(IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default);
    Task<ListItem> UpdateItemAsync(int id, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default);
    Task DeleteItemAsync(int id, CancellationToken ct = default);
    /// <summary>People the site knows, for person columns.</summary>
    Task<IReadOnlyList<ListUser>> GetUsersAsync(CancellationToken ct = default);
    /// <summary>The signed-in person's name and email.</summary>
    Task<(string Name, string? Email)> GetMeAsync(CancellationToken ct = default);
}

/// <summary>Something went wrong talking to the List: the message is safe to show (it never contains List data).</summary>
public sealed class ListException(string message, Exception? inner = null) : Exception(message, inner);
