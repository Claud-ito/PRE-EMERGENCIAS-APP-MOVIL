using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace PRE_EMERGENCIAS_APP_MOVIL.Services;

/// <summary>Creates a small, printable text PDF without including fields the caller did not receive.</summary>
public static class PrintablePdf
{
    public static async Task ShareAsync(string title, IEnumerable<string> sourceLines, bool incidentForm = false)
    {
        var lines = sourceLines.SelectMany(value =>
        {
            var heading = incidentForm && value.StartsWith("## ", StringComparison.Ordinal);
            return Wrap(heading ? value[3..] : value).Select(line => (Text: line, Heading: heading));
        }).ToArray();
        const int perPage = 39;
        var pages = lines.Chunk(perPage).ToArray();
        if (pages.Length == 0) pages = [Array.Empty<(string Text, bool Heading)>()];
        var objects = new List<byte[]>();
        objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Ascii($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages.Length).Select(i => $"{3 + i * 2} 0 R"))}] /Count {pages.Length} >>"));
        for (var i = 0; i < pages.Length; i++)
        {
            var pageId = 3 + i * 2; var streamId = pageId + 1;
            objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> /Contents {streamId} 0 R >>"));
            var content = new StringBuilder();
            if (incidentForm)
            {
                content.Append("0.80 0.95 0.98 rg 42 726 528 35 re f\n");
                content.Append("0 0 0 rg BT /F1 16 Tf 54 739 Td (INFORME DE INCIDENTE) Tj ET\n");
                content.Append($"BT /F1 9 Tf 500 739 Td ({i + 1} / {pages.Length}) Tj ET\n");
            }

            var y = incidentForm ? 705 : 750;
            foreach (var (line, heading) in pages[i])
            {
                if (incidentForm)
                {
                    var fill = heading ? "0.80 0.95 0.98" : "0.86 0.98 0.86";
                    content.Append($"{fill} rg 42 {y - 4} 528 16 re f\n");
                }
                content.Append($"0 0 0 rg BT /F1 {(heading ? 11 : 10)} Tf 54 {y} Td ({Escape(line)}) Tj ET\n");
                y -= 16;
            }
            var bytes = Encoding.Latin1.GetBytes(content.ToString());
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
        var path = Path.Combine(FileSystem.CacheDirectory, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(path, pdf.ToArray());
        await Share.Default.RequestAsync(new ShareFileRequest(title, new ShareFile(path, "application/pdf")));
    }

    private static IEnumerable<string> Wrap(string value)
    {
        var text = value.Replace('–', '-').Replace('—', '-').Replace('“', '"').Replace('”', '"');
        text = new string(text.Select(character => character <= 255 && !char.IsControl(character) ? character : ' ').ToArray());
        if (string.IsNullOrWhiteSpace(text)) { yield return ""; yield break; }
        while (text.Length > 92) { var cut = text.LastIndexOf(' ', 92); if (cut < 20) cut = 92; yield return text[..cut]; text = text[(cut == 92 ? cut : cut + 1)..]; }
        yield return text;
    }
    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);
}
