using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace PRE_EMERGENCIAS_APP_MOVIL.Services;

/// <summary>Creates a small, printable text PDF without including fields the caller did not receive.</summary>
public static class PrintablePdf
{
    public static async Task ShareAsync(string title, IEnumerable<string> sourceLines)
    {
        var lines = sourceLines.SelectMany(Wrap).ToArray();
        const int perPage = 42;
        var pages = lines.Chunk(perPage).ToArray();
        if (pages.Length == 0) pages = [Array.Empty<string>()];
        var objects = new List<byte[]>();
        objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Ascii($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages.Length).Select(i => $"{3 + i * 2} 0 R"))}] /Count {pages.Length} >>"));
        for (var i = 0; i < pages.Length; i++)
        {
            var pageId = 3 + i * 2; var streamId = pageId + 1;
            objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents {streamId} 0 R >>"));
            var content = new StringBuilder("BT\n/F1 10 Tf\n48 750 Td\n13 TL\n");
            foreach (var line in pages[i]) content.Append('(').Append(Escape(line)).Append(") Tj\nT*\n");
            content.Append("ET");
            var bytes = Encoding.ASCII.GetBytes(content.ToString());
            using var stream = new MemoryStream();
            stream.Write(Ascii($"<< /Length {bytes.Length} >>\nstream\n")); stream.Write(bytes); stream.Write(Ascii("\nendstream"));
            objects.Add(stream.ToArray());
        }
        using var pdf = new MemoryStream();
        pdf.Write(Ascii("%PDF-1.4\n%PDF\n"));
        var offsets = new List<long> { 0 };
        foreach (var (obj, index) in objects.Select((value, index) => (value, index)))
        { offsets.Add(pdf.Position); pdf.Write(Ascii($"{index + 1} 0 obj\n")); pdf.Write(obj); pdf.Write(Ascii("\nendobj\n")); }
        var xref = pdf.Position;
        pdf.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets.Skip(1)) pdf.Write(Ascii($"{offset:0000000000} 00000 n \n"));
        pdf.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF"));
        var safe = Regex.Replace(title, "[^a-zA-Z0-9_-]+", "_");
        var path = Path.Combine(FileSystem.CacheDirectory, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
        await File.WriteAllBytesAsync(path, pdf.ToArray());
        await Share.Default.RequestAsync(new ShareFileRequest(title, new ShareFile(path, "application/pdf")));
    }

    private static IEnumerable<string> Wrap(string value)
    {
        var normalized = new string(value.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var text = normalized.Replace('—', '-').Replace('–', '-').Replace('·', '|').Replace('“', '"').Replace('”', '"');
        if (string.IsNullOrWhiteSpace(text)) { yield return ""; yield break; }
        while (text.Length > 92) { var cut = text.LastIndexOf(' ', 92); if (cut < 20) cut = 92; yield return text[..cut]; text = text[(cut == 92 ? cut : cut + 1)..]; }
        yield return text;
    }
    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);
}
