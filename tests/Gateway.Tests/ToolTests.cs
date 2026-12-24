using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway.Tests;

public sealed class ToolTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcr-tools-").FullName;
    private readonly string _home, _docs, _night;
    private readonly PathRules _rules;
    internal static readonly string Papers = Find();
    private static string Find() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!Directory.Exists(Path.Combine(d.FullName, "tests", "papers"))) d = d.Parent!; return Path.Combine(d.FullName, "tests", "papers"); }

    public ToolTests()
    {
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _docs = Directory.CreateDirectory(Path.Combine(_home, "Documents")).FullName;
        _night = Directory.CreateDirectory(Path.Combine(_home, "Desktop", "owner-briefs")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "outside"));
        File.WriteAllText(Path.Combine(_root, "outside", "x.txt"), "private");
        _rules = new PathRules(new FolderRules { Look = [_home], Change = [_docs, Path.Combine(_home, "Desktop")], Keep = [_night], Names = new() { ["documents"] = _docs, ["desktop"] = Path.Combine(_home, "Desktop") } });
    }
    public void Dispose() => Rig.Sweep(_root);
    private FileEyes Eyes(Func<string, CancellationToken, Task<string>>? pdf = null) => new(_rules, pdf, TimeProvider.System);
    private string Put(string name, string text = "x", DateTime? at = null) { var f = Path.Combine(_home, name.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); if (at is { } t) File.SetLastWriteTimeUtc(f, t); return f; }
    private static string Refused(Action a) => Assert.Throws<RefusedException>(a).Message;

    [Theory]
    [InlineData(".env")] [InlineData(".env.local")] [InlineData("app/.ENV")] [InlineData("night-api-key")] [InlineData("night-api-key.txt")] [InlineData("My Passwords.xlsx")] [InlineData("id_rsa")] [InlineData("id_ed25519.pub")]
    [InlineData("cert.pem")] [InlineData("a.pfx")] [InlineData("vault.kdbx")] [InlineData(".ssh/config")] [InlineData("AppData/Local/x.txt")] [InlineData("appdata/x")] [InlineData(".git/config")] [InlineData("github token.txt")]
    [InlineData("client_secret.json")] [InlineData("reply-holdout-frozen-candidates.json")] [InlineData("exam-frozen.jsonl")] [InlineData("sealed-exam-3.json")] [InlineData("ACME1/notes.docx")] [InlineData("ACMX release.docx")] [InlineData("recovery codes.txt")]
    [InlineData("Night HQ backups/2026-12-23.zip")] [InlineData("night-hq/data.db")]
    public void Secret_and_sealed_things_are_closed_wherever_they_are(string name)
    {
        var f = Put("Documents/" + name);
        Assert.Contains("closed", Refused(() => _rules.Look(f)), StringComparison.Ordinal);
        Assert.Contains("closed", Refused(() => _rules.Look("documents/" + name)), StringComparison.Ordinal);
        Assert.NotNull(_rules.WhyNotChanged(f));
        // It is not even named in a list or a search, and its text is never found.
        Assert.DoesNotContain(Eyes().List(_docs, 1, 4000).Items, i => i.Contains(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(f, Eyes().Find(Path.GetFileNameWithoutExtension(f).Trim('.') is { Length: > 0 } w ? w : "env", null, 1, 4000, default).Items, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("company secretary letter.docx")] [InlineData("tokenizer.json")] [InlineData("sealed tender Binaan.pdf")] [InlineData("environment plan.md")] [InlineData("keyboard.txt")] [InlineData("Offer (final) 100%.txt")] [InlineData("சோதனை 测试.txt")] [InlineData("~$lock.docx")] [InlineData("Night AI/offer.docx")] [InlineData("Night hquarters plan.docx")]
    public void Ordinary_names_are_open(string name) => Assert.Null(_rules.WhyClosed(Put("Documents/" + name)));

    [Fact]
    public void Nothing_leads_out_of_the_allowed_folders()
    {
        foreach (var said in new[] { Path.Combine(_root, "outside", "x.txt"), Path.Combine(_docs, "..", "..", "outside", "x.txt"), "documents/../../outside/x.txt", _root, Path.GetPathRoot(_root)!, _home + "2" }) Assert.Contains("outside the folders", Refused(() => _rules.Look(said)), StringComparison.Ordinal);
        foreach (var said in new[] { "", "  ", "\\\\server\\share\\x", "//server/share", "\\\\?\\C:\\x", "\\\\.\\PhysicalDrive0", "a\0b", new string('x', 2000), "%USERPROFILE%/x", "$env:TEMP", "*.txt", "no such thing.txt" }) Refused(() => _rules.Look(said));
        if (!OperatingSystem.IsWindows()) return;
        Put("Documents/a.txt");
        foreach (var said in new[] { _docs + "\\a.txt:hidden", _docs + "\\a.txt::$DATA", _docs + "\\a.txt.", _docs + " \\a.txt", _docs + "\\CON", _docs + "\\nul.txt", _docs + "\\COM1" }) Refused(() => _rules.Look(said));
    }

    [Fact]
    public void A_link_counts_as_the_place_it_leads_to()
    {
        try { Directory.CreateSymbolicLink(Path.Combine(_docs, "way out"), Path.Combine(_root, "outside")); File.CreateSymbolicLink(Path.Combine(_docs, "innocent.txt"), Path.Combine(_root, "outside", "x.txt")); }
        catch (IOException) when (OperatingSystem.IsWindows()) { Assert.Skip("This account may not make links."); }
        File.CreateSymbolicLink(Path.Combine(_docs, "also innocent.txt"), Put("Documents/.env", "KEY=1"));
        File.CreateSymbolicLink(Path.Combine(_docs, "round.txt"), Path.Combine(_docs, "round.txt"));
        Directory.CreateSymbolicLink(Path.Combine(_docs, "to night"), _night);
        File.CreateSymbolicLink(Path.Combine(_docs, "fine.txt"), Put("Desktop/real.txt", "hello"));
        foreach (var said in new[] { "documents/way out/x.txt", "documents/innocent.txt", "documents/also innocent.txt", "documents/round.txt" }) Refused(() => _rules.Look(said));
        Assert.Contains("Night", Refused(() => _rules.Alter("documents/to night/new.txt")), StringComparison.Ordinal);
        Assert.EndsWith("real.txt", _rules.Look("documents/fine.txt"), StringComparison.Ordinal);
        var list = Eyes().List("documents", 1, 4000);
        Assert.DoesNotContain("innocent", list.Text, StringComparison.Ordinal);
        Assert.Contains("closed to the AI", list.Text, StringComparison.Ordinal);
        Assert.Empty(Eyes().Find("x.txt", null, 1, 4000, default).Items);
    }

    [Fact]
    public void A_file_swapped_after_the_check_is_still_caught()
    {
        var f = Put("Documents/a.txt", "fine");
        var real = _rules.Look(f);
        File.Delete(f);
        try { File.CreateSymbolicLink(f, Path.Combine(_root, "outside", "x.txt")); } catch (IOException) when (OperatingSystem.IsWindows()) { Assert.Skip("This account may not make links."); }
        Assert.Contains("outside", Refused(() => _rules.Open(real).Dispose()), StringComparison.Ordinal);
    }

    [Fact]
    public void What_may_be_changed_is_narrower_than_what_may_be_read()
    {
        Assert.Null(_rules.WhyNotChanged(Path.Combine(_docs, "new.txt")));
        Put("Desktop/owner-briefs/core/x.md"); Put("Downloads/y.txt");
        Assert.Null(_rules.WhyClosed(Path.Combine(_night, "core", "x.md")));
        foreach (var p in new[] { _night, Path.Combine(_night, "core", "x.md"), Path.Combine(_home, "Desktop"), _docs, _home, Path.Combine(_home, "Downloads", "y.txt") }) Assert.NotNull(_rules.WhyNotChanged(p));
        Assert.Null(_rules.WhyNotChanged(Path.Combine(_home, "Desktop", "owner-briefs-old.txt")));
        // A Night or Buddy project that did not exist when this was installed.
        Assert.NotNull(_rules.WhyNotChanged(Put("Documents/night-new-thing/src/a.txt")));
        Assert.NotNull(_rules.WhyNotChanged(Path.Combine(_docs, "night-new-thing")));
        Assert.Null(_rules.WhyNotChanged(Path.Combine(_docs, "night-offer.docx")));
        Assert.Null(_rules.WhyNotChanged(Path.Combine(_docs, "Night Offers", "a.docx")));
    }

    [Fact]
    public async Task Papers_are_read_as_they_are()
    {
        foreach (var f in Directory.GetFiles(Papers)) File.Copy(f, Path.Combine(_docs, Path.GetFileName(f)));
        async Task<string> Read(string n) => (await Eyes().ReadAsync("documents/" + n, 1, 20_000, default)).Text;
        var offer = await Read("offer.docx");
        foreach (var t in new[] { "Binaan Contoh Sdn Bhd", "Tender offer 2026/114", "RM 184,500.00, valid until 15 January 2027.", "Steel door | 12 | RM 9,600", "Tandatangan: Pengarah" }) Assert.Contains(t, offer, StringComparison.Ordinal);
        var prices = await Read("prices.xlsx");
        foreach (var t in new[] { "[sheet Prices]", "1: Item | Price | Since | Open", "2: Cement | 18.5 | 2026-03-01 | TRUE", "3: Sand | 0.3 | 2026-03-02 14:30 | FALSE", "9:  |  |  |  | far away", "11: Total | (formula, not calculated)", "[sheet Notes, hidden]", "Discount only for the client Maju" }) Assert.Contains(t, prices, StringComparison.Ordinal);
        var plan = await Read("plan.pptx");
        Assert.True(plan.IndexOf("[slide 1]\nPlan for 2027\nThree tenders a month", StringComparison.Ordinal) is > 0 and var a && plan.IndexOf("[slide 2]\nCosts\nRM 4,000 a month", StringComparison.Ordinal) > a, plan);
        var bond = await Read("bond.pdf");
        foreach (var t in new[] { "[page 1 of 2]", "Guarantor: Bank Contoh Berhad", "RM 92,250.00", "Expiry date: 30 June 2027" }) Assert.Contains(t, bond, StringComparison.Ordinal);
        Assert.Contains("password", (await Assert.ThrowsAsync<RefusedException>(() => Read("locked.pdf"))).Message, StringComparison.Ordinal);
        Assert.Contains("scan", (await Assert.ThrowsAsync<RefusedException>(() => Read("scan.pdf"))).Message, StringComparison.Ordinal);
        Assert.Contains("2 files", (await Eyes().FindTextAsync("contoh", null, 1, 4000, default)).Brief, StringComparison.Ordinal);
        Assert.Contains("bond.pdf", (await Eyes().FindTextAsync("30 june 2027", "documents", 1, 4000, default)).Items.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_copied_with_a_wrong_letter_is_understood()
    {
        var root = OperatingSystem.IsWindows() ? @"C:\Users\O_Q\Desktop\" : "/home/O_Q/Desktop/";
        string[] known = [root + "todo.txt", root + "offer 1.docx", root + "offer 2.docx"];
        Assert.Equal(root + "todo.txt", Agent.Meant(root.Replace("O_Q", "O_0", StringComparison.Ordinal) + "todo.txt", known));
        Assert.Equal(root + "todo.txt", Agent.Meant(root + "todo.txt", known));
        foreach (var other in new[] { root + "offer 3.docx", root + "old/todo.txt", "todo.txt", "documents/todo.txt" }) Assert.Equal(other, Agent.Meant(other, known));
        Assert.Equal(root + "a/x.txt", Agent.Meant(root + "a/x.txt", [root + "b/x.txt", root + "c/x.txt"]));
    }

    [Fact]
    public void Words_in_pieces_inside_a_cell_are_put_together()
    {
        using var m = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (name, text) in new[] {
                ("xl/_rels/workbook.xml.rels", """<Relationships><Relationship Id="r1" Target="worksheets/sheet1.xml"/></Relationships>"""),
                ("xl/workbook.xml", """<workbook xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="A" r:id="r1"/></sheets></workbook>"""),
                ("xl/worksheets/sheet1.xml", """<worksheet><sheetData><row r="1"><c r="A1" t="inlineStr"><is><r><t>Steel </t></r><r><t>pipe</t></r></is></c><c r="B1"><v>88.4</v></c></row></sheetData></worksheet>""") })
            { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
        m.Position = 0;
        Assert.Equal("[sheet A]\n1: Steel pipe | 88.4", Documents.Read(m, "a.xlsx"));
    }

    [Fact]
    public async Task A_search_finds_what_a_person_means()
    {
        void Put(string name, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_docs, name))!); File.WriteAllText(Path.Combine(_docs, name), text); }
        Put("Bills/TNB bill Nov 2026.txt", "Tenaga Nasional Berhad\nBill date: 28 November 2026\nAmount due: RM 412.60");
        Put("Finance/expenses.csv", "Date,What,RM\n2026-11-12,Laptop repair,560\n2026-11-03,Rent,2400\n");
        Put("notes.txt", "The cost of living goes up.");
        var bill = await Eyes().FindTextAsync("TNB November", null, 1, 4000, default);
        Assert.StartsWith("No file holds \"TNB November\" just like that.", bill.Text, StringComparison.Ordinal); Assert.EndsWith("TNB bill Nov 2026.txt", bill.Items[0], StringComparison.Ordinal); Assert.Contains("RM 412.60", bill.Text, StringComparison.Ordinal);
        Assert.EndsWith("TNB bill Nov 2026.txt", Assert.Single((await Eyes().FindTextAsync("tnb", "documents", 1, 4000, default)).Items), StringComparison.Ordinal);
        var repair = await Eyes().FindTextAsync("What did the laptop repair cost?", "documents", 1, 4000, default);
        Assert.EndsWith("expenses.csv", repair.Items[0], StringComparison.Ordinal); Assert.Contains("Laptop repair,560", repair.Text, StringComparison.Ordinal); Assert.Equal(2, repair.Items.Count);
        Assert.Empty((await Eyes().FindTextAsync("zebra crossing", null, 1, 4000, default)).Items);
        Assert.EndsWith("TNB bill Nov 2026.txt", Assert.Single(Eyes().Find("tnb invoice", null, 1, 4000, default).Items), StringComparison.Ordinal);
        Assert.Empty(Eyes().Find("zebra", null, 1, 4000, default).Items);
    }

    [Fact]
    public async Task Damaged_and_hostile_files_end_in_a_plain_sentence()
    {
        async Task<string> Why(string name, byte[] content) { File.WriteAllBytes(Path.Combine(_docs, name), content); return (await Assert.ThrowsAsync<RefusedException>(() => Eyes().ReadAsync("documents/" + name, 1, 4000, default))).Message; }
        var junk = new byte[5000]; new Random(1).NextBytes(junk);
        foreach (var n in new[] { "a.docx", "a.xlsx", "a.pptx", "a.pdf" }) Assert.Contains("damaged", await Why(n, junk), StringComparison.Ordinal);
        Assert.Contains("no text", await Why("a.txt", junk), StringComparison.Ordinal);
        Assert.Contains("no text", await Why("a.jpg", junk), StringComparison.Ordinal);
        Assert.Contains("old Office", await Why("a.doc", junk), StringComparison.Ordinal);
        byte[] Zip(string part, Action<Stream> write) { var m = new MemoryStream(); using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) using (var s = z.CreateEntry(part, CompressionLevel.SmallestSize).Open()) write(s); return m.ToArray(); }
        // 300 MB of nothing in a file of 300 KB.
        Assert.Contains("far too much", await Why("bomb.docx", Zip("word/document.xml", s => { s.Write("<d><!--"u8); var b = new byte[1 << 20]; b.AsSpan().Fill((byte)' '); for (var i = 0; i < 300; i++) s.Write(b); })), StringComparison.Ordinal);
        Assert.Contains("damaged", await Why("entity.docx", Zip("word/document.xml", s => s.Write(Encoding.UTF8.GetBytes($"<!DOCTYPE d [<!ENTITY x SYSTEM \"file://{Path.Combine(_root, "outside", "x.txt")}\">]><d><p><t>&x;</t></p></d>")))), StringComparison.Ordinal);
        // Every length a cut-off download can have.
        var whole = File.ReadAllBytes(Path.Combine(Papers, "bond.pdf"));
        for (var n = 1; n < whole.Length; n += 97) { File.WriteAllBytes(Path.Combine(_docs, "cut.pdf"), whole[..n]); try { await Eyes().ReadAsync("documents/cut.pdf", 1, 4000, default); } catch (RefusedException) { } }
    }

    [Fact]
    public async Task Plain_text_in_every_usual_writing_is_read()
    {
        const string text = "Harga: RM 5\nசோதனை é";
        foreach (var (n, e) in new (string, Encoding)[] { ("u8", new UTF8Encoding(false)), ("u8b", new UTF8Encoding(true)), ("u16", Encoding.Unicode), ("u16b", Encoding.BigEndianUnicode) })
        {
            File.WriteAllText(Path.Combine(_docs, n + ".txt"), text, e);
            Assert.EndsWith(text, (await Eyes().ReadAsync($"documents/{n}.txt", 1, 4000, default)).Text, StringComparison.Ordinal);
        }
        File.WriteAllBytes(Path.Combine(_docs, "old.txt"), Encoding.Latin1.GetBytes("caf\u00e9"));
        Assert.EndsWith("café", (await Eyes().ReadAsync("documents/old.txt", 1, 4000, default)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_things_come_in_parts_and_nothing_is_lost()
    {
        var text = string.Concat(Enumerable.Range(0, 900).Select(i => $"line {i} of the long file\n"));
        Put("Documents/long.txt", text);
        var all = new StringBuilder();
        for (var part = 1; ; part++)
        {
            var seen = await Eyes().ReadAsync("documents/long.txt", part, 2400, default);
            Assert.InRange(seen.Text.Length, 1, 2500);
            var body = seen.Text[(seen.Text.IndexOf(":\n", seen.Text.IndexOf(", part", StringComparison.Ordinal), StringComparison.Ordinal) + 2)..];
            all.Append(body.Replace($"\n(Part {part + 1} goes on from here.)", "", StringComparison.Ordinal));
            if (!body.Contains($"(Part {part + 1} goes on", StringComparison.Ordinal)) { await Assert.ThrowsAsync<RefusedException>(() => Eyes().ReadAsync("documents/long.txt", part + 1, 2400, default)); break; }
        }
        Assert.Equal(text, all.ToString());
        var faces = string.Concat(Enumerable.Repeat("😀", 500)); Assert.Equal(faces, string.Concat(FileEyes.Parts(faces, 401))); Assert.All(FileEyes.Parts(faces, 401), p => Assert.False(char.IsHighSurrogate(p[^1])));
        for (var i = 0; i < 300; i++) Put($"Documents/many/file number {i}.txt", at: DateTime.UnixEpoch.AddDays(10_000 + i));
        var list = Eyes().List("documents/many", 7, 2400);
        Assert.InRange(list.Text.Length, 1000, 2600);
        Assert.StartsWith("7. file number 299.txt", list.Text.Split('\n')[1], StringComparison.Ordinal);
        Assert.Contains($"{300 - list.Items.Count} older ones are not shown", list.Text, StringComparison.Ordinal);
        Assert.Equal("300 found", Eyes().Find("*NUMBER*", null, 1, 2400, default).Brief);
        Assert.Single(Eyes().Find("number 123", "documents", 1, 2400, default).Items);
        Put("Desktop/TNB bill.txt", "RM 412.60 to pay");
        Assert.Contains("Nothing in documents, but elsewhere", Eyes().Find("tnb", "documents", 1, 2400, default).Text, StringComparison.Ordinal);
        Assert.Single((await Eyes().FindTextAsync("412.60", "documents", 1, 2400, default)).Items);
        File.WriteAllText(Path.Combine(_root, "home", "Documents", "one.pdf"), "x"); File.WriteAllText(Path.Combine(_root, "home", "Documents", "two.xlsx"), "x");
        var both = Eyes().Find(".pdf, .xlsx", null, 1, 2400, default).Text; Assert.Contains("one.pdf", both, StringComparison.Ordinal); Assert.Contains("two.xlsx", both, StringComparison.Ordinal);
        Assert.Contains("Nothing has", Eyes().Find("zebra", null, 1, 2400, default).Text, StringComparison.Ordinal); Assert.DoesNotContain("closed to the AI", Eyes().Find("zebra", null, 1, 2400, default).Text, StringComparison.Ordinal);
        // The AI cannot see such files, so it must not say that there are none.
        foreach (var w in new[] { "passwords", "passwords.txt", "seed phrase", "id_rsa", "bank password" }) Assert.Contains("Do not say that there is none", Eyes().Find(w, null, 1, 2400, default).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_action_must_be_in_the_book_and_in_its_shape()
    {
        static ToolCall Do(string json) { var o = JsonNode.Parse(json)!; return ToolBook.Check(o["tool"]?.GetValue<string>(), o["args"] as JsonObject); }
        Assert.Equal("Reading a.txt", Do("""{"tool":"read_file","args":{"file":"a.txt","part":2}}""").Say());
        Assert.Equal(3, Do("""{"tool":"read_file","args":{"file":3}}""").Number("file"));
        foreach (var bad in new[] { """{"tool":"format_disk","args":{}}""", """{"args":{}}""", """{"tool":"read_file","args":{}}""", """{"tool":"read_file"}""", """{"tool":"read_file","args":{"file":" "}}""", """{"tool":"read_file","args":{"file":["a"]}}""",
            """{"tool":"read_file","args":{"file":"a","part":"two"}}""", """{"tool":"read_file","args":{"file":"a","as":"admin"}}""", """{"tool":"list_programs","args":{"sort":"color"}}""", """{"tool":"find_files","args":{"words":5}}""" })
            Assert.Throws<RefusedException>(() => Do(bad));
        Assert.Equal(ToolBook.All.Count, ToolBook.All.Select(t => t.Name).Distinct().Count());
        Assert.All(ToolBook.Boxes.Keys, b => Assert.InRange(ToolBook.All.Count(t => t.In(b)), 1, 12));
        Assert.All(ToolBook.All, t => { Assert.All(t.Box.Split(' '), b => Assert.Contains(b, ToolBook.Boxes.Keys.Append("own"))); Assert.Contains(t.Where, new[] { "gateway", "hands", "admin" });  Assert.True(t.Level < 3 || t.Where == "admin"); });
    }

    [Theory]
    [InlineData(0, true, 0, Say.Go)] [InlineData(1, false, 0, Say.Tap)] [InlineData(1, false, 49, Say.Tap)] [InlineData(1, false, 50, Say.Go)] [InlineData(1, true, 5000, Say.Tap)] [InlineData(2, false, 5000, Say.Tap)] [InlineData(3, false, 5000, Say.Passkey)] [InlineData(4, false, 5000, Say.Never)] [InlineData(99, false, 5000, Say.Never)] [InlineData(-1, false, 5000, Say.Never)]
    public void The_judge(int level, bool outside, int uses, Say expected) => Assert.Equal(expected, Judge.On(new Tool("x", "files", level, "hands", false, "", ""), new Facts(outside, uses)).Say);
}
