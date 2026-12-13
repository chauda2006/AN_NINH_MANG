using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace FileGuard;

public static class Preview
{
    private const int Limit = 200_000;

    // Kiểu nội dung được phép hiển thị trực tiếp (không có HTML/SVG để tránh chạy mã).
    public static string? MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
        ".webp" => "image/webp", ".bmp" => "image/bmp", ".pdf" => "application/pdf", _ => null
    };

    public static string? Text(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".docx" or ".xlsx" or ".pptx") return Office(stream, extension);
            if (extension == ".zip")
            {
                using var zip = new ZipArchive(stream);
                return $"File nén có {zip.Entries.Count(e => e.Name != "")} tập tin:\n" +
                    string.Join("\n", zip.Entries.Where(e => e.Name != "").Take(2000).Select(e => $"{e.FullName}  ({e.Length:N0} byte)"));
            }
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            var buffer = new char[Limit];
            var text = new string(buffer, 0, reader.ReadBlock(buffer, 0, Limit));
            return text.Contains('\0') ? null : text;
        }
        catch { return null; }
    }

    private static XDocument Xml(ZipArchiveEntry entry) { using var s = entry.Open(); return XDocument.Load(s); }

    private static string Office(Stream stream, string extension)
    {
        using var zip = new ZipArchive(stream);
        var output = new StringBuilder();
        if (extension == ".xlsx")
        {
            var shared = zip.GetEntry("xl/sharedStrings.xml") is { } s
                ? Xml(s).Root!.Elements().Select(e => string.Concat(e.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value))).ToList() : [];
            foreach (var sheet in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet")).OrderBy(e => e.Name.Length).ThenBy(e => e.Name))
            {
                output.AppendLine($"--- {sheet.Name.Replace(".xml", "")} ---");
                foreach (var cell in Xml(sheet).Descendants().Where(e => e.Name.LocalName == "c"))
                {
                    var type = (string?)cell.Attribute("t");
                    var value = type == "inlineStr" ? cell.Value : cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                    if (type == "s" && int.TryParse(value, out var i) && i >= 0 && i < shared.Count) value = shared[i];
                    if (!string.IsNullOrEmpty(value)) output.AppendLine($"{(string?)cell.Attribute("r")}: {value}");
                    if (output.Length > Limit) return output.ToString();
                }
            }
        }
        else
        {
            var parts = extension == ".docx"
                ? zip.Entries.Where(e => e.FullName == "word/document.xml")
                : zip.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide")).OrderBy(e => e.Name.Length).ThenBy(e => e.Name);
            foreach (var part in parts)
            {
                if (extension == ".pptx") output.AppendLine($"--- {part.Name.Replace(".xml", "")} ---");
                foreach (var p in Xml(part).Descendants().Where(e => e.Name.LocalName == "p"))
                {
                    output.AppendLine(string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
                    if (output.Length > Limit) return output.ToString();
                }
            }
        }
        return output.ToString();
    }
}
