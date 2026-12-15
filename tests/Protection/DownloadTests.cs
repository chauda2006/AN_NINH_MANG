using System.IO.Compression;
using FileGuard;

internal static class DownloadTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAILED " + label);
        Console.WriteLine("PASS " + label);
    }

    private static void WriteWord(string path, string text)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
        writer.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>");
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected stale match rejection");
    }

    public static async Task Run(string root, FileGuardStore store, FolderMonitor monitor)
    {
        var downloads = monitor.DownloadDirectory = Directory.CreateDirectory(Path.Combine(root, "Downloads")).FullName;
        var docs = Directory.CreateDirectory(Path.Combine(root, "Docs")).FullName;
        var file = Path.Combine(docs, "Báo cáo.2026.docx");
        WriteWord(file, "Nội dung gốc");
        var original = File.ReadAllBytes(file);
        var id = await store.AddFolderAsync(file, false, true, true);
        await monitor.AddFolderAsync(id, file, false, true);
        var current = (await store.FilesAsync(id)).Single();
        var numbered = Path.Combine(downloads, "Báo cáo.2026 (1).docx");
        var sameName = Path.Combine(downloads, Path.GetFileName(file));
        var beside = Path.Combine(docs, "Báo cáo.2026 (12).docx");
        File.Copy(file, sameName);
        WriteWord(numbered, "Bản sửa");
        WriteWord(beside, "Cùng thư mục");
        File.WriteAllText(numbered + ".crdownload", "incomplete");
        File.WriteAllText(Path.ChangeExtension(numbered, "xlsx"), "wrong type");
        File.WriteAllText(Path.Combine(downloads,"Báo cáo.2026 (abc).docx"), "wrong name");
        async Task<List<DownloadMatch>> Matches() => (await monitor.FindDownloadsAsync()).Where(d => d.Original == file).ToList();
        var matches = await Matches();
        Check(matches.Count == 3, "Downloads and sibling, exact and numbered names only");
        var same = matches.Single(m => m.Download == sameName);
        var comp = await monitor.CompareDownloadAsync(same.Id);
        Check(comp.OriginalHash == comp.DownloadHash, "identical download");
        await Reject(() => monitor.ReplaceDownloadAsync(new(same.Id,comp.OriginalHash,comp.DownloadHash)));
        await monitor.IgnoreDownloadAsync(same.Id);
        Check((await Matches()).Count == 2 && File.Exists(sameName), "ignore one version without deleting");
        File.AppendAllText(sameName,"new content");
        Check((await Matches()).Count == 3, "ignored path with a new version returns");
        var match = matches.Single(m => m.Download == numbered);
        comp = await monitor.CompareDownloadAsync(match.Id);
        Check(comp.Changes?.Single() is { Before:"Nội dung gốc", After:"Bản sửa" } && File.ReadAllBytes(file).SequenceEqual(original), "read-only Word diff");
        var stale = new DownloadRequest(match.Id, comp.OriginalHash, comp.DownloadHash);
        WriteWord(file, "Sửa sau khi so sánh");
        await Reject(() => monitor.ReplaceDownloadAsync(stale));
        File.WriteAllBytes(file, original);
        WriteWord(numbered, "Bản sửa thứ hai");
        await Reject(() => monitor.ReplaceDownloadAsync(stale));
        await Reject(() => monitor.ReplaceDownloadAsync(stale with { Id = "invalid" }));
        Check(File.ReadAllBytes(file).SequenceEqual(original), "stale original, stale download and unknown id rejected");
        match = (await Matches()).Single(m => m.Download == numbered);
        comp = await monitor.CompareDownloadAsync(match.Id);
        await monitor.ReplaceDownloadAsync(new(match.Id, comp.OriginalHash, comp.DownloadHash));
        var updated = (await store.FilesAsync(id)).Single();
        Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(numbered)) && updated.BaselineHash == current.Hash &&
            updated.Status == "modified" && (await store.AlertsAsync()).Any(a => a.Path == file && a.Kind == "modified"),
            "replace keeps download and original baseline and triggers the normal alert");
        Check(!(await Matches()).Any(m => m.Download == numbered), "handled download stays dismissed");
        var folder = await store.AddFolderAsync(docs, false, true);
        await monitor.AddFolderAsync(folder, docs, false, true);
        Check((await Matches()).Count == 2, "overlapping monitors deduplicated");
        await store.RemoveFolderAsync(id);
        Check(!(await Matches()).Any(m => m.Download == beside), "no old downloads from before folder registration");
        var next = Path.Combine(docs, "Báo cáo.2026 (13).docx");
        WriteWord(next, "Bản mới trong thư mục");
        Check((await Matches()).Any(m => m.FolderId == folder && m.Download == next), "folder monitoring");
        await monitor.SetPausedAsync(folder, true);
        Check((await Matches()).Count == 0, "paused location not offered for replacement");
    }
}
