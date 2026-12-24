using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

internal enum Deed { Folder, Copy, Move, Rename, Delete, Add, Write, Open, Give, Undo }

/// <summary>
/// An order so plain that no AI is needed for it: "Rename notes.txt in Documents to meeting notes.txt".
/// It is only taken when every single word of the sentence is understood by code, and every name is looked up on the disk. So exactly that is done, at once, and the same way every time.
/// Whatever does not fit into these forms goes to the AI, with the watcher behind it.
/// </summary>
/// <param name="Names">The things he named, or the names of new folders.</param>
/// <param name="By">Things that he calls by number: "the reports 1 to 15". Then there are no names.</param>
/// <param name="In">Where they lie, or where something new is to go. In his words.</param>
/// <param name="To">Where they go, or the new name.</param>
internal sealed partial record PlainOrder(Deed Deed, IReadOnlyList<string> Names, string? In = null, string? To = null, string? Text = null, bool Start = false, Watch.Numbered? By = null)
{
    /// <summary>"That folder": the one that was made or used just before in the same message.</summary>
    public const string Last = "\u0001last";
    /// <summary>"The second": of the folders that were made just before, this one. The number stands behind it.</summary>
    public const string Nth = "\u0001nth ";
    /// <summary>"The originals", after a copy was made: the things that were copied.</summary>
    public const string Originals = "\u0001originals";

    /// <summary>Several readings, when "to" stands in it more than once. The disk decides which one is right.</summary>
    public static IReadOnlyList<PlainOrder> Of(string order)
    {
        var s = Strip(order);
        if (s.Length is < 4 or > 6000) return [];
        if (UndoIt().IsMatch(s)) return [new PlainOrder(Deed.Undo, [])];
        // Everything below is one plain sentence. Only a dictated text may have more lines.
        return Adds(s) ?? Writes(s) ?? (Orders.Mask(s).Contains('?', StringComparison.Ordinal) ? [] : Folders(s) ?? Renames(s) ?? Carries(s) ?? Deletes(s) ?? Shows(s) ?? []);
    }

    // ------------------------------------------------------------------ the forms

    private static List<PlainOrder>? Folders(string s)
    {
        if (OneFolder().Match(s) is { Success: true } m)
        {
            // "a folder in Documents called Visits"
            if (Within().Match(m.Groups["r"].Value) is { Success: true } w && Place(w.Groups["p"].Value) is { } p && Fresh(w.Groups["n"].Value) is { } a) return [new PlainOrder(Deed.Folder, [a], p)];
            var rest = m.Groups["r"].Value;
            var called = Called().Match(rest);
            if (called.Success) rest = rest[called.Length..];
            else if (!Quote().IsMatch(rest) && !(rest.Length > 0 && (char.IsUpper(rest[0]) || char.IsDigit(rest[0])))) return null;
            var (name, place) = Tail(rest);
            return Fresh(name) is { } n ? [new PlainOrder(Deed.Folder, [n], place)] : place is not null && Fresh(rest) is { } whole ? [new PlainOrder(Deed.Folder, [whole])] : null;
        }
        if (ManyFolders().Match(s) is { Success: true } many)
        {
            var before = many.Groups["p"].Success ? Place(many.Groups["p"].Value) : null;
            if (many.Groups["p"].Success && before is null) return null;
            var (list, after) = before is null ? Tail(many.Groups["r"].Value) : (many.Groups["r"].Value, null);
            var names = Items(list).Select(Fresh).ToList();
            return names.Count >= 2 && names.All(n => n is not null) ? [new PlainOrder(Deed.Folder, [.. names.Select(n => n!)], before ?? after)] : null;
        }
        return null;
    }

    private static List<PlainOrder>? Renames(string s)
    {
        if (Rename().Match(s) is not { Success: true } m) return null;
        var rest = m.Groups["r"].Value;
        var all = new List<PlainOrder>();
        foreach (Match cut in Into().Matches(Orders.Mask(rest)))
        {
            var (a, b) = (rest[..cut.Index].Trim(), rest[(cut.Index + cut.Length)..].Trim());
            var (from, at) = Tail(a);
            if (Known(from) is not { } old) continue;
            if (Fresh(b) is { } name) all.Add(new PlainOrder(Deed.Rename, [old], at, name));
            else if (at is null && Tail(b) is (var short_, { } place) && Fresh(short_) is { } other) all.Add(new PlainOrder(Deed.Rename, [old], place, other));
        }
        return all.Count > 0 ? all : null;
    }

    private static List<PlainOrder>? Carries(string s)
    {
        if (Carry().Match(s) is not { Success: true } m) return null;
        var deed = m.Groups["copy"].Success ? Deed.Copy : Deed.Move;
        var rest = m.Groups["r"].Value;
        // The last word that points somewhere. What stands behind it has to be a place.
        // But "into a new folder "Old" in Documents" is one place, and not a thing that lies in "Old".
        foreach (var cut in Towards().Matches(Orders.Mask(rest)).Reverse().OrderByDescending(c => FolderIn().IsMatch(rest[(c.Index + c.Length)..].Trim())))
        {
            if (Place(rest[(cut.Index + cut.Length)..]) is not { } to) continue;
            var (list, from) = Tail(rest[..cut.Index]);
            if (Counted(list) is { } by) return [new PlainOrder(deed, [], from, to, By: by)];
            if (Items(list).Select(Known).ToList() is { Count: > 0 } names && names.All(n => n is not null)) return [new PlainOrder(deed, [.. names.Select(n => n!)], from, to)];
        }
        return null;
    }

    private static List<PlainOrder>? Deletes(string s)
    {
        if (Delete().Match(s) is not { Success: true } m) return null;
        if (OriginalsOnly().IsMatch(m.Groups["r"].Value.Trim())) return [new PlainOrder(Deed.Delete, [Originals])];
        var (list, from) = Tail(m.Groups["r"].Value);
        if (Counted(list) is { } by) return [new PlainOrder(Deed.Delete, [], from, By: by)];
        var names = Items(list).Select(Known).ToList();
        // To delete something, he has to have written the name of a file, or put it in quotes. "Delete the drafts" means more than one can know.
        return names.Count > 0 && names.All(n => n is not null && (Path.HasExtension(n) || Quote().IsMatch(list))) ? [new PlainOrder(Deed.Delete, [.. names.Select(n => n!)], from)] : null;
    }

    private static List<PlainOrder>? Adds(string s)
    {
        if (AddQuoted().Match(s) is { Success: true } m && File(m.Groups["f"].Value) is (var f, var at)) return [new PlainOrder(Deed.Add, [f], at, Text: Unquote(m.Groups["t"].Value), Start: m.Groups["top"].Success)];
        if (AddAfter().Match(s) is { Success: true } a && One(a.Groups["t"].Value) && File(a.Groups["f"].Value) is (var g, var there)) return [new PlainOrder(Deed.Add, [g], there, Text: Whole(a.Groups["t"].Value))];
        return null;
        static (string, string?)? File(string words) => Tail(words) is (var n, var p) && Known(n) is { } name && Path.HasExtension(name) ? (name, p) : null;
    }

    private static List<PlainOrder>? Writes(string s)
    {
        if (Write().Match(s) is not { Success: true } m) return null;
        var (name, at) = Tail(m.Groups["f"].Value);
        return One(m.Groups["t"].Value) && Fresh(name) is { } n && Path.HasExtension(n) && Path.GetExtension(n).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".docx" or ".xlsx" ? [new PlainOrder(Deed.Write, [Fresh(name)!], at, Text: Whole(m.Groups["t"].Value))] : null;
    }

    private static List<PlainOrder>? Shows(string s)
    {
        foreach (var (form, deed) in new[] { (OpenIt(), Deed.Open), (SendIt(), Deed.Give) })
            if (form.Match(s) is { Success: true } m && Tail(m.Groups["r"].Value) is (var n, var at) && Known(n) is { } name && (Path.HasExtension(name) || deed == Deed.Open && Quote().IsMatch(n))) return [new PlainOrder(deed, [name], at)];
        return null;
    }

    /// <summary>"All reports from 1 to 15", and not one word more.</summary>
    private static Watch.Numbered? Counted(string list) => ByNumber().IsMatch(list.Trim()) && Watch.ByNumber(list) is [{ Numbers.Count: > 0 and <= 1000 } one] ? one : null;
    [GeneratedRegex(@"^(?:(?:all|the|my|only|just|both|of|these|semua)\s+)*\p{L}{3,30}\s+(?:(?:from|numbers?|nos?\.|between|with the numbers?|dari|nombor)\s+)*\d{1,6}(?:\s*(?:,\s*(?:and\s+|dan\s+|&\s*)?|\band\b|\bdan\b|&|\bto\b|\bup to\b|\bthrough\b|\buntil\b|\btill\b|\bhingga\b|\bsampai\b|-|–)\s*\d{1,6})*$", How)] private static partial Regex ByNumber();

    [GeneratedRegex(@"^(?:(?:the|both|all|semua|kedua-dua)\s+)*(?:originals?|original\s+(?:files?|ones?|documents?)|old\s+ones|source\s+files?|(?:fail\s+|yang\s+)+(?:asal|asli)|asalnya)$", How)] private static partial Regex OriginalsOnly();

    // ------------------------------------------------------------------ names and places

    /// <summary>"offer.docx in the Archive folder": the thing, and where it lies.</summary>
    private static (string Thing, string? Place) Tail(string s)
    {
        foreach (Match m in Where().Matches(Orders.Mask(s)).Reverse())
            if (m.Index > 0 && Place(s[(m.Index + m.Length)..]) is { } p) return (s[..m.Index].Trim(' ', ','), p);
        return (s.Trim(), null);
    }

    /// <summary>A place as the tools know it: "my Documents folder" is documents, "the Archive folder" is Archive. Null when it is none for certain.</summary>
    internal static string? Place(string words)
    {
        var s = words.Trim().TrimEnd('.', ',', ':').Trim();
        if (There().IsMatch(s)) return Last;
        if (TheNth().Match(s) is { Success: true } nth) return Nth + (nth.Groups["last"].Success ? "0" : nth.Groups["n"].Value.ToLowerInvariant() switch { "first" or "1st" or "pertama" => "1", "second" or "2nd" or "kedua" => "2", "third" or "3rd" or "ketiga" => "3", "fourth" or "4th" or "keempat" => "4", "fifth" or "5th" or "kelima" => "5", _ => "6" });
        // "A new folder "2026 H1" in Documents"
        if (FolderIn().Match(s) is { Success: true } within && Place(within.Groups["p"].Value) is { } above && above != Last && Fresh(within.Groups["n"].Value) is { } inner) return above + "/" + inner;
        s = Mine().Replace(s, "");
        var quoted = Quote().IsMatch(s);
        var folder = FolderWord().Match(s);
        if (folder.Success) s = folder.Groups["a"].Success ? folder.Groups["a"].Value : folder.Groups["b"].Value;
        s = Unquote(s.Trim()).Trim();
        if (s.Length is 0 or > 200) return null;
        var parts = s.Split('/', '\\');
        if (Home().Match(parts[0].Trim()) is { Success: true } h)
        {
            // "Documents/Finance and rename them to q-20.txt": there more follows than a place.
            if (parts.Length > 1 && !quoted && (Loose().IsMatch(s) || s.Contains(',', StringComparison.Ordinal))) return null;
            parts[0] = h.Groups["d"].Success ? "documents" : h.Groups["t"].Success ? "desktop" : h.Groups["l"].Success ? "downloads" : h.Groups["p"].Success ? "pictures" : h.Groups["v"].Success ? "videos" : "music";
            return string.Join('/', parts.Select(p => p.Trim()));
        }
        // Another name is a place only when he calls it a folder, puts it in quotes, or writes it as a path.
        return (folder.Success || quoted || parts.Length > 1) && !Loose().IsMatch(s) ? s : null;
    }

    /// <summary>The name of something that is there: with an ending, or in quotes, or called a folder.</summary>
    private static string? Known(string words)
    {
        var s = Kind().Replace(Mine().Replace(words.Trim().Trim(',').TrimEnd('.', '!'), ""), "").Trim();
        if (Quote().Match(s) is { Success: true } q && q.Length == s.Length) return Leaf(Unquote(s));
        if (FolderWord().Match(s) is { Success: true } f && !Loose().IsMatch(s)) return Leaf(Unquote(f.Groups["a"].Success ? f.Groups["a"].Value : f.Groups["b"].Value).Trim());
        // Words like "all" or "and" mean that it is more than a name.
        return Path.HasExtension(s) && Path.GetExtension(s).Length is >= 3 and <= 6 && !Loose().IsMatch(s) && !s.Contains('"', StringComparison.Ordinal) ? Leaf(s) : null;
        static string? Leaf(string n) => n.Length is > 0 and <= 160 && n.IndexOfAny(['/', '\\', ':', '*', '?', '\n']) < 0 ? n : null;
    }

    /// <summary>The name for something new.</summary>
    private static string? Fresh(string words)
    {
        var s = words.Trim().Trim(',').TrimEnd('.', '!').Trim();
        var quoted = Quote().Match(s) is { Success: true } q && q.Length == s.Length;
        if (quoted) s = Unquote(s).Trim(); else if (Loose().IsMatch(s) || Pointing().IsMatch(s) || s.Contains('"', StringComparison.Ordinal)) return null;
        return s.Length is > 0 and <= 80 && s.IndexOfAny(['/', '\\', ':', '*', '?', '<', '>', '|', '\n']) < 0 && s.Any(char.IsLetterOrDigit) ? s : null;
    }

    private static List<string> Items(string list)
    {
        var (free, all, from) = (Orders.Mask(list), new List<string>(), 0);
        foreach (Match m in Between().Matches(free)) { all.Add(list[from..m.Index]); from = m.Index + m.Length; }
        all.Add(list[from..]);
        return [.. all.Select(a => Mark().Replace(a.Trim(), "").Trim()).Where(a => a.Length > 0)];
    }

    private static string Unquote(string s) => s.Length > 1 && Quote().Match(s) is { Success: true } q && q.Length == s.Length ? s[1..^1] : s;
    /// <summary>A text that begins with a quote has to end with it. "This". Then do that: here more follows than the text.</summary>
    private static bool One(string text) { var t = text.Trim(); return t.Length == 0 || t[0] is not ('"' or '“') || t.StartsWith("\"\"\"", StringComparison.Ordinal) || Quote().Match(t) is { Success: true, Index: 0 } q && t[q.Length..].Trim(' ', '.', '!').Length == 0; }
    private static string Whole(string text) { var t = text.Trim(); if (t.Length > 3 && t[^1] is '.' or '!' && t[^2] is '"' or '”') t = t[..^1]; return Quote().Match(t) is { Success: true } q && q.Length == t.Length ? t[1..^1] : t.StartsWith("\"\"\"", StringComparison.Ordinal) && t.EndsWith("\"\"\"", StringComparison.Ordinal) && t.Length > 6 ? t[3..^3].Trim('\n') : t; }

    /// <summary>"Please", "then" and "for me" say nothing about what is to be done.</summary>
    private static string Strip(string order)
    {
        var s = order.ReplaceLineEndings("\n").Trim();
        for (var before = -1; before != s.Length;) { before = s.Length; s = Ahead().Replace(s, "", 1).TrimStart(); }
        // At the end only when no dictated text stands there.
        if (!s.Contains(':', StringComparison.Ordinal) && !s.Contains('\n', StringComparison.Ordinal)) for (var before = -1; before != s.Length;) { before = s.Length; s = Behind().Replace(s, "").TrimEnd(); }
        return s;
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Q = "(?:\"[^\"\\n]+\"|“[^”\\n]+”|(?<![\\p{L}\\d])'[^'\\n]+'(?![\\p{L}\\d]))";
    [GeneratedRegex(@"^(?:(?:please|pls|plz|kindly|then|and|also|next|now|first|firstly|second(?:ly)?|third(?:ly)?|finally|lastly|after that|afterwards|just|ok(?:ay)?|(?:can|could|would|will) you|i (?:want|need|would like) you to|i['’]d like you to|you|tolong|sila|kemudian|lepas (?:itu|tu)|selepas itu|pastu|akhir sekali|seterusnya|dan|juga|boleh(?: awak| kau)?)\b[\s,]*)", How)] private static partial Regex Ahead();
    [GeneratedRegex(@"(?:(?:^|[\s,])(?:please|pls|plz|thanks?|thank you|now|for me|today|ok(?:ay)?|ya|terima kasih|untuk saya|sekarang)|(?<!\.\p{L}{0,1})[.!])\s*$", How)] private static partial Regex Behind();
    [GeneratedRegex(@"^(?:undo|undo (?:that|this|it|the last (?:change|one|thing|step))|take (?:that|it) back|batalkan(?: itu| yang tadi| perubahan (?:itu|terakhir|tadi))?)$", How)] private static partial Regex UndoIt();
    private const string Make = @"(?:make|create|add|set up|buat|buatkan|cipta|ciptakan|sediakan|wujudkan)";
    [GeneratedRegex($@"^{Make}\s+(?:me\s+)?(?:(?:a|an|the|another|one|satu|sebuah)\s+)?(?:(?:new|empty|baru|baharu|kosong)\s+)*(?:sub-?)?(?:folder|directory)\b(?:\s+(?:baru|baharu))?\s*(?<r>\S.*)$", How)] private static partial Regex OneFolder();
    [GeneratedRegex(@"^(?:in|inside|under|on|dalam|di dalam|di|pada)\s+(?<p>.+?)\s+(?:called|named|with the name|bernama|dengan nama|namakan)\s+(?<n>.+)$", How)] private static partial Regex Within();
    [GeneratedRegex(@"^(?:called|named|with the name|by the name of|bernama|dengan nama|namanya|:)\s*", How)] private static partial Regex Called();
    [GeneratedRegex($@"^{Make}\s+(?:me\s+)?(?:(?:the|these|following|two|three|four|five|six|seven|eight|nine|ten|\d+|some|new|empty|beberapa|baru)\s+)*(?:folders|directories|folder-folder)\b(?:\s+(?:in|inside|under|on|dalam|di|di dalam)\s+(?<p>[^:\n]+?)(?=\s*(?:called|named|:|\n)))?\s*(?:(?:called|named|bernama)\s*:?|:)?\s*(?<r>\S[\s\S]*)$", How)] private static partial Regex ManyFolders();
    [GeneratedRegex(@"^(?:rename|re-name|change the (?:file )?name of|(?:tukar|ubah|ganti)(?:kan)? nama|namakan semula)\s+(?<r>.+)$", How)] private static partial Regex Rename();
    [GeneratedRegex(@"\s+(?:to|as|into|kepada|menjadi|jadi|ke)\s+", How)] private static partial Regex Into();
    [GeneratedRegex(@"^(?:(?<copy>copy|duplicate|salinkan|salin|(?:put|place|make|save|letak|letakkan|buat|simpan)\s+(?:a\s+|one\s+)?(?:copy|duplicate|salinan)\s+(?:of\s+|daripada\s+|bagi\s+)?)|move|put|place|pindahkan|pindah|alihkan|alih|letakkan|letak)\b\s*(?<r>\S.+)$", How)] private static partial Regex Carry();
    [GeneratedRegex(@"\s+(?:into|to|in|onto|on|inside|under|ke dalam|ke|di dalam|dalam|di)\s+", How)] private static partial Regex Towards();
    [GeneratedRegex(@"\s+(?:in|inside|into|under|within|on|from|at|di dalam|dalam|di|dari|daripada|pada)\s+", How)] private static partial Regex Where();
    [GeneratedRegex(@"^(?:delete|remove|trash|erase|padam|padamkan|buang|hapus|hapuskan)\s+(?<r>\S.+)$", How)] private static partial Regex Delete();
    [GeneratedRegex($@"^(?:add|append|insert|write|put|tambah|tambahkan|masukkan|tulis)\s+(?:(?:the|a|an|this|one|new|satu|baru)\s+)*(?:(?:line|row|entry|text|words?|sentence|note|point|item|baris|ayat|teks|nota)\b\s*)?(?:(?:that says|saying|with|:)\s*)?(?<t>{Q})\s+(?:(?<top>(?:at|to) the (?:top|start|beginning) of)|(?:at|to) the (?:end|bottom) of|to|into|in|ke dalam|ke|kepada|dalam|di dalam|pada)\s+(?<f>[^\n]+)$", How)] private static partial Regex AddQuoted();
    [GeneratedRegex(@"^(?:add|append|tambah|tambahkan)\s+(?:(?:this|the following|a|one|new|the)\s+)*(?:(?:line|row|entry|text|baris|teks)\s+)?(?:to|into|ke|ke dalam|kepada)\s+(?<f>[^:\n]+?)(?:\s+(?:the|this|a) (?:line|row|entry|text))?\s*:\s*(?<t>\S[\s\S]*)$", How)] private static partial Regex AddAfter();
    [GeneratedRegex(@"^(?:write|create|make|save|buat|buatkan|tulis|cipta|sediakan)\s+(?:me\s+)?(?:(?:a|an|the|new|small|short|text|word|excel|satu|sebuah|baru)\s+)*(?:file|document|note|fail|dokumen|nota)\b(?:\s+(?:called|named|with the name|bernama|dengan nama))?\s+(?<f>[^:\n]+?)\s+(?:with|containing|that says|saying|which says|dengan|berisi)(?:\s+(?:this|the|following|these|words|text|content|contents|teks|kandungan|ini|berikut))*\s*:?\s*(?<t>(?:(?<=:\s*)[\s\S]+|"".+""|“[^”]+”))$", How)] private static partial Regex Write();
    [GeneratedRegex(@"^(?:open|show|buka|bukakan)\s+(?<r>.+?)\s+(?:on|at|di|pada)\s+(?:the |my |skrin )?(?:pc|computer|screen|pc['’]?s screen|komputer|skrin)(?: saya)?$", How)] private static partial Regex OpenIt();
    [GeneratedRegex(@"^(?:send|give|share|download|hantar|hantarkan)\s+(?:(?:me|to me|saya)\s+(?<r>.+?)(?:\s+(?:to|on|ke)\s+(?:my |the )?(?:phone|telefon)(?: saya)?)?|(?<r>.+?)\s+(?:to|on|ke|kepada)\s+(?:me|my phone|the phone|phone|saya|telefon(?: saya)?|phone saya))$", How)] private static partial Regex SendIt();

    [GeneratedRegex(@"^(?:the|my|our|your|a|an)\s+", How)] private static partial Regex Mine();
    [GeneratedRegex(@"^(?:files?|documents?|fail|dokumen)\s+(?=\S)", How)] private static partial Regex Kind();
    [GeneratedRegex($@"^(?:(?:a|an|the|my|one|satu|sebuah)\s+)?(?:(?:new|baru)\s+)*(?:folder|directory)\s+(?:(?:called|named|bernama)\s+)?(?<n>{Q}|[\p{{L}}\p{{M}}\d_ -]{{1,60}}?)\s+(?:in|inside|under|on|dalam|di dalam|di)\s+(?<p>.+)$", How)] private static partial Regex FolderIn();
    [GeneratedRegex(@"^(?:the\s+|yang\s+)?(?:(?<n>first|second|third|fourth|fifth|sixth|1st|2nd|3rd|4th|5th|6th|pertama|kedua|ketiga|keempat|kelima)|(?<last>last))(?:\s+(?:one|folder|of (?:them|these|those)))?$", How)] private static partial Regex TheNth();
    [GeneratedRegex(@"^(?:folder|directory)\s+(?<a>.+)$|^(?<b>.+?)\s+(?:folder|directory|saya)$", How)] private static partial Regex FolderWord();
    [GeneratedRegex(@"^(?:(?:that|the new|the same|this) (?:new )?folder|there|folder (?:itu|tu|tadi|baru|tersebut|baru itu)|sana|situ)$", How)] private static partial Regex There();
    [GeneratedRegex(@"^(?:(?<d>(?:my )?documents?|dokumen)|(?<t>desktop|desk top|meja)|(?<l>downloads?|muat turun)|(?<p>pictures|gambar)|(?<v>videos?)|(?<m>music|muzik))$", How)] private static partial Regex Home();
    /// <summary>Words that make more of it than a name.</summary>
    [GeneratedRegex(@"\b(?:and|or|with|then|that|which|where|who|all|every|each|any|both|except|but|if|when|after|before|containing|because|so|it|them|these|those|dan|atau|dengan|yang|untuk|semua|setiap|jika|kalau|kecuali)\b|\n", How)] private static partial Regex Loose();
    /// <summary>"something shorter" or "a better name" is no name.</summary>
    [GeneratedRegex(@"^(?:a|an|the|its|his|her|something|anything|whatever|one|my|today|tomorrow|same|lain|sesuatu)(?=\s|$)", How)] private static partial Regex Pointing();
    [GeneratedRegex(Q)] private static partial Regex Quote();
    [GeneratedRegex(@"\s*(?:,\s*(?:and|dan|&)?|\s(?:and|dan|&)\s|\n)\s*", How)] private static partial Regex Between();
    [GeneratedRegex(@"^(?:[-*•–]|\(?\d{1,2}[.)])\s+")] private static partial Regex Mark();
}
