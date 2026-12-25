using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Looks at an answer after it was written. What stands nowhere is worked out again by code, or the answer is written once more.
/// What cannot be shown to be right even then is told to the owner. It never holds an answer back.
/// </summary>
/// <param name="found">What code has worked out for this question already.</param>
/// <param name="ask">Asks the model for a few words in a fixed shape. The words before are the same as for the answer, so it is quick.</param>
/// <param name="again">Writes the answer once more, with something said to the model first.</param>
internal sealed partial class Checker(TurnContext turn, IReadOnlyList<ChatLine> lines, TimeProvider time, Reckoned found, Func<string, double, CancellationToken, Task<string?>> ask, Func<string, CancellationToken, Task> again)
{
    /// <summary>Only the letters of a calculation can be written, or the word none.</summary>
    internal const string Shape = "root ::= \"none\" | [0-9(] [0-9+*/(). -]{0,120}";
    private readonly List<Quote> _read = [.. Reads(lines), .. found.Proofs];
    private readonly string _asked = Asked(lines);
    private readonly DateTimeOffset _now = Clock(lines, time);
    private Proof Look() => Proof.Of(turn.Answer.ToString(), _read, _asked, _now);

    /// <summary>For an answer out of what was read.</summary>
    public Task ReadAsync(CancellationToken stop) => GuardAsync(CheckReadAsync, stop);
    /// <summary>For a plain conversation. What the model knows by itself cannot be checked, and that is said. A calculation can.</summary>
    /// <summary>The words of a file were put into the answer by code. Nothing is to be mended, only the place is named.</summary>
    public void Shown() => turn.Proof = Look().ToJson();

    public Task TalkAsync(CancellationToken stop) => GuardAsync(CheckTalkAsync, stop);

    /// <summary>A fault in the check must never cost the owner his answer. But then he is told that it was not checked.</summary>
    private async Task GuardAsync(Func<CancellationToken, Task> check, CancellationToken stop)
    {
        var first = turn.Answer.ToString();
        try { await check(stop); }
        catch (Exception e) when (e is not (OperationCanceledException or ModelException))
        {
            Restore(first);
            var said = Proof.Own();
            (said["own"], said["failed"]) = (false, true);
            turn.Proof = said;
        }
    }

    private async Task CheckReadAsync(CancellationToken stop)
    {
        if (Muddled().IsMatch(turn.Answer.ToString())) await OnceMoreAsync("You changed your mind in the middle of this answer. Write only the right answer.", _ => true, stop);
        if (found.Fault(turn.Answer.ToString()) is { } fault) await OnceMoreAsync(fault + " Write the answer again.", a => found.Fault(a) is null, stop);
        // Every number may be right and the answer still turned round.
        var his = lines.LastOrDefault(l => l.Who == "you")?.Text ?? "";
        if (found.Instead(turn.Answer.ToString(), turn.Language ?? AgentPrompts.Language(his)) is { } right) Restore(right);
        if (Roles.Fault(his, turn.Answer.ToString()) is { } turned) await OnceMoreAsync(turned + " Write the answer again.", a => Roles.Fault(his, a) is null && found.Fault(a) is null, stop);
        Restore(Doer(Tidy(turn.Answer.ToString())));
        var proof = Look();
        if (proof.Missing.Count > 0) { proof = await MendAsync(proof, stop); Restore(Doer(Tidy(turn.Answer.ToString()))); }
        // Told twice and still untrue: then those sentences go.
        var untrue = found.Deeds.Honest(turn.Answer.ToString()) is var honest && honest != turn.Answer.ToString();
        if (untrue) { Restore(honest); proof = Look(); }
        var said = proof.ToJson();
        foreach (var own in new[] { found.Order?.Text, found.Sum }.OfType<string>().Where(t => proof.Lines.All(l => l.Text != t))) said["lines"]!.AsArray().Add(new JsonObject { ["from"] = Proof.WorkedOut, ["text"] = own });
        // It was told twice and still says something else. Then the owner has to know.
        if (found.Told(turn.Answer.ToString()) is { } told) said["told"] = told;
        else if (Roles.Fault(his, turn.Answer.ToString()) is not null) said["told"] = Roles.Told;
        if (found.Deeds.Told is { } deeds) said["deeds"] = deeds;
        // It insists on a deed that nobody did.
        else if (untrue && found.Deeds.Done.Count == 0) said["deeds"] = "Nothing was changed on the PC.";
        else if (untrue && !turn.Answer.ToString().StartsWith("This is all", StringComparison.Ordinal)) said["deeds"] = $"This is all that was done: {string.Join("; ", found.Deeds.Done.Take(8))}.";
        if ((Unread() ?? Unseen()) is { } part) said["part"] = part;
        if (Invented() is { Count: > 0 } wrote) said["wrote"] = new JsonArray([.. wrote.Select(w => (JsonNode)w)]);
        turn.Proof = said;
    }

    private async Task CheckTalkAsync(CancellationToken stop)
    {
        var proof = Look();
        if (proof.Missing.Count > 0 && (Sum().IsMatch(lines[^1].Text) || Reckoner.AsksForSum(lines[^1].Text)) && FactReader.Of(lines[^1].Text).Any(f => f.Amount is not null)) proof = await MendAsync(proof, stop, onlySums: true);
        turn.Proof = proof.Found > 0 ? proof.ToJson() : Proof.Own();
    }

    /// <summary>The answer is written once more, with what was wrong with it said first. It stays only if it is better.</summary>
    private async Task OnceMoreAsync(string wrong, Func<string, bool> better, CancellationToken stop)
    {
        turn.State("Checking the answer");
        var first = turn.Answer.ToString();
        try
        {
            await again(wrong + " Use the same language and one or two short sentences. Say nothing about this check.", stop);
            if (!better(turn.Answer.ToString())) Restore(first);
        }
        catch (ModelException) { Restore(first); }
        catch (OperationCanceledException) { Restore(first); throw; }
    }

    /// <summary>"You have added the line." No, the PC has. Only for a deed that was really done.</summary>
    private string Doer(string answer) => found.Deeds.Done.Count == 0 ? answer : AndaDid().Replace(YouDid().Replace(answer, "I have ${deed}"), "Saya telah ${deed}");

    /// <summary>Takes off the action that the small model sometimes writes below its answer, and writes "RM 312.5" as money is written.</summary>
    internal static string Tidy(string answer) => Money().Replace(ActionBelow().Replace(answer, ""), "${0}0").TrimEnd();

    private async Task<Proof> MendAsync(Proof proof, CancellationToken stop, bool onlySums = false)
    {
        turn.State("Checking the numbers");
        var first = turn.Answer.ToString();
        var today = DateOnly.FromDateTime(_now.DateTime);
        // The calendar is right about every date that itself was read. "In 23 days" is then shown to be so, or not.
        var known = FactReader.Of(first).Where(f => !proof.Missing.Contains(f.Said)).Select(f => f.Said);
        var calendar = Proof.Calendar(string.Join('\n', known) + (onlySums ? "" : "\n" + string.Join('\n', proof.Lines.Select(l => l.Text))), today);
        if (calendar.Count > 0) { _read.AddRange(calendar.Select(c => new Quote(Proof.WorkedOut, c, Result: true))); proof = Look(); }

        var hints = new StringBuilder(found.SharesHint);
        foreach (var f in FactReader.Of(first).Where(f => f.Amount is not null && proof.Missing.Contains(f.Said)).DistinctBy(f => f.Value).Take(3))
        {
            var (right, sum) = await WorkOutAsync(f, stop);
            if (sum is null) continue;
            _read.Add(new Quote(Proof.WorkedOut, sum, Rounded: true, Result: true));
            if (!right) hints.Append(CultureInfo.InvariantCulture, $" The PC worked it out exactly: {sum}.");
        }
        proof = Look();
        if (proof.Missing.Count == 0 || onlySums && hints.Length == 0) return proof;

        // Written again, with what is wrong said plainly, at most twice. The best one of the answers stays.
        var best = (Text: first, Proof: proof);
        try
        {
            for (var round = 0; round < 2 && best.Proof.Missing.Count > 0; round++)
            {
                var wrong = string.Join("; ", best.Proof.Missing.Select(m => $"\"{m}\""));
                await again((round == 0
                    ? $"{wrong} stands in no result. Write the answer again without it, in the same language. Answer only what he asked, and copy every number, date and time exactly as it stands in the results."
                    : $"{wrong} is invented. Write the answer again and leave out the whole part of the sentence that holds it. Write nothing in its place.") + $" Say nothing about this check.{hints}{(calendar.Count > 0 ? " The calendar says: " + string.Join(' ', calendar) : "")}", stop);
                if (Look() is var next && next.Missing.Count < best.Proof.Missing.Count) best = (turn.Answer.ToString(), next); else Restore(best.Text);
            }
        }
        catch (ModelException) { /* Then the best answer so far stays, with what is not shown to be right in it. */ }
        catch (OperationCanceledException) { Restore(best.Text); turn.Proof = best.Proof.ToJson(); throw; }
        Restore(best.Text);
        return best.Proof;
    }

    private void Restore(string answer) { if (turn.Answer.ToString() != answer) { turn.Clear(); turn.Write(answer); } }

    /// <summary>
    /// The model says how it came to a number, and code does the sum. All that goes into it must have been read.
    /// A result that differs from the answer counts only when the model names the same calculation twice.
    /// </summary>
    private async Task<(bool Right, string? Sum)> WorkOutAsync(Fact f, CancellationToken stop)
    {
        if (Times(f) is { } plain) return (true, plain);
        decimal? before = null;
        foreach (var warmth in (double[])[0, 0.5])
        {
            var said = await ask($"How do you get {f.Said}? Write only the calculation, with the numbers as they stand in the results or in his message and + - * / and brackets, without the result. A percent is written as /100. If it comes from no calculation, write none.", warmth, stop);
            if (said is null || Calculator.Work(said = said.Trim()) is not { } result || !Grounded(said)) continue;
            if (Fact.Number(f.Value, f.Said).StandsIn(Fact.Number(result.ToString("0.############", CultureInfo.InvariantCulture), ""), rounded: true)) return (true, Calculator.Show(said, result));
            if (before == result) return (false, Calculator.Show(said, result));
            before = result;
        }
        return (false, null);
    }

    /// <summary>"What would 40 metres cost at that price?" His number times one that was read is the answer. Code sees that by itself, when it fits in one way only and the number is no small one that fits by chance.</summary>
    private string? Times(Fact f)
    {
        if (f.Amount is not { } wanted || f.Value.Count(char.IsAsciiDigit) < 4 || lines.LastOrDefault(l => l.Who == "you")?.Text is not { } his || !Reckoner.AsksForSum(his)) return null;
        var known = _read.SelectMany(r => FactReader.Of(r.Text)).Concat(FactReader.Of(_asked)).Where(o => o.Amount is > 1).DistinctBy(o => o.Value).Take(400).ToList();
        var fits = (from a in FactReader.Of(his).Where(o => o.Amount is > 1).DistinctBy(o => o.Value) from b in known where a.Value != b.Value && Math.Abs(a.Amount!.Value) < 1e12m && Math.Abs(b.Amount!.Value) < 1e12m && a.Amount.Value * b.Amount.Value == wanted select (a, b)).Take(2).ToList();
        return fits is [var (n, each)] ? Calculator.Show($"{Calculator.Number(n.Amount!.Value)} * {Calculator.Number(each.Amount!.Value)}", wanted) : null;
    }

    private bool Grounded(string sum) => Grounds(_asked, _read)(sum);
    /// <summary>Tells of a calculation whether every number in it was read, or stands in the owner's own words.</summary>
    internal static Func<string, bool> Grounds(IReadOnlyList<ChatLine> lines) => Grounds(Asked(lines), Reads(lines));
    private static Func<string, bool> Grounds(string asked, IReadOnlyList<Quote> read)
    {
        var all = FactReader.Of(asked).Concat(read.SelectMany(r => FactReader.Of(r.Text).Concat(FactReader.InWords(r.Text)))).ToList();
        return sum => Digits().Matches(sum).Select(m => FactReader.Of(m.Value).FirstOrDefault()).All(n => n is not null && (Everyday.Contains(n.Value) || all.Any(o => n.StandsIn(o))));
    }

    /// <summary>How far the dates that were read are from today.</summary>
    internal static IReadOnlyList<string> Calendar(IReadOnlyList<ChatLine> lines, TimeProvider time) =>
        // The day a file was changed stands behind its name and is not meant.
        Proof.Calendar(string.Join('\n', Reads(lines, deeds: false).SelectMany(r => r.Text.Split('\n')).Where(l => !Row().IsMatch(l) && !l.EndsWith("the whole file):", StringComparison.Ordinal))), DateOnly.FromDateTime(Clock(lines, time).DateTime), 8);

    /// <summary>What nobody has to look up: months in a year, days in a week, hours in a day, cents in a ringgit.</summary>
    private static readonly HashSet<string> Everyday = ["1", "2", "4", "7", "10", "12", "24", "52", "60", "100", "365", "1000"];

    /// <summary>A long file is read in parts. If not all of them were read, he is told, because "it does not say" is then only half the truth.</summary>
    private string? Unread()
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        var files = lines.Skip(last + 1).Select(Data).OfType<JsonObject>().Where(d => Worked(d) && d["tool"]?.GetValue<string>() == "read_file")
            .Select(d => (File: d["call"]?["file"]?.ToString() ?? "", Part: Evidence.PartOf(d["result"]!.GetValue<string>()))).Where(f => f.Part is not null && f.File.Length > 0)
            .GroupBy(f => f.File).Select(g => (Name: Name(g.Key), Read: g.Select(f => f.Part!.Value.Part).Distinct().Order().ToList(), g.Last().Part!.Value.Of)).Where(f => f.Read.Count < f.Of).ToList();
        return files.Count == 0 ? null : $"Only {string.Join(" and ", files.Take(3).Select(f => $"part {string.Join(", ", f.Read)} of {f.Of} of {f.Name}"))} was read.";
    }

    /// <summary>He asked for something whose files the AI may not even see. If the answer only says that nothing was found, code adds the rest of the truth.</summary>
    private string? Unseen()
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        if (!lines.Skip(last + 1).Select(Data).OfType<JsonObject>().Any(d => d["result"]?.GetValue<string>().Contains("are closed to the AI and never shown here", StringComparison.Ordinal) == true) || SaysClosed().IsMatch(turn.Answer.ToString())) return null;
        return AgentPrompts.Language(lines[last].Text) switch
        {
            "Malay" => "Fail dengan nama begitu tertutup kepada AI, jadi ia tidak tahu sama ada fail itu wujud. Lihat sendiri di halaman Files.",
            "Tamil" => "அத்தகைய பெயருள்ள கோப்புகள் AI க்கு மூடப்பட்டுள்ளன, எனவே அவை உள்ளனவா என்று அதற்குத் தெரியாது. Files பக்கத்தில் நீங்களே பாருங்கள்.",
            _ => "Files with such a name are closed to the AI, so it cannot know whether there is one. Look yourself on the page Files.",
        };
    }

    /// <summary>What the model wrote into files for the newest question, and what of it stands nowhere.</summary>
    private IReadOnlyList<string> Invented()
    {
        var last = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        return Invented(string.Join('\n', lines.Skip(last + 1).Select(Data).OfType<JsonObject>().Where(Worked).Select(d => Written(d["tool"]?.GetValue<string>(), d["args"]))), lines, time);
    }

    /// <summary>Numbers and dates in a new text that stand neither in what was read nor in what the owner wrote.</summary>
    internal static IReadOnlyList<string> Invented(string text, IReadOnlyList<ChatLine> lines, TimeProvider time) => text.Trim().Length == 0 ? [] : Proof.Of(text, Reads(lines, deeds: false), Asked(lines), Clock(lines, time)).Missing;
    /// <summary>The words that an action puts into a file.</summary>
    internal static string Written(string? tool, JsonNode? args) => args?["file"]?.ToString().EndsWith(".csv", StringComparison.OrdinalIgnoreCase) == true ? Cells(Words(tool, args)) : Words(tool, args);
    /// <summary>"150,011-555 2002" are two cells of a csv file, and not a hundred and fifty thousand.</summary>
    private static string Cells(string csv)
    {
        var (b, quoted) = (new StringBuilder(), false);
        foreach (var c in csv) { if (c == '"') { quoted = !quoted; continue; } if (c == '\n') quoted = false; b.Append(c == ',' && !quoted ? " | " : c); }
        return b.ToString();
    }
    private static string Words(string? tool, JsonNode? args) => tool switch { "write_file" or "add_to_file" => args?["text"]?.ToString() ?? "", "edit_file" => args?["replace"]?.ToString() ?? "", _ => "" };

    private static string Asked(IReadOnlyList<ChatLine> lines) => string.Join('\n', lines.Where(l => l.Who == "you").Select(l => l.Text));
    private static DateTimeOffset Clock(IReadOnlyList<ChatLine> lines, TimeProvider time) => TimeZoneInfo.ConvertTime(lines.LastOrDefault(l => l.Who == "you")?.At is { } at && at != default ? at : time.GetUtcNow(), time.LocalTimeZone);

    private static JsonObject? Data(ChatLine l) => l.Who == "did" && l.Data is not null ? JsonNode.Parse(l.Data) as JsonObject : null;
    private static bool Worked(JsonObject d) => d["result"]?.GetValue<string>() is { } r && !r.StartsWith("Not done.", StringComparison.Ordinal);

    /// <summary>Everything that was read in this chat, each piece with the file it stands in.</summary>
    /// <param name="deeds">Also what was carried out. What the model wrote itself proves nothing about what it wrote.</param>
    internal static List<Quote> Reads(IReadOnlyList<ChatLine> lines, bool deeds = true)
    {
        var all = new List<Quote>();
        // What it has just written itself proves nothing, also when it reads it again: it wrote "1 February 2027" into a file, read the file, and that day was proven.
        var now = lines.Select((l, i) => (l, i)).LastOrDefault(x => x.l.Who == "you").i;
        var own = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var at = -1;
        string Foreign(string file, string text) => own.TryGetValue(file, out var mine) ? string.Join('\n', text.Split('\n').Where(r => r.Trim().Length == 0 || !mine.Any(w => w.Contains(r.Trim(' ', '…'), StringComparison.Ordinal)))) : text;
        foreach (var l in lines)
        {
            at++;
            // A sum that was worked out for an earlier answer is still right.
            if (l.Proof?["lines"] is JsonArray earlier) all.AddRange(earlier.Where(e => e?["from"]?.GetValue<string>() == Proof.WorkedOut).Select(e => new Quote(Proof.WorkedOut, e!["text"]!.GetValue<string>(), Rounded: true)));
            if (Data(l) is not { } d || !Worked(d) || ToolBook.Find(d["tool"]?.GetValue<string>()) is not { } tool) continue;
            var text = d["result"]!.GetValue<string>();
            if (at > now && Written(tool.Name, d["call"]) is { Length: > 0 } wrote && d["call"]?["file"]?.ToString() is { } where) { if (!own.TryGetValue(Name(where), out var mine)) own[Name(where)] = mine = []; mine.Add(wrote); }
            if (tool.Name == "read_file") { var name = Name(d["call"]?["file"]?.ToString() ?? l.Text); all.Add(new Quote(name, Foreign(name, text))); }
            else if (tool.Name == "find_text")
            {
                // What stands before the first file is only how the search went.
                var (from, part) = ((string?)null, new StringBuilder());
                void Close() { if (part.Length > 0) all.Add(new Quote(from ?? l.Text, from is null ? part.ToString() : Foreign(from, part.ToString()), Shown: from is not null)); part.Clear(); }
                foreach (var row in text.Split('\n'))
                {
                    if (Row().Match(row) is { Success: true } m) { Close(); from = Name(m.Groups["path"].Value); }
                    part.Append(row).Append('\n');
                }
                Close();
            }
            else if (tool.Level == 0 || tool.Name == "run_script")
            {
                // "The newest are 30, 29 and 28": the numbers stand in the names, such as report-29.txt.
                if (tool.Name is "find_files" or "list_folder" && d["items"] is JsonArray { Count: > 0 } names) all.Add(new Quote(l.Text, string.Join(" ; ", names.Take(500).SelectMany(n => Digits().Matches(Name(n!.ToString())).Select(m => m.Value.TrimStart('0'))).Where(n => n.Length is > 0 and < 7).Distinct()), Shown: false));
                all.Add(new Quote(l.Text, text, Rounded: tool.In("pc") || tool.In("screen"),
                // "Nothing found, try other words" is meant for the model.
                Shown: tool.Name is not ("find_files" or "list_folder") || d["items"] is JsonArray { Count: > 0 }));
            }
            else if (deeds) all.Add(new Quote(l.Text, $"{l.Text}\n{text}", Shown: false));
        }
        // "60 days from 1 December 2026 end on 30 January 2027" is worked out by code as well.
        all.AddRange(Terms.Facts(all.Where(q => q.Shown).Select(q => (q.From, q.Text)).ToList()).Select(f => new Quote(Proof.WorkedOut, f, Rounded: true, Result: true)));
        all.AddRange(Sums.Facts(lines, Asked(lines)).Select(f => new Quote(Proof.WorkedOut, f, Rounded: true, Result: true)));
        return all;
    }
    private static string Name(string path) => path.Split('\\', '/')[^1];

    [GeneratedRegex(@"^\d+\. (?<path>.+?) \([^()]*\)$")] private static partial Regex Row();
    [GeneratedRegex(@"\b(wait,|let me (re-?)?check|i made a mistake|on second thought|let me correct|actually, no|sorry, (i|that) )", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Muddled();
    [GeneratedRegex(@"\s*(```(json)?\s*)?\{\s*""tool""\s*:[^\n]*(\s*```)?\s*$")] private static partial Regex ActionBelow();
    [GeneratedRegex(@"\bRM\s?\d[\d,]*\.\d(?![\d.])")] private static partial Regex Money();
    [GeneratedRegex(@"\bclosed to\b|\btertutup\b|மூட", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SaysClosed();
    [GeneratedRegex(@"\bYou(?:['’]ve| have)(?: now| just| successfully)? (?<deed>added|moved|copied|deleted|removed|renamed|created|made|written|saved|changed|updated|replaced|opened|closed|put)\b", RegexOptions.CultureInvariant)] private static partial Regex YouDid();
    [GeneratedRegex(@"\b(?:Anda|Kamu|Awak) (?:telah|sudah|dah) (?<deed>menambah|menambahkan|memindahkan|menyalin|memadam|memadamkan|menamakan|membuat|mencipta|menulis|menyimpan|menukar|mengubah|membuka|menutup)\b", RegexOptions.CultureInvariant)] private static partial Regex AndaDid();
    [GeneratedRegex(@"\d+(\.\d+)?")] private static partial Regex Digits();
    [GeneratedRegex(@"%|percent|per cent|peratus|\bplus\b|\bminus\b|\btimes\b|\d\s*[x×*/+\-÷]\s*\d|multipl|divi|total|\bsum\b|average|how much|how many|berapa|jumlah|tambah|tolak|darab|bahagi|kira|எவ்வளவு|மொத்த|சதவீத", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Sum();
}
