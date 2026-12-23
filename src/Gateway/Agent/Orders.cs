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
        var parts = new List<(string Text, bool Listed)>();
        var limits = new List<string>();
        // "Tell me:" with a list below it: every line of the list is one thing to tell.
        (int At, string Text, int Below)? head = null;
        string? gone = null;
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
                    if (Means().Matches(sentence) is { Count: > 0 } said && Watch.Instead(before.Text, sentence[(said[^1].Index + said[^1].Length)..]) is { } right) parts.Add((right, before.Listed));
                    // "Delete report 3. I mean the one from May."
                    else if (Means().IsMatch(sentence) && (Wishes.Of(sentence) & Wish.Change) == 0 && Wishes.Verb(before.Text) is { Length: > 0 } verb) parts.Add(($"{verb}: {sentence} {back}", before.Listed));
                    else if ((Wishes.Of(sentence) & ~Wish.Talk) != 0) parts.Add(($"{back} {sentence}", before.Listed));
                    else gone = $"{back} {sentence}";
                    (first, head) = (false, null);
                    continue;
                }
                if (Forbids(sentence)) { limits.Add(sentence); first = false; continue; }
                // "Copies, not the originals." says how, and belongs to what he said before.
                if (parts.Count > 0 && Manner().IsMatch(sentence)) { Attach(parts, sentence); first = false; continue; }
                foreach (var piece in Pieces(sentence))
                {
                    var own = Asks(piece);
                    if (own) parts.Add((piece, block.Listed));
                    else if (block.Listed && first && head is { } h)
                    {
                        // Files that are to go the same way go there together.
                        if ((Wishes.Of(h.Text) & (Wish.Delete | Wish.Move | Wish.Copy)) != 0) Attach(parts, "- " + piece, "\n");
                        else if (h.Below == 0) parts[h.At] = ($"{h.Text} {piece}", true);
                        else parts.Add(($"{h.Text} {piece}", true));
                        head = h with { Below = h.Below + 1 };
                    }
                    else if (block.Listed && first && parts.Count > 0 && parts[^1].Listed) parts.Add((piece, true));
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
        var over = all.Count > Most;
        return new Orders([.. all.Take(Most).Select((t, i) => new Order(i + 1, t))], limits, over, context);
    }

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
    [GeneratedRegex(@"^\s*(?:(?:tolong|sila|kemudian|lepas itu|boleh)\s+)*(?:buat|buatkan|selesaikan)\s+(?:semua\s+)?(?:perkara|tugasan|kerja|benda|yang)?\s*(?:ini|berikut|di bawah)\s*(?:ya|untuk saya|sekarang)?\s*:?\s*$", How)] private static partial Regex DoThese();
    private static string Join(List<(string Text, bool Listed)> parts)
    {
        var context = "";
        // "Do these things for me please:" is a heading above the list and nothing to do. Given to an AI as a wish of its own, it would mean everything and anything.
        if (parts.Count > 1 && !parts[0].Listed && SortThese().Match(parts[0].Text) is { Success: true, Index: > 0 } cut) context = parts[0].Text[..cut.Index].Trim(' ', '.') + ".";
        if (parts.Count > 1) parts.RemoveAll(p => ListHead().IsMatch(p.Text) || p.Text.TrimEnd().EndsWith(':') && (Heading().IsMatch(p.Text.TrimEnd().TrimEnd(':')) || SortThese().IsMatch(p.Text)) && ((Wishes.Of(p.Text) & ~Wish.Talk) == 0 || DoThese().IsMatch(p.Text) || SortThese().Match(p.Text) is { Success: true } m && (Wishes.Of(m.Groups["more"].Value) & ~Wish.Talk) == 0));
        if (parts.Count > 1 && !Asks(parts[0].Text)) { if (!Heading().IsMatch(parts[0].Text.TrimEnd(':', ' ')) && !Polite().IsMatch(parts[0].Text)) context = $"{context} {parts[0].Text}".Trim(); parts.RemoveAt(0); }
        // "Empty the Downloads folder. But first copy the bill to Finance": the second comes first, or the bill is gone.
        for (var i = 1; i < parts.Count; i++) if (Earlier().IsMatch(parts[i].Text)) (parts[i - 1], parts[i]) = (parts[i], parts[i - 1]);
        for (var i = 0; i + 1 < parts.Count; i++)
        {
            var (a, b) = (parts[i], parts[i + 1]);
            if (a.Listed || b.Listed) continue;
            var (first, second) = (Wishes.Of(a.Text), Wishes.Of(b.Text));
            var looks = (first & Wish.Change) == 0;
            var opens = (first & Wish.Change) == Wish.Open;
            // "Look into my bank window and press Pay": it is pressed in that window or not at all.
            if ((first & Wish.Look) != 0 && (first & Wish.Change & ~Wish.Open) == 0 && (second & Wish.Click) != 0 && AgentPrompts.SpeaksOfScreen(a.Text) && Watch.Spoken(b.Text).Count == 0) { parts[i] = (a.Text + " and " + b.Text, false); parts.RemoveAt(i + 1); i--; continue; }
            // He looks something up, and then says what for.
            // "How much did we spend? After that make a file with it": a question and an order are two things, and the answer of the first one is there for the second.
            if (a.Text.TrimEnd().EndsWith('?') && ((second & Wish.Change) != 0 && Then().IsMatch(b.Text) || (second & (Wish.Write | Wish.Edit)) != 0)) continue;
            // "Show me the whole file. Then undo that change": he wants to see it before.
            if (second.HasFlag(Wish.Undo)) continue;
            if ((looks || opens) && (Back().IsMatch(Then().Replace(b.Text, "")) || looks && (second & Wish.Change) == 0 && Tells().IsMatch(b.Text) && !Tells().IsMatch(a.Text)) && !(opens && (second & Wish.Change) != 0)) { parts[i] = (a.Text + " and " + b.Text, false); parts.RemoveAt(i + 1); i--; }
        }
        return context;
    }

    /// <summary>Does it ask for something at all?</summary>
    private static bool Asks(string s) => s.Contains('?', StringComparison.Ordinal) || Wishes.Of(s) != Wish.None || Question().IsMatch(s);

    /// <summary>"Leave all the others alone": only what he named, and nothing more.</summary>
    [GeneratedRegex(@"^(?:(?:and|but|please|just|tapi)\s+)*(?:(?:leave|keep)\s+(?:all\s+)?(?:of\s+)?(?:(?:the|my|any)\s+)?(?:others?|rest|other\s+\p{L}+|everything else|anything else)\s*(?:alone|as\s+(?:they|it)\s+(?:are|is)|untouched|there|where\s+(?:they|it)\s+(?:are|is))?|(?:and\s+)?nothing (?:else|more)|only (?:that|these|those|this)|(?:do not|don['’]?t|dont|never|jangan)\s+(?:touch|change|move|delete|remove|open|copy|rename|sentuh|usik|kacau|padam|ubah|pindah\w*)\s+(?:(?:any|all|of|the|my)\s+)*(?:others?|rest|other\s+(?:files?|ones?|things?|folders?|reports?)|yang lain|fail lain)|(?:and )?only these|biarkan yang lain(?:\s+\p{L}+){0,3}|itu sahaja|itu saja)[.! ]*$", How)] private static partial Regex Rest();
    /// <summary>"Do not touch the Finance folder."</summary>
    [GeneratedRegex(@"\b(?:touch|change|alter|modify|use|anything|sentuh|usik|kacau|ubah|apa-apa)\b", How)] private static partial Regex TouchNot();
    [GeneratedRegex(@"\b(?:do\s+not|don['’]?t|dont|never|please\s+not|jangan)\s+(?:forget|hesitate|fail|be\s+afraid|be\s+shy|lupa|segan)(?:\s+(?:to|and|untuk))?\b", How)] private static partial Regex DoNotForget();
    /// <summary>A whole sentence that says what must not happen: "Don't delete anything."</summary>
    private static bool Forbids(string s) => Rest().IsMatch(s) || Never().IsMatch(Mask(s).TrimStart()) && (Wishes.Forbidden(s) != Wish.None || TouchNot().IsMatch(s)) && (Wishes.Of(s) & Wish.Change) == 0;

    // ------------------------------------------------------------------ dictated text, lists and paragraphs

    private sealed record Block(string Text, bool Listed, bool Fixed);

    private static IEnumerable<Block> Blocks(string text)
    {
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
    /// <summary>Where the dictated text begins in this line, or null.</summary>
    private static int? Dictates(string line)
    {
        var free = Mask(line);
        if (This().Match(free) is { Success: true } t) return free.IndexOf(':', t.Index) is >= 0 and var c ? c + 1 : line.Length;
        foreach (Match m in Colon().Matches(free))
        {
            var before = free[..m.Index];
            // "Do the following:" is a heading, "Write to Mr Tan:" is a dictation.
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
            yield return s[from..(m.Index + 1)].Trim(' ', ';', '\t', '\n');
            from = m.Index + m.Length;
        }
        if (s[from..].Trim() is { Length: > 0 } rest) yield return rest;
    }

    private static List<string> Pieces(string sentence)
    {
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
            if (NamesIt().IsMatch(after)) continue;
            // "What do they charge, and who is cheaper?" is one question.
            if (asks && Question().IsMatch(after)) continue;
            // "The summary and report of May": a word that is a thing as often as a deed counts only when something is done to something.
            if (Either().IsMatch(after) && !Does().IsMatch(after)) continue;
            all.Add(sentence[from..m.Index].Trim(' ', ','));
            from = m.Index + m.Length;
        }
        all.Add(sentence[from..].Trim());
        return [.. all.Where(a => a.Length > 0)];
    }

    /// <summary>After "and" a new order begins only with a word of doing or asking: "and move ...", but not "and the invoices".</summary>
    private static bool StartsWithVerb(string s) => Begin().Match(s) is { Success: true } m && (Wishes.Of(m.Groups["v"].Value) != Wish.None || Wishes.Starts(s[m.Groups["v"].Index..]));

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
    /// <summary>"But first ...", "before that ...": this has to be done before what he said just before.</summary>
    [GeneratedRegex(@"^\s*(?:(?:but|and|oh|well|tapi|tetapi|dan|however)\b[\s,]*)+(?:please\s+)?(?:first(?:\s+of\s+all)?|before\s+(?:that|this|you\s+do(?:\s+(?:that|this|it|so))?|doing\s+(?:that|this|it|so))|beforehand|prior\s+to\s+that|sebelum\s+(?:itu|tu)|dahulu|dulu)\b[\s,]*|^\s*(?:before\s+(?:that|you\s+do(?:\s+(?:that|this|it|so))|doing\s+(?:that|so))|beforehand|prior\s+to\s+that|sebelum\s+(?:itu|tu))\b[\s,]*", How)] private static partial Regex Earlier();
    /// <summary>He changes his mind in the middle of the message.</summary>
    [GeneratedRegex(@"^\s*(?:(?:oh|ah|eh|oops|sorry|hmm+|um+|but|and|well|maaf|alamak|jap)\b[\s,.!-]*)*(?:(?:no|nah|nope|tak|bukan)\b[\s,.!-]*(?:no\b[\s,.!-]*)?(?:wait|sorry|actually|stop|i mean(?:t)?|not that|scratch|hold on|leave (?:it|that)|forget (?:that|it|about)|never ?mind|don['’]?t|do not|instead|rather|better|just)|wait\b[\s,.!-]*(?:no|not|actually|don['’]?t|do not|sorry|better|rather)|hold on|actually\b[\s,.!-]*(?:no|not|don['’]?t|do not|rather|better|forget|leave|make (?:it|that)|just|instead|move|copy|keep|delete|put)|scratch (?:that|it|the last)|strike that|forget (?:that|it|the last|about (?:that|it|the last))|never ?mind|on second thoughts?|changed my mind|i['’]?(?:ve)? ?changed my mind|correction|i mean(?:t)?\b|cancel (?:that|it|the last (?:one|thing|part))|take that back|ignore that|tak jadi|tunggu|silap|bukan yang itu|batalkan (?:itu|yang tadi)|maksud saya)\b", How)] private static partial Regex Correction();
    [GeneratedRegex(@"\b(?:i mean(?:t)?|correction|sorry|not that|maksud saya|silap|bukan)\b", How)] private static partial Regex Means();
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
    [GeneratedRegex(@"^\s*(?:what|when|where|who|whom|whose|which|why|how|is|are|was|were|do|does|did|can|could|will|would|should|has|have|apa\w*|bila\w*|siapa\w*|mana|di ?mana|berapa\w*|kenapa|mengapa|bagaimana|macam mana|ada\w*|boleh\w*)\b|எப்போது|எவ்வளவு|யார்|என்ன|எங்கே|எத்தனை|ஏன்|எப்படி|எது", How)] private static partial Regex Question();
    [GeneratedRegex(@"[\p{L}\p{M}\d]+")] private static partial Regex Words();
    [GeneratedRegex(@"^(?:please\s+|also\s+)*(?:report|list|count|answer|check|copy|copies|backup|note|record|log|move|change|update|print|name|place|set|stop|start|open|mark|sum|review|draft|export|group|archive|play|load|save|call|post|sort|put|run|show|look|help|say|get|give|end|bin|press|click|type|enter|select|choose|send|hit|tap|push|fill|install|services?|scripts?|increase|decrease|raise|lower|complete|correct|fix|lead|order|share|download|transfer|shift|build|produce|compile|convert)\b", How)] private static partial Regex Either();
    /// <summary>What usually stands after a word of doing: "move the ...", "list all ...", "copy offer.docx", "send me".</summary>
    [GeneratedRegex(@"^(?:please\s+|also\s+)*\p{L}+(?:\s+(?:up|out|away|off|down|back|over|together))?\s+(?:the|a|an|it|them|all|my|our|your|his|her|their|this|that|these|those|every|each|me|us|him|how|what|when|where|who|if|whether|which|on|to|into|in|with|any|both|some|only|everything|anything|x{3,}|\d|[A-Z])|^(?:please\s+|also\s+)*(?:move|copy|delete|rename|open|close|send|put|add|remove|archive|print)\s+\p{L}+[^,.;]*\s(?:to|into|from|in|on|onto|there|called|as|with)\b", RegexOptions.CultureInvariant)] private static partial Regex Does();
}
