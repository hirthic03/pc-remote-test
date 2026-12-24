namespace PcRemote.Core;

/// <summary>Every place this program reads or writes. Nothing outside this list is touched.</summary>
public sealed record AppPaths(string Program, string Data, string Inbox)
{
    /// <summary>The first word of our pipe names. Tests use another one, so that they never meet the real thing.</summary>
    public string PipePrefix { get; init; } = "PcRemote";
    /// <summary>Who runs each part. Whoever asks a part checks this first, so that no other program can pose as it.</summary>
    public IReadOnlyDictionary<string, string> PipeOwners { get; init; } = new Dictionary<string, string>();
    public PipeAddress Pipe(string part) => new($"{PipePrefix}.{part}", PipePrefix == "PcRemote" ? PipeOwners.GetValueOrDefault(part) ?? "nobody" : null);

    public string Config => Path.Combine(Data, "config.json");
    public string Phone => Path.Combine(Data, "phone.json");
    public string SetupCode => Path.Combine(Data, "setup-code.json");
    public string Log => Path.Combine(Data, "log");
    /// <summary>Written by the small helper in the owner's own session. The gateway only reads it.</summary>
    public string NightInbox => Path.Combine(Inbox, "night.json");
    /// <summary>Also written by the helper: which private addresses belong to one device.</summary>
    public string TailnetInbox => Path.Combine(Inbox, "tailnet.json");
    /// <summary>While this file exists, the AI does nothing on the PC. The owner makes and removes it with the icon near the clock.</summary>
    public string HandsStopped => Path.Combine(Inbox, "hands-stopped");
    /// <summary>A named event of Windows that exists as long as the phone may see the screen. Whoever sits at the PC sets it with the icon near the clock, and the screen is gone for the phone.</summary>
    public string LiveSign => $"Global\\{PipePrefix}.Live";
    /// <summary>While this file exists, nobody gets in. Only someone at the PC can remove it.</summary>
    public string Closed => Path.Combine(Data, "closed.json");

    /// <summary>Everything the owner said to the AI and got back.</summary>
    public string Chats => Path.Combine(Data, "chats.db");
    /// <summary>The buttons the owner saved, and where his phone wants to be told that something waits.</summary>
    public string Recipes => Path.Combine(Data, "buttons.json");
    public string Push => Path.Combine(Data, "push.json");
    /// <summary>What he wants to be reminded of, and when.</summary>
    public string Mail => Path.Combine(Data, "mail.json");
    public string Reminders => Path.Combine(Data, "reminders.json");
    /// <summary>Whether the big model may think about hard questions by itself, and what it is thinking about right now.</summary>
    public string Think => Path.Combine(Data, "think.json");
    /// <summary>Which big model Model Keeper made the main one, and which one it replaced.</summary>
    public string MainModel => Path.Combine(Data, "main-model.json");
    /// <summary>The owner's other PCs, only their names, for the app that comes from this one.</summary>
    public string Siblings => Path.Combine(Data, "pcs.json");
    /// <summary>How often each tool was used with the owner's tap and without trouble.</summary>
    public string Trust => Path.Combine(Data, "trust.json");
    /// <summary>While this file exists, the AI asks before every change.</summary>
    public string AskFirst => Path.Combine(Data, "ask-first");
    /// <summary>Which folders the AI may look into and change. Every part reads it, only an administrator writes it.</summary>
    public string FolderRules => Path.Combine(Path.GetDirectoryName(Data)!, "folders.json");
    /// <summary>The administrator helper's own folder: which phone may sign, its log, its passing files. Windows itself and administrators only.</summary>
    public string Admin => Path.Combine(Path.GetDirectoryName(Data)!, "admin");
    public string AdminPin => Path.Combine(Admin, "phone.json");
    public string AdminLog => Path.Combine(Admin, "log");
    public string AdminWork => Path.Combine(Admin, "work");
    /// <summary>The model server's own folder: settings, repaired model copies, its log. Only the brain service and administrators.</summary>
    public string Brain => Path.Combine(Path.GetDirectoryName(Data)!, "brain");
    public string BrainSettings => Path.Combine(Brain, "brain.json");
    /// <summary>The only folder the brain service may write in: what a model server said before it failed.</summary>
    public string BrainLog => Path.Combine(Brain, "log");

    public static AppPaths Windows()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return new AppPaths(
            Path.Combine(programFiles, "PcRemote"),
            Path.Combine(programData, "PcRemote", "private"),
            Path.Combine(programData, "PcRemote", "inbox"))
        { PipeOwners = new Dictionary<string, string> { ["brain"] = ServiceSid.Of("PcRemoteBrain"), ["admin"] = ServiceSid.System } };
    }

    public static AppPaths Under(string root) =>
        new(Path.Combine(root, "program"), Path.Combine(root, "private"), Path.Combine(root, "inbox")) { PipePrefix = "PcRemoteTest-" + Path.GetFileName(root) };
}
