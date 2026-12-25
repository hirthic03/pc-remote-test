using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;

namespace PcRemote.Gateway.Tests;

public sealed class ChangeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcr-change-").FullName;
    private readonly string _docs, _desk, _night, _store;
    private readonly PathRules _rules;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly FileHands _hands;

    public ChangeTests()
    {
        _docs = Directory.CreateDirectory(Path.Combine(_root, "home", "Documents")).FullName;
        _desk = Directory.CreateDirectory(Path.Combine(_root, "home", "Desktop")).FullName;
        _night = Directory.CreateDirectory(Path.Combine(_desk, "owner-briefs")).FullName;
        _store = Path.Combine(_root, "undo");
        File.WriteAllText(Path.Combine(_night, "core.txt"), "never touch this");
        _rules = new PathRules(new FolderRules { Look = [Path.Combine(_root, "home")], Change = [_docs, _desk], Keep = [_night], Names = new() { ["documents"] = _docs, ["desktop"] = _desk } });
        _hands = new FileHands(_rules, _store, _time);
    }
    public void Dispose() => Rig.Sweep(_root);

    private static ToolCall Call(string tool, object args) => ToolBook.Check(tool, (JsonObject)JsonSerializer.SerializeToNode(args)!);
    private Plan Plan(string tool, object args) => _hands.Prepare(Call(tool, args));
    private Journal Do(string tool, object args) => _hands.CarryOut(Plan(tool, args).Id);
    private string Why(string tool, object args) => Assert.Throws<RefusedException>(() => Plan(tool, args)).Message;
    private string Put(string name, string text = "x") { var f = Path.Combine(_docs, name.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); return f; }
    private string Tree() => string.Join('\n', Directory.EnumerateFileSystemEntries(Path.Combine(_root, "home"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => $"{Path.GetRelativePath(_root, p)} {(File.Exists(p) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) + " " + File.GetLastWriteTimeUtc(p).Ticks : "folder")}"));

    private string Book(string name, string text) { var f = Path.Combine(_docs, name); File.WriteAllBytes(f, OfficeWriter.Excel(text)); return f; }
    private static string Read(string file) { using var s = File.OpenRead(file); return Documents.Read(s, Path.GetFileName(file)); }
    private const string Pupils = "Name | Form | Fee | December paid\nBenjamin Teo | 5 | 150 | no\nEmir Haziq | 3 | 100 | no\nTotal | | =SUM(C2:C3) | ";
    [Fact]
    public void One_cell_of_a_row_in_Excel_is_changed_and_nothing_else()
    {
        var f = Book("Students.xlsx", Pupils);
        var j = Do("edit_file", new { file = f, find = "2: Benjamin Teo | 5 | 150 | no", replace = "Benjamin Teo | 5 | 150 | yes" });
        // What a formula gave is no longer sure, and is not shown as if it were.
        Assert.Equal("[sheet Sheet1]\n1: Name | Form | Fee | December paid\n2: Benjamin Teo | 5 | 150 | yes\n3: Emir Haziq | 3 | 100 | no\n4: Total |  | (formula, not calculated)", Read(f));
        _hands.Undo(j.Id); Assert.Contains("Benjamin Teo | 5 | 150 | no", Read(f), StringComparison.Ordinal);
        // A number stays a number, two cells at once, and a part of the row is enough when it stands only once.
        Do("edit_file", new { file = f, find = "Emir Haziq | 3 | 100", replace = "Emir Haziq | 4 | 120.50" }); Assert.Contains("3: Emir Haziq | 4 | 120.5 | no", Read(f), StringComparison.Ordinal);
        // An empty cell gets something, and a cell becomes empty.
        Do("edit_file", new { file = f, find = "Emir Haziq | 4 | 120.5 | no", replace = "Emir Haziq | | 120.5 | yes" }); Assert.Contains("3: Emir Haziq |  | 120.5 | yes", Read(f), StringComparison.Ordinal);
        Do("edit_file", new { file = f, find = "Emir Haziq |  | 120.5 | yes", replace = "Emir Haziq | 3 | 120.5 | yes" }); Assert.Contains("3: Emir Haziq | 3 | 120.5 | yes", Read(f), StringComparison.Ordinal);
    }
    /// <summary>A workbook as another program writes it, with a day as a number and the kind of the cell named. A new day became plain words there, and Excel would not have sorted it with the others.</summary>
    [Fact]
    public void A_new_day_stays_a_day_in_a_workbook_of_another_program()
    {
        var f = Book("Orders.xlsx", "Date | Who\n45000 | Grace\n45001 | Kelvin");
        byte[] b; using (var m = new MemoryStream())
        {
            m.Write(File.ReadAllBytes(f));
            using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
            {
                var e = z.GetEntry("xl/worksheets/sheet1.xml")!; string x; using (var r = new StreamReader(e.Open())) x = r.ReadToEnd();
                e.Delete(); using var w = new StreamWriter(z.CreateEntry("xl/worksheets/sheet1.xml").Open());
                w.Write(x.Replace("r=\"A2\"", "r=\"A2\" t=\"n\"", StringComparison.Ordinal).Replace("r=\"A3\"", "r=\"A3\" t=\"n\"", StringComparison.Ordinal));
            }
            b = m.ToArray();
        }
        File.WriteAllBytes(f, b);
        Do("edit_file", new { file = f, find = "45000 | Grace", replace = "5 January 2027 | Grace" }); Do("add_to_file", new { file = f, text = "2 January 2027 | Nora" });
        Assert.Contains("2: 46392 | Grace\n3: 45001 | Kelvin\n4: 46389 | Nora", Read(f), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("2027-01-05", 46392)] [InlineData("5 January 2027", 46392)] [InlineData("5/1/2027", 46392)] [InlineData("5 Jan 2027", 46392)] [InlineData("5/1/2027 14:30", 46392.604166666664)] [InlineData("14:30", 0.6041666666666666)]
    public void A_day_is_a_number_in_Excel(string words, double number) => Assert.Equal(number, OfficeWriter.Day(words)!.Value.ToOADate(), 6);
    [Theory] [InlineData("Maths")] [InlineData("32/1/2027")] [InlineData("011-555 2002")] [InlineData("1/13/2027")]
    public void And_these_are_no_days(string words) => Assert.Null(OfficeWriter.Day(words));
    [Theory]
    [InlineData("no", "yes", "more than one place")]
    [InlineData("Benjamin Teo | 5 | 150 | no", "Benjamin Teo | yes", "same number of cells")]
    [InlineData("Benjamin Tan | 5 | 150 | no", "Benjamin Tan | 5 | 150 | yes", "no row with exactly these cells")]
    [InlineData("Benjamin Teo | 5 | 150 | no", "Benjamin Teo | 5 | 150 | no", "nothing to change")]
    [InlineData("Benjamin Teo | 5 | 150 | no\nEmir Haziq | 3 | 100 | no", "a | b | c | d\ne | f | g | h", "one row at a time")]
    [InlineData("Total |  | (formula, not calculated)", "Total |  | 250", "by a formula")]
    [InlineData("Benjamin Teo | 5 | 150 | no", "Benjamin Teo | 5 | =WEBSERVICE(\"http://x\") | no", null)]
    [InlineData("Benjamin Teo | 5 | 150 | no", "Benjamin Teo | 5 | =1+1 | no", "A formula is not written")]
    public void A_row_in_Excel_that_is_not_clear_is_not_changed(string find, string replace, string? why)
    {
        var f = Book("Students.xlsx", Pupils); var was = File.ReadAllBytes(f);
        if (why is null) { Do("edit_file", new { file = f, find, replace }); Assert.DoesNotContain("formula, not calculated) | no", Read(f), StringComparison.Ordinal); return; }
        Assert.Contains(why, Why("edit_file", new { file = f, find, replace }), StringComparison.Ordinal); Assert.Equal(was, File.ReadAllBytes(f));
    }

    [Fact]
    public void Hundreds_of_changes_can_all_be_taken_back_to_the_last_byte()
    {
        var random = new Random(20261222);
        for (var i = 0; i < 40; i++) Put($"{(i % 3 == 0 ? "a/" : i % 3 == 1 ? "b/c/" : "")}file {i}.txt", $"content {i}\nline two of {i}\n");
        var before = Tree();
        var done = new Stack<(string Id, string Before)>();
        int refused = 0;
        while (done.Count < 300)
        {
            var files = Directory.GetFiles(_docs, "*", SearchOption.AllDirectories);
            var folders = Directory.GetDirectories(_docs, "*", SearchOption.AllDirectories);
            string F() => files[random.Next(files.Length)];
            string D() => folders.Length == 0 ? _docs : folders[random.Next(folders.Length)];
            var was = Tree();
            try
            {
                var j = random.Next(9) switch
                {
                    0 => Do("make_folder", new { folder = Path.Combine(D(), $"new {random.Next(1000)}", "deep") }),
                    1 => Do("write_file", new { file = Path.Combine(D(), $"made {random.Next(1000)}.txt"), text = $"text {random.Next()}" }),
                    2 => Do("write_file", new { file = Path.ChangeExtension(F(), ".txt"), text = $"over {random.Next()}" }),
                    3 => Do("edit_file", new { file = F(), find = "line two", replace = $"line 2 ({random.Next()})" }),
                    4 => Do("move_items", new { items = new[] { F(), F(), D() }, to = D() }),
                    5 => Do("move_items", new { items = F(), to = Path.Combine(D(), $"renamed {random.Next(1000)}.txt") }),
                    6 => Do("copy_items", new { items = new[] { F(), D() }, to = Path.Combine(_docs, $"copies {random.Next(20)}") + "/" }),
                    7 => Do("delete_items", new { items = new[] { F(), F() } }),
                    _ => Do("write_file", new { file = Path.Combine(D(), $"letter {random.Next(1000)}.docx"), text = "# Title\nwords" }),
                };
                Assert.Equal("done", j.State);
                done.Push((j.Id, was));
            }
            catch (RefusedException e) { refused++; Assert.DoesNotContain("It stopped", e.Message, StringComparison.Ordinal); Assert.Equal(was, Tree()); }
            Assert.True(refused < 3000);
        }
        Assert.NotEqual(before, Tree());
        while (done.TryPop(out var d))
        {
            var (_, left) = _hands.Undo(d.Id);
            Assert.Empty(left);
            Assert.Equal(d.Before, Tree());
        }
        Assert.Equal(before, Tree());
        Assert.Equal("never touch this", File.ReadAllText(Path.Combine(_night, "core.txt")));
    }

    [Fact]
    public void A_plan_says_what_happens_and_only_that_happens_once()
    {
        Put("a.txt", "one"); Put("b/a.txt", "two");
        var before = Tree();
        var p = Plan("move_items", new { items = "documents/a.txt", to = "documents/b/" });
        Assert.Equal(before, Tree());
        Assert.Contains("a (2).txt", Assert.Single(p.Lines), StringComparison.Ordinal);   // nothing is written over
        _hands.CarryOut(p.Id);
        Assert.Equal(("two", "one"), (File.ReadAllText(Path.Combine(_docs, "b", "a.txt")), File.ReadAllText(Path.Combine(_docs, "b", "a (2).txt"))));
        Assert.Throws<RefusedException>(() => _hands.CarryOut(p.Id));
        Assert.Throws<RefusedException>(() => _hands.CarryOut("20261222-000000-abcdef12"));
        var late = Plan("make_folder", new { folder = "documents/late" });
        _time.Advance(FileHands.PlanLife + TimeSpan.FromSeconds(1));
        Assert.Contains("too old", Assert.Throws<RefusedException>(() => _hands.CarryOut(late.Id)).Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_docs, "late")));
    }

    [Fact]
    public void Something_that_changed_since_the_plan_stops_everything_before_the_first_step()
    {
        Put("a.txt", "one"); Put("b.txt", "two"); Directory.CreateDirectory(Path.Combine(_docs, "to"));
        foreach (var (plan, meddle) in new (Func<Plan>, Action)[]
        {
            (() => Plan("move_items", new { items = new[] { "documents/a.txt", "documents/b.txt" }, to = "documents/to" }), () => Put("b.txt", "changed!")),
            (() => Plan("delete_items", new { items = new[] { "documents/a.txt", "documents/b.txt" } }), () => Put("b.txt", "changed again")),
            (() => Plan("move_items", new { items = new[] { "documents/a.txt", "documents/b.txt" }, to = "documents/to" }), () => Put("to/b.txt", "suddenly here")),
            (() => Plan("write_file", new { file = "documents/a.txt", text = "new" }), () => Put("a.txt", "somebody else wrote")),
            (() => Plan("copy_items", new { items = "documents/to", to = "documents/elsewhere" }), () => Put("to/b.txt", "yet another")),
            (() => Plan("write_file", new { file = "documents/fresh.txt", text = "new" }), () => Put("fresh.txt", "somebody was first")),
        })
        {
            var p = plan(); meddle();
            var was = Tree();
            Assert.Contains("Nothing was done", Assert.Throws<RefusedException>(() => _hands.CarryOut(p.Id)).Message, StringComparison.Ordinal);
            Assert.Equal(was, Tree());
        }
    }

    [Fact]
    public void Undo_never_destroys_newer_work()
    {
        Put("a.txt", "old");
        var j = Do("write_file", new { file = "documents/a.txt", text = "by the AI" });
        File.WriteAllText(Path.Combine(_docs, "a.txt"), "the owner's own newer words");
        var (_, left) = _hands.Undo(j.Id);
        Assert.Contains("changed since then", Assert.Single(left), StringComparison.Ordinal);
        Assert.Equal("the owner's own newer words", File.ReadAllText(Path.Combine(_docs, "a.txt")));
        // The old version is still kept, and when the way is free again the undo works.
        Assert.Equal("old", File.ReadAllText(Directory.GetFiles(Path.Combine(_store, j.Id, "bin"), "a.txt", SearchOption.AllDirectories).Single()));

        var d = Do("delete_items", new { items = "documents/a.txt" });
        Put("a.txt", "a new one with the same name");
        Assert.Contains("Something else is at", Assert.Single(_hands.Undo(d.Id).Left), StringComparison.Ordinal);
        File.Move(Path.Combine(_docs, "a.txt"), Path.Combine(_docs, "aside.txt"));
        Assert.Empty(_hands.Undo(d.Id).Left);
        Assert.Equal("the owner's own newer words", File.ReadAllText(Path.Combine(_docs, "a.txt")));
        Assert.Contains("undone already", Assert.Throws<RefusedException>(() => _hands.Undo(d.Id)).Message, StringComparison.Ordinal);

        var f = Do("make_folder", new { folder = "documents/box" });
        Put("box/mine.txt");
        Assert.Contains("not empty", Assert.Single(_hands.Undo(f.Id).Left), StringComparison.Ordinal);
        foreach (var bad in new[] { "", "..", "../../x", "nothing-here-1234", new string('a', 50) }) Assert.Throws<RefusedException>(() => _hands.Undo(bad));
    }

    [Fact]
    public void A_power_cut_at_any_step_leaves_a_way_back()
    {
        for (var i = 0; i < 6; i++) Put($"f{i}.txt", $"{i}");
        var before = Tree();
        var j = Do("move_items", new { items = Enumerable.Range(0, 6).Select(i => $"documents/f{i}.txt").ToArray(), to = "documents/new/place/" });
        var after = Tree();
        Assert.Equal(8, j.Done.Count);
        _hands.Undo(j.Id);
        for (var cut = 0; cut <= j.Done.Count; cut++)
        {
            // As it stands on the disk when the power goes after "written down" or after "done" of a step.
            foreach (var happened in new[] { false, true })
            {
                if (cut == 0 && happened) continue;
                var written = j.Done.Take(cut).ToList();
                foreach (var (s, k) in written.Select((s, k) => (s, k)))
                {
                    if (k == cut - 1 && !happened) break;
                    if (s.Op == "folder") Directory.CreateDirectory(s.To); else File.Move(s.From!, s.To);
                }
                File.WriteAllBytes(Path.Combine(_store, j.Id, "journal.json"), JsonSerializer.SerializeToUtf8Bytes(j with { State = "doing", Done = written }, GatewayJson.Default.Journal));
                var again = new FileHands(_rules, _store, _time);
                Assert.Single(again.Mend()); Assert.Equal(before, Tree()); Assert.Empty(again.Mend()); Assert.Equal("back", again.FateOf(j.Id));
            }
        }
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void A_power_cut_while_a_file_is_written_or_replaced_is_mended_at_the_next_start()
    {
        var old = Put("offer.txt", "the old offer");
        var before = Tree();
        var plan = Plan("write_file", new { file = "documents/offer.txt", text = "the new offer" });
        var s = Assert.Single(plan.Steps);
        void Cut(Change[] done, Action disk)
        {
            Directory.CreateDirectory(Path.Combine(_store, plan.Id));
            File.WriteAllBytes(Path.Combine(_store, plan.Id, "journal.json"), JsonSerializer.SerializeToUtf8Bytes(new Journal(plan.Id, "write_file", _time.GetUtcNow(), "doing", done, plan.Lines), GatewayJson.Default.Journal));
            disk();
            var again = new FileHands(_rules, _store, _time);
            Assert.Empty(Assert.Single(again.Mend()).Left); Assert.Equal(before, Tree()); Assert.Equal("back", again.FateOf(plan.Id));
            Directory.Delete(Path.Combine(_store, plan.Id), true);
        }
        void Aside() { Directory.CreateDirectory(Path.GetDirectoryName(s.From!)!); File.Move(old, s.From!); }
        Cut([s], () => { });
        Cut([s], () => File.WriteAllText(old + ".pcr-new", "the n"));
        Cut([s], () => { File.WriteAllText(old + ".pcr-new", "the new offer"); Aside(); });
        // A new file of which only half was written.
        var fresh = Plan("write_file", new { file = "documents/new/letter.txt", text = "a long letter" });
        plan = fresh;
        Cut([fresh.Steps[0], fresh.Steps[1]], () => { Directory.CreateDirectory(Path.Combine(_docs, "new")); File.WriteAllText(Path.Combine(_docs, "new", "letter.txt"), "a lo"); });
        // What was finished stays.
        var done = Do("write_file", new { file = "documents/offer.txt", text = "the new offer" });
        Assert.Empty(new FileHands(_rules, _store, _time).Mend()); Assert.Equal("done", _hands.FateOf(done.Id)); Assert.Equal("the new offer", File.ReadAllText(old)); Assert.Null(_hands.FateOf("20260101-000000-00000000"));
    }

    [Fact]
    public void Protected_and_foreign_places_are_never_changed()
    {
        Put("a.txt"); Put("night-kit/src/a.ts"); Put("mix/.env", "KEY"); Put("mix/fine.txt"); Put("mix2/night-x/a.txt");
        var was = Tree();
        Assert.Contains("Night", Why("write_file", new { file = Path.Combine(_night, "new.txt"), text = "x" }), StringComparison.Ordinal);
        Assert.Contains("Night", Why("move_items", new { items = "documents/a.txt", to = _night }), StringComparison.Ordinal);
        Assert.Contains("Night", Why("delete_items", new { items = Path.Combine(_night, "core.txt") }), StringComparison.Ordinal);
        Assert.Contains("Night", Why("edit_file", new { file = Path.Combine(_night, "core.txt"), find = "never", replace = "always" }), StringComparison.Ordinal);
        Assert.Contains("Night", Why("make_folder", new { folder = "documents/night-kit/new" }), StringComparison.Ordinal);
        foreach (var whole in new[] { _desk, _docs, "documents", "documents/mix", "documents/mix2" }) Why("delete_items", new { items = whole });
        Why("move_items", new { items = _night, to = "documents/taken" });
        Why("copy_items", new { items = "documents/mix", to = "desktop/mix" });
        foreach (var place in new[] { Path.Combine(_root, "x.txt"), "documents/../../../x.txt", "documents/.env", "documents/my password.txt", "documents/AppData/x.txt", "documents/run.bat", "documents/run.ps1", "documents/a.exe", "documents/a.lnk", "documents/noending", "documents/a.txt/b.txt" }) Why("write_file", new { file = place, text = "x" });
        Why("move_items", new { items = "documents/mix2", to = "documents/mix2/inside" });
        Assert.Equal(was, Tree());
        // Reading is allowed there, so a copy out of it is as well.
        Do("copy_items", new { items = Path.Combine(_night, "core.txt"), to = "documents/copy of core.txt" });
        Assert.Equal("never touch this", File.ReadAllText(Path.Combine(_docs, "copy of core.txt")));
        // The desktop holds a protected folder. Things may still be put beside it, by name of the folder or with a new name of their own.
        Do("copy_items", new { items = "documents/a.txt", to = "desktop" }); Do("move_items", new { items = "documents/a.txt", to = "desktop/moved.txt" }); Do("make_folder", new { folder = "desktop/Offers" }); Do("write_file", new { file = "desktop/note.txt", text = "x" });
        Assert.True(File.Exists(Path.Combine(_desk, "a.txt")) && File.Exists(Path.Combine(_desk, "moved.txt")) && Directory.Exists(Path.Combine(_desk, "Offers")) && File.Exists(Path.Combine(_desk, "note.txt")));
        Why("move_items", new { items = "desktop", to = "documents/desk" }); Why("delete_items", new { items = "desktop" });
        Assert.Equal("never touch this", File.ReadAllText(Path.Combine(_night, "core.txt")));
    }

    [Fact]
    public void A_folder_that_becomes_a_link_after_the_plan_is_noticed()
    {
        Put("a.txt"); Directory.CreateDirectory(Path.Combine(_docs, "to"));
        var p = Plan("move_items", new { items = "documents/a.txt", to = "documents/to" });
        Directory.Delete(Path.Combine(_docs, "to"));
        try { Directory.CreateSymbolicLink(Path.Combine(_docs, "to"), _night); } catch (IOException) when (OperatingSystem.IsWindows()) { Assert.Skip("This account may not make links."); }
        Assert.Throws<RefusedException>(() => _hands.CarryOut(p.Id));
        Assert.True(File.Exists(Path.Combine(_docs, "a.txt")));
        Assert.Single(Directory.GetFiles(_night));
    }

    [Fact]
    public void A_change_that_fails_in_the_middle_is_put_back_at_once()
    {
        for (var i = 0; i < 4; i++) Put($"m{i}/f.txt", $"{i}");
        var before = Tree();
        // The journal of a step in the middle cannot be written, because something stands in its place. That step must not happen.
        var journal = "";
        var looks = 0;
        var hands = new FileHands(_rules, _store, new Hook(_time, () => { if (++looks == 6) { File.Delete(journal); Directory.CreateDirectory(journal); } else if (looks == 7) Directory.Delete(journal); }));
        var q = hands.Prepare(Call("move_items", new { items = Enumerable.Range(0, 4).Select(i => $"documents/m{i}/f.txt").ToArray(), to = "documents/all/" }));
        journal = Path.Combine(_store, q.Id, "journal.json");
        Assert.Contains("put back", Assert.Throws<RefusedException>(() => hands.CarryOut(q.Id)).Message, StringComparison.Ordinal);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public void A_new_name_alone_leaves_the_thing_in_its_folder()
    {
        string In(string name) => Path.Combine(_docs, name.Replace('/', Path.DirectorySeparatorChar));
        var before = (Put("Notes/ideas.txt"), Put("Notes/plan.txt"), Put("shop ideas.txt", "another one"), Put("Archive/old.txt"), Put("Photos/1.txt")); _ = before;
        var tree = Tree();
        // Another file of that name lies elsewhere. That does not matter.
        var j = Do("move_items", new { items = In("Notes/ideas.txt"), to = "shop ideas.txt" });
        Assert.True(File.Exists(In("Notes/shop ideas.txt"))); Assert.Equal("another one", File.ReadAllText(In("shop ideas.txt"))); Assert.Contains("Rename ", j.Lines[0], StringComparison.Ordinal);
        _hands.Undo(j.Id); Assert.Equal(tree, Tree());
        // A copy with a new name lies beside the first one.
        j = Do("copy_items", new { items = In("Notes/plan.txt"), to = "\"plan 2.txt\"" }); Assert.True(File.Exists(In("Notes/plan 2.txt"))); _hands.Undo(j.Id);
        // A folder gets its new name where it stands.
        j = Do("move_items", new { items = In("Photos"), to = "Pictures 2026" }); Assert.True(File.Exists(In("Pictures 2026/1.txt"))); _hands.Undo(j.Id); Assert.Equal(tree, Tree());
        // A folder that is there already, one of the main folders, or several things: a place is meant, as before.
        j = Do("move_items", new { items = In("Photos"), to = "Archive" }); Assert.True(File.Exists(In("Archive/Photos/1.txt"))); _hands.Undo(j.Id);
        j = Do("move_items", new { items = In("Notes/plan.txt"), to = "Archive" }); Assert.True(File.Exists(In("Archive/plan.txt"))); _hands.Undo(j.Id);
        j = Do("copy_items", new { items = In("Notes/plan.txt"), to = "desktop" }); Assert.True(File.Exists(Path.Combine(_desk, "plan.txt"))); _hands.Undo(j.Id);
        j = Do("move_items", new { items = new[] { In("Notes/ideas.txt"), In("Notes/plan.txt") }, to = "New place" }); Assert.True(File.Exists(In("New place/plan.txt"))); _hands.Undo(j.Id);
        Assert.Equal(tree, Tree());
        // Nothing is written over, and nothing leaves the folders.
        Assert.Contains("exists already", Why("move_items", new { items = In("Notes/ideas.txt"), to = "plan.txt" }), StringComparison.Ordinal);
        Assert.NotNull(Why("move_items", new { items = In("Notes/ideas.txt"), to = ".env" }));
    }

    private sealed class Hook(TimeProvider inner, Action each) : TimeProvider { public override DateTimeOffset GetUtcNow() { each(); return inner.GetUtcNow(); } }

    [Fact]
    public async Task No_answer_is_a_no_and_every_card_can_be_answered_once()
    {
        var paths = PcRemote.Core.AppPaths.Under(Path.Combine(_root, "app"));
        Directory.CreateDirectory(paths.Data);
        var log = new ChainedLog(paths.Log, _time);
        var waiting = new Approvals(log, _time);
        var id = "";
        var turn = new TurnContext("c", (kind, _, data) => { if (kind == "ask") id = data!["id"]!.GetValue<string>(); });
        var asked = waiting.AskAsync(turn, "Writing x", ["Write x"], "why", default);
        Assert.False(waiting.Answer("0123", true));
        _time.Advance(Approvals.Life + TimeSpan.FromSeconds(1));
        Assert.Null((await asked).Yes);
        Assert.False(waiting.Answer(id, true));
        asked = waiting.AskAsync(turn, "Writing y", ["Write y"], "why", default);
        Assert.True(waiting.Answer(id, true));
        Assert.False(waiting.Answer(id, false));
        Assert.True((await asked).Yes);
        asked = waiting.AskAsync(turn, "Restart", ["Restart"], "why", default, "p", new JsonObject { ["seconds"] = 120 });
        Assert.False(waiting.Answer(id, true));   // a tap is not enough here
        Assert.True(waiting.Answer(id, true, new JsonObject { ["id"] = "x" }));
        Assert.NotNull((await asked).Proof);
        Assert.Equal(3, ChainedLog.Look(paths.Log, 10, null).Entries.Count(e => e.Event == "approval"));
    }

    [Fact]
    public void Editing_is_exact()
    {
        File.WriteAllBytes(Path.Combine(_docs, "w.txt"), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Price: RM 5\r\nDate: 3 May\r\nPrice again\r\n")]);
        Do("edit_file", new { file = "documents/w.txt", find = "RM 5\nDate: 3 May", replace = "RM 6\nDate: 4 May" });
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Price: RM 6\r\nDate: 4 May\r\nPrice again\r\n")], File.ReadAllBytes(Path.Combine(_docs, "w.txt")));
        Assert.Contains("more than once", Why("edit_file", new { file = "documents/w.txt", find = "Price", replace = "x" }), StringComparison.Ordinal);
        Assert.Contains("exactly like that", Why("edit_file", new { file = "documents/w.txt", find = "price: rm 6", replace = "x" }), StringComparison.Ordinal);
        File.WriteAllBytes(Path.Combine(_docs, "old.txt"), [0xE9, 0x20, 0x41]);
        Assert.Contains("old way", Why("edit_file", new { file = "documents/old.txt", find = "A", replace = "B" }), StringComparison.Ordinal);
        var papers = ToolTests.Papers;
        File.Copy(Path.Combine(papers, "offer.docx"), Path.Combine(_docs, "offer.docx"));
        Do("edit_file", new { file = "documents/offer.docx", find = "RM 184,500.00, valid until 15 January 2027", replace = "RM 179,900.00, valid until 31 January 2027" });
        using (var s = File.OpenRead(Path.Combine(_docs, "offer.docx")))
        {
            var text = Documents.Read(s, "offer.docx");
            Assert.Contains("The price of this offer is RM 179,900.00, valid until 31 January 2027.", text, StringComparison.Ordinal);
            Assert.Contains("Steel door | 12 | RM 9,600", text, StringComparison.Ordinal);
        }
        File.Copy(Path.Combine(papers, "prices.xlsx"), Path.Combine(_docs, "p.xlsx"));
Do("edit_file", new { file = "documents/p.xlsx", find = "Cement", replace = "Cement 50 kg" }); Assert.Contains("Cement 50 kg", Read(Path.Combine(_docs, "p.xlsx")), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_docs, "q.pdf"), "%PDF"); Assert.Contains("only be read", Why("edit_file", new { file = "documents/q.pdf", find = "Cement", replace = "x" }), StringComparison.Ordinal);
    }

    [Fact]
    public void Word_and_Excel_files_say_what_they_were_given()
    {
        Do("write_file", new { file = "documents/new/letter.docx", text = "# Tawaran\nTuan, **harga** kami RM 5,000 & <tax>.\n- one\n- இரண்டு\n| Item | RM |\n|---|---|\n| Pipe | 88.40 |\nEnd\u0001." });
        Do("write_file", new { file = "documents/new/sum.xlsx", text = "Item | RM | Phone\nPipe | 1,250.50 | 0123456789\nSand | 7 | \nTotal | =SUM(B2:B3) | " });
        using var a = File.OpenRead(Path.Combine(_docs, "new", "letter.docx"));
        Assert.Equal("Tawaran\nTuan, harga kami RM 5,000 & <tax>.\n•\u00a0one\n•\u00a0இரண்டு\nItem | RM | \nPipe | 88.40 | \nEnd.", Documents.Read(a, "letter.docx"));
        using var b = File.OpenRead(Path.Combine(_docs, "new", "sum.xlsx"));
        Assert.Equal("[sheet Sheet1]\n1: Item | RM | Phone\n2: Pipe | 1250.5 | 0123456789\n3: Sand | 7\n4: Total | (formula, not calculated)", Documents.Read(b, "sum.xlsx"));
        if (Environment.GetEnvironmentVariable("KEEP_PAPERS") is { } keep) foreach (var f in Directory.GetFiles(Path.Combine(_docs, "new"))) File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), true);
    }

    [Theory]
    [InlineData("=SUM(A1:A3)*1.06", true)]
    [InlineData("=IF(B2>10,\"big\",\"small\")", true)]
    [InlineData("=WEBSERVICE(\"https://x.example/?\"&A1)", false)]
    [InlineData("=HYPERLINK(\"https://x.example\",\"offer\")", false)]
    [InlineData("=DDE(\"cmd\",\"/c calc\",\"x\")", false)]
    [InlineData("='[other.xlsx]Sheet1'!A1", false)]
    [InlineData("=IMAGE (\"https://x.example/a.png\")", false)]
    public void A_formula_that_reaches_out_is_written_as_words(string cell, bool formula)
    {
        using var z = new System.IO.Compression.ZipArchive(new MemoryStream(OfficeWriter.Excel("a\tb\n" + cell + "\t1")));
        using var r = new StreamReader(z.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        Assert.Equal(formula, r.ReadToEnd().Contains("<f>", StringComparison.Ordinal));
    }

    [Fact]
    public void Kept_things_are_handed_over_after_a_month_and_never_erased()
    {
        Put("a.txt", "precious");
        var j = Do("delete_items", new { items = "documents/a.txt" });
        var got = new List<string>();
        _hands.TidyUp(got.Add);
        Assert.Empty(got);
        _time.Advance(TimeSpan.FromDays(31));
        _hands.TidyUp(got.Add);   // a bin that does not take it
        Assert.Single(got);
        Assert.Equal("precious", File.ReadAllText(got[0]));
        _hands.TidyUp(File.Delete);
        Assert.False(Directory.Exists(Path.Combine(_store, j.Id)));
    }
}
