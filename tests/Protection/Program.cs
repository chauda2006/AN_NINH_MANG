using System.Security.Cryptography;
using FileGuard;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

// Windows integration test. Only uses new files under the test output directory.
var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
await using var app = await FileGuardHost.CreateAsync(builder, serveStaticFiles: false);
var store = app.Services.GetRequiredService<FileGuardStore>();
await RecoveryTests.Run(root);
var monitor = app.Services.GetRequiredService<FolderMonitor>();
var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToCharArray();
static void Check(bool valid, string test)
{
    if (!valid) throw new Exception("FAILED " + test);
    Console.WriteLine("PASS " + test);
}
static async Task Reject<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
var file = Path.Combine(root, "Kiểm tra.docx");
var locked = file + ".fguard";
var template = File.ReadAllBytes(Path.GetFullPath("templates/blank.docx"));
File.WriteAllBytes(file, template);
var id = await store.AddFolderAsync(file, false, true, true);
await monitor.AddFolderAsync(id, file, false, true);
async Task<FileDto> Current() => (await store.FilesAsync(id)).Single();
var initial = await Current();
var received = Path.Combine(root, "Bản nhận khác tên.docx");
File.Copy(file, received);
var same = await HashComparison.CheckAsync(initial, null, received);
Check(same.Matches && same.MatchesBaseline == true && same.CurrentHash == initial.Hash, "same bytes with different names");
Check((await HashComparison.CheckAsync(initial, "  " + initial.Hash.ToLowerInvariant() + " ", null)).Matches, "pasted SHA-256 normalization");
await Reject<ArgumentException>(() => HashComparison.CheckAsync(initial, "123", null));
await Reject<ArgumentException>(() => HashComparison.CheckAsync(initial, new string('G', 64), null));
await Reject<ArgumentException>(() => HashComparison.CheckAsync(initial, null, file));
File.AppendAllText(received, "khác");
Check(!(await HashComparison.CheckAsync(initial, null, received)).Matches, "transferred document differs");
var cache = Path.Combine(store.DataPath, "snapshots", initial.Hash + ".json");
Check(File.Exists(cache), "sample Word snapshot was created");
await Reject<InvalidOperationException>(() => monitor.ChangeProtectionAsync(file, null, null, password));
await Reject<InvalidOperationException>(() => monitor.ChangeProtectionAsync(file, id, initial.Hash, "short".ToCharArray()));
File.WriteAllText(locked, "sentinel");
await Reject<InvalidOperationException>(() => monitor.ChangeProtectionAsync(file, id, initial.Hash, password));
Check(File.ReadAllText(locked) == "sentinel" && File.ReadAllBytes(file).SequenceEqual(template), "existing destination untouched");
File.Delete(locked);
await monitor.ChangeProtectionAsync(file, id, initial.Hash, password);
var encrypted = File.ReadAllBytes(locked);
Check(!File.Exists(file) && !File.Exists(cache) && !encrypted.SequenceEqual(template), "locked document and removed plaintext cache");
await monitor.ScanAllAsync();
Check((await Current()).IsLocked && (await Current()).Path == locked && (await store.AlertsAsync()).Count == 0, "tracked encrypted path, no false alert");
var lockedState = await Current();
var protectedReceived = Path.Combine(root, "Bản gửi.docx.fguard");
File.Copy(locked, protectedReceived);
Check((await HashComparison.CheckAsync(lockedState, null, protectedReceived)).Matches &&
    !(await HashComparison.CheckAsync(lockedState, initial.Hash, null)).Matches, "compare ciphertext without a password");
await Reject<CryptographicException>(() => monitor.ChangeProtectionAsync(locked, id, lockedState.Hash, "wrong password for test".ToCharArray()));
Check(!File.Exists(file) && File.ReadAllBytes(locked).SequenceEqual(encrypted), "incorrect password changed nothing");
var damaged = (byte[])encrypted.Clone();
damaged[^1] ^= 1;
File.WriteAllBytes(locked, damaged);
var live = await HashComparison.CheckAsync(lockedState, null, protectedReceived);
Check(!live.Matches && live.MatchesBaseline == false && File.ReadAllBytes(locked).SequenceEqual(damaged) &&
    File.ReadAllBytes(protectedReceived).SequenceEqual(encrypted), "live locked mismatch before scan, no changes to files");
await monitor.ScanAllAsync();
Check((await store.AlertsAsync()).Single().Kind == "modified", "tampering detected by monitor");
await Reject<CryptographicException>(() => monitor.ChangeProtectionAsync(locked, null, null, password));
Check(!File.Exists(file) && File.ReadAllBytes(locked).SequenceEqual(damaged), "tampering blocked decryption");
File.WriteAllBytes(locked, encrypted);
await monitor.ScanAllAsync();
await monitor.ChangeProtectionAsync(locked, id, (await Current()).Hash, password);
Check(File.ReadAllBytes(file).SequenceEqual(template) && (await Current()).Status == "intact" && File.Exists(cache), "restored exact original, tracking and preview");
File.AppendAllText(file, "changed");
await Reject<InvalidOperationException>(() => monitor.ChangeProtectionAsync(file, id, initial.Hash, password));
await monitor.ScanAllAsync();
var modified = await Current();
await monitor.ChangeProtectionAsync(file, id, modified.Hash, password);
Check(!File.Exists(cache) && !File.Exists(Path.Combine(store.DataPath, "snapshots", modified.Hash + ".json")), "previous and current Word snapshots protected");
await monitor.ChangeProtectionAsync(locked, null, null, password);
Check(File.Exists(cache), "baseline comparison text recovered");
Check((await Current()).BaselineHash == initial.Hash && (await Current()).Status == "modified" &&
    (await store.AlertsAsync()).Single().Kind == "modified", "unaccepted edit survived lock and unlock");
var folder = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
var report = Path.Combine(folder, "report.pdf");
var other = Path.Combine(folder, "other.txt");
File.WriteAllText(other, "unchanged");
File.WriteAllBytes(report, RandomNumberGenerator.GetBytes(4096));
var folderId = await store.AddFolderAsync(folder, true, true);
await monitor.AddFolderAsync(folderId, folder, true, true);
var reportHash = (await store.FilesAsync(folderId)).Single(f => f.Path == report).Hash;
await monitor.ChangeProtectionAsync(report, folderId, reportHash, password);
await monitor.ScanAllAsync();
await monitor.ChangeProtectionAsync(report + ".fguard", null, null, password);
await monitor.ScanAllAsync();
Check(File.ReadAllText(other) == "unchanged" && (await store.FilesAsync(folderId)).All(f => f.Status == "intact"), "folder protection only touches selected file");
var workbook = Path.Combine(root, "Tổng hợp thử nghiệm 25-26.xlsx");
var xlsx = File.ReadAllBytes(Path.GetFullPath("templates/blank.xlsx"));
File.WriteAllBytes(workbook, xlsx);
var workbookId = await store.AddFolderAsync(workbook, false, true, true);
await monitor.AddFolderAsync(workbookId, workbook, false, true);
var workbookHash = (await store.FilesAsync(workbookId)).Single().Hash;
var protectedWorkbook = await monitor.ChangeProtectionAsync(workbook, workbookId, workbookHash, password);
Check(protectedWorkbook == workbook + ".fguard" && !File.Exists(workbook), "Excel file has the private .xlsx.fguard extension");
var restored = await monitor.ChangeProtectionAsync(protectedWorkbook, null, null, password);
Check(restored == workbook && File.ReadAllBytes(restored).SequenceEqual(xlsx), "Explorer unlock restores original Unicode workbook name and bytes");
await DownloadTests.Run(root, store, monitor);
Check(!Directory.EnumerateFiles(root, ".fileguard-stage-*", SearchOption.AllDirectories).Any(), "no staging files left");
await monitor.StopAsync(default);
