using System.Text;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <param name="Text">His own words, letter by letter. Nothing is put into other words, so nothing can be lost or added on the way.</param>
public sealed record Order(int N, string Text);

/// <summary>
/// Cuts a message into the single things he wants done. Plain code: the same message is always cut the same way, nothing of it is left out, and no model can forget a part or make one up.
/// What he dictates (the text of a letter, a pasted mail, words in quotes) is never taken for an order.
/// </summary>
/// <param name="All">The things to do, in his order.</param>
/// <param name="Limits">What he said must not happen, such as "don't delete anything". It holds for every part.</param>
/// <param name="Context">What he tells before his first order, such as "I am back from the site. The customer is Tan Brothers." The AI hears it, but it is nothing to do.</param>
public sealed partial record Orders(IReadOnlyList<Order> All, IReadOnlyList<string> Limits, bool TooMany = false, string Context = "")
{
    public const int Most = 40;

    public static Orders Of(string message)
    {
        var text = message.ReplaceLineEndings("\n").Trim();
        // "Send this to azlan@perdana.my:" and the letter below it. Whatever stands in the letter is nothing to do here.
        if (MailOrder.HoldsText(text)) return new Orders([new Order(1, text)], []);
        var parts = new List<(string Text, bool Listed)>();
        var limits = new List<string>();
        // "Tell me:" with a list below it: every line of the list is one thing to tell.
        (int At, string Text, int Below)? head = null;
        // "I need this: a) the price difference b) who is the guarantor": when one line of the list asks for something, they all do.
        var inList = Blocks(text).Any(b => b is { Listed: true, Fixed: false } && Sentences(b.Text).Any(Asks));
        string? gone = null, last = null, thing = null;
        foreach (var block in Blocks(text))
        {
            if (block.Fixed) { Attach(parts, block.Text, "\n"); head = null; continue; }
            if (!block.Listed) head = null;
            var first = true;
            foreach (var sentence in Sentences(block.Text))
            {
                // "Delete the offer. No wait, do not delete it, move it to the Archive instead." What he takes back is not done first and mended afterwards.
                if (parts.Count > 0 && Correction().IsMatch(sentence))
                {
                    var before = parts[^1];
                    parts.RemoveAt(parts.Count - 1);
                    var old = before.Text.Replace("(", "", StringComparison.Ordinal).Replace(")", "", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim();
                    // In brackets it is seen by the AI and by no rule: nothing in there counts as a wish.
                    var back = $"(Taken back: {(old.Length > 250 ? old[..250] : old)})";
                    // "Move the reports 11 to 15 to Q2. Sorry, I meant 12 to 15.": the same order with the right numbers in it.
                    // "No, stop!" stops nothing on the PC. It is said to the AI.
                    var heard = Stops().Replace(sentence, "").Trim();
                    if (Means().Matches(sentence) is { Count: > 0 } said && Watch.Instead(before.Text, sentence[(said[^1].Index + said[^1].Length)..]) is { } right) parts.Add((right, before.Listed));
                    // "Delete report 5, no wait, report 6."
                    else if (heard.Length > 0 && heard.Length < sentence.Length && (Wishes.Of(heard) & Wish.Change) == 0 && !Never().IsMatch(heard) && Watch.Instead(before.Text, heard) is { } other) parts.Add((other, before.Listed));
                    // "Delete report 3. I mean the one from May."
                    else if (Means().IsMatch(sentence) && (Wishes.Of(sentence) & Wish.Change) == 0 && Wishes.Verb(before.Text) is { Length: > 0 } verb) parts.Add(($"{verb}: {sentence} {back}", before.Listed));
                    else if ((Wishes.Of(heard) & ~Wish.Talk) != 0) parts.Add(($"{back} {(Wishes.Of(heard) == Wishes.Of(sentence) ? sentence : heard)}", before.Listed));
                    else (gone, last, thing) = ($"{back} {sentence}", back, PlainOrder.Of(before.Text) is [{ Names: [var only] }] ? only : null);
                    (first, head) = (false, null);
                    continue;
                }
                // "Email Azlan. Tell him that we come at three. Don't mention the price.": all of it is about the mail.
                if (parts.Count > 0 && (Mails(parts[^1].Text) && (MailOrder.GoesOn(sentence) || NotInMail().IsMatch(sentence)))) { Attach(parts, sentence); first = false; continue; }
                if (Forbids(sentence) && ReminderOrder.Split(sentence) is null) { limits.Add(sentence); first = false; continue; }
                // "Copies, not the originals." says how, and belongs to what he said before.
                // "Write a letter to Maju. Save it as maju.docx." is one thing.
                if (parts.Count > 0 && SavesIt().IsMatch(sentence) && (Wishes.Of(parts[^1].Text) & Wish.Write) != 0 && !Watch.Names(parts[^1].Text).Any(Path.HasExtension)) { Attach(parts, sentence); first = false; continue; }
                if (parts.Count > 0 && Manner().IsMatch(sentence)) { Attach(parts, sentence); first = false; continue; }
                // "Clean up:" with a list below it says nothing to do. The list says it.
                if (!block.Listed && TidyHead().IsMatch(sentence)) { first = false; continue; }
                // "Email Azlan:" with a list below it: one mail that says all of it, and not one mail for each line.
                if (block.Listed && head is { } letter && Mails(letter.Text) && (first || !Asks(sentence))) { Attach(parts, "- " + sentence, "\n"); first = false; continue; }
                foreach (var one in Pieces(sentence))
                {
                    var piece = one;
                    // "Delete Expenses 2026.xlsx - no, stop! Copy it to my desktop": what "it" is, stands in what he took back.
                    if (last is { } about) { last = null; if (Watch.Names(piece).Count == 0 && Back().IsMatch(piece)) piece = thing is not null && It().IsMatch(piece) ? It().Replace(piece, $"\"{thing}\"", 1) : $"{about} {piece}"; }
                    // "- all reports from 1 to 15 into a folder "H1"": a thing and a place, and no word of doing. Then it goes there.
                    if (block.Listed && first && ThingToPlace().IsMatch(Mask(piece)) && (Wishes.Of(piece) & (Wish.Change & ~Wish.Folder)) == 0 && !Begin2(piece)) piece = ((head is { } above ? Wishes.Of(above.Text) : Wish.None) & Wish.Copy) != 0 ? "Copy " + piece : "Move " + piece;
                    if (Spares().IsMatch(Mask(piece)) && (Wishes.Of(piece) & Wish.Change) == 0 && sentence.Length > one.Length) { limits.Add(piece); first = false; continue; }
                    var own = Asks(piece);
                    if (own && piece != one && head is { } over_) { parts[over_.At] = ("", false); parts.Add((piece, true)); first = false; continue; }
                    if (own) parts.Add((piece, block.Listed));
                    else if (block.Listed && first && head is { } h)
                    {
                        // Files that are to go the same way go there together.
                        if ((Wishes.Of(h.Text) & (Wish.Delete | Wish.Move | Wish.Copy)) != 0) Attach(parts, "- " + piece, "\n");
                        else if (h.Below == 0) parts[h.At] = ($"{h.Text} {piece}", true);
                        else parts.Add(($"{h.Text} {piece}", true));
                        head = h with { Below = h.Below + 1 };
                    }
                    else if (block.Listed && first && parts.Count > 0 && (parts[^1].Listed || inList && parts[^1].Text.TrimEnd().EndsWith(':'))) parts.Add((piece, true));
                    else Attach(parts, piece);
                    first = false;
                    if (!block.Listed && own && piece.TrimEnd().EndsWith(':')) head = (parts.Count - 1, piece.TrimEnd(), 0);
                }
            }
        }
        var context = Join(parts);
        // Words before the first order, such as "Hi, please do these:", belong to nobody. They are kept with the first one only when they say something.
        var all = parts.Select(p => p.Text.Trim()).Where(p => p.Any(char.IsLetterOrDigit)).ToList();
        if (all.Count == 0) all = [gone ?? text];
        // "Email Azlan: 1. the total 2. when the boat comes. Remind me tomorrow to call." The list belongs to the mail, and the reminder is his own.
        all = [.. all.SelectMany(p => Mails(p) && ThenRemind().Match(p) is { Success: true } cut ? [p[..cut.Index].TrimEnd() + ".", p[(cut.Index + cut.Length)..]] : (string[])[p])];
        var over = all.Count > Most;
        return new Orders([.. all.Take(Most).Select((t, i) => new Order(i + 1, t))], limits, over, context);
    }

    [GeneratedRegex(@"^\s*(?:(?:please|can you|tolong)\s+)*(?:clean|tidy|sort|organi[sz]e|kemaskan|bersihkan)(?:\s+(?:up|out))?\s+(?:my|the)\s+(?<w>[\p{L} ]{3,30}?)[.!:,]*\s*$", How)] private static partial Regex JustTidy();
    [GeneratedRegex(@"\b(?:all|everything|every|each|semua)\b", How)] private static partial Regex All_();
    private static bool Begin2(string piece) => StartsWithVerb(piece) || Question().IsMatch(piece);
    [GeneratedRegex(@"^\s*(?:(?:please|a|some|quick)\s+)*(?:clean(?:ing)?[\s-]?up|tidy(?:ing)?(?:[\s-]up)?|house ?keeping|kemas(?:kan)?|pembersihan)(?:\s+(?:time|list|please|today|for today))?\s*:\s*$", How)] private static partial Regex TidyHead();
    [GeneratedRegex(@"^\s*(?!(?:how|what|is|are|when)\b)[^\n]{3,}?\s(?:into|to|onto|ke(?:\s+dalam)?)\s+(?:(?:a|the|my|another|one)\s+)?(?:new\s+)?(?:folder|desktop|documents|downloads|pictures|music|videos|archive|[""“])", How)] private static partial Regex ThingToPlace();

    [GeneratedRegex(@"(?:[.!?]\s+|\n\s*)(?=(?:(?:then|and|also|please)[\s,]+)*(?:remind\s+me|set\s+a\s+reminder|ingatkan\s+saya)\b)", How)] private static partial Regex ThenRemind();
    private static bool Mails(string part) => Sentences(part).FirstOrDefault() is { } first && MailOrder.Is(first);
    [GeneratedRegex(@"^\s*(?:(?:and|but|please|tapi|dan)[\s,]+)*(?:do\s+not|don['’]?t|dont|never|jangan)\s+(?:mention|tell|say|write|include|promise|name|sign|use|attach|ask|sound|be|sebut|beritahu|tulis|janji)\b", How)] private static partial Regex NotInMail();

    private static void Attach(List<(string Text, bool Listed)> parts, string more, string glue = " ")
    {
        if (parts.Count == 0) parts.Add((more, false));
        else if (!Polite().IsMatch(more) || glue != " ") parts[^1] = (parts[^1].Text + glue + more, parts[^1].Listed);
    }

    // ------------------------------------------------------------------ what belongs together

    /// <summary>"Find the lease and tell me when it ends" is one thing, and so is "find the old drafts and delete them". And a greeting before the first order is none.</summary>
    /// <summary>"Please sort these out one after the other, and only these:" But "Sort these files by date:" is a wish.</summary>
    [GeneratedRegex(@"(?:^|[.!?\n]\s*)(?:(?:please|can you|could you|now|so|then|i (?:need|want) you to|kindly|just|and|help me(?: to)?|let['’]?s)\s+)*(?:do|sort|handle|take care of|work (?:through|on)|go through|complete|finish|get|help(?: me)? with|run through|carry out|tackle|deal with)\s+(?:(?:all|each|every one)\s+)?(?:of\s+)?(?:these|the following|those|this list|my list|the list|them)(?:\s+(?:things|tasks|jobs|items|points|steps|chores|to-?dos?))?(?:\s+(?:out|done|off))?(?<more>(?![^:\n]*\b(?:files?|folders?|photos?|pictures|documents?|docs|pdfs?|invoices|bills|offers|by (?:date|name|size|type)|into|in my|on my)\b)[^.:\n]{0,70}):\s*$", How)] private static partial Regex SortThese();
    /// <summary>"New list:", "Here is my list for today:". But "List the files in Documents:" is a wish.</summary>
    [GeneratedRegex(@"^\s*(?:(?:here(?:['’]s| is)|this is|now|ok(?:ay)?|so|ini)[\s,]+)*(?:(?:a|my|the|this|next|new|other|second|short|long|to-?do|today['’]?s)\s+)*(?:list|senarai(?: baru)?)(?:\s+(?:for|of|untuk)\s+\p{L}+(?:\s+\p{L}+)?)?\s*:\s*$", How)] private static partial Regex ListHead();
    [GeneratedRegex(@"^\s*(?:(?:tolong|sila|kemudian|lepas itu|boleh)\s+)*(?:buat|buatkan|selesaikan)\s+(?:(?:\d+|dua|tiga|empat|lima)\s+(?:perkara|tugasan|kerja|benda)|(?:semua\s+)?(?:perkara|tugasan|kerja|benda|yang)?\s*(?:ini|berikut|di bawah))\s*(?:ya|untuk saya|sekarang)?\s*:?\s*$", How)] private static partial Regex DoThese();
    private static string Join(List<(string Text, bool Listed)> parts)
    {
        var context = "";
        // "Do these things for me please:" is a heading above the list and nothing to do. Given to an AI as a wish of its own, it would mean everything and anything.
        if (parts.Count > 1 && !parts[0].Listed && SortThese().Match(parts[0].Text) is { Success: true, Index: > 0 } cut) context = parts[0].Text[..cut.Index].Trim(' ', '.') + ".";
        if (parts.Count > 1) parts.RemoveAll(p => ListHead().IsMatch(p.Text) || p.Text.TrimEnd().EndsWith(':') && (Heading().IsMatch(p.Text.TrimEnd().TrimEnd(':')) || SortThese().IsMatch(p.Text)) && ((Wishes.Of(p.Text) & ~Wish.Talk) == 0 || DoThese().IsMatch(p.Text) || SortThese().Match(p.Text) is { Success: true } m && (Wishes.Of(m.Groups["more"].Value) & ~Wish.Talk) == 0));
        // A line of his list is never only an introduction: "a) price difference between the two offers".
        if (parts.Count > 1 && !parts[0].Listed && !Asks(parts[0].Text)) { if (!Heading().IsMatch(parts[0].Text.TrimEnd(':', ' ')) && !Polite().IsMatch(parts[0].Text)) context = $"{context} {parts[0].Text}".Trim(); parts.RemoveAt(0); }
        // "Empty the Downloads folder. But first copy the bill to Finance": the second comes first, or the bill is gone.
        for (var i = 1; i < parts.Count; i++)
            if (Earlier().IsMatch(parts[i].Text))
            {
                // "Delete the supplier message, but first save its price": whose price, stands in what now comes after it.
                if (PlainOrder.Of(parts[i - 1].Text) is [{ Names: [var only] }] && only[0] != '\u0001' && Watch.Names(parts[i].Text).Count == 0 && It().IsMatch(parts[i].Text)) parts[i] = (It().Replace(parts[i].Text, $"\"{only}\"", 1), parts[i].Listed);
                else if (Watch.Names(parts[i].Text).Count == 0 && Back().IsMatch(Mask(parts[i].Text)) && parts[i - 1].Text.Length < 250) parts[i] = ($"{parts[i].Text.TrimEnd('.', ' ')} (It is about this: {parts[i - 1].Text.Replace("(", "", StringComparison.Ordinal).Replace(")", "", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim().TrimEnd('.', ',')})", parts[i].Listed);
                (parts[i - 1], parts[i]) = (parts[i], parts[i - 1]);
            }
        for (var i = 1; i < parts.Count; i++)
            if (OnlyNumbers().Match(parts[i].Text) is { Success: true } bare && Watch.ByNumber(parts[i - 1].Text) is [.., var its]) parts[i] = ($"{bare.Groups["a"].Value}{its.Noun} {bare.Groups["b"].Value}", parts[i].Listed);
        // "Clean my desktop, move everything on it to Old": the second says how, and nothing is deleted.
        for (var i = 0; i + 1 < parts.Count; i++)
            if (!parts[i].Listed && !parts[i + 1].Listed && JustTidy().Match(parts[i].Text) is { Success: true } tidy && (Wishes.Of(parts[i + 1].Text) & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder)) != 0 && (Back().IsMatch(parts[i + 1].Text) || All_().IsMatch(parts[i + 1].Text) || parts[i + 1].Text.Contains(tidy.Groups["w"].Value.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                parts[i + 1] = ($"{parts[i + 1].Text.TrimEnd('.', ' ')} (It is about this: {tidy.Groups["w"].Value.Trim()})", false); parts.RemoveAt(i); i--;
            }
        for (var i = 0; i + 1 < parts.Count; i++)
        {
            var (a, b) = (parts[i], parts[i + 1]);
            if (a.Listed || b.Listed) continue;
            var (first, second) = (Wishes.Of(a.Text), Wishes.Of(b.Text));
            var looks = (first & Wish.Change) == 0;
            var opens = (first & Wish.Change) == Wish.Open;
            // "..., make the change in a copy on my desktop" says how the first one is to be done.
            if ((first & (Wish.Edit | Wish.Write | Wish.Delete)) != 0 && SameChange().IsMatch(b.Text)) { parts[i] = (a.Text.TrimEnd(',', ' ') + ", " + b.Text, false); parts.RemoveAt(i + 1); i--; continue; }
            // "Look into my bank window and press Pay": it is pressed in that window or not at all.
            if ((first & Wish.Look) != 0 && (first & Wish.Change & ~Wish.Open) == 0 && (second & Wish.Click) != 0 && AgentPrompts.SpeaksOfScreen(a.Text) && Watch.Spoken(b.Text).Count == 0) { parts[i] = (a.Text + " and " + b.Text, false); parts.RemoveAt(i + 1); i--; continue; }
            // "What meetings do I have next week? Where, and at what time?": the second is nothing without the first.
            if (a.Text.TrimEnd().EndsWith('?') && OnlyAsking().IsMatch(b.Text)) { parts[i] = (a.Text + " " + b.Text, false); parts.RemoveAt(i + 1); i--; continue; }
            // He looks something up, and then says what for.
            // "How much did we spend? After that make a file with it": a question and an order are two things, and the answer of the first one is there for the second.
            if (a.Text.TrimEnd().EndsWith('?') && ((second & Wish.Change) != 0 && Then().IsMatch(b.Text) || (second & (Wish.Write | Wish.Edit)) != 0)) continue;
            // "Show me the whole file. Then undo that change", "show me the file, then rename it": he wants to see it before.
            if (second.HasFlag(Wish.Undo) || Agent.Shows().IsMatch(a.Text)) continue;
            if ((looks || opens) && (Back().IsMatch(Then().Replace(b.Text, "")) || looks && (second & Wish.Change) == 0 && Tells().IsMatch(b.Text) && !Tells().IsMatch(a.Text)) && !(opens && (second & Wish.Change) != 0)) { parts[i] = (a.Text + " and " + b.Text, false); parts.RemoveAt(i + 1); i--; }
        }
        return context;
    }

    /// <summary>Does it ask for something at all?</summary>
    private static bool Asks(string s) => s.Contains('?', StringComparison.Ordinal) || Wishes.Of(s) != Wish.None || Question().IsMatch(s) || MailOrder.Is(s) || ReminderOrder.Split(s) is not null;

    /// <summary>"Leave all the others alone": only what he named, and nothing more.</summary>
    [GeneratedRegex(@"^(?:(?:and|but|please|just|tapi)\s+)*(?:(?:leave|keep)\s+(?:all\s+)?(?:of\s+)?(?:(?:the|my|any)\s+)?(?:others?|rest|other\s+\p{L}+|everything else|anything else)\s*(?:alone|as\s+(?:they|it)\s+(?:are|is)|untouched|there|where\s+(?:they|it)\s+(?:are|is))?|(?:and\s+)?nothing (?:else|more)|only (?:that|these|those|this)|(?:do not|don['’]?t|dont|never|jangan)\s+(?:touch|change|move|delete|remove|open|copy|rename|sentuh|usik|kacau|padam|ubah|pindah\w*)\s+(?:(?:any|all|of|the|my)\s+)*(?:others?|rest|other\s+(?:files?|ones?|things?|folders?|reports?)|yang lain|fail lain)|(?:and )?only these|biarkan yang lain(?:\s+\p{L}+){0,3}|itu sahaja|itu saja)[.! ]*$", How)] private static partial Regex Rest();
    /// <summary>"Do not touch the Finance folder."</summary>
    [GeneratedRegex(@"\b(?:touch|change|alter|modify|use|anything|sentuh|usik|kacau|ubah|apa-apa)\b", How)] private static partial Regex TouchNot();
    [GeneratedRegex(@"\b(?:do\s+not|don['’]?t|dont|never|please\s+not|jangan)\s+(?:forget|hesitate|fail|be\s+afraid|be\s+shy|lupa|segan)(?:\s+(?:to|and|untuk))?\b", How)] private static partial Regex DoNotForget();
    /// <summary>A whole sentence that says what must not happen: "Don't delete anything."</summary>
    private static bool Forbids(string s) => Rest().IsMatch(s) || Never().IsMatch(Mask(s).TrimStart()) && (Wishes.Forbidden(s) != Wish.None || TouchNot().IsMatch(s)) && (Wishes.Of(s) & Wish.Change) == 0;

    // ------------------------------------------------------------------ dictated text, lists and paragraphs

    private sealed record Block(string Text, bool Listed, bool Fixed);

    /// <summary>"1. delete a.txt 2. copy b.txt to desktop 3. ..." in one line is a list as well. Only when the message begins with it: in "add these to my list: 1) call the bank 2) buy milk" it is what he dictates.</summary>
    private static string Unrolled(string text)
    {
        var free = Mask(text);
        var start = 0;
        if (!FirstOfAll().IsMatch(free))
        {
            if (ThingsToDo().Match(free) is not { Success: true } lead || (Wishes.Of(lead.Groups["lead"].Value) & (Wish.Change | Wish.Give)) != 0 && !DoThese().IsMatch(lead.Groups["lead"].Value)) return text;
            start = lead.Groups["lead"].Length;
        }
        var (o, from, n) = (new System.Text.StringBuilder(), 0, 2);
        for (; n < 40; n++)
        {
            if (Regex.Match(free[from..], $@"(?<=[^\S\n])\(?{n}[.)](?=\s+\S)", How, TimeSpan.FromSeconds(1)) is not { Success: true } m) break;
            o.Append(text, from, m.Index).Append('\n'); from += m.Index;
        }
        if (n == 2) return text;
        o.Append(text, from, text.Length - from);
        return start > 0 ? o.Insert(start, '\n').ToString() : o.ToString();
    }
    [GeneratedRegex(@"^\s*(?:(?:please|ok(?:ay)?|hi|hey|hello|so|now|do this|tolong)\b[\s,:]*)*\(?1[.)]\s+\S", How)] private static partial Regex FirstOfAll();
    /// <summary>"Two things: 1) rename a.txt 2) tell me the price", "Tolong buat 3 perkara: 1. cari surat 2. ...".</summary>
    [GeneratedRegex(@"^(?<lead>[^:\n]{0,60}\b(?:things?|tasks?|jobs?|steps?|following|these|this|perkara|tugasan|kerja|benda|tell me|beritahu saya|i need|i want)\b[^:\n]{0,30}:)\s*\(?1[.)]\s+\S", How)] private static partial Regex ThingsToDo();
    /// <summary>"Leave report 5 alone and delete the rest": the first is no order. It says what stays out of all the others.</summary>
    [GeneratedRegex(@"^\s*(?:(?:and|but|please|also|tapi|dan)\s+)*(?:(?:leave|spare)\s+(?!me\b)[^,;:]{2,80}?\s*(?:\b(?:alone|untouched|in\s+peace|in\s+place|as\s+(?:it|they)\s+(?:is|are)|where\s+(?:it|they)\s+(?:is|are))\b[\s.!]*)$|keep\s+(?!(?:me|in\s+mind|only|just|going|an?\b|one\b|track|notes?\b|it\s+(?:short|simple|brief)|(?:the\s+)?(?:answer|text|mail|letter|email|summary)\b)\b)(?:the|my|our|report|file|all)\b[^,;:]{2,80}[.!]?\s*$|biarkan\s+[^,;:]{2,80}$)", How)] private static partial Regex Spares();

    private static IEnumerable<Block> Blocks(string text)
    {
        text = Unrolled(text);
        var lines = text.Split('\n');
        // Numbers without a point are a list only when they really count: 1, 2, 3.
        if (lines.Select(l => BareNumber().Match(l)).Where(m => m.Success).Select(m => int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList() is { Count: >= 2 } counts && counts.SequenceEqual(Enumerable.Range(1, counts.Count)))
            lines = [.. lines.Select(l => BareNumber().Replace(l, m => m.Value + "."))];
        // What was collected of one paragraph or one entry of a list.
        var now = new StringBuilder();
        var (listed, dictated, code) = (false, false, false);
        var numbered = lines.Count(l => Marker().IsMatch(l) && Number().IsMatch(l)) >= 2;
        IEnumerable<Block> Flush()
        {
            if (now.Length > 0) yield return new Block(now.ToString().Trim(), listed, dictated);
            now.Clear();
        }
        for (var at = 0; at < lines.Length; at++)
        {
            var raw = lines[at];
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (!code) { foreach (var b in Flush()) yield return b; (code, dictated) = (true, true); now.Append(line); }
                else { now.Append('\n').Append(line); foreach (var b in Flush()) yield return b; (code, dictated) = (false, false); }
                continue;
            }
            if (code) { now.Append('\n').Append(line); continue; }
            var marker = Marker().Match(line);
            if (dictated)
            {
                // A dictated text ends where he clearly goes on himself: with the next number of his list, or with "then ..." after an empty line.
                var goesOn = marker.Success && numbered && Number().IsMatch(line) && listed || now.ToString().EndsWith("\n\n", StringComparison.Ordinal) && Then().IsMatch(line) && Asks(line);
                if (!goesOn) { now.Append(line).Append('\n'); continue; }
                foreach (var b in Flush()) yield return b;
                (dictated, listed) = (false, false);
            }
            if (line.Trim().Length == 0) { foreach (var b in Flush()) yield return b; listed = false; continue; }
            if (marker.Success) { foreach (var b in Flush()) yield return b; listed = true; line = line[marker.Length..]; }
            else { foreach (var b in Flush()) yield return b; if (raw.Length > 0 && !char.IsWhiteSpace(raw[0])) listed = false; }
            // From here on he dictates: "Write a letter to Mr Tan: Dear Mr Tan, ..." or "Summarise this mail".
            // A text in quotes says itself where it ends, so what comes after it is an order again.
            // "New list:" with orders below it is a heading, whatever word stands before the colon. "Write a list:" is not.
            if (line.EndsWith(':') && (Wishes.Of(line) & (Wish.Change | Wish.Give)) == 0 && !This().IsMatch(Mask(line)) && lines.Skip(at + 1).FirstOrDefault(l => l.Trim().Length > 0) is { } below && Marker().Match(below) is { Success: true } mark && Asks(below[mark.Length..])) { now.Append(line); continue; }
            if (Dictates(line) is { } cut && !(Opened().Match(line[cut..].TrimStart()) is { Success: true }))
            {
                yield return new Block(line[..cut].Trim(), listed, false);
                dictated = true;
                if (line[cut..].Trim() is { Length: > 0 } rest) now.Append(rest).Append('\n');
                continue;
            }
            now.Append(line);
        }
        foreach (var b in Flush()) yield return b;
    }

    [GeneratedRegex("""^(?:"[^"\n]+"|“[^”\n]+”|«[^»\n]+»)(?=[\s.!?,;]|$)""")] private static partial Regex Opened();
    [GeneratedRegex(@"^\s*(?:(?:hi|hey|hello|ok(?:ay)?|pls|plz|please|can you|could you|just|quick(?:ly)?|one|a|my|tolong|sila|boleh)[\s,]+)*(?:check|tell me|let me know|look|answer|question|semak|beritahu(?: saya)?|soalan)(?:\s+(?:up|for me|please|pls|quickly|first|now|dulu))*\s*$", How)] private static partial Regex JustAsks();
    /// <summary>Where the dictated text begins in this line, or null.</summary>
    private static int? Dictates(string line)
    {
        var free = Mask(line);
        if (This().Match(free) is { Success: true } t) return free.IndexOf(':', t.Index) is >= 0 and var c ? c + 1 : line.Length;
        foreach (Match m in Colon().Matches(free))
        {
            var before = free[..m.Index];
            // "Do the following:" is a heading, "Write to Mr Tan:" is a dictation.
            // "Pls check: is the bill overdue? Then move it to Finance." He asks, and he dictates nothing.
            if (JustAsks().IsMatch(before) && (Question().IsMatch(free[(m.Index + 1)..].TrimStart()) || StartsWithVerb(free[(m.Index + 1)..].TrimStart()))) return null;
            if (Heading().IsMatch(before) || SortThese().IsMatch(free[..(m.Index + 1)])) return null;
            if (Texts().IsMatch(before)) return m.Index + 1;
        }
        return null;
    }

    // ------------------------------------------------------------------ sentences and their parts

    /// <summary>The same text with everything in quotes and brackets hidden, letter for letter, so that nothing in there is taken for an order or an end.</summary>
    internal static string Mask(string s)
    {
        var o = s.ToCharArray();
        void Hide(int a, int b) { for (var i = a; i < b; i++) if (o[i] != '\n') o[i] = 'x'; }
        foreach (Match m in Quoted().Matches(s)) Hide(m.Index + 1, m.Index + m.Length - 1);
        foreach (Match m in Named().Matches(new string(o))) Hide(m.Index, m.Index + m.Length);
        // "Do not forget to delete it" says: delete it.
        foreach (Match m in DoNotForget().Matches(new string(o))) for (var i = m.Index; i < m.Index + m.Length; i++) o[i] = ' ';
        return new string(o);
    }

    private static IEnumerable<string> Sentences(string s)
    {
        var (free, from) = (Mask(s), 0);
        foreach (Match m in End().Matches(free))
        {
            if (Short().IsMatch(free[from..(m.Index + 1)])) continue;
            foreach (var part in Minds(s[from..(m.Index + 1)].Trim(' ', ';', '\t', '\n'))) yield return part;
            from = m.Index + m.Length;
        }
        if (s[from..].Trim() is { Length: > 0 } rest) foreach (var part in Minds(rest)) yield return part;
    }

    /// <summary>"Delete the plan - no, stop, do not delete it!": he changes his mind in the middle of a sentence. What he says then stands alone.</summary>
    private static IEnumerable<string> Minds(string sentence)
    {
        var m = InMid().Match(Mask(sentence));
        if (!m.Success || !Correction().IsMatch(sentence[(m.Index + m.Length)..]) || (Wishes.Of(sentence[..m.Index]) & ~Wish.Talk) == 0) return [sentence];
        return [sentence[..m.Index].Trim(), sentence[(m.Index + m.Length)..].Trim()];
    }
    [GeneratedRegex(@"\s*(?:\s[-–—]+\s|[,;…]|\.{2,})\s*(?=(?:(?:oh|ah|eh|oops|sorry|hmm+|alamak|maaf)\b[\s,.!-]*)*(?:(?:no|nah|nope|tak|bukan)\b[\s,.!-]+(?:no\b[\s,.!-]*)?(?:wait|sorry|actually|stop|i mean(?:t)?|not that|scratch|hold on|don['’]?t|do not|leave (?:it|that)|forget (?:that|it)|never ?mind)|wait\b[\s,.!-]+(?:no|not|don['’]?t|do not)\b|scratch that|strike that|i mean(?:t)?\b|actually\b[\s,]+no\b|sorry\b[\s,.!-]+(?:no|not|i mean(?:t)?)\b|maksud saya|tak jadi|silap)\b)", How)] private static partial Regex InMid();

    /// <summary>"Put report 1 in the first, report 2 in the second and report 3 in the third (copies)" are three things. "Copy the letter to Tan and the letter to Lim to my desktop" is one.</summary>
    private static IEnumerable<string> Shared(string piece)
    {
        var free = Mask(piece);
        if (Sharing().Match(free) is not { Success: true } verb) return [piece];
        var end = free.TrimEnd().TrimEnd('.', '!', ' ').Length;
        var tail = Tail().Match(free[..end]) is { Success: true } t ? piece.Substring(t.Index, end - t.Index) : "";
        var (from, until) = (verb.Length, end - tail.Length);
        if (until <= from) return [piece];
        var parts = new List<string>();
        foreach (Match m in AndNext().Matches(free))
        {
            if (m.Index < from || m.Index + m.Length >= until) continue;
            parts.Add(piece[from..m.Index]); from = m.Index + m.Length;
        }
        parts.Add(piece[from..until]);
        return parts.Count < 2 || !parts.All(p => GoesTo().Count(Mask(p)) == 1 && Lands().IsMatch(p)) ? [piece] : parts.Select(p => $"{piece[..verb.Length].Trim()} {p.Trim(' ', ',')}{tail}");
    }
    [GeneratedRegex(@"^\s*(?:(?:please|then|and|also|now|tolong|kemudian)\s+)*(?:put|move|copy|place|save|shift|letak(?:kan)?|pindah(?:kan)?|salin)\s+", How)] private static partial Regex Sharing();
    [GeneratedRegex(@"\s*,\s*(?:and\s+|dan\s+)?|\s+(?:and|dan)\s+", How)] private static partial Regex AndNext();
    [GeneratedRegex(@"\s(?:in|into|to|onto|under|inside|ke|dalam|ke dalam)\s", How)] private static partial Regex GoesTo();
    /// <summary>A place and no person: a known folder, a word like "the second", a name in quotes, a path, or something called a folder.</summary>
    [GeneratedRegex("""\s(?:in|into|to|onto|under|inside|ke|dalam|ke\ dalam)\s+(?:(?:the|my)\s+)?(?:desktop|documents|downloads|pictures|music|videos|first|second|third|fourth|fifth|last|next|other|["“][^"”]+["”]|[^\s]*[/\\][^\s]*|.*\b(?:folder|one)\b)""", How)] private static partial Regex Lands();
    [GeneratedRegex(@"\s*\([^)]*\)$")] private static partial Regex Tail();

    private const string Few = @"\d{1,6}(?:\s*(?:,\s*(?:and\s+)?|\band\b|\bto\b|\bdan\b|\bhingga\b|-|–)\s*\d{1,6})*";
    /// <summary>"Move report 10-15 into Q2 and 16-20 into Q3" are two things.</summary>
    private static IEnumerable<string> Ranges(string piece)
    {
        if (OfRanges().Match(Mask(piece)) is not { Success: true } m) return [piece];
        var before = piece[..m.Groups["l"].Index];
        var all = new List<string> { piece[..m.Groups["more"].Index] };
        foreach (Match next in NextRange().Matches(Mask(piece)[m.Groups["more"].Index..])) all.Add(string.Concat(before, piece.AsSpan(m.Groups["more"].Index + next.Groups["w"].Index, next.Groups["w"].Length)));
        return all;
    }
    [GeneratedRegex($@"^\s*(?:(?:please|then|also)\s+)*(?:move|copy|put|pindahkan|salin)\s+(?:(?:the|all)\s+)*\p{{L}}{{3,}}\s+(?<l>{Few})\s+(?:to|into|in|ke)\s+\S.*?(?<more>(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)(?:the\s+)?{Few}\s+(?:to|into|in|ke)\s+\S.*?)+)$", How)] private static partial Regex OfRanges();
    [GeneratedRegex($@"(?:\s*,\s*(?:and\s+)?|\s+and\s+)(?:the\s+)?(?<w>{Few}\s+(?:to|into|in|ke)\s+\S.*?)(?=(?:\s*,\s*(?:and\s+)?|\s+and\s+)(?:the\s+)?\d|$)", How)] private static partial Regex NextRange();
    /// <summary>"Copy report 1 to 3 and delete 4": the fourth report.</summary>
    [GeneratedRegex($@"^(?<a>\s*(?:(?:and|then|also|please)\s+)*(?:delete|remove|copy|move|open|rename|padam|salin|pindahkan|buka)\s+)(?:(?:numbers?|no\.?)\s+)?(?<b>{Few}(?:\s+(?:to|into|too|as well|from|in|on)\b.*)?[.!]?\s*)$", How)] private static partial Regex OnlyNumbers();

    private static List<string> Pieces(string sentence)
    {
        if (ReminderOrder.Split(sentence) is { } r) return r.Before.Trim().Length > 0 ? [.. Pieces(r.Before), r.Reminder] : [sentence];
        if (MailOrder.Split(sentence) is { } mail) return [.. mail.Before.Trim().Length > 0 ? Pieces(mail.Before) : [], mail.Mail, .. mail.After.Trim().Length > 0 ? Pieces(mail.After) : []];
        var free = Mask(sentence);
        var all = new List<string>();
        // "If the PC is too hot, close Chrome" and "when that is done, tell me" stay whole.
        if (Condition().IsMatch(free)) return [sentence];
        var stop = Said().Match(free) is { Success: true } said ? said.Index : free.Length;
        var from = 0;
        var asks = Question().IsMatch(free) || free.TrimEnd().EndsWith('?');
        foreach (Match m in Joint().Matches(free))
        {
            if (m.Index >= stop) break;
            var before = free[from..m.Index];
            // "Find and replace", "copy and paste": one thing. Something must have been said before the word that joins.
            var after = free[(m.Index + m.Length)..];
            if (Words().Count(before) < 2 || !Asks(before) || !StartsWithVerb(Earlier().Replace(after, ""))) continue;
            // "Copy it to my desktop and call it winner.docx": the name belongs to the copy.
            if (after.TrimStart().StartsWith("paste", StringComparison.OrdinalIgnoreCase)) continue;
            if (NamesIt().IsMatch(after) && (Wishes.Of(sentence[from..m.Index]) & (Wish.Copy | Wish.Move | Wish.Write | Wish.Folder)) != 0) continue;
            // "... which ones I can delete, and why": the last word belongs to it.
            if (Words().Count(after) <= 2 && Question().IsMatch(after)) continue;
            // "A csv with date, what and RM": there "what" is the name of a column. And "tell me where and when it ends" is one thing.
            if (Column().IsMatch(after) || EndsAsking().IsMatch(before)) continue;
            // "How much do I pay if I have an accident and make a claim?": both belong to the if.
            if (asks && OpenIf().IsMatch(before)) continue;
            // "Write a list with each recipe and what it contains": that is a column of the list. A question of its own would be "what does it contain".
            if ((Wishes.Of(sentence[from..m.Index]) & Wish.Write) != 0 && Within().IsMatch(after)) continue;
            // "What do they charge, and who is cheaper?" is one question.
            // But "what is the cheapest offer, and when does the bond expire?" are two: the second is about a thing of its own.
            if (asks && Question().IsMatch(after) && !(OwnThing().Match(after) is { Success: true } its && !Regex.IsMatch(before, $@"\b{Regex.Escape(its.Groups["n"].Value.TrimEnd('s'))}", How, TimeSpan.FromSeconds(1)) && !Back().IsMatch(after))) continue;
            // "The summary and report of May": a word that is a thing as often as a deed counts only when something is done to something.
            if (Either().IsMatch(after) && !Does().IsMatch(after)) continue;
            all.Add(sentence[from..m.Index].Trim(' ', ','));
            from = m.Index + m.Length;
        }
        all.Add(sentence[from..].Trim());
        return [.. all.Where(a => a.Length > 0).SelectMany(Shared).SelectMany(Ranges).Select(Wishes.AsCopy)];
    }

    [GeneratedRegex(@"^\s*(?:(?:and|so|also|dan|மற்றும்)\s+)?(?:(?:where|when|why|who|how|how much|how many|how long|(?:at )?what time|which one|since when|until when|with whom|di mana|bila|kenapa|siapa|berapa|pukul berapa|dengan siapa|எங்கே|எப்போது|ஏன்|யார்|யாருடன்|எவ்வளவு|எத்தனை மணிக்கு|எத்தனை)(?:\s*(?:,|\band\b|\bdan\b|&|\bor\b|மற்றும்))*\s*)+(?:exactly|please)?\s*\?*\s*$", How)] private static partial Regex OnlyAsking();
    [GeneratedRegex(@"^\s*(?:what|when|who|where|how much|how many|how long|how old)\s+(?:is|are|was|were|does|do|did|will|has|have)\s+(?:the|my|our)\s+(?<n>\p{L}{3,})\b", How)] private static partial Regex OwnThing();
    [GeneratedRegex(@"^\s*(?:what|when|who|where|why|which|how much|how many|apa|bila|siapa|berapa|mana)\s*(?:[,;.:)]|$|(?:and|or|dan|atau)\b|&)", How)] private static partial Regex Column();
    [GeneratedRegex(@"\b(?:if|when|once|unless|in\s+case|before|after|kalau|jika|apabila|bila)\s+(?:i|we|you|he|she|they|it|somebody|someone|the|my|our|saya|kita|dia)\b[^,.;?]*$", How)] private static partial Regex OpenIf();
    [GeneratedRegex(@"^\s*(?:also\s+)?(?:(?:what|when|where|why|how(?:\s+(?:much|many|long|old|often))?|which(?:\s+\p{L}+)?|whom?)\s+(?:it|its|they|their|each|every|he|she|we|you|i|this|that|these|those|our|my|the\s+\p{L}+)|who\s+(?:has|have|is|are|must|needs?|pays?|owes?|owns?)|(?:apa|bila|berapa|siapa)\s+(?:ia|mereka|setiap|yang))\b(?!.*\?)", How)] private static partial Regex Within();
    [GeneratedRegex(@"\b(?:what|when|who|where|why|how|how much|how many|apa|bila|siapa|berapa|mana)\s*$", How)] private static partial Regex EndsAsking();

    /// <summary>After "and" a new order begins only with a word of doing or asking: "and move ...", but not "and the invoices".</summary>
    private static bool StartsWithVerb(string s) => !NumberedThing().IsMatch(s) && !Preposition().IsMatch(s) && Begin().Match(s) is { Success: true } m && (Wishes.Of(m.Groups["v"].Value) != Wish.None || Wishes.Starts(s[m.Groups["v"].Index..]));

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\s*(?:\(?\d{1,2}\s?[.):]|\d{1,2}\s?[-–](?=\s)|\d\uFE0F?\u20E3|(?:step|task|item|langkah|tugas)\s+\d{1,2}\s?(?:[.):]|[-–](?=\s))|[a-hA-H][.)]|[-*•–])\s+", How)] private static partial Regex Marker();
    /// <summary>"1 rename a.txt" and, in the next line, "2 copy b.txt".</summary>
    [GeneratedRegex(@"^\s*(?<n>\d{1,2})(?=\s+\p{L})")] private static partial Regex BareNumber();
    [GeneratedRegex(@"^\s*(?:\(?\d{1,2}\s?[.):]|\d{1,2}\s?[-–](?=\s)|\d\uFE0F?\u20E3|(?:step|task|item|langkah|tugas)\s+\d{1,2}\b|[a-hA-H][.)])\s", How)] private static partial Regex Number();
    [GeneratedRegex("""
        "[^"\n]{1,2000}" | “[^”]{1,4000}” | «[^»]{1,4000}» | (?<![\p{L}\d])'[^'\n]{1,300}'(?![\p{L}\d]) | (?<![\p{L}\d])‘[^’\n]{1,300}’(?![\p{L}\d]) | \([^)\n]{1,300}\)
        """, RegexOptions.IgnorePatternWhitespace)] private static partial Regex Quoted();
    /// <summary>File names, addresses and numbers: a point in them ends no sentence.</summary>
    [GeneratedRegex(@"(?:https?://|www\.)\S+|[\p{L}\p{M}\d_~-]+(?:\.[\p{L}\p{M}\d_-]+)+|[A-Za-z]:\\[^\s,;]+")] private static partial Regex Named();
    [GeneratedRegex(@"[.!?](?=\s+\S)|;\s+")] private static partial Regex End();
    [GeneratedRegex(@"(?:^|\s)(?:mr|mrs|ms|dr|prof|no|nos|e\.g|i\.e|etc|sdn|bhd|en|pn|st|jln|tel|approx|vs|tn|hj|inc|ltd|co|\p{L})\.$", How)] private static partial Regex Short();
    [GeneratedRegex("""
        \s*,?\s+(?:and\s+then|then\s+also|and\s+also|and\s+after\s+that|and\s+finally|and\s+lastly|after\s+that|afterwards|then|also|finally|lastly|next|plus|and|&|dan\s+kemudian|dan\s+juga|kemudian|lepas\s+(?:itu|tu)|selepas\s+itu|pastu|lalu|akhir\s+sekali|juga|dan|மற்றும்|பிறகு|பின்னர்|அப்புறம்)\s*,?\s+ | \s*,\s+
        """, How | RegexOptions.IgnorePatternWhitespace)] private static partial Regex Joint();
    [GeneratedRegex(@"^\s*(?:(?:please|kindly|also|then|and|can you|could you|i want you to|i need you to|you|just|quickly|immediately|tolong|sila|juga|terus|தயவுசெய்து)\s+)*(?<v>[\p{L}\p{M}'-]+(?:\s+(?:up|out|away|off|down|rid|me|back|over))?)", How)] private static partial Regex Begin();
    [GeneratedRegex(@"^\s*(?:and\s+|but\s+|tapi\s+|please\s+|also,?\s+)*(?:if|when|whenever|once|unless|before(?!\s+(?:that|this)\b)|after(?!\s+(?:that|this)\b(?!\s+(?:is|was|has|happens)\b))|as soon as|while|until|in case|kalau|jika|bila|apabila|sebelum|selepas(?!\s+(?:itu|ini)\b)|sekiranya)\b", How)] private static partial Regex Condition();
    /// <summary>From here to the end of the sentence somebody else is spoken to.</summary>
    [GeneratedRegex(@"\b(?:saying|that says?|which says?|telling (?:him|her|them|\p{L}+)|asking (?:him|her|them|\p{L}+)|tell (?:him|her|them)|ask (?:him|her|them)|to say|stating|informing|reminding (?:him|her|them|\p{L}+)|with the (?:text|words|message)|so that|bertulis|mengatakan|memberitahu|supaya|minta (?:dia|mereka))\b|என்று", How)] private static partial Regex Said();
    [GeneratedRegex(@"^\s*(?:then\s+|please\s+)*(?:call|name|rename|label|title|save|namakan|tukar nama)\s+(?:it|them|that|this|the\s+(?:copy|copies|new\s+(?:one|file|folder)|file|folder)|ia|nya|fail itu|salinan itu)\b|^\s*namakan\b", How)] private static partial Regex NamesIt();
    [GeneratedRegex(@"^\s*(?:(?:but|and|please|only|just|as|hanya)\s+)*(?:(?:the |a )?cop(?:y|ies)\b[^.!?]{0,30}\b(?:not|instead|rather)\b|cop(?:y|ies) only\b|salinan (?:sahaja|saja)|bukan (?:yang )?asal|not the originals?\b|in (?:that|this) order\b|one (?:by one|after the other|at a time)\b|the originals? (?:stay|stays|must stay|should stay|remain)\b)[^.!?]{0,60}[.! ]*$", How)] private static partial Regex Manner();
    /// <summary>"..., in a new file maju.txt" says where, and begins nothing.</summary>
    [GeneratedRegex(@"^\s*(?:in|into|to|on|onto|at|as|with|from|for|under|inside|of|by|dalam|ke|di|pada|sebagai|dengan|daripada)\b", How)] private static partial Regex Preposition();
    /// <summary>"..., report 2 in the second": a thing with its number, and no wish to report.</summary>
    [GeneratedRegex(@"^\s*(?:the\s+|my\s+)?(?:reports?|drafts?|notes?|records?|orders?|logs?|checks?|lists?|sheets?|copy|copies|review)\s*(?:no\.?\s*|#\s*)?\d", How)] private static partial Regex NumberedThing();
    /// <summary>"But first ...", "before that ...": this has to be done before what he said just before.</summary>
    [GeneratedRegex(@"^\s*(?:(?:but|and|oh|well|tapi|tetapi|dan|however)\b[\s,]*)+(?:please\s+)?(?:first(?:\s+of\s+all)?|before\s+(?:that|this|you\s+do(?:\s+(?:that|this|it|so))?|doing\s+(?:that|this|it|so))|beforehand|prior\s+to\s+that|sebelum\s+(?:itu|tu)|dahulu|dulu)\b[\s,]*|^\s*(?:before\s+(?:that|you\s+do(?:\s+(?:that|this|it|so))|doing\s+(?:that|so))|beforehand|prior\s+to\s+that|sebelum\s+(?:itu|tu))\b[\s,]*", How)] private static partial Regex Earlier();
    [GeneratedRegex(@"^\s*(?:(?:and|then|please|dan|kemudian|tolong)\s+)*(?:save|store|put|simpan(?:kan)?|namakan)\s+(?:(?:it|this|that|them|the\s+(?:letter|text|file|document|summary|list)|ia|surat\s+itu|fail\s+itu)\s+)?(?:as|in|into|to|under|sebagai|dalam|ke|di)\b", How)] private static partial Regex SavesIt();
    [GeneratedRegex(@"^\s*(?:(?:and|but|please|then|do|make)\s+)*(?:(?:make|do)\s+)?(?:(?:the|this|that|these|those|your|all)\s+)*(?:changes?|edits?|it|this|that)\s+(?:only\s+)?(?:in|on|to)\s+(?:a|the|one|another)\s+(?:new\s+)?copy\b", How)] private static partial Regex SameChange();
    [GeneratedRegex(@"(?<=\p{L}\s+)(?:it|that one|that file)\b", How)] private static partial Regex It();
    /// <summary>He changes his mind in the middle of the message.</summary>
    [GeneratedRegex(@"^\s*(?:(?:oh|ah|eh|oops|sorry|hmm+|um+|but|and|well|maaf|alamak|jap)\b[\s,.!-]*)*(?:(?:no|nah|nope|tak|bukan)\b[\s,.!-]*(?:no\b[\s,.!-]*)?(?:wait|sorry|actually|stop|i mean(?:t)?|not that|scratch|hold on|leave (?:it|that)|forget (?:that|it|about)|never ?mind|don['’]?t|do not|instead|rather|better|just)|wait\b[\s,.!-]*(?:no|not|actually|don['’]?t|do not|sorry|better|rather)|hold on|actually\b[\s,.!-]*(?:no|not|don['’]?t|do not|rather|better|forget|leave|make (?:it|that)|just|instead|move|copy|keep|delete|put)|scratch (?:that|it|the last)|strike that|forget (?:that|it|the last|about (?:that|it|the last))|never ?mind|on second thoughts?|changed my mind|i['’]?(?:ve)? ?changed my mind|correction|i mean(?:t)?\b|cancel (?:that|it|the last (?:one|thing|part))|take that back|ignore that|tak jadi|tunggu|silap|bukan yang itu|batalkan (?:itu|yang tadi)|maksud saya)\b", How)] private static partial Regex Correction();
    [GeneratedRegex(@"\b(?:i mean(?:t)?|correction|sorry|not that|maksud saya|silap|bukan)\b", How)] private static partial Regex Means();
    [GeneratedRegex(@"^\W*(?:(?:(?:oh|ah|eh|oops|sorry|hmm+|but|and|well|please|no|nah|nope|actually|alamak|maaf|tak|tunggu)\b(?=\W)|(?:stop|wait|hold on|scratch that|strike that|never ?mind|berhenti)(?=\s*(?:[,.!;–—-]|$)))\W*)+", How)] private static partial Regex Stops();
    [GeneratedRegex(@":(?=\s|$)")] private static partial Regex Colon();
    [GeneratedRegex(@"\b(?:following|these|below|tasks?|things|to-?dos?|list of (?:things|tasks|jobs)|steps?|do|jobs?|berikut|perkara|tugasan|buat ini|need|want)\s*(?:(?:things|tasks|jobs|for me|please|pls|now|today|all|ones|one by one|in order|first|then|ya)\b[\s,]*)*$|^\s*(?:tasks?|to-?dos?|today|now|please|first|ok(?:ay)?|hi|hello|hey|note|tugasan)\s*(?:\p{L}+\s*){0,3}$", How)] private static partial Regex Heading();
    [GeneratedRegex(@"^\s*(?:(?:hi|hello|hey|dear|good (?:morning|afternoon|evening|night)|thanks?(?: you)?|ok(?:ay)?|alright|please|claude|assistant|there|bro|salam|selamat (?:pagi|petang|malam)|terima kasih|வணக்கம்|நன்றி|so|now|well|today|first|firstly|that(?:['’]s| is| will be|['’]ll be)? (?:all|it)|for now|itu (?:sahaja|saja|je)|sekian|அவ்வளவுதான்)\b[\s,.!:]*)+$", How)] private static partial Regex Polite();
    /// <summary>Words that say a text of its own follows.</summary>
    [GeneratedRegex(@"\b(?:write|type|draft|letter|e-?mail|mail|message|text|note|says?|saying|reply|answer (?:him|her|them)|content|contents|words|lines?|add|append|insert|put|file|document|list|named?|called|titled?|heading|summari[sz]e|translate|rewrite|correct|proofread|check|explain|improve|shorten|tulis|taip|surat|mesej|nota|emel|kandungan|senarai|tambah|terjemah\w*|ringkas\w*|betulkan|karang\w*|fail)\b[^:]*$|எழுது|கடித|மொழிபெயர்", How)] private static partial Regex Texts();
    /// <summary>"Summarise this mail" with the mail below it.</summary>
    [GeneratedRegex(@"\b(?:summari[sz]e|translate|rewrite|re-?word|correct|proofread|reply to|respond to|answer|explain|improve|shorten|check|read|analy[sz]e|review|terjemah\w*|ringkas\w*|betulkan|balas|semak)\s+(?:me\s+)?(?:(?:the|to)\s+)?(?:this|these|following|below|ini|berikut)\b(?:\s+(?:e-?mail|mail|text|message|letter|article|note|notes|paragraph|passage|sentence|post|contract|clause|chat|conversation|emel|teks|surat|mesej|perenggan|ayat|following|below|for me|please|to|into|in|english|malay|tamil|chinese|bahasa|melayu|inggeris))*\s*(?::|$|\.$)", How)] private static partial Regex This();
    [GeneratedRegex(@"^\s*(?:and\s+)?(?:then|after that|afterwards|next|finally|lastly|when (?:that|it) is done|when done|once (?:that|it) is done|once done|kemudian|lepas (?:itu|tu)|selepas itu|pastu|akhir sekali|பிறகு|பின்னர்)\b", How)] private static partial Regex Then();
    [GeneratedRegex(@"^(?:(?:and|but|also|so|please|remember,?|important:?|tapi|tetapi|dan|ingat,?)\s+)*(?:do not|don['’]?t|dont|never|no\s+\p{L}+ing|without|make sure (?:not|you (?:do not|don['’]?t|never))|be careful not|you (?:must|may|should|can) ?not|you mustn['’]?t|jangan|tak (?:payah|usah|perlu)|tidak (?:perlu|boleh)|nothing (?:else )?(?:should|may|must|is to))\b|(?:ாதே|ாதீர்கள்|ாதீர்|ாதீங்க|ாதீங்கள்|வேண்டாம்|கூடாது)[.! ]*$", How)] private static partial Regex Never();
    [GeneratedRegex(@"\b(?:it|its|it's|them|they|their|that|those|there|he|she|his|her|this|these|one|ones|each|both|same|nya|itu|tu|ini|mereka|dia|tersebut)\b|nya\b|அது|அதை|அவை|அதன்|இது|இதை", How)] private static partial Regex Back();
    [GeneratedRegex(@"\b(?:tell|show|give|let me know|say|report|send|beritahu|bagitahu|tunjuk\w*|bagi)\b|சொல்|காட்டு", How)] private static partial Regex Tells();
    [GeneratedRegex(@"^\s*(?:(?:ok(?:ay)?|so|hey|hi|hello|well|first(?:ly)?|first of all|also|and|then|now|please|just|btw|eh|ya|yo|second(?:ly)?|third(?:ly)?|finally|lastly|next|quick question)\b[\s,:]*)*(?:what(?:['’]?s)?|when(?:['’]?s)?|where(?:['’]?s)?|who(?:['’]?s)?|whom|whose|which|why|how(?:['’]?s)?|is|are|was|were|do|does|did|can|could|will|would|should|has|have|apa\w*|bila\w*|siapa\w*|mana|di ?mana|berapa\w*|kenapa|mengapa|bagaimana|macam mana|ada\w*|boleh\w*)\b|எப்போது|எவ்வளவு|யார்|என்ன|எங்கே|எத்தனை|ஏன்|எப்படி|எது", How)] private static partial Regex Question();
    [GeneratedRegex(@"[\p{L}\p{M}\d]+")] private static partial Regex Words();
    [GeneratedRegex(@"^(?:please\s+|also\s+)*(?:report|list|count|answer|check|copy|copies|backup|note|record|log|move|change|update|print|name|place|set|stop|start|open|mark|sum|review|draft|export|group|archive|play|load|save|call|post|sort|put|run|show|look|help|say|get|give|end|bin|press|click|type|enter|select|choose|send|hit|tap|push|fill|install|services?|scripts?|increase|decrease|raise|lower|complete|correct|fix|lead|order|share|download|transfer|shift|build|produce|compile|convert)\b", How)] private static partial Regex Either();
    /// <summary>What usually stands after a word of doing: "move the ...", "list all ...", "copy offer.docx", "send me".</summary>
    [GeneratedRegex(@"^(?:please\s+|also\s+)*\p{L}+(?:\s+(?:up|out|away|off|down|back|over|together))?\s+(?:the|a|an|it|them|all|my|our|your|his|her|their|this|that|these|those|every|each|me|us|him|how|what|when|where|who|if|whether|which|on|to|into|in|with|any|both|some|only|everything|anything|x{3,}|\d|[A-Z])|^(?:please\s+|also\s+)*(?:move|copy|delete|rename|open|close|send|put|add|remove|archive|print)\s+\p{L}+[^,.;]*\s(?:to|into|from|in|on|onto|there|called|as|with)\b", RegexOptions.CultureInvariant)] private static partial Regex Does();
}
