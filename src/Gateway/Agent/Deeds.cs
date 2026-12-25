using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// What was really done for a question, counted by code. After six single deletions and one refusal, the small model once told the owner that his whole folder was deleted.
/// </summary>
/// <param name="Cut">It ran out of steps, so there may be more to do.</param>
/// <param name="Wanted">The question was handed to the tools that change something.</param>
internal sealed partial record Deeds(IReadOnlyList<string> Done, IReadOnlyList<string> Refused, bool Cut, bool Wanted)
{
    /// <summary>Files that he named and that nobody touched, counted by the watcher.</summary>
    public IReadOnlyList<string> Left { get; init; } = [];
    /// <summary>Why the watcher let nothing through, in words for the owner.</summary>
    public IReadOnlyList<string> Stopped { get; init; } = [];
    private string Because => Stopped.Count == 0 ? "" : $" The reason: {Stopped[^1]}";

    /// <summary>His words speak of a deed, whatever tools the question was handed to. The small model once wrote "report-30.txt has been deleted" where it could only look.</summary>
    public bool Asked { get; init; }
    /// <summary>He asked for something to be moved, copied, deleted or closed. When that was not done, he is told, whichever tools the AI had in its hands.</summary>
    public bool Meant { get; init; }
    /// <summary>In the whole chat nothing was ever done. Then "I have moved the file" is untrue, whatever he asked.</summary>
    public bool Never { get; init; }
    private bool Claimed(string answer) => Wanted || Asked || Never && Sentence().Split(answer).Any(s => Boast(s) && Myself().IsMatch(Plain(s)));
    [GeneratedRegex(@"\b(?:I|I['’]ve|saya)\s+(?:have\s+|telah\s+|sudah\s+|dah\s+|just\s+|now\s+|also\s+|successfully\s+)*(?:moved|renamed|deleted|removed|copied|created|saved|written|changed|updated|added|closed|opened|restarted|memindahkan|memadam|menyalin|mencipta|menyimpan|menulis|menukar|menambah|menutup|membuka)\b", How)] private static partial Regex Myself();
    internal static bool Ever(IReadOnlyList<ChatLine> lines) => lines.Any(l => l.Who == "did" && l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && ToolBook.Find(d["tool"]?.GetValue<string>()) is { Level: > 0 } && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false);
    /// <summary>The words that were written into files for this question.</summary>
    public string Written { get; init; } = "";
    /// <summary>"RM 2,459.55 has been written into october.txt", and in the file stands 2589.</summary>
    private string? OtherWords(string answer)
    {
        if (Written.Length == 0 || FactReader.Of(Written).Where(f => f.Amount is > 12).ToList() is not { Count: > 0 } inside) return null;
        foreach (var s in Sentence().Split(answer).Where(s => IntoFile().IsMatch(Plain(s))))
            if (FactReader.Of(s).Where(f => f.Amount is > 12).ToList() is { Count: > 0 } told && !told.Any(t => inside.Any(i => t.StandsIn(i, rounded: true)))) return $"Into the file you wrote \"{PathRules.Cut(Written.ReplaceLineEndings(" "))}\", and your answer says something else. Say what really stands in it.";
        return null;
    }
    [GeneratedRegex(@"\b(?:written|saved|added|put|recorded|noted|ditulis|disimpan|ditambah(?:kan)?|this)\b", How)] private static partial Regex IntoFile();
    public static readonly Deeds None = new([], [], false, false);

    /// <summary>The answer says that something was done, and nothing was.</summary>
    public bool Boasts(string answer) => Done.Count == 0 && Sentence().Split(answer).Any(Boast);

    /// <summary>"I have deleted all of them except the newest", where nothing was deleted at all. "Not" counts only when it stands before the deed: "I have deleted all that are not reports" is a claim as well.</summary>
    private static bool Boast(string sentence) => Plain(sentence) is var s && Claim().Match(s) is { Success: true } m && !Denied().IsMatch(s[..(m.Index + m.Length)]);
    /// <summary>What stands in quotes is a name or the words of a file, such as "Meeting moved", and claims nothing.</summary>
    private static string Plain(string sentence) => Orders.Mask(sentence);

    /// <summary>Said to the AI when it has used up its steps. Every other word to it is no sign that the work is unfinished.</summary>
    public const string Enough = "That is enough. No more actions for this question.";

    private static readonly string[] Aims = ["items", "file", "folder", "item"];
    /// <summary>The same kind of thing was done to the same file or files after all.</summary>
    private static bool Healed(JsonObject refused, JsonObject done)
    {
        var his = On(refused);
        return Kind(refused) == Kind(done) && his.Count > 0 && his.IsSubsetOf(On(done));
    }
    private static string Kind(JsonObject d) => d["tool"]?.GetValue<string>() is { } t ? t is "write_file" or "add_to_file" or "edit_file" ? "words" : t : "";
    private static HashSet<string> On(JsonObject d) => [.. Aims.Select(a => d["call"]?[a]).SelectMany(n => n switch { JsonArray l => l.Select(i => i!.ToString()), null => [], var one => new[] { one.ToString() } }).Select(p => p.TrimEnd('/', '\\').Split('/', '\\')[^1].ToUpperInvariant())];

    /// <summary>The folder that it wanted to make is there already. That is as good as made, and nothing was refused.</summary>
    internal static bool ThereAlready(JsonObject d) => d["tool"]?.GetValue<string>() == "make_folder" && d["result"]?.GetValue<string>().Contains("folder exists already", StringComparison.Ordinal) == true;

    /// <param name="lines">The conversation. Only what came after the newest question counts.</param>
    public static Deeds Of(IReadOnlyList<ChatLine> lines, bool wanted)
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        var (done, refused, cut) = (new List<string>(), new List<(string Text, JsonObject Data)>(), false);
        var good = new List<JsonObject>();
        foreach (var l in lines.Skip(last + 1).Where(l => l.Who == "did" && l.Data is not null))
        {
            if (JsonNode.Parse(l.Data!) is not JsonObject d) continue;
            if (d["call"] is null) { cut |= d["result"]?.GetValue<string>().Contains(Enough, StringComparison.Ordinal) == true; continue; }
            if (ToolBook.Find(d["tool"]?.GetValue<string>()) is not { } tool || tool.Level == 0 && tool.Name != "undo") continue;
            var result = d["result"]?.GetValue<string>() ?? "";
            if (ThereAlready(d)) continue;
            var said = l.Text.Length > 200 ? l.Text[..200] + "…" : l.Text;
            if (result.StartsWith("Not done", StringComparison.Ordinal) || result.StartsWith("It is not known", StringComparison.Ordinal)) refused.Add((said, d)); else { done.Add(said); good.Add(d); }
        }
        // "Write todo.txt anew" was refused, and "add to todo.txt" was done: then nothing is missing.
        var open = refused.Where(r => !good.Any(g => Healed(r.Data, g)))
            // Three vain tries at the same file are one thing that was not done.
            .GroupBy(r => On(r.Data) is { Count: > 0 } on ? $"{Kind(r.Data)} {string.Join('|', on.Order(StringComparer.Ordinal))}" : r.Text, StringComparer.Ordinal).Select(g => g.Last().Text).ToList();
        return new Deeds(done, open, cut && done.Count + open.Count > 0, wanted);
    }

    private bool Partly => Refused.Count > 0 || Cut || Left.Count > 0;

    /// <summary>Said to the model before it answers.</summary>
    public string Hint => !Wanted && Done.Count + Refused.Count == 0 ? "" : Done.Count == 0 ? $" Nothing was changed on the PC for this message{(Refused.Count > 0 ? ": " + string.Join("; ", Refused.Take(4)) : "")}. Say so.{Because}"
        : $" This is all that was done: {string.Join("; ", Done.Take(12))}.{(Refused.Count > 0 ? $" This was not done: {string.Join("; ", Refused.Take(4))}." : "")}{(Cut ? " There were too many steps, so the work is not finished. Say that it is not finished." : "")}{(Left.Count > 0 ? $" Still not done: {string.Join(", ", Left.Take(12))}. Say so." : "")}";

    /// <summary>
    /// "The item has been crossed off your list." Nobody had thought of that word, and nothing was done. So it does not depend on words: he asked for a change, there was none, and the answer has to say no, ask him something, or say that it is so already.
    /// </summary>
    private bool Unsaid(string answer) => Asked && Wanted && Done.Count == 0 && !Denied().IsMatch(Plain(answer)) && !Already().IsMatch(answer) && !answer.Contains('?', StringComparison.Ordinal);
    [GeneratedRegex(@"\b(?:already|sudah|dah|telah\s+sedia)\b|ஏற்கனவே|\?", How)] private static partial Regex Already();

    /// <summary>What an answer claims too much, said to the model. Null when it fits.</summary>
    public string? Fault(string answer) => OtherWords(answer) ?? Fault_(answer);
    private string? Fault_(string answer) => Boasts(answer) && Claimed(answer) ? $"Nothing was changed on the PC, and your answer says that something was. Say that it was not done, and why.{Because}"
        : Unsaid(answer) ? $"Nothing was changed on the PC for this message, and your answer does not say so. Say plainly that it was not done, and why.{Because}"
        : Claims(answer) is not { } much ? null
        : Wanted && False(answer) is { } lie ? $"Your answer says that something was {lie}. That is not true.{Hint}"
        : much && Done.Count > 0 && Partly ? $"Your answer says that everything was done. That is not true.{Hint}" : null;

    /// <summary>The answer without the sentences that say something was done which was not. The small model was told so and wrote it once more: "I have deleted them all. Nothing was changed."</summary>
    public string Honest(string answer)
    {
        // That nothing was changed stands below it in any case, so it is not said twice.
        if (Unsaid(answer)) return Refused.Any(r => r.Contains("you said no", StringComparison.OrdinalIgnoreCase)) ? "You said no, so that was not done." : "That was not done.";
        if (Done.Count == 0 ? !Boasts(answer) || !Claimed(answer) : !Wanted || False(answer) is null) return answer;
        bool Lie(string s) => Done.Count == 0 ? Boast(s) : False(s) is not null;
        var kept = string.Join('\n', answer.Split('\n').Select(l => string.Join(' ', Sentence().Split(l).Where(s => !Lie(s))))).Trim();
        return kept.Any(char.IsLetter) ? kept : Done.Count == 0 ? "That was not done." : $"This is all that was done: {string.Join("; ", Done.Take(8))}.";
    }

    /// <summary>A kind of deed that the answer claims and that nobody did, such as "deleted" when only something was copied.</summary>
    public string? False(string answer)
    {
        if (Done.Count == 0) return null;
        var done = string.Join('\n', Done);
        foreach (var sentence in Sentence().Split(answer).Select(Plain).Where(s => Claim().IsMatch(s) && !Negated().IsMatch(s)))
            foreach (var (word, deed) in Kinds) if (word.IsMatch(sentence) && !deed.IsMatch(done)) return word.Match(sentence).Value.ToLowerInvariant();
        return null;
    }
    private static readonly (Regex Word, Regex Deed)[] Kinds = [(Gone(), Deleting()), (Restarted(), Restarting()), (Shut(), Closing()), (Installed(), Installing()), (Moved(), Moving()), (Copied(), Copying())];
    [GeneratedRegex(@"\b(moved|dipindah\w*)\b|நகர்த்தப்பட்ட|நகர்த்தி ?விட்டேன்", How)] private static partial Regex Moved();
    [GeneratedRegex(@"^(Moving|Deleting|Running|Changing)", RegexOptions.Multiline)] private static partial Regex Moving();
    [GeneratedRegex(@"\b(copied|disalin)\b|நகலெடுக்கப்பட்ட|நகலெடுத்து ?விட்டேன்", How)] private static partial Regex Copied();
    [GeneratedRegex(@"^(Copying|Running|Writing|Adding|Changing)", RegexOptions.Multiline)] private static partial Regex Copying();
    [GeneratedRegex(@"\b(deleted|erased|dipadam|dibuang)\b|(?:நீக்க|அழிக்க)ப்பட்ட|(?:நீக்கி|அழித்து) ?விட்டேன்", How)] private static partial Regex Gone();
    [GeneratedRegex(@"^(Deleting|Changing|Running)", RegexOptions.Multiline)] private static partial Regex Deleting();
    [GeneratedRegex(@"\b(restarted|rebooted)\b", How)] private static partial Regex Restarted();
    [GeneratedRegex(@"^(restart|Running|start)", How | RegexOptions.Multiline)] private static partial Regex Restarting();
    [GeneratedRegex(@"\bclosed\b", How)] private static partial Regex Shut();
    [GeneratedRegex(@"^(Closing|Clicking|Pressing|Running|stop)", How | RegexOptions.Multiline)] private static partial Regex Closing();
    [GeneratedRegex(@"\binstalled\b", How)] private static partial Regex Installed();
    [GeneratedRegex(@"^(Installing|Running)", RegexOptions.Multiline)] private static partial Regex Installing();

    /// <summary>Said to the owner in any case, when not all of it was done. It is counted and not written by the model.</summary>
    public string? Told => Done.Count == 0 ? Wanted || Meant || Refused.Count > 0 ? "Nothing was changed on the PC." : null
        : Left.Count > 0 ? $"Not done: {string.Join(", ", Left.Take(20))}.{(Cut ? " That was the most for one message." : "")}"
        : Partly ? $"{Done.Count} done, {(Refused.Count > 0 ? $"{Refused.Count} not done" : "")}{(Refused.Count > 0 && Cut ? ", and " : "")}{(Cut ? "not finished: that was the most for one message" : "")}." : null;

    /// <returns>Null: it claims no deed. True: it claims that all of it was done.</returns>
    private static bool? Claims(string answer)
    {
        bool? found = null;
        foreach (var sentence in Sentence().Split(answer).Select(Plain))
            if (Claim().IsMatch(sentence) && !Negated().IsMatch(sentence)) found = found == true || Whole().IsMatch(sentence);
        return found;
    }

    /// <summary>Does it say that something was not done or not found?</summary>
    public static bool Denies(string answer) => Negated().IsMatch(answer);

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"(?<=[.!?])\s+|\n+|;\s")] private static partial Regex Sentence();
    [GeneratedRegex(@"\b(has|have|is|are|was|were|been|successfully|now|i|i've|telah|berjaya|sudah|dah|saya)\b[^.]{0,60}\b(deleted|removed|moved|renamed|created|copied|written|saved|changed|updated|added|appended|inserted|replaced|edited|corrected|placed|put|cleared|emptied|organi[sz]ed|sorted|tidied|merged|converted|zipped|downloaded|sent|closed|opened|restarted|started|stopped|installed|clicked|typed|undone|restored|dipadam|dibuang|dipindahkan|dipindah|ditukar|dibuat|disalin|disimpan|ditulis|ditambah(?:kan)?|digantikan|diganti|dihantar|diletakkan|dikemas(?:kan)?|dikosongkan|ditutup|dibuka|padam|pindahkan|tukar|simpan)\b|(?:நீக்க|அழிக்க|உருவாக்க|மாற்ற|சேர்க்க|நகலெடுக்க|நகர்த்த|சேமிக்க|எழுத|திறக்க|மூட|அனுப்ப|திருத்த|செய்துவிட|செய்ய|மீட்டெடுக்க|நிறுவ|நிறுத்த)ப்பட்ட|(?:நீக்கி|அழித்து|உருவாக்கி|மாற்றி|சேர்த்து|நகலெடுத்து|நகர்த்தி|சேமித்து|எழுதி|திறந்து|மூடி|அனுப்பி|திருத்தி|செய்து|மீட்டெடுத்து) ?விட்டேன்", How)] private static partial Regex Claim();
    [GeneratedRegex(@"\b(not|no|nothing|cannot|could|unable|never|only|except|failed|refused|closed to|blocked|n't|tidak|tak|bukan|belum|gagal|hanya|kecuali)\b|n't\b|இல்லை|முடியவில்லை", How)] private static partial Regex Negated();
    [GeneratedRegex(@"\b(not|no|nothing|none|neither|cannot|unable|never|failed|refused|closed to|blocked|tidak|tak|bukan|belum|gagal|tiada)\b|n['’]?t\b|\bleft\s+(?:it|them|that|this|everything)\b|இல்லை|முடியவில்லை", How)] private static partial Regex Denied();
    [GeneratedRegex(@"\b(all|whole|entire|everything|every|completely|semua|kesemua|semuanya|keseluruhan)\b|அனைத்து|எல்லா", How)] private static partial Regex Whole();
}
