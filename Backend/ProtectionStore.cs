using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace FileGuard;

public sealed partial class FileGuardStore
{
    internal string? SnapshotPath(string? hash) =>
        hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? Path.Combine(DataPath, "snapshots", hash + ".json") : null;

    private byte[]? ProtectPriorText(string? hash, string current, char[] password)
    {
        if (hash == current || SnapshotPath(hash) is not { } path || !File.Exists(path)) return null;
        var clear = File.ReadAllBytes(path);
        try
        {
            var encrypted = FileProtection.ProtectBaseline(clear, password);
            var check = FileProtection.ReadBaseline(encrypted, password);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(check, clear)) throw new CryptographicException();
                return encrypted;
            }
            finally { CryptographicOperations.ZeroMemory(check); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private void RestorePriorText(string hash, byte[] encrypted, char[] password)
    {
        if (SnapshotPath(hash) is not { } path || File.Exists(path)) return;
        try
        {
            var clear = FileProtection.ReadBaseline(encrypted, password);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                stream.Write(clear);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (Exception error) when (error is IOException or CryptographicException or InvalidDataException or UnauthorizedAccessException)
        {
            // A missing or damaged local comparison cache must never prevent document recovery.
        }
    }

    // The protected bytes have their own baseline. Unlock restores the previous
    // plaintext baseline, so locking never silently accepts an outstanding edit.
    internal async Task RecordProtectionAsync(IReadOnlyList<FileDto> registrations, FileRow output,
        string inputHash, bool unlock, char[] password)
    {
        if (registrations.Count == 0) return;
        await _writeGate.WaitAsync();
        try
        {
            await using var db = Open();
            await db.OpenAsync();
            await using var tx = db.BeginTransaction();
            var now = Now();
            foreach (var file in registrations)
            {
                var id = file.FolderId;
                SqliteCommand Command(string sql)
                {
                    var cmd = db.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue("$id", id);
                    cmd.Parameters.AddWithValue("$old", file.Path);
                    cmd.Parameters.AddWithValue("$new", output.Path);
                    cmd.Parameters.AddWithValue("$locked", unlock ? inputHash : output.Hash);
                    cmd.Parameters.AddWithValue("$now", now);
                    return cmd;
                }
                var baseline = output;
                if (unlock)
                {
                    using var read = Command("SELECT original_hash,original_size,original_modified,protected_snapshot FROM locked_baselines WHERE folder_id=$id AND locked_hash=$locked");
                    await using var reader = await read.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        baseline = new(output.Path, reader.GetString(0), reader.GetInt64(1), reader.GetString(2), output.TrackingId);
                        if (!reader.IsDBNull(3)) RestorePriorText(baseline.Hash, (byte[])reader[3], password);
                    }
                }
                else
                {
                    using var save = Command("""
                        INSERT INTO locked_baselines(folder_id,locked_hash,original_hash,original_size,original_modified,protected_snapshot)
                        SELECT folder_id,$locked,hash,size,modified_at,$snapshot FROM files WHERE folder_id=$id AND path=$old
                        """);
                    var snapshot = Path.GetExtension(file.Path).Equals(".docx", StringComparison.OrdinalIgnoreCase)
                        ? ProtectPriorText(file.BaselineHash, inputHash, password) : null;
                    save.Parameters.AddWithValue("$snapshot", (object?)snapshot ?? DBNull.Value);
                    await save.ExecuteNonQueryAsync();
                }
                using var update = Command("""
                    UPDATE folders SET path=$new WHERE id=$id AND is_file=1 AND path=$old;
                    DELETE FROM files WHERE folder_id=$id AND path=$old;
                    DELETE FROM observed_files WHERE folder_id=$id AND path=$old;
                    UPDATE alerts SET resolved_at=$now WHERE folder_id=$id AND path=$old AND resolved_at IS NULL;
                    """);
                await update.ExecuteNonQueryAsync();
                if (unlock)
                {
                    using var forget = Command("DELETE FROM locked_baselines WHERE folder_id=$id AND locked_hash=$locked");
                    await forget.ExecuteNonQueryAsync();
                }
                await InsertFileAsync(db, tx, "files", id, baseline, "intact", now);
                await InsertFileAsync(db, tx, "observed_files", id, output, baseline.Hash == output.Hash ? "intact" : "modified", now);
                await InsertEventAsync(db, tx, id, output.Path, unlock ? "unlocked" : "locked",
                    unlock ? "Đã mở khóa tệp bằng mật khẩu." : "Đã khóa tệp bằng mật khẩu.", now);
                if (baseline.Hash != output.Hash)
                {
                    const string detail = "Nội dung tệp khác với mốc trước khi khóa.";
                    using var alert = Command("""
                        INSERT INTO alerts(folder_id,path,kind,occurred_at,detail,old_hash,current_hash)
                        VALUES($id,$new,'modified',$now,$detail,$before,$after)
                        """);
                    alert.Parameters.AddWithValue("$detail", detail);
                    alert.Parameters.AddWithValue("$before", baseline.Hash);
                    alert.Parameters.AddWithValue("$after", output.Hash);
                    await alert.ExecuteNonQueryAsync();
                    await InsertEventAsync(db, tx, id, output.Path, "modified", detail, now);
                }
            }
            await tx.CommitAsync();
        }
        finally { _writeGate.Release(); }
    }
}
