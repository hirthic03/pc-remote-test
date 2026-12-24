using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MimeKit;
using MimeKit.Utils;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>One of his mail accounts. The password is locked with Windows' own means and can be opened on this PC only.</summary>
public sealed record MailAccount
{
    [JsonPropertyName("address")] public required string Address { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("host")] public required string Host { get; init; }
    [JsonPropertyName("port")] public required int Port { get; init; }
    [JsonPropertyName("start")] public bool Start { get; init; }
    [JsonPropertyName("user")] public required string User { get; init; }
    [JsonPropertyName("secret")] public required string Secret { get; init; }
}
public sealed record MailBook
{
    [JsonPropertyName("accounts")] public List<MailAccount> Accounts { get; init; } = [];
    /// <summary>People he has written to, by the name that he used.</summary>
    [JsonPropertyName("people")] public Dictionary<string, string> People { get; init; } = [];
    /// <summary>A mail that was being sent when the program ended.</summary>
    [JsonPropertyName("open")] public OpenMail? Open { get; init; }
}
public sealed record OpenMail([property: JsonPropertyName("to")] string To, [property: JsonPropertyName("subject")] string Subject, [property: JsonPropertyName("at")] DateTimeOffset At);
public sealed record MailView([property: JsonPropertyName("address")] string Address, [property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("host")] string Host);
/// <param name="Kind">gmail, zoho or other.</param>
/// <param name="Place">For Zoho: com, in, eu, com.au, jp, ca or sa, as in the address of its web page.</param>
public sealed record NewMail([property: JsonPropertyName("kind")] string? Kind, [property: JsonPropertyName("address")] string? Address, [property: JsonPropertyName("name")] string? Name, [property: JsonPropertyName("password")] string? Password, [property: JsonPropertyName("place")] string? Place, [property: JsonPropertyName("host")] string? Host, [property: JsonPropertyName("port")] int? Port);

/// <summary>A file that goes with a mail, as it was when he saw the draft.</summary>
public sealed record Enclosed(string Name, string Path, byte[] Data);
/// <summary>A mail as he sees it, before it is sent.</summary>
public sealed record Draft(string From, IReadOnlyList<string> To, IReadOnlyList<string> Cc, string Subject, string Text, IReadOnlyList<Enclosed> Files)
{
    public JsonObject ToJson(IEnumerable<string> accounts) => new()
    {
        ["from"] = From, ["accounts"] = new JsonArray([.. accounts.Select(a => (JsonNode)a)]), ["to"] = string.Join(", ", To), ["cc"] = string.Join(", ", Cc), ["subject"] = Subject, ["text"] = Text,
        ["files"] = new JsonArray([.. Files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["size"] = Postman.Mb(f.Data.Length) })]),
    };
}

/// <summary>His mail accounts, and the way out for a mail that he has said yes to.</summary>
public sealed class PostBox(AppPaths paths, IPostman postman, ChainedLog log, TimeProvider time) : IDisposable
{
    public void Dispose() => _one.Dispose();
    public const int MostTo = 20, MostText = 20_000, MostSubject = 250, MostAccounts = 6;
    /// <summary>Packed for mail, files grow by a third, and Gmail takes 25 MB in all.</summary>
    public const long MostFiles = 18_000_000;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _one = new(1, 1);

    private MailBook Read()
    {
        try { return AtomicFile.ReadOrNull(paths.Mail) is { } b ? JsonSerializer.Deserialize(b, GatewayJson.Default.MailBook) ?? new MailBook() : new MailBook(); }
        catch (JsonException) { return new MailBook(); }
    }
    private void Write(MailBook b) => AtomicFile.Write(paths.Mail, JsonSerializer.SerializeToUtf8Bytes(b, GatewayJson.Default.MailBook));

    public IReadOnlyList<MailView> View() { lock (_gate) return [.. Read().Accounts.Select(a => new MailView(a.Address, a.Name, a.Host))]; }

    // ------------------------------------------------------------------ accounts

    private static readonly byte[] Salt = "PC Remote, mail"u8.ToArray();
    internal static string Lock(string password)
    {
        var plain = Encoding.UTF8.GetBytes(password);
        return OperatingSystem.IsWindows() ? "w:" + Convert.ToBase64String(ProtectedData.Protect(plain, Salt, DataProtectionScope.LocalMachine)) : "t:" + Convert.ToBase64String(plain);
    }
    internal static string Unlock(string secret)
    {
        try
        {
            var b = Convert.FromBase64String(secret[2..]);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows() && secret.StartsWith("w:", StringComparison.Ordinal) ? ProtectedData.Unprotect(b, Salt, DataProtectionScope.LocalMachine) : b);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentOutOfRangeException) { throw new RefusedException("The password of this mail account can no longer be opened on this PC. Remove the account on the page PC and connect it again."); }
    }

    /// <summary>The servers to try, one after the other. Zoho has one for free and personal accounts and another one for paid ones, and does not say which.</summary>
    internal static IReadOnlyList<MailServer> Servers(NewMail n)
    {
        if (n.Kind == "gmail") return [new("smtp.gmail.com", 465, false), new("smtp.gmail.com", 587, true)];
        if (n.Kind == "zoho")
        {
            var place = n.Place is null or "" ? "com" : n.Place;
            if (place is not ("com" or "in" or "eu" or "com.au" or "jp" or "sa" or "ca")) throw new RefusedException("Choose where your Zoho Mail is.");
            var end = place == "ca" ? "zohocloud.ca" : "zoho." + place;
            var own = n.Address!.EndsWith("@zohomail." + place, StringComparison.OrdinalIgnoreCase) || n.Address.EndsWith("@zoho." + place, StringComparison.OrdinalIgnoreCase);
            var (free, paid) = (new MailServer("smtp." + end, 465, false), new MailServer("smtppro." + end, 465, false));
            return own ? [free, paid] : [paid, free];
        }
        var host = n.Host?.Trim() ?? "";
        if (host.Length > 253 || !System.Text.RegularExpressions.Regex.IsMatch(host, @"^(?=.{4,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,24}$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1))) throw new RefusedException("Type the name of the outgoing mail server, such as smtp.example.com.");
        return n.Port is 465 or null ? [new(host, 465, false), .. n.Port is null ? new MailServer[] { new(host, 587, true) } : []] : n.Port is 587 or 25 or 2525 ? [new(host, n.Port.Value, true)] : throw new RefusedException("The port is 465 or 587.");
    }

    public async Task<MailView> ConnectAsync(NewMail n, CancellationToken stop)
    {
        var address = n.Address?.Trim() ?? "";
        if (!MailOrder.IsAddress(address)) throw new RefusedException("Type your whole email address.");
        var password = n.Password ?? "";
        if (password.Length == 0) throw new RefusedException("Type the password or the app password.");
        // Google shows its app password in four groups. The spaces are only for reading.
        if (n.Kind == "gmail") password = string.Concat(password.Where(c => !char.IsWhiteSpace(c)));
        if (password.Length > 500) throw new RefusedException("That is no password.");
        var name = string.Join(' ', (n.Name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > 80 || name.Any(char.IsControl)) throw new RefusedException("Your name may have up to 80 letters.");
        lock (_gate) { var all = Read().Accounts; if (all.Count >= MostAccounts && all.All(a => !a.Address.Equals(address, StringComparison.OrdinalIgnoreCase))) throw new RefusedException($"The most is {MostAccounts} accounts."); }
        string? why = null;
        foreach (var s in Servers(n with { Address = address }))
        {
            try
            {
                await postman.TryAsync(s, address, password, stop);
                var one = new MailAccount { Address = address, Name = name, Host = s.Host, Port = s.Port, Start = s.Start, User = address, Secret = Lock(password) };
                lock (_gate) { var b = Read(); Write(b with { Accounts = [.. b.Accounts.Where(a => !a.Address.Equals(address, StringComparison.OrdinalIgnoreCase)), one] }); }
                log.Write("setting", $"the mail account {address} was connected");
                return new MailView(one.Address, one.Name, one.Host);
            }
            // The reason that helps most is kept: a wrong password says more than a port that is closed.
            catch (RefusedException e) { why = why is null || e.Message.Contains("password", StringComparison.Ordinal) ? e.Message : why; }
        }
        throw new RefusedException(why ?? "That did not work.");
    }

    public bool Remove(string address)
    {
        lock (_gate)
        {
            var b = Read();
            if (b.Accounts.All(a => !a.Address.Equals(address, StringComparison.OrdinalIgnoreCase))) return false;
            Write(b with { Accounts = [.. b.Accounts.Where(a => !a.Address.Equals(address, StringComparison.OrdinalIgnoreCase))] });
            log.Write("setting", $"the mail account {address} was removed");
            return true;
        }
    }

    // ------------------------------------------------------------------ people

    public string? Known(string name) { lock (_gate) return Read().People.GetValueOrDefault(Key(name)); }
    /// <summary>The names he has written to, so that the ears know how they are spelled.</summary>
    public IReadOnlyList<string> People() { lock (_gate) return [.. Read().People.Keys.Select(k => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(k))]; }
    private static string Key(string name) => string.Join(' ', name.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private void Learn(string? name, string address)
    {
        if (name is null) return;
        var b = Read();
        if (b.People.Count > 500 && !b.People.ContainsKey(Key(name))) return;
        Write(b with { People = new Dictionary<string, string>(b.People) { [Key(name)] = address } });
    }

    // ------------------------------------------------------------------ sending

    /// <summary>Puts what he changed on the card into the draft. A RefusedException says what is still wrong, and the card stays.</summary>
    public Draft Take(Draft d, JsonObject? changed)
    {
        static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (changed is not null)
        {
            var keep = changed["files"] is JsonArray f ? f.Select(i => i is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1).ToHashSet() : null;
            d = d with { From = S(changed["from"]) ?? d.From, To = S(changed["to"]) is { } to ? List(to) : d.To, Cc = S(changed["cc"]) is { } cc ? List(cc) : d.Cc, Subject = S(changed["subject"]) ?? d.Subject, Text = S(changed["text"]) ?? d.Text, Files = keep is null ? d.Files : [.. d.Files.Where((_, i) => keep.Contains(i))] };
        }
        d = d with { Subject = string.Join(' ', d.Subject.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), Text = d.Text.ReplaceLineEndings("\n").TrimEnd() };
        if (View().All(a => a.Address != d.From)) throw new RefusedException("That mail account is not connected any more.");
        if (d.To.Count == 0) throw new RefusedException("Type the email address it goes to.");
        foreach (var a in d.To.Concat(d.Cc)) if (!MailOrder.IsAddress(a)) throw new RefusedException($"“{(a.Length > 80 ? a[..80] + "…" : a)}” is no email address.");
        if (d.To.Count + d.Cc.Count > MostTo) throw new RefusedException($"The most is {MostTo} people for one mail.");
        if (d.Subject.Length == 0) throw new RefusedException("The subject is empty.");
        if (d.Subject.Length > MostSubject) throw new RefusedException($"The subject is too long. The most is {MostSubject} letters.");
        if (d.Text.Trim().Length == 0) throw new RefusedException("The mail has no text.");
        if (d.Text.Length > MostText) throw new RefusedException($"The text is too long. The most is {MostText} letters.");
        if (d.Files.Sum(f => (long)f.Data.Length) > MostFiles) throw new RefusedException($"The files are too large for a mail. The most is {Postman.Mb(MostFiles)} together.");
        return d;
    }
    private static List<string> List(string s) => [.. s.Split([',', ';', ' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(a => a.Trim('<', '>')).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    internal static MimeMessage Build(Draft d, string name)
    {
        var m = new MimeMessage();
        m.From.Add(new MailboxAddress(name, d.From));
        foreach (var a in d.To) m.To.Add(new MailboxAddress("", a));
        foreach (var a in d.Cc) m.Cc.Add(new MailboxAddress("", a));
        m.Subject = d.Subject;
        // Without this, the name of his PC would stand in every mail.
        m.MessageId = MimeUtils.GenerateMessageId(d.From.Split('@')[1]);
        var body = new BodyBuilder { TextBody = d.Text.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n" };
        foreach (var f in d.Files) body.Attachments.Add(f.Name, f.Data);
        m.Body = body.ToMessageBody();
        return m;
    }

    /// <summary>Sends exactly this. Called only after he has said yes to it.</summary>
    /// <param name="named">The name he used for the one person it goes to. Next time the address is known.</param>
    public async Task<(Gone Gone, string? Why)> SendAsync(Draft d, string? named, CancellationToken stop)
    {
        await _one.WaitAsync(stop);
        try
        {
            MailAccount account;
            string password;
            lock (_gate) account = Read().Accounts.FirstOrDefault(a => a.Address == d.From) ?? throw new RefusedException("That mail account is not connected any more.");
            password = Unlock(account.Secret);
            using var mail = Build(d, account.Name);
            var to = string.Join(", ", d.To.Concat(d.Cc));
            // Before the first letter goes out it is written down. If the power fails now, he is told that nobody knows.
            try
            {
                log.Write("mail", $"sending to {(to.Length > 300 ? to[..300] + "…" : to)}: {d.Subject}{(d.Files.Count > 0 ? $" ({d.Files.Count} files)" : "")}");
                lock (_gate) Write(Read() with { Open = new OpenMail(to, d.Subject, time.GetUtcNow()) });
            }
            catch (Exception e) when (IsDisk(e)) { throw new RefusedException("The PC could not write down that this mail goes out, so it was not sent. Is its disk full?"); }
            var (gone, why) = await postman.SendAsync(new MailServer(account.Host, account.Port, account.Start), account.User, password, mail, stop);
            // From here on it is out, or it is not. If the disk is full now, that must not turn "sent" into "that did not work", or he sends it twice.
            try
            {
                lock (_gate)
                {
                    Write(Read() with { Open = null });
                    if (gone != Gone.NotSent && d.To.Count == 1) Learn(named, d.To[0]);
                }
                log.Write("mail", gone switch { Gone.Sent => "sent", Gone.NotSent => $"not sent: {why}", _ => $"not known: {why}" });
            }
            catch (Exception e) when (IsDisk(e)) { /* What became of the mail is told to him all the same. */ }
            return (gone, why);
        }
        finally { _one.Release(); }
    }

    private static bool IsDisk(Exception e) => e is IOException or UnauthorizedAccessException or LogUnavailableException;

    /// <summary>A mail that was on its way when the power failed. Shown for two days on the page PC.</summary>
    public string? Notice()
    {
        // While one is being sent right now, there is nothing to say.
        if (_one.CurrentCount == 0) return null;
        lock (_gate) return Read().Open is { } o && time.GetUtcNow() - o.At < TimeSpan.FromDays(2) ? $"PC Remote or the PC stopped while the mail “{o.Subject}” to {o.To} was being sent. Look into the folder Sent of your mail to see whether it went out." : null;
    }
}
