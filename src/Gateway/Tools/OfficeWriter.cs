using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PcRemote.Gateway;

/// <summary>Writes simple Word and Excel files from plain text, and changes words in an existing Word file without touching anything else in it.</summary>
public static partial class OfficeWriter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly string[] Borders = ["top", "left", "bottom", "right", "insideH", "insideV"], Margins = ["top", "right", "bottom", "left"];
    private const string Office = "application/vnd.openxmlformats-officedocument.";

    [GeneratedRegex(@"(\*\*[^*\n]+\*\*)")] private static partial Regex Bold();
    [GeneratedRegex(@"^(\d{1,3}(,\d{3})+|\d+)(\.\d+)?$")] private static partial Regex Amount();
    /// <summary>Formulas that fetch or send something, or start a program, when the file is opened. They are written as plain words.</summary>
    [GeneratedRegex(@"\||\[|\\|//|\b(WEBSERVICE|FILTERXML|HYPERLINK|IMAGE|IMPORT\w*|RTD|DDE\w*|CALL|REGISTER\w*|EXEC|STOCKHISTORY|CUBE\w*|PY|COPILOT)\s*\(", RegexOptions.IgnoreCase)] private static partial Regex Reaching();

    private static byte[] Pack(params (string Name, XElement Content)[] parts)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in parts)
            {
                using var s = z.CreateEntry(name, CompressionLevel.Optimal).Open();
                using var x = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
                new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), content).Save(x);
            }
        return m.ToArray();
    }

    /// <summary>Letters that XML does not allow would make a file that Word calls damaged.</summary>
    private static string Clean(string s) => string.Concat(s.EnumerateRunes().Where(r => r.Value is 9 or 10 or 13 or >= 32 and not (0xFFFE or 0xFFFF)));

    private static XElement Relations(params (string Id, string Kind, string Target)[] all) =>
        new(Rels + "Relationships", all.Select(r => new XElement(Rels + "Relationship", new XAttribute("Id", r.Id), new XAttribute("Type", $"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{r.Kind}"), new XAttribute("Target", r.Target))));

    private static XElement Contents(params (string Part, string Kind)[] all) =>
        new(Types + "Types", new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")), new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            all.Select(p => new XElement(Types + "Override", new XAttribute("PartName", p.Part), new XAttribute("ContentType", Office + p.Kind))));

    /// <summary>Lines become paragraphs. "# " makes a heading, "- " a bullet point, "**words**" bold, and lines with | a table.</summary>
    public static byte[] Word(string text)
    {
        static XElement Run(string t, bool bold) => new(W + "r", bold ? new XElement(W + "rPr", new XElement(W + "b")) : null, new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), t));
        static IEnumerable<XElement> Runs(string line) => Bold().Split(line).Where(p => p.Length > 0).Select(p => p.StartsWith("**", StringComparison.Ordinal) && p.Length > 4 ? Run(p[2..^2], true) : Run(p, false));
        static XElement Paragraph(string line, string? style) => new(W + "p", style is null ? null : new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", style))), Runs(line));
        var body = new XElement(W + "body");
        var rows = new List<string[]>();
        void Table()
        {
            if (rows.Count == 0) return;
            static XElement Border(string side) => new(W + side, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 4), new XAttribute(W + "color", "808080"));
            var columns = rows.Max(r => r.Length);
            body.Add(new XElement(W + "tbl", new XElement(W + "tblPr", new XElement(W + "tblW", new XAttribute(W + "w", 0), new XAttribute(W + "type", "auto")), new XElement(W + "tblBorders", Borders.Select(Border))),
                new XElement(W + "tblGrid", Enumerable.Range(0, columns).Select(_ => new XElement(W + "gridCol", new XAttribute(W + "w", 9000 / columns)))),
                rows.Select(r => new XElement(W + "tr", Enumerable.Range(0, columns).Select(i => new XElement(W + "tc", new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", 9000 / columns), new XAttribute(W + "type", "dxa"))), Paragraph(i < r.Length ? r[i] : "", null)))))), new XElement(W + "p"));
            rows.Clear();
        }
        foreach (var raw in Clean(text).ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (Row(line) is { } cells) { if (!cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':'))) rows.Add(cells); continue; }
            Table();
            body.Add(line.StartsWith("# ", StringComparison.Ordinal) ? Paragraph(line[2..], "Heading1") : line.StartsWith("## ", StringComparison.Ordinal) ? Paragraph(line[3..], "Heading2") : line.StartsWith("### ", StringComparison.Ordinal) ? Paragraph(line[4..], "Heading2")
                : line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) ? Paragraph("•\u00a0" + line[2..], "Point") : Paragraph(line, null));
        }
        Table();
        body.Add(new XElement(W + "sectPr", new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)), new XElement(W + "pgMar", Margins.Select(m => new XAttribute(W + m, 1440)), new XAttribute(W + "header", 708), new XAttribute(W + "footer", 708), new XAttribute(W + "gutter", 0))));
        static XElement Style(string id, string name, int size, bool bold, int before, int indent) => new(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id), new XElement(W + "name", new XAttribute(W + "val", name)), new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")),
            new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "before", before), new XAttribute(W + "after", 80)), indent > 0 ? new XElement(W + "ind", new XAttribute(W + "left", indent), new XAttribute(W + "hanging", indent / 2)) : null), new XElement(W + "rPr", bold ? new XElement(W + "b") : null, new XElement(W + "sz", new XAttribute(W + "val", size))));
        var styles = new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W), new XElement(W + "docDefaults", new XElement(W + "rPrDefault", new XElement(W + "rPr", new XElement(W + "rFonts", new XAttribute(W + "ascii", "Calibri"), new XAttribute(W + "hAnsi", "Calibri"), new XAttribute(W + "cs", "Calibri")), new XElement(W + "sz", new XAttribute(W + "val", 22))))),
            new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "default", 1), new XAttribute(W + "styleId", "Normal"), new XElement(W + "name", new XAttribute(W + "val", "Normal")), new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "after", 120)))),
            Style("Heading1", "heading 1", 32, true, 240, 0), Style("Heading2", "heading 2", 26, true, 160, 0), Style("Point", "Point", 22, false, 0, 360));
        return Pack(("[Content_Types].xml", Contents(("/word/document.xml", "wordprocessingml.document.main+xml"), ("/word/styles.xml", "wordprocessingml.styles+xml"))), ("_rels/.rels", Relations(("r1", "officeDocument", "word/document.xml"))),
            ("word/_rels/document.xml.rels", Relations(("r1", "styles", "styles.xml"))), ("word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W), body)), ("word/styles.xml", styles));
    }

    private static string[]? Row(string line) => line.StartsWith('|') && line.EndsWith('|') && line.Length > 2 ? [.. line[1..^1].Split('|').Select(c => c.Trim())] : null;

    /// <summary>One line is one row. Cells are parted by |, a tab, or a comma. Numbers become numbers and "=" a formula.</summary>
    public static byte[] Excel(string text)
    {
        var lines = Clean(text).ReplaceLineEndings("\n").Trim('\n').Split('\n');
        var parted = lines.Any(l => l.Contains('|', StringComparison.Ordinal)) ? '|' : lines.Any(l => l.Contains('\t', StringComparison.Ordinal)) ? '\t' : ',';
        var rows = lines.Select(l => (parted == '|' ? l.Trim().Trim('|') : l).Split(parted)).Where(r => !(parted == '|' && r.All(c => c.Trim().Length > 0 && c.Trim().All(ch => ch is '-' or ':')))).ToList();
        static string Name(int column) { var s = ""; for (var n = column + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s; return s; }
        static XElement? Cell(string raw, int row, int column)
        {
            var t = raw.Trim();
            if (t.Length == 0) return null;
            var at = new XAttribute("r", $"{Name(column)}{row}");
            if (t.Length > 1 && t[0] == '=' && !Reaching().IsMatch(t)) return new XElement(S + "c", at, new XElement(S + "f", t[1..]));
            // 007 and 0123456789 are numbers of a kind that must keep their first zero.
            if (Amount().IsMatch(t) && !(t.Length > 1 && t[0] == '0' && t[1] != '.') && t.Length <= 15) return new XElement(S + "c", at, new XElement(S + "v", t.Replace(",", "", StringComparison.Ordinal)));
            return new XElement(S + "c", at, new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), t)));
        }
        var widths = Enumerable.Range(0, rows.Max(r => r.Length)).Select(c => Math.Clamp(rows.Max(r => c < r.Length ? r[c].Trim().Length : 0) + 2, 9, 60));
        var sheet = new XElement(S + "worksheet", new XElement(S + "cols", widths.Select((w, i) => new XElement(S + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))),
            new XElement(S + "sheetData", rows.Select((r, i) => new XElement(S + "row", new XAttribute("r", i + 1), r.Select((c, k) => Cell(c, i + 1, k))))));
        var book = new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R), new XElement(S + "sheets", new XElement(S + "sheet", new XAttribute("name", "Sheet1"), new XAttribute("sheetId", 1), new XAttribute(R + "id", "r1"))), new XElement(S + "calcPr", new XAttribute("fullCalcOnLoad", 1)));
        return Pack(("[Content_Types].xml", Contents(("/xl/workbook.xml", "spreadsheetml.sheet.main+xml"), ("/xl/worksheets/sheet1.xml", "spreadsheetml.worksheet+xml"))), ("_rels/.rels", Relations(("r1", "officeDocument", "xl/workbook.xml"))),
            ("xl/_rels/workbook.xml.rels", Relations(("r1", "worksheet", "worksheets/sheet1.xml"))), ("xl/workbook.xml", book), ("xl/worksheets/sheet1.xml", sheet));
    }

    /// <summary>Changes words that stand once in the document. Word cuts a sentence into many pieces, so the words may begin in one and end in another.</summary>
    public static byte[] EditWord(byte[] file, string find, string replace)
    {
        find = find.ReplaceLineEndings("\n").Trim('\n');
        if (find.Contains('\n', StringComparison.Ordinal)) throw new RefusedException("In a Word file, change one paragraph at a time.");
        using var m = new MemoryStream();
        m.Write(file);
        try
        {
            using (var z = new ZipArchive(m, ZipArchiveMode.Update, leaveOpen: true))
            {
                var entry = z.GetEntry("word/document.xml") ?? throw new InvalidDataException();
                if (entry.Length > 50_000_000) throw new RefusedException("That document is too large to edit.");
                XDocument d;
                using (var s = entry.Open()) using (var x = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })) d = XDocument.Load(x, LoadOptions.PreserveWhitespace);
                var hits = new List<(List<XElement> Pieces, int At)>();
                foreach (var p in d.Descendants(W + "p"))
                {
                    // Only the text of this paragraph itself, not of a text box inside it.
                    var pieces = p.Descendants(W + "t").Where(t => t.Ancestors(W + "p").First() == p).ToList();
                    var whole = string.Concat(pieces.Select(t => t.Value));
                    for (var at = whole.IndexOf(find, StringComparison.Ordinal); at >= 0; at = whole.IndexOf(find, at + 1, StringComparison.Ordinal)) hits.Add((pieces, at));
                }
                if (hits.Count == 0) throw new RefusedException("The words to take out do not stand in the document exactly like that. Read the file and copy them letter by letter.");
                if (hits.Count > 1) throw new RefusedException("Those words stand in the document more than once. Take a longer piece, so that it is clear which one is meant.");
                var (parts, from) = hits[0];
                var (pos, first) = (0, true);
                foreach (var t in parts)
                {
                    var (start, end) = (Math.Max(from - pos, 0), Math.Min(from + find.Length - pos, t.Value.Length));
                    pos += t.Value.Length;
                    if (end <= start) continue;
                    // The new words take the look of the place where the old ones began.
                    t.Value = string.Concat(t.Value.AsSpan(0, start), first ? Clean(replace.ReplaceLineEndings(" ")) : "", t.Value.AsSpan(end));
                    t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                    first = false;
                }
                entry.Delete();
                using var o = z.CreateEntry("word/document.xml", CompressionLevel.Optimal).Open();
                using var w = XmlWriter.Create(o, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
                d.Save(w);
            }
            return m.ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or XmlException) { throw new RefusedException("The document is damaged, so it was not changed."); }
    }
}
