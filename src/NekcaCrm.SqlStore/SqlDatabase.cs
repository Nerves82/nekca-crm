using Microsoft.Data.SqlClient;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore;

/// <summary>The connection string for a server and database from Settings: Entra sign-in, never a password.</summary>
public static class SqlDatabase
{
    /// <summary>
    /// "nekca-client-server" or "nekca-client-server.database.windows.net" (with or without tcp: and a port) and a database
    /// name → a connection string that signs in with Microsoft ("Active Directory Interactive").
    /// </summary>
    public static string ConnectionString(string server, string database)
    {
        var host = Host(server);
        if (host.Length == 0) throw new CrmException("Enter the database server, like nekca-client-server.database.windows.net.");
        if (string.IsNullOrWhiteSpace(database)) throw new CrmException("Enter the database name, like nekca_client.");
        if (IsProd(host, database))
            throw new CrmException("Call extras use the DEV database for now; PROD isn't switched on for them yet.");
        return new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{host},1433",
            InitialCatalog = database.Trim(),
            Authentication = SqlAuthenticationMethod.ActiveDirectoryInteractive,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            ConnectTimeout = 60,
        }.ConnectionString;
    }

    /// <summary>The server's host name: a bare Azure SQL server name gets ".database.windows.net".</summary>
    public static string Host(string server)
    {
        var s = (server ?? "").Trim();
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        if (s.Contains("://")) s = Uri.TryCreate(s, UriKind.Absolute, out var u) ? u.Host : s;
        var comma = s.IndexOf(',');
        if (comma >= 0) s = s[..comma];
        s = s.Trim().TrimEnd('/').ToLowerInvariant();
        if (s.Length > 0 && !s.Contains('.')) s += ".database.windows.net";
        return s;
    }

    /// <summary>The agency's PROD server or database (nekca-prod-server / nekca_crm_prod): not for call extras yet.</summary>
    public static bool IsProd(string host, string database) =>
        host.Contains("prod", StringComparison.OrdinalIgnoreCase) || database.Contains("prod", StringComparison.OrdinalIgnoreCase);
}
