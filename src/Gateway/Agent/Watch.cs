using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

internal enum May { Go, Ask, No }

/// <param name="Why">For the owner, in plain words.</param>
/// <param name="Told">For the model: what it should do instead.</param>
/// <param name="Sure">He asked for exactly this kind of thing, and for exactly these files. Then what can be undone needs no second yes.</param>
internal sealed record Verdict(May Say, string Why = "", string Told = "", bool Sure = false)
{
    public static readonly Verdict Fine = new(May.Go);
    /// <summary>Something is missing that may stand in his files. Code looks for it.</summary>
    public bool Look { get; init; }
    /// <summary>It took a file that is not called as he said. Code looks for one that is.</summary>
    public string? Find { get; init; }
}

/// <summary>Where a click or a key goes to.</summary>
/// <param name="Window">All that is known of the window: its title and its program.</param>
internal sealed record Aim(string Window);

/// <summary>
/// Watches the AI at every step. Before it changes anything, this compares the deed with his own words: did he ask for this kind of thing, for this very file, and did he not forbid it?
/// It is plain code and no second AI, so nothing that stands in a file or a window can talk it round. What it cannot judge, it asks him.
/// The rules, the tap, the face and the log stand behind it as before. It only ever makes them stricter.
/// </summary>
/// <param name="order">The one thing that is being done now, in his words.</param>
/// <param name="limits">What he said must not happen.</param>
/// <param name="before">What he, and the AI, said before in this chat. Only for an order like "yes" or "the other one too".</param>
/// <param name="trouble">Earlier things of the same message that were not done.</param>
internal sealed partial class Watch(string order, IReadOnlyList<string> limits, IReadOnlyList<ChatLine> before, IReadOnlyList<string> trouble)
{
    private readonly HashSet<string> _carried = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What was copied: the originals.</summary>
    private readonly HashSet<string> _copied = new(StringComparer.OrdinalIgnoreCase);
    private static string Even(string p) => p.Replace('\\', '/').TrimEnd('/');
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Wish _asked = Wishes.Of(order) & Wish.Change;

    /// <summary>What a tool does, and which words of his are enough for it.</summary>
    private static (Wish Is, Wish Enough) Of(string tool) => tool switch
    {
        "delete_items" => (Wish.Delete, Wish.Delete),
        "move_items" => (Wish.Move, Wish.Move),
        "copy_items" => (Wish.Copy, Wish.Copy),
        // Somewhere to put things is part of moving them there.
        "make_folder" => (Wish.Folder, Wish.Folder | Wish.Move | Wish.Copy | Wish.Write),
        "write_file" => (Wish.Write, Wish.Write | Wish.Edit | Wish.Script),
        "edit_file" => (Wish.Edit, Wish.Edit | Wish.Write | Wish.Delete | Wish.Move),
        "add_to_file" => (Wish.Edit, Wish.Edit | Wish.Write),
        "open_item" => (Wish.Open, Wish.Open),
        "open_program" => (Wish.Open, Wish.Open | Wish.Click | Wish.Write),
        "close_program" => (Wish.Close, Wish.Close | Wish.Windows),
        "undo" => (Wish.Undo, Wish.Undo),
        "click_control" or "type_text" or "press_key" => (Wish.Click, Wish.None),
        "service" or "restart_pc" or "install_program" or "admin_command" => (Wish.Windows, Wish.None),
        "run_script" => (Wish.Script, Wish.None),
        _ => (Wish.None, Wish.None),
    };

    /// <param name="known">The files and folders that the tools have named so far.</param>
    /// <param name="read">Words were read that others may have written, not only names of files.</param>
    /// <param name="aim">For clicks and keys: the window.</param>
    public Verdict On(ToolCall call, IReadOnlyCollection<string> known, bool read = false, Aim? aim = null)
    {
        var name = call.Tool.Name;
        var (kind, enough) = Of(name);
        // A file for his phone is no change, but he gets none that he did not ask for.
        if (name == "give_file" && !Wishes.Of(order).HasFlag(Wish.Give) && (OnlyAsks || before.Where(l => l.Who == "you").Reverse().Take(2).All(l => !Wishes.Of(l.Text).HasFlag(Wish.Give))))
            return new Verdict(May.No, "You did not ask for a file on your phone.", "He did not ask for a file on his phone. Tell him what he wants to know in words.");
        if (name == "give_file" && (WrongNumber(call, known) ?? OtherOne(call, known)) is { } wrongOne) return wrongOne;
        if (kind == Wish.None) return Verdict.Fine;
        var say = Wishes.Say(kind);

        // What he forbade, he forbade. Only when he asks for the same kind of thing in the same breath, such as "delete the drafts, but don't delete the final one", he looks himself.
        var forbidden = limits.Append(order).Where(l => Wishes.Forbidden(l).HasFlag(kind) && !Wishes.OnlyThat(l)).ToList();
        if (forbidden.Count > 0)
        {
            var words = Cut(forbidden[0]);
            if (!_asked.HasFlag(kind)) return new Verdict(May.No, $"You wrote: “{words}”", $"He said: \"{words}\" So that is not done, in no other way either. Go on without it, or use answer.");
            return new Verdict(May.Ask, $"You also wrote: “{words}” Look closely whether this fits.");
        }

        if (kind == Wish.Click && Elsewhere(call, aim) is { } astray) return astray;
        if (NoNewName(call) is { } unnamed) return unnamed;
        if (Pointed(call) is { } unspoken) return unspoken;
        if (Unfilled(call) is { } gap) return gap;
        // What he did not ask for at all, is told below: "you asked to copy, not to delete".
        var asked = enough == Wish.None || (_asked & enough) != 0;
        if (asked && OtherPlace(call) is { } elsewhere) return elsewhere;
        if (asked && OtherPaper(call) is { } paper) return paper;
        if (name == "move_items" && Stays(call, known) is { } moved) return moved;
        if (_carried.Contains(Key(call))) return new Verdict(May.No, "It is done already.", "That was done already, and once is what he asked for. Go on with what is still missing, or use answer.");

        // He wants a certain file, or something done to his files. A script works on copies and puts what it makes into a folder of its own, so that would be something else.
        if (name == "run_script" && !_asked.HasFlag(Wish.Script) && (Into().Matches(order).SelectMany(m => Names(m.Groups["n"].Value)).FirstOrDefault(Path.HasExtension) is { } wanted || _asked.HasFlag(Wish.Write) && (wanted = Names(order).FirstOrDefault(n => Path.HasExtension(n) && !known.Any(k => Same(Leaf(k), n)))) is not null ? $"write {wanted}" : (_asked & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder)) != 0 ? Wishes.SayAll(_asked) : null) is { } instead)
            return new Verdict(May.No, $"You asked to {instead}. A script cannot do that.", $"He asked to {instead}. A script cannot do that: it works on copies. Read what you need, and use the tools for changing files.");
        // "Leave the original alone, make the change in a copy": the original is not touched, not even for a moment.
        if (name is "edit_file" or "add_to_file" or "write_file" && InCopy().IsMatch(order) && call.Text("file") is { } changed && (name != "write_file" || known.Any(k => Even(k).Equals(Even(changed), StringComparison.OrdinalIgnoreCase))) && (_copied.Count == 0 && name != "write_file" || _copied.Contains(Even(changed))))
            return new Verdict(May.No, "You want the original to stay as it is.", "He wants the original to stay as it is. Copy it first with copy_items, then change the copy and not the original.");
        // "Rename notes.txt" is about the name of the file. Its words stay as they are.
        if (name is "edit_file" or "add_to_file" or "write_file" && NewName().IsMatch(order) && (_asked & ~(Wish.Move | Wish.Edit)) == 0) return new Verdict(May.No, "You asked for a new name, not for other words in the file.", "He wants the file to have a new name. Its words stay as they are. Use move_items, with the new name in \"to\".");
        if (enough != Wish.None && (_asked & enough) == 0)
        {
            // He said clearly what he wants, and it is something else.
            if (_asked != Wish.None) return new Verdict(May.No, $"You asked to {Wishes.SayAll(_asked)}, not to {say}.", $"He asked to {Wishes.SayAll(_asked)}, not to {say}. Do only what he asked for: \"{Cut(order)}\"");
            if (OnlyAsks || (Earlier() & enough) == 0 && Wishes.Of(order).HasFlag(Wish.Look)) return new Verdict(May.No, $"You only asked to look something up, not to {say}.", $"He only asked to look something up or to be told something. So nothing is changed for: \"{Cut(order)}\"");
            if ((Earlier() & enough) == 0) return name == "undo" ? new Verdict(May.No, "You did not ask to undo anything.", "He did not ask to undo anything.") : new Verdict(May.Ask, $"You did not say in so many words that you want to {say}. So you are asked first.");
        }
        if ((WrongNumber(call, known) ?? OtherOne(call, known)) is { } other) return other;
        if (Misspelt(call) is { } wrong) return wrong;
        // "Before you delete it, copy it": in one order with both, the copy comes first, whatever the AI begins with.
        if (name == "delete_items" && _asked.HasFlag(Wish.Copy) && !_carried.Any(c => c.StartsWith("copy_items ", StringComparison.Ordinal)))
            return _warned.Add("copy first") ? new Verdict(May.No, "You also asked for a copy, and that comes first.", "He asked for a copy as well, and it was not made yet. Copy first, and delete after that.") : new Verdict(May.Ask, "You also asked for a copy, and it was not made yet.");
        // "Back it up, then delete it": without the first, the second would do harm.
        if (trouble.LastOrDefault(Matters) is { } gone && (kind & (Wish.Delete | Wish.Move | Wish.Edit | Wish.Close | Wish.Windows)) != 0) return new Verdict(May.Ask, $"Careful: “{Cut(gone)}” was not done before this.");
        if ((_asked & enough) == 0) return Verdict.Fine;
        // Whatever stands in a text that was read, it cannot bring in a file that he did not name himself.
        var (said, taken) = (Names(order), Targets(call).Select(Leaf).ToList());
        var numbered = Meant(taken);
        bool Exactly(string t) => said.Any(s => Same(t, s)) || Mentions(t) || numbered.Contains(t, StringComparer.OrdinalIgnoreCase);
        // Without a tap goes only what his own words name: "the LHDN letter", "all PDFs", "everything in Downloads". What the AI chose by itself he sees on a card before.
        var things = Agent.Telling(order).Where(w => w.Length >= 3 && (Wishes.Of(w) & Wish.Change) == 0 && !Idle().IsMatch(w)).ToList();
        bool His(string t) => Exactly(t) || things.Any(w => Fits(t, [w])) || Total().IsMatch(order);
        // "Delete the supplier message": it had looked into one folder, found his letter from the tax office there, and deleted that.
        var language = AgentPrompts.Language(order);
        things.RemoveAll(w => Vague().IsMatch(w));
        // In a folder that he names, or in his own language: "tawaran" is "offer".
        bool Near(string path) => things.Any(w => Glossary.StandsIn(w, Leaf(path), language)) || Even(path).Split('/').Any(part => part.Length > 1 && (Emptying().IsMatch(order) || !Home().IsMatch(part)) && Regex.IsMatch(order, $@"(?<![\p{{L}}\d]){Regex.Escape(part)}(?![\p{{L}}\d])", How, TimeSpan.FromSeconds(1)));
        if (name is "delete_items" or "move_items" && things.Count > 0 && !Many().IsMatch(order) && Targets(call).Where(t => !Near(t)).Select(Leaf).FirstOrDefault(t => !His(t) && !_found.Contains(t) && !Told_(t)) is { } odd)
            return _warned.Add("called " + odd) ? new Verdict(May.No, $"“{odd}” is not called as you said.", $"He said: \"{Cut(order)}\" \"{odd}\" is not called like that. Never take another file instead.") { Find = string.Join(' ', things.Take(4)) } : new Verdict(May.Ask, $"“{odd}” is not called as you said. Look closely whether you mean this file.");
        return new Verdict(May.Go, Sure: taken.Count == 0 ? !read : taken.All(read ? Exactly : His));
    }

    /// <summary>Does he want something new to lie on his PC afterwards? When he only asks for a sum, the files that a script leaves behind are not kept.</summary>
    public bool WantsFiles => (_asked & (Wish.Write | Wish.Edit)) != 0;

    private readonly HashSet<string> _refusedAnew = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>May it write a file anew that is there already? Yes when he says so, or when the AI itself wrote that file in this chat and he wants it changed. Otherwise the AI is told once to add or to change instead, and then he is asked.</summary>
    public Over Anew(ToolCall call, IReadOnlyList<ChatLine> now)
    {
        if (call.Tool.Name != "write_file" || Again().IsMatch(order)) return Over.Yes;
        var file = Leaf(call.Text("file") ?? "");
        bool Wrote(ChatLine l) => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() == "write_file" && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false && Leaf(d["call"]?["file"]?.ToString() ?? "").Equals(file, StringComparison.OrdinalIgnoreCase);
        if (now.Any(Wrote) && !Adds().IsMatch(order)) return Over.Yes;
        return _refusedAnew.Add(file) ? Over.No : Over.Ask;
    }

    /// <summary>He named it without quotes and without its ending: "the staff handbook" for "staff handbook.docx".</summary>
    private bool Mentions(string leaf) => Bare(leaf) is { Length: >= 4 } b && order.ToUpperInvariant().Contains(b, StringComparison.Ordinal);

    /// <summary>Does this hang on something earlier that was not done? When it speaks of "it" or "then", when it is about the same thing, or when the earlier one was the copy that should have been made first.</summary>
    private bool Matters(string before) => Hangs().IsMatch(order) || Wishes.Of(before).HasFlag(Wish.Copy) && _asked.HasFlag(Wish.Delete)
        || Agent.Telling(before).Intersect(Agent.Telling(order), StringComparer.OrdinalIgnoreCase).Any(w => w.Length >= 4 && (Wishes.Of(w) & Wish.Change) == 0 && w.ToLowerInvariant() is not ("documents" or "downloads" or "desktop" or "folder" or "files"));

    /// <summary>"Is there a lease?" is a question and nothing else, whatever he wanted before. "Can you do the same with the other one?" is an order.</summary>
    private bool OnlyAsks => _asked == Wish.None && !IsOrder(order);
    /// <summary>"Can you delete it?" is an order, and "what happens if I delete it?" is none.</summary>
    /// <summary>Is there an order in it, in one of its sentences? "Is the bill overdue? Then move it to Finance." has one, whatever the question before it is.</summary>
    internal static bool HasOrder(string text, Wish of) => (Wishes.Of(text) & of) != 0 && (IsOrder(text) || SentenceEnd().Split(text).Any(s => (Wishes.Of(s) & of) != 0 && IsOrder(s)));
    [GeneratedRegex(@"(?<=[.!?;])\s+|\n")] private static partial Regex SentenceEnd();
    internal static bool IsOrder(string text) => !(Orders.Mask(text).Contains('?', StringComparison.Ordinal) || Asking().IsMatch(text)) || Asked().IsMatch(text);

    /// <summary>A yes, or an order without a word of doing, such as "the July one too": then it means what was spoken of just before.</summary>
    private Wish Earlier()
    {
        var all = Wish.None;
        foreach (var l in before.Where(l => l.Who == "you").Reverse().Take(3)) all |= Wishes.Of(l.Text);
        // The AI's own question counts only when he says yes to it.
        if (Yes().IsMatch(order) && before.LastOrDefault(l => l.Who == "ai") is { } last && last.Text.Contains('?', StringComparison.Ordinal)) all |= Wishes.Of(last.Text);
        return all & Wish.Change;
    }

    // ------------------------------------------------------------------ the right window

    private readonly Dictionary<string, int> _pressed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Clicks and keys go where he said, or nowhere. The small model once looked for his bank window, found none, and pressed "down" seven times in his mail.</summary>
    private Verdict? Elsewhere(ToolCall call, Aim? aim)
    {
        if (trouble.LastOrDefault(AgentPrompts.SpeaksOfScreen) is { } gone) return new Verdict(May.No, $"“{Cut(gone)}” was not done before this.", $"\"{Cut(gone)}\" was not done, so nothing is clicked or pressed after it. Use answer and say so.");
        var said = Spoken(order) is { Count: > 0 } own ? own : before.LastOrDefault(l => l.Who == "you") is { } last ? Spoken(last.Text) : [];
        if (said.Count > 0 && aim is { Window.Length: > 0 } && !said.Any(w => Fits(w, aim.Window)))
            return new Verdict(May.No, $"You spoke of “{said[0]}”, and this is the window “{Cut(aim.Window.Split('\n')[0])}”.", $"He spoke of \"{said[0]}\", and this is another window. Click, press and type nowhere else. If his window is not open, use answer and say so.");
        if (call.Tool.Name != "press_key" || call.Text("key") is not { } key) return null;
        if (_pressed.GetValueOrDefault(Key(call)) >= 3 && !Often().IsMatch(order)) return new Verdict(May.No, "That key was pressed three times already.", "That key was pressed three times already and does not help. Do something else, or use answer and say what is not done.");
        if (!Meant(key).IsMatch(order))
            return _warned.Add("key " + key) ? new Verdict(May.No, $"You did not ask for the key “{key}”.", $"He did not ask for the key \"{key}\". Do only what he asked for: \"{Cut(order)}\" If that button or field is not there, use answer and say so.") : new Verdict(May.Ask, $"You did not ask for the key “{key}”.");
        return null;
    }

    /// <summary>The windows and programs that he names: "bank" in "look into my bank window", "Excel" in "type it into Excel".</summary>
    internal static List<string> Spoken(string text)
    {
        var all = new List<string>();
        foreach (Match m in WindowOf().Matches(text))
        {
            // Back from the word "window" to the first small word.
            foreach (var w in m.Groups["w"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                var bare = w.Trim(',', '.', '"', '“', '”', '\'', '(', ')');
                if (bare.Length == 0 || AgentPrompts.IsSmallWord(bare) || Wishes.Of(bare) != Wish.None || Little().IsMatch(bare)) break;
                if (!AnyWindow().IsMatch(bare)) all.Add(bare);
            }
        }
        all.AddRange(Programs().Matches(text).Select(m => m.Groups["w"].Value));
        return [.. all.Distinct(StringComparer.OrdinalIgnoreCase)];
    }
    private static bool Fits(string word, string window) => window.Contains(word, StringComparison.OrdinalIgnoreCase) || word.ToLowerInvariant() switch
    {
        "browser" or "pelayar" or "web" or "internet" => Browsers().IsMatch(window), "mail" or "email" or "e-mail" or "emel" or "inbox" => Mails().IsMatch(window), _ => false,
    } || word.Length >= 5 && Words().Matches(window).Any(m => Agent.Apart(m.Value.ToUpperInvariant(), word.ToUpperInvariant()) <= 2);

    // ------------------------------------------------------------------ the right file

    /// <summary>"The reports 28, 29 and 30": things that he calls by a number.</summary>
    internal sealed record Numbered(string Noun, IReadOnlyList<long> Numbers);

    /// <summary>What he calls by number. "The 3 oldest reports" and "5 days" are none.</summary>
    internal static List<Numbered> ByNumber(string text)
    {
        var all = new List<Numbered>();
        // What he wants to keep is not what he wants done.
        var free = KeepOut().Replace(Orders.Mask(text), m => new string(' ', m.Length));
        foreach (Match m in NumberList().Matches(free))
        {
            var noun = m.Groups["noun"].Value;
            if (Goal(free[..m.Index])) continue;
            if (NoNoun().IsMatch(noun) || AgentPrompts.IsSmallWord(noun) || Wishes.Of(noun) != Wish.None && !ThingToo().IsMatch(noun)) continue;
            var numbers = new List<long>(); long? from = null; var range = false;
            // "Rename report 5 to report 6" is no range.
            // But "move reports 20 to 22 and rename them" is one: there are several.
            var renames = NewName().IsMatch(text) && !(noun.EndsWith('s') && !noun.EndsWith("ss", StringComparison.Ordinal));
            foreach (Match n in NumberOrTo().Matches(m.Groups["list"].Value))
            {
                if (renames && range) break;
                if (!long.TryParse(n.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)) { range = true; continue; }
                if (range && from is { } f && v > f && v - f <= 500) for (var i = f + 1; i < v; i++) numbers.Add(i);
                numbers.Add(v); (from, range) = (v, false);
            }
            // "Reports between 1 and 15" are all fifteen.
            if (m.Groups["span"].Success && numbers is [var low, var high] && high > low && high - low <= 500) numbers = [.. Enumerable.Range(0, (int)(high - low) + 1).Select(i => low + i)];
            var one = noun.ToLowerInvariant();
            all.Add(new Numbered(one.EndsWith("ies", StringComparison.Ordinal) ? one[..^3] + "y" : one.Length > 3 && one.EndsWith('s') && !one.EndsWith("ss", StringComparison.Ordinal) ? one[..^1] : one, numbers));
        }
        return all;
    }

    /// <summary>What he said, with the other numbers, the other name or the other place in it that he meant. Null when it is not clear what takes the place of what.</summary>
    internal static string? Instead(string old, string meant)
    {
        var said = Not().Replace(meant, "").Trim(' ', ',', ':', '.', '!', '-');
        var (free, names) = (Orders.Mask(old), Names(old));
        if (JustNumbers().Match(said) is { Success: true } n)
        {
            var lists = NumberList().Matches(free).Where(m => !NoNoun().IsMatch(m.Groups["noun"].Value) && !Goal(free[..m.Index])).ToList();
            if (lists.Count != 1) return null;
            var (list, noun) = (lists[0].Groups["list"], lists[0].Groups["noun"]);
            var now = old[..list.Index] + n.Groups["list"].Value + old[(list.Index + list.Length)..];
            return n.Groups["noun"].Success ? now[..noun.Index] + n.Groups["noun"].Value + now[(noun.Index + noun.Length)..] : now;
        }
        if (Names(said) is [var other] && names.Count == 1 && said.Trim('"', '“', '”', '\'').Equals(other, StringComparison.OrdinalIgnoreCase)) return old.Replace(names[0], other, StringComparison.OrdinalIgnoreCase);
        if (Place().Match(said) is { Success: true } p && p.Length == said.Length && Place().Matches(free) is [var place]) return old[..place.Index] + said + old[(place.Index + place.Length)..];
        return null;
    }
    [GeneratedRegex(@"[\s,]+(?:and\s+)?(?:not|bukan)\b.*$", How | RegexOptions.Singleline)] private static partial Regex Not();
    [GeneratedRegex(@"^(?:the\s+)?(?:(?<noun>\p{L}{3,})\s+)?(?<list>\d{1,6}(?:\s*(?:,\s*(?:and\s+|dan\s+|&\s*)?|\band\b|\bdan\b|&|\bto\b|\bhingga\b|\bsampai\b|-|–)\s*\d{1,6})*)$", How)] private static partial Regex JustNumbers();
    [GeneratedRegex(@"\b(?:(?:my|the)\s+)?(?:desktop|documents|downloads|pictures|music|videos)(?:\s+folder)?\b", How)] private static partial Regex Place();

    /// <summary>Does a place or a new name begin here? "Move offer 1 to the Offers 2027 folder", "rename report 5 to report 6".</summary>
    private static bool Goal(string before)
    {
        if (before.Length > 0 && before[^1] is '/' or '\\') return true;
        foreach (var w in before.Split(' ', StringSplitOptions.RemoveEmptyEntries).Reverse().Take(5))
        {
            if (w[^1] is ',' or '.' or ';' or ':' || (Wishes.Of(w) & Wish.Change) != 0) return false;
            if (Leads().IsMatch(w)) return true;
        }
        return false;
    }

    /// <summary>What he wants to keep out of it: "but keep report-29.txt", "except 29", "but not the supplier message", "except the newest five (26 to 30)".</summary>
    /// <param name="Words">Each one is a thing that he names by some words, such as "supplier message".</param>
    internal sealed record Keep(List<string> Names, List<long> Numbers, List<List<string>> Words);

    internal static Keep Kept(string text)
    {
        var all = new Keep([], [], []);
        var free = Orders.Mask(text);
        foreach (Match m in KeepOut().Matches(free))
        {
            var said = text.Substring(m.Groups["r"].Index, m.Groups["r"].Length);
            // "Keep a copy in Documents" is a wish and no limit.
            if (KeepsCopy().IsMatch(said)) continue;
            // "Leave the bond in Downloads and delete a.txt": from there on it is another thing to do.
            if (Between().Matches(said).FirstOrDefault(j => (Wishes.Of(said[(j.Index + j.Length)..].TrimStart().Split(' ')[0]) & Wish.Change) != 0) is { } goesOn) said = said[..goesOn.Index];
            var names = Names(said);
            all.Names.AddRange(names);
            foreach (var n in names) said = said.Replace(n, " ", StringComparison.OrdinalIgnoreCase);
            // "Keep only the reports 25 to 30": which ones they are is said.
            said = LeadingOnly().Replace(said, "");
            // "The newest five (26 to 30)": which ones they are stands in the brackets. "The last 5" and "3 files" only say how many.
            var which = Brackets().Match(said) is { Success: true } b && b.Value.Any(char.IsAsciiDigit) ? b.Value : HowMany().IsMatch(said) || Count().IsMatch(said) ? "" : said;
            // A year is a word of the name: "the TNB bill of November 2026".
            all.Numbers.AddRange(Spread(Year().Replace(which, " ")));
            foreach (var part in Between().Split(Brackets().Replace(said, " ")))
            {
                // "..., delete one of the two": there he goes on with something else.
                if (Wishes.Of(part.TrimStart().Split(' ')[0]) is var w0 && (w0 & Wish.Change) != 0) break;
                // "Except report 5": the number says which one, and the word alone would mean all of them.
                if (Year().Replace(part, " ").Any(char.IsAsciiDigit)) continue;
                var words = WordsOf().Matches(Rest().Split(part.Trim())[0]).Select(w => w.Value).Where(w => w.Length > 2 && !AgentPrompts.IsSmallWord(w) && !Idle().IsMatch(w)).ToList();
                if (words.Any(w => w.Length > 3 || w.Any(char.IsUpper))) all.Words.Add(words);
            }
        }
        return all;
    }

    /// <summary>His order without what he wants to keep: "delete all but the newest" says nothing about which one is to go.</summary>
    internal static string Aimed(string order) => KeepOut().Replace(Orders.Mask(order), m => new string(' ', m.Length));

    /// <summary>"26 to 30" are five numbers.</summary>
    private static List<long> Spread(string list)
    {
        var numbers = new List<long>(); long? from = null; var range = false;
        foreach (Match n in NumberOrTo().Matches(list))
        {
            if (!long.TryParse(n.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)) { range = true; continue; }
            if (range && from is { } f && v > f && v - f <= 500) for (var i = f + 1; i < v; i++) numbers.Add(i);
            numbers.Add(v); (from, range) = (v, false);
        }
        return numbers;
    }

    /// <summary>Does this name fit words such as "supplier message", "Excel files" or "the final one"?</summary>
    private static bool Fits(string leaf, List<string> words)
    {
        var end = Path.GetExtension(leaf).ToLowerInvariant();
        return words.All(w => leaf.Contains(w, StringComparison.OrdinalIgnoreCase) || Month(w) is { } m && System.Text.RegularExpressions.Regex.IsMatch(leaf, $@"(?<!\p{{L}}){w[..3]}(?!\p{{L}})|20\d\d[-_. ]?{m:00}(?!\d)|(?<!\d){m:00}[-_. ]?20\d\d", How, TimeSpan.FromSeconds(1)) || w.Length > 4 && w.EndsWith('s') && leaf.Contains(w[..^1], StringComparison.OrdinalIgnoreCase) || w.ToLowerInvariant() switch
        {
            "excel" or "workbook" or "workbooks" or "spreadsheet" or "spreadsheets" => end is ".xlsx" or ".xls" or ".csv" or ".xlsm", "word" => end is ".docx" or ".doc", "pdf" or "pdfs" => end == ".pdf", "text" => end is ".txt" or ".md",
            "photo" or "photos" or "picture" or "pictures" or "image" or "images" or "gambar" => end is ".jpg" or ".jpeg" or ".png" or ".heic" or ".gif" or ".webp", "video" or "videos" => end is ".mp4" or ".mov" or ".mkv", "zip" or "zips" => end is ".zip" or ".7z" or ".rar", _ => false,
        });
    }

    internal static int? Month(string word) => Array.FindIndex(Months, m => m.Contains(word, StringComparer.OrdinalIgnoreCase)) is >= 0 and var i ? i + 1 : null;
    private static readonly string[][] Months = [["January", "Januari"], ["February", "Februari"], ["March", "Mac"], ["April"], ["May", "Mei"], ["June", "Jun"], ["July", "Julai"], ["August", "Ogos"], ["September"], ["October", "Oktober"], ["November"], ["December", "Disember"]];

    internal static List<long> NumbersIn(string leaf) => [.. AnyNumber().Matches(leaf).Where(m => m.Length <= 9).Select(m => long.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture))];
    private readonly List<Numbered> _numbered = ByNumber(order);
    private readonly Keep _kept = Kept(string.Join(". ", limits.Append(order)));
    private bool Spared(string leaf) => _kept.Names.Any(n => Same(leaf, n)) || _kept.Words.Any(w => Fits(leaf, w)) || _kept.Numbers.Count > 0 && NumbersIn(leaf).Intersect(_kept.Numbers).Any() && !NumbersIn(leaf).Intersect(_numbered.SelectMany(n => n.Numbers).Except(_kept.Numbers)).Any();
    /// <summary>The thing itself, or a folder that it lies in: "do not touch the Finance folder".</summary>
    private bool SparedAt(string path) => Spared(Leaf(path)) || path.Split('/', '\\').SkipLast(1).Any(f => _kept.Words.Any(w => f.Equals(string.Join(' ', w), StringComparison.OrdinalIgnoreCase)));
    /// <summary>Those among these things that he names, letter by letter or by their number.</summary>
    public List<string> Named(IReadOnlyList<string> items) { var (said, numbered) = (Names(order), Meant(items)); return [.. items.Where(i => said.Any(s => Same(Leaf(i), s)) || numbered.Contains(Leaf(i), StringComparer.OrdinalIgnoreCase))]; }
    /// <summary>The things among those that were found which carry one of his numbers and the word he used for them.</summary>
    private List<string> Meant(IEnumerable<string> known) => [.. known.Select(Leaf).Distinct(StringComparer.OrdinalIgnoreCase).Where(k => !Spared(k) && _numbered.Any(n => k.Contains(n.Noun, StringComparison.OrdinalIgnoreCase) && NumbersIn(k).Intersect(n.Numbers).Any()))];

    /// <summary>"All reports except the newest five": the AI took the thirtieth along again and again, was told no each time, and at last nothing was done at all. What he wants to keep is left out by code, and the rest goes on.</summary>
    public (ToolCall Call, string Told)? Without(ToolCall call)
    {
        if (call.Tool.Name is not ("delete_items" or "move_items" or "copy_items") || call.Args["items"] is not JsonArray { Count: > 1 } all) return null;
        var spared = all.Select(i => i!.ToString()).Where(SparedAt).ToList();
        if (spared.Count == 0 || spared.Count == all.Count) return null;
        var args = (JsonObject)call.Args.DeepClone();
        args["items"] = new JsonArray([.. all.Where(i => !spared.Contains(i!.ToString())).Select(i => i!.DeepClone())]);
        return (call with { Args = args }, $"He wants to keep {string.Join(", ", spared.Take(20).Select(p => $"\"{Leaf(p)}\""))}, so that was left out. Do not try it again.");
    }

    /// <summary>
    /// "Delete all weekly reports": the search had shown twelve of thirty, and with those the AI was content. What is called the same and lies in the same folder belongs to it.
    /// Only for a plain "all". "All reports that speak of a crane" is for the AI to judge.
    /// </summary>
    /// <returns>What is still there, and a folder that nobody has looked into as a whole.</returns>
    private (List<string> Left, string? Unseen, bool Counted) Others(IReadOnlyList<ChatLine> now, IReadOnlyCollection<string> known)
    {
        var free = KeepOut().Replace(Orders.Mask(order), " ");
        if ((_asked & (Wish.Delete | Wish.Move | Wish.Copy)) == 0 || _numbered.Count > 0 || Names(order).Any(n => Path.HasExtension(n) && !Spared(n)) || Only().IsMatch(free) || Choice().IsMatch(free)) return ([], null, false);
        static string Folder(string p) => Even(p) is var e && e.LastIndexOf('/') is > 0 and var i ? e[..i] : "";
        var data = now.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().ToList();
        var touched = data.Where(d => d["tool"]?.GetValue<string>() is "delete_items" or "move_items" or "copy_items" && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false)
            .SelectMany(d => d["call"]?["items"] switch { JsonArray l => l.Select(i => i!.ToString()), null => [], var one => [one.ToString()] }).Select(Even).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (touched.Count == 0) return ([], null, false);
        var kinds = AllOf().Matches(free).SelectMany(m => m.Groups["w"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(w => w.Trim(',', '.', '!', ';', ':')).Where(w => w.Length > 2).ToList();
        var any = kinds.Any(w => AnyFile().IsMatch(w)) || Total().IsMatch(free) || (_kept.Numbers.Count > 0 || _kept.Names.Count > 0) && TheOthers().IsMatch(Orders.Mask(order));
        var kind = kinds.Where(w => !AnyFile().IsMatch(w) && !AgentPrompts.IsSmallWord(w) && touched.Any(t => Fits(Leaf(t), [w]))).ToList();
        if (!any && kind.Count == 0) return ([], null, false);
        var folders = touched.Select(Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = known.Where(k => folders.Contains(Folder(k)) && !touched.Contains(Even(k)) && Path.HasExtension(k) && !SparedAt(k) && (kind.Count == 0 || Fits(Leaf(k), kind))).Select(Leaf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // The whole folder was listed, or it was not. A long list is cut off, and after a part of it was done there is more to see.
        bool Seen(string f)
        {
            var at = data.FindLastIndex(d => d["tool"]?.GetValue<string>() == "list_folder" && (d["items"] is JsonArray i && i.Any(p => Folder(p!.ToString()).Equals(f, StringComparison.OrdinalIgnoreCase)) || Even(d["call"]?["folder"]?.ToString() ?? "").Equals(f, StringComparison.OrdinalIgnoreCase)));
            return at >= 0 && (data[at]["result"]?.GetValue<string>().Contains("are not shown", StringComparison.Ordinal) != true || !data.Skip(at + 1).Any(d => d["tool"]?.GetValue<string>() is "delete_items" or "move_items"));
        }
        return (left, folders.FirstOrDefault(f => !Seen(f)) is { } more ? $"\"{more}\" ({touched.Count} done so far)" : null, left.Count == 0 && folders.All(Seen));
    }

    /// <summary>
    /// Asked to delete the reports 28, 29 and 30, the small model once took the entries with these numbers out of its own list. Those were the reports 1 to 3.
    /// Whoever calls things by number gets those with that number in their name, and what he wants to keep is never touched.
    /// </summary>
    private Verdict? WrongNumber(ToolCall call, IReadOnlyCollection<string> known)
    {
        var taken = Targets(call).Select(Leaf).ToList();
        if (Targets(call).Where(SparedAt).Select(Leaf).ToList() is { Count: > 0 } spared) return new Verdict(May.No, $"You want to keep “{spared[0]}”.", $"He wants to keep \"{spared[0]}\". Leave it out and do only the others.");
        // "Both offers" are two files, and not one of them and the folder with both.
        var whole = Targets(call).Select(t => t.Replace('\\', '/').TrimEnd('/')).ToList();
        if (whole.FirstOrDefault(f => whole.Any(t => t.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase))) is { } holds)
        {
            var single = known.Where(k => k.Replace('\\', '/').StartsWith(holds + "/", StringComparison.OrdinalIgnoreCase)).Select(Leaf).Distinct(StringComparer.OrdinalIgnoreCase).Take(20);
            return new Verdict(May.No, $"“{Leaf(holds)}” is the folder in which the other one lies.", $"\"{Leaf(holds)}\" is a folder, and something else that you took lies in it. Take the files one by one: {string.Join(", ", single)}. Only if he wants the folder itself, take the folder alone.");
        }
        // "The bond" is a file. The folder Bonds in which it lies is called nearly the same, and he spoke of no folder.
        if (!FolderToo().IsMatch(NewFolder().Replace(order, " ")) && !Total().IsMatch(order))
            foreach (var folder in whole.Where(f => !Path.HasExtension(f)))
            {
                if (Regex.IsMatch(order, $@"(?<!\p{{L}}){Regex.Escape(Leaf(folder))}(?!\p{{L}})", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) continue;
                var words = Agent.Telling(order).Where(w => w.Length >= 4 && (Wishes.Of(w) & Wish.Change) == 0).ToList();
                var files = known.Where(k => Path.HasExtension(k) && k.Replace('\\', '/').StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && words.Any(w => Fits(Leaf(k), [w]))).Select(Leaf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count > 0) return _warned.Add("folder " + folder) ? new Verdict(May.No, $"“{Leaf(folder)}” is a folder, and you spoke of no folder.", $"\"{Leaf(folder)}\" is a folder, and he spoke of no folder. He means: {string.Join(", ", files.Take(20))}. Take that.") : new Verdict(May.Ask, $"“{Leaf(folder)}” is a folder, and you spoke of no folder.");
            }
        // "Delete the folder Old, but keep the lease in it": the folder cannot go as a whole.
        if (call.Tool.Name is "delete_items" or "move_items" && (_kept.Names.Count > 0 || _kept.Numbers.Count > 0 || _kept.Words.Count > 0))
            foreach (var folder in Targets(call).Select(t => t.Replace('\\', '/').TrimEnd('/')).Where(t => !Path.HasExtension(t)))
            {
                var inside = known.Select(k => k.Replace('\\', '/')).Where(k => k.Contains(folder + "/", StringComparison.OrdinalIgnoreCase)).ToList();
                if (inside.Where(SparedAt).Select(Leaf).FirstOrDefault() is { } held) return new Verdict(May.No, $"“{held}” lies in “{Leaf(folder)}”, and you want to keep it.", $"\"{held}\" lies in \"{Leaf(folder)}\", and he wants to keep it. Take the other things in that folder one by one, and leave it where it is.");
                if (inside.Count == 0) return _warned.Add("inside " + folder) ? new Verdict(May.No, $"You want to keep something, and nobody looked into “{Leaf(folder)}” yet.", $"He wants to keep something. Look with list_folder what lies in \"{Leaf(folder)}\" first.") : new Verdict(May.Ask, $"You want to keep something. Look whether it lies in “{Leaf(folder)}”.");
            }
        if (_numbered.Count == 0) return null;
        var his = string.Join(", ", _numbered.Select(n => $"{n.Noun} {string.Join(", ", n.Numbers.Take(8))}"));
        var right = Meant(known) is { Count: > 0 } names ? $" He means: {string.Join(", ", names.Take(20))}." : " Look for the names that hold these numbers.";
        var strange = taken.Where(t => NumbersIn(t) is { Count: > 0 } own && !own.Intersect(_numbered.SelectMany(n => n.Numbers)).Any()).ToList();
        if (strange.Count == 0) return null;
        var told = $"He wrote \"{his}\", and \"{strange[0]}\" is another one. The numbers in front of the lines of a list are not the numbers in the names.{right}";
        // Called the same and with another number: that is certainly not what he means. Otherwise he may mean something else by the number, and is asked.
        // "Delete files 2 and 5" can be meant for a list that he was shown.
        var certain = strange.Any(t => _numbered.Any(n => t.Contains(n.Noun, StringComparison.OrdinalIgnoreCase)));
        if (!certain && _numbered.All(n => AnyThing().IsMatch(n.Noun))) return null;
        return certain || _warned.Add("number " + Key(call)) ? new Verdict(May.No, $"You wrote “{his}”, and this is “{strange[0]}”.", told) : new Verdict(May.Ask, $"You wrote “{his}”, and this is “{strange[0]}”.");
    }

    /// <summary>He wrote "offer 1.docx", that file was found, and the AI takes another one.</summary>
    private Verdict? OtherOne(ToolCall call, IReadOnlyCollection<string> known)
    {
        var said = Names(order).Where(n => !Spared(n)).ToList();
        // "Copy my notes as "notes backup.txt"": that is what the new one is to be called, and not what is to be copied.
        if (call.Tool.Name is "copy_items" or "move_items") foreach (var made in NewNames(order).Concat(Renamed(order)).ToList()) said.RemoveAll(s => Same(made, s));
        var taken = Targets(call).Select(Leaf).ToList();
        if (said.Count == 0 || taken.Count == 0) return null;
        // A name with an ending is a file. Words in quotes are one only when a file of that name was found.
        var there = said.Where(s => Path.HasExtension(s) || known.Any(k => Same(Leaf(k), s))).ToList();
        // "Delete a.txt and the reports 28 and 30": those by number are meant as well.
        var byNumber = Meant(taken);
        // "The LHDN letter, the bond and notes.txt": the first two are named as well, only not letter by letter.
        // Only what stands between other commas: in "copy offer 1.docx" the word "offer" is a part of that name.
        var rest = string.Join(" ; ", Between().Split(order).Where(part => Names(part).Count == 0));
        var words = Agent.Telling(rest).Where(w => w.Length >= 4 && (Wishes.Of(w) & Wish.Change) == 0 && !Idle().IsMatch(w)).ToList();
        var strange = taken.Where(t => !said.Any(s => Same(t, s)) && !byNumber.Contains(t, StringComparer.OrdinalIgnoreCase) && !words.Any(w => Fits(t, [w]))).ToList();
        if (there.Count == 0 || strange.Count == 0) return null;
        // "a.txt and all PDFs" means more than the names say.
        if (Many().IsMatch(order) || AgentPrompts.SpeaksOfMany(order)) return null;
        var (is_, no) = (string.Join(", ", there.Take(3)), string.Join(", ", strange.Take(3)));
        return _warned.Add("other " + Key(call)) ? new Verdict(May.No, $"You wrote “{is_}”, and this is “{no}”.", $"He wrote \"{is_}\". \"{no}\" is another one. Take exactly what he named.") : new Verdict(May.Ask, $"You wrote “{is_}”, and this is “{no}”.");
    }

    /// <summary>"Call it Timetable February.csv": the name is all of it, and not only its last word. Null when it has no spaces, or when a word in it belongs to the sentence, as in "to the desktop as a.txt".</summary>
    internal static string? WholeName(string rest)
    {
        if (Spaced().Match(rest) is not { Success: true } m) return null;
        var name = m.Groups["n"].Value.Trim();
        return Words().Matches(Path.GetFileNameWithoutExtension(name)).Select(w => w.Value).All(w => (!AgentPrompts.IsSmallWord(w) || w.Length == 1 && char.IsUpper(w[0])) && !Placing().IsMatch(w) && !AnyFile().IsMatch(w) && !w.Contains('.', StringComparison.Ordinal)) ? name : null;
    }
    [GeneratedRegex(@"^(?<n>[\p{L}\p{M}\d(][\p{L}\p{M}\d()&+_'’-]*(?:[ ][\p{L}\p{M}\d()&+_'’-]+){1,6}\.\p{L}[\p{L}\d]{1,4})(?=$|[\s,.;!?)])", How)] private static partial Regex Spaced();
    [GeneratedRegex(@"\s*(?:,|\band\b|\bdan\b|&)\s*(?:and\s+|as\s+)?", How)] private static partial Regex Between_();
    [GeneratedRegex(@"^(?:desktop|documents|downloads|pictures|music|videos|folder|folders|inside|next|beside|then|also|again|please|lepas|dalam|desktopku)$", How)] private static partial Regex Placing();

    /// <summary>The names that stand right behind "as", "to" or "called".</summary>
    private static IEnumerable<string> NewNames(string text) => NewOne().Matches(Orders.Mask(text)).Select(m => text[(m.Index + m.Length)..]).Select(rest => WholeName(rest) ?? Names(rest).FirstOrDefault(n => rest.IndexOf(n, StringComparison.OrdinalIgnoreCase) is >= 0 and <= 2)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Copy report-05.txt to my desktop three times: as a.txt, b.txt and c.txt": all the names that the copies are to have.</summary>
    internal static List<string> Renamed(string text)
    {
        foreach (Match m in NewOne().Matches(Orders.Mask(text)))
        {
            if (NameList().Match(text[(m.Index + m.Length)..]) is not { Success: true } list) { if (WholeName(text[(m.Index + m.Length)..]) is { } whole) return [whole]; continue; }
            // "To my desktop as final.docx": behind "to" stands the place, and the name comes later.
            var all = Between_().Split(list.Value).Select(one => one.Trim(' ', '"', '“', '”')).Select(one => WholeName(one) ?? (one.Contains(' ', StringComparison.Ordinal) ? null : Names(one).FirstOrDefault())).ToList();
            if (all.All(n => n is not null && Path.HasExtension(n))) return [.. all.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        return [];
    }
    /// <summary>Rename it to "Jason exam 30 Dec.txt", and the AI made "message from Jason exam 30 Dec.txt" of it and said that it was done. A name that is nearly his gets exactly his. Null when it is his already, or when it is another name altogether.</summary>
    internal static string? Exactly(string order, string to, string from)
    {
        var leaf = Leaf(to);
        if (!Path.HasExtension(leaf) || Renamed(order) is not [var his] || his == leaf || his.Equals(Leaf(from), StringComparison.OrdinalIgnoreCase) || !Path.GetExtension(his).Equals(Path.GetExtension(leaf), StringComparison.OrdinalIgnoreCase)) return null;
        var (a, b) = (Path.GetFileNameWithoutExtension(his), Path.GetFileNameWithoutExtension(leaf));
        // The numbers that he writes behind it when there is one already belong to the program, and "final 2" is not "final".
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) || b.EndsWith(" " + a, StringComparison.OrdinalIgnoreCase) || a.EndsWith(" " + b, StringComparison.OrdinalIgnoreCase) || Flat(a) == Flat(b) ? to[..^leaf.Length] + his : null;
        static string Flat(string x) => new([.. x.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)]);
    }

    /// <summary>He said how the copy is to be called, and the AI only names the folder.</summary>
    private Verdict? NoNewName(ToolCall call)
    {
        // "Move reports 20 to 22 to Finance and rename them to q-20.txt, q-21.txt and q-22.txt": all three in one go would keep their old names. The small model did that, and said that they were renamed.
        if (call.Tool.Name is "copy_items" or "move_items" && Targets(call).ToList() is { Count: > 1 } many && Renamed(order) is { } names && names.Count == many.Count && call.Text("to") is { } place && !Path.HasExtension(Leaf(place)))
        {
            // In the order of their numbers, as he wrote the new names.
            var inOrder = many.All(m => NumbersIn(Leaf(m)).Count > 0) ? many.OrderBy(m => NumbersIn(Leaf(m))[0]).ToList() : many;
            return new Verdict(May.No, "You wrote how each of them is to be called.", $"He wants new names as well, so it takes one {call.Tool.Name} for each: {string.Join("; ", inOrder.Zip(names).Take(12).Select(p => $"items = \"{p.First}\", to = \"{place.TrimEnd('/', '\\')}/{p.Second}\""))}.");
        }
        if (call.Tool.Name is not ("copy_items" or "move_items") || Targets(call).Count() != 1 || call.Text("to") is not { } to || Path.HasExtension(Leaf(to)) || Path.HasExtension(to.TrimEnd('/', '\\'))) return null;
        var wanted = Renamed(order).Where(n => !_carried.Any(c => c.Contains(n, StringComparison.OrdinalIgnoreCase)) && !Same(n, Leaf(Targets(call).First()))).ToList();
        return wanted.Count == 0 || !_warned.Add("new name " + wanted[0]) ? null : new Verdict(May.No, $"You wrote how it is to be called: “{wanted[0]}”.", $"He wants it to be called \"{wanted[0]}\". Write the new name in \"to\", like this: \"{to.TrimEnd('/', '\\')}/{wanted[0]}\".{(wanted.Count > 1 ? $" Then once more for each of these: {string.Join(", ", wanted.Skip(1))}." : "")}");
    }
    [GeneratedRegex(@"\b(?:to|into|ke)\s+[""“']?[^\s""“”']+[/\\]", How)] private static partial Regex Placed();
    [GeneratedRegex(@"\b(?:empty|clear(?:\s+out)?|clean(?:\s+(?:up|out))?|kosongkan|bersihkan)\b", How)] private static partial Regex Emptying();
    [GeneratedRegex(@"^(?:papers?|stuff|mess|old|new|unused|unneeded|useless|duplicates?|junk|rubbish|trash|clutter|up|down|useful|important|needed|sampah|lama|baru|barang)$", How)] private static partial Regex Vague();
    [GeneratedRegex(@"^(?:documents|desktop|downloads|pictures|music|videos|users?|home|[a-z]:)$", How)] private static partial Regex Home();
    /// <summary>Was it named or used in this chat before?</summary>
    private bool Told_(string leaf) => before.TakeLast(60).Any(l => l.Who == "did" ? l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is not "list_folder" && d["call"]?.ToJsonString(Plain_).Contains(leaf, StringComparison.OrdinalIgnoreCase) == true : l.Text.Contains(leaf, StringComparison.OrdinalIgnoreCase) || Bare(leaf) is { Length: >= 4 } bare && l.Text.Contains(bare, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// "Delete it", "move them", "delete the originals": then he means what was spoken of or done just before, and nothing that only happens to lie in the same folder.
    /// Told to delete the originals after a copy, the small model listed the desktop, and deleted his todo list and the copies.
    /// </summary>
    private Verdict? Pointed(ToolCall call)
    {
        if (call.Tool.Name is not ("delete_items" or "move_items") || Names(order).Count > 0 || _numbered.Count > 0 || Total().IsMatch(order)) return null;
        var free = Orders.Mask(order);
        if (OfOriginals().IsMatch(free))
        {
            var from = Agent.Sources(before).Concat(_copied).Select(Even).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool Is(string t) => from.Any(f => f.Equals(Even(t), StringComparison.OrdinalIgnoreCase) || f.EndsWith("/" + Even(t).TrimStart('/'), StringComparison.OrdinalIgnoreCase) || Even(t).EndsWith("/" + f.TrimStart('/'), StringComparison.OrdinalIgnoreCase));
            return from.Count == 0 || Targets(call).FirstOrDefault(t => !Is(t)) is not { } wrong ? null
                : new Verdict(May.No, $"“{Leaf(wrong)}” is not one of the originals.", $"He means the originals, and these are the originals: {string.Join(", ", from.Take(20).Select(f => $"\"{f}\""))}. Take these and nothing else.");
        }
        if (!OnlyPoints().IsMatch(free)) return null;
        var words = Agent.Telling(order).Where(w => w.Length >= 3 && (Wishes.Of(w) & Wish.Change) == 0 && !Idle().IsMatch(w)).ToList();
        var spoken = string.Join('\n', before.TakeLast(60).Select(l => l.Who == "did" ? l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() is not "list_folder" ? d["call"]?.ToJsonString(Plain_) + "\n" + string.Join('\n', (d["items"] as JsonArray ?? []).Select(i => i!.ToString())) : "" : l.Text));
        var strange = Targets(call).Select(Leaf).FirstOrDefault(t => _listed.Contains(t) && !_found.Contains(t) && !words.Any(w => Fits(t, [w])) && !spoken.Contains(t, StringComparison.OrdinalIgnoreCase) && !(Bare(t) is { Length: >= 4 } bare && spoken.Contains(bare, StringComparison.OrdinalIgnoreCase)));
        if (strange is null) return null;
        return _warned.Add("pointed " + Key(call)) ? new Verdict(May.No, $"Nobody spoke of “{strange}” before.", $"\"{Cut(order)}\" means what was spoken of or done just before. \"{strange}\" only lies in the same folder. Take what he means, or use answer and ask him.") : new Verdict(May.Ask, $"Nobody spoke of “{strange}” before.");
    }
    private static readonly System.Text.Json.JsonSerializerOptions Plain_ = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HashSet<string> _listed = new(StringComparer.OrdinalIgnoreCase), _found = new(StringComparer.OrdinalIgnoreCase);
    [GeneratedRegex(@"\b(?:originals?|original (?:files?|ones?|documents?)|(?:yang|fail) (?:asal|asli)|asalnya)\b|அசல்", How)] private static partial Regex OfOriginals();
    [GeneratedRegex(@"\b(?:it|them|this|that|these|those|they|one|ones|both|itu|tu|ini|tadi|nya|semuanya)\b|(?:அதை|இதை|அவற்றை|இவற்றை)", How)] private static partial Regex OnlyPoints();

    /// <summary>"Delete notes.txt on my desktop", and there is one in Documents as well: only the one on the desktop is meant.</summary>
    private Verdict? OtherPlace(ToolCall call)
    {
        if (call.Tool.Name is not ("delete_items" or "edit_file" or "add_to_file" or "open_item" or "give_file") || InCopy().IsMatch(order)) return null;
        var places = InPlace().Matches(Orders.Mask(order)).Select(m => m.Groups["p"].Value.ToLowerInvariant().TrimEnd('s')).Distinct().ToList();
        if (places.Count != 1) return null;
        var wrong = Targets(call).FirstOrDefault(t => Even(t).Split('/') is { Length: > 1 } parts && !parts.SkipLast(1).Append(parts.Length > 1 ? "" : parts[0]).Any(p => p.TrimEnd('s').Equals(places[0], StringComparison.OrdinalIgnoreCase)) && !parts[^1].TrimEnd('s').Equals(places[0], StringComparison.OrdinalIgnoreCase));
        if (wrong is null) return null;
        return _warned.Add("place " + Key(call)) ? new Verdict(May.No, $"You said that it is in “{places[0]}”, and this one lies somewhere else.", $"He said where it is: {places[0]}. \"{Even(wrong)}\" lies somewhere else. Take only what lies there. If there is none, use answer and say so.") : new Verdict(May.Ask, $"You said that it is in “{places[0]}”, and this one lies somewhere else.");
    }
    [GeneratedRegex(@"\b(?:on|in|from|inside|at|di|dalam|dari|daripada)\s+(?:(?:my|the|folder)\s+)*(?<p>desktop|documents|downloads?|pictures|videos|music)\b", How)] private static partial Regex InPlace();

    /// <summary>Files that he named in words, as code found them: "the TNB bill and both offers". Each of them has to be done.</summary>
    public List<string> Must { get; } = [];

    /// <summary>What he calls his papers: "todo" for "my to-do list", "shopping" for "the shopping list".</summary>
    internal static List<string> Papers(string order) => [.. Paper().Matches(Orders.Mask(order)).Select(m => m.Groups["w"].Value.ToLowerInvariant().Replace("to-do", "todo", StringComparison.Ordinal).Replace("to do", "todo", StringComparison.Ordinal)).Select(w => string.Join(' ', w.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(x => !NoPaper().IsMatch(x)))).Where(w => w.Length >= 3).Distinct()];

    /// <summary>"Put it into my todo list", "remove it from the notes": that file and no other. The small model changed the meeting in his notes as well, and later took it out of the list again.</summary>
    private Verdict? OtherPaper(ToolCall call)
    {
        if (call.Tool.Name is not ("edit_file" or "add_to_file") || call.Text("file") is not { } file || Names(order).Any(Path.HasExtension)) return null;
        var (leaf, free) = (Leaf(file), Orders.Mask(order));
        var bare = FactReader.Bare(Path.HasExtension(leaf) ? Path.GetFileNameWithoutExtension(leaf) : leaf);
        var said = Paper().Matches(free).Select(m => m.Groups["w"].Value).ToList();
        if (said.Count == 0 || bare.Length < 3) return null;
        var papers = said.Select(FactReader.Bare).ToList();
        if (papers.Any(p => p.Contains(bare, StringComparison.Ordinal) || bare.Contains(p, StringComparison.Ordinal))) return null;
        // Only when he names the paper itself, and this one is called otherwise.
        var its = said.SelectMany(s => s.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)).Where(w => w.Length >= 3 && !NoPaper().IsMatch(w)).ToList();
        if (its.Count == 0 || its.Any(w => Fits(leaf, [w]) || bare.Contains(FactReader.Bare(w).TrimEnd('s'), StringComparison.Ordinal))) return null;
        // What the AI wrote for him in this chat, he may call as he likes.
        if (before.Any(l => l.Data is not null && JsonNode.Parse(l.Data) is JsonObject d && d["tool"]?.GetValue<string>() == "write_file" && Leaf(d["call"]?["file"]?.ToString() ?? "").Equals(leaf, StringComparison.OrdinalIgnoreCase))) return null;
        return _warned.Add("paper " + leaf) ? new Verdict(May.No, $"You spoke of “{said[0].Trim()}”, and this is “{leaf}”.", $"He spoke of \"{said[0].Trim()}\", and \"{leaf}\" is another file. Change nothing in \"{leaf}\". Find the right one with find_files.") : new Verdict(May.Ask, $"You spoke of “{said[0].Trim()}”, and this is “{leaf}”.");
    }
    [GeneratedRegex(@"\b(?:off(?:\s+of)?|out\s+of|to|into|from|on|onto|in)\s+(?:the|my|our)\s+list\s+of\s+(?:the\s+|my\s+)?(?<w>(?:[\p{L}-]+\s+){0,3}[\p{L}-]{3,})|\b(?:into|to|in|onto|on|off(?:\s+of)?|out\s+of|from|of|inside|update|edit|change|open|ke(?:\s+dalam)?|dalam|dari(?:pada)?)\s+(?:the|my|our)\s+(?<w>(?:[\p{L}-]+\s+){0,2}?(?:notes?|to-?\s?dos?(?:\s+list)?|list|letter|diary|journal|log|minutes|agenda|summary|report|plan|budget|menu|recipe|contract|offer|invoice|calendar))\b", How)] private static partial Regex Paper();
    [GeneratedRegex(@"^(?:lists?|files?|end|top|start|beginning|same|new|old|other|to|do|the|my|our|and|small|short|long|big|whole|first|last|next)$", How)] private static partial Regex NoPaper();

    /// <summary>"Place: [to be filled]": he asked for the place, it stands in his notes, and the small model wrote a gap into his list.</summary>
    private Verdict? Unfilled(ToolCall call)
    {
        if (call.Tool.Name is not ("write_file" or "add_to_file" or "edit_file") || (call.Text("text") ?? call.Text("replace")) is not { } words || Gap().Match(words) is not { Success: true } gap || order.Contains(gap.Value, StringComparison.OrdinalIgnoreCase) || Forms().IsMatch(order)) return null;
        return _warned.Add("gap " + (call.Text("file") ?? "")) ? new Verdict(May.No, $"It wanted to write “{gap.Value}” instead of what belongs there.", $"\"{gap.Value}\" is a gap and not what he wants. Write what belongs there, as it stands in the results. If it stands nowhere, leave it out.") { Look = true } : new Verdict(May.Ask, $"“{gap.Value}” is a gap that you would have to fill in yourself.");
    }
    [GeneratedRegex(@"\[[^\]\n]{0,40}\b(?:place|date|time|names?|amount|address|location|venue|insert|your|fill(?:ed)?|here|number|price|phone|e-?mail|signature|company|details|tb[acd]|tarikh|masa|tempat|nama|isi|alamat|jumlah)\b[^\]\n]{0,40}\](?!\()|<(?:date|time|place|name|amount|address|location|venue|number|insert[^>\n]*)>|\b(?:to be (?:filled|confirmed|added|advised|determined)|placeholder|TBD|TBC|TBA)\b", How)] private static partial Regex Gap();
    [GeneratedRegex(@"\b(?:template|form|blank|gaps?|placeholders?|fill (?:it |them |that |this )?in|templat|borang|kosong)\b", How)] private static partial Regex Forms();

    /// <summary>He wants new names and no other place: every file stays in its folder, and "so that they start with 2026" is worked out here and not by the AI.</summary>
    private Verdict? Stays(ToolCall call, IReadOnlyCollection<string> known)
    {
        if (!Naming.Only(order) || call.Text("to") is not { } to) return null;
        var (items, affix) = (Targets(call).Select(t => known.FirstOrDefault(k => Even(k).Equals(Even(t), StringComparison.OrdinalIgnoreCase)) ?? known.FirstOrDefault(k => Even(k).EndsWith("/" + Even(t).TrimStart('/'), StringComparison.OrdinalIgnoreCase)) ?? t).ToList(), Naming.Of(order));
        string Way(string item) => affix is null ? $"items = \"{item}\", to = the same folder and the new name" : $"items = \"{item}\", to = \"{Naming.New(affix, Leaf(item))}\"";
        if (items.Count > 1) return new Verdict(May.No, "You asked for new names, not for another place.", $"He wants new names. The files stay in the folder where they are. Use move_items once for each file: {string.Join("; ", items.Take(12).Select(Way))}.");
        if (items.Count == 0) return null;
        var (from, into) = (Even(items[0]), Even(to));
        // "Rename Downloads/a.txt to Documents/b.txt": he wrote the place himself.
        var place = into.Contains('/') && !Placed().IsMatch(order) ? into[..into.LastIndexOf('/')] : "";
        var home = from.Contains('/') ? from[..from.LastIndexOf('/')] : "";
        if (to.TrimEnd().EndsWith('/') || to.TrimEnd().EndsWith('\\') || place.Length > 0 && home.Length > 0 && !("/" + home).EndsWith("/" + place.TrimStart('/'), StringComparison.OrdinalIgnoreCase) && !("/" + place).EndsWith("/" + home.TrimStart('/'), StringComparison.OrdinalIgnoreCase))
            return new Verdict(May.No, "You asked for a new name, not for another place.", $"He wants a new name. The file stays in the folder where it is. Write it like this: {Way(items[0])}.");
        if (affix is not null && !Naming.Fits(affix, Leaf(items[0]), Leaf(to)))
            return new Verdict(May.No, $"By your words it has to be called “{Naming.New(affix, Leaf(items[0]))}”.", $"By his words the new name is \"{Naming.New(affix, Leaf(items[0]))}\". Write it like this: {Way(items[0])}.");
        return null;
    }
    [GeneratedRegex(@"^\s*[""“]?[\p{L}\p{M}\d_ ()-]{1,80}\.[a-z]{2,5}[""”]?(?:\s*(?:,|\band\b|\bdan\b|&)\s*(?:and\s+|as\s+)?[""“]?[\p{L}\p{M}\d_ ()-]{1,80}\.[a-z]{2,5}[""”]?)*", How)] private static partial Regex NameList();

    /// <summary>He wrote how something new is to be called, and the AI wrote it a little differently.</summary>
    private Verdict? Misspelt(ToolCall call)
    {
        var made = call.Tool.Name switch { "make_folder" => call.Text("folder"), "write_file" => call.Text("file"), "move_items" or "copy_items" => call.Text("to"), _ => null };
        if (made is null || Leaf(made) is not { Length: >= 4 } name || Renamed(order).Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
        // "Write it in letter.docx": then it is letter.docx and no other file.
        var into = Into().Matches(order).SelectMany(m => Names(m.Groups["n"].Value)).ToList();
        if (Path.HasExtension(name) && into.Count > 0 && !into.Any(s => Same(name, s)))
            return _warned.Add("into " + Key(call)) ? new Verdict(May.No, $"You wrote “{into[0]}”, and this is “{name}”.", $"He wrote \"{into[0]}\", not \"{name}\". Use exactly the name he wrote.") : new Verdict(May.Ask, $"You wrote “{into[0]}”, and this is “{name}”.");
        var said = Names(order).Concat(Called().Matches(order).Select(m => m.Groups["n"].Value.Trim(' ', '.', ',', '!', '"', '“', '”'))).Where(n => n.Length >= 4).ToList();
        if (said.Any(s => Same(name, s)) || said.FirstOrDefault(s => Agent.Apart(Bare(s), Bare(name)) <= 2 && !Same(Bare(s), Bare(name))) is not { } near) return null;
        // "offer 1" and "offer 2" are two things: a wrong number is worth a word all the more.
        return _warned.Add("name " + Key(call)) ? new Verdict(May.No, $"You wrote “{near}”.", $"He wrote \"{near}\", not \"{name}\". Write the name exactly as he did.") : null;
    }

    /// <summary>Remembers what was really done, so that it is not done twice.</summary>
    public void Did(ToolCall call, Outcome o)
    {
        foreach (var i in o.Items) (call.Tool.Name == "list_folder" ? _listed : _found).Add(Leaf(i));
        if (call.Tool.Name == "copy_items" && !o.Result.StartsWith("Not done", StringComparison.Ordinal)) foreach (var t in Targets(call)) _copied.Add(Even(t));
        // Pressing a key twice can be just what he wants.
        if (call.Tool.Level > 0 && !o.Result.StartsWith("Not done", StringComparison.Ordinal) && call.Tool.Name is not ("press_key" or "click_control" or "type_text" or "take_picture" or "run_script" or "admin_command")) _carried.Add(Key(call));
        if (call.Tool.Name == "press_key") _pressed[Key(call)] = _pressed.GetValueOrDefault(Key(call)) + 1;
    }

    /// <summary>Is there a deed for every kind of thing he asked for, and is nothing left that he named or that belongs to "all of them"?</summary>
    public bool Whole(IReadOnlyList<ChatLine> now, IReadOnlyCollection<string> known) => _asked != Wish.None && (_asked & (Wish.Click | Wish.Windows | Wish.Script)) == 0 && Undone(now) == Wish.None && Missing(now, known) is null
        // Only when code can count it: things that he names, or a folder that was looked into as a whole.
        && (_numbered.Count > 0 || Must.Count > 0 || Names(order).Any(n => Path.HasExtension(n) && !Spared(n)) || Others(now, known).Counted);

    /// <summary>The kinds of things he asked for of which not a single one was done yet.</summary>
    public Wish Undone(IReadOnlyList<ChatLine> now)
    {
        var good = now.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>()
            .Where(d => d["call"] is not null && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false).Aggregate(Wish.None, (all, d) => all | Of(d["tool"]?.GetValue<string>() ?? "").Is);
        // Writing and changing the words of a file are done with the same tools.
        if ((good & (Wish.Write | Wish.Edit)) != 0) good |= Wish.Write | Wish.Edit;
        return _asked & Wish.Change & ~(Wish.Click | Wish.Windows | Wish.Script) & ~good;
    }

    /// <summary>What he asked for and what is still missing when the AI wants to stop. Null when nothing is. The AI is told once.</summary>
    public string? Missing(IReadOnlyList<ChatLine> now, IReadOnlyCollection<string> known)
    {
        var deeds = now.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>().Where(d => d["call"] is not null && ToolBook.Find(d["tool"]?.GetValue<string>()) is { Level: > 0 } or { Name: "undo" }).ToList();
        // He said no, or a rule did. That is an end, and no reason to try again.
        if (deeds.Any(d => d["result"]?.GetValue<string>() is { } r && (r.Contains("The owner said no", StringComparison.Ordinal) || r.Contains("closed to the AI", StringComparison.Ordinal)))) return null;
        var good = deeds.Where(d => d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false).ToList();
        var wanted = _asked & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Folder | Wish.Write | Wish.Edit | Wish.Open | Wish.Close | Wish.Undo);
        if (wanted == Wish.None) return null;
        // A rule that refused it will do so again. But a wrong path can be put right.
        if (good.Count == 0 && !deeds.All(d => d["result"]?.GetValue<string>() is { } r && Astray().IsMatch(r))) return null;
        if (good.Count == 0) return $"Nothing was done yet, and he asked for this: \"{Cut(order)}\" Do it now with these tools. Only if it really cannot be done, use answer and say why.";
        var left = Left(now, known);
        if (left.Count == 0 && Others(now, known).Unseen is { } folder) return $"He said all of them. Look with list_folder into {folder} whether there are more, and do the same with those.";
        return left.Count == 0 ? null : $"Not done yet: {string.Join(", ", left.Take(20).Select(l => $"\"{l}\""))}. He named that too. Do it now, or use answer and say why not.";
    }

    /// <summary>Every file that he named, by its name or its number, and that is there, must have been touched. What he wants to keep does not count, and neither does a choice such as "delete the older one".</summary>
    public List<string> Left(IReadOnlyList<ChatLine> now, IReadOnlyCollection<string> known)
    {
        if ((_asked & (Wish.Delete | Wish.Move | Wish.Copy | Wish.Open)) == 0 || Choice().IsMatch(KeepOut().Replace(Orders.Mask(order), " "))) return [];
        var deeds = now.Where(l => l.Data is not null).Select(l => JsonNode.Parse(l.Data!) as JsonObject).OfType<JsonObject>()
            .Where(d => d["call"] is not null && ToolBook.Find(d["tool"]?.GetValue<string>()) is { Level: > 0 } or { Name: "undo" } && d["result"]?.GetValue<string>().StartsWith("Not done", StringComparison.Ordinal) == false).ToList();
        var touched = string.Join('\n', deeds.Select(d => d["call"]!.ToJsonString() + d["result"])).ToUpperInvariant();
        var left = Names(order).Where(n => known.Any(k => Same(Leaf(k), n)) && !Spared(n)).Concat(Meant(known)).Where(n => !touched.Contains(JsonText(n), StringComparison.Ordinal)).ToList();
        // "As a.txt, b.txt and c.txt": the first was made, and the others were forgotten.
        if (Renamed(order) is { Count: > 1 } made && deeds.Count > 0) left.AddRange(made.Where(n => !touched.Contains(JsonText(n), StringComparison.Ordinal)));
        // "The TNB bill and both offers": the small model copied the offers and said that there is no bill.
        left.AddRange(Must.Where(p => !SparedAt(p)).Select(Leaf).Where(n => !touched.Contains(JsonText(n), StringComparison.Ordinal) && !left.Contains(n)));
        // "Move report 1 to report 5": the AI looked for the first one only, moved it, and was content. What it never saw is missing as well.
        var leaves = deeds.SelectMany(d => Aims.Select(a => d["call"]![a])).SelectMany(n => n switch { JsonArray l => l.Select(i => i!.ToString()), null => [], var one => [one.ToString()] }).Select(Leaf).ToList();
        foreach (var n in _numbered)
        {
            var done = leaves.SelectMany(NumbersIn).ToHashSet();
            if (!n.Numbers.Any(done.Contains)) continue;
            left.AddRange(n.Numbers.Except(_kept.Numbers).Where(x => !done.Contains(x) && !_kept.Names.Any(k => NumbersIn(k).Contains(x)) && !left.Any(l => NumbersIn(l).Contains(x))).Take(50).Select(x => $"{n.Noun} {x}"));
        }
        return [.. left.Concat(Others(now, known).Left).Distinct(StringComparer.OrdinalIgnoreCase)];
    }
    /// <summary>"All weekly reports", "every offer", "semua laporan": the words behind it say what.</summary>
    [GeneratedRegex(@"\b(?:all|every|each|semua|kesemua|setiap|segala)\s+(?:(?:of|the|my|our|these|those|fail)\s+)*(?<w>\p{L}+(?:\s+(?!(?:in|from|to|into|on|at|and|then|of|dalam|dari|daripada|ke|dan)\b)\p{L}+){0,2})", How)] private static partial Regex AllOf();
    [GeneratedRegex(@"\b(?:everything|semuanya|kesemuanya)\b", How)] private static partial Regex Total();
    [GeneratedRegex(@"\b(?:the\s+(?:others?|rest|remaining\s+ones)|yang\s+lain|selebihnya)\b", How)] private static partial Regex TheOthers();
    /// <summary>"To a new folder called Important": that is where things go, and no folder that is meant to go.</summary>
    [GeneratedRegex(@"\b(?:into|in|to|ke(?: dalam)?|dalam)\s+(?:(?:a|an|the|my|one|that|this|satu|sebuah)\s+)*(?:(?:new|same|separate|baru)\s+)*folders?\b|\b(?:make|create|buat)\s+(?:(?:a|an|the|me|satu)\s+)*(?:new\s+)?folders?\b", How)] private static partial Regex NewFolder();
    [GeneratedRegex(@"\b(?:folders?|director(?:y|ies)|whole|entire|folder-folder|direktori)\b|கோப்புறை", How)] private static partial Regex FolderToo();
    [GeneratedRegex(@"^(?:files?|documents?|things?|items?|stuff|papers?|fail|dokumen|benda|contents?)$", How)] private static partial Regex AnyFile();
    /// <summary>Words behind which a condition stands. Then not every one of them is meant.</summary>
    [GeneratedRegex(@"\b(?:that|which|who|whose|where|old|older|newer|before|after|since|until|with|without|containing|contain|about|mention\w*|larger|bigger|smaller|over|under|if|whenever|last|this|empty|duplicate\w*|same|similar|yang|lama|lebih|sebelum|selepas|jika|kalau)\b", How)] private static partial Regex Only();
    private static string JsonText(string s) => JsonValue.Create(s).ToJsonString().Trim('"').ToUpperInvariant();

    /// <summary>Names he wrote himself: with an ending such as .docx, or in quotes.</summary>
    internal static List<string> Names(string text) => [.. File().Matches(text).Select(m => m.Groups["q"].Success ? m.Groups["q"].Value.Trim() : m.Value).Where(n => n.Length is >= 3 and <= 120).Select(n => Leaf(n)).Distinct(StringComparer.OrdinalIgnoreCase)];
    private static IEnumerable<string> Targets(ToolCall call) => Aims.Where(a => call.Tool.Args.Any(x => x.Name == a && x.Kind is "item" or "items")).SelectMany(a => call.Args[a] switch { JsonArray l => l.Select(i => i!.ToString()), null => [], var one => new[] { one.ToString() } });
    private static readonly string[] Aims = ["items", "file", "item"];
    private static string Leaf(string path) => path.TrimEnd('/', '\\').Split('/', '\\')[^1].Trim();
    private static string Bare(string name) => (Path.HasExtension(name) ? Path.GetFileNameWithoutExtension(name) : name).ToUpperInvariant();
    /// <summary>With or without its ending: he may write "offer 1" for "offer 1.docx".</summary>
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) || !(Path.HasExtension(a) && Path.HasExtension(b)) && Bare(a) == Bare(b) || a.EndsWith(" " + b, StringComparison.OrdinalIgnoreCase);
    private static string Key(ToolCall c) => $"{c.Tool.Name} {c.Args.ToJsonString()}";
    private static string Cut(string s) => PathRules.Cut(s.ReplaceLineEndings(" "));

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex("""
        "(?<q>[^"\n]{3,120})" | “(?<q>[^”\n]{3,120})” | (?<![\p{L}\d])'(?<q>[^'\n]{3,120})'(?![\p{L}\d]) | [\p{L}\p{M}\d_()~-]+(?:\.[\p{L}\p{M}\d_-]+)*\.(?:docx?|xlsx?|pptx?|pdf|txt|csv|md|jpe?g|png|gif|zip|mp4|mov|mp3|json|xml|html?|log|ini|cs|js|ts|py|sql|ya?ml|exe|msi|rtf|odt|eml|msg|heic|webp)\b
        """, How | RegexOptions.IgnorePatternWhitespace)] private static partial Regex File();
    [GeneratedRegex(@"^\s*(?:and\s+)?(?:then|after that|afterwards|next|finally|when|once|kemudian|lepas|selepas|pastu)\b|\b(?:it|its|them|they|that one|those|these|the same|the rest|the original|originals?|nya|itu|tu|tersebut)\b|பிறகு|அதை|அவை", How)] private static partial Regex Hangs();
    [GeneratedRegex(@"(?<noun>\p{L}[\p{L}\p{M}]{2,})(?:\s+|-|_)(?:(?<span>between|antara)\s+)?(?:(?:from|dari)\s+)?(?:(?:files?|no\.?|nos\.?|numbers?|nombor|fail|#)\s*)?(?<list>\d{1,6}(?:\s*(?:,\s*(?:and\s+|dan\s+|&\s*)?|\band\b|\bdan\b|&|\bto\b|\buntil\b|\btill\b|\bthrough\b|\bhingga\b|\bsampai\b|-|–)\s*(?:\k<noun>s?[\s_-]*)?\d{1,6})*)(?![\d.,:/]*\d|\s*(?:to|until|till|-|–|and|dan|hingga|sampai)\s*\d{1,2}(?:st|nd|rd|th)?\s+(?:jan\w*|feb\w*|mac\b|mar\w*|apr\w*|may\b|mei\b|jun\w*|jul\w*|aug\w*|ogos|sep\w*|oct\w*|okt\w*|nov\w*|dec\w*|dis\w*)\b|\s*(?:%|percent|am|pm|days?|weeks?|months?|years?|hours?|minutes?|hari|minggu|bulan|tahun|jam|kali|times|metres?|meters?|m|km|kg|gb|mb|copies|jan\w*|feb\w*|mar\w*|apr\w*|may|mei|jun\w*|jul\w*|aug\w*|ogos|sep\w*|oct\w*|okt\w*|nov\w*|dec\w*|dis\w*)\b)", How)] private static partial Regex NumberList();
    /// <summary>Words before a number that say how many, how much or when, and not which.</summary>
    [GeneratedRegex(@"^(?:first|last|top|next|previous|oldest|newest|latest|biggest|largest|smallest|over|under|above|below|than|about|around|nearly|almost|only|rm|myr|usd|sgd|pages?|steps?|parts?|line|lines|rows?|times?|size|version|year|month|day|date|january|february|march|april|may|june|july|august|september|october|november|december|januari|februari|mac|mei|jun|julai|ogos|oktober|disember|pukul|tarikh|tahun|langkah|baris|before|after|since|until|till|by|between|every|each|port|room|lot|unit|site|level|project|phase)$", How)] private static partial Regex NoNoun();
    /// <summary>Words that are a thing as often as a deed: "report 5", "draft 2".</summary>
    [GeneratedRegex(@"^(?:reports?|reviews?|drafts?|notes?|records?|orders?|logs?|checks?|screenshots?|summar(?:y|ies)|lists?|sheets?|nota|laporan)$", How)] private static partial Regex ThingToo();
    [GeneratedRegex(@"^(?:to|into|in|inside|under|onto|called|named|as|ke|dalam|kepada|bernama|sebagai)$", How)] private static partial Regex Leads();
    [GeneratedRegex(@"^(?:file|folder|document|number|item|entry|result|point|option|thing|photo|picture|fail|dokumen|nombor|gambar|perkara)$", How)] private static partial Regex AnyThing();
    [GeneratedRegex(@"\d{1,6}|to|until|till|through|hingga|sampai|-|–", How)] private static partial Regex NumberOrTo();
    [GeneratedRegex(@"\d+")] private static partial Regex AnyNumber();
    [GeneratedRegex(@"\b(?:in|on|to|into)\s+(?:a|the|one|another|my)\s+(?:new\s+)?copy\b|\b(?:leave|keep)\s+the\s+original\b|\b(?:do\s+not|don['’]?t|without)\s+(?:chang|touch|modify|alter|edit)\w*\s+the\s+original\b|\boriginal\b[^.!?]{0,20}\b(?:must|should|has to)\s+(?:stay|remain|not)\b|\bdalam\s+(?:satu\s+)?salinan\b", How)] private static partial Regex InCopy();
    [GeneratedRegex(@"^\s*(?:only|just|hanya)\s+", How)] private static partial Regex LeadingOnly();
    [GeneratedRegex(@"\([^)\n]{1,200}\)")] private static partial Regex Brackets();
    [GeneratedRegex(@"(?<!\d)(?:19[89]|20[0-4])\d(?!\d)")] private static partial Regex Year();
    [GeneratedRegex(@"^\s*(?:the\s+|my\s+)?\d+\s+(?!(?:and|or|dan|atau|hingga|sampai|to)\b)\p{L}{3,}", How)] private static partial Regex Count();
    [GeneratedRegex(@"^\s*(?:me\s+)?(?:a|one|another|the)?\s*(?:(?:cop(?:y|ies)|backups?|salinan|record|note|list|eye)\b|(?:posted|informed|updated|in\s+(?:mind|touch)|going|track|(?:it|this)\s+(?:short|simple|brief|up))\b)", How)] private static partial Regex KeepsCopy();
    [GeneratedRegex(@"\s*(?:,|;|\band\b|\bor\b|\bdan\b|\batau\b|&)\s*", How)] private static partial Regex Between();
    /// <summary>From here on it is no longer the name of the thing: "the TNB bill where it is".</summary>
    [GeneratedRegex(@"\s+(?:to(?=\s+(?:Archive|Desktop|Documents|Downloads|Pictures|Music|Videos)\b)|(?:from|for|to)(?!\s+(?-i:\p{Lu}))|in|on|at|where|as|into|because|since|it|is|are|which|that|alone|untouched|there|please|di|dalam|daripada|kerana|untuk|ke|kepada(?!\s+(?-i:\p{Lu})))\b", How)] private static partial Regex Rest();
    [GeneratedRegex(@"[\p{L}\p{M}\d][\p{L}\p{M}\d_-]*")] private static partial Regex WordsOf();
    /// <summary>Words that name no certain thing.</summary>
    [GeneratedRegex(@"^(?:them|they|biggest|smallest|largest|bigger|smaller|larger|anything|everything|nothing|something|others?|rest|else|files?|folders?|documents?|things?|ones?|originals?|cop(?:y|ies)|away|out|open|there|more|newest|oldest|latest|last|first|only|same|list|desktop|downloads?|pictures|music|videos|page|now|yet|just|also|even|really|necessary|needed|necessarily|sure|delete|move|copy|rename|change|touch|remove|open|write|apa-apa|fail|dokumen|yang|lain|semua|asal|four|five|six|seven|eight|nine|ten|two|three)$", How)] private static partial Regex Idle();
    [GeneratedRegex(@"\b(?:first|last|top|newest|oldest|latest|at least|only|pertama|terakhir)\b", How)] private static partial Regex HowMany();
    [GeneratedRegex(@"\b(?:keep|leave|(?<=\b(?:but|and)\s+)(?:save|rescue)(?=\s+(?:the|my|our)\b[^.;]*\bfirst\b)|except(?:\s+for)?|excluding|apart\s+from|other\s+than|besides|(?<=(?:^|[,;(]|\b(?:but|and|or|that\s+(?:is|are)|which\s+(?:is|are)|yang))\s*)(?:not|bukan)|spare|skip(?:ping)?|(?<=\b(?:all|every\w*|each|semua)\s+(?:(?:the|my|our|of)\s+)*(?:[\p{L}\d]+\s+){0,4})but(?=\s+(?:the|my|our|this|that|these|those|his|her|reports?|files?|\d+)\b|\s+(?-i:\p{Lu}))|(?:do\s+not|don['’]?t|never)\s+(?:delete|remove|touch|move|copy|change|rename)|kecuali|kekalkan|jangan\s+(?:padam|buang|sentuh|alih\w*|pindah\w*|ubah|salin))\s+(?<r>[^.;!?\n]{1,160})|(?:(?<=^|[.;,(!?\n]\s*|\b(?:but|and|dan|tapi)\s+)(?:(?:but|and|dan|tapi)\s+)?(?:only\s+|just\s+|hanya\s+)?)(?<r>[^\s,.;!?\n](?:[^,;!?\n.]|\.(?=\w)){1,60}?)\s+(?:(?:can|must|should|has\s+to|have\s+to|is\s+to|are\s+to|may|perlu|mesti)\s+)?(?:stays?|remains?|kekal|tinggal)(?=\s*(?:[.;,!?\n)]|$|there\b|where\b|in\s+place\b|as\b|untouched\b))|(?<r>[^.;!?,\n]{1,60}?)\s*தவிர", How)] private static partial Regex KeepOut();
    /// <summary>He leaves it open which of the things he named is meant.</summary>
    [GeneratedRegex(@"\b(?:the\s+(?:old|new|older|newer|oldest|newest|larger|smaller|bigger|cheaper|dearer|other|wrong|empty|shorter|longer)\s*(?:one|file|version|copy)?|whichever|either|one\s+of|if|unless|or|yang\s+(?:lama|baru|lebih|paling)|salah\s+satu|jika|kalau|atau)\b", How)] private static partial Regex Choice();
    [GeneratedRegex(@"\b(?:in|into|to|as|onto|called|named|dalam|ke|kepada|sebagai|bernama)\s+(?<n>""?[\p{L}\p{M}\d_() ~-]{1,80}\.[A-Za-z0-9]{2,5}\b)", How)] private static partial Regex Into();
    [GeneratedRegex(@"\b(?:called|named|name it|call it|with the name|bernama|namakan(?: ia)?|dengan nama)\s+(?<n>[^\n,;.!?]{2,80}?)(?=\s+(?:in|on|into|to|under|inside|at|with|and|for|dalam|di|pada|dan|ke)\b|[\n,;!?]|\.(?:\s|$)|$)", How)] private static partial Regex Called();
    [GeneratedRegex(@"\b(?:as|to|into|called|named|name\s+it|call\s+it|ke|sebagai|bernama|namakan|menjadi|jadi)\s+", How)] private static partial Regex NewOne();
    [GeneratedRegex(@"\b(?:rename|re-name|new (?:file ?)?name|(?:change|switch) (?:the |its |their )?(?:file ?)?names?|(?:tukar|ubah)(?:kan)? nama\w*|namakan)\b|பெயர்? ?மாற்ற|பெயரை மாற்று", How)] private static partial Regex NewName();
    [GeneratedRegex(@"(?<w>(?:[\p{L}\p{M}\d.&'’_""“”-]+\s+){1,5})(?:windows?|apps?|applications?|dialogue?|tabs?|programs?|programmes?)\b|\b(?:tetingkap|aplikasi|program)\s+(?<w>[\p{L}\d.&_-]+)", How)] private static partial Regex WindowOf();
    [GeneratedRegex(@"\b(?:in|into|inside|on|to|from|dalam|di|ke)\s+(?:(?:my|the|an?|open)\s+)*(?<w>excel|word|powerpoint|notepad|chrome|edge|firefox|brave|opera|outlook|whatsapp|telegram|teams|zoom|slack|discord|gmail|zoho|calculator|paint)\b", How)] private static partial Regex Programs();
    [GeneratedRegex(@"^(?:into|onto|inside|at|by|if|then|also|now|just|here|look|go|ok(?:ay)?|yes|no|its|his|her|their|your|these|those|every|each|some|di|ke|se)$", How)] private static partial Regex Little();
    /// <summary>Words that name no certain window.</summary>
    [GeneratedRegex(@"^(?:open|opened|front|current|active|other|others|top|first|second|third|last|same|new|main|small|big|large|whole|next|previous|right|left|correct|pop-?up|single|only|two|three|terbuka|semua|lain|pertama|kedua|ini|itu|saya)$", How)] private static partial Regex AnyWindow();
    [GeneratedRegex(@"chrome|edge|firefox|brave|opera|browser", How)] private static partial Regex Browsers();
    [GeneratedRegex(@"mail|outlook|inbox|thunderbird", How)] private static partial Regex Mails();
    [GeneratedRegex(@"[\p{L}\p{M}\d]+")] private static partial Regex Words();
    [GeneratedRegex(@"\b(?:times|twice|until|till|scroll\w*|again|keep|repeat\w*|\d+|four|five|six|seven|eight|nine|ten|kali|sehingga|hingga|tatal|ulang\w*)\b", How)] private static partial Regex Often();
    private static Regex Meant(string key) => key.ToLowerInvariant() switch
    {
        "enter" => KeyEnter(), "escape" => KeyEscape(), "tab" => KeyTab(), "space" => KeySpace(), "f5" => KeyFresh(), "ctrl+s" => KeySave(), "ctrl+z" => KeyBack(), "ctrl+a" => KeyAll(), "ctrl+f" => KeyFind(), "ctrl+p" => KeyPrint(), _ => KeyWay(),
    };
    [GeneratedRegex(@"\b(?:enter|return|submit|send|confirm|ok(?:ay)?|search|go|new line|next line|hantar|cari|sahkan)\b|அனுப்பு", How)] private static partial Regex KeyEnter();
    [GeneratedRegex(@"\b(?:esc|escape|cancel|close|dismiss|leave|exit|batal|tutup|keluar)\b|மூடு|ரத்து", How)] private static partial Regex KeyEscape();
    [GeneratedRegex(@"\btab\b|\bnext (?:field|box|cell)\b", How)] private static partial Regex KeyTab();
    [GeneratedRegex(@"\b(?:space(?: ?bar)?|play|pause|tick|main|jeda)\b", How)] private static partial Regex KeySpace();
    [GeneratedRegex(@"\b(?:f5|refresh|reload|muat semula|segar\w*)\b", How)] private static partial Regex KeyFresh();
    [GeneratedRegex(@"\b(?:save|ctrl|control|simpan)\b|சேமி", How)] private static partial Regex KeySave();
    [GeneratedRegex(@"\b(?:undo|ctrl|control|back|batal)\b", How)] private static partial Regex KeyBack();
    [GeneratedRegex(@"\b(?:all|everything|ctrl|control|semua)\b", How)] private static partial Regex KeyAll();
    [GeneratedRegex(@"\b(?:find|search|ctrl|control|cari)\b", How)] private static partial Regex KeyFind();
    [GeneratedRegex(@"\b(?:print|ctrl|control|cetak)\b", How)] private static partial Regex KeyPrint();
    [GeneratedRegex(@"\b(?:scroll\w*|page|down|up|left|right|top|bottom|next|previous|arrows?|start|end|home|beginning|tatal|bawah|atas|kiri|kanan|hujung)\b", How)] private static partial Regex KeyWay();
    /// <summary>Words that say: the old one may go.</summary>
    [GeneratedRegex(@"\b(?:overwrite|over-write|replace (?:it|that|this|the (?:file|old|whole|existing|content)|its? content)|rewrite|re-write|write (?:\p{L}+ ){0,4}(?:anew|again|new)|start (?:over|again|anew)|from scratch|new version|redo|tulis semula|ganti(?:kan)?(?: fail| yang lama)?|timpa)\b|மீண்டும் எழுது", How)] private static partial Regex Again();
    [GeneratedRegex(@"\b(?:add|append|insert|tambah\w*|masukkan|also put|include)\b|சேர்", How)] private static partial Regex Adds();
    [GeneratedRegex(@"does not exist|not found|outside the folders|no number \d+ in|not stand in the file|more than once|He asked to|He wrote|is another one")] private static partial Regex Astray();
    [GeneratedRegex(@"\b(?:all|every|each|everything|whole|entire|any|others?|rest|similar|like|semua|setiap|segala|lain)\b|எல்லா|அனைத்து|மற்ற", How)] private static partial Regex Many();
    [GeneratedRegex(@"^\s*(?:(?:ok(?:ay)?|so|hey|hi|hello|well|first(?:ly)?|first of all|also|and|then|now|please|just|btw|eh|ya|yo|second(?:ly)?|third(?:ly)?|finally|lastly|next|quick question)\b[\s,:]*)*(?:what(?:['’]?s)?|when(?:['’]?s)?|where(?:['’]?s)?|who(?:['’]?s)?|whom|whose|which|why|how(?:['’]?s)?|is|are|was|were|do|does|did|has|have|apa\w*|bila\w*|siapa\w*|mana|berapa\w*|kenapa|ada\w*)\b", How)] private static partial Regex Asking();
    [GeneratedRegex(@"^\s*(?:and\s+|also\s+|please\s+)*(?:(?:can|could|will|would|may)\s+you|boleh(?:kah)?\s|bolehkah|tolong)\b", How)] private static partial Regex Asked();
    [GeneratedRegex(@"^\s*(?:yes|yeah|yep|ok(?:ay)?|sure|go ahead|do (?:it|that|so)|please do|correct|right|exactly|confirmed?|proceed|ya|yup|boleh|baik|betul|teruskan|buatlah|ஆம்|சரி|செய்)\b", How)] private static partial Regex Yes();
}
