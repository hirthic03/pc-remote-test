using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

internal enum Remind { Set, List, Cancel, Change, Again }

/// <summary>An order about reminders, read out of his words by code.</summary>
/// <param name="About">What he wants to be reminded of, in his own words. For cancelling: words that say which one.</param>
/// <param name="At">When. Null when he did not say it.</param>
/// <param name="Two">He named more than one moment, and it is not clear which one is meant.</param>
/// <param name="Event">"When the exam is finished": that is no time.</param>
/// <param name="Number">The number out of the list that he was shown.</param>
internal sealed partial record ReminderOrder(Remind Kind, string About, Moment? At = null, IReadOnlyList<Moment>? Two = null, bool Event = false, int? Number = null, bool All = false)
{
    /// <summary>Null when it is no order about reminders.</summary>
    public static ReminderOrder? Of(string text, DateTime now)
    {
        var said = Any().IsMatch(text) ? When.Digits(text.Trim()) : text.Trim();
        if (Paper().IsMatch(said) || !Any().IsMatch(said)) return null;
        if (Cancels().Match(said) is { Success: true } c)
        {
            var which = Trim(Noise().Replace(c.Groups["a"].Value + " " + c.Groups["b"].Value, " "));
            var number = NumberOf().Match(said) is { Success: true } n ? int.Parse(n.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null;
            return new(Remind.Cancel, number is null ? which : "", Number: number, All: AllOf().IsMatch(said) && which.Length == 0);
        }
        if (Changes().IsMatch(said)) said = ToHour().Replace(said, "at ");
        if (Changes().Match(said) is { Success: true } ch && When.Read(said, now) is { Count: > 0 } times)
        {
            // "Move the 9 o'clock reminder to 10": the last one is where it goes.
            var which = said[ch.Groups["b"].Index..Math.Max(ch.Groups["b"].Index, times[^1].Index)];
            foreach (var t in times.SkipLast(1)) which = which.Replace(said[t.Index..t.End], " ", StringComparison.Ordinal);
            var number = NumberOf().Match(said) is { Success: true } n ? int.Parse(n.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) : (int?)null;
            return new(Remind.Change, number is null ? Trim(Noise().Replace(which, " ")) : "", times[^1], Number: number);
        }
        if (Later().Match(said) is { Success: true } && When.Read(JustSnooze().Replace(said, "in "), now) is { Count: 1 } soon) return new(Remind.Again, "", soon[0]);
        if (Lists().IsMatch(said) && !Sets().IsMatch(said)) return new(Remind.List, "");
        if (Sets().Match(said) is not { Success: true } head || Never().IsMatch(said[..head.Index])) return null;
        // "Remind me what the rent is" asks for something that stands in his files.
        var rest = said[head.Length..];
        if (head.Index > 0) rest = said[..head.Index] + " " + said[(head.Index + head.Length)..];
        if (head.Index == 0 && Knows().IsMatch(rest)) return null;
        return Read(said, head, now);
    }

    /// <summary>"Remind me at 9 to call Azlan and at 5 pm to buy milk": two of them. Anything that cannot be cut cleanly stays one, and then he is asked.</summary>
    public static IReadOnlyList<ReminderOrder> All_(string text, DateTime now)
    {
        if (Any().IsMatch(text)) text = When.Digits(text);
        if (Of(text, now) is not { } one) return [];
        if (one.Kind != Remind.Set || When.Read(text, now).Count < 2) return [one];
        var head = Sets().Match(text.Trim());
        var pieces = And().Split(text.Trim()[(head.Index + head.Length)..]).Where(p => p.Trim().Length > 0).ToList();
        var all = new List<ReminderOrder>();
        DateOnly? day = null;
        foreach (var piece in pieces)
        {
            var said = piece.Trim();
            var times = When.Read(said, now);
            if (times.Count != 1 || all.Count > 0 && !HasDeed().IsMatch(said)) return [one];
            // "Tomorrow at 9 to call Azlan and at 5 pm to buy milk": both are tomorrow.
            if (!times[0].HasDay && day is { } d) { said = d.ToString("d MMMM yyyy ", System.Globalization.CultureInfo.InvariantCulture) + said; times = When.Read(said, now); if (times.Count != 1) return [one]; }
            if (times[0].HasDay && times[0].At is { } at) day = DateOnly.FromDateTime(at);
            if (Of("remind me " + said, now) is not { Two: null, At: not null, About.Length: > 1 } r) return [one];
            all.Add(r);
        }
        return all.Count > 1 ? all : [one];
    }
    [GeneratedRegex(@"\s*(?:[,;]\s*(?:(?:and|dan)\s+)?|\b(?:and|dan)\b)\s*(?=(?:then\s+)?(?:to|at|on|tomorrow|tonight|in|untuk|pukul|esok|remind)\b)", How)] private static partial Regex And();
    [GeneratedRegex(@"\b(?:to|untuk|that|about|remind)\b", How)] private static partial Regex HasDeed();

    /// <summary>"Copy a.txt to my desktop and remind me tomorrow to delete it": what stands behind "remind me" is what he wants to be reminded of, whatever words of doing it holds. So nothing is cut out of it.</summary>
    /// <returns>What stands before it, and the reminder. Null when there is none in it.</returns>
    public static (string Before, string Reminder)? Split(string sentence)
    {
        if (Sets().Match(sentence) is not { Success: true } head || Paper().IsMatch(sentence) || Never().IsMatch(sentence[..head.Index]) || head.Index == 0 && Knows().IsMatch(sentence[head.Length..])) return null;
        var before = sentence[..head.Index];
        // "Tomorrow at 9 remind me to call": the time belongs to it.
        if (Joins().Matches(before) is { Count: > 0 } joins && joins[^1] is var j && Trim(before[..j.Index]).Length > 0) return (before[..j.Index], sentence[(j.Index + j.Length)..]);
        return ("", sentence);
    }
    [GeneratedRegex(@"(?:\s*,\s*(?:(?:and|then|dan)\s+)*|\s+(?:and|then|dan|kemudian|மேலும்)\s+)(?:(?:then|also|juga)\s+)?(?=[^,]*$)", How)] private static partial Regex Joins();

    /// <param name="Days">How long before it (less than nothing) or after it.</param>
    /// <param name="Event">What has a day of its own that stands in one of his files: "the business licence ends".</param>
    internal sealed record Hanging(string Deed, int Days, int Months, string Event);

    /// <summary>"One day before the business licence ends", "two weeks before the tenancy ends to call Madam Goh". Null when nothing hangs on a day like that.</summary>
    /// <param name="timed">He named a time of day. Then only "two days before" and "on the day" count: "at 5 to eat before the pill" has its time already.</param>
    public static Hanging? HangsOn(string about, bool timed)
    {
        if (Before_().Match(about) is not { Success: true } m || m.Groups["loose"].Success && timed) return null;
        var what = m.Groups["what"].Value.Trim(' ', ',', '.', '!', '?');
        var deed = Trim(about[..m.Index]);
        // "... the tenancy ends to call Madam Goh": behind "to" is what he wants to do, unless it belongs to "have to".
        if (deed.Length == 0 && ToDo().Match(what) is { Success: true } to) { deed = Trim(what[(to.Index + to.Length)..]); what = what[..to.Index].Trim(' ', ','); }
        // "Pay the electricity bill one day before it is due": what is due is the bill, and nobody finds an "it" in his files.
        if (It().Match(what) is { Success: true } it && Object_().Match(deed) is { Success: true } thing) what = $"{thing.Groups["o"].Value} {what[it.Length..].TrimStart()}";
        if (what.Length < 4 || m.Groups["when"].Success && !HasDay().IsMatch(what)) return null;
        var n = m.Groups["n"].Value.ToLowerInvariant() switch { "" or "a" or "an" or "one" or "se" => 1, "two" or "dua" => 2, "three" or "tiga" => 3, "four" => 4, "five" => 5, "six" => 6, "seven" => 7, "ten" => 10, "fourteen" => 14, var d => int.TryParse(d, out var k) ? k : 1 };
        var way = m.Groups["after"].Success ? 1 : m.Groups["same"].Success || m.Groups["when"].Success ? 0 : -1;
        var (days, months) = m.Groups["u"].Value.ToLowerInvariant() is { Length: > 0 } u ? u[0] is 'w' || u.StartsWith("min", StringComparison.Ordinal) ? (7 * n, 0) : u[0] is 'm' or 'b' ? (0, n) : (n, 0) : (1, 0);
        return new(deed.Length > 1 ? deed : char.ToUpperInvariant(what[0]) + what[1..], way * days, way * months, what);
    }
    [GeneratedRegex(@"(?:\b(?:on\s+)?(?:(?<n>\d{1,3}|an?|one|two|three|four|five|six|seven|ten|fourteen|dua|tiga|se(?=hari|minggu|bulan))\s*(?<u>days?|weeks?|months?|hari|minggu|bulan)|the\s+(?<u>day|week|month))\s+(?:(?<before>before|ahead\s+of|prior\s+to|sebelum)|(?<after>after|selepas))|\b(?<same>on\s+the\s+(?:same\s+|very\s+)?day(?:\s+(?:that|when|on\s+which|of))?|pada\s+hari)|(?<loose>(?<![\p{L}] )(?:^|\b)(?:(?<before>before|sebelum)|(?<when>when|once|bila|apabila))))\s+(?<what>.{4,160})$", How | RegexOptions.Singleline)] private static partial Regex Before_();
    [GeneratedRegex(@"(?<!\b(?:have|has|had|need|needs|want|wants|going|got|used|from|up|go|goes|fly|drive|travel|move|moves|back|pergi))\s+(?:to|untuk|supaya)\s+(?!(?:the|a|an|our|my|\d)\b)", How)] private static partial Regex ToDo();
    [GeneratedRegex(@"^(?:it|they|this|that|ia|dia)\b", How)] private static partial Regex It();
    /// <summary>What is behind the word of doing: "pay the electricity bill".</summary>
    [GeneratedRegex(@"^\s*(?:to\s+|untuk\s+)?\p{L}+\s+(?:(?:for|off|back|up|in)\s+)?(?<o>\p{L}.{2,80})$", How)] private static partial Regex Object_();
    [GeneratedRegex(@"\b(?:ends?|expires?|is\s+due|are\s+due|due|starts?|begins?|runs?\s+out|is\s+over|takes\s+place|tamat|luput|berakhir|bermula|mula|perlu\s+dibayar)\b", How)] private static partial Regex HasDay();

    /// <summary>His answer to "when shall I remind you?".</summary>
    public static Moment? OnlyWhen(string text, DateTime now) => OnlyWhen_(When.Digits(OnlyWord().IsMatch(text) ? "at " + text.Trim() : text), now);
    [GeneratedRegex(@"^\s*(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:\s+(?:fifteen|thirty|forty[ -]five))?\s*[.!]?\s*$", How)] private static partial Regex OnlyWord();
    private static Moment? OnlyWhen_(string text, DateTime now) => OnlyHour().IsMatch(text) ? When.Read("at " + text.Trim(), now) is [var bare] ? bare : null : When.Read(text, now) is [var one] && Trim((text[..one.Index] + " " + text[one.End..]).Replace("remind me", " ", StringComparison.OrdinalIgnoreCase)).Length <= 12 ? one : null;

    private static ReminderOrder Read(string said, Match head, DateTime now)
    {
        var times = When.Read(said, now);
        // "Remind me tomorrow at 9 to call him about the meeting on 7 January": what stands before "to" is when, and all behind it is his.
        var to = Link().Match(said, head.Index + head.Length);
        Moment? at = null;
        if (times.Count == 1) at = times[0];
        else if (times.Count > 1)
        {
            var before = times.Where(t => t.End <= (to.Success ? to.Index : 0) || t.End <= head.Index).ToList();
            if (before.Count == 1) at = before[0];
            // "Remind me to pay the bill of 5 December tomorrow at 9": the last word is when, if it stands at the very end and the other one is only a day.
            else if (before.Count == 0 && Trim(said[times[^1].End..]).Length == 0 && times[^1] is { Guessed: false } last && times.SkipLast(1).All(t => t.Guessed || t.At is null)) at = last;
            else return new(Remind.Set, "", Two: times);
        }
        var about = said;
        if (at is not null) about = said[..at.Index] + "\u0001" + said[at.End..];
        var h = Sets().Match(about);
        if (h.Success) about = about[..h.Index] + " " + about[(h.Index + h.Length)..];
        about = Trim(about.Replace('\u0001', ' '));
        // "Remind me when the exam is finished"
        var happens = at is null && Happens().IsMatch(about);
        return new(Remind.Set, about, at, Event: happens);
    }

    /// <summary>What is left of his words when the head and the time are out: without "to", "that", "please" and loose commas at its ends.</summary>
    private static string Trim(string s)
    {
        s = Spaces().Replace(s, " ").Trim(' ', ',', ';', ':', '-', '.', '!', '?', '"', '“', '”');
        for (var i = 0; i < 6; i++)
        {
            var next = Tail().Replace(Front().Replace(s, ""), "").Trim(' ', ',', ';', ':', '-', '.', '!', '?');
            if (next == s) break;
            s = next;
        }
        return s;
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(?:remind(?:ers?|ing)?|forget|wake me|alarm|alert me|notify me|ping me|snooze|(?:di|meng)?ingatkan|peringatan)\b|நினைவூட்ட|நினைவு\s*படுத்த|ஞாபகப்\s*படுத்த|நினைவூட்டல்", How)] private static partial Regex Any();
    /// <summary>A reminder that goes to somebody else is a letter or a mail.</summary>
    [GeneratedRegex(@"\b(?:payment\s+reminders?|reminder\s+(?:letters?|e-?mails?|mails?|notes?|texts?|messages?|files?|documents?)|(?:write|draft|send|e-?mail|compose|prepare|print|tulis|hantar)\s+(?:(?:a|an|the|another|second|first|final|polite|buddyly|short|formal|him|her|them|surat|e-?mel|\p{Lu}\p{L}+)\s+){0,5}(?:reminders?|peringatan)|surat\s+peringatan|remind\s+(?!me\b|us\b|myself\b)(?:him|her|them|the\s+\p{L}+|\p{L}+)\b(?!\s+me\b))\b", How)] private static partial Regex Paper();
    [GeneratedRegex(@"(?:\b(?:can|could|will|would)\s+you\s+|\bplease\s+|\btolong\s+|\bboleh\s+|\b(?:i\s+(?:want|need|would\s+like)\s+you\s+to|i['’]?d\s+like\s+you\s+to)\s+)*(?:\b(?:(?:set|create|add|make|put|schedule|give\s+me|i\s+(?:want|need)|set\s+up|new|buat(?:kan)?|tetapkan|letak(?:kan)?|tambah)\s+(?:(?:in|me|a|an|one|another|new|up|the|my|daily|weekly|monthly|yearly|satu)\s+)*(?:reminder|alarm|peringatan)(?:\s+(?:for\s+me|untuk\s+saya))?|remind\s+(?:me|us|myself)(?:\s+again)?|(?:do\s+not|don['’]?t|dont)\s+let\s+me\s+forget|wake\s+me(?:\s+up)?|(?:alert|notify|ping)\s+me|ingatkan\s+(?:saya|aku)(?:\s+(?:semula|lagi))?|jangan\s+(?:biar|bagi)\s+saya\s+lupa)\b|^\s*reminders?\s*:|(?:எனக்கு\s+)?(?:நினைவூட்டு(?:ங்கள்)?|நினைவூட்டவும்|நினைவு\s*படுத்து(?:ங்கள்)?|ஞாபகப்\s*படுத்து(?:ங்கள்)?|நினைவூட்டல்\s+(?:வை|அமை|போடு)\S*))", How)] private static partial Regex Sets();
    [GeneratedRegex(@"(?:\b(?:do\s+not|don['’]?t|dont|never|no\s+need\s+to|jangan|tak\s+payah)\s*)$", How)] private static partial Regex Never();
    [GeneratedRegex(@"^\s*,?\s*(?:again\s+)?(?:what|who|whom|whose|which|how\s+(?:much|many|long|old|do|to|does|did|is|are)|where|why|when\s+(?:is|are|was|were|does|do|did)|of\s+(?:the|my|our)\s+(?:price|name|number|address|total|amount)|apa|siapa|berapa|mana|bila)\b", How)] private static partial Regex Knows();
    [GeneratedRegex(@"^\s*(?:when|once|if|as\s+soon\s+as|before|after|until|apabila|bila|jika|kalau|selepas|sebelum)\b", How)] private static partial Regex Happens();
    [GeneratedRegex(@"\b(?:(?:show|list|see|read|tell|give|check|tunjuk\w*|senarai\w*|lihat|tengok)\b[^.!?\n]{0,40}\b(?:reminders?|peringatan)|(?:what|which|how\s+many|when|any|do\s+i\s+have|have\s+i|are\s+there|apa|apakah|berapa|ada)\b[^.!\n]{0,50}\b(?:reminders?|peringatan|remind\s+me)|^\s*(?:my\s+|all\s+)?reminders?\s*[?.!]*$|(?:my|next|open|saya\s+punya)\s+reminders?\s*\?|peringatan\s+(?:saya|apa))\b|நினைவூட்டல்(?:கள்)?[^.!\n]{0,30}(?:என்ன|காட்டு|எத்தனை|உள்ளன)|(?:என்ன|என்)\s+நினைவூட்டல்", How)] private static partial Regex Lists();
    [GeneratedRegex(@"^\s*(?:(?:please|can\s+you|could\s+you|ok(?:ay)?|now|tolong|sila)[\s,]+)*(?:(?:delete|cancel|remove|clear|stop|erase|drop|forget|turn\s+off|switch\s+off|get\s+rid\s+of|batal(?:kan)?|padam(?:kan)?|buang|hentikan)\s+(?<a>[^.!?\n]*?)\b(?:reminders?|alarms?|peringatan)\b(?<b>[^.!?\n]*)|(?:stop|quit)\s+remind(?:ing)?\s+(?:me|us)\b(?<b>[^.!?\n]*)|(?:do\s+not|don['’]?t|dont|jangan)\s+(?:remind|ingatkan)\s+(?:me|us|saya)\b(?<b>[^.!?\n]*?)(?:\s*(?:any\s?more|any\s+longer|again|lagi))[\s.!]*$)|நினைவூட்டல(?:்களை|ை)\s+(?:எல்லாம்\s+)?(?:நீக்கு|ரத்து)", How)] private static partial Regex Cancels();
    [GeneratedRegex(@"^\s*(?:(?:please|can\s+you|could\s+you|ok(?:ay)?|now|tolong|sila)[\s,]+)*(?:move|change|shift|postpone|push|delay|reschedule|set|bring\s+forward|update|ubah|tukar|pindah(?:kan)?|tangguh(?:kan)?)\s+(?!a\b|an\b|up\b)(?<b>[^.!?\n]*?\b(?:reminders?|alarms?|peringatan)\b[^.!?\n]*)$", How)] private static partial Regex Changes();
    [GeneratedRegex(@"^\s*(?:please\s+)?(?:snooze\b.*|(?:remind\s+me|ingatkan\s+saya)\s+(?:again|semula|(?:about\s+)?(?:it|that)(?:\s+again)?|sekali\s+lagi)\b[^.!?\n]{0,40})[\s.!]*$", How)] private static partial Regex Later();
    [GeneratedRegex(@"\b(?:reminders?|alarms?|peringatan|number|no\.?|#|nombor)\s*(?:number\s*|no\.?\s*|#\s*)?(?<n>\d{1,3})(?!\s*(?:am\b|pm\b|:|o'?clock)|\p{L})", How)] private static partial Regex NumberOf();
    [GeneratedRegex(@"\b(?:all|every|semua)\b|எல்லா", How)] private static partial Regex AllOf();
    [GeneratedRegex(@"\b(?:the|my|all|that|this|those|these|of|for|about|to|on|at|one|ones|which|says?|reminders?|alarms?|number|no|every|me|us|saya|semua|itu|ini|untuk|tentang|last|o['’]?clock|please|itself|from|the\s+one)\b|#|\d{1,3}(?=\s*$)", How)] private static partial Regex Noise();
    [GeneratedRegex(@"\b(?:to|that|about|of|for\s+(?!\d)|untuk|supaya|agar|tentang)\b|:", How)] private static partial Regex Link();
    [GeneratedRegex(@"^(?:எனக்கு(?=\s)|(?:to|that|about|of|for|and|please|also|then|i\s+(?:have|need|must|want)\s+to|i['’]?ve\s+(?:got\s+)?to|untuk|supaya|agar|tentang|bahawa|dan|kemudian|tolong|on|at|in|by|pada)\b|[,:;–-])\s*", How)] private static partial Regex Front();
    [GeneratedRegex(@"(?:\s*(?:\b(?:please|thanks?|thank\s+you|ok(?:ay)?|on|at|by|in|the|and|to|that|ya|terima\s+kasih|pada|untuk|pukul)\b|என்று|என|எனக்கு|வேண்டும்\s+என்று))+$", How)] private static partial Regex Tail();
    [GeneratedRegex(@"\b(?:to|ke)\s+(?=\d{1,2}\s*(?:[.!]?\s*$|[.:]\d{2}))", How)] private static partial Regex ToHour();
    [GeneratedRegex(@"^\s*\d{1,2}(?:[.:]\d{2})?\s*[.!]?\s*$")] private static partial Regex OnlyHour();
    [GeneratedRegex(@"\bsnooze\s+(?:(?:it|that)\s+)?(?:for\s+)?(?=\d|an?\b|half\b)", How)] private static partial Regex JustSnooze();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
