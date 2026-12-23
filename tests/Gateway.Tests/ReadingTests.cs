using System.Net;
using System.Text;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

public sealed class ReadingTests
{
    // Copied from the real file on the PC on 22 December 2026.
    private const string Real = """
        { "time": "2026-12-22T03:59:43.202Z", "started": "2026-12-22T01:05:16.197Z", "pid": 13232, "kit_version": "0.4.5", "loops": 10,
          "current": { "id": "exam-hard-qwen3.5-9b-v5-n600-s821-k045-r3", "type": "exam", "model": "qwen3.5:9b", "done": 6, "total": 600 },
          "note": "working", "free_memory_gb": 42.5, "gpu_temp_c": 61, "gpu_temp_max_c": 64, "gpu_temp_max_at": "2026-12-22T02:13:19.572Z" }
        """;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_real_heartbeat_is_read_right()
    {
        var s = NightStatus.ParseHeartbeat(Encoding.UTF8.GetBytes(Real), Now);
        Assert.Null(s.Problem);
        Assert.Equal(("working", "qwen3.5:9b", 6, 600, 61.0, 64.0), (s.Note!, s.Model!, s.Done!.Value, s.Total!.Value, s.GpuTempC!.Value, s.GpuTempMaxC!.Value));
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 3, 59, 43, 202, TimeSpan.Zero), s.BeatAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"time\": \"2026-12-22T03")]
    [InlineData("[]")]
    [InlineData("null")]
    public void A_half_written_heartbeat_is_no_drama(string text) => Assert.NotNull(NightStatus.ParseHeartbeat(Encoding.UTF8.GetBytes(text), Now).Problem);

    [Fact]
    public void A_heartbeat_with_other_shapes_does_not_break_it()
    {
        var s = NightStatus.ParseHeartbeat("""{"time":5,"current":null,"note":{"a":1},"gpu_temp_c":"hot"}"""u8.ToArray(), Now);
        Assert.Null(s.Problem);
        Assert.Null(s.BeatAt);
        Assert.Null(s.GpuTempC);
    }

    [Fact]
    public async Task Following_the_worker_never_costs_it_a_heartbeat()
    {
        var folder = Directory.CreateTempSubdirectory("pcr-watch-").FullName;
        var file = Path.Combine(folder, "HEARTBEAT.json");
        File.WriteAllText(file, Real);
        using var stop = new CancellationTokenSource();
        var whole = 0;
        // A thread of its own that has begun before the writing does. On a busy machine it came only when all was over.
        using var began = new ManualResetEventSlim();
        var reader = Task.Factory.StartNew(() =>
        {
            var watch = new HeartbeatWatch(file);
            began.Set();
            while (!stop.IsCancellationRequested) if (watch.Look(Now).Note == "working") whole++;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        began.Wait(TimeSpan.FromSeconds(60));
        for (var i = 0; i < 3000; i++)
        {
            // The worker's own way: swap a new file in, and if that is refused, write it plainly. The plain write may never fail.
            File.WriteAllText(file + ".tmp", Real);
            try { File.Move(file + ".tmp", file, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { File.WriteAllText(file, Real); }
        }
        await stop.CancelAsync();
        await reader;
        Assert.True(whole > 0);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void The_watch_reads_only_when_there_is_something_new_and_says_when_there_is_nothing()
    {
        var folder = Directory.CreateTempSubdirectory("pcr-watch-").FullName;
        var file = Path.Combine(folder, "HEARTBEAT.json");
        var watch = new HeartbeatWatch(file);
        Assert.Equal("No heartbeat file was found.", watch.Look(Now).Problem);
        File.WriteAllText(file, Real);
        Assert.Equal(6, watch.Look(Now).Done);
        var written = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, Real.Replace("\"done\": 6", "\"done\": 7", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(file, written);
        Assert.Equal(6, watch.Look(Now.AddSeconds(10)).Done);
        File.SetLastWriteTimeUtc(file, written.AddSeconds(5));
        var s = watch.Look(Now.AddSeconds(20));
        Assert.Equal((7, Now.AddSeconds(20)), (s.Done!.Value, s.ReadAt)); Assert.Null(s.JobsAt); Assert.False(watch.News());
        // The list of jobs is seen in the folder and never opened.
        var jobs = Path.Combine(folder, "JOBS.json");
        using (var alone = new FileStream(jobs, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) { alone.WriteByte(1); alone.Flush(); Assert.True(watch.News()); Assert.NotNull(watch.Look(Now).JobsAt); }
        File.SetLastWriteTimeUtc(jobs, written); Assert.True(watch.News());
        Assert.Equal((7, new DateTimeOffset(written)), (watch.Look(Now).Done!.Value, watch.Look(Now).JobsAt)); Assert.False(watch.News());
        File.Delete(jobs); Assert.True(watch.News()); Assert.Null(watch.Look(Now).JobsAt);
        Directory.Delete(folder, true);
        Assert.Equal("No heartbeat file was found.", watch.Look(Now).Problem); Assert.True(new HeartbeatWatch(file).News() == false);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5060 Ti, 61, 97, 6900, 8151, 120.53\r\n", 61.0, 8151.0)]
    [InlineData("NVIDIA GeForce RTX 5060 Ti, [N/A], 97, 6900, 8151, [N/A]", null, 8151.0)]
    public void The_card_is_read_right(string output, double? temp, double? total)
    {
        var gpu = Machine.ParseGpu(output)!;
        Assert.Equal(temp, gpu.TempC);
        Assert.Equal(total, gpu.TotalMiB);
    }

    [Theory]
    [InlineData("")]
    [InlineData("No devices were found")]
    [InlineData("a,b,c")]
    public void Other_answers_from_the_card_are_not_guessed_at(string output) => Assert.Null(Machine.ParseGpu(output));

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("100.128.0.1", false)]
    [InlineData("100.63.255.255", false)]
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("FD7A:115C:A1E0::1", true)]
    [InlineData("fd7a:115c:a1e1::1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("100.64.1", false)]
    [InlineData("0100.64.0.1", false)]
    [InlineData("100.64.0.1:80", false)]
    [InlineData("fd7a:115c:a1e0::1%eth0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_private_network_addresses_count(string? text, bool ok) => Assert.Equal(ok, TailnetAddress.TryParse(text, out _));

    [Fact]
    public void The_device_list_from_Tailscale_is_read()
    {
        var note = TailnetNote.Parse("""{"Self":{"ID":"s","TailscaleIPs":["100.64.0.5"]},"Peer":{"nodekey:a":{"ID":"n1","HostName":"iPhone","OS":"iOS","TailscaleIPs":["100.101.102.103","fd7a:115c:a1e0::9"]},"nodekey:b":{"ID":"n2","TailscaleIPs":null}}}""", Now)!;
        Assert.Equal("iPhone", Assert.Single(note.Devices).Name);
        Assert.Null(TailnetNote.Parse("oops", Now));
        Assert.Empty(TailnetNote.Parse("""{"Peer":null}""", Now)!.Devices);
        Assert.Null(note.KeyEnds);
        var ending = TailnetNote.Parse("""{"Self":{"ID":"s","KeyExpiry":"2027-06-20T08:00:00Z"},"Peer":{"nodekey:a":{"ID":"n1","TailscaleIPs":["100.101.102.103"],"KeyExpiry":"2027-06-21T08:00:00Z"}}}""", Now)!;
        Assert.Equal((new DateTimeOffset(2027, 6, 20, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 21, 8, 0, 0, TimeSpan.Zero)), (ending.KeyEnds, ending.Devices[0].KeyEnds));
    }

    [Fact]
    public void A_sign_in_that_runs_out_is_told_three_weeks_before()
    {
        var root = Directory.CreateTempSubdirectory("pcr-notice-").FullName;
        var paths = AppPaths.Under(root); Directory.CreateDirectory(paths.Data); Directory.CreateDirectory(paths.Inbox);
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now);
        IReadOnlyList<string> With(DateTimeOffset? pc, DateTimeOffset? phone)
        {
            File.WriteAllBytes(paths.TailnetInbox, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new TailnetNote(Now, [new TailnetDevice("n1", "iPhone", "iOS", ["100.101.102.103"]) { KeyEnds = phone }]) { KeyEnds = pc }, CoreJson.Default.TailnetNote));
            return new Notices(paths, time).Read();
        }
        File.WriteAllBytes(paths.Phone, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Phone { CredentialId = [1], PublicKey = [1], SignCount = 0, UserHandle = [1], Addresses = ["100.101.102.103"], DeviceName = "x", Synced = false, AddedAt = Now }));
        Assert.Empty(With(null, null)); Assert.Empty(With(Now.AddDays(22), Now.AddDays(100)));
        Assert.Contains("This PC's sign-in", Assert.Single(With(Now.AddDays(20), null)), StringComparison.Ordinal);
        Assert.Contains("This phone's sign-in", Assert.Single(With(null, Now.AddDays(3))), StringComparison.Ordinal);
        time.Advance(TimeSpan.FromMinutes(11)); Assert.Empty(new Notices(paths, time).Read());
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Many_looks_at_once_cost_one_measurement()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => rig.Send("GET", "/api/status", cookie: cookie)));
        Assert.Equal(1, rig.Machine.Reads);
        rig.Time.Advance(Telemetry.Fresh);
        await rig.Send("GET", "/api/status", cookie: cookie);
        Assert.Equal(2, rig.Machine.Reads);
    }

    [Fact]
    public async Task Nothing_is_measured_while_nobody_looks()
    {
        await using var rig = await Rig.StartAsync();
        rig.Time.Advance(TimeSpan.FromHours(5));
        await rig.Send("GET", "/");
        Assert.Equal(0, rig.Machine.Reads);
    }

    [Fact]
    public async Task The_worker_status_reaches_the_phone()
    {
        await using var rig = await Rig.StartAsync();
        using var phone = new SoftPhone();
        var cookie = await rig.AddPhone(phone);
        Assert.NotNull((await rig.Send("GET", "/api/status", cookie: cookie)).Body!["nightProblem"]);
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        File.WriteAllBytes(rig.Paths.NightInbox, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            NightStatus.ParseHeartbeat(Encoding.UTF8.GetBytes(Real), Now), CoreJson.Default.NightStatus));
        var seen = await rig.Send("GET", "/api/status", cookie: cookie);
        Assert.Equal(6, seen.Body!["night"]!["done"]!.GetValue<int>());
        // A helper that stopped must not look like a worker that stopped.
        rig.Time.Advance(TimeSpan.FromMinutes(2));
        seen = await rig.Send("GET", "/api/status", cookie: cookie);
        Assert.Null(seen.Body!["night"]);
        Assert.Contains("helper", seen.Body!["nightProblem"]!.GetValue<string>(), StringComparison.Ordinal);
        rig.Time.Advance(TimeSpan.FromSeconds(10));
        File.WriteAllText(rig.Paths.NightInbox, "{ broken");
        var r = await rig.Send("GET", "/api/status", cookie: cookie);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Null(r.Body!["night"]);
    }

    [Theory]
    [InlineData("PC.tail1234.ts.net", "a@b.c", 47817)]
    [InlineData("localhost", "a@b.c", 47817)]
    [InlineData("pc.tail1234.ts.net.", "a@b.c", 47817)]
    [InlineData("pc.tail1234.ts.net/x", "a@b.c", 47817)]
    [InlineData("pc.tail1234.ts.net", " ", 47817)]
    [InlineData("pc.tail1234.ts.net", "a@b.c", 80)]
    public void Bad_settings_stop_the_start(string host, string login, int port) =>
        Assert.Throws<InvalidDataException>(() => new GatewayConfig { Host = host, OwnerLogin = login, Port = port }.Check());
}
