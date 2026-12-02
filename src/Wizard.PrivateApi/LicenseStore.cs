// layer: backend | responsibility: license keys bound to HWID + single concurrent session
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Wizard.PrivateApi;

public sealed class LicenseStore
{
    private readonly string _dbPath;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public LicenseStore(string dbPath)
    {
        _dbPath = dbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
        Init();
    }

    public void UpsertKey(string key, string? boundHwid = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText =
            """
            INSERT INTO licenses(key, hwid, created_at)
            VALUES ($k, $h, $t)
            ON CONFLICT(key) DO UPDATE SET hwid = COALESCE(excluded.hwid, licenses.hwid);
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$h", (object?)boundHwid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public ClaimResult Claim(string key, string hwid)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(hwid))
            return ClaimResult.Fail("invalid_request");

        lock (_gate)
        {
            using var db = Open();
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "SELECT hwid FROM licenses WHERE key = $k LIMIT 1;";
                cmd.Parameters.AddWithValue("$k", key);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    return ClaimResult.Fail("unknown_key");

                var bound = reader.IsDBNull(0) ? null : reader.GetString(0);
                if (bound is null)
                {
                    using var bind = db.CreateCommand();
                    bind.CommandText = "UPDATE licenses SET hwid = $h WHERE key = $k;";
                    bind.Parameters.AddWithValue("$h", hwid);
                    bind.Parameters.AddWithValue("$k", key);
                    bind.ExecuteNonQuery();
                }
                else if (!FixedEquals(bound, hwid))
                {
                    return ClaimResult.Fail("hwid_mismatch");
                }
            }

            // Kick any existing session for this key (1 key = 1 stream).
            foreach (var kv in _sessions)
            {
                if (string.Equals(kv.Value.Key, key, StringComparison.Ordinal))
                    _sessions.TryRemove(kv.Key, out _);
            }

            var token = NewToken();
            var session = new Session(key, hwid, token, DateTimeOffset.UtcNow);
            _sessions[token] = session;
            return ClaimResult.Ok(token);
        }
    }

    public bool Heartbeat(string token)
    {
        if (!_sessions.TryGetValue(token, out var session))
            return false;
        _sessions[token] = session with { LastSeen = DateTimeOffset.UtcNow };
        return true;
    }

    public Session? GetSession(string token) =>
        _sessions.TryGetValue(token, out var s) ? s : null;

    public int PurgeStale(TimeSpan maxAge)
    {
        var cut = DateTimeOffset.UtcNow - maxAge;
        var n = 0;
        foreach (var kv in _sessions)
        {
            if (kv.Value.LastSeen < cut && _sessions.TryRemove(kv.Key, out _))
                n++;
        }

        return n;
    }

    private void Init()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS licenses (
              key TEXT PRIMARY KEY NOT NULL,
              hwid TEXT NULL,
              created_at INTEGER NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection($"Data Source={_dbPath}");
        db.Open();
        return db;
    }

    private static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static bool FixedEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        if (ba.Length != bb.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}

public sealed record Session(string Key, string Hwid, string Token, DateTimeOffset LastSeen);

public sealed record ClaimResult(bool Success, string? Token, string? Error)
{
    public static ClaimResult Ok(string token) => new(true, token, null);
    public static ClaimResult Fail(string error) => new(false, null, error);
}
