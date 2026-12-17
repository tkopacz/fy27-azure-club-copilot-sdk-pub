using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace AzureClub.Credit.Agent.Tests;

/// <summary>Minimalny ekstraktor warstwy tekstowej PDF-ów z PDFsharp (Type0/Identity-H + ToUnicode) — bez zależności od bibliotek PDF.</summary>
internal static partial class PdfText
{
    public static IReadOnlyList<string> Pages(byte[] pdf)
    {
        var streams = Streams(pdf).ToList();
        var map = new Dictionary<int, string>();
        foreach (var cmap in streams.Where(s => s.Contains("beginbfrange", StringComparison.Ordinal)))
            foreach (Match m in BfRange().Matches(cmap))
            {
                var from = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber);
                var toCode = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber);
                var unicode = int.Parse(m.Groups[3].Value, NumberStyles.HexNumber);
                for (var code = from; code <= toCode; code++)
                    map[code] = char.ConvertFromUtf32(unicode + code - from);
            }

        return streams
            .Where(s => s.StartsWith("q", StringComparison.Ordinal) && s.Contains("BT", StringComparison.Ordinal))
            .Select(content => Decode(content, map))
            .ToList();
    }

    private static string Decode(string content, Dictionary<int, string> map)
    {
        var result = new StringBuilder();
        foreach (var line in HexText().Matches(content).Select(m => m.Groups[1].Value.Replace("\n", "").Replace("\r", "")))
        {
            for (var i = 0; i + 4 <= line.Length; i += 4)
                result.Append(map.TryGetValue(int.Parse(line.AsSpan(i, 4), NumberStyles.HexNumber), out var ch) ? ch : "?");
            result.Append('\n');
        }
        return result.ToString();
    }

    private static IEnumerable<string> Streams(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        foreach (Match m in ReadStream().Matches(text))
        {
            var bytes = Encoding.Latin1.GetBytes(m.Groups[1].Value);
            string? inflated = null;
            try
            {
                using var zlib = new ZLibStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                inflated = Encoding.Latin1.GetString(output.ToArray());
            }
            catch (InvalidDataException)
            {
                // strumień nieskompresowany (np. XMP)
            }
            if (inflated is not null) yield return inflated;
        }
    }

    [GeneratedRegex(@"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline)]
    private static partial Regex ReadStream();

    [GeneratedRegex(@"<([0-9A-Fa-f]{4})><([0-9A-Fa-f]{4})><([0-9A-Fa-f]{4})>")]
    private static partial Regex BfRange();

    [GeneratedRegex(@"<([0-9A-Fa-f\r\n]+)>\s*Tj")]
    private static partial Regex HexText();
}
