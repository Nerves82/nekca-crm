namespace NekcaCrm.Core;

/// <summary>Facts about the running app that the screens show (version, which database it talks to).</summary>
/// <param name="AppVersion">e.g. "0.1.12 (abc1234)".</param>
/// <param name="Environment">"Development" or "Production". Development builds must only ever see test data.</param>
public sealed record HostInfo(string AppVersion, string Environment = "Development")
{
    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);
}
