using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <summary>
/// Carries out a plain order without any AI. The names are looked up on the disk, the watcher looks at the deed as always, the rules and the tap stand behind it as always, and the answer is written by code.
/// </summary>
public sealed partial class Agent
{
    private static readonly string[] Similar = ["Similar names", "Nama yang serupa", "ஒத்த பெயர்கள்"], NotDone = ["That was not done", "Itu tidak dilakukan", "அது செய்யப்படவில்லை"];
    private const string Itself = "PC Remote itself, no AI needed";

    /// <param name="Args">What the tool gets, with whole paths.</param>
    /// <param name="Said">What the owner reads when it is done: English, Malay, Tamil.</param>
    /// <param name="More">The same once more for each other thing, such as a second folder.</param>
    private sealed record Way(string Tool, JsonObject Args, string[] Said, IReadOnlyList<JsonObject>? More = null);
    /// <param name="Why">Why it cannot be done as he said: English, Malay, Tamil.</param>
    /// <param name="Near">A search for things with a similar name, so that he sees what there is.</param>
    private sealed record NoWay(string[] Why, string? Near = null);

    /// <returns>The box it belongs to, or null when the AI has to do it.</returns>
    private async Task<string?> DirectAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, IReadOnlyList<string> limits, IReadOnlyList<string> trouble, CancellationToken stop)
    {
        // "Copy a.txt to my desktop. Don't delete anything." The second sentence is a limit, and the watcher holds it.
        var order = Orders.Of(lines[^1].Text).All is { Count: 1 } only ? only[0].Text : lines[^1].Text;
        // Asked to copy passwords.txt, the small model once read another file and gave its words out as those of passwords.txt. Whoever names such a file gets his answer from code.
        if (Closed(order) is { } shut)
        {
            (turn.Brain, turn.OnMain) = (Itself, false);
            turn.Write(Secret(shut)[AgentPrompts.Language(order) switch { "Malay" => 1, "Tamil" => 2, _ => 0 }]);
            return Shut;
        }
        if (PlainOrder.Of(order) is not { Count: > 0 } readings) return null;
        turn.State("Looking for the names on the disk");
        var found = new List<object>();
        foreach (var r in readings.Take(4)) if (await ResolveAsync(r, order, lines, stop) is { } one) found.Add(one);
        // Two readings that both fit are none.
        var one_ = found.OfType<Way>().ToList() is { Count: 1 } single ? single[0] : found.Count == 1 ? found[0] : null;
        if (one_ is null) return null;
        var language = AgentPrompts.Language(order) switch { "Malay" => 1, "Tamil" => 2, _ => 0 };
        var box = one_ is Way { Tool: "give_file" } ? "files" : "change";
        (turn.Brain, turn.OnMain) = (Itself, false);
        var run = new Run(this, turn, lines, box, limits, trouble);
        if (one_ is NoWay no)
        {
            var near = no.Near is null ? [] : await run.NearAsync(no.Near, stop);
            turn.Write(no.Why[language] + (near.Count == 0 ? "" : $" {Similar[language]}: {string.Join(", ", near)}."));
            return box;
        }
        var way = (Way)one_;
        foreach (var args in (IReadOnlyList<JsonObject>)[way.Args, .. way.More ?? []])
            if (await run.DoAsync(way.Tool, args, stop) is { } why) { turn.Write($"{NotDone[language]}: {why.TrimEnd('.')}."); return box; }
        turn.Write(way.Said[language]);
        return box;
    }

    /// <summary>He named a closed file. That was answered, and nothing of it was done.</summary>
    private const string Shut = "closed";
    private static string[] Secret(string name) => [$"“{name}” looks like something secret. Such files are closed to the AI and to orders in the chat, so it was neither read nor changed. You can reach it yourself on the page Files.", $"“{name}” nampak seperti sesuatu yang rahsia. Fail begitu tertutup kepada AI dan arahan dalam sembang, jadi ia tidak dibaca dan tidak diubah. Anda boleh membukanya sendiri di halaman Files.", $"“{name}” ரகசியமானது போல் உள்ளது. அத்தகைய கோப்புகள் AI க்கும் உரையாடல் கட்டளைகளுக்கும் மூடப்பட்டுள்ளன, எனவே அது படிக்கப்படவும் மாற்றப்படவும் இல்லை. Files பக்கத்தில் நீங்களே அதைத் திறக்கலாம்."];

    /// <summary>The closed file that he names, when his order is about that file: ".env", "passwords.txt", "id_rsa". Null for a question such as "what is the password of the bank", which names no file.</summary>
    internal static string? Closed(string order)
    {
        var said = Watch.Names(order).Concat(Token().Matches(order).Select(m => m.Value.Trim('.', ',', '?', '!', ':', ';') is var t && m.Value.StartsWith('.') ? "." + t : m.Value.Trim('.', ',', '?', '!', ':', ';'))).Where(PathRules.NamesClosedFile).ToList();
        if (said.Count == 0) return null;
        // A question about another file that only speaks of this one is for the AI.
        var others = Watch.Names(order).Where(n => Path.HasExtension(n) && !PathRules.NamesClosedFile(n)).ToList();
        return others.Count == 0 || (Wishes.Of(order) & (Wish.Copy | Wish.Move | Wish.Delete | Wish.Edit)) != 0 ? said[0] : null;
    }
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\p{L}\d/\\])(?:\.[a-z][\w.-]*|id_[a-z0-9]+(?:\.pub)?|[\w-]+(?:\.[\w-]+)*\.[a-z0-9]{1,8})(?![\w])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)] private static partial System.Text.RegularExpressions.Regex Token();

    private async Task<object?> ResolveAsync(PlainOrder p, string order, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        if (p.Deed == Deed.Undo) return new Way("undo", [], ["The last change was taken back.", "Perubahan terakhir sudah dibatalkan.", "கடைசி மாற்றம் திரும்பப் பெறப்பட்டது."]);
        var (in_, sure) = await PlaceAsync(p.In, lines, stop);
        if (!sure) return null;
        var home = in_ ?? "documents";
        string Under(string place, string name) => place.TrimEnd('/', '\\') + "/" + name;
        string Names() => string.Join(", ", p.Names);

        if (p.Deed == Deed.Folder)
        {
            foreach (var n in p.Names)
            {
                if (await doer.ExactAsync(n, home, stop) is not { } there) return null;
                if (there.Any(h => h.Path.Replace('\\', '/').EndsWith("/" + Under(home, n).Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase))) return new NoWay([$"“{n}” is in {Shown(home)} already, so nothing was made.", $"“{n}” sudah ada dalam {Shown(home)}, jadi tiada apa yang dibuat.", $"“{n}” {Shown(home)} இல் ஏற்கனவே உள்ளது."]);
            }
            var all = p.Names.Select(n => new JsonObject { ["folder"] = Under(home, n) }).ToList();
            var one = p.Names.Count == 1;
            return new Way("make_folder", all[0], [$"The {(one ? $"folder {Names()} is" : $"folders {Names()} are")} there now, in {Shown(home)}.", $"Folder {Names()} sudah dibuat dalam {Shown(home)}.", $"{Names()} {(one ? "கோப்புறை" : "கோப்புறைகள்")} {Shown(home)} இல் உருவாக்கப்பட்டன."], [.. all.Skip(1)]);
        }
        if (p.Deed == Deed.Write)
        {
            if (await doer.ExactAsync(p.Names[0], home, stop) is not { } there) return null;
            if (there.Any(h => Path.GetFileName(h.Path).Equals(p.Names[0], StringComparison.OrdinalIgnoreCase))) return new NoWay([$"There is a file called “{p.Names[0]}” already, so nothing was written. Say “replace it” if you want a new one in its place, or give me another name.", $"Fail “{p.Names[0]}” sudah ada, jadi tiada apa yang ditulis. Kata “ganti” jika mahu yang baru, atau beri nama lain.", $"“{p.Names[0]}” என்ற கோப்பு ஏற்கனவே உள்ளது, எனவே எதுவும் எழுதப்படவில்லை."]);
            return new Way("write_file", new JsonObject { ["file"] = Under(home, p.Names[0]), ["text"] = p.Text }, [$"“{p.Names[0]}” is written, in {Shown(home)}.", $"“{p.Names[0]}” sudah ditulis dalam {Shown(home)}.", $"“{p.Names[0]}” {Shown(home)} இல் எழுதப்பட்டது."]);
        }

        // Everything else is done to things that are there. Each name has to be exactly one thing.
        var paths = new List<string>();
        foreach (var name in p.Names)
        {
            // "There is none" would not be the truth: code does not even look for these.
            if (PathRules.SoundsClosed(name)) return new NoWay(Secret(name));
            if (await doer.ExactAsync(name, in_, stop) is not { } hits) return null;
            // Several words without quotes may be more than a name, such as "the last line of a.txt". Then the AI reads the sentence.
            if (hits.Count == 0 && name.Contains(' ', StringComparison.Ordinal) && !Watch.Names(Orders.Mask(order)).Contains(name, StringComparer.OrdinalIgnoreCase) && !order.Contains($"\"{name}\"", StringComparison.Ordinal) && !order.Contains($"“{name}”", StringComparison.Ordinal) && !order.Contains($"'{name}'", StringComparison.Ordinal)) return null;
            if (hits.Count == 0) return new NoWay([$"There is no file or folder called “{name}”{(in_ is null ? "" : $" in {Shown(in_)}")} that I may use, so nothing was done.", $"Tidak ada fail atau folder bernama “{name}”{(in_ is null ? "" : $" dalam {Shown(in_)}")} yang boleh saya guna, jadi tiada apa yang dibuat.", $"“{name}” என்ற கோப்பு அல்லது கோப்புறை இல்லை, எனவே எதுவும் செய்யப்படவில்லை."], Path.HasExtension(name) ? Path.GetFileNameWithoutExtension(name) : name);
            if (hits.Count > 1)
            {
                var list = string.Join("\n", hits.Take(8).Select(h => $"- {Shown(h.Path)}"));
                return new NoWay([$"There are {hits.Count} things called “{name}”, so nothing was done. Tell me which one you mean:\n{list}", $"Ada {hits.Count} yang bernama “{name}”, jadi tiada apa yang dibuat. Yang mana satu?\n{list}", $"“{name}” என்ற பெயரில் {hits.Count} உள்ளன, எனவே எதுவும் செய்யப்படவில்லை. எது என்று சொல்லுங்கள்:\n{list}"]);
            }
            paths.Add(hits[0].Path);
        }
        JsonArray All() => new([.. paths.Select(x => (JsonNode)x)]);
        switch (p.Deed)
        {
            case Deed.Copy or Deed.Move:
                var (to, known) = await PlaceAsync(p.To, lines, stop);
                if (!known || to is null) return null;
                // The stroke at the end says that a folder is meant, also when it has to be made first.
                var args = new JsonObject { ["items"] = All(), ["to"] = to.TrimEnd('/', '\\') + "/" };
                return p.Deed == Deed.Copy ? new Way("copy_items", args, [$"Copied {Names()} to {Shown(to)}.", $"{Names()} sudah disalin ke {Shown(to)}.", $"{Names()} {Shown(to)} க்கு நகலெடுக்கப்பட்டது."])
                    : new Way("move_items", args, [$"Moved {Names()} to {Shown(to)}.", $"{Names()} sudah dipindahkan ke {Shown(to)}.", $"{Names()} {Shown(to)} க்கு நகர்த்தப்பட்டது."]);
            case Deed.Rename:
                // "Rename notes.txt to meeting notes": the ending stays what it was.
                var name = p.To! + (Path.HasExtension(paths[0]) && !Path.HasExtension(p.To) ? Path.GetExtension(paths[0]) : "");
                var place = Path.GetDirectoryName(paths[0])!;
                if (await doer.ExactAsync(name, place, stop) is not { } taken) return null;
                if (taken.Any(h => Path.GetFileName(h.Path).Equals(name, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(h.Path) == place && !h.Path.Equals(paths[0], StringComparison.OrdinalIgnoreCase))) return new NoWay([$"There is something called “{name}” in that place already, so nothing was renamed.", $"Sudah ada “{name}” di situ, jadi nama tidak ditukar.", $"“{name}” ஏற்கனவே அங்கே உள்ளது, எனவே பெயர் மாற்றப்படவில்லை."]);
                return new Way("move_items", new JsonObject { ["items"] = All(), ["to"] = Path.Combine(place, name) }, [$"“{p.Names[0]}” is now called “{name}”.", $"“{p.Names[0]}” kini bernama “{name}”.", $"“{p.Names[0]}” இன் பெயர் இப்போது “{name}”."]);
            case Deed.Delete:
                return new Way("delete_items", new JsonObject { ["items"] = All() }, [$"Deleted {Names()}. It can be brought back.", $"{Names()} sudah dipadam. Ia boleh dikembalikan.", $"{Names()} நீக்கப்பட்டது. அதை மீட்டெடுக்க முடியும்."]);
            case Deed.Add:
                var more = new JsonObject { ["file"] = paths[0], ["text"] = p.Text };
                if (p.Start) more["where"] = "start";
                return new Way("add_to_file", more, [$"Added to {p.Names[0]}: {Brief(p.Text!)}", $"Ditambah ke {p.Names[0]}: {Brief(p.Text!)}", $"{p.Names[0]} இல் சேர்க்கப்பட்டது: {Brief(p.Text!)}"]);
            case Deed.Open:
                return new Way("open_item", new JsonObject { ["item"] = paths[0] }, [$"{p.Names[0]} is open on the PC.", $"{p.Names[0]} sudah dibuka di PC.", $"{p.Names[0]} கணினியில் திறக்கப்பட்டது."]);
            case Deed.Give:
                return new Way("give_file", new JsonObject { ["file"] = paths[0] }, [$"Here is {p.Names[0]}. Tap it to put it on your phone.", $"Ini {p.Names[0]}. Tekan untuk simpan di telefon.", $"இதோ {p.Names[0]}. உங்கள் தொலைபேசியில் சேமிக்க தட்டவும்."]);
            default: return null;
        }
    }

    /// <returns>Sure is false when code cannot tell which place he means. Then the AI looks for it.</returns>
    private async Task<(string? Place, bool Sure)> PlaceAsync(string? said, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        if (said is null) return (null, true);
        if (said == PlainOrder.Last)
        {
            foreach (var l in lines.Reverse().Where(l => l.Data is not null))
                if (JsonNode.Parse(l.Data!) is JsonObject d && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false && d["call"] is JsonObject c)
                    if (d["tool"]?.GetValue<string>() switch { "make_folder" => c["folder"], "copy_items" or "move_items" => c["to"], _ => null } is JsonValue v && v.TryGetValue<string>(out var at)) return (at, true);
            return (null, false);
        }
        var parts = said.Split('/', '\\');
        if (Named.Contains(parts[0])) return (said, true);
        if (parts.Length > 1) return (null, false);
        return await doer.ExactAsync(said, null, stop) is { } hits && hits.Where(h => h.Folder).ToList() is { Count: 1 } one ? (one[0].Path, true) : (null, false);
    }
    private static readonly HashSet<string> Named = ["documents", "desktop", "downloads", "pictures", "videos", "music"];
    private static string Brief(string s) { var one = s.ReplaceLineEndings(" ").Trim(); return one.Length > 200 ? one[..199] + "…" : one; }
    /// <summary>"C:\Users\Omar\Documents\Archive" is "Documents/Archive" for him.</summary>
    private static string Shown(string path)
    {
        var parts = path.TrimEnd('/', '\\').Split('/', '\\');
        if (parts.Length == 1 || Named.Contains(parts[0])) return char.ToUpperInvariant(path[0]) + path[1..].TrimEnd('/', '\\');
        var from = Array.FindIndex(parts, x => Named.Contains(x.ToLowerInvariant()));
        return from >= 0 ? string.Join('/', parts[from..]) : string.Join('/', parts.TakeLast(3));
    }
}
