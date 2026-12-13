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
        Run("CREATE TABLE IF NOT EXISTS users(name TEXT PRIMARY KEY COLLATE NOCASE, salt BLOB NOT NULL, hash BLOB NOT NULL)");
    }

    private void Run(string sql)
    {
        using var db = new SqliteConnection(_connection); db.Open();
        var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }

    // Chỉ lưu salt và hash PBKDF2, không lưu mật khẩu.
    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    public bool Register(string name, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var db = new SqliteConnection(_connection); db.Open();
        var command = db.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO users(name,salt,hash) VALUES($n,$s,$h)";
        command.Parameters.AddWithValue("$n", name); command.Parameters.AddWithValue("$s", salt); command.Parameters.AddWithValue("$h", Hash(password, salt));
        return command.ExecuteNonQuery() == 1;
    }

    public bool Locked(string name) => _failures.TryGetValue(name, out var f) && f.Count >= 5 && f.Until > DateTime.UtcNow;

    public bool Check(string name, string password)
    {
        using var db = new SqliteConnection(_connection); db.Open();
        var command = db.CreateCommand(); command.CommandText = "SELECT salt,hash FROM users WHERE name=$n";
        command.Parameters.AddWithValue("$n", name);
        using var reader = command.ExecuteReader();
        var ok = reader.Read() && CryptographicOperations.FixedTimeEquals(Hash(password, (byte[])reader[0]), (byte[])reader[1]);
        if (ok) _failures.TryRemove(name, out _);
        else _failures.AddOrUpdate(name, (1, DateTime.UtcNow.AddMinutes(1)),
            (_, f) => (f.Until > DateTime.UtcNow ? f.Count + 1 : 1, DateTime.UtcNow.AddMinutes(1)));
        return ok;
    }
}
