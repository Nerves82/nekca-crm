namespace NekcaCrm.Core.Model;

/// <summary>NEKCA's departments, as in the Microsoft Lists call log (whose choices carry an "AA " prefix).</summary>
public static class Departments
{
    public static readonly IReadOnlyList<string> All =
        ["Admin", "CIS", "Economic", "Food", "FRCLake", "FRCLI", "Fuel", "HS", "HSCen", "HSLyn", "Housing", "IT", "Justice",
         "Outreach", "Thrift", "Youth"];

    /// <summary>Longer names shown as a hint where there's room.</summary>
    public static string? Description(string name) => name switch { "HS" => "Head Start", _ => null };

    /// <summary>"AA Fuel" (a List choice) becomes "Fuel"; null when it isn't a known department.</summary>
    public static string? FromListChoice(string? choice)
    {
        if (string.IsNullOrWhiteSpace(choice)) return null;
        var t = choice.Trim();
        if (t.StartsWith("AA ", StringComparison.OrdinalIgnoreCase)) t = t[3..].Trim();
        return All.FirstOrDefault(d => d.Equals(t, StringComparison.OrdinalIgnoreCase));
    }
}
