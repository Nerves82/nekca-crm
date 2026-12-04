using Microsoft.Data.SqlClient;
using NekcaCrm.Core.Storage;

namespace NekcaCrm.SqlStore;

/// <summary>Why the database can't be used just now.</summary>
public enum UnavailableReason
{
    /// <summary>The database is paused (Azure pauses it when nobody has used it for a while) and is starting up.</summary>
    WakingUp,
    /// <summary>No internet connection, or the network is in the way.</summary>
    Unreachable,
}

/// <summary>
/// Opening a connection. A paused Azure SQL database (serverless, it pauses when idle and takes ~30-60 s to wake) is
/// waited out; anything else comes back as a <see cref="CrmException"/> with a plain message instead of a SQL error.
/// </summary>
public static class SqlConnections
{
    /// <summary>How long to keep trying while the database wakes up.</summary>
    public static TimeSpan WakeUpWait { get; set; } = TimeSpan.FromSeconds(90);

    public static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        for (var attempt = 1; ; attempt++)
        {
            var conn = new SqlConnection(connectionString);
            try
            {
                await conn.OpenAsync(ct);
                return conn;
            }
            catch (SqlException ex) when (Classify(ex) is { } reason)
            {
                await conn.DisposeAsync();
                if (reason == UnavailableReason.WakingUp && DateTime.UtcNow - started < WakeUpWait)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 2 * attempt)), ct);
                    continue;
                }
                throw new CrmException(Explain(reason));
            }
            catch (SqlException ex)
            {
                await conn.DisposeAsync();
                throw new CrmException(Explain(ex));
            }
            catch (Exception ex) when (ex is Azure.Identity.AuthenticationFailedException or InvalidOperationException && ex is not OperationCanceledException)
            {
                await conn.DisposeAsync();
                throw new CrmException($"Couldn't sign in to the call extras database: {FirstLine(ex.Message)}");
            }
        }
    }

    public static string Explain(UnavailableReason reason) => reason switch
    {
        UnavailableReason.WakingUp => "The call extras database is still waking up (Azure pauses it when it isn't used). Try again in a minute.",
        _ => "The call extras database can't be reached: check the internet connection.",
    };

    /// <summary>A SQL error people can act on, without SQL details.</summary>
    public static string Explain(SqlException ex)
    {
        var numbers = ex.Errors.Cast<SqlError>().Select(e => e.Number).Append(ex.Number).ToList();
        if (numbers.Contains(18456)) return "The call extras database didn't accept this sign-in. Ask Steve to add you to the group that has access to it.";
        if (numbers.Contains(4060)) return "The call extras database wasn't found, or this sign-in has no access to it. Check the database name in Settings, or ask Steve for access.";
        if (numbers.Contains(40615)) return "The call extras database's firewall doesn't allow this network. Connect from the office, or ask Steve to allow this address.";
        if (numbers.Contains(229) || numbers.Contains(230)) return "This sign-in can't read or change the call extras tables. Ask Steve to add you to the group that has access.";
        if (numbers.Contains(208)) return "The call extras tables aren't set up in that database yet. An admin can set them up in Settings > Call log source.";
        return $"The call extras database answered with an error ({ex.Number}).";
    }

    /// <summary>Whether a failed open is worth waiting out, or a network problem.</summary>
    public static UnavailableReason? Classify(SqlException ex)
    {
        var numbers = ex.Errors.Cast<SqlError>().Select(e => e.Number).Append(ex.Number).ToList();
        if (Classify(numbers) is { } reason) return reason;
        var connectionLevel = ex.Class >= 20 && numbers.Any(n => n is 0 or 35 or 258);
        var socket = false;
        for (Exception? e = ex.InnerException; e is not null; e = e.InnerException)
            if (e is System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception or TimeoutException) socket = true;
        return connectionLevel || socket ? UnavailableReason.Unreachable : null;
    }

    /// <summary>SQL error numbers that mean "try again shortly".</summary>
    public static UnavailableReason? Classify(IEnumerable<int> numbers)
    {
        var list = numbers.ToList();
        if (list.Any(Waking.Contains)) return UnavailableReason.WakingUp;
        if (list.Any(Network.Contains)) return UnavailableReason.Unreachable;
        return null;
    }

    // 40613: database not currently available (a paused serverless database starting up); the rest are Azure SQL's
    // "busy / moving / reconfiguring, retry" errors
    private static readonly HashSet<int> Waking = [40613, 40197, 40501, 40540, 40544, 40549, 40550, 40551, 40552, 40553, 49918, 49919, 49920, 10928, 10929];

    // -2 / 258 timeout; 53/11001 server not found (offline, DNS); 64, 121, 233, 10053, 10054, 10060, 10061: connection dropped,
    // refused or timed out on the network
    private static readonly HashSet<int> Network = [-2, 53, 64, 121, 233, 258, 10053, 10054, 10060, 10061, 11001];

    private static string FirstLine(string s) => s.Split('\n')[0].Trim();
}
