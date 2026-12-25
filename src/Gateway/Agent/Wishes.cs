using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>What kinds of doing his words ask for.</summary>
[Flags]
internal enum Wish
{
    None = 0, Delete = 1, Move = 2, Copy = 4, Folder = 8, Write = 16, Edit = 32, Open = 64, Close = 128, Undo = 256, Click = 512, Windows = 1024, Give = 2048, Script = 4096, Look = 8192, Talk = 16384,
    Change = Delete | Move | Copy | Folder | Write | Edit | Open | Close | Undo | Click | Windows | Script,
}

/// <summary>Reads out of his own words what he wants done, in English, Malay and Tamil. "Don't delete" is no wish to delete.</summary>
internal static partial class Wishes
{
    private static readonly (Wish Kind, Regex Words)[] Book =
    [
        (Wish.Delete, Delete()), (Wish.Move, Move()), (Wish.Copy, Copy()), (Wish.Folder, Folder()), (Wish.Write, Write()), (Wish.Edit, Edit()), (Wish.Open, Open()), (Wish.Close, Close()),
        (Wish.Undo, Undo()), (Wish.Click, Click()), (Wish.Windows, Windows()), (Wish.Give, Give()), (Wish.Script, Script()), (Wish.Look, Look()), (Wish.Talk, Talk()),
    ];

    /// <summary>What he asks for. What stands in quotes is a name or a text, and what stands after "don't" is the opposite.</summary>
    public static Wish Of(string text)
    {
        var free = Orders.Mask(text);
        var all = Wish.None;
        // "Stop!" is said to the AI. Nothing on the PC is to be closed.
        if (JustStop().IsMatch(free)) return all;
        // "Did you delete it?", "why did you move it?": he asks about what was. Nothing is to be done.
        if (WhatWas().IsMatch(free)) return Wish.Look;
        foreach (var (kind, words) in Book) foreach (Match m in words.Matches(free)) if (!Negated(free, m) && !(kind == Wish.Copy && IsThing(free, m))) { all |= kind; break; }
        // "Put report 1 in the first folder (copies)": the originals stay.
        if (OnlyCopies().IsMatch(text) && all.HasFlag(Wish.Move)) all = all & ~Wish.Move | Wish.Copy;
        // "Remove it from the notes" takes words out of a file. The file itself stays.
        if (all.HasFlag(Wish.Delete) && OutOfText().Match(free) is { Success: true } cut && !AnyDeleted().IsMatch(cut.Groups["what"].Value) && !(cut.Groups["what"].Value.Any(char.IsDigit) && ShownList().IsMatch(cut.Value)) && !Watch.Names(cut.Groups["what"].Value).Any(Path.HasExtension) && Book[0].Words.Matches(free).All(m => m.Index >= cut.Index && m.Index < cut.Index + cut.Length)) all = all & ~Wish.Delete | Wish.Edit;
        // "Remove the last line of notes.txt", "delete the first two rows": a part of a file and no file.
        if (all.HasFlag(Wish.Delete) && PartOfText().Match(free) is { Success: true } part && Book[0].Words.Matches(free).All(m => m.Index >= part.Index && m.Index < part.Index + part.Length)) all = all & ~Wish.Delete | Wish.Edit;
        // "Copy the first line and paste it into b.txt": words are copied and no file.
        if (all.HasFlag(Wish.Copy) && CopyWords().Match(free) is { Success: true } words_ && Book[2].Words.Matches(free).All(m => m.Index >= words_.Index && m.Index < words_.Index + words_.Length)) all = all & ~Wish.Copy | Wish.Edit;
        // "Take the price from the message and put it into prices.txt": written into it. The message stays where it is.
        if (all.HasFlag(Wish.Move) && IntoText().Match(text) is { Success: true } into && !Watch.Names(into.Groups["what"].Value).Any(Path.HasExtension) && Book[1].Words.Matches(free).All(m => m.Index >= into.Index && m.Index < into.Index + into.Length)) all = all & ~Wish.Move | Wish.Edit;
        // "Make one list out of it, just here in the chat": then nothing is written.
        if (InTheChat().IsMatch(free) && !Watch.Names(text).Any(Path.HasExtension)) all = all & ~(Wish.Write | Wish.Edit | Wish.Script) | Wish.Look;
        // "Create a folder" is no wish to write a file.
        if (all.HasFlag(Wish.Folder | Wish.Write) && !Papers().IsMatch(free) && !Watch.Names(text).Any(Path.HasExtension) && !Writing().IsMatch(free)) all &= ~Wish.Write;
        return all;
    }
    [GeneratedRegex(@"\b(?:delete|remove|erase|take|strike|cross|clear|padam\w*|buang\w*|hapus\w*)\s+(?<what>[^.!?\n]{1,90}?)\s+(?:from|out\s+of|in|dari|daripada|dalam)\s+(?:(?:the|my|our|his|her|their|this|that|those|these)\s+)*(?:(?:shopping|to-?do|excel|word|meeting|daily)\s+)?(?<paper>notes?|lists?|to-?dos?(?:\s+lists?)?|letter|sheet|table|workbook|spreadsheet|text|calendar|agenda|minutes|nota|senarai|surat|jadual|xx[\p{L}\d_ x-]*)(?!\s*(?:folders?|directory|files?)\b)(?:\s+(?:saya|itu|tu|tadi))?(?=\s*(?:$|[.,;!?\n]|\b(?:and|then|please|too|as well|dan|juga)\b))", How)] private static partial Regex OutOfText();
    /// <summary>"Delete 3 and 5 from the list": that may be a list of files that he was shown.</summary>
    [GeneratedRegex(@"\b(?:the|that|this)\s+(?:list|senarai)\s*$", How)] private static partial Regex ShownList();
    [GeneratedRegex(@"\b(?:files?|documents?|pdfs?|photos?|pictures?|folders?|fail|dokumen|gambar|everything|semua)\b", How)] private static partial Regex AnyDeleted();
    [GeneratedRegex(@"\b(?:just|only|right)\s+here\b|\bhere\s+in\s+(?:the|this)\s+chat\b|\bin\s+(?:the|this)\s+chat\b|\b(?:just|only)\s+(?:tell|show)\s+me\b|\b(?:dalam|di)\s+(?:chat|sembang)\s+(?:ini|sahaja)\b|\bcuma beritahu\b", How)] private static partial Regex InTheChat();
    /// <summary>"Put report 1 in the first (copies)" is "Copy report 1 in the first". The small model looked for a folder called "copies".</summary>
    internal static string AsCopy(string order) => PutCopies().Match(order) is { Success: true } m ? "Copy " + (m.Groups["a"].Value + m.Groups["b"].Value).Trim() : order;
    [GeneratedRegex(@"^\s*(?:(?:please|then|and)\s+)*(?:put|place|move|bring|letak(?:kan)?|pindah(?:kan)?)\s+(?<a>[^()]+?)\s*\(\s*(?:as |only |just |make )?(?:cop(?:y|ies)|salinan)\b[^)\n]{0,60}\)\s*(?<b>[.!]?)\s*$", How)] private static partial Regex PutCopies();
    [GeneratedRegex(@"\(\s*(?:as |only |just |make )?(?:cop(?:y|ies)|salinan)\b[^)\n]{0,60}\)|\bleave (?:all )?(?:of )?(?:the )?originals?\b|\bcopies\b[^.!?]{0,30}\bnot\b[^.!?]{0,12}\boriginals?\b|\bcopy\b[^.!?]{0,6}\b(?:do not|don['’]?t|not) move\b|\b(?:the )?originals? (?:must |should |have to |to )?(?:stays?|remains?)\b|\bkeep the originals?\b|\bas (?:a )?cop(?:y|ies)\b|\bsalinan sahaja\b|\(\s*salinan\s*\)", How)] private static partial Regex OnlyCopies();
    [GeneratedRegex(@"\b(?:files?|documents?|notes?|letters?|lists?|reports?|summar(?:y|ies)|tables?|sheets?|workbooks?|emails?|drafts?|texts?|readme|index|fail|dokumen|surat|senarai|nota|laporan|jadual)\b|கோப்பு(?!றை)|கடிதம்", How)] private static partial Regex Papers();
    [GeneratedRegex(@"\b(?:write|draft|note(?: down)?|jot|record|log|compose|tulis\w*|karang\w*|catat\w*)\b|எழுது|எழுதி", How)] private static partial Regex Writing();

    /// <summary>
    /// "Delete report 30, it is a duplicate", "delete the copy on my desktop", "move the backup": there it is a thing, and no wish for a copy. The watcher once asked for a copy first, and the small model made one.
    /// </summary>
    private static bool IsThing(string free, Match m)
    {
        if (!CopyAsThing().IsMatch(m.Value)) return false;
        var before = free[Math.Max(0, m.Index - 70)..m.Index];
        // "Before that copy it to my desktop": what follows is what is to be copied.
        return DoneToIt().IsMatch(before) || ThatOne().IsMatch(before) && !MakesIt().IsMatch(before) && !Object().IsMatch(free[(m.Index + m.Length)..]);
    }
    [GeneratedRegex(@"\b(?:delete|remove|erase|cut|strike|padam\w*|buang\w*|hapus\w*)\s+(?:(?:the|a|any|all|every|first|last|second|third|fourth|two|three|four|five|empty|blank|old|double|that|this|those|these|semua|\d+)\s+)*(?:lines?|rows?|words?|sentences?|paragraphs?|entr(?:y|ies)|columns?|typos?|spaces?|baris|ayat|perkataan|perenggan)\b", How)] private static partial Regex PartOfText();
    [GeneratedRegex(@"\b(?:copy|salin)\s+(?:(?:the|a|all|every|first|last|second|third|two|three|that|this|\d+)\s+)*(?:(?:lines?|rows?|sentences?|paragraphs?|baris|ayat|perenggan)\b|(?:words?|text|amounts?|numbers?|price|address|total|teks|harga|jumlah)\s+(?:of|from|in|out\s+of|dari|daripada|dalam)\b)", How)] private static partial Regex CopyWords();
    [GeneratedRegex(@"\b(?:put|place|letak\w*)\s+(?<what>[^.!?\n]{1,80}?)\s+(?:in|into|in\s+to|onto|at\s+the\s+(?:end|top|bottom)\s+of|ke\s+dalam|dalam|ke)\s+(?:(?:the|my|a|new|this|that|same)\s+)*(?:[^\s,;!?]+\.(?:txt|md|csv|xlsx?|docx?)\b|(?:file|list|sheet|table|senarai|jadual|fail)\b(?!\s+(?:folder|manager)))", How)] private static partial Regex IntoText();
    [GeneratedRegex(@"^\s*(?:(?:and|so|but|ok(?:ay)?|hey|wait|hmm+|eh|then)[\s,]+)*(?:(?:(?:why|when|where|how|what|who|which(?:\s+\p{L}+){0,2})\s+)?(?:did(?:n['’]?t)?|have(?:n['’]?t)?|has(?:n['’]?t)?|had|were|was)\s+(?:you|i|we|it|that|this|they|he|she|anything|something|someone|everything|the\s+\p{L}+)\b(?![^?]*\b(?:if|please|then|now|otherwise)\b)[^?]*\??|(?:kenapa|mengapa|bila|adakah)\s+(?:awak|kamu|anda|kau|ia)\s+(?:(?:telah|sudah|dah|tak|tidak)\s+)?[^?,]*\??)\s*$", How)] private static partial Regex WhatWas();
    [GeneratedRegex(@"^\s*(?:(?:please|ok(?:ay)?|no|now|just|tolong)[\s,]+)*(?:stop|halt|enough|that is enough|stop (?:it|that|now|please)|berhenti|cukup|நிறுத்து)[\s.!]*$", How)] private static partial Regex JustStop();
    [GeneratedRegex(@"^(?:cop(?:y|ies)|duplicate|backup|salinan|sandaran)$", How)] private static partial Regex CopyAsThing();
    private const string Which = @"(?:(?:all|both|the|a|an|any|my|our|his|her|this|that|these|those|of|old|older|oldest|new|newer|newest|last|latest|first|second|third|extra|other|spare|two|three|semua|kedua-dua)\s+)*$";
    [GeneratedRegex(@"\b(?:delete|remove|erase|trash|discard|get rid of|throw away|move|rename|open|read|show(?: me)?|find|look (?:for|at|into)|print|send(?: me)?|give me|download|check|compare|edit|change|is|are|it['’]?s|was|were|padam\w*|buang\w*|hapus\w*|pindah\w*|buka\w*|cari\w*|hantar\w*|ialah|adalah)\s+(?:(?:just|only|probably|maybe|exact|cuma|hanya)\s+)*" + Which, How)] private static partial Regex DoneToIt();
    [GeneratedRegex(@"^\s+(?:it|them|this|that|these|those|the|my|our|all|both|each|every|x)", How)] private static partial Regex Object();
    [GeneratedRegex(@"\b(?:the|this|that|these|those)\s+" + Which, How)] private static partial Regex ThatOne();
    [GeneratedRegex(@"\b(?:make|makes|making|create|take|do|put|save|buat\w*)\s+(?:\p{L}+\s+){0,3}$", How)] private static partial Regex MakesIt();

    /// <summary>The word of doing in an order: "Delete" in "Then delete report 3".</summary>
    public static string Verb(string text)
    {
        var free = Orders.Mask(text);
        var first = Book.Where(b => (b.Kind & (Wish.Change | Wish.Give | Wish.Look)) != 0).Select(b => b.Words.Match(free)).Where(m => m.Success).OrderBy(m => m.Index).FirstOrDefault();
        return first is null ? "" : char.ToUpperInvariant(first.Value[0]) + first.Value[1..];
    }

    /// <summary>What he says must not happen.</summary>
    public static Wish Forbidden(string text)
    {
        var free = Orders.Mask(text);
        var all = Wish.None;
        foreach (var (kind, words) in Book) foreach (Match m in words.Matches(free)) if (Negated(free, m) && !(kind == Wish.Copy && IsThing(free, m))) { all |= kind; break; }
        if (Nothing().IsMatch(free)) all |= Wish.Change;
        return all & Wish.Change;
    }

    /// <summary>"Don't touch anything else" forbids nothing that he asks for. It says what the watcher sees to anyway: only that, and nothing more.</summary>
    public static bool OnlyThat(string text) => Else().IsMatch(text);
    [GeneratedRegex(@"\b(?:else|other|others|the rest|besides|apart from|lain|selain|yang lain)\b|வேறு|மற்ற", How)] private static partial Regex Else();

    /// <summary>Does a text begin with a word of doing or asking?</summary>
    public static bool Starts(string text) => Book.Any(b => b.Words.Match(text) is { Success: true, Index: 0 }) || Asking().IsMatch(text);

    /// <summary>"Don't", "never" or "without" a few words before, in the same part of the sentence. Or "வேண்டாம்" after it.</summary>
    private static bool Negated(string text, Match m)
    {
        var from = Math.Max(0, m.Index - 60);
        var before = text[from..m.Index];
        var cut = before.LastIndexOfAny(['.', '!', '?', ';', ':', '\n']);
        if (cut >= 0) before = before[(cut + 1)..];
        if (No().Matches(before) is { Count: > 0 } no && !But().IsMatch(before[(no[^1].Index + no[^1].Length)..]) && Word().Count(before[(no[^1].Index + no[^1].Length)..]) <= 7) return true;
        var after = text[(m.Index + m.Length)..];
        return NoAfter().IsMatch(after.Length > 24 ? after[..24] : after);
    }

    public static string Say(Wish w) => w switch
    {
        Wish.Delete => "delete", Wish.Move => "move or rename", Wish.Copy => "copy", Wish.Folder => "make a folder", Wish.Write => "write", Wish.Edit => "change the words of", Wish.Open => "open", Wish.Close => "close", Wish.Undo => "undo", Wish.Click => "click or type", Wish.Windows => "change Windows", Wish.Script => "run a script", _ => "do that",
    };
    public static string SayAll(Wish all) => string.Join(", ", Enum.GetValues<Wish>().Where(w => w is not (Wish.None or Wish.Change or Wish.Look or Wish.Give or Wish.Talk) && (all & w) == w).Select(Say));

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:delete|remove|erase|trash|discard|keep (?:only|just)|(?:only|just) keep|bin(?= (?:it|them|the|that|those|all|this))|throw (?:\p{L}+ ){0,3}(?:away|out)|get rid of|(?:others?|rest|everything else|remaining(?: ones)?) (?:can|may|should|must|have to|has to) (?:all )?(?:go(?! (?:to|in|into|on)\b)|be (?:deleted|removed|binned|thrown away))|(?:yang )?lain boleh (?:dibuang|dipadam)|(?<!\b(?:you|we|i|he|she)\s+)(?:can|may)\s+(?:all\s+)?go(?=\s*(?:[.;,!?]|$|(?:except|but|too|as\s+well|apart)\b))|wipe|clear|empty(?= (?:the|my|out))|purge|clean(?: ?up| out)?|padam\w*|buang\w*|hapus\w*|kosongkan|bersihkan)\b|நீக்க|நீக்கு|நீக்கி|அழி|எடுத்துவிடு", How)] private static partial Regex Delete();
    [GeneratedRegex(@"\b(?:move|rename|re-name|put|place|shift|relocate|transfer|sort|organi[sz]e|re-?arrange|arrange|tidy(?: up)?|group|(?<!\b(?:the|my|our|in|from|to|into|an|this|that|inside|dalam|dari|ke)\s+)archive(?!\s+(?:folder|is|has)\b|\s*:)|(?:change|switch) (?:the |its |their )?(?:file ?)?names?|give (?:it|them) (?:a|an|the)? ?(?:new |other |better )?names?|name (?:it|them)|call (?:it|them)|bring|swap|pindah\w*|alih\w*|namakan\w*|(?:tukar|ubah)(?:kan)? nama\w*|susun\w*|kemas(?:kan)?|letak\w*|simpan\w*)\b|நகர்த்த|நகர்த்து|பெயர்? ?மாற்ற|பெயரை மாற்று|ஒழுங்குபடுத்து|போடு|வைக்கவும்|வை\b", How)] private static partial Regex Move();
    [GeneratedRegex(@"\b(?:copy|copies|duplicate|back(?:ing)? ?up|back (?:it|them|the \p{L}+|my \p{L}+) up|backup|clone|replicate|salin\w*|sandar\w*)\b|நகல|பிரதி", How)] private static partial Regex Copy();
    [GeneratedRegex(@"\b(?:make|create|add|new|set up|start|open|need|want|buat\w*|cipta|tambah|sediakan)\b[^.!?\n]{0,30}\b(?:folders?|director(?:y|ies)|sub-?folders?|folder|direktori)\b|கோப்புறை", How)] private static partial Regex Folder();
    [GeneratedRegex(@"\b(?:write|make|create|draft|prepare|generate|compose|note(?: down)?|jot|save|record|export|convert|turn (?:\p{L}+ ){0,4}into|build|produce|compile|merge|combine|log|list (?:\p{L}+ ){0,6}in(?:to)? (?:a|the|an) (?:new )?(?:file|document|word|excel|text)|put (?:\p{L}+ ){0,6}in(?:to)? (?:a|an) (?:new )?(?:\p{L}+ )?(?:file|document|word|excel|sheet|list|note)|in(?:to)? (?:a|an) (?:new )?(?:\p{L}+ )?(?:file|document|sheet|list|note|report|summary)|tulis\w*|buat\w*|karang\w*|sediakan|simpan\w*|catat\w*|jana\w*|cipta\w*|hasilkan|gabung\w*)\b|எழுது|எழுதி|உருவாக்க|உருவாக்கு|சேமி|தயார்|தயாரி", How)] private static partial Regex Write();
    [GeneratedRegex(@"\b(?:edit|change|replace|update|add|append|insert|correct|fix|amend|modify|adjust|set|increase|decrease|raise|lower|mark|(?:cross|strike|scratch|check|tick)\b[^.;\n]{0,90}?\b(?:out|off|through)|tick|strike|take (?:\p{L}+ ){1,4}(?:out|off)|remove|put|write|paste|tampal\w*|fill in|complete|rewrite|swap|tukar\w*|ubah\w*|tambah\w*|betulkan|kemas ?kini\w*|kemaskini\w*|ganti\w*|masukkan|pinda|tanda\w*|padam\w*)\b|மாற்ற|மாற்று|சேர்|திருத்த|திருத்து|புதுப்பி", How)] private static partial Regex Edit();
    [GeneratedRegex(@"\b(?:open|launch|start(?!s?\s+with\b)|run|play|bring up|pull up|load|show (?:\p{L}+ ){0,6}(?:on|at) (?:the|my) (?:pc|screen|computer|monitor)|buka\w*|lancar\w*|jalankan|mainkan|hidupkan)\b|திற|இயக்கு|துவக்கு", How)] private static partial Regex Open();
    [GeneratedRegex(@"\b(?:close|quit|exit|end(?= (?:the|that|this|it|chrome|word|excel|\p{L}+\.exe))|kill|stop|shut|terminate|turn (?:\p{L}+ ){0,4}off|tutup\w*|keluar\w*|hentikan|berhentikan|matikan)\b|மூடு|நிறுத்து|அணை", How)] private static partial Regex Close();
    [GeneratedRegex(@"\b(?:undo|un-?do|revert|restore|reverse|roll ?back|bring (?:\p{L}+ ){0,4}back|put (?:\p{L}+ ){0,4}back|take (?:\p{L}+ ){0,3}back|get (?:\p{L}+ ){0,4}back|cancel|batal\w*|pulih\w*|kembalikan)\b|மீட்ட|மீட்டெடு|திரும்ப|ரத்து", How)] private static partial Regex Undo();
    [GeneratedRegex(@"\b(?:click|double-?click|press|hit|type|enter|tap|push|select|choose|tick|check the box|scroll|fill|submit|send|print|log ?in|sign ?in|klik|tekan\w*|taip\w*|pilih\w*|isi\w*|hantar\w*|cetak\w*)\b|அழுத்து|தட்டச்சு|கிளிக்|அனுப்பு", How)] private static partial Regex Click();
    [GeneratedRegex(@"\b(?:restart|re-?start|reboot|shut ?down|shutdown|power off|install\w*|un-?install\w*|update|upgrade|services?|enable|disable|schedul\w*|start(?!s?\s+with\b)|stop|turn (?:\p{L}+ ){0,4}(?:on|off)|pasang\w*|nyahpasang|mula semula|hidupkan semula|matikan|perkhidmatan)\b|மறுதொடக்க|நிறுவு|அணை", How)] private static partial Regex Windows();
    [GeneratedRegex(@"\b(?:send|download|share|give|transfer|get|hantar\w*|muat turun|kongsi|bagi)\b[^.!?\n]{0,80}\b(?:phone|me|here|download|telefon|saya|sini)\b|\bdownload\b|\bmuat turun\b|பதிவிறக்க|அனுப்பு", How)] private static partial Regex Give();
    [GeneratedRegex(@"\b(?:scripts?|add up|sum up|total up|calculate|count|convert|extract|skrip|kira\w*)\b|கணக்கிடு", How)] private static partial Regex Script();
    [GeneratedRegex(@"\b(?:find|search|look|read|show|tell|list|check|see|compare|calculate|count|sum|summari[sz]e|explain|translate|let me know|report|remind|verify|confirm|describe|review|analy[sz]e|take a (?:picture|photo|screenshot)|screenshot|cari\w*|baca\w*|tunjuk\w*|beritahu|bagitahu|senaraikan|semak\w*|kira\w*|banding\w*|terang\w*|terjemah\w*|ringkas\w*|lihat|tengok)\b|தேடு|படி|காட்டு|சொல்|பார்|பட்டியலிடு|கணக்கிடு|ஒப்பிடு|விளக்கு|மொழிபெயர்", How)] private static partial Regex Look();
    /// <summary>Words of asking that say nothing about what is to be done.</summary>
    [GeneratedRegex(@"\b(?:give|get|recommend|suggest|answer|say|think|help|work out|figure out|ask|notify|inform|handle|sort out|take care of|tanya|maklumkan|tolong|bagi|buat)\b|உதவு|செய்", How)] private static partial Regex Talk();
    [GeneratedRegex(@"^(?:what|when|where|who|which|why|how|is|are|does|do|did|can|could|will|should|apa|bila|siapa|berapa|kenapa|mana|adakah)\b", How)] private static partial Regex Asking();
    [GeneratedRegex(@"\b(?:do not|don['’]?t|dont|never|without|not to|must not|mustn['’]?t|should not|shouldn['’]?t|cannot|can['’]?t|may not|won['’]?t|no need to|instead of|rather than|jangan|tak (?:payah|usah|perlu|boleh)|tidak (?:perlu|boleh)|tanpa)\b", How)] private static partial Regex No();
    /// <summary>"Don't move it but copy it": the second word is wanted again.</summary>
    [GeneratedRegex(@"\b(?:but|just|only|instead|tapi|tetapi|sebaliknya|cuma|hanya|please)\b|,", How)] private static partial Regex But();
    /// <summary>"அழிக்க வேண்டாம்", "அழிக்கக்கூடாது", "அழிக்காதே" and "அழிக்காமல்": in Tamil the no stands behind the deed or at the end of its word.</summary>
    [GeneratedRegex(@"^[\p{L}\p{M}]*(?:ாதே|ாதீர்|ாதீங்|ாமல்)|^\S*\s*(?:\S+\s+)?(?:வேண்டாம்|கூடாது|வேண்டா)")] private static partial Regex NoAfter();
    [GeneratedRegex(@"\b(?:do not|don['’]?t|dont|never|without|jangan|tanpa)\s+(?:\p{L}+\s+){0,3}(?:chang(?:e|ing)|touch(?:ing)?|alter(?:ing)?|modify(?:ing)?|ubah|sentuh|kacau)\s+(?:\p{L}+\s+){0,2}(?:anything|any file|any files|any of|the files?|my files?|apa-apa|fail)\b|\b(?:just|only) (?:look|read|check|tell me)\b|\bread[- ]only\b|(?:எதையும்|எதுவும்|கோப்பையும்|கோப்புகளையும்|கோப்புகளை)\s+(?:மாற்ற|தொட)\S*?\s*(?:ாதே|ாதீர்|ாதீங்|வேண்டாம்|கூடாது)", How)] private static partial Regex Nothing();
    [GeneratedRegex(@"[\p{L}\p{M}\d]+")] private static partial Regex Word();
}
