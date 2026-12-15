using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace FileGuard;

public sealed class Accounts
{
    private const int Iterations = 210_000;
    private readonly string _connection;
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _failures = new(StringComparer.OrdinalIgnoreCase);

    public Accounts(string dataPath)
    {
        _connection = $"Data Source={Path.Combine(dataPath, "users.db")}";
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "CREATE TABLE IF NOT EXISTS users(name TEXT PRIMARY KEY COLLATE NOCASE, salt BLOB NOT NULL, hash BLOB NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT name FROM pragma_table_info('users')";
        var columns = new HashSet<string>();
        using (var rows = command.ExecuteReader()) while (rows.Read()) columns.Add(rows.GetString(0));
        if (!columns.Contains("email"))
        {
            command.CommandText = "ALTER TABLE users ADD COLUMN email TEXT";
            command.ExecuteNonQuery();
        }
        if (!columns.Contains("revision"))
        {
            command.CommandText = "ALTER TABLE users ADD COLUMN revision INTEGER NOT NULL DEFAULT 0";
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    public bool Register(string name, string password, string email)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO users(name,salt,hash,email) VALUES($n,$s,$h,$e)";
        command.Parameters.AddWithValue("$n", name);
        command.Parameters.AddWithValue("$s", salt);
        command.Parameters.AddWithValue("$h", Hash(password, salt));
        command.Parameters.AddWithValue("$e", email);
        return command.ExecuteNonQuery() == 1;
    }

    public bool Locked(string name) => _failures.TryGetValue(name, out var f) && f.Count >= 5 && f.Until > DateTime.UtcNow;

    public bool Check(string name, string password, out long revision)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT salt,hash,revision FROM users WHERE name=$n";
        command.Parameters.AddWithValue("$n", name);
        using var reader = command.ExecuteReader();
        var exists = reader.Read();
        revision = exists ? reader.GetInt64(2) : -1;
        var digest = Hash(password, exists ? (byte[])reader[0] : new byte[16]);
        var ok = exists && CryptographicOperations.FixedTimeEquals(digest, (byte[])reader[1]);
        if (ok) _failures.TryRemove(name, out _);
        else _failures.AddOrUpdate(name, (1, DateTime.UtcNow.AddMinutes(1)),
            (_, f) => (f.Until > DateTime.UtcNow ? f.Count + 1 : 1, DateTime.UtcNow.AddMinutes(1)));
        return ok;
    }

    internal sealed record Account(string Name, string? Email, long Revision);

    internal Account? Find(string name)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT name,email,revision FROM users WHERE name=$n";
        command.Parameters.AddWithValue("$n", name);
        using var row = command.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1), row.GetInt64(2)) : null;
    }

    internal bool LinkEmail(string name, string email, long revision)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE users SET email=$e WHERE name=$n AND email IS NULL AND revision=$v";
        command.Parameters.AddWithValue("$n", name);
        command.Parameters.AddWithValue("$e", email);
        command.Parameters.AddWithValue("$v", revision);
        return command.ExecuteNonQuery() == 1;
    }

    internal bool ChangePassword(Account account, string password)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        var salt = RandomNumberGenerator.GetBytes(16);
        command.CommandText = """
            UPDATE users SET salt=$s, hash=$h, revision=revision+1
            WHERE name=$n AND email IS $e AND revision=$v
            """;
        command.Parameters.AddWithValue("$n", account.Name);
        command.Parameters.AddWithValue("$e", (object?)account.Email ?? DBNull.Value);
        command.Parameters.AddWithValue("$v", account.Revision);
        command.Parameters.AddWithValue("$s", salt);
        command.Parameters.AddWithValue("$h", Hash(password, salt));
        if (command.ExecuteNonQuery() != 1) return false;
        _failures.TryRemove(account.Name, out _);
        return true;
    }
}
