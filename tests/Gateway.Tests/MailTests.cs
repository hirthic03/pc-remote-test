using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MimeKit;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>A mail server of our own, with real encryption on a real port. It can also behave badly in every way that a mail server can.</summary>
internal sealed class FakeMailServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _end = new();
    public readonly X509Certificate2 Cert;
    public readonly bool Start;
    public readonly List<(string From, List<string> To, byte[] Data)> Mails = [];
    public readonly List<string> Heard = [];
    public string User = "me@night.example", Password = "abcd efgh";
    /// <summary>refuse-to, refuse-from, refuse-data, break-in-data, break-after-data, silent, no-tls, small, break-at-hello, late-no</summary>
    public string Mood = "";
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeMailServer(bool start = false, string name = "mail.example.com")
    {
        Start = start;
        using var key = RSA.Create(2048);
        var ask = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name); names.AddIpAddress(IPAddress.Loopback); names.AddDnsName("localhost");
        ask.CertificateExtensions.Add(names.Build());
        using var made = ask.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        Cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        _listener.Start();
        _ = Task.Run(async () => { while (!_end.IsCancellationRequested) { TcpClient c; try { c = await _listener.AcceptTcpClientAsync(_end.Token); } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; } _ = Task.Run(() => TalkAsync(c)); } });
    }
    public bool Trust(object s, X509Certificate? c, X509Chain? chain, SslPolicyErrors e) => c?.GetCertHashString() == Cert.GetCertHashString();
    public void Dispose() { _end.Cancel(); _listener.Stop(); Cert.Dispose(); _end.Dispose(); }

    private async Task TalkAsync(TcpClient c)
    {
        using var _ = c;
        try
        {
            Stream s = c.GetStream();
            if (!Start) s = await SecureAsync(s);
            if (Mood == "silent") { await Task.Delay(Timeout.Infinite, _end.Token); return; }
            async Task Say(string l) { await s.WriteAsync(Encoding.UTF8.GetBytes(l + "\r\n")); await s.FlushAsync(); }
            async Task<string?> Line()
            {
                var b = new List<byte>();
                var one = new byte[1];
                while (await s.ReadAsync(one) == 1) { if (one[0] == '\n') return Encoding.UTF8.GetString([.. b]).TrimEnd('\r'); b.Add(one[0]); }
                return null;
            }
            if (Mood == "break-at-hello") return;
            await Say("220 mail.example.com ready");
            var (secure, inside) = (!Start, false);
            string from = ""; var to = new List<string>();
            while (await Line() is { } l)
            {
                lock (Heard) Heard.Add(l);
                var verb = l.Split(' ')[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await Say("250-mail.example.com");
                        if (!secure && Mood != "no-tls") await Say("250-STARTTLS");
                        if (Mood == "small") await Say("250-SIZE 2000"); else await Say("250-SIZE 26214400");
                        await Say(secure ? "250 AUTH PLAIN LOGIN" : "250 8BITMIME");
                        break;
                    case "STARTTLS": await Say("220 go"); s = await SecureAsync(s); secure = true; break;
                    case "AUTH":
                        var secret = l.Split(' ').Length > 2 ? l.Split(' ')[2] : null;
                        if (secret is null) { await Say("334 "); secret = await Line(); }
                        inside = Encoding.UTF8.GetString(Convert.FromBase64String(secret!)) == $"\0{User}\0{Password}";
                        await Say(inside ? "235 in" : "535-5.7.8 Username and Password not accepted. For more information, go to\r\n535 5.7.8  https://support.google.com/mail/?p=BadCredentials");
                        break;
                    case "MAIL": if (!inside) { await Say("530 sign in first"); break; } if (Mood == "refuse-from") { await Say("553 5.7.1 Sender is not allowed to relay"); break; } from = l; to = []; await Say("250 ok"); break;
                    case "RCPT": if (Mood == "refuse-to" && l.Contains("nobody", StringComparison.Ordinal)) { await Say("550 5.1.1 No such user here"); break; } to.Add(l[(l.IndexOf('<', StringComparison.Ordinal) + 1)..l.IndexOf('>', StringComparison.Ordinal)]); await Say("250 ok"); break;
                    case "DATA":
                        if (Mood == "refuse-data") { await Say("554 5.7.0 Message rejected as spam"); break; }
                        await Say("354 go on");
                        var data = new List<byte>();
                        if (Mood == "break-in-data") { var part = new byte[4096]; await s.ReadExactlyAsync(part); c.Client.LingerState = new LingerOption(true, 0); return; }
                        while (true) { var row = await Line(); if (row is null) return; if (row == ".") break; data.AddRange(Encoding.UTF8.GetBytes((row.StartsWith("..", StringComparison.Ordinal) ? row[1..] : row) + "\r\n")); }
                        if (Mood == "break-after-data") { lock (Mails) Mails.Add((from, to, [.. data])); return; }
                        if (Mood == "late-no") { await Say("552 5.2.2 Mailbox full"); break; }
                        lock (Mails) Mails.Add((from, to, [.. data]));
                        await Say("250 2.0.0 queued");
                        break;
                    case "RSET": await Say("250 ok"); break;
                    case "QUIT": await Say("221 bye"); return;
                    default: await Say("500 what?"); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or System.Security.Authentication.AuthenticationException) { }
    }
    private async Task<Stream> SecureAsync(Stream s) { var ssl = new SslStream(s); await ssl.AuthenticateAsServerAsync(Cert); return ssl; }
}

public sealed class MailTests : IDisposable
{
    private readonly AppPaths _paths = AppPaths.Under(Path.Combine(Path.GetTempPath(), "pcr-" + Guid.NewGuid().ToString("N")));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 6, 20, 0, TimeSpan.Zero));
    public MailTests() => Directory.CreateDirectory(_paths.Data);
    public void Dispose() => Rig.Sweep(Path.GetDirectoryName(_paths.Data)!);

    private static Postman Man(FakeMailServer s) => new(NullLogger<Postman>.Instance, s.Trust);
    private static MailServer At(FakeMailServer s) => new("127.0.0.1", s.Port, s.Start);
    private static MimeMessage Mail(string text = "Hi Azlan,\n\nwe come at 3 pm.\n\nOmar", params Enclosed[] files) => PostBox.Build(new Draft("me@night.example", ["azlan@perdana.example"], ["b@perdana.example"], "Meeting on 7 January, வணக்கம்", text, files), "Omar");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_mail_arrives_exactly_as_it_was_written(bool start)
    {
        using var server = new FakeMailServer(start);
        await Man(server).TryAsync(At(server), server.User, server.Password, default);
        var text = "வணக்கம் Azlan,\n.\n..two dots\nRM 6,500.00 – “quoted” 😀\n" + new string('x', 1500) + "\n\nOmar";
        var pdf = RandomNumberGenerator.GetBytes(300_000);
        using var mail = Mail(text, new Enclosed("Sebut harga, ஆவணம் 2027.pdf", "x", pdf));
        Assert.Equal((Gone.Sent, null), await Man(server).SendAsync(At(server), server.User, server.Password, mail, default));
        var (from, to, data) = Assert.Single(server.Mails);
        Assert.Contains("<me@night.example>", from, StringComparison.Ordinal);
        Assert.Equal(["azlan@perdana.example", "b@perdana.example"], to);
        using var got = (await MimeMessage.LoadAsync(new MemoryStream(data)))!;
        Assert.Equal("Meeting on 7 January, வணக்கம்", got.Subject);
        Assert.Equal(text, got.TextBody!.ReplaceLineEndings("\n").TrimEnd());
        var file = Assert.IsType<MimePart>(Assert.Single(got.Attachments));
        Assert.Equal("Sebut harga, ஆவணம் 2027.pdf", file.FileName);
        using var back = new MemoryStream(); await file.Content!.DecodeToAsync(back);
        Assert.Equal(pdf, back.ToArray());
        // Neither the name of the PC nor its user stands in it.
        var raw = string.Join('\n', got.Headers.Select(h => $"{h.Field}: {h.Value}").Concat(server.Heard));
        Assert.DoesNotMatch($@"(?i)(?<!\w){System.Text.RegularExpressions.Regex.Escape(Environment.MachineName)}(?!\w)", raw);
    }

    [Theory]
    [InlineData("refuse-to", Gone.NotSent, "does not take the address nobody@perdana.example")]
    [InlineData("refuse-from", Gone.NotSent, "does not let you send as")]
    [InlineData("refuse-data", Gone.NotSent, "refused the mail")]
    [InlineData("late-no", Gone.NotSent, "Mailbox full")]
    [InlineData("small", Gone.NotSent, "takes at most")]
    [InlineData("break-in-data", Gone.NotSent, "broke")]
    [InlineData("break-after-data", Gone.Unknown, "before the server said yes")]
    [InlineData("break-at-hello", Gone.NotSent, "")]
    [InlineData("no-tls", Gone.NotSent, "offers no encryption")]
    public async Task What_goes_wrong_is_told_as_it_is(string mood, Gone gone, string why)
    {
        using var server = new FakeMailServer(start: mood == "no-tls") { Mood = mood };
        using var mail = PostBox.Build(new Draft("me@night.example", [mood == "refuse-to" ? "nobody@perdana.example" : "azlan@perdana.example"], [], "Hi", "Hello", [new Enclosed("a.bin", "a", RandomNumberGenerator.GetBytes(mood == "break-in-data" ? 9_000_000 : 5000))]), "Omar");
        var (what, said) = await Man(server).SendAsync(At(server), server.User, server.Password, mail, default).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(gone, what);
        Assert.Contains(why, said, StringComparison.Ordinal);
        // The password never went over an open line.
        if (mood == "no-tls") Assert.DoesNotContain(server.Heard, h => h.StartsWith("AUTH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wrong_password_a_strange_certificate_and_a_server_that_is_not_there()
    {
        using var server = new FakeMailServer();
        var e = await Assert.ThrowsAsync<RefusedException>(() => Man(server).TryAsync(At(server), server.User, "wrong", default));
        Assert.Contains("did not accept the address or the password", e.Message, StringComparison.Ordinal);
        // Without our word for it, nobody trusts its certificate. Not one letter of the password goes out.
        lock (server.Heard) server.Heard.Clear();
        e = await Assert.ThrowsAsync<RefusedException>(() => new Postman(NullLogger<Postman>.Instance).TryAsync(At(server), server.User, server.Password, default));
        Assert.Contains("valid certificate", e.Message, StringComparison.Ordinal);
        Assert.Empty(server.Heard);
        int closed; using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); closed = ((IPEndPoint)l.LocalEndpoint).Port; }
        e = await Assert.ThrowsAsync<RefusedException>(() => Man(server).TryAsync(new MailServer("127.0.0.1", closed, false), "a", "b", default));
        Assert.Contains("cannot be reached", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong", e.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the post box

    private sealed class Stand : IPostman
    {
        public readonly List<MimeMessage> Sent = [];
        public readonly List<string> Tried = [];
        public string Password = "abcdefghijklmnop";
        public Func<MimeMessage, (Gone, string?)> How = _ => (Gone.Sent, null);
        public Task TryAsync(MailServer server, string user, string password, CancellationToken stop) { Tried.Add(server.Host); return password == Password && server.Host != "smtppro.zoho.com" ? Task.CompletedTask : throw new RefusedException("The mail server did not accept the address or the password."); }
        public Task<(Gone Gone, string? Why)> SendAsync(MailServer server, string user, string password, MimeMessage mail, CancellationToken stop) { Assert.Equal(Password, password); using var all = new MemoryStream(); mail.WriteTo(all, stop); all.Position = 0; Sent.Add(MimeMessage.Load(all, stop)!); return Task.FromResult(How(mail)); }
    }

    [Fact]
    public async Task A_disk_that_is_full_never_turns_sent_into_not_sent()
    {
        var man = new Stand();
        using var box = new PostBox(_paths, man, new ChainedLog(_paths.Log, _time), _time);
        await box.ConnectAsync(new NewMail("gmail", "me@gmail.com", "Omar", "abcdefghijklmnop", null, null, null), default);
        var mail = new Draft("me@gmail.com", ["a@b.my"], [], "Hi", "Hello", []);
        // Nothing can be written any more at the moment when the server has said yes.
        man.How = _ => { File.Delete(_paths.Mail); Directory.CreateDirectory(Path.Combine(_paths.Mail, "x")); return (Gone.Sent, null); };
        Assert.Equal((Gone.Sent, null), await box.SendAsync(mail, "Azlan", default));
        Assert.Single(man.Sent);
        // And before the first letter: then nothing goes out, and he hears why.
        var e = await Assert.ThrowsAnyAsync<Exception>(() => box.SendAsync(mail, "Azlan", default));
        Assert.True(e is RefusedException or IOException or UnauthorizedAccessException, e.GetType().Name);
        Assert.Single(man.Sent);
    }

    [Fact]
    public async Task Accounts_are_tried_first_kept_locked_and_can_be_removed()
    {
        var man = new Stand();
        using var box = new PostBox(_paths, man, new ChainedLog(_paths.Log, _time), _time);
        await Assert.ThrowsAsync<RefusedException>(() => box.ConnectAsync(new NewMail("gmail", "me@gmail.com", "Omar", "wrong", null, null, null), default));
        Assert.Empty(box.View());
        // The four groups in which Google shows it.
        await box.ConnectAsync(new NewMail("gmail", " me@gmail.com ", "Omar  R", "abcd efgh ijkl mnop", null, null, null), default);
        await box.ConnectAsync(new NewMail("zoho", "hello@night.example", "Night", "abcdefghijklmnop", "com", null, null), default);
        Assert.Equal([("me@gmail.com", "Omar R", "smtp.gmail.com"), ("hello@night.example", "Night", "smtp.zoho.com")], box.View().Select(v => (v.Address, v.Name, v.Host)));
        Assert.Equal(["smtppro.zoho.com", "smtp.zoho.com"], man.Tried.TakeLast(2));
        Assert.DoesNotContain("abcdefghijklmnop", File.ReadAllText(_paths.Mail), StringComparison.Ordinal);
        Assert.Equal("abcdefghijklmnop", PostBox.Unlock(PostBox.Lock("abcdefghijklmnop")));
        foreach (var bad in new NewMail[] { new("gmail", "me", "x", "p", null, null, null), new("other", "a@b.my", "x", "p", null, "localhost", null), new("other", "a@b.my", "x", "p", null, "127.0.0.1", null), new("other", "a@b.my", "x", "p", null, "smtp.b.my", 22), new("zoho", "a@b.my", "x", "p", "evil.example", null, null), new("gmail", "a@b.my", "x", "", null, null, null), new("gmail", "a@b.my\r\nBcc: x@y.z", "x", "p", null, null, null) })
            await Assert.ThrowsAsync<RefusedException>(() => box.ConnectAsync(bad, default));
        Assert.True(box.Remove("ME@gmail.com")); Assert.False(box.Remove("me@gmail.com")); Assert.Single(box.View());
        Assert.DoesNotContain("abcd", string.Join('\n', Directory.GetFiles(_paths.Log).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_he_changes_on_the_card_is_what_goes_out()
    {
        var man = new Stand();
        using var box = new PostBox(_paths, man, new ChainedLog(_paths.Log, _time), _time);
        await box.ConnectAsync(new NewMail("gmail", "me@gmail.com", "Omar", man.Password, null, null, null), default);
        var d = new Draft("me@gmail.com", ["azlan@perdana.my"], [], "Meeting", "Hi", [new Enclosed("a.pdf", "a", new byte[10]), new Enclosed("b.pdf", "b", new byte[10])]);
        var changed = box.Take(d, new JsonObject { ["to"] = "ben@perdana.my; <cara@perdana.my>", ["cc"] = "me@gmail.com", ["subject"] = "New\r\nBcc: evil@x.y", ["text"] = "Hello\r\nBen", ["files"] = new JsonArray(1) });
        Assert.Equal(["ben@perdana.my", "cara@perdana.my"], changed.To);
        Assert.Equal(("New Bcc: evil@x.y", "Hello\nBen", "b.pdf"), (changed.Subject, changed.Text, Assert.Single(changed.Files).Name));
        Assert.Equal((Gone.Sent, null), await box.SendAsync(changed, "Ben", default));
        var m = Assert.Single(man.Sent);
        Assert.Equal(("ben@perdana.my, cara@perdana.my", "me@gmail.com"), (string.Join(", ", m.To.Mailboxes.Select(x => x.Address)), m.Cc.Mailboxes.Single().Address));
        Assert.Empty(m.Bcc);
        foreach (var bad in new JsonObject[] { new() { ["to"] = "" }, new() { ["to"] = "azlan" }, new() { ["to"] = "a@b" }, new() { ["cc"] = "x@@y.z" }, new() { ["subject"] = " " }, new() { ["text"] = "\n" }, new() { ["from"] = "other@gmail.com" }, new() { ["text"] = new string('a', 20_001) }, new() { ["to"] = string.Join(",", Enumerable.Range(0, 21).Select(i => $"a{i}@b.my")) } })
            Assert.Throws<RefusedException>(() => box.Take(d, bad));
        Assert.Throws<RefusedException>(() => box.Take(d with { Files = [new Enclosed("big", "b", new byte[18_000_001])] }, null));
    }

    [Fact]
    public async Task The_address_of_somebody_he_has_written_to_is_known_next_time_and_a_cut_off_mail_is_not_forgotten()
    {
        var man = new Stand();
        var log = new ChainedLog(_paths.Log, _time);
        using var box = new PostBox(_paths, man, log, _time);
        await box.ConnectAsync(new NewMail("gmail", "me@gmail.com", "Omar", man.Password, null, null, null), default);
        var d = new Draft("me@gmail.com", ["azlan@perdana.my"], [], "Meeting", "Hi", []);
        man.How = _ => (Gone.NotSent, "no");
        await box.SendAsync(d, "Azlan", default);
        Assert.Null(box.Known("azlan"));
        man.How = _ => (Gone.Sent, null);
        await box.SendAsync(d, "Azlan", default);
        Assert.Equal("azlan@perdana.my", box.Known("  AZLAN "));
        Assert.Null(box.Notice());
        // The power fails while it is on the line.
        man.How = _ => throw new InvalidOperationException("power");
        await Assert.ThrowsAsync<InvalidOperationException>(() => box.SendAsync(d, null, default));
        using var next = new PostBox(_paths, man, log, _time);
        Assert.Contains("“Meeting” to azlan@perdana.my", next.Notice(), StringComparison.Ordinal);
        _time.Advance(TimeSpan.FromDays(3));
        Assert.Null(next.Notice());
        // What it said is not in the log, only to whom and about what.
        Assert.DoesNotContain("Hi\"", string.Join('\n', Directory.GetFiles(_paths.Log).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ his words

    [Theory]
    [InlineData("Send an email to azlan@perdana.my saying we come at 3", "azlan@perdana.my", "", "")]
    [InlineData("email azlan@perdana.my and ben@perdana.my that we come at 3", "azlan@perdana.my,ben@perdana.my", "", "")]
    [InlineData("Send an email to azlan@perdana.my, cc nurul@nusa.my, about the drawings", "azlan@perdana.my", "nurul@nusa.my", "")]
    [InlineData("Email Azlan that the drawings are ready", "", "", "Azlan")]
    [InlineData("email azlan that the drawings are ready", "", "", "azlan")]
    [InlineData("Please send an email to Madam Goh about the leaking window", "", "", "Madam Goh")]
    [InlineData("Write an email to Azlan and Madam Goh about the window", "", "", "Azlan,Madam Goh")]
    [InlineData("Can you email Encik Razak and ask when he comes?", "", "", "Encik Razak")]
    [InlineData("Draft an email to the landlord about the window", "", "", "landlord")]
    [InlineData("Send the newest proposal for the Lotus Hotel to Ms Lim and tell her it is valid until 31 January", "", "", "Ms Lim")]
    [InlineData("Send the invoice list to Azlan", "", "", "Azlan")]
    [InlineData("Tolong emel Encik Faizal tanya bila dia boleh bayar invois INV-0139", "", "", "Encik Faizal")]
    [InlineData("Emel Azlan bahawa lukisan sudah siap", "", "", "Azlan")]
    [InlineData("Email Azlan ask him when he comes", "", "", "Azlan")]
    [InlineData("Email Nurul how many days of leave Hafiz has left", "", "", "Nurul")]
    [InlineData("Email Madam Goh what we decided about the window", "", "", "Madam Goh")]
    [InlineData("send the drawings to azlan and ask him when he can come", "", "", "azlan")]
    [InlineData("Write to our landlord that the window in the meeting room is leaking", "", "", "landlord")]
    [InlineData("Write to Madam Goh and ask her to repair the window", "", "", "Madam Goh")]
    [InlineData("Hantar invois itu kepada Puan Siti", "", "", "Puan Siti")]
    [InlineData("Email our accountant that the papers are ready", "", "", "accountant")]
    [InlineData("Send Azlan an email that we come at 3", "", "", "Azlan")]
    [InlineData("Tell azlan@perdana.my by email that my new address is me@new.my", "azlan@perdana.my", "", "")]
    [InlineData("Hantar emel kepada Encik Azlan tentang mesyuarat", "", "", "Encik Azlan")]
    [InlineData("Hantar e-mel ke azlan@perdana.my bahawa kami datang pukul 3", "azlan@perdana.my", "", "")]
    [InlineData("azlan@perdana.my க்கு மின்னஞ்சல் அனுப்பு: நாளை வருகிறேன்", "azlan@perdana.my", "", "")]
    public void Who_gets_it(string said, string to, string cc, string names)
    {
        var o = MailOrder.Of(said);
        if (said.StartsWith("Tell", StringComparison.Ordinal)) { Assert.Null(o); return; }
        Assert.Equal((to, cc, names), (string.Join(',', o!.To), string.Join(',', o.Cc), string.Join(',', o.Names)));
    }

    [Theory]
    [InlineData("Write a short email to thank a customer")]
    [InlineData("Write a short english email to Maju Bina: thank them for the offer. Save it as \"mail to Maju.txt\" on the desktop")]
    [InlineData("Find the email from Azlan")]
    [InlineData("What does the email of Azlan say?")]
    [InlineData("When did I email Azlan?")]
    [InlineData("How do I send an email?")]
    [InlineData("Did you send the email to Azlan?")]
    [InlineData("Don't send an email to Azlan")]
    [InlineData("Remind me to email Azlan tomorrow at 9")]
    [InlineData("What is the email address of Azlan?")]
    [InlineData("Copy the email from Azlan to my desktop")]
    [InlineData("Translate the email from Azlan")]
    [InlineData("Send me the lease")]
    [InlineData("Emel daripada Azlan ada di mana?")]
    [InlineData("Send the report to my phone")]
    [InlineData("Send all photos to the Archive folder")]
    [InlineData("Send the old files to Archive")]
    [InlineData("Send report.txt to the Desktop")]
    [InlineData("Send the photo to Azlan on WhatsApp")]
    [InlineData("Send the file to the printer")]
    [InlineData("Write to the file notes.txt that we come at 3")]
    [InlineData("Write a letter to Maju Bina about the late delivery")]
    [InlineData("What did we send to Ms Lim?")]
    [InlineData("Delete the emails in Downloads")]
    [InlineData("Which email account is connected?")]
    [InlineData("The email from Azlan says that we meet on 7 January. When is that?")]
    public void These_send_nothing(string said) => Assert.Null(MailOrder.Of(said));

    [Fact]
    public void Files_exact_words_and_his_own_address()
    {
        Assert.Equal(["lease.pdf"], MailOrder.Of("Send lease.pdf to azlan@perdana.my")!.Files);
        Assert.Equal(["newest proposal for the Lotus Hotel"], MailOrder.Of("Email the newest proposal for the Lotus Hotel to azlan@perdana.my")!.Files);
        Assert.Equal(["pump house report"], MailOrder.Of("Email Azlan and attach the pump house report")!.Files);
        Assert.Equal(["INV-0147.pdf", "lease.pdf"], MailOrder.Of("Email azlan@perdana.my, attach INV-0147.pdf and lease.pdf")!.Files.Order());
        Assert.Empty(MailOrder.Of("Email Azlan the total of the last invoice")!.Files);
        var me = MailOrder.Of("Email me the pump house report")!;
        Assert.True(me.ToMe); Assert.Equal(["pump house report"], me.Files);
        Assert.Equal("See you at 3.", MailOrder.Of("Send an email to azlan@perdana.my that says: \"See you at 3.\"")!.Exact);
        Assert.Equal("Hi Azlan,\n\nsee you at 3. Bring ben@perdana.my.\n\nRegards", MailOrder.Of("Send this to azlan@perdana.my:\nHi Azlan,\n\nsee you at 3. Bring ben@perdana.my.\n\nRegards")!.Exact);
        Assert.Equal(["azlan@perdana.my"], MailOrder.Of("Send this to azlan@perdana.my:\nHi Azlan,\n\nsee you at 3. Bring ben@perdana.my.")!.To);
        Assert.True(MailOrder.Of("send it to azlan@perdana.my")!.That);
        var found = MailOrder.Of("Find the lease and email it to azlan@perdana.my")!;
        Assert.False(found.That); Assert.Equal(["lease"], found.Files);
        Assert.Equal("Meeting on Friday", MailOrder.Of("Email azlan@perdana.my with the subject \"Meeting on Friday\" that we come at 3")!.Subject);
        Assert.Equal("night", MailOrder.Of("Email azlan@perdana.my from my night account that we come at 3")!.From);
        Assert.True(MailOrder.Of("Email azlan@perdana.my that we come at 3 tomorrow morning")!.Later is false);
        foreach (var good in new[] { "a@b.my", "a.b-c+d@x-y.com.my", "A_1@b.co" }) Assert.True(MailOrder.IsAddress(good), good);
        foreach (var bad in new[] { "a@b", "a b@c.my", "@c.my", "a@c..my", "a@-c.my", "a@c.my\n", "a..b@c.my", "a@c.my,b@c.my" }) Assert.False(MailOrder.IsAddress(bad), bad);
    }

    // ------------------------------------------------------------------ whole conversations

    private sealed class Puppet(params string[] says) : IBrain, ILanes
    {
        private readonly Queue<string> _says = new(says);
        public readonly List<ModelAsk> Asked = [];
        public string Name => "puppet"; public bool IsMain => true; public int Context => 16384;
        public async IAsyncEnumerable<string> WriteAsync(ModelAsk ask, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
        {
            await Task.Yield();
            if (ask.Schema?["properties"]?["same"] is not null) { yield return """{"asked":"it","found":"it","same":"yes"}"""; yield break; }
            if (ask.Grammar is not null) { yield return "none"; yield break; }
            Asked.Add(ask);
            yield return _says.TryDequeue(out var s) ? s : ask.Schema is null ? "That is all." : """{"tool":"answer","args":{}}""";
        }
        public Task WarmAsync(string fixedPart, CancellationToken stop) => Task.CompletedTask;
        public Task<IBrain> PickAsync(bool wantMain, Action<string> tell, CancellationToken stop) => Task.FromResult<IBrain>(this);
        public Task<JsonNode?> StateAsync(CancellationToken stop) => Task.FromResult<JsonNode?>(null);
        public Task<JsonNode?> LeaveCardAsync(CancellationToken stop) => Task.FromResult<JsonNode?>(null);
    }
    private sealed class Shelf(Func<ToolCall, (string Text, string[] Items)> look, Dictionary<string, byte[]> files) : IToolbox
    {
        public readonly List<string> Did = [];
        public Task<Seen> RunAsync(ToolCall call, int first, int room, CancellationToken stop) { Did.Add(call.Tool.Name); var (t, i) = look(call); return Task.FromResult(new Seen(t, i, "done")); }
        public Task<IReadOnlyList<(string Path, bool Folder)>?> ExactAsync(string name, string? folder, CancellationToken stop) => Task.FromResult<IReadOnlyList<(string, bool)>?>([.. files.Keys.Where(k => k.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)).Select(k => (k, false))]);
        public Task<Planned> PlanAsync(ToolCall call, CancellationToken stop) => throw new InvalidOperationException("Nothing is changed for a mail.");
        public Task<Carried> CarryOutAsync(ToolCall call, Planned plan, JsonObject? proof, CancellationToken stop) => throw new InvalidOperationException("Nothing is changed for a mail.");
        public Task<string> UndoAsync(string id, CancellationToken stop) => Task.FromResult("Undone.");
        public Task<string?> FateAsync(string id) => Task.FromResult<string?>(null);
        public Task<byte[]> BytesAsync(string path, long room, CancellationToken stop) => files[path].Length > room ? throw new RefusedException("too large") : Task.FromResult(files[path]);
    }

    /// <summary>What he does with the card: yes, no, something changed, or another wish to the AI.</summary>
    private sealed record Tap(bool Yes, JsonObject? Draft = null, string? Say = null);
    private readonly List<JsonObject> _cards = [];
    private readonly List<string?> _wrong = [];
    private List<ChatLine> _lines = [];
    private Stand _man = new();
    private Puppet _brain = new();

    private async Task<string> SayAsync(string text, string[] says, Tap[] taps, Func<ToolCall, (string, string[])>? look = null, Dictionary<string, byte[]>? files = null, bool account = true)
    {
        var log = new ChainedLog(_paths.Log, _time);
        using var chats = new ChatStore(_paths, _time, NullLogger<ChatStore>.Instance);
        using var box = new PostBox(_paths, _man, log, _time);
        if (account && box.View().Count == 0) await box.ConnectAsync(new NewMail("gmail", "me@gmail.com", "Omar", _man.Password, null, null, null), default);
        var (brain, trust, asking, tools) = (_brain = new Puppet(says), new Trust(_paths), new Approvals(log, _time), new Shelf(look ?? (_ => ("No matches.", [])), files ?? []));
        var agent = new Agent(brain, new Talker(brain, _time), new Doer(tools, asking, trust, new Undoer(chats, tools, trust, log), log), _time, log, null, null, box);
        var todo = new Queue<Tap>(taps); var steps = new List<ChatLine>();
        var turn = new TurnContext("c", (kind, t, data) =>
        {
            if (kind != "ask") return;
            _cards.Add((JsonObject)data!.DeepClone()); var id = data!["id"]!.GetValue<string>();
            _ = Task.Run(async () =>
            {
                while (todo.TryDequeue(out var tap))
                {
                    await Task.Delay(20);
                    var wrong = tap.Yes || tap.Draft is not null ? asking.Wrong(id, tap.Draft) : null; _wrong.Add(wrong);
                    if (tap.Yes && wrong is not null) continue;
                    while (!asking.Answer(id, tap.Yes, say: tap.Say)) await Task.Delay(5);
                    return;
                }
                _time.Advance(TimeSpan.FromMinutes(31));
            });
        }, (t, data) => { steps.Add(new ChatLine(0, "did", t, default, null, data.ToJsonString())); return steps.Count; });
        _lines.Add(new ChatLine(0, "you", text, _time.GetUtcNow(), null));
        await agent.WorkAsync(turn, [.. _lines], default).WaitAsync(TimeSpan.FromSeconds(20));
        _lines.AddRange(steps); _lines.Add(new ChatLine(0, "ai", turn.Answer.ToString(), _time.GetUtcNow(), null));
        return turn.Answer.ToString();
    }
    private static string Letter(string subject, string text, string need = "") => new JsonObject { ["need"] = need, ["subject"] = subject, ["text"] = text }.ToJsonString();
    private static string? Card(JsonObject c, string what) => c["draft"]?[what]?.GetValue<string>();

    [Fact]
    public async Task Nothing_goes_out_without_his_tap_and_then_exactly_what_he_saw()
    {
        var said = await SayAsync("Email azlan@perdana.my that we come at 3 pm", [Letter("Our visit", "Hi,\n\nwe come at 3 pm.\n\nRegards,\nOmar")], [new Tap(true)]);
        var card = Assert.Single(_cards);
        Assert.Equal(("me@gmail.com", "azlan@perdana.my", "Our visit", "Hello,\n\nWe come at 3 pm.\n\nBest regards,\nOmar"), (Card(card, "from"), Card(card, "to"), Card(card, "subject"), Card(card, "text")));
        Assert.Empty(card["doubt"]!.AsArray());
        var m = Assert.Single(_man.Sent);
        Assert.Equal(("azlan@perdana.my", "Our visit"), (m.To.Mailboxes.Single().Address, m.Subject));
        Assert.StartsWith("Sent at 06:20 from me@gmail.com to azlan@perdana.my.", said, StringComparison.Ordinal);
        // No, and no answer at all.
        _cards.Clear();
        said = await SayAsync("Email azlan@perdana.my that we come at 4 pm", [Letter("Our visit", "Hi,\n\nwe come at 4 pm.")], [new Tap(false)]);
        Assert.StartsWith("Not sent.", said, StringComparison.Ordinal); Assert.Contains("We come at 4 pm", said, StringComparison.Ordinal);
        said = await SayAsync("Email azlan@perdana.my that we come at 5 pm", [Letter("Our visit", "Hello,\n\nWe come at 5 pm.\n\nBest regards,\nOmar")], []);
        Assert.StartsWith("Not sent, because you did not answer", said, StringComparison.Ordinal);
        Assert.Single(_man.Sent);
        // "Send it": the draft that he saw last, word for word, and no AI writes it anew.
        said = await SayAsync("ok send it to azlan@perdana.my", [], [new Tap(true)]);
        Assert.Equal(("Our visit", "Hello,\n\nWe come at 5 pm.\n\nBest regards,\nOmar"), (_man.Sent[1].Subject, _man.Sent[1].TextBody!.ReplaceLineEndings("\n").TrimEnd()));
        Assert.Empty(_brain.Asked);
    }

    [Fact]
    public async Task He_can_change_it_by_hand_and_by_word()
    {
        var said = await SayAsync("Email azlan@perdana.my that we come at 3 pm", [Letter("Our visit", "Hello there, we come at 3 pm. We look forward to it."), Letter("Our visit", "Hi, we come at 3 pm.")],
            [new Tap(false, Say: "shorter please"), new Tap(true, new JsonObject { ["to"] = "azlan" }), new Tap(true, new JsonObject { ["to"] = "azlan@perdana.my, ben@perdana.my", ["text"] = "Hi both, we come at 3 pm." })]);
        Assert.Equal(2, _cards.Count);
        Assert.Contains("He wants this changed, and nothing else: shorter please", _brain.Asked[1].Rest, StringComparison.Ordinal);
        Assert.Contains(_wrong, w => w?.Contains("“azlan” is no email address", StringComparison.Ordinal) == true);
        var m = Assert.Single(_man.Sent);
        Assert.Equal(("azlan@perdana.my,ben@perdana.my", "Hi both, we come at 3 pm."), (string.Join(',', m.To.Mailboxes.Select(x => x.Address)), m.TextBody!.Trim()));
        Assert.Contains("to azlan@perdana.my, ben@perdana.my", said, StringComparison.Ordinal);
    }

    private static (string, string[]) Paper(ToolCall c) => c.Tool.Name switch
    {
        "find_text" => ("1. documents/azlan.txt, changed 1 December 2026\n   Encik Azlan, azlan.o@perdana.my, 03-2222 0187", ["/d/azlan.txt"]),
        "read_file" => ("documents/invoice.txt\n<<<\nInvoice 0147, total RM 7,020.00, due 31 December 2026\n>>>", ["/d/invoice.txt"]),
        _ => ("No matches.", []),
    };

    [Fact]
    public async Task The_address_is_looked_up_shown_and_remembered()
    {
        await SayAsync("Email Encik Azlan that we come at 3 pm", [Letter("Our visit", "Dear Encik Azlan, we come at 3 pm.")], [new Tap(true)], Paper);
        Assert.Equal("azlan.o@perdana.my", Card(_cards[0], "to"));
        Assert.Contains("taken from azlan.txt", _cards[0]["doubt"]!.AsArray().Single()!.GetValue<string>(), StringComparison.Ordinal);
        // Next time without looking.
        _cards.Clear();
        await SayAsync("email encik azlan that we come at 4 pm", [Letter("Our visit", "Dear Encik Azlan, we come at 4 pm.")], [new Tap(true)], _ => throw new InvalidOperationException("It is known."));
        Assert.Equal("azlan.o@perdana.my", Card(_cards[0], "to")); Assert.Empty(_cards[0]["doubt"]!.AsArray());
        // Nobody knows her address: the card says so, and he types it. No address is made up, also not by the AI.
        _cards.Clear();
        await SayAsync("Email Madam Goh that we come at 4 pm", [Letter("Our visit", "Dear Madam Goh, we come at 4 pm.")], [new Tap(true), new Tap(true, new JsonObject { ["to"] = "goh@mail.my" })]);
        Assert.Equal("", Card(_cards[0], "to")); Assert.Contains("I know no email address of Madam Goh", _cards[0]["doubt"]!.AsArray().Single()!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Type the email address it goes to.", _wrong);
        Assert.Equal("goh@mail.my", _man.Sent[^1].To.Mailboxes.Single().Address);
    }

    [Fact]
    public async Task What_it_does_not_know_is_looked_up_and_what_is_made_up_is_marked()
    {
        // It says what it needs. That goes the way of any question, and then it writes.
        await SayAsync("Email azlan@perdana.my the total of invoice 0147", [Letter("x", "x", "What is the total of invoice 0147?"), """{"tool":"read_file","args":{"file":"documents/invoice.txt"}}""", """{"tool":"answer","args":{}}""", "The total is RM 7,020.00.", Letter("Invoice 0147", "Hi, the total of invoice 0147 is RM 7,020.00.")], [new Tap(true)], Paper);
        Assert.Contains("RM 7,020.00", _man.Sent[0].TextBody, StringComparison.Ordinal);
        Assert.Empty(_cards[0]["doubt"]!.AsArray());
        // A price that stands nowhere: once more with a word about it, and if it stays, the card says so.
        _cards.Clear(); _lines = [];
        await SayAsync("Email ben@perdana.my that the drawings are ready", [Letter("Drawings", "Hi, the drawings are ready. They cost RM 4,512.00."), Letter("Drawings", "Hi, the drawings are ready. They cost RM 4,512.00."), Letter("Drawings", "Hi, the drawings are ready. They cost RM 4,512.00.")], [new Tap(false)]);
        Assert.Contains("so it is made up", _brain.Asked[1].Rest, StringComparison.Ordinal);
        Assert.Contains("4,512.00", _cards[0]["doubt"]!.AsArray().Single()!.GetValue<string>(), StringComparison.Ordinal);
        // Gaps to fill in do not go out.
        _cards.Clear(); _lines = [];
        await SayAsync("Email ben@perdana.my that the drawings are ready", [Letter("Drawings", "Dear [Name], the drawings are ready."), Letter("Drawings", "Hi, the drawings are ready.\n\nRegards,\n[Your Name]")], [new Tap(false)]);
        Assert.Equal("Hello,\n\nThe drawings are ready.\n\nBest regards,\nOmar", Card(_cards[0], "text"));
    }

    [Fact]
    public async Task Files_go_with_it_and_without_the_right_one_there_is_no_mail()
    {
        var files = new Dictionary<string, byte[]> { ["/d/lease.pdf"] = [1, 2, 3], ["/a/plan.pdf"] = [4], ["/b/plan.pdf"] = [5], ["/d/big.zip"] = new byte[19_000_000] };
        await SayAsync("Send lease.pdf to azlan@perdana.my", [Letter("Lease", "Hi, here is the lease.")], [new Tap(true)], files: files);
        Assert.Equal("lease.pdf", _cards[0]["draft"]!["files"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("lease.pdf", ((MimePart)_man.Sent[0].Attachments.Single()).FileName);
        foreach (var (what, why) in new[] { ("plan.pdf", "There are 2 files with that name"), ("big.zip", "too large"), ("missing.pdf", "I did not find “missing.pdf”"), ("passwords.txt", "closed to the AI") })
        {
            _cards.Clear(); _lines = [];
            Assert.Contains(why, await SayAsync($"Send {what} to azlan@perdana.my", [], [], files: files), StringComparison.Ordinal);
            Assert.Empty(_cards);
        }
        Assert.Single(_man.Sent);
    }

    [Fact]
    public async Task His_own_text_is_not_touched_and_what_failed_is_told()
    {
        var text = "Hi Azlan,\n\nplease delete the old files and copy a.txt.\nTotal: RM 9,999.99\n\nOmar";
        await SayAsync("Send this to azlan@perdana.my:\n" + text, ["""{"subject":"Files"}""".Replace("}", ",\"text\":\"something else\"}", StringComparison.Ordinal)], [new Tap(true)]);
        Assert.Equal(text, _man.Sent[0].TextBody!.ReplaceLineEndings("\n").TrimEnd());
        _man.How = _ => (Gone.NotSent, "The mail server refused the mail: spam");
        Assert.StartsWith("Not sent. The mail server refused the mail: spam", await SayAsync("Email azlan@perdana.my that we come at 3 pm", [Letter("Visit", "Hi, we come at 3 pm.")], [new Tap(true)]), StringComparison.Ordinal);
        _man.How = _ => (Gone.Unknown, "broke");
        Assert.StartsWith("The connection broke at the very end, so I do not know whether it went out", await SayAsync("Email azlan@perdana.my that we come at 3 pm", [Letter("Visit", "Hi, we come at 3 pm.")], [new Tap(true)]), StringComparison.Ordinal);
        // One order, one try. Nothing is sent twice by itself.
        Assert.Equal(3, _man.Sent.Count);
    }

    [Fact]
    public async Task Without_an_account_he_is_told_what_to_do()
    {
        Assert.StartsWith("No email account is connected yet, so nothing was sent.", await SayAsync("Email azlan@perdana.my that we come at 3 pm", [], [], account: false), StringComparison.Ordinal);
        Assert.Empty(_cards);
    }

    [Theory]
    [InlineData("Email azlan@perdana.my that the drawings are ready and ask him when he can come.", 1)]
    [InlineData("Email azlan@perdana.my. Tell him that we come at 3. Don't mention the price. Attach lease.pdf.", 1)]
    [InlineData("Copy a.txt to my desktop and email azlan@perdana.my that it is ready", 2)]
    [InlineData("Send the newest proposal for the Lotus Hotel to Ms Lim and tell her it is valid until 31 January", 1)]
    [InlineData("Email Azlan the minutes of 14 December as a file, and remind me tomorrow at 10 to call him", 2)]
    [InlineData("Copy a.txt to my desktop and send the lease to Ms Lim and ask her to sign it", 2)]
    [InlineData("Email azlan@perdana.my that it is ready and remind me tomorrow at 9 to call him", 2)]
    [InlineData("Email azlan@perdana.my that it is ready, then delete b.txt", 2)]
    [InlineData("Copy a.txt to my desktop, email azlan@perdana.my that it is ready and remind me tomorrow at 9 to call him", 3)]
    [InlineData("Copy a.txt to my desktop and tomorrow at 9 remind me to delete it", 2)]
    [InlineData("Send this to azlan@perdana.my:\n\nHi Azlan,\n\n1. delete the old files\n2. copy a.txt to the desktop\n\nThanks", 1)]
    [InlineData("Email Azlan:\n1) the total of the last invoice\n2) when the boat comes. Remind me tomorrow at 9 to call.", 2)]
    [InlineData("Email Azlan about these points:\n- the total\n- when the boat comes\n- delete the old plan", 1)]
    [InlineData("1. Email azlan@perdana.my that we come at 3\n2. Copy a.txt to my desktop\n3. Remind me at 5 to leave", 3)]
    public void A_mail_stays_whole_when_a_message_is_cut(string said, int things) { var o = Orders.Of(said); Assert.Equal(things, o.All.Count); Assert.Empty(o.Limits); }

    [Theory]
    [InlineData("Email Siti in Malay that the office is closed on 1 January", "Malay", false, false)]
    [InlineData("Email Raj dalam bahasa Tamil yang lukisan sudah siap", "Tamil", false, false)]
    [InlineData("Email Azlan that we come in January", null, false, false)]
    [InlineData("Email Greenfield Farm a reminder that INV-0139 is overdue, with the amount and the date when it was due", null, true, false)]
    [InlineData("Email Hafiz on which day the survey boat comes now", null, true, false)]
    [InlineData("Email Nurul how many days of leave Hafiz has left", null, true, false)]
    [InlineData("Email Azlan and ask him when he can come", null, false, false)]
    [InlineData("Email Azlan that we come at 3 and ask which papers he needs", null, false, false)]
    [InlineData("Email azlan@perdana.my that the drawings are ready", null, false, false)]
    [InlineData("Email Azlan casually that I am late", null, false, true)]
    [InlineData("Email Azlan that I am late and sign it with Boss", null, false, true)]
    public void How_it_is_to_be_written(string said, string? language, bool facts, bool own) { var o = MailOrder.Of(said)!; Assert.Equal((language, facts, own), (o.Language, o.AsksForFacts, o.OwnWay)); }

    [Fact]
    public void How_a_mail_begins_and_ends()
    {
        Assert.Equal(("Dear Azlan,", "Best regards,\nOmar"), Agent.Frame("English", "azlan", "Omar"));
        Assert.Equal(("Dear Madam Goh,", "Best regards,"), Agent.Frame(null, "Madam goh", ""));
        Assert.Equal(("Hello,", "Best regards,\nOmar"), Agent.Frame(null, "landlord", "Omar"));
        Assert.Equal("Hello,", Agent.Frame(null, "wl.tan@nusa.example", "Omar").Hello);
        Assert.Equal(("Salam sejahtera Siti,", "Sekian, terima kasih.\nOmar"), Agent.Frame("Malay", "Siti", "Omar"));
        Assert.Equal("வணக்கம்,", Agent.Frame("Tamil", null, "Omar").Hello);
    }
    [Theory]
    [InlineData("Dear Azlan,\n\nwe come at 3.\n\nBest regards,\nOmar", "We come at 3.")]
    [InlineData("We come at 3.", "We come at 3.")]
    [InlineData("Dear Azlan, we come at 3.\nRegards\nOmar", "We come at 3.")]
    [InlineData("We come at 3.\n\nThank you.\n\nPlease bring the plan, the keys and the old meter, because we need them.", "We come at 3.\n\nThank you.\n\nPlease bring the plan, the keys and the old meter, because we need them.")]
    [InlineData("Hello\nThanks for the plan. We come at 3.", "Thanks for the plan. We come at 3.")]
    [InlineData("Thank you for the offer.\n\nThank you,\nOmar", "Thank you for the offer.")]
    [InlineData("Salam sejahtera,\n\nPejabat ditutup pada 1 Januari.\n\nSekian, terima kasih.\nOmar", "Pejabat ditutup pada 1 Januari.")]
    [InlineData("வணக்கம்,\n\nவரைபடங்கள் வேண்டும்.\n\nநன்றி,\nOmar", "வரைபடங்கள் வேண்டும்.")]
    [InlineData("Dear Greenfield Farm,\n\nYour invoice is overdue.\n\nBest regards, Omar", "Your invoice is overdue.")]
    [InlineData("Your invoice is overdue. Best regards, Omar bin Ali", "Your invoice is overdue.")]
    [InlineData("We come at 3.\n\nThanks, we bring the keys.", "We come at 3.\n\nThanks, we bring the keys.")]
    [InlineData("Please give him my best regards.", "Please give him my best regards.")]
    public void What_stands_between_the_two(string text, string middle) => Assert.Equal(middle, Agent.Between(text));
    [Theory]
    [InlineData("It was due on 2026-11-15.", "English", "It was due on 15 November 2026.")]
    [InlineData("Perlu dibayar sebelum 2026-08-01", "Malay", "Perlu dibayar sebelum 1 Ogos 2026")]
    [InlineData("2027-01-23", "Tamil", "23/01/2027")]
    [InlineData("See report 2026-11-15.pdf and INV-2026-11-15 and 2026-13-45", null, "See report 2026-11-15.pdf and INV-2026-11-15 and 2026-13-45")]
    public void Days_as_people_write_them(string text, string? language, string said) => Assert.Equal(said, Agent.Days(text, language));
    [Theory]
    [InlineData("raj@nusa.example க்கு மின்னஞ்சல் அனுப்பு: வரைபடங்கள் 23 டிசம்பருக்குள் வேண்டும்", "வரைபடங்கள்", "23 டிசம்பருக்குள் வேண்டும்.", "வரைபடங்கள்")]
    [InlineData("raj@nusa.example க்கு மின்னஞ்சல் அனுப்பு: வரைபடங்கள் 23 டிசம்பருக்குள் வேண்டும்", "வரைபடங்கள்", "வரைபடங்கள் 23 டிசம்பருக்குள் வேண்டும்.", null)]
    [InlineData("Email Raj that the drawings are needed by Friday", "Drawings", "Needed by Friday.", "Drawings")]
    [InlineData("Email Raj that the drawings are needed by Friday", "Drawings by Friday", "Please send the drawing by Friday.", null)]
    [InlineData("Email Azlan that we come on 7 January at 3 pm", "Meeting on 7 January", "We come on 7 January at 3 pm.", null)]
    public void What_stands_only_in_the_subject(string order, string subject, string text, string? lost) => Assert.Equal(lost, Agent.OnlyAbove(order, subject, text));
    [Fact]
    public void Exactly_this_is_exactly_this() => Assert.Equal("The bank closes at 4. Please go before that.", MailOrder.Of("Email wl.tan@nusa.example exactly this: \"The bank closes at 4. Please go before that.\"")!.Exact);
    [Theory]
    [InlineData("Encik Faizal", "Faizal")] [InlineData("azlan", "azlan")] [InlineData("Ms Lim", "Lim")] [InlineData("Greenfield Farm", null)] [InlineData("landlord", null)] [InlineData("a@b.my", null)]
    public void Who_is_a_person(string who, string? name) => Assert.Equal(name, Agent.Person(who));

    [Theory]
    [InlineData("Email Azlan the minutes of 14 December as a file", "minutes of 14 December")]
    [InlineData("Send the newest proposal for the Lotus Hotel to Ms Lim and tell her it is valid until 31 January", "newest proposal for the Lotus Hotel")]
    [InlineData("Email Azlan that the file is ready", "")]
    [InlineData("Email the lease to Azlan as a PDF", "lease")]
    public void What_goes_with_it(string said, string files) => Assert.Equal(files, string.Join(',', MailOrder.Of(said)!.Files));
}
