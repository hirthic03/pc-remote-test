using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace PcRemote.Gateway.Tests;

/// <summary>Every file of the PC to the phone and back, by the program itself. What only Windows can show (rights, locks, snapshots, the recycle bin) is tested there.</summary>
public sealed class FilesTests : IDisposable
{
    private sealed class Help(string home) : IFileHelp
    {
        public string Home => home;
        public Func<Exception?> Owner = () => null;
        public string? Locked;
        public int Snapshots, Removed;
        public bool CanFreeze = true;
        public T AsOwner<T>(Func<T> work)
        {
            if (Owner() is { } e) throw e;
            // A program that keeps a file firmly locked: whoever opens it gets fault 32 of Windows.
            var r = work();
            if (r is SafeFileHandle h && Locked is { } l && OperatingSystem.IsLinux() && Directory.Exists("/proc/self/fd") && File.ResolveLinkTarget($"/proc/self/fd/{h.DangerousGetHandle()}", false)?.FullName is { } where && where.EndsWith(l, StringComparison.Ordinal)) { h.Dispose(); throw new IOException("used by another process", unchecked((int)0x80070020)); }
            return r;
        }
        public SafeFileHandle? OpenAnyway(string path) => null;
        public IFrozen? Freeze(string path) { if (!CanFreeze) return null; Snapshots++; return new Still(this); }
        private sealed class Still(Help all) : IFrozen { public SafeFileHandle? Open(string path) => File.OpenHandle(path); public void Dispose() => all.Removed++; }
        public void Recycle(string path) { if (File.Exists(path)) File.Delete(path); else Directory.Delete(path, true); }
    }

    private readonly string _root = Directory.CreateTempSubdirectory("pcr-files-").FullName;
    private readonly Help _help;
    private readonly LiveFiles _files;
    private string Home => Path.Combine(_root, "home");
    private string Spare => Path.Combine(_root, "spare");
    public FilesTests() { Directory.CreateDirectory(Home); _help = new Help(Home); _files = new LiveFiles(_help, Spare) { SearchTime = TimeSpan.FromSeconds(10) }; }
    public void Dispose() { _files.Dispose(); try { Directory.Delete(_root, true); } catch (IOException) { /* No matter. */ } }

    private string Put(string name, byte[] what) { var p = Path.Combine(Home, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, what); return p; }
    private string Put(string name, string what = "hello") => Put(name, System.Text.Encoding.UTF8.GetBytes(what));
    private JsonObject Ask(string verb, object body) => (JsonObject)_files.Answer(verb, (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(body)!)!;
    private string Refused(string verb, object body) => Assert.Throws<PipeException>(() => Ask(verb, body)).Message;
    private static string S(JsonNode? n) => n!.GetValue<string>();
    private byte[] Fetch(JsonObject o, int piece = LiveFiles.Chunk)
    {
        var (all, size) = (new MemoryStream(), o["size"]!.GetValue<long>());
        while (all.Length < size) all.Write(Convert.FromBase64String(S(Ask("read", new { id = S(o["id"]), from = all.Length, count = (int)Math.Min(piece, size - all.Length) })["data"])));
        return all.ToArray();
    }
    private async Task<JsonObject> PackAsync(params string[] paths)
    {
        var id = S(Ask("pack", new { paths })["id"]);
        for (var i = 0; i < 600; i++) { var p = Ask("packed", new { id }); if (p["id"] is not null) return p; await Task.Delay(20); }
        throw new TimeoutException();
    }
    private static byte[] Noise(int n, int seed = 5) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(LiveFiles.Chunk - 1)] [InlineData(LiveFiles.Chunk)] [InlineData(LiveFiles.Chunk + 1)] [InlineData(7_654_321)]
    public void A_file_arrives_exactly_as_it_is(int size)
    {
        var what = Noise(size); var p = Put("Offer (final) – 2026 மாலை.bin", what);
        var o = Ask("open", new { path = p });
        Assert.Equal((Path.GetFileName(p), size), (S(o["name"]), o["size"]!.GetValue<long>())); Assert.Equal(what, Fetch(o));
        // And once more from the middle, as after a break.
        if (size > 100) Assert.Equal(what[(size / 2)..(size / 2 + 50)], Convert.FromBase64String(S(Ask("read", new { id = S(o["id"]), from = size / 2, count = 50 })["data"])));
    }

    [Fact]
    public void A_file_that_changes_shrinks_or_goes_while_it_is_sent_is_never_sent_as_a_mixture()
    {
        var p = Put("a.txt", new string('a', 5000)); var o = Ask("open", new { path = p });
        File.WriteAllText(p, new string('b', 5000)); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(1));
        Assert.Contains("changed on the PC", Refused("read", new { id = S(o["id"]), from = 0, count = 100 }));
        o = Ask("open", new { path = p }); File.WriteAllText(p, "short");
        Assert.Contains("changed on the PC", Refused("read", new { id = S(o["id"]), from = 0, count = 100 }));
        o = Ask("open", new { path = p }); File.Delete(p);
        Assert.Equal("That is not there any more.", Refused("read", new { id = S(o["id"]), from = 0, count = 100 }));
    }

    [Fact]
    public void A_locked_file_comes_from_a_snapshot_and_the_snapshot_goes_again()
    {
        if (!OperatingSystem.IsLinux()) return;
        var what = Noise(3_000_000); var p = Put("outlook.pst", what); _help.Locked = "outlook.pst";
        var o = Ask("open", new { path = p }); Assert.Equal(("outlook.pst", 1, 1), (S(o["name"]), _help.Snapshots, _help.Removed)); Assert.Null(o["path"]); Assert.Equal(what, Fetch(o));
        // Its copy does not stay for ever.
        Assert.Single(Directory.GetFiles(Spare)); _files.Sweep(TimeSpan.FromMinutes(5)); Assert.Single(Directory.GetFiles(Spare)); Thread.Sleep(30); _files.Sweep(TimeSpan.Zero); Assert.Empty(Directory.GetFiles(Spare)); Assert.Contains("not known any more", Refused("read", new { id = S(o["id"]), from = 0, count = 1 }));
        _help.CanFreeze = false; Assert.Contains("keeps that file locked", Refused("open", new { path = p }));
    }

    [Fact]
    public async Task A_folder_becomes_a_zip_with_everything_in_it_and_with_a_list_of_what_is_not()
    {
        var one = Put("Clinic/offer.txt"); Put("Clinic/deep/er/photo.jpg", Noise(1_200_000)); Directory.CreateDirectory(Path.Combine(Home, "Clinic/empty")); Put("Clinic/.hidden", "h"); Put("other.txt", "beside");
        var z = await PackAsync(Path.Combine(Home, "Clinic")); Assert.Equal(("Clinic.zip", 0), (S(z["name"]), z["left"]!.GetValue<int>()));
        using (var zip = new ZipArchive(new MemoryStream(Fetch(z)))) { Assert.Equal(["Clinic/.hidden", "Clinic/deep/er/photo.jpg", "Clinic/empty/", "Clinic/offer.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)); using var s = zip.GetEntry("Clinic/deep/er/photo.jpg")!.Open(); var m = new MemoryStream(); s.CopyTo(m); Assert.Equal(Noise(1_200_000), m.ToArray()); }
        z = await PackAsync(one, Path.Combine(Home, "other.txt")); Assert.Equal("from my PC.zip", S(z["name"])); using (var zip = new ZipArchive(new MemoryStream(Fetch(z)))) Assert.Equal(["offer.txt", "other.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        if (!OperatingSystem.IsLinux()) return;
        // Locked files are in it too, from one snapshot for all of them.
        Put("Clinic/two/offer.txt"); _help.Locked = "offer.txt"; z = await PackAsync(Path.Combine(Home, "Clinic")); Assert.Equal((0, 1, 1), (z["left"]!.GetValue<int>(), _help.Snapshots, _help.Removed));
        _help.CanFreeze = false; z = await PackAsync(Path.Combine(Home, "Clinic")); Assert.Equal(2, z["left"]!.GetValue<int>());
        using (var zip = new ZipArchive(new MemoryStream(Fetch(z)))) { using var r = new StreamReader(zip.GetEntry("NOT IN THIS ZIP.txt")!.Open()); var said = r.ReadToEnd(); Assert.Contains("2 things could not be packed", said); Assert.Contains(one, said); Assert.Null(zip.GetEntry("Clinic/offer.txt")); }
    }

    [Fact]
    public async Task The_answer_that_a_zip_is_ready_can_get_lost_and_a_stopped_zip_leaves_nothing()
    {
        Put("d/a.txt"); var id = S(Ask("pack", new { paths = new[] { Path.Combine(Home, "d") } })["id"]); JsonObject p; do { await Task.Delay(20); p = Ask("packed", new { id }); } while (p["id"] is null);
        Assert.Equal(S(p["id"]), S(Ask("packed", new { id })["id"])); Assert.Single(Directory.GetFiles(Spare)); Ask("forget", new { id }); Assert.Empty(Directory.GetFiles(Spare)); Assert.Contains("not known any more", Refused("packed", new { id }));
        for (var i = 0; i < 12; i++) Put($"big/{i}.txt", new string((char)('a' + i), 6_000_000));
        id = S(Ask("pack", new { paths = new[] { Path.Combine(Home, "big") } })["id"]); await Task.Delay(30); Ask("forget", new { id }); for (var i = 0; i < 200 && Directory.GetFiles(Spare).Length > 0; i++) await Task.Delay(20); Assert.Empty(Directory.GetFiles(Spare));
        Assert.Equal("Nothing was chosen.", Refused("pack", new { paths = Array.Empty<string>() })); Assert.Equal("That is not there any more.", Refused("pack", new { paths = new[] { Path.Combine(Home, "gone") } }));
    }

    private string Send(string folder, string name, byte[] what, string mark = "abcdef0123456789", int piece = 1_500_000)
    {
        var b = Ask("begin", new { folder, name, size = what.Length, mark }); var (id, have) = (S(b["id"]), b["have"]!.GetValue<long>());
        while (have < what.Length) have = Ask("write", new { id, from = have, data = Convert.ToBase64String(what.AsSpan((int)have, (int)Math.Min(piece, what.Length - have))) })["have"]!.GetValue<long>();
        var end = Ask("end", new { id }); Assert.Equal(S(end["path"]), S(Ask("end", new { id })["path"])); return S(end["path"]);
    }

    [Fact]
    public void A_file_from_the_phone_arrives_whole_and_never_replaces_another_one()
    {
        var what = Noise(4_000_001);
        var first = Send(Home, "IMG 1.jpg", what); Assert.Equal(Path.Combine(Home, "IMG 1.jpg"), first); Assert.Equal(what, File.ReadAllBytes(first));
        var second = Send(Home, "IMG 1.jpg", Noise(10, 9)); Assert.Equal(Path.Combine(Home, "IMG 1 (2).jpg"), second); Assert.Equal(what, File.ReadAllBytes(first));
        Assert.Equal(0, new FileInfo(Send(Home, "empty.txt", [])).Length);
        Assert.Equal(["IMG 1 (2).jpg", "IMG 1.jpg", "empty.txt"], Directory.GetFiles(Home).Select(Path.GetFileName).Order(StringComparer.Ordinal)!);
    }

    [Fact]
    public void An_upload_that_broke_goes_on_where_it_was_and_a_wrong_piece_does_no_harm()
    {
        var (what, mark) = (Noise(3_000_000), "0123456789abcdef");
        var b = Ask("begin", new { folder = Home, name = "film.mov", size = what.Length, mark }); var id = S(b["id"]);
        Ask("write", new { id, from = 0, data = Convert.ToBase64String(what.AsSpan(0, 1_000_000)) });
        // The half file is not shown as if it were one.
        Assert.Empty((JsonArray)Ask("list", new { path = Home })["items"]!);
        Assert.Contains("wrong place", Refused("write", new { id, from = 2_000_000, data = "AAAA" })); Assert.Contains("wrong place", Refused("write", new { id, from = -1, data = "AAAA" })); Assert.Contains("did not come whole", Refused("end", new { id }));
        // Everything is started anew, and the phone chooses the same file again.
        using var again = new LiveFiles(_help, Spare); JsonObject To(string verb, object body) => (JsonObject)again.Answer(verb, (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(body)!)!;
        b = To("begin", new { folder = Home, name = "film.mov", size = what.Length, mark }); Assert.Equal(1_000_000, b["have"]!.GetValue<long>()); id = S(b["id"]);
        // The same piece twice, then the rest.
        To("write", new { id, from = 500_000, data = Convert.ToBase64String(what.AsSpan(500_000, 1_000_000)) }); To("write", new { id, from = 1_500_000, data = Convert.ToBase64String(what.AsSpan(1_500_000)) });
        Assert.Contains("wrong place", Assert.Throws<PipeException>(() => To("write", new { id, from = 3_000_000, data = "AAAA" })).Message);
        Assert.Equal(what, File.ReadAllBytes(S(To("end", new { id })["path"])));
    }

    [Fact]
    public void An_upload_that_was_given_up_is_tidied_away_after_three_days_and_nothing_else_is()
    {
        Ask("begin", new { folder = Home, name = "a", size = 10, mark = "aaaaaaaaaaaa" }); var part = Path.Combine(Home, ".aaaaaaaaaaaa.from-phone"); File.WriteAllText(part, "123");
        var his = Put(".mine"); File.AppendAllText(Path.Combine(Spare, "coming.txt"), his + "\n" + Path.Combine(Home, "gone.from-phone") + "\n"); File.SetLastWriteTimeUtc(his, DateTime.UtcNow.AddDays(-9));
        new LiveFiles(_help, Spare).Dispose(); Assert.True(File.Exists(part));
        File.SetLastWriteTimeUtc(part, DateTime.UtcNow.AddDays(-4)); new LiveFiles(_help, Spare).Dispose(); Assert.False(File.Exists(part)); Assert.True(File.Exists(his));
    }

    [Theory]
    [InlineData("a:b?.jpg", "a_b_.jpg")] [InlineData("what/..\\up.txt", "what_.._up.txt")] [InlineData("CON.txt", "_CON.txt")] [InlineData("com1", "_com1")] [InlineData(" name. ", "name")] [InlineData("...", "file from the phone")] [InlineData("", "file from the phone")] [InlineData("console.log", "console.log")] [InlineData("மாலை 👋.png", "மாலை 👋.png")]
    public void Names_from_the_phone_are_made_to_fit(string name, string fitted) => Assert.Equal(fitted, LiveFiles.Fit(name));
    [Fact]
    public void A_very_long_name_keeps_its_ending() { var n = LiveFiles.Fit(new string('x', 400) + ".docx"); Assert.EndsWith(".docx", n); Assert.True(n.Length <= 200); }

    [Fact]
    public void Names_can_be_changed_and_nothing_is_ever_overwritten()
    {
        var a = Put("a.txt", "A"); Put("b.txt", "B");
        Assert.Contains("is there already", Refused("rename", new { path = a, name = "b.txt" })); foreach (var bad in new[] { "", "..", "x/y", "x\\y", "a:b", "NUL", "end." }) Assert.Contains("does not allow that name", Refused("rename", new { path = a, name = bad }));
        Ask("rename", new { path = a, name = "A.txt" }); Assert.Equal("A", File.ReadAllText(Path.Combine(Home, "A.txt"))); Assert.Equal("B", File.ReadAllText(Path.Combine(Home, "b.txt")));
        Ask("folder", new { path = Home, name = "New" }); Assert.EndsWith("New (2)", S(Ask("folder", new { path = Home, name = "New" })["path"])); Assert.Equal("That is not there any more.", Refused("rename", new { path = Path.Combine(Home, "gone"), name = "x" }));
    }

    [Fact]
    public void A_folder_with_very_many_things_can_still_be_reached_whole()
    {
        for (var i = 0; i < LiveFiles.MostNames + 50; i++) File.WriteAllBytes(Path.Combine(Home, $"f{i:D5}.txt"), []);
        var all = Ask("list", new { path = Home }); Assert.True(all["more"]!.GetValue<bool>()); Assert.Equal(LiveFiles.MostNames, all["items"]!.AsArray().Count);
        var some = Ask("list", new { path = Home, find = "04049" }); Assert.False(some["more"]!.GetValue<bool>()); Assert.Equal("f04049.txt", S(Assert.Single(some["items"]!.AsArray())!["name"]));
    }

    [Fact]
    public void Looking_below_finds_the_near_ones_first_and_ends_in_time()
    {
        Put("x/y/z/Offer clinic.txt"); Put("offer.txt"); Put("x/OFFER.docx"); Put("x/other.txt"); Directory.CreateDirectory(Path.Combine(Home, "x/offers"));
        if (OperatingSystem.IsLinux()) File.CreateSymbolicLink(Path.Combine(Home, "x/round"), Home);
        var f = Ask("search", new { path = Home, find = "offer" }); Assert.Equal(["offer.txt", "OFFER.docx", "offers", "Offer clinic.txt"], f["items"]!.AsArray().Select(i => S(i!["name"])).OrderBy(n => Array.IndexOf(["offer.txt", "OFFER.docx", "offers", "Offer clinic.txt"], n))); Assert.Equal("offer.txt", S(f["items"]![0]!["name"])); Assert.False(f["more"]!.GetValue<bool>());
        Assert.Equal("Type at least two letters.", Refused("search", new { path = Home, find = "o" }));
        for (var i = 0; i < 400; i++) Put($"many/m{i}.txt"); var many = Ask("search", new { path = Home, find = "m" + 1 }); Assert.True(many["items"]!.AsArray().Count > 100); many = Ask("search", new { path = Home, find = ".txt" }); Assert.Equal((LiveFiles.MostFound, true), (many["items"]!.AsArray().Count, many["more"]!.GetValue<bool>()));
        using var slow = new LiveFiles(_help, Spare) { SearchTime = TimeSpan.FromMilliseconds(-1) }; Assert.True(((JsonObject)slow.Answer("search", new JsonObject { ["path"] = Home, ["find"] = "zzz" })!)["more"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("")] [InlineData("relative/x")] [InlineData("C:x")] [InlineData("a\0b")] [InlineData("~")]
    public void Places_that_are_none(string path) { Assert.Equal("That is no place on this PC.", Refused("list", new { path })); Assert.Equal("That is no place on this PC.", Refused("open", new { path })); }

    [Fact]
    public void Nonsense_gets_a_plain_sentence_and_no_crash()
    {
        foreach (var (verb, body) in new (string, string)[] { ("open", "{}"), ("open", """{"path":5}"""), ("read", """{"id":"x"}"""), ("read", """{"id":"x","from":"a","count":1}"""), ("pack", """{"paths":[null]}"""), ("pack", """{"paths":"x"}"""), ("begin", """{"folder":"/","name":"x","size":-1,"mark":"aaaaaaaaaaaa"}"""), ("begin", """{"folder":"/tmp","name":"x","size":1,"mark":"../../../etc"}"""), ("write", """{"id":"x","from":0,"data":"%%%"}"""), ("end", """{"id":"x"}"""), ("nothing", "{}") })
        {
            if (OperatingSystem.IsWindows() && body.Contains("\"/")) continue;
            var said = Assert.Throws<PipeException>(() => _files.Answer(verb, (JsonObject)JsonNode.Parse(body)!)).Message; Assert.DoesNotContain("Exception", said); Assert.InRange(said.Length, 10, 120);
        }
        Assert.Contains("folder", Refused("open", new { path = Home }));
    }

    [Fact]
    public void Every_fault_of_the_disk_has_plain_words()
    {
        string Said(int code) => LiveFiles.Say(new IOException("raw words", unchecked((int)0x80070000) | code));
        Assert.Contains("disk of the PC is full", Said(112)); Assert.Contains("disk of the PC is full", Said(39)); Assert.Contains("keeps that file locked", Said(32)); Assert.Contains("not ready", Said(21)); Assert.Contains("only in the cloud", Said(362)); Assert.Contains("raw words", Said(5000)); Assert.Contains("too long", LiveFiles.Say(new PathTooLongException()));
        // Closed to the owner: then Windows itself does it. Closed to both: he is told.
        var p = Put("a.txt"); _help.Owner = () => new UnauthorizedAccessException(); Assert.Equal("a.txt", S(Ask("open", new { path = p })["name"])); Assert.Single(Ask("list", new { path = Home })["items"]!.AsArray());
    }
}
