using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Mails. The AI writes the subject and the text, and nothing else. To whom it goes and which files go with it is worked out by code, and all of it is shown to the owner. Only his tap sends it, and exactly what he saw or changed himself goes out.
/// </summary>
public sealed partial class Agent
{
    private const string Writer = """
        You write emails for the owner of a small company, in his name. Write only JSON.
        need: what has to be looked up in his files before the email can be written, as one short question, such as "What is the total of invoice 0147?". Leave it empty when his message and what is known say all that the email needs. Never ask for an email address or for a name.
        subject: a few words that say what it is about.
        text: what the email says, short, polite and in plain words, ready to be sent. Where he is told how it begins and ends, write only what stands between the two.
        Write to the one who gets it: what he tells you about "him" or "her" is said with "you", in Malay with "tuan" or "puan" or "anda", and never with the name. "We" and "our" stay the owner's side.
        "Email Nurul how many days Hafiz has left" means: tell Nurul the number. He asks somebody something only when he writes "ask".
        No religious greeting, unless he asks for one.
        Say everything that he wants said, and nothing that he did not ask for: no reasons, promises, prices, dates or thanks for things he did not mention.
        Every number, date, name and price comes from his message or from what is known. If something is not known, leave it out. Write no brackets with something to fill in.
        """;
    private static readonly string WriterFixed = Prompt.System(Writer);
    private static JsonObject LetterShape(bool mayAsk) => new()
    {
        ["type"] = "object", ["additionalProperties"] = false, ["required"] = mayAsk ? new JsonArray("need", "subject", "text") : new JsonArray("subject", "text"),
        ["properties"] = mayAsk
            ? new JsonObject { ["need"] = new JsonObject { ["type"] = "string", ["maxLength"] = 160 }, ["subject"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 120 }, ["text"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 5000 } }
            : new JsonObject { ["subject"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 120 }, ["text"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 5000 } },
    };

    /// <returns>The box it belongs to, or null when it is no order for a mail.</returns>
    private async Task<string?> MailAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, IReadOnlyList<string> limits, IReadOnlyList<string> trouble, CancellationToken stop)
    {
        var text = lines[^1].Text;
        if (post is null || MailOrder.Of(text) is not { } order) return null;
        // "On the twenty third of december" is how it comes out of the microphone.
        if (order.Exact is null && When.DayWords(text) is var plain && plain != text) lines = [.. lines.SkipLast(1), lines[^1] with { Text = plain }];
        var language = turn.Language ?? AgentPrompts.Language(text);
        var l = language switch { "Malay" => 1, "Tamil" => 2, _ => 0 };
        string T(string en, string ms, string ta) => l switch { 1 => ms, 2 => ta, _ => en };
        string NotSent(string answer, string why)
        {
            turn.Did($"{T("Email", "E-mel", "மின்னஞ்சல்")}: {why}", Data([], [], "send_mail", new Outcome("", "Not done. " + why, 0, [], null)));
            turn.Write(answer);
            return Own;
        }
        var accounts = post.View();
        if (accounts.Count == 0)
        {
            (turn.Brain, turn.OnMain) = (Itself, false);
            return NotSent(T("No email account is connected yet, so nothing was sent. Connect it once: page PC, Email. It takes a minute.", "Belum ada akaun e-mel yang disambungkan, jadi tiada apa yang dihantar. Sambungkan sekali sahaja: halaman PC, Email.", "இன்னும் மின்னஞ்சல் கணக்கு இணைக்கப்படவில்லை, எனவே எதுவும் அனுப்பப்படவில்லை. PC பக்கத்தில் Email என்பதில் ஒருமுறை இணைக்கவும்."), T("no account is connected", "tiada akaun disambungkan", "கணக்கு இணைக்கப்படவில்லை"));
        }
        var from = order.From is { } word ? accounts.FirstOrDefault(a => a.Address.Contains(word, StringComparison.OrdinalIgnoreCase)) : null;
        var doubt = new List<string>();
        if (order.From is { } wanted && from is null && accounts.Count > 1) doubt.Add(T($"You have no account called “{wanted}” here.", $"Tiada akaun bernama “{wanted}” di sini.", $"“{wanted}” என்ற கணக்கு இங்கே இல்லை."));
        from ??= accounts[0];
        if (order.Later) doubt.Add(T("It goes out as soon as you tap Send, and not at a later time.", "Ia dihantar sebaik sahaja anda tekan Send, bukan kemudian.", "Send அழுத்தியவுடன் அனுப்பப்படும், பின்னர் அல்ல."));

        // Who gets it.
        var to = order.ToMe ? [from.Address] : order.To.ToList();
        var missing = new List<string>();
        foreach (var name in order.Names)
        {
            var (address, where) = await AddressAsync(turn, name, lines, stop);
            if (address is null) { missing.Add(name); continue; }
            if (!to.Contains(address, StringComparer.OrdinalIgnoreCase)) to.Add(address);
            if (where is not null) doubt.Add(T($"{address} for {name} was taken from {where}.", $"{address} untuk {name} diambil daripada {where}.", $"{name} என்பவரின் {address} முகவரி {where} கோப்பிலிருந்து எடுக்கப்பட்டது."));
        }
        if (missing.Count > 0) doubt.Add(T($"I know no email address of {string.Join(", ", missing)}. Type it above.", $"Saya tidak tahu alamat e-mel {string.Join(", ", missing)}. Taip di atas.", $"{string.Join(", ", missing)} என்பவரின் முகவரி தெரியவில்லை. மேலே தட்டச்சு செய்யவும்."));

        // What goes with it. Without the right file, there is no mail.
        var files = new List<Enclosed>();
        foreach (var what in order.Files)
        {
            var (path, why) = await EnclosedAsync(turn, what, lines, limits, stop);
            if (path is null) return NotSent(T($"I did not find “{what}”, so there is no email yet. {why}".Trim(), $"Saya tidak jumpa “{what}”, jadi e-mel belum dibuat. {why}".Trim(), $"“{what}” கிடைக்கவில்லை, எனவே மின்னஞ்சல் இன்னும் தயாரிக்கப்படவில்லை. {why}".Trim()), T($"{what} was not found", $"{what} tidak dijumpai", $"{what} கிடைக்கவில்லை"));
            try { files.Add(await doer.FetchAsync(turn, path, PostBox.MostFiles - files.Sum(f => (long)f.Data.Length), stop)); }
            catch (RefusedException e) { return NotSent($"{NotDone[l]}: {e.Message}", e.Message); }
        }

        // What it says.
        var facts = new List<string>();
        var known = lines.ToList();
        var (subject, body) = (order.Subject ?? "", order.Exact ?? "");
        if (order.That && Above(lines) is { } above) (subject, body) = (order.Subject ?? above.Subject, above.Text);
        string? wish = null, before = null;
        for (var round = 0; ; round++)
        {
            if (body.Length == 0 || wish is not null || subject.Length == 0)
            {
                var exact = body.Length > 0 && wish is null ? body : null;
                (subject, body) = await WriteLetterAsync(turn, lines, known, facts, order, from.Name, to.Count == 1 && order.Names.Count == 1 ? order.Names[0] : null, files, exact, before, wish, language, limits, stop);
            }
            var invented = Checker.Invented(subject + "\n" + body, known, time);
            // Told twice, and it still speaks about the reader instead of to him.
            if (order.Exact is null && order.Names.Count == 1 && Person(order.Names[0]) is { } reader && Glossary.Whole(reader, Between(body)) && !doubt.Any(d => d.Contains("speaks about", StringComparison.Ordinal))) doubt.Add(T($"Read the text once more: it speaks about {reader}, and {reader} is the one who gets it.", $"Baca teks sekali lagi: ia bercakap tentang {reader}, sedangkan {reader} yang menerimanya.", $"மீண்டும் படியுங்கள்: இது {reader} என்பவரைப் பற்றிப் பேசுகிறது, ஆனால் பெறுபவரும் அவரே."));
            var all = doubt.Concat(invented.Select(i => T($"“{i}” stands in none of your files and not in your message.", $"“{i}” tidak ada dalam fail atau mesej anda.", $"“{i}” உங்கள் கோப்புகளிலும் செய்தியிலும் இல்லை."))).ToList();
            var draft = new Draft(from.Address, to, order.Cc, subject, body, files);
            var (state, sent, say, reason) = await doer.MailAsync(turn, post, draft, order.Names.Count == 1 && missing.Count + order.To.Count <= 1 ? order.Names[0] : null, all, stop);
            // "Shorter, please": the card comes back with a new text.
            if (state == "again" && round < 12) { (wish, before, from, to) = (say, $"{sent.Subject}\n\n{sent.Text}", accounts.FirstOrDefault(a => a.Address == sent.From) ?? from, [.. sent.To]); order = order with { Cc = sent.Cc }; known.Add(new ChatLine(0, "you", say!, time.GetUtcNow(), null)); files = [.. sent.Files]; doubt.RemoveAll(d => missing.Any(m => d.Contains(m, StringComparison.Ordinal)) && to.Count > 0); continue; }
            var at = time.GetLocalNow().ToString("HH:mm", CultureInfo.InvariantCulture);
            var who = string.Join(", ", sent.To.Concat(sent.Cc));
            var line = state switch
            {
                "sent" => $"{T("Email sent to", "E-mel dihantar kepada", "மின்னஞ்சல் அனுப்பப்பட்டது")} {who}: {sent.Subject}",
                "unknown" => $"{T("It is not known whether the email went out to", "Tidak pasti sama ada e-mel sampai kepada", "மின்னஞ்சல் சென்றதா என்று தெரியவில்லை")} {who}: {sent.Subject}",
                _ => $"{T("Email not sent", "E-mel tidak dihantar", "மின்னஞ்சல் அனுப்பப்படவில்லை")}: {sent.Subject}",
            };
            var call = new JsonObject { ["to"] = who, ["from"] = sent.From, ["subject"] = sent.Subject, ["text"] = sent.Text, ["files"] = string.Join(", ", sent.Files.Select(f => f.Name)) };
            turn.Did(line, Data(call, call, "send_mail", new Outcome(line, state switch { "sent" => $"Sent at {at}.", "unknown" => "It is not known whether it was sent. Do not send it again.", _ => $"Not done. {reason}" }, 0, [], null)));
            var shown = $"\n\n**{sent.Subject}**\n\n{sent.Text}{(sent.Files.Count > 0 ? $"\n\n{T("With", "Bersama", "இணைப்பு")}: {string.Join(", ", sent.Files.Select(f => f.Name))}" : "")}";
            turn.Write(state switch
            {
                "sent" => T($"Sent at {at} from {sent.From} to {who}.", $"Dihantar pada {at} dari {sent.From} kepada {who}.", $"{at} மணிக்கு {sent.From} இலிருந்து {who} க்கு அனுப்பப்பட்டது.") + shown,
                "unknown" => T($"The connection broke at the very end, so I do not know whether it went out to {who}. Look into Sent in your mail before you send it again.", $"Sambungan terputus pada saat akhir, jadi saya tidak pasti sama ada ia sampai kepada {who}. Semak folder Sent sebelum menghantar semula.", $"கடைசி நேரத்தில் இணைப்பு துண்டிக்கப்பட்டது. {who} க்கு சென்றதா என்று தெரியவில்லை. மீண்டும் அனுப்பும் முன் Sent கோப்புறையைப் பாருங்கள்.") + shown,
                "failed" => T($"Not sent. {reason}", $"Tidak dihantar. {reason}", $"அனுப்பப்படவில்லை. {reason}") + shown,
                "late" => T("Not sent, because you did not answer within half an hour. This was the draft:", "Tidak dihantar kerana anda tidak menjawab dalam masa setengah jam. Ini drafnya:", "அரை மணி நேரத்தில் பதில் வராததால் அனுப்பப்படவில்லை. இதுதான் வரைவு:") + shown,
                _ => T("Not sent. This was the draft:", "Tidak dihantar. Ini drafnya:", "அனுப்பப்படவில்லை. இதுதான் வரைவு:") + shown,
            });
            return Own;
        }
    }

    /// <summary>The subject and the text, by the AI. If it needs something out of his files, that is looked up first, with all the checks that a question has.</summary>
    private async Task<(string Subject, string Text)> WriteLetterAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, List<ChatLine> known, List<string> facts, MailOrder order, string me, string? who, List<Enclosed> files, string? exact, string? before, string? wish, string? language, IReadOnlyList<string> limits, CancellationToken stop)
    {
        string? wrong = null;
        var told = 0;
        for (var attempt = 0; ; attempt++)
        {
            turn.State(attempt == 0 ? "Writing the email" : "Correcting the email");
            var mayAsk = facts.Count < 3 && wish is null && exact is null && wrong is null && order.AsksForFacts;
            language = order.Language ?? language;
            // How it begins and ends is always the same, so code writes that. The small model began a Tamil one with a word that does not exist.
            var (hello, bye) = wish is null && exact is null && !order.OwnWay ? Frame(language, who, me) : ("", "");
            var p = new StringBuilder();
            foreach (var x in lines.SkipLast(1).Where(x => x.Who != "did").TakeLast(4)) if (x.Who == "you") p.User(Cut(x.Text, 700)); else p.Ai(Cut(x.Text, 700));
            var ask = new StringBuilder(Talker.Clock(lines[^1].At, time)).Append("His message: ").Append(lines[^1].Text);
            ask.Append("\n\nWhat is known:\nHis name: ").Append(me.Length > 0 ? me : "not known, so end with the closing line alone");
            ask.Append("\nIt goes to: ").Append(who ?? (order.To.Count > 0 ? string.Join(", ", order.To) : order.ToMe ? "himself" : "not known"));
            if (files.Count > 0) ask.Append("\nAttached to it: ").AppendJoin(", ", files.Select(f => f.Name));
            foreach (var f in facts) ask.Append("\n- ").Append(f);
            if (hello.Length > 0) ask.Append("\nIt begins with \"").Append(hello).Append("\" and ends with \"").Append(bye.Replace('\n', ' ')).Append("\". Both stand there already. Write only what stands between them.");
            if (order.Subject is { } s) ask.Append("\nThe subject has to be: ").Append(s);
            if (exact is not null) ask.Append("\n\nThe text is fixed already and is not changed. Only a subject is missing. The text:\n").Append(Cut(exact, 1500));
            if (before is not null) ask.Append("\n\nThe email so far:\n").Append(before).Append("\n\nHe wants this changed, and nothing else: ").Append(wish);
            if (wrong is not null) ask.Append("\n\n").Append(wrong);
            ask.Append("\n\nWrite the subject and the text in ").Append(language switch { "Malay" => "Malay (Bahasa Malaysia), and not in English", "Tamil" => "Tamil, and not in English", null => "the language he asks for, or else the language of his message", _ => language }).Append('.');
            var said = await AskAsync(turn, WriterFixed, _ => new StringBuilder().Append(p).User(ask.ToString()).Answer(), LetterShape(mayAsk), 1600, stop, warmth: 0.1);
            var need = said["need"]?.GetValue<string>().Trim() ?? "";
            if (mayAsk && need.Length > 6 && !AsksForAddress().IsMatch(need) && need != "none")
            {
                // The question goes the same way as one of his own, so the answer is checked against the files in the same way.
                var one = turn.Part();
                (one.Brain, one.OnMain, one.Language) = (turn.Brain, turn.OnMain, "English");
                var asked = new ChatLine(0, "you", need, lines[^1].At, null);
                await new Run(this, one, [.. known.Where(k => k.Who != "ai"), asked], "files", limits, []).GoAsync(stop);
                var answer = one.Answer.ToString().Trim();
                facts.Add($"{need} {answer}");
                known.AddRange(one.Steps.Select(st => new ChatLine(0, "did", st.Text, default, null, st.Data.ToJsonString())));
                continue;
            }
            var subject = order.Subject ?? OneLine(Days(said["subject"]?.GetValue<string>() ?? "", language));
            var text = exact ?? Days(Tidy(said["text"]?.GetValue<string>() ?? ""), language);
            if (hello.Length > 0 && Between(text) is { Length: > 0 } middle) text = $"{hello}\n\n{middle}\n\n{bye}";
            if (subject.Length == 0) subject = Cut(OneLine(text.Split('\n').FirstOrDefault(x => x.Trim().Length > 25) ?? text), 60);
            if (exact is null && text.Length == 0 && attempt >= 3) throw new ModelException("The AI wrote no email. Ask again in other words.");
            if (exact is not null || attempt >= 4) return (subject, text);
            // Made up, or a gap left for him to fill: once more with a word about it. What stays is marked on the card.
            var invented = Checker.Invented(subject + "\n" + text, known, time);
            var gap = Gap().Match(text);
            var stale = Moved.Of(Checker.Reads(known, deeds: false).Where(x => x.Shown && x.From != Proof.WorkedOut).Select(x => x.Text)).Select(m => m.Fault(lines[^1].Text, text)).FirstOrDefault(f => f is not null);
            // Told to write in Malay, it wrote "The office will be closed".
            var other = exact is null && (language is "Malay" or "Tamil") && AgentPrompts.Language(hello.Length > 0 ? Between(text) : text) == "English";
            // "Tell Encik Faizal when he can pay", written to Encik Faizal himself. And "please let me know", where he wanted to tell it.
            var middle_ = Between(text);
            var himself = exact is null && who is not null && Person(who) is { } person && Regex.IsMatch(middle_, $@"(?<!\p{{L}}){Regex.Escape(person)}(?!\p{{L}})", How, TimeSpan.FromSeconds(1)) && !Regex.IsMatch(Regex.Replace(lines[^1].Text, @"\s+", " "), $@"(?<!\p{{L}}){Regex.Escape(person)}(?!\p{{L}}).*(?<!\p{{L}}){Regex.Escape(person)}(?!\p{{L}})", How, TimeSpan.FromSeconds(1)) ? person : null;
            var turned = exact is null && wish is null && order.AsksForFacts && facts.Count > 0 && !order.WantsToKnow && LetMeKnow().IsMatch(middle_);
            // "Drawings needed by 23 December": the drawings stood in the subject, and the text said "Needed by 23 December."
            var lost = exact is null && wish is null && order.Subject is null ? OnlyAbove(lines[^1].Text, subject, middle_) : null;
            if (told < 2 && (lost is not null || other || himself is not null || turned || invented.Count > 0 || gap.Success || text.Length < 8 || stale is not null))
            {
                told++;
                wrong = other ? $"You wrote:\n{text}\nThat is not {language}. The subject and the whole text have to be in {(language == "Malay" ? "Malay (Bahasa Malaysia)" : "Tamil")}. Translate them, and change nothing else." : himself is not null ? $"You wrote \"{Cut(middle_, 300)}\". But {who} is the one who reads this. Speak to that person directly, with \"you\" (in Malay \"tuan\", \"puan\" or \"anda\", in Tamil \"நீங்கள்\"), and not about that person. Write it again." : turned ? $"You wrote \"{Cut(middle_, 300)}\". He does not want to ask that. He wants to tell it: {string.Join(' ', facts)} Write it again." : invented.Count > 0 ? $"You wrote {string.Join(" and ", invented.Take(4).Select(i => $"\"{i}\""))}. That stands nowhere, so it is made up. Write it again without that." : gap.Success ? $"\"{gap.Value}\" is a gap. Write it again without any gaps in brackets." : stale is not null ? stale + " Write it again." : lost is not null ? $"You wrote:\n{text}\n\"{lost}\" stands only in the subject. The text has to say it as well, in a whole sentence. Write it again, and change nothing else." : "That was no email. Write the whole text.";
                continue;
            }
            return (subject, GapLine().Replace(text, "").TrimEnd());
        }
    }

    /// <summary>The first and the last line of a mail in his three languages.</summary>
    internal static (string Hello, string Bye) Frame(string? language, string? who, string me)
    {
        // "azlan" typed in a hurry, and "the landlord" is no name.
        var name = who is { Length: > 1 } && !Post_().IsMatch(who) && !who.Contains('@', StringComparison.Ordinal) ? string.Join(' ', who.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w is "bin" or "binti" ? w : char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..])) : null;
        var end = me.Length > 0 ? "\n" + me : "";
        return language switch
        {
            "Malay" => ($"Salam sejahtera{(name is null ? "" : " " + name)},", "Sekian, terima kasih." + end),
            "Tamil" => ($"வணக்கம்{(name is null ? "" : " " + name)},", "நன்றி," + end),
            _ => (name is null ? "Hello," : $"Dear {name},", "Best regards," + end),
        };
    }
    /// <summary>The one word by which a person is known: "Faizal" of "Encik Faizal". Nothing for a company, whose name may well stand in a mail to it.</summary>
    internal static string? Person(string who)
    {
        var words = who.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = words.Where(w => !Titles.Contains(w.TrimEnd('.')) && w.Length > 2).ToList();
        return name.Count == 1 && !Post_().IsMatch(name[0]) && !name[0].Contains('@', StringComparison.Ordinal) ? name[0] : null;
    }
    /// <summary>What stands between a greeting and a closing line, when it wrote those as well.</summary>
    internal static string Between(string text)
    {
        var rows = text.Split('\n').ToList();
        while (rows.Count > 1 && (rows[0].Trim().Length == 0 || Hello_().IsMatch(rows[0]))) rows.RemoveAt(0);
        var bye = rows.FindIndex(r => Bye_().IsMatch(r));
        // Behind "Regards" only his name may follow. Anything longer is still a part of what he wants said.
        if (bye > 0 && rows.Skip(bye + 1).Sum(r => r.Trim().Length) <= 60) rows.RemoveRange(bye, rows.Count - bye);
        // "Dear Azlan, we come at 3." in one line.
        if (rows.Count > 0) rows[0] = Hello2().Replace(rows[0], "");
        var middle = Bye2().Replace(string.Join('\n', rows).Trim(), "").Trim();
        return middle.Length > 0 ? char.ToUpper(middle[0], CultureInfo.InvariantCulture) + middle[1..] : "";
    }

    /// <summary>A word of his that stands in the subject and is missing in a short text.</summary>
    internal static string? OnlyAbove(string order, string subject, string text)
    {
        if (text.Length > 160) return null;
        static string Stem(string w) => w.Length > 6 ? w[..Math.Max(5, w.Length - 3)] : w;
        return Letters.Matches(subject).Select(m => m.Value).FirstOrDefault(w => w.Length >= 4 && !AgentPrompts.IsSmallWord(w) && Watch.Month(w) is null && order.Contains(Stem(w), StringComparison.OrdinalIgnoreCase) && !text.Contains(Stem(w), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"It was due on 2026-11-15" stands so in his table. In a letter to a customer it is 15 November 2026.</summary>
    internal static string Days(string text, string? language) => IsoDay().Replace(text, m => DateOnly.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        ? language == "Tamil" ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : language == "Malay" ? $"{d.Day} {MalayMonths[d.Month - 1]} {d.Year}" : d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : m.Value);
    private static readonly string[] MalayMonths = ["Januari", "Februari", "Mac", "April", "Mei", "Jun", "Julai", "Ogos", "September", "Oktober", "November", "Disember"];
    [GeneratedRegex(@"(?<![\w/\\.-])20\d{2}-\d{2}-\d{2}(?![\w/\\-]|\.\w)")] private static partial Regex IsoDay();

    private static string Cut(string s, int most) => s.Length > most ? s[..most] + "…" : s;
    private static string OneLine(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('"', '“', '”');
    private static string Tidy(string s) => Empty3().Replace(s.Replace("\\n", "\n", StringComparison.Ordinal).ReplaceLineEndings("\n").Trim(), "\n\n");

    /// <summary>The text that stands above in the chat: the last mail or letter that the AI wrote there.</summary>
    private static (string Subject, string Text)? Above(IReadOnlyList<ChatLine> lines)
    {
        if (lines.SkipLast(1).LastOrDefault(x => x.Who == "ai") is not { Text.Length: > 0 } last) return null;
        var text = last.Text.Trim();
        // A draft that was not sent: it stands below the word about it.
        if (Kept().Match(text) is { Success: true } k) return (k.Groups["s"].Value.Trim(), text[(k.Index + k.Length)..].Trim());
        var subject = "";
        if (SubjectLine().Match(text) is { Success: true } s) { subject = s.Groups["s"].Value.Trim(' ', '*'); text = text[(s.Index + s.Length)..].Trim(); }
        return (subject, text.Replace("**", "", StringComparison.Ordinal));
    }

    /// <summary>His address book is what he wrote to before, this chat, and his files, in this order.</summary>
    /// <returns>The address, and the file it was found in. Null when nobody knows it, or when there are two.</returns>
    private async Task<(string? Address, string? Where)> AddressAsync(TurnContext turn, string name, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        if (post!.Known(name) is { } known) return (known, null);
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !Titles.Contains(w)).ToList();
        if (words.Count == 0) words = [name];
        bool Fits(string row, string address) => words.All(w => row.Contains(w, StringComparison.OrdinalIgnoreCase)) || words.Any(w => w.Length > 3 && address.Split('@')[0].Contains(w, StringComparison.OrdinalIgnoreCase));
        List<string> In(string text) => [.. text.Split('\n').SelectMany(row => MailOrder.Addresses(row).Where(a => Fits(row, a))).Distinct(StringComparer.OrdinalIgnoreCase)];
        var said = lines.Where(x => x.Who == "you").SelectMany(x => In(x.Text)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (said.Count == 1) return (said[0], null);
        var o = await doer.DoAsync(turn, ToolBook.Check("find_text", new JsonObject { ["words"] = string.Join(' ', words) }), false, 1, 9000, stop);
        turn.Did(o.Line, Data(new JsonObject { ["words"] = string.Join(' ', words) }, new JsonObject { ["words"] = string.Join(' ', words) }, "find_text", o));
        var found = In(o.Result);
        // A line that only names him, and the address in the next one: the paper is read for it.
        var where = found.Count == 1 ? PathOf(o, found[0]) : null;
        // Rows of a list come back glued together, so that three addresses stand beside one name. Then the papers are read, row by row.
        if (found.Count > 1) found.Clear();
        if (found.Count == 0)
            foreach (var path in o.Items.Take(4))
            {
                var r = await doer.DoAsync(turn, ToolBook.Check("read_file", new JsonObject { ["file"] = path }), false, 1, 9000, stop);
                turn.Did(r.Line, Data(new JsonObject { ["file"] = path }, new JsonObject { ["file"] = path }, "read_file", r));
                var near = In(r.Result) is { Count: > 0 } rows ? rows : MailOrder.Addresses(r.Result).Where(a => words.Any(w => w.Length > 3 && a.Split('@')[0].Contains(w, StringComparison.OrdinalIgnoreCase))).Concat(NextTo(r.Result, words)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (near.Count == 1 && !found.Contains(near[0], StringComparer.OrdinalIgnoreCase)) { found.Add(near[0]); where ??= path; }
            }
        found.RemoveAll(a => post.View().Any(v => v.Address.Equals(a, StringComparison.OrdinalIgnoreCase)));
        return found.Count == 1 ? (found[0], (where ?? (o.Items.Count > 0 ? o.Items[0] : "")).Split('/', '\\')[^1]) : (null, null);
    }
    private static string? PathOf(Outcome o, string address)
    {
        // The result names a file and then its lines. The last name before the address is the one.
        var at = o.Result.IndexOf(address, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : o.Items.Select(i => (i, At: o.Result.LastIndexOf(i.Split('/', '\\')[^1], at, StringComparison.OrdinalIgnoreCase))).Where(x => x.At >= 0).OrderByDescending(x => x.At).Select(x => x.i).FirstOrDefault();
    }
    /// <summary>"Contact: Encik Azlan" and one line below "Email: office@perdana.my".</summary>
    private static IEnumerable<string> NextTo(string text, IReadOnlyList<string> words)
    {
        var rows = text.Split('\n');
        for (var i = 0; i < rows.Length; i++)
            if (words.All(w => rows[i].Contains(w, StringComparison.OrdinalIgnoreCase)))
                foreach (var a in rows.Skip(i).Take(3).SelectMany(MailOrder.Addresses)) yield return a;
    }

    /// <summary>The file that he wants to send with it. A name is looked up by code, and a description is found in the same way as "send me the lease as a file".</summary>
    private async Task<(string? Path, string Why)> EnclosedAsync(TurnContext turn, string what, IReadOnlyList<ChatLine> lines, IReadOnlyList<string> limits, CancellationToken stop)
    {
        if (PathRules.SoundsClosed(what)) return (null, "Files with passwords and keys are closed to the AI.");
        if (Path.HasExtension(what) && await doer.ExactAsync(what, null, stop) is { Count: > 0 } hits)
        {
            var files = hits.Where(h => !h.Folder).ToList();
            if (files.Count == 1) return (files[0].Path, "");
            if (files.Count > 1) return (null, $"There are {files.Count} files with that name: {string.Join(", ", files.Take(4).Select(f => f.Path))}. Say which one, with its folder.");
        }
        var one = turn.Part();
        (one.Brain, one.OnMain, one.Language) = (turn.Brain, turn.OnMain, "English");
        await new Run(this, one, [.. lines.SkipLast(1), new ChatLine(0, "you", $"Send me the {what} as a file", lines[^1].At, null)], "files", limits, []).GoAsync(stop);
        var given = one.Steps.Select(s => s.Data["give"]?.GetValue<string>()).OfType<string>().Distinct().ToList();
        return given.Count == 1 ? (given[0], "") : (null, given.Count > 1 ? $"It could be {string.Join(" or ", given.Select(g => g.Split('/', '\\')[^1]))}. Say which one." : "");
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\be-?mail\s+address\b|\baddress\s+of\b.*\be-?mail\b", How)] private static partial Regex AsksForAddress();
    [GeneratedRegex(@"\[[^\]\n]{2,60}\]|<[^>\n@]{2,40}>|_{3,}|\bXX+\b", How)] private static partial Regex Gap();
    [GeneratedRegex(@"\n[^\n]*\[[^\]\n]{2,60}\][^\n]*$")] private static partial Regex GapLine();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Empty3();
    [GeneratedRegex(@"\b(?:let\s+(?:me|us)\s+know|(?:can|could|would)\s+you\s+(?:please\s+)?(?:tell|confirm|check|let|inform)|please\s+(?:tell|inform|advise|confirm|check)|(?:sila|mohon|tolong)\s+(?:maklumkan|beritahu|sahkan|semak))\b", How)] private static partial Regex LetMeKnow();
    [GeneratedRegex(@"^(?:landlord|landlady|owner|accountant|auditor|bank|lawyer|solicitor|supplier|client|customer|contractor|boss|manager|secretary|director|tenant|agent|insurance.*|council|consultant|architect|plumber|electrician|tuan rumah|akauntan|peguam|pembekal|pelanggan|bos|pengurus|majikan|penyewa)$", How)] private static partial Regex Post_();
    [GeneratedRegex(@"^\s*(?:dear|hi|hello|hey|good\s+(?:morning|afternoon|evening|day)|to\s+whom|salam\w*|assalam\w*|selamat\s+(?:pagi|tengah\s*hari|petang|sejahtera)|kepada|tuan|puan|yang\s+dihormati|வணக்கம்|அன்புள்ள|அன்பான)\b?[^,.!?\n]{0,50}[,!:.]?\s*$", How)] private static partial Regex Hello_();
    [GeneratedRegex(@"^\s*(?:dear|hi|hello|hey|salam\s+sejahtera|assalam\w*|வணக்கம்)(?:\s[^,.!?\n]{1,40})?,\s+(?=\S)", How)] private static partial Regex Hello2();
    [GeneratedRegex(@"^\s*(?:(?:best|kind|warm|with\s+(?:best|kind|warm))?\s*regards|yours\s+(?:sincerely|faithfully|truly)|sincerely|cheers|thanks?(?:\s+you)?(?:\s+and\s+regards)?|many\s+thanks|sekian(?:,?\s*terima\s+kasih)?|terima\s+kasih|yang\s+(?:benar|ikhlas|menjalankan\s+tugas)|salam\s+hormat|நன்றி|அன்புடன்|இப்படிக்கு)(?:[\s,.!]*$|\s*,\s*" + HisName + "$)", How)] private static partial Regex Bye_();
    /// <summary>"Best regards, Omar" in one line, and not "Thanks, we come at three".</summary>
    private const string HisName = @"(?-i:\p{Lu}[\p{L}\p{M}'’.-]*(?:\s+(?:bin|binti|a/l|a/p|\p{Lu}[\p{L}\p{M}'’.-]*)){0,4})\s*";
    /// <summary>The same behind the last sentence.</summary>
    [GeneratedRegex(@"(?<=[.!?])\s+(?:(?:best|kind|warm)\s+regards|regards|(?:yours\s+)?sincerely|sekian,?\s+terima\s+kasih)[\s,.]*(?:" + HisName + ")?$", How)] private static partial Regex Bye2();
    [GeneratedRegex(@"\A(?:Not sent|Tidak dihantar|அனுப்பப்படவில்லை|The connection broke)[^\n]*\n+\*\*(?<s>[^\n]+)\*\*\n")] private static partial Regex Kept();
    [GeneratedRegex(@"\A(?:[^\n]{0,120}\n+)?\W*(?:Subject|Subjek|Perkara|பொருள்)\W*:\W*(?<s>[^\n]+)\n", How)] private static partial Regex SubjectLine();
}
