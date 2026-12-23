using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace PcRemote.Gateway;

/// <summary>Turns a file into plain text. Files come from anywhere, so every size is limited and nothing in them is ever carried out.</summary>
public static class Documents
{
    public const long MaxFile = 60L * 1024 * 1024;
    public const int MaxText = 2_000_000;
    private const long MaxUnpacked = 200L * 1024 * 1024;

    private static readonly HashSet<string> Office = new(StringComparer.OrdinalIgnoreCase) { ".docx", ".docm", ".dotx", ".xlsx", ".xlsm", ".xltx", ".pptx", ".pptm", ".pdf" };
    private static readonly HashSet<string> NoText = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".ico", ".mp3", ".mp4", ".mov", ".avi", ".mkv", ".wav", ".m4a", ".zip", ".7z", ".rar", ".gz", ".tar", ".iso", ".exe", ".dll", ".msi", ".sys",
        ".bin", ".gguf", ".safetensors", ".onnx", ".pt", ".pth", ".db", ".sqlite", ".woff", ".woff2", ".ttf", ".otf", ".psd", ".ai", ".class", ".pdb", ".lib", ".obj", ".o", ".pyc", ".node", ".wasm",
    };

    /// <summary>Files of these kinds are read in a separate process, because reading them is complicated.</summary>
    public static bool IsOffice(string name) => Office.Contains(Path.GetExtension(name));
    public static bool MayHoldText(string name) => !NoText.Contains(Path.GetExtension(name));

    public static string Read(Stream file, string name)
    {
        if (file.Length > MaxFile) throw new RefusedException($"The file is too large to read ({file.Length / 1048576} MB, the most is {MaxFile / 1048576} MB).");
        if (file.Length == 0) return "";
        try
        {
            var text = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".docx" or ".docm" or ".dotx" => Word(file),
                ".xlsx" or ".xlsm" or ".xltx" => Excel(file),
                ".pptx" or ".pptm" => Slides(file),
                ".pdf" => Pdf(file),
                ".doc" or ".xls" or ".ppt" => throw new RefusedException("This is a file of old Office (before 2007), which cannot be read here. Save it in the new format first."),
                _ when !MayHoldText(name) => throw new RefusedException("This kind of file holds no text that can be read."),
                _ => Plain(file),
            };
            return text.Length <= MaxText ? text : text[..MaxText];
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or FormatException or NotSupportedException) { throw new RefusedException("The file is damaged or not what its name says, so it could not be read."); }
    }

    private static string Plain(Stream s)
    {
        var bytes = new byte[Math.Min(s.Length, MaxText * 2L)];
        var n = s.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        var b = bytes.AsSpan(0, n);
        if (b.StartsWith<byte>([0xFF, 0xFE])) return Encoding.Unicode.GetString(b[2..]);
        if (b.StartsWith<byte>([0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(b[2..]);
        if (b.StartsWith<byte>([0xEF, 0xBB, 0xBF])) b = b[3..];
        if (b[..Math.Min(b.Length, 8000)].Contains((byte)0)) throw new RefusedException("This kind of file holds no text that can be read.");
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(b); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
    }

    private static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersInDocument = MaxUnpacked };

    /// <summary>Counts what comes out of the package, not what it promises: a small file can unpack to gigabytes.</summary>
    private sealed class Limited(Stream inner, long most) : Stream
    {
        private long _left = most;
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));
        private int Count(int n) => (_left -= n) < 0 ? throw new RefusedException("The file unpacks to far too much, so it was not read.") : n;
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static ZipArchive Package(Stream s)
    {
        var z = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: true);
        return z.Entries.Count <= 20_000 ? z : throw new RefusedException("The file holds far too many parts, so it was not read.");
    }

    private static XmlReader? Part(ZipArchive z, string name) => z.GetEntry(name) is { } e ? XmlReader.Create(new Limited(e.Open(), MaxUnpacked), Safe) : null;

    /// <summary>Paragraphs, tabs, line breaks and table cells of a Word or PowerPoint part.</summary>
    private static void Paragraphs(XmlReader x, StringBuilder to)
    {
        while (x.Read() && to.Length < MaxText)
        {
            if (x.NodeType == XmlNodeType.Element)
            {
                // Text that was deleted while changes were tracked is not part of the document.
                if (x.LocalName is "delText" or "instrText") { x.Skip(); continue; }
                if (x.LocalName == "t" && !x.IsEmptyElement) { x.Read(); if (x.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace) to.Append(x.Value); }
                else if (x.LocalName == "tab" && x.Depth > 3) to.Append('\t');
                else if (x.LocalName is "br" or "cr") to.Append('\n');
            }
            else if (x.NodeType == XmlNodeType.EndElement)
            {
                if (x.LocalName == "p") to.Append('\n');
                else if (x.LocalName == "tc") { while (to.Length > 0 && to[^1] == '\n') to.Length--; to.Append(" | "); }
                else if (x.LocalName == "tr") to.Append('\n');
            }
        }
    }

    private static string Word(Stream s)
    {
        using var z = Package(s);
        var text = new StringBuilder();
        foreach (var e in z.Entries.Where(e => e.FullName.StartsWith("word/header", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal)).Take(3))
            using (var x = Part(z, e.FullName)!) Paragraphs(x, text);
        using (var x = Part(z, "word/document.xml") ?? throw new InvalidDataException()) Paragraphs(x, text);
        foreach (var more in new[] { "word/footnotes.xml", "word/endnotes.xml", "word/comments.xml" })
        {
            var notes = new StringBuilder();
            using var x = Part(z, more);
            if (x is null) continue;
            Paragraphs(x, notes);
            if (notes.ToString().Trim() is { Length: > 0 } t) text.Append(CultureInfo.InvariantCulture, $"\n[{Path.GetFileNameWithoutExtension(more)}]\n{t}\n");
        }
        return text.ToString().Trim();
    }

    private static string Slides(Stream s)
    {
        using var z = Package(s);
        var text = new StringBuilder();
        var slides = z.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .Select(e => (e.FullName, N: int.TryParse(e.FullName["ppt/slides/slide".Length..^4], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)).OrderBy(e => e.N).ToList();
        if (slides.Count == 0) throw new InvalidDataException();
        foreach (var (name, n) in slides) { text.Append(CultureInfo.InvariantCulture, $"[slide {n}]\n"); using var x = Part(z, name)!; Paragraphs(x, text); }
        return text.ToString().Trim();
    }

    private static string Excel(Stream s)
    {
        using var z = Package(s);
        var shared = new List<string>();
        using (var x = Part(z, "xl/sharedStrings.xml"))
            if (x is not null)
            {
                var one = new StringBuilder();
                while (x.Read())
                {
                    if (x.NodeType == XmlNodeType.Element && x.LocalName == "rPh") { x.Skip(); }
                    if (x.NodeType == XmlNodeType.Element && x.LocalName == "t" && !x.IsEmptyElement) { x.Read(); one.Append(x.Value); }
                    else if (x.LocalName == "si" && (x.NodeType == XmlNodeType.EndElement || x.IsEmptyElement)) { shared.Add(one.ToString()); one.Clear(); }
                }
            }
        var dates = DateStyles(z);
        var days1904 = false;
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var x = Part(z, "xl/_rels/workbook.xml.rels") ?? throw new InvalidDataException())
            while (x.Read()) if (x.LocalName == "Relationship" && x.GetAttribute("Id") is { } id && x.GetAttribute("Target") is { } t) targets[id] = t.StartsWith('/') ? t[1..] : "xl/" + t;
        var sheets = new List<(string Name, string Part)>();
        using (var x = Part(z, "xl/workbook.xml") ?? throw new InvalidDataException())
            while (x.Read())
            {
                if (x.NodeType != XmlNodeType.Element) continue;
                if (x.LocalName == "workbookPr" && x.GetAttribute("date1904") is "1" or "true") days1904 = true;
                if (x.LocalName == "sheet" && x.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") is { } id && targets.TryGetValue(id, out var part))
                    sheets.Add(((x.GetAttribute("name") ?? "?") + (x.GetAttribute("state") is "hidden" or "veryHidden" ? ", hidden" : ""), part));
            }
        var text = new StringBuilder();
        foreach (var (name, part) in sheets)
        {
            using var x = Part(z, part);
            if (x is null) continue;
            text.Append(CultureInfo.InvariantCulture, $"[sheet {name}]\n");
            Sheet(x, shared, dates, days1904, text);
            text.Append('\n');
        }
        return text.ToString().Trim();
    }

    private static void Sheet(XmlReader x, List<string> shared, HashSet<int> dates, bool days1904, StringBuilder to)
    {
        var cells = new List<string>();
        int row = 0, column = 0;
        string? kind = null, value = null;
        var style = 0;
        var formula = false;
        while (x.Read() && to.Length < MaxText)
        {
            if (x.NodeType == XmlNodeType.Element)
            {
                switch (x.LocalName)
                {
                    case "row": row = int.TryParse(x.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : row + 1; cells.Clear(); break;
                    case "c":
                        column = x.GetAttribute("r") is { } at ? Column(at) : cells.Count;
                        (kind, value, formula) = (x.GetAttribute("t"), null, false);
                        style = int.TryParse(x.GetAttribute("s"), NumberStyles.None, CultureInfo.InvariantCulture, out var st) ? st : 0;
                        break;
                    case "f": formula = true; break;
                    case "v" or "t" when !x.IsEmptyElement:
                        // Words written straight into a cell may come in several pieces.
                        var more = x.LocalName == "t";
                        x.Read();
                        if (x.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) value = (more ? value : null) + x.Value;
                        break;
                    default: break;
                }
            }
            else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "c" && (value is not null || formula) && column < 1000)
            {
                // Excel stores the result beside the formula. Other programs may leave it out, and then we do not know it.
                if (value is null) (kind, value) = ("str", "(formula, not calculated)");
                while (cells.Count < column) cells.Add("");
                cells.Add(kind switch
                {
                    "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < shared.Count ? shared[i] : "?",
                    "b" => value == "1" ? "TRUE" : "FALSE",
                    null or "n" => Number(value, dates.Contains(style), days1904),
                    _ => value,
                });
            }
            // The row number stands in front, so that a cell can be named: row 12, second column.
            else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "row" && cells.Exists(c => c.Length > 0)) to.Append(CultureInfo.InvariantCulture, $"{row}: ").AppendJoin(" | ", cells.Select(c => c.ReplaceLineEndings(" "))).Append('\n');
        }
    }

    private static int Column(string at)
    {
        var n = 0;
        foreach (var c in at) { if (!char.IsAsciiLetterUpper(c) || n > 20_000) break; n = n * 26 + (c - 'A' + 1); }
        return Math.Max(0, n - 1);
    }

    private static string Number(string value, bool date, bool days1904)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return value;
        if (date && n is > 0 and < 2_958_466)
        {
            var d = DateTime.FromOADate(n + (days1904 ? 1462 : 0));
            return d.ToString(n < 1 ? "HH:mm" : d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        // 0.1 + 0.2 is stored as 0.30000000000000004. Excel shows 15 digits, and so do we.
        return n.ToString("G15", CultureInfo.InvariantCulture);
    }

    private static HashSet<int> DateStyles(ZipArchive z)
    {
        var own = new HashSet<int>();
        var result = new HashSet<int>();
        using var x = Part(z, "xl/styles.xml");
        if (x is null) return result;
        var inCells = false;
        var n = 0;
        while (x.Read())
        {
            if (x.LocalName == "cellXfs") { inCells = x.NodeType == XmlNodeType.Element; continue; }
            if (x.NodeType != XmlNodeType.Element) continue;
            if (x.LocalName == "numFmt" && int.TryParse(x.GetAttribute("numFmtId"), out var id) && x.GetAttribute("formatCode") is { } code)
            {
                var plain = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "");
                if (plain.IndexOfAny(['y', 'Y', 'd', 'D', 'h', 'H']) >= 0) own.Add(id);
            }
            else if (x.LocalName == "xf" && inCells)
            {
                if (int.TryParse(x.GetAttribute("numFmtId"), out var f) && (f is >= 14 and <= 22 or >= 45 and <= 47 || own.Contains(f))) result.Add(n);
                n++;
            }
        }
        return result;
    }

    private static string Pdf(Stream s)
    {
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        try
        {
            using var d = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            var text = new StringBuilder();
            var seen = 0;
            for (var i = 1; i <= Math.Min(d.NumberOfPages, 500) && text.Length < MaxText; i++)
            {
                var page = ContentOrderTextExtractor.GetText(d.GetPage(i)).Trim();
                seen += page.Length;
                text.Append(CultureInfo.InvariantCulture, $"[page {i} of {d.NumberOfPages}]\n{page}\n\n");
            }
            return seen < 5 * Math.Min(d.NumberOfPages, 500) ? throw new RefusedException("This PDF holds pictures of pages, not text (a scan). It cannot be read here.") : text.ToString().Trim();
        }
        catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException) { throw new RefusedException("This PDF is locked with a password."); }
        catch (Exception e) when (e is not (RefusedException or OutOfMemoryException)) { throw new InvalidDataException("pdf", e); }
    }
}
