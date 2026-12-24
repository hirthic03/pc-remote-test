using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>An order to send a mail, read out of his words by code. The AI only writes the text. Who gets it, and whether it goes out, is never its choice.</summary>
/// <param name="To">Addresses that he wrote himself.</param>
/// <param name="Names">People that he named without an address.</param>
/// <param name="ToMe">"Email me the report": to his own address.</param>
/// <param name="Exact">The text word for word, when he gave it so.</param>
/// <param name="Subject">The subject, when he said it.</param>
/// <param name="That">"Send it to …": the text is what stands above in the chat.</param>
/// <param name="Files">What is to go with it, as he said it.</param>
/// <param name="From">A word that says from which of his addresses.</param>
internal sealed partial record MailOrder(IReadOnlyList<string> To, IReadOnlyList<string> Cc, IReadOnlyList<string> Names, bool ToMe, string? Exact, string? Subject, bool That, IReadOnlyList<string> Files, string? From, bool Later)
{
    /// <summary>"In Malay": the language that he wants, whatever language he orders in.</summary>
    public string? Language { get; init; }
    /// <summary>He says how it is to begin or to sound, so code does not begin it for him.</summary>
    public bool OwnWay { get; init; }
    /// <summary>Something that it has to say stands in his files: "with the amount", "how many days he has left".</summary>
    public bool AsksForFacts { get; init; }
    /// <summary>He wants to know something from the other one.</summary>
    public bool WantsToKnow { get; init; }
    public static MailOrder? Of(string message)
    {
        var text = message.Trim();
        var first = FirstLine(text);
        if (!Is(first)) return null;
        var (body, exact) = Literal(text);
        // What is to be written word for word names nobody to whom it goes.
        var free = body;
        var to = new List<string>();
        var cc = new List<string>();
        foreach (Match m in Address().Matches(free))
        {
            var before = free[Math.Max(0, m.Index - 40)..m.Index];
            var list = Copy().IsMatch(before) ? cc : Goes().IsMatch(before) || to.Count + cc.Count > 0 && AndAlso().IsMatch(before) ? to.Count == 0 && cc.Count > 0 && AndAlso().IsMatch(before) ? cc : to : null;
            // "Tell him my new address is x@y.my": that is no addressee.
            if (list is not null && !list.Contains(m.Value, StringComparer.OrdinalIgnoreCase)) list.Add(m.Value);
        }
        // Only one address in the whole order, and nothing says that it is news for somebody: then it goes there.
        if (to.Count == 0 && cc.Count == 0 && Address().Matches(free) is [var only] && !News().IsMatch(free[..only.Index])) to.Add(only.Value);
        var names = to.Count > 0 ? [] : People(first);
        var me = to.Count == 0 && names.Count == 0 && Me().IsMatch(first);
        var files = Attached(body);
        // "Find the lease and email it to Azlan": it is the lease, and nothing that stands above in the chat.
        var fetched = FindAndSend().Match(first);
        if (fetched.Success && files.Count == 0) files = [Article().Replace(fetched.Groups["f"].Value.Trim(' ', '"', '“', '”'), "")];
        // "Write a short email to thank a customer": nobody is named and nothing is to go out. The text belongs into the chat.
        if (to.Count + cc.Count + names.Count == 0 && !me && !Sends().IsMatch(first)) return null;
        var subject = SubjectIs().Match(body) is { Success: true } s ? s.Groups["s"].Value.Trim(' ', '"', '“', '”', '.', ',') : null;
        var from = FromWhich().Match(body) is { Success: true } f ? f.Groups["f"].Value : null;
        return new MailOrder(to, cc, names, me, exact, subject, exact is null && !fetched.Success && ItAbove().IsMatch(first), files, from, SendLater().IsMatch(first) && !HasContent().IsMatch(first))
        {
            Language = InWhich().Match(body) is { Success: true } w ? w.Groups["l"].Value.ToLowerInvariant() switch { "malay" or "melayu" or "bm" or "malaysia" => "Malay", "tamil" => "Tamil", _ => "English" } : null,
            OwnWay = Sounds().IsMatch(body),
            WantsToKnow = ToAsk().IsMatch(body),
            AsksForFacts = Facts_().IsMatch(ToAsk().Replace(body, " ")),
        };
    }

    /// <summary>Does this sentence order a mail to be sent or drafted?</summary>
    public static bool Is(string sentence)
    {
        var s = Quoted().Replace(sentence, m => new string('x', m.Length));
        if (Saves().IsMatch(s) || Reads().IsMatch(s)) return false;
        if (s.Contains('?', StringComparison.Ordinal) && !Kindly().IsMatch(s)) return false;
        return (Orders_().Match(s) is { Success: true } o ? o : ToSomebody(s)) is { } m && !No().IsMatch(s[..m.Index]) && !Asks().IsMatch(s[..m.Index]);
    }

    /// <summary>"Send the newest proposal to Ms Lim and tell her that it is valid until 31 January": no word of a mail, and yet there is no other way to send something to a person from here.</summary>
    private static Match? ToSomebody(string s) => !OtherWay().IsMatch(s) && (ToTitle().Match(s) is { Success: true } a ? a : ToAndTell().Match(s) is { Success: true } b ? b : ToName().Match(s) is { Success: true } c ? c : ToWrite().Match(s) is { Success: true } d ? d : null) is { } m ? m : null;

    /// <summary>In a long message: the mail and what stands before it. "Copy a.txt to my desktop and email Azlan that it is ready": two things. "Email Azlan that it is ready and ask when he comes": one.</summary>
    /// <returns>Before, the mail, and what comes after it as a thing of its own.</returns>
    public static (string Before, string Mail, string After)? Split(string sentence)
    {
        if (!Is(sentence)) return null;
        var s = Quoted().Replace(sentence, m => new string('x', m.Length));
        var order = Orders_().Match(s) is { Success: true } o ? o : ToSomebody(s)!;
        var before = "";
        var from = 0;
        if (Joins().Match(s[..order.Index]) is { Success: true } j && s[..j.Index].Trim().Length > 0) (before, from) = (sentence[..j.Index], j.Index + j.Length);
        var tail = Own().Match(s, order.Index + order.Length);
        return tail.Success ? (before, sentence[from..tail.Index], sentence[(tail.Index + tail.Groups["and"].Length)..]) : (before, sentence[from..], "");
    }

    /// <summary>"Tell him that we come at three." after "Email Azlan.": the next sentence still speaks of the mail.</summary>
    public static bool GoesOn(string sentence) => More().IsMatch(sentence) && !Is(sentence);

    /// <summary>"Send this to azlan@perdana.my:" with the text below it. All of it is one thing, and the text is his.</summary>
    public static bool HoldsText(string message) => Is(FirstLine(message.Trim())) && Literal(message.Trim()).Exact is { Length: > 0 };

    private static string FirstLine(string text)
    {
        var end = text.IndexOf('\n', StringComparison.Ordinal);
        return end < 0 ? text : text[..end];
    }

    /// <returns>The order without the text, and the text word for word, if he gave one.</returns>
    private static (string Order, string? Exact) Literal(string text)
    {
        // The head ends with a colon, and everything below is the mail.
        var line = FirstLine(text);
        var rest = text[line.Length..].Trim();
        // "Email Azlan:" and below it "1. the total 2. when the boat comes" are things that the AI has to say in its own words.
        if (rest.Length > 0 && !Marked().IsMatch(rest) && (line.TrimEnd().EndsWith(':') && !SaysWhat().IsMatch(line) || Greeting().IsMatch(rest)))
            return (line, rest);
        if (Says().Match(text) is { Success: true } m) return (text[..m.Index] + text[(m.Index + m.Length)..], m.Groups["t"].Value.Trim());
        return (text, null);
    }

    /// <summary>"to Azlan and Madam Goh about the window": the names, as he wrote them.</summary>
    private static List<string> People(string first)
    {
        var m = ToWhom().Match(first);
        if (!m.Success) return [];
        var all = new List<string>();
        foreach (var part in And().Split(m.Groups["who"].Value))
        {
            var name = part.Trim(' ', '.', ',', '!', '"', '“', '”');
            if (name.EndsWith("'s", StringComparison.Ordinal) || name.EndsWith("’s", StringComparison.Ordinal)) name = name[..^2];
            // "Our landlord" is somebody, and his paper may say who.
            if (Role().Match(name) is { Success: true } role) name = role.Groups["r"].Value;
            // "to thank him", "to a customer": no one in particular.
            if (name.Length is < 2 or > 60 || NoOne().IsMatch(name) || all.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            all.Add(name);
        }
        return all;
    }

    private static List<string> Attached(string body)
    {
        var all = new List<string>();
        foreach (Match m in With().Matches(body))
        {
            var what = m.Groups["f"].Success ? m.Groups["f"].Value.Trim(' ', '.', ',', '!') : "";
            foreach (var one in AndFiles().Split(what))
            {
                var f = Article().Replace(one.Trim(' ', '"', '“', '”', '.', ','), "");
                if (f.Length > 2 && !Itself().IsMatch(f) && !all.Contains(f, StringComparer.OrdinalIgnoreCase)) all.Add(f);
            }
        }
        // "Send lease.pdf to azlan@perdana.my"
        foreach (var n in Watch.Names(body).Where(Path.HasExtension).Where(n => !n.Contains('@', StringComparison.Ordinal) && !Address().Matches(body).Any(a => a.Value.EndsWith(n, StringComparison.OrdinalIgnoreCase)))) if (!all.Any(a => a.Contains(n, StringComparison.OrdinalIgnoreCase))) all.Add(n);
        return all;
    }

    public static bool IsAddress(string s) => s.Length <= 254 && Whole().IsMatch(s) && !s.Contains("..", StringComparison.Ordinal) && s.Split('@')[0].Length <= 64;
    internal static IEnumerable<string> Addresses(string text) => Address().Matches(text).Select(m => m.Value.TrimEnd('.')).Distinct(StringComparer.OrdinalIgnoreCase);

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Mailto = @"[A-Za-z0-9](?:[A-Za-z0-9._%+'-]*[A-Za-z0-9_%+-])?@(?:[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?\.)+[A-Za-z]{2,24}";
    [GeneratedRegex(@"(?<![\w.@+-])" + Mailto + @"(?![\w@-])", How)] private static partial Regex Address();
    [GeneratedRegex(@"\A" + Mailto + @"\z", How)] private static partial Regex Whole();

    private const string Mail = @"(?:e-?mails?|gmail|mail|e-?mel)";
    /// <summary>The words that order a mail.</summary>
    [GeneratedRegex(@"\b(?:send|write|draft|compose|prepare|shoot|drop|forward|reply|hantar(?:kan)?|tulis(?:kan)?|karang(?:kan)?|balas)\b[^.!?\n]{0,70}?\b" + Mail + @"\b|\b(?:send|forward|share|pass|hantar(?:kan)?|kirim(?:kan)?)\b[^!?\n]{0,120}?" + Mailto + @"|(?<=^\s*|[,;.!:]\s*|\b(?:and|then|please|also|to|you|kindly|now|tolong|sila|dan|kemudian)\s+)(?:e-?mail|mail|e-?mel(?:kan)?)\s+(?!(?:is|was|dari|daripada|ialah|itu|ini|yang|are|were|from|says?|said|address(?:es)?|account|box|server|and|or|about|with|in|on|at|that\s+(?:is|was))\b)\S|மின்னஞ்சல்[^.!?\n]{0,80}(?:அனுப்பு|எழுது)|(?:அனுப்பு|எழுது)[^.!?\n]{0,40}மின்னஞ்சல்", How)] private static partial Regex Orders_();
    [GeneratedRegex(@"\b(?:in|dalam|into)\s+(?:(?:proper|simple|good|formal|polite|bahasa)\s+)*(?<l>malay|melayu|malaysia|bm|tamil|english|inggeris)\b", How)] private static partial Regex InWhich();
    [GeneratedRegex(@"\b(?:start|begin|open|sign|end|close|finish)\w*\s+(?:it\s+)?(?:with|as|by|off)\b|\b(?:greet\w*|sign(?:ed|ature)?|regards|casual\w*|informal\w*|formal\w*|funny|like\s+a\s+buddy|bro|one\s+(?:line|sentence)|santai|salam)\b", How)] private static partial Regex Sounds();
    /// <summary>What the other one is to be asked stands in no file of his: "ask him when he can come".</summary>
    [GeneratedRegex(@"\b(?:ask(?:ing)?|find\s+out|tanya\w*|request\w*)\b(?:\s+(?:him|her|them|dia|mereka|\p{Lu}\p{L}+))?[^.;\n]*", How)] private static partial Regex ToAsk();
    [GeneratedRegex(@"\b(?:how\s+(?:much|many|long|high|big|old)|when|what|which|where|who(?:se|m)?|whether|if\s+the|the\s+(?:\p{L}+\s+){0,2}(?:amounts?|totals?|sum|price|date|day|time|address|number|balance|status|details?|results?|list|figures?|names?|terms|conditions|summary|points|decisions?|changes)|according\s+to|as\s+(?:in|it\s+stands)|based\s+on|out\s+of\s+(?:the|my)|from\s+(?:the|my)\s+(?!office\b)|look\s+up|summar\w+|berapa|bila|apa|mana|siapa|jumlah|tarikh|harga|mengikut|berdasarkan|ringkas\w*)\b|எப்போது|எவ்வளவு|எத்தனை|என்ன", How)] private static partial Regex Facts_();
    private const string SendIt = @"(?<!\p{L})(?:[Ss]end|[Ff]orward|[Hh]antar(?:kan)?|[Kk]irim(?:kan)?)\s+(?!(?:me|myself|saya)\b)(?:[^.!?\n]|\.(?=\w)){2,110}?\s(?:to|kepada)\s+";
    [GeneratedRegex(SendIt + @"(?:Mr|Mrs|Ms|Miss|Encik|En|Puan|Pn|Cik|Tuan|Madam|Mdm|Dr|Dato|Datuk|Datin)\b\.?\s+\p{L}+", How)] private static partial Regex ToTitle();
    [GeneratedRegex(SendIt + @"\p{L}[^.!?\n]{1,60}?\s+(?:and|dan)\s+(?:tell|ask|let|inform|thank|remind|beritahu|tanya|minta)\s+(?:him|her|them|dia|mereka)\b", How)] private static partial Regex ToAndTell();
    /// <summary>A name begins with a large letter, and is no place on the PC and no program.</summary>
    [GeneratedRegex(SendIt + @"(?!(?:Desktop|Documents|Downloads|Pictures|Music|Videos|OneDrive|Dropbox|Google|Drive|USB|Archive|Backup|Trash|Recycle|Bin|Printer|Phone|IPhone|Android|PDF|Excel|Word|English|Malay|Tamil|My|The|This|A|An)\b)\p{Lu}\p{L}+(?:\s+(?:bin|binti|a/l|a/p|\p{Lu}\p{L}+))*(?!\s*(?:folder|drive|directory|\p{L}+\s+folder)\b)(?!\s*[\\/])\b", RegexOptions.CultureInvariant)] private static partial Regex ToName();
    private const string Roles_ = @"(?:landlord|landlady|owner|accountant|auditor|bank|lawyer|solicitor|supplier|client|customer|contractor|boss|manager|secretary|director|tenant|agent|insurance(?:\s+company)?|council|consultant|architect|plumber|electrician|tuan\s+rumah|akauntan|peguam|pembekal|pelanggan|bos|pengurus|majikan|penyewa)";
    [GeneratedRegex(@"^(?:the|our|my)\s+(?<r>" + Roles_ + @")$|^(?<r>tuan\s+rumah|akauntan|peguam|pembekal|pelanggan|bos|pengurus|majikan|penyewa)(?:\s+(?:saya|kami|kita))?$", How)] private static partial Regex Role();
    /// <summary>"Write to our landlord that the window is leaking."</summary>
    [GeneratedRegex(@"\b(?:write|reply|tulis(?:kan)?|balas)\s+(?:to|kepada)\s+(?:(?:the|our|my)\s+" + Roles_ + @"|(?:Mr|Mrs|Ms|Miss|Encik|En|Puan|Pn|Cik|Tuan|Madam|Mdm|Dr|Dato|Datuk|Datin)\b\.?\s+\p{L}+(?:\s+\p{L}+)?|(?-i:\p{Lu}\p{L}+(?:\s+\p{Lu}\p{L}+)?))\s+(?:that|about|and\s+(?:ask|tell|say)|asking|to\s+(?:say|ask|tell)|bahawa|tentang|dan\s+(?:tanya|minta|beritahu))\b", How)] private static partial Regex ToWrite();
    [GeneratedRegex(@"\b(?:whats\s?app|telegram|sms|text\s+message|teams|slack|messenger|signal|instagram|facebook|bluetooth|usb|printer|fax|post|courier)\b", How)] private static partial Regex OtherWay();
    [GeneratedRegex(@"\b(?:send|forward|share|pass|shoot|drop|hantar\w*|kirim\w*|emelkan|e-melkan|reply|balas)\b|அனுப்பு|(?:^|\b(?:and|then|please|also|to|you|now|tolong)\s+)(?:e-?mail|mail)\s", How)] private static partial Regex Sends();
    [GeneratedRegex(@"\b(?:do\s+not|don['’]?t|dont|never|without|jangan|tanpa)\s+(?:\p{L}+\s+){0,2}$", How)] private static partial Regex No();
    /// <summary>"How do I send an email", "did you email him", "when I email Azlan": no order.</summary>
    [GeneratedRegex(@"\b(?:how|why|when|whether|if|did|have|has|was|were|before|after|should|what|which|who|where|bila|bagaimana|kenapa|adakah|remind\s+me|ingatkan\s+saya)\b[^.!:]*$", How)] private static partial Regex Asks();
    [GeneratedRegex(@"\b(?:can|could|would|will)\s+(?:you|u)\b|\bboleh\b|\bplease\b|\btolong\b", How)] private static partial Regex Kindly();
    /// <summary>"Write an email to Maju and save it as mail.txt" is a file.</summary>
    [GeneratedRegex(@"\b(?:save|store|put|keep|simpan\w*)\s+(?:(?:it|this|that|the\s+\p{L}+|ia|dalam)\s+)?(?:as|to|in|into|on|sebagai|di|dalam)\b|\b(?:into|in)\s+(?:a|the)\s+(?:(?:new|text|word)\s+)*(?:file|document)\b|\b(?:write|draft|tulis)\b[^.!?\n]*\bas\s+(?:a|the)\s+(?:(?:new|text|word)\s+)*(?:file|document)\b|\bhere\s+in\s+(?:the|this)\s+chat\b|\b(?:just|only)\s+(?:write|draft)\b", How)] private static partial Regex Saves();
    [GeneratedRegex(@"^\s*(?:(?:please|can\s+you|could\s+you|tolong)\s+)*(?:find|read|open|show|look|search|check|list|print|delete|copy|move|summari[sz]e|translate|cari|baca|buka|tunjuk\w*|padam)\b(?!.{0,160}(?:\b(?:and|then|dan|kemudian)\s+|[,;.]\s+)(?:(?:and|then|also|please|dan)\s+)*(?:send|e-?mail|mail|forward|hantar)\b)", How)] private static partial Regex Reads();
    [GeneratedRegex("""["“][^"”\n]*["”]""")] private static partial Regex Quoted();

    [GeneratedRegex(@"\b(?:to|for|at|e-?mail|mail|kepada|ke|kpd|untuk|pada)\s*:?\s*(?:(?:him|her|them|my|the|his|its|address|\p{L}+)\s+){0,3}[(<""]?\s*$", How)] private static partial Regex Goes();
    [GeneratedRegex(@"\b(?:b?cc|copy\s+to|with\s+(?:a\s+)?copy\s+to|salinan\s+kepada)\s*:?\s*(?:\p{L}+\s+){0,2}$", How)] private static partial Regex Copy();
    [GeneratedRegex(@"(?:,|;|&|\b(?:and|dan|or))\s*(?:(?:to|also|another\s+to|kepada)\s+)*$", How)] private static partial Regex AndAlso();
    [GeneratedRegex(@"\b(?:address\s+is|e-?mail\s+is|is\s+now|new\s+(?:address|e-?mail)|reach\s+(?:me|us)|contact\s+(?:me|us)|(?:write|reply)\s+(?:back\s+)?to\s+(?:me|us)|alamat\s+\p{L}+\s+ialah)\b", How)] private static partial Regex News();
    [GeneratedRegex(@"\b(?:e-?mail|mail|send|forward|hantar(?:kan)?)\s+(?:me|myself|saya)\b|\bto\s+(?:me|myself|my\s+(?:own\s+)?(?:e-?mail|mail|address|inbox))\b|\bkepada\s+saya\b", How)] private static partial Regex Me();
    /// <summary>Who stands behind "email" or "to".</summary>
    [GeneratedRegex(@"(?:\b" + Mail + @"\s+(?:to|for|kepada|untuk)\s+|\b(?:send|forward|write|reply|hantar(?:kan)?|balas)\b[^.!?\n]{0,60}?\s(?:to|kepada)\s+(?!me\b)|(?:^|\b(?:and|then|please|also|to|you|now|tolong|sila|dan)\s+)(?:e-?mail|mail|e-?mel(?:kan)?)\s+(?!to\b|kepada\b)|\b(?:send|write|draft|drop|shoot)\s+(?=(?!me\b|an?\b|the\b|this\b|that\b|it\b)\p{L}+(?:\s+\p{L}+){0,2}\s+(?:an?|the|another)\s+(?:\p{L}+\s+){0,3}" + Mail + @"))(?<who>[^\n]+?)(?=\s*(?:$|[.!?:;]|\b(?:about|that|saying|which|ask|tell|tanya|minta|beritahu|how|what|who|whose|where|why|berapa|apa|siapa|mana|bila|and\s+(?:tell|ask|say|let|thank|attach|include|explain|mention|invite|remind|inform)|asking|telling|thanking|informing|inviting|reminding|regarding|re|with|for|to|on|in|if|when|whether|because|the|a|an|from|by|using|cc|bcc|subject|our|my|your|his|her|tentang|bahawa|mengenai|dengan|untuk|supaya|yang)\b(?<!\b(?:and\s+)?(?:the|my|our)\b(?=\s+\p{L}+\s*(?:$|[.,]))))|\s+(?:an?|the|another)\s+(?:\p{L}+\s+){0,3}" + Mail + ")", How)] private static partial Regex ToWhom();
    [GeneratedRegex(@"\s*(?:,|&|\band\b|\bdan\b)\s*", How)] private static partial Regex And();
    [GeneratedRegex(@"^(?:me|myself|him|her|them|it|this|that|us|a|an|the|to|all|everyone|everybody|someone|somebody|saya|dia|mereka|(?:an?|some|any|every|each|all|the|this|that|seorang)\s.*|(?:thank|ask|tell|say|inform|confirm|remind|invite|congratulate|apologi[sz]e|complain|request|order|cancel|explain|thanks|let|make|get|be|give|check|follow|see|find|reply|book|report)(?:\s.*)?|.*@.*|.*\d{4,}.*)$", How)] private static partial Regex NoOne();

    [GeneratedRegex(@"\b(?:attach(?:ed|ing)?|include|enclos(?:e|ed|ing)|lampirkan|sertakan)\s+(?:is\s+)?(?<f>(?:[^.!?\n]|\.(?=\w))+?)(?=\s*(?:$|[!?\n]|\.(?!\w)|\b(?:to\s+(?:it|the|this)|and\s+(?:tell|ask|say|send|e-?mail|let|thank|write)|saying|telling|asking|as\s+(?:pdf|attachment)|so\s+that|for\s+him|for\s+her)\b))|\bwith\s+(?<f>(?:[^.!?\n]|\.(?=\w)){3,80}?)\s+(?:attached|as\s+(?:an?\s+)?attachments?|in\s+attachment)\b|\b(?:send|forward|e-?mail|share|hantar(?:kan)?)\s+(?:me\s+|(?!the\b|my\b|our\b)\p{L}+\s+)?(?<f>(?:the|my|our)\s+(?!e-?mail|mail\b)(?:[^.!?\n]|\.(?=\w)){3,70}?)(?=\s+(?:to|kepada)\s|\s+(?:by|via|as)\s+(?:an?\s+)?(?:e-?mail|attachment|file|pdf|document)\b|\s*(?:$|[!?\n]|\.(?!\w)))", How)] private static partial Regex With();
    [GeneratedRegex(@"\s*(?:,\s*(?:and\s+)?|\s+(?:and|dan|&)\s+)\s*(?=(?:the|my|our|both|\S+\.\p{L}{2,4}\b))", How)] private static partial Regex AndFiles();
    [GeneratedRegex(@"^(?:(?:the|my|our|a|an|both|also|file|fail)\s+)+", How)] private static partial Regex Article();
    /// <summary>"Send the email", "attach it": that is the mail itself and no file. "The news", "the total" are things to write.</summary>
    [GeneratedRegex(@"^(?:it|this|that|them|these|(?:\p{L}+\s+){0,2}(?:e-?mails?|mails?|messages?|drafts?|texts?|repl(?:y|ies)|answers?|news|greetings?|details?|info(?:rmation)?|link|address|number|total|date|time|price|amount|reminders?|thanks|apolog(?:y|ies)|wishes|regards|signature|name|subject)(?:\s+(?:of|for|about|from|to)\b.*)?)$", How)] private static partial Regex Itself();

    [GeneratedRegex(@"\b(?:with\s+)?(?:the\s+)?(?:subject|title|tajuk|subjek)\s*(?:line\s*)?(?:is|:|=|ialah|should\s+be|of)?\s*(?:[""“](?<s>[^""”\n]{1,200})[""”]|(?<=:\s*)(?<s>[^\n.]{2,120}))", How)] private static partial Regex SubjectIs();
    [GeneratedRegex(@"\b(?:from|using|via|with|daripada|dari|guna)\s+(?:my\s+|the\s+|akaun\s+)?(?<f>[\p{L}\d.@-]{2,60})\s+(?:e-?mail|mail|account|address|akaun|e-?mel)\b", How)] private static partial Regex FromWhich();
    [GeneratedRegex(@"\b(?:send|forward|hantar(?:kan)?|kirim(?:kan)?|e-?mail|mail)\s+(?:it|this|that|them|the\s+(?:draft|text|e-?mail|mail|message|letter|reply|answer)(?:\s+above)?|ini|itu)\s+(?:(?:now|out|off|please)\s+)*(?:to|kepada)\b|^\s*(?:(?:ok(?:ay)?|yes|good|perfect|please|now)[\s,]+)*(?:send|hantar)\s+(?:it|this|that|the\s+(?:e-?mail|mail|draft))\s*(?:now|please)?[\s.!]*$", How)] private static partial Regex ItAbove();
    [GeneratedRegex(@"\b(?:tomorrow|tonight|later|next\s+\p{L}+|(?:on|this)\s+(?:mon|tues|wednes|thurs|fri|satur|sun)day|at\s+\d{1,2}(?::\d{2})?\s*(?:am|pm)?|in\s+\d+\s+(?:minutes|hours|days)|esok|nanti)\s*[.!]?\s*$", How)] private static partial Regex SendLater();
    [GeneratedRegex(@"\b(?:that|about|saying|asking|telling|and|to\s+(?!\S+@)\p{L}+\s+(?:him|her|them)|bahawa|tentang)\b|:", How)] private static partial Regex HasContent();

    [GeneratedRegex(@"\A(?:\(?\d{1,2}[.):]|[a-hA-H][.)]|[-*•–])\s+\S")] private static partial Regex Marked();
    [GeneratedRegex(@"\b(?:find|get|take|open|look\s+for|search\s+for|cari|ambil)\s+(?<f>[^.!?\n]{3,80}?)\s*,?\s+(?:and|then|dan)\s+(?:then\s+)?(?:send|e-?mail|mail|forward|hantar(?:kan)?)\s+(?:it|them|this|that|ia)\b", How)] private static partial Regex FindAndSend();
    [GeneratedRegex(@"\b(?:that\s+says?|saying|which\s+says?|with\s+(?:the\s+|this\s+|exactly\s+(?:this\s+|the\s+)?)?(?:text|words|message|content)|(?:say|write)\s+exactly|exactly(?:\s+(?:this|these\s+words|the\s+following|as\s+follows))?|word\s+for\s+word|the\s+text\s+is|bertulis|berbunyi)\s*:?\s*[""“](?<t>[^""”]+)[""”]", How)] private static partial Regex Says();
    [GeneratedRegex(@"\b(?:about|points?|mention|tell\s+(?:him|her|them)|include|these\s+(?:things|points)|the\s+following|ask|say\s+that|cover|berikut|perkara)\b[^:]*:\s*$", How)] private static partial Regex SaysWhat();
    [GeneratedRegex(@"^\s*(?:hi|hello|hey|dear|good\s+(?:morning|afternoon|evening|day)|salam|assalam\w*|selamat|tuan|puan|encik|kepada|to\s+whom|வணக்கம்|அன்புள்ள)\b[^\n]{0,80}\n", How)] private static partial Regex Greeting();

    [GeneratedRegex(@"(?:\s*,\s*(?:(?:and|then|dan)\s+)*|\s+(?:and|then|dan|kemudian)\s+)(?:(?:then|also|please|juga)\s+)*$", How)] private static partial Regex Joins();
    /// <summary>Behind a mail, only a word that clearly does something on the PC begins a new thing.</summary>
    [GeneratedRegex(@"(?<and>\s*,?\s+(?:and|then|dan|kemudian)\s+(?:(?:then|also|after\s+that|lepas\s+itu)\s+)*)(?=(?:remind\s+me|ingatkan\s+saya|set\s+a\s+reminder|copy|move|rename|delete|remove|create|make\s+a\s+(?:new\s+)?folder|open|restart|install|salin|pindah\w*|padam|buka)\b(?!\s+(?:him|her|them|to\s+(?:him|her|them))\b))", How)] private static partial Regex Own();
    [GeneratedRegex(@"^\s*(?:(?:and|also|then|please|just|dan|juga|tolong)[\s,]+)*(?:(?:tell|ask|say|mention|thank|let|invite|inform|explain|attach|include|add(?!\s+(?:\p{L}+\s+){0,4}to\s+(?:my|the)\s+(?:list|file|notes?|to-?do))|sign|keep\s+it|make\s+it|write\s+it|use|greet|apologi[sz]e|congratulate|b?cc|subject|the\s+subject|attached|beritahu|tanya|sertakan|lampirkan|ucapkan|katakan|minta|maklumkan)\b|(?:in|dalam)\s+(?:english|malay|tamil|bahasa|formal|a\s+(?:buddyly|formal|polite)))", How)] private static partial Regex More();
}
