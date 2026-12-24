using System.Globalization;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <summary>
/// Orders about reminders are carried out by code from the first word to the last. No AI reads the time, so none can get it wrong, and the answer always names the whole day and time that was set.
/// </summary>
public sealed partial class Agent
{
    private const string Own = "own", AskedWhen = "Not done. He was asked when.";

    /// <returns>The box it belongs to, or null when it is no order about reminders.</returns>
    private async Task<string?> RemindAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, IReadOnlyList<string> limits, CancellationToken stop)
    {
        if (reminders is null) return null;
        var text = lines[^1].Text;
        var l = (turn.Language ?? AgentPrompts.Language(text)) switch { "Malay" => 1, "Tamil" => 2, _ => 0 };
        string T(string en, string ms, string ta) => l switch { 1 => ms, 2 => ta, _ => en };
        var now = reminders.Now;
        var orders = ReminderOrder.All_(text, now);
        if (orders.Count == 0)
        {
            // "When shall I remind you?" "Tomorrow at 9."
            if (Asked(lines) is not { } open || ReminderOrder.OnlyWhen(text, now) is not { } when) return null;
            orders = [new ReminderOrder(Remind.Set, open, when)];
        }
        (turn.Brain, turn.OnMain) = (Itself, false);
        var said = new List<string>();
        foreach (var o in orders)
        {
            var line = await OneReminderAsync(turn, lines, o, l, now, stop);
            if (line.Length > 0) said.Add(line);
        }
        // He would wait for an alert that never comes.
        if (orders.Any(o => o.Kind is Remind.Set or Remind.Change or Remind.Again) && turn.Steps.Any(s => s.Data["undo"] is not null) && alerts?.View().On == false)
            said.Add(T("Alerts are off on your phone, so nothing will ring. Turn them on: page PC, “Turn on alerts”.", "Makluman di telefon anda dimatikan, jadi tiada apa yang akan berbunyi. Hidupkan di halaman PC, “Turn on alerts”.", "உங்கள் தொலைபேசியில் அறிவிப்புகள் அணைக்கப்பட்டுள்ளன, எனவே எதுவும் ஒலிக்காது. PC பக்கத்தில் “Turn on alerts” என்பதை இயக்குங்கள்."));
        turn.Write(string.Join("\n\n", said));
        return Own;

        async Task<string> OneReminderAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, ReminderOrder o, int l, DateTime now, CancellationToken stop)
        {
            var waiting = reminders.Waiting();
            switch (o.Kind)
            {
                case Remind.List:
                    var due = reminders.All().Where(r => r.State == "due" && r.Every is null).ToList();
                    if (waiting.Count + due.Count == 0) return T("You have no reminders.", "Anda tiada peringatan.", "உங்களுக்கு நினைவூட்டல்கள் எதுவும் இல்லை.");
                    return string.Join('\n', waiting.Select((r, i) => $"{i + 1}. {Reminders.Say(r.Clock, l)}{(r.Every is null ? "" : $" ({Reminders.Often(r.Every, l)})")}: {r.Text}"))
                        + (due.Count == 0 ? "" : $"\n\n{T("Already due", "Sudah tiba", "நேரம் வந்துவிட்டது")}:\n" + string.Join('\n', due.Select(r => $"- {Reminders.Say(r.Clock, l)}: {r.Text}")));
                case Remind.Cancel:
                {
                    var all = reminders.All();
                    if (all.Count == 0) return T("You have no reminders.", "Anda tiada peringatan.", "உங்களுக்கு நினைவூட்டல்கள் எதுவும் இல்லை.");
                    var hit = o.All ? all : Find(all, waiting, o, lines);
                    if (hit.Count == 0) return T("I found no such reminder. You have", "Saya tidak jumpa peringatan itu. Anda ada", "அப்படி ஒரு நினைவூட்டல் இல்லை. உங்களிடம் உள்ளவை") + ":\n" + Listed(waiting, l);
                    if (hit.Count > 1 && !o.All) return T("Which one? Say its number, for example “delete reminder 2”.", "Yang mana satu? Sebut nombornya, contohnya “padam peringatan 2”.", "எது? அதன் எண்ணைச் சொல்லுங்கள், எ.கா. “delete reminder 2”.") + "\n" + Listed(waiting, l, hit);
                    var gone = await SetAsync("cancel_reminder", new JsonObject { ["which"] = string.Join(',', hit.Select(h => h.Id)), ["text"] = hit.Count == 1 ? hit[0].Text : $"{hit.Count} reminders" });
                    return gone ?? (hit.Count == 1 ? $"{T("Deleted", "Dipadam", "நீக்கப்பட்டது")}: {hit[0].Text} ({Reminders.Say(hit[0].Clock, l)})." : T($"All {hit.Count} reminders are deleted.", $"Semua {hit.Count} peringatan dipadam.", $"{hit.Count} நினைவூட்டல்களும் நீக்கப்பட்டன."));
                }
                case Remind.Change:
                {
                    var hit = Find(waiting, waiting, o, lines);
                    if (hit.Count == 0) return waiting.Count == 0 ? T("You have no reminders.", "Anda tiada peringatan.", "உங்களுக்கு நினைவூட்டல்கள் எதுவும் இல்லை.") : T("I found no such reminder. You have", "Saya tidak jumpa peringatan itu. Anda ada", "அப்படி ஒரு நினைவூட்டல் இல்லை. உங்களிடம் உள்ளவை") + ":\n" + Listed(waiting, l);
                    if (hit.Count > 1) return T("Which one? Say its number, for example “move reminder 2 to 5 pm”.", "Yang mana satu? Sebut nombornya.", "எது? அதன் எண்ணைச் சொல்லுங்கள்.") + "\n" + Listed(waiting, l, hit);
                    // "To 10" keeps the day that it has.
                    var at = o.At!;
                    // From nine in the morning "to 11" is eleven in the morning.
                    if (at is { Half: true, At: { } h } && Math.Abs((h.AddHours(12).TimeOfDay - hit[0].Clock.TimeOfDay).TotalHours) < Math.Abs((h.TimeOfDay - hit[0].Clock.TimeOfDay).TotalHours) && (at.HasDay ? h.Date + h.AddHours(12).TimeOfDay : hit[0].Clock.Date + h.AddHours(12).TimeOfDay) is var other && other > now) at = at with { At = other };
                    if (at is { HasDay: false, At: { } t, Guessed: false } && hit[0].Clock.Date.Add(t.TimeOfDay) is var same && same > now) at = at with { At = same };
                    // "To Friday" keeps the time that it has.
                    else if (at is { HasDay: true, Guessed: true, At: { } d } && d.Date.Add(hit[0].Clock.TimeOfDay) is var then && then > now) at = at with { At = then, Guessed = false };
                    if (Wrong(at) is { } why) return why;
                    var moved = await SetAsync("move_reminder", new JsonObject { ["which"] = hit[0].Id, ["at"] = Stamp(at.At!.Value), ["every"] = Reminders.Code(at.Every), ["text"] = hit[0].Text });
                    return moved ?? $"{T("Moved. I will remind you on", "Diubah. Saya akan ingatkan anda pada", "மாற்றப்பட்டது. நினைவூட்டும் நேரம்")} {Reminders.Say(at.At!.Value, l)}{Often(at.Every ?? hit[0].Every)}: {hit[0].Text}.{Took(at)}";
                }
                case Remind.Again:
                {
                    // "Snooze", "remind me again in 10 minutes": the one that came last.
                    if (reminders.All().Where(r => r.State == "due").OrderByDescending(r => r.Told ?? r.At).FirstOrDefault() is not { } last) return T("No reminder has come lately. What shall I remind you of?", "Tiada peringatan yang baru tiba. Apa yang perlu saya ingatkan?", "சமீபத்தில் எந்த நினைவூட்டலும் வரவில்லை. எதை நினைவூட்ட வேண்டும்?");
                    if (Wrong(o.At!) is { } why) return why;
                    var again = await SetAsync("set_reminder", new JsonObject { ["about"] = last.Text, ["at"] = Stamp(o.At!.At!.Value) });
                    return again ?? $"{T("I will remind you again on", "Saya akan ingatkan sekali lagi pada", "மீண்டும் நினைவூட்டும் நேரம்")} {Reminders.Say(o.At!.At!.Value, l)}: {last.Text}.{Took(o.At!)}";
                }
                default:
                {
                    // "Two weeks before the tenancy ends": that day stands in one of his files.
                    var found = "";
                    if (o.Two is null && o.About.Length > 3 && (o.At is null || !o.At.HasDay && o.At.Every is null) && ReminderOrder.HangsOn(o.About, o.At is not null) is { } hangs)
                    {
                        var (day, from) = await DayOfAsync(turn, lines, hangs.Event, limits, stop);
                        if (day is not { } d) return Missing(T($"I found no single clear day for this in your files: {hangs.Event}. When shall I remind you?", $"Saya tidak jumpa satu tarikh yang jelas dalam fail anda untuk ini: {hangs.Event}. Bila patut saya ingatkan anda?", $"இதற்கான தெளிவான ஒரு நாள் உங்கள் கோப்புகளில் இல்லை: {hangs.Event}. எப்போது நினைவூட்ட வேண்டும்?"), hangs.Deed, ask: true);
                        var at_ = d.AddMonths(hangs.Months).AddDays(hangs.Days).ToDateTime(o.At is { At: { } hour } ? TimeOnly.FromDateTime(hour) : new TimeOnly(9, 0));
                        o = o with { About = hangs.Deed, Event = false, At = new Moment(0, 0, at_ > now ? at_ : null, null, o.At is null, at_ > now ? null : at_, HasDay: true) };
                        found = " " + T($"The day itself is {Reminders.Say(d.ToDateTime(TimeOnly.MinValue)).Split(", ")[0]}, {d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}{(from is null ? "" : $", as it stands in {from}")}.", $"Hari itu sendiri ialah {d.ToString("d/M/yyyy", CultureInfo.InvariantCulture)}{(from is null ? "" : $", seperti dalam {from}")}.", $"அந்த நாள்: {d.ToString("d.M.yyyy", CultureInfo.InvariantCulture)}{(from is null ? "" : $" ({from})")}.");
                        if (Wrong(o.At) is { } late) return Missing(late + found, o.About, ask: true);
                    }
                    if (o.Two is { } two) return Missing(T("I see more than one time in that and do not want to guess", "Saya nampak lebih daripada satu masa dan tidak mahu meneka", "அதில் ஒன்றுக்கு மேற்பட்ட நேரங்கள் உள்ளன, நான் ஊகிக்க விரும்பவில்லை") + ": " + string.Join(" / ", two.Select(m => text.Trim()[m.Index..m.End].Trim())) + ". " + T("Please say first when, and then what: “Remind me tomorrow at 9 to …”.", "Sila sebut dahulu bila, kemudian apa: “Ingatkan saya esok pukul 9 pagi untuk …”.", "முதலில் எப்போது, பிறகு என்ன என்று சொல்லுங்கள்: “நாளை காலை 9 மணிக்கு … நினைவூட்டு”."), "", ask: false);
                    if (o.Event) return Missing(T("I can remind you at a time, but not when something happens. Please give me a time.", "Saya boleh ingatkan pada satu masa, tetapi bukan apabila sesuatu berlaku. Sila beri masa.", "ஒரு நேரத்தில் நினைவூட்ட முடியும், ஆனால் ஏதாவது நடக்கும்போது முடியாது. ஒரு நேரம் சொல்லுங்கள்."), o.About, ask: false);
                    if (o.About.Length < 2) return Missing(T("What shall I remind you of?", "Apa yang perlu saya ingatkan?", "எதை நினைவூட்ட வேண்டும்?"), "", ask: false);
                    if (o.At is null) return Missing(T("When shall I remind you?", "Bila patut saya ingatkan anda?", "எப்போது நினைவூட்ட வேண்டும்?") + $" ({o.About})", o.About, ask: true);
                    if (Wrong(o.At) is { } why) return Missing(why, o.About, ask: true);
                    var about = char.ToUpper(o.About[0], CultureInfo.InvariantCulture) + o.About[1..];
                    var no = await SetAsync("set_reminder", new JsonObject { ["about"] = about, ["at"] = Stamp(o.At.At!.Value), ["every"] = Reminders.Code(o.At.Every) });
                    return no ?? $"{T("I will remind you on", "Saya akan ingatkan anda pada", "நினைவூட்டும் நேரம்")} {Reminders.Say(o.At.At!.Value, l)}{Often(o.At.Every)}: {about}{(about[^1] is '.' or '!' or '?' ? "" : ".")}{found}{Took(o.At)}";
                }
            }
        }

        string Often(Every? e) => e is null ? "" : $", {T("and then", "dan kemudian", "பிறகு")} {Reminders.Often(e, l)}";
        // What he did not say is told him, so that a wrong guess does not stay hidden.
        string Took(Moment m) => m.Guessed ? " " + T($"You named no exact time, so I took {m.At:HH:mm}.", $"Anda tidak sebut masa yang tepat, jadi saya ambil {m.At:HH:mm}.", $"சரியான நேரம் சொல்லாததால் {m.At:HH:mm} எடுத்துக்கொண்டேன்.") : "";
        string? Wrong(Moment m) => m.OnlyToday ? T("At what time today?", "Pukul berapa hari ini?", "இன்று எத்தனை மணிக்கு?") : m.At is null ? T($"{Reminders.Say(m.Over!.Value)} is over already. When shall I remind you?", $"{Reminders.Say(m.Over!.Value, 1)} sudah berlalu. Bila patut saya ingatkan anda?", $"{Reminders.Say(m.Over!.Value, 2)} கடந்துவிட்டது. எப்போது நினைவூட்ட வேண்டும்?") : null;
        string Missing(string answer, string about, bool ask)
        {
            turn.Did(T("No reminder was set yet", "Peringatan belum ditetapkan", "நினைவூட்டல் இன்னும் அமைக்கப்படவில்லை"), Data([], new JsonObject { ["about"] = about, ["ask"] = ask }, "set_reminder", new Outcome("", AskedWhen, 0, [], null)));
            return answer;
        }
        // Past the judge, the log and, where he wants to be asked each time, his tap. Null when it is done.
        async Task<string?> SetAsync(string tool, JsonObject args)
        {
            foreach (var k in args.Where(a => a.Value is null).Select(a => a.Key).ToList()) args.Remove(k);
            var call = ToolBook.Check(tool, args);
            var o = await doer.DoAsync(turn, call, outside: false, 0, 0, stop, sure: true);
            turn.Did(o.Line, Data(call.Args, call.Args, tool, o));
            return o.Result.StartsWith("Not done", StringComparison.Ordinal) ? $"{NotDone[l]}: {o.Line.TrimEnd('.')}." : null;
        }
    }

    /// <summary>On which day something is, out of his files: asked in the same way as any question of his, with the same checks. Only one clear day counts.</summary>
    private async Task<(DateOnly? Day, string? From)> DayOfAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, string what, IReadOnlyList<string> limits, CancellationToken stop)
    {
        var one = turn.Part();
        (one.Brain, one.OnMain, one.Language) = (turn.Brain, turn.OnMain, "English");
        try { await new Run(this, one, [.. lines.SkipLast(1), new ChatLine(0, "you", $"On which date is this: {what}? Give the day, the month and the year.", lines[^1].At, null)], "files", limits, []).GoAsync(stop); }
        catch (ModelException) { return (null, null); }
        // That day was found by an AI, and the page says so.
        (turn.Brain, turn.OnMain) = (one.Brain, one.OnMain);
        var answer = one.Answer.ToString();
        var days = FactReader.Of(answer).Select(f => f.Whole).OfType<DateOnly>().Distinct().ToList();
        // What stands nowhere in what was read is no day to be reminded on.
        if (days is not [var day] || one.Proof?["missing"] is JsonArray { Count: > 0 }) return (null, null);
        return (day, one.Proof?["lines"] is JsonArray { Count: > 0 } proof && proof[0]?["from"]?.GetValue<string>() is { } from && from != Proof.WorkedOut ? from : null);
    }

    private static string Stamp(DateTime at) => at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private static string Listed(IReadOnlyList<Reminder> all, int l, IReadOnlyList<Reminder>? only = null) => string.Join('\n', all.Select((r, i) => (r, i)).Where(x => only is null || only.Any(o => o.Id == x.r.Id)).Select(x => $"{x.i + 1}. {Reminders.Say(x.r.Clock, l)}{(x.r.Every is null ? "" : $" ({Reminders.Often(x.r.Every, l)})")}: {x.r.Text}"));

    /// <summary>What he was asked about last, when the question was only when.</summary>
    private static string? Asked(IReadOnlyList<ChatLine> lines)
    {
        var before = lines.SkipLast(1).ToList();
        var from = before.FindLastIndex(l => l.Who == "you");
        return before.Skip(from + 1).Where(l => l is { Who: "did", Data: not null }).Select(l => JsonNode.Parse(l.Data!) as JsonObject).LastOrDefault() is { } d && d["tool"]?.GetValue<string>() == "set_reminder" && d["result"]?.GetValue<string>() == AskedWhen && d["call"]?["ask"]?.GetValue<bool>() == true ? d["call"]!["about"]!.GetValue<string>() : null;
    }

    /// <summary>Which reminder he means: by its number in the list, by his words, or the last one that he spoke of.</summary>
    private static List<Reminder> Find(IReadOnlyList<Reminder> all, IReadOnlyList<Reminder> numbered, ReminderOrder o, IReadOnlyList<ChatLine> lines)
    {
        if (o.Number is { } n) return n >= 1 && n <= numbered.Count ? [numbered[n - 1]] : [];
        var words = o.About.Split([' ', ',', '"', '“', '”'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 && !AgentPrompts.IsSmallWord(w)).ToList();
        if (words.Count > 0)
        {
            var ranked = all.Select(r => (r, Hits: words.Count(w => r.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))).Where(x => x.Hits > 0).ToList();
            // Every word has to fit. "The reminder about Azlan and the crane" is not the one about Azlan alone.
            return [.. ranked.Where(x => x.Hits == words.Count).Select(x => x.r)];
        }
        if (all.Count == 1) return [all[0]];
        // "Cancel that reminder": the one that was set last in this chat.
        var last = lines.SkipLast(1).Where(l => l is { Who: "did", Data: not null }).Select(l => JsonNode.Parse(l.Data!) as JsonObject).LastOrDefault(d => d?["tool"]?.GetValue<string>() is "set_reminder" or "move_reminder" && d["undo"] is not null);
        var about = (last?["call"]?["about"] ?? last?["call"]?["text"])?.GetValue<string>();
        var those = all.Where(r => r.Text == about).ToList();
        return those.Count > 0 ? those : [.. all];
    }
}
