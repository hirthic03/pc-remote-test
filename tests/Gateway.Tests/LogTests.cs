using System.Net;
using Microsoft.Extensions.Time.Testing;

namespace PcRemote.Gateway.Tests;

public sealed class LogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pcr-log-" + Guid.NewGuid().ToString("N"));
    private string LogFile => Path.Combine(_folder, "log.jsonl");
    public LogTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    private ChainedLog Filled(int lines)
    {
        var log = new ChainedLog(_folder, new FakeTimeProvider());
        for (var i = 0; i < lines; i++) log.Write("test", $"line {i}");
        return log;
    }

    [Fact]
    public void A_line_cut_off_by_a_full_disk_does_not_stop_the_log_for_ever()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pcr-log-" + Guid.NewGuid().ToString("N"));
        var log = new ChainedLog(folder, TimeProvider.System);
        log.Write("a", "one"); log.Write("b", "two");
        for (var i = 0; i < 3; i++)
        {
            File.AppendAllText(ChainedLog.FileIn(folder), """{"n":3,"at":"2026-12""");
            log.Write("c", "three");
        }
        var view = ChainedLog.Look(folder, 50, null);
        Assert.Null(view.Problem); Assert.Equal(["a", "b", "repair", "c", "repair", "c", "repair", "c"], view.Entries.Select(e => e.Event));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void It_goes_on_after_a_restart()
    {
        var head = Filled(3).Head;
        var again = new ChainedLog(_folder, new FakeTimeProvider());
        Assert.Equal(head, again.Head);
        again.Write("test", "after");
        Assert.Equal(4, new ChainedLog(_folder, new FakeTimeProvider()).Head.N);
    }

    [Theory]
    [InlineData("change")]
    [InlineData("remove")]
    [InlineData("swap")]
    [InlineData("add")]
    [InlineData("rubbish")]
    [InlineData("nulls")]
    [InlineData("empty line")]
    public void Any_tampering_is_found_at_the_start_and_shown_on_the_phone(string how)
    {
        Filled(6);
        var lines = File.ReadAllLines(LogFile).ToList();
        switch (how)
        {
            case "change": lines[2] = lines[2].Replace("line 2", "line X", StringComparison.Ordinal); break;
            case "remove": lines.RemoveAt(2); break;
            case "swap": (lines[2], lines[3]) = (lines[3], lines[2]); break;
            case "add": lines.Insert(3, lines[2]); break;
            case "rubbish": lines[2] = "{"; break;
            case "nulls": lines[2] = """{"n":3,"at":null,"event":null,"detail":null,"prev":null,"hash":null}"""; break;
            case "empty line": lines.Insert(2, ""); break;
        }
        File.WriteAllLines(LogFile, lines);
        Assert.Throws<LogUnavailableException>(() => new ChainedLog(_folder, new FakeTimeProvider()));
        Assert.NotNull(ChainedLog.Look(_folder, 50, null).Problem);
    }

    [Fact]
    public void A_change_while_it_runs_stops_the_next_line()
    {
        var log = Filled(6);
        File.WriteAllText(LogFile, File.ReadAllText(LogFile).Replace("line 2", "line two", StringComparison.Ordinal));
        Assert.NotNull(ChainedLog.Look(_folder, 50, null).Problem);
        Assert.Throws<LogUnavailableException>(() => log.Write("test", "next"));
        File.WriteAllLines(LogFile, File.ReadAllLines(LogFile).Take(1));
        Assert.Throws<LogUnavailableException>(() => log.Write("test", "next"));
        File.Delete(LogFile);
        Assert.Throws<LogUnavailableException>(() => log.Write("test", "next"));
    }

    [Theory]
    [InlineData("{\"n\":5,\"at\":\"2026-")]
    [InlineData("\0\0\0\0\0\0")]
    public void A_power_cut_in_the_middle_of_a_line_does_not_lock_the_owner_out(string half)
    {
        Filled(4);
        File.AppendAllText(LogFile, half);
        Assert.Null(ChainedLog.Look(_folder, 50, null).Problem);
        var log = new ChainedLog(_folder, new FakeTimeProvider());
        Assert.Equal(5, log.Head.N);
        var view = ChainedLog.Look(_folder, 50, 4);
        Assert.Null(view.Problem);
        Assert.Equal("repair", view.Entries[^1].Event);
    }

    [Fact]
    public async Task Two_programs_can_write_the_same_log_at_once()
    {
        Filled(1);
        await Task.WhenAll(Enumerable.Range(0, 2).Select(p => Task.Run(() =>
        {
            var log = new ChainedLog(_folder, new FakeTimeProvider());
            for (var i = 0; i < 60; i++)
            {
                log.Write("test", $"program {p}");
                Assert.Null(ChainedLog.Look(_folder, 5, null).Problem);
            }
        })));
        var view = ChainedLog.Look(_folder, 500, 1);
        Assert.Null(view.Problem);
        Assert.Equal(121, view.Count);
    }

    [Fact]
    public void A_log_cut_short_or_rewritten_is_caught_by_what_the_phone_remembers()
    {
        var known = Filled(6).Head;
        File.WriteAllLines(LogFile, File.ReadAllLines(LogFile).Take(4));
        var cut = new ChainedLog(_folder, new FakeTimeProvider());
        Assert.Null(ChainedLog.Look(_folder, 50, known.N).KnownHash);
        cut.Write("test", "other"); cut.Write("test", "story");
        Assert.Equal(known.N, cut.Head.N);
        Assert.NotEqual(known.Hash, ChainedLog.Look(_folder, 50, known.N).KnownHash);
    }

    [Fact]
    public void Two_different_lines_never_share_a_fingerprint()
    {
        Assert.NotEqual(ChainedLog.Fingerprint(1, "a", "bc", "d", "e"), ChainedLog.Fingerprint(1, "a", "b", "cd", "e"));
        Assert.NotEqual(ChainedLog.Fingerprint(1, "2:x", "", "", ""), ChainedLog.Fingerprint(1, "", "2:x", "", ""));
    }

    [Fact]
    public void Line_breaks_cannot_be_smuggled_in()
    {
        var log = Filled(0);
        log.Write("test", "one\n{\"n\":2}\r\ntwo\u0000");
        Assert.Single(File.ReadAllLines(LogFile));
    }

    [Fact]
    public async Task No_log_means_no_sign_in_but_closing_still_works()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        var file = Path.Combine(rig.Paths.Log, "log.jsonl");
        // A folder in the file's place makes every write fail, on Windows and on Linux.
        File.Move(file, file + ".aside");
        Directory.CreateDirectory(file);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.SignIn(phone)).Status);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.Send("POST", "/api/close", cookie: cookie)).Status);
        Assert.True(rig.Get<ClosedSign>().IsUp);
        Directory.Delete(file);
        File.Move(file + ".aside", file);
    }

    [Fact]
    public async Task A_broken_log_can_be_replaced_at_the_PC_and_the_old_one_is_kept()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        await rig.AddPhone(phone);
        await rig.DownAsync();
        var file = ChainedLog.FileIn(rig.Paths.Log);
        File.WriteAllText(file, "broken\n");
        await Assert.ThrowsAsync<LogUnavailableException>(() => rig.UpAsync());
        File.WriteAllText(rig.Paths.Closed, "{}");
        Assert.Equal(1, AtThePc.OpenDoor(rig.Paths));
        Assert.True(File.Exists(rig.Paths.Closed));
        File.Delete(rig.Paths.Closed);
        Assert.Equal(0, AtThePc.NewLog(rig.Paths));
        await rig.UpAsync();
        Assert.Equal(HttpStatusCode.OK, (await rig.SignIn(phone)).Status);
        Assert.Single(Directory.GetFiles(rig.Paths.Log, "set-aside-*.jsonl"));
    }
}
