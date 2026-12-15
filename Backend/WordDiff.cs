using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace FileGuard;

public sealed record DocLine(string Where, string Text);
public sealed record DocChange(string Where, string? Before, string? After);

public static class WordDiff
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    // Lưu nội dung chữ theo mã hash, để so bản gốc với bản hiện tại.
    public static void Save(string dataPath, string hash, byte[] bytes)
    {
        var target = Path.Combine(dataPath, "snapshots", hash + ".json");
        if (File.Exists(target)) return;
        try
        {
            using var stream = new MemoryStream(bytes);
            var lines = Read(stream);
            if (lines == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, JsonSerializer.Serialize(lines));
        }
        catch { /* File hỏng hoặc không phải docx thật: vẫn so được bằng SHA-256. */ }
    }

    // Read comparisons in memory. A download isn't added to the snapshot cache.
    internal static List<DocLine>? Read(Stream stream)
    {
        try
        {
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var part = zip.GetEntry("word/document.xml");
            if (part is null || part.Length > 32 * 1024 * 1024) return null;
            using var xml = part.Open();
            using var reader = System.Xml.XmlReader.Create(xml, new() { MaxCharactersInDocument = 32 * 1024 * 1024 });
            var body = XDocument.Load(reader).Root?.Element(W + "body");
            if (body == null) return null;
            var lines = new List<DocLine>();
            var paragraph = 0; var table = 0;
            foreach (var block in body.Elements())
            {
                if (block.Name == W + "p") lines.Add(new($"Đoạn {++paragraph}", Text(block)));
                else if (block.Name == W + "tbl")
                {
                    table++; var row = 0;
                    foreach (var tr in block.Elements(W + "tr"))
                    {
                        row++; var cell = 0;
                        foreach (var tc in tr.Elements(W + "tc"))
                            lines.Add(new($"Bảng {table}, hàng {row}, ô {++cell}", string.Join("\n", tc.Descendants(W + "p").Select(Text))));
                    }
                }
            }
            return lines;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Xml.XmlException or ArgumentException)
        { return null; }
    }

    // Tên người lưu cuối do Word/Excel/PowerPoint tự ghi trong file.
    public static string? SavedBy(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(stream);
            using var xml = zip.GetEntry("docProps/core.xml")!.Open();
            return XDocument.Load(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "lastModifiedBy")?.Value;
        }
        catch { return null; }
    }

    private static string Text(XElement p) => string.Concat(p.Descendants()
        .Select(e => e.Name == W + "t" ? e.Value : e.Name == W + "tab" ? "\t" : e.Name == W + "br" ? "\n" : ""));

    public static List<DocLine>? Load(string dataPath, string? hash)
    {
        var file = Path.Combine(dataPath, "snapshots", hash + ".json");
        return hash is not null && File.Exists(file) ? JsonSerializer.Deserialize<List<DocLine>>(File.ReadAllText(file)) : null;
    }

    public static List<DocChange> Compare(List<DocLine> a, List<DocLine> b)
    {
        var start = 0;
        while (start < a.Count && start < b.Count && a[start].Text == b[start].Text) start++;
        int endA = a.Count, endB = b.Count;
        while (endA > start && endB > start && a[endA - 1].Text == b[endB - 1].Text) { endA--; endB--; }
        int n = endA - start, m = endB - start;
        if ((long)n * m > 4_000_000) return [new(b[start].Where, "(thay đổi quá lớn)", "Từ vị trí này trở đi")];

        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = a[start + i].Text == b[start + j].Text ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var result = new List<DocChange>();
        var removed = new List<DocLine>(); var added = new List<DocLine>();
        void Flush()
        {
            for (var k = 0; k < Math.Max(removed.Count, added.Count); k++)
            {
                var before = k < removed.Count ? removed[k] : null;
                var after = k < added.Count ? added[k] : null;
                result.Add(new((after ?? before)!.Where, before?.Text, after?.Text));
            }
            removed.Clear(); added.Clear();
        }
        for (int i = 0, j = 0; i < n || j < m;)
        {
            if (i < n && j < m && a[start + i].Text == b[start + j].Text) { Flush(); i++; j++; }
            else if (j >= m || (i < n && lcs[i + 1, j] >= lcs[i, j + 1])) removed.Add(a[start + i++]);
            else added.Add(b[start + j++]);
        }
        Flush();
        return result;
    }
}
