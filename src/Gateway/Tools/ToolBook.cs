using System.Text.Json.Nodes;

namespace PcRemote.Gateway;

/// <param name="Kind">text, number, item (a number from a list, or a path), items (one or several of them), place (a path that may be new), or one of a few words separated by |.</param>
public sealed record Arg(string Name, string Kind, bool Needed, string About);

/// <param name="Level">0 look, 1 can be undone, 2 needs a tap, 3 needs the passkey over exactly this command, 4 never.</param>
/// <param name="Where">gateway, hands or admin: the part that carries it out.</param>
/// <param name="Outside">Its result holds text that others may have written, so the model must not take orders from it.</param>
/// <param name="Doing">What the owner reads while it happens. {0} is the most important argument.</param>
public sealed record Tool(string Name, string Box, int Level, string Where, bool Outside, string Doing, string About, params Arg[] Args)
{
    /// <summary>A tool can lie in more than one box, for example those that find a file.</summary>
    public bool In(string box) => Box.Split(' ').Contains(box);
    /// <summary>Shown to the model only when he asks for it. One tool more in every question about his files made the small model look around for nothing: 147 seconds where it had been 54.</summary>
    public bool OnWish => Name == "give_file";
}

public sealed record ToolCall(Tool Tool, JsonObject Args)
{
    public string? Text(string name) => Args[name] switch { null => null, JsonArray a => string.Join(", ", a.Select(i => i!.ToString())), JsonValue v when v.TryGetValue<string>(out var s) => s, var other => other.ToJsonString() };
    public int? Number(string name) => Args[name] is JsonValue v ? v.TryGetValue<int>(out var i) ? i : v.TryGetValue<string>(out var s) && int.TryParse(s, out var j) ? j : null : null;
    /// <summary>One line for the owner, the log and the approval.</summary>
    public string Say()
    {
        var first = Tool.Args.Select(a => Text(a.Name)).FirstOrDefault(t => t is not null) ?? "";
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, Tool.Doing, PathRules.Cut(first), Tool.Args.Length > 1 ? PathRules.Cut(Text(Tool.Args[1].Name) ?? "") : "").Trim()
            + (Tool.Name.StartsWith("find_", StringComparison.Ordinal) && Text("folder") is { } where ? $" in {PathRules.Cut(where)}" : "");
    }
}

/// <summary>Every tool there is. What is not in this book cannot be done.</summary>
public static class ToolBook
{
    private static readonly Arg Folder = new("folder", "item", false, "a number, a path, or a name like documents, desktop, downloads");

    public static readonly IReadOnlyList<Tool> All =
    [
        new("list_folder", "files change", 0, "hands", true, "Looking into {0}", "what is in a folder, newest first", Folder with { Needed = true }),
        new("find_files", "files change script", 0, "hands", true, "Looking for files named {0}", "find files and folders by words in their name",
            new Arg("words", "text", true, "words from the name, or an ending like .pdf"), Folder),
        new("find_text", "files script", 0, "hands", true, "Looking inside files for {0}", "find files that hold some words (text, Word, Excel, PowerPoint, PDF)",
            new Arg("words", "text", true, "the exact words to look for"), Folder),
        new("read_file", "files change script", 0, "hands", true, "Reading {0}", "read a file: text, Word, Excel, PowerPoint or PDF",
            new Arg("file", "item", true, "a number or a path"), new Arg("part", "number", false, "which part of a long file, 1 is the first")),
        new("give_file", "files", 0, "hands", false, "Handing {0} over to your phone", "hand a file over to his phone, only when he asks to send, share or download a file", new Arg("file", "item", true, "a number or a path")),

        new("make_folder", "change", 1, "hands", false, "Making the folder {0}", "make a new folder", new Arg("folder", "place", true, "where, such as documents/Offers 2027")),
        new("write_file", "change", 1, "hands", false, "Writing {0}", "write a new text, Word (.docx) or Excel (.xlsx) file. Never for a file that is there already", new Arg("file", "place", true, "where, with its ending, such as documents/letter.docx"),
            new Arg("text", "text", true, "the whole content. In Word # makes a heading and - a point. In Excel one line is one row, with | between the cells")),
        new("edit_file", "change", 1, "hands", false, "Changing {0}", "change words in a text or Word file, or cells of one row in an Excel file. For Excel, find is the row as it was shown, with |, and replace is the same row with the new cell in it. Read the file first", new Arg("file", "item", true, "a number or a path"), new Arg("find", "text", true, "the exact words to take out, long enough to stand there only once"),
            new Arg("replace", "text", false, "the words to put there")),
        new("add_to_file", "change", 1, "hands", false, "Adding to {0}", "add lines to a text or Word file, or rows to an Excel file. What stands there stays", new Arg("file", "item", true, "a number or a path"), new Arg("text", "text", true, "only the new lines. In Excel one line is one row, with | between the cells"),
            new Arg("where", "end|start", false, "end if not given"), new Arg("sheet", "text", false, "for Excel, the name of the sheet")),
        new("move_items", "change", 1, "hands", false, "Moving {0} to {1}", "move files or folders, or give one a new name", new Arg("items", "items", true, "one number, a list of numbers like [2,3], or a path"), new Arg("to", "place", true, "the folder to put them in, or the new path of one thing")),
        new("copy_items", "change", 1, "hands", false, "Copying {0} to {1}", "copy files or folders", new Arg("items", "items", true, "one number, a list of numbers, or a path"), new Arg("to", "place", true, "the folder to put them in, or the new path of one thing")),
        new("delete_items", "change", 2, "hands", false, "Deleting {0}", "delete files or folders. They can be brought back", new Arg("items", "items", true, "one number, a list of numbers, or a path")),
        new("open_item", "change", 1, "hands", false, "Opening {0} on the PC", "open a document or folder on the PC's own screen", new Arg("item", "item", true, "a number or a path")),
        new("undo", "change", 0, "gateway", false, "Undoing the last change", "take back the last change made in this chat"),

        new("run_script", "script", 2, "hands", true, "Running a script: {0}", "run a small Windows PowerShell 5.1 script in a closed box without network",
            new Arg("about", "text", true, "what it does, in one plain sentence for the owner"),
            new Arg("script", "text", true, "the script. Copies of the files are in the folder .\\in under their own names. What it prints with Write-Output is the result. New files go to .\\out"),
            new Arg("files", "items", false, "the files it needs: one number, a list of numbers, or a path")),

        new("pc_status", "pc", 0, "gateway", false, "Reading the PC's meters", "temperature and memory of the graphics card, processor, memory, free disk space, how long the PC is on"),
        new("night_status", "pc", 0, "gateway", false, "Looking at the Night worker", "what the Night worker is doing and how far it is"),
        new("list_programs", "pc", 0, "hands", true, "Looking at the running programs", "running programs, with memory and processor use",
            new Arg("sort", "memory|processor", false, "what to sort by")),
        new("list_windows", "pc screen click", 0, "hands", true, "Looking at the open windows", "the windows that are open now"),
        new("read_window", "screen click", 0, "hands", true, "Reading the window {0}", "what stands in a window, with numbers for its buttons and fields", new Arg("window", "text", true, "words from its title")),
        new("click_control", "click", 2, "hands", false, "Clicking {0}", "click a button, link, tab or entry", new Arg("control", "item", true, "its number from read_window")),
        new("type_text", "click", 2, "hands", false, "Typing into {0}", "put text into a field. What stood there is replaced", new Arg("control", "item", true, "its number from read_window"), new Arg("text", "text", true, "the text")),
        new("press_key", "click", 2, "hands", false, "Pressing {1} in {0}", "press one key", new Arg("window", "text", true, "words from its title"), new Arg("key", "enter|escape|tab|space|page down|page up|up|down|left|right|home|end|f5|ctrl+s|ctrl+z|ctrl+a|ctrl+f|ctrl+p", true, "the key")),
        new("take_picture", "screen", 2, "hands", false, "Taking a picture of the screen {0}", "show the owner a picture of the screen or of one window. You cannot see it yourself", new Arg("window", "text", false, "words from its title, for one window only")),
        new("recent_errors", "pc", 0, "hands", true, "Reading Windows' own error log", "errors that Windows noted lately", new Arg("hours", "number", false, "how far back, 24 if not given")),
        new("service", "admin", 3, "admin", false, "{1} the service {0}", "start, stop or restart a Windows service", new Arg("name", "text", true, "its short name, the one in brackets in list_services"), new Arg("do", "start|stop|restart", true, "what to do")),
        new("restart_pc", "admin", 3, "admin", false, "{0} the PC", "restart the PC or shut it down in one minute, or call that off", new Arg("do", "restart|shutdown|cancel", true, "what to do")),
        new("install_program", "admin", 3, "admin", false, "Installing {0}", "install or update a program from Microsoft's package list", new Arg("id", "text", true, "its exact winget id, such as 7zip.7zip or Google.Chrome")),
        new("admin_command", "admin", 3, "admin", true, "Running as administrator: {0}", "run a short Windows PowerShell 5.1 script with administrator rights, for anything the other tools cannot do. Plain commands only, no .NET calls",
            new Arg("about", "text", true, "what it does, in one plain sentence for the owner"), new Arg("script", "text", true, "the script")),

        new("open_program", "pc", 1, "hands", false, "Opening {0} on the PC", "open a program from the Start menu on the PC's own screen", new Arg("name", "text", true, "its name, such as Google Chrome")),
        new("close_program", "pc", 2, "hands", false, "Closing {0}", "close a program that has a window, as if its X was clicked", new Arg("name", "text", true, "its name as list_windows shows it")),
        // Not in any box: the AI does not see these. Code reads such orders itself, see Agent.RemindAsync.
        new("set_reminder", "own", 1, "gateway", false, "Setting a reminder: {0}", "remind him at a time", new Arg("about", "text", true, "of what"), new Arg("at", "text", true, "when"), new Arg("every", "text", false, "how often")),
        new("move_reminder", "own", 1, "gateway", false, "Moving the reminder: {0}", "move a reminder to another time", new Arg("text", "text", true, "what it says"), new Arg("which", "text", true, "its name inside PC Remote"), new Arg("at", "text", true, "when"), new Arg("every", "text", false, "how often")),
        new("cancel_reminder", "own", 1, "gateway", false, "Deleting the reminder: {0}", "delete a reminder", new Arg("text", "text", true, "what it says"), new Arg("which", "text", true, "its name inside PC Remote")),

        new("send_mail", "own", 2, "gateway", false, "Sending an email to {0}", "send an email, see Agent.MailAsync", new Arg("to", "text", true, "to whom"), new Arg("subject", "text", true, "what it is about"), new Arg("text", "text", true, "what it says"), new Arg("from", "text", true, "from which account"), new Arg("files", "text", false, "what goes with it")),

        new("list_services", "pc admin", 0, "hands", true, "Looking at the Windows services", "Windows services and whether they run", new Arg("words", "text", false, "a word from the name")),
    ];

    public static readonly IReadOnlyDictionary<string, string> Boxes = new Dictionary<string, string>
    {
        ["files"] = "find, list, read or search files and folders on the PC",
        ["change"] = "make a new text, Word or Excel file, change, rename, move, copy or delete files and folders, show a file on the PC's own screen, and undo that",
        ["script"] = "go through all files of a kind or hundreds of rows with a small script, only when he speaks of all files, rows or CSVs",
        ["screen"] = "see what stands in the open windows on the PC's screen, or take a picture of the screen",
        ["click"] = "click, type or press a key in an open window, only when he asks for that",
        ["admin"] = "change Windows itself: start or stop services, restart or shut down the PC, install programs, scheduled tasks",
        ["pc"] = "the PC itself: heat, memory, disk space, running programs, open windows, errors, the Night worker, and opening or closing a program (not a file)",
    };

    public static Tool? Find(string? name) => All.FirstOrDefault(t => t.Name == name);

    /// <summary>The shape of one action. The model server lets nothing else through.</summary>
    public static JsonObject Shape(IEnumerable<Tool> tools, params string[] endings)
    {
        static JsonObject One(string name, JsonObject args, JsonArray needed) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("tool", "args"),
            ["properties"] = new JsonObject { ["tool"] = new JsonObject { ["const"] = name }, ["args"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = args, ["required"] = needed } },
        };
        static JsonObject Kind(string k) => k switch
        {
            "text" => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 6000 },
            "number" => new() { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 100000 },
            "place" => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 400 },
            "items" => new() { ["anyOf"] = new JsonArray(new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 9999 }, new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 9999 }, ["minItems"] = 1, ["maxItems"] = 200 },
                new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 400 }) },
            "item" => new() { ["anyOf"] = new JsonArray(new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 9999 }, new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 400 }) },
            _ => new() { ["enum"] = new JsonArray([.. k.Split('|').Select(w => (JsonNode)w)]) },
        };
        var all = new JsonArray();
        foreach (var t in tools)
        {
            var args = new JsonObject();
            var needed = new JsonArray();
            foreach (var a in t.Args) { args[a.Name] = Kind(a.Kind); if (a.Needed) needed.Add((JsonNode)a.Name); }
            all.Add((JsonNode)One(t.Name, args, needed));
        }
        foreach (var e in endings) all.Add((JsonNode)One(e, [], []));
        return new JsonObject { ["anyOf"] = all };
    }

    /// <summary>Checks an action against the book once more. The shape is forced already, but a rule that holds only in one place is no rule.</summary>
    public static ToolCall Check(string? name, JsonObject? args)
    {
        var tool = Find(name) ?? throw new RefusedException($"There is no tool called \"{PathRules.Cut(name ?? "")}\".");
        var clean = new JsonObject();
        foreach (var a in tool.Args)
        {
            var v = args?[a.Name];
            if (v is null || v is JsonValue w && w.TryGetValue<string>(out var s) && s.Trim().Length == 0) { if (a.Needed) throw new RefusedException($"{tool.Name} needs \"{a.Name}\": {a.About}."); continue; }
            var ok = a.Kind switch
            {
                "text" or "place" => v is JsonValue t && t.TryGetValue<string>(out _),
                "number" => v is JsonValue n && (n.TryGetValue<int>(out _) || n.TryGetValue<string>(out var d) && int.TryParse(d, out _)),
                "item" => v is JsonValue i && (i.TryGetValue<int>(out _) || i.TryGetValue<string>(out _)),
                "items" => v is JsonValue x ? x.TryGetValue<int>(out _) || x.TryGetValue<string>(out _) : v is JsonArray { Count: > 0 and <= 200 } list && list.All(l => l is JsonValue y && (y.TryGetValue<int>(out _) || y.TryGetValue<string>(out _))),
                _ => v is JsonValue e && e.TryGetValue<string>(out var one) && a.Kind.Split('|').Contains(one),
            };
            if (!ok) throw new RefusedException($"\"{a.Name}\" of {tool.Name} must be {a.About}.");
            clean[a.Name] = v.DeepClone();
        }
        if (args is not null && args.Select(p => p.Key).FirstOrDefault(k => tool.Args.All(a => a.Name != k)) is { } odd) throw new RefusedException($"{tool.Name} knows no \"{PathRules.Cut(odd)}\".");
        return new ToolCall(tool, clean);
    }
}
