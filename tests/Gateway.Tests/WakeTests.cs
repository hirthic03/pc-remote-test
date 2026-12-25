using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>Whoever keeps DeepSeek awake must let go of the graphics card in every case. The program it steers is a stand-in here that misbehaves on order.</summary>
public sealed class WakeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcr-wake-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
    private readonly AppPaths _paths;
    public WakeTests() { _paths = AppPaths.Under(_root); Directory.CreateDirectory(_paths.Inbox); Worker("stopped"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_root, true); return; } catch (IOException) when (i < 40) { Thread.Sleep(100); } }

    private void Worker(string note, TimeSpan? beatAgo = null, TimeSpan? readAgo = null, string? problem = null, TimeSpan? jobsAgo = null) =>
        // Swapped in as a whole, as the real helper does it. Written in place, the file is empty for a moment, and then nobody knows.
        AtomicFile.Write(_paths.NightInbox, JsonSerializer.SerializeToUtf8Bytes(new { readAt = _time.GetUtcNow() - (readAgo ?? default), beatAt = problem is null ? _time.GetUtcNow() - (readAgo ?? default) - (beatAgo ?? default) : (DateTimeOffset?)null, jobsAt = _time.GetUtcNow() - jobsAgo, note, problem }));

    /// <summary>Time goes on, and the worker's helper goes on writing. It writes first: between the two the keeper may look, and an old sign of life means that nobody knows.</summary>
    private void Pass(int seconds)
    {
        for (var left = seconds; left > 0; left -= 30) { var step = TimeSpan.FromSeconds(Math.Min(left, 30)); Worker("stopped", readAgo: -step); _time.Advance(step); }
    }

    /// <summary>A small program in the words of think.mjs. What it does with an order is told in JavaScript.</summary>
    private DeepKeeper Keeper(string onWake, string onSleep = "say({state:'asleep'})", string onLook = "say({look:{model:'a/DeepSeek-V4.1-Flash-1214'}})", string? program = null)
    {
        var file = Path.Combine(_root, "p.mjs");
        Rig.Write(file, $$"""
            import { writeFileSync } from 'node:fs'; import { createInterface } from 'node:readline';
            writeFileSync({{JsonSerializer.Serialize(Path.Combine(_root, "pid"))}}, String(process.pid));
            let order = 0; const say = (o) => process.stdout.write((typeof o === 'string' ? o : JSON.stringify(o.state ? { ...o, n: order } : o)) + '\n'); say({ state: 'asleep' });
            createInterface({ input: process.stdin }).on('line', (l) => { const o = JSON.parse(l); if (o.n) order = o.n; if (o.do === 'wake') { {{onWake}} } if (o.do === 'sleep') { {{onSleep}} } if (o.do === 'look') { {{onLook}} } }).on('close', () => process.exit(0));
            """);
        return new DeepKeeper(_paths, program ?? "node", [file], _time, NullLogger.Instance) { Beat = TimeSpan.FromMilliseconds(40), SleepLimit = TimeSpan.FromSeconds(1) };
    }
    private const string Awake = "say({state:'waking'}); say({state:'awake',model:'a/DeepSeek-V4.1-Flash-1214',port:5000,key:'k',context:4096})";
    private static JsonObject Keep(int seconds) => new() { ["want"] = "DeepSeek", ["keep"] = seconds };
    private static async Task<JsonObject> Until(DeepKeeper k, string state)
    {
        for (var i = 0; i < 400; i++) { var s = await k.AskAsync("deep-state", [], default); if (s["state"]!.GetValue<string>() == state) return s; await Task.Delay(25); }
        throw new TimeoutException((await k.AskAsync("deep-state", [], default)).ToJsonString());
    }
    private bool Running() { try { using var p = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(_root, "pid")), System.Globalization.CultureInfo.InvariantCulture)); return !p.HasExited; } catch (ArgumentException) { return false; } }

    [Fact]
    public async Task It_stays_awake_as_long_as_it_is_needed_and_not_longer()
    {
        using var k = Keeper(Awake);
        await k.AskAsync("deep-wake", Keep(90), default);
        Assert.Equal((5000, "k"), ((await Until(k, "awake"))["port"]!.GetValue<int>(), (await Until(k, "awake"))["key"]!.GetValue<string>()));
        Pass(80); await k.AskAsync("deep-state", Keep(90), default);
        Pass(80); await Task.Delay(300); await Until(k, "awake");
        // The gateway is gone, or it forgot. Nobody asks any more.
        Pass(20); await Until(k, "asleep");
        // Not used for a while: then the small program ends too, and the next wake starts it again.
        for (var i = 0; i < 100 && Running(); i++) { Pass(60); await Task.Delay(50); }
        Assert.False(Running());
        await k.AskAsync("deep-wake", Keep(90), default); await Until(k, "awake");
    }

    [Fact]
    public async Task The_worker_gets_the_card_at_once_also_without_the_gateway()
    {
        using var k = Keeper(Awake);
        await k.AskAsync("deep-wake", Keep(3000), default); await Until(k, "awake");
        Worker("working");
        Assert.Equal("The Night worker is using the graphics card.", (await Until(k, "asleep"))["why"]!.GetValue<string>());
        Assert.Contains("Night", (await Assert.ThrowsAsync<PipeException>(() => k.AskAsync("deep-wake", Keep(90), default))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_program_that_does_not_listen_is_ended()
    {
        using var k = Keeper(Awake, onSleep: "");
        await k.AskAsync("deep-wake", Keep(90), default); await Until(k, "awake"); Assert.True(Running());
        await k.AskAsync("deep-sleep", [], default); await Until(k, "asleep");
        for (var i = 0; i < 100 && Running(); i++) await Task.Delay(50);
        Assert.False(Running());
        await k.AskAsync("deep-wake", Keep(90), default); await Until(k, "awake");
    }

    [Theory]
    [InlineData("process.exit(3)", "ended by itself")]
    [InlineData("say('nonsense'); say({state:'failed',code:'load',why:'The files are damaged.'})", "The files are damaged.")]
    public async Task A_program_that_fails_says_why_and_can_be_tried_again(string wake, string why)
    {
        using var k = Keeper(wake);
        await k.AskAsync("deep-wake", Keep(90), default);
        Assert.Contains(why, (await Until(k, "failed"))["why"]!.GetValue<string>(), StringComparison.Ordinal);
        await k.AskAsync("deep-wake", Keep(90), default); await Until(k, "failed");
    }

    [Fact]
    public async Task A_look_wakes_nothing_and_a_program_that_is_missing_is_named()
    {
        using var k = Keeper(Awake);
        var seen = await k.AskAsync("deep-look", [], default);
        Assert.Equal(("asleep", "a/DeepSeek-V4.1-Flash-1214"), (seen["state"]!.GetValue<string>(), seen["look"]!["model"]!.GetValue<string>()));
        using var gone = Keeper(Awake, program: Path.Combine(_root, "no-such-program"));
        Assert.Contains("could not be started", (await Assert.ThrowsAsync<PipeException>(() => gone.AskAsync("deep-wake", Keep(90), default))).Message, StringComparison.Ordinal);
        using var dies = Keeper(Awake, onLook: "process.exit(1)");
        Assert.Contains("ended by itself", (await dies.AskAsync("deep-look", [], default))["look"]!["why"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_who_ask_at_the_same_time_wake_it_once()
    {
        using var k = Keeper("globalThis.n = (globalThis.n ?? 0) + 1; say({state:'awake',model:'a/b',port:n,key:'k',context:4096})");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => k.AskAsync(i % 3 == 0 ? "deep-look" : "deep-wake", Keep(90), default)));
        Assert.Equal(1, (await Until(k, "awake"))["port"]!.GetValue<int>());
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => k.AskAsync(i % 2 == 0 ? "deep-sleep" : "deep-wake", Keep(90), default)));
        await k.AskAsync("deep-sleep", [], default); await Until(k, "asleep");
    }

    /// <summary>Seen on his PC on 24 December: 155 of 155 jobs done, the window still open, and nobody could use the card.</summary>
    [Theory]
    [InlineData("no job waiting", 30, 3600, true)] [InlineData("no job waiting (exam jobs are held: core tests failed)", 59, 90, true)] [InlineData("no job waiting", 30, null, true)]
    [InlineData("no job waiting", 30, 2, false)] [InlineData("no job waiting", 700, 2, true)] [InlineData("between jobs", 5, 3600, false)] [InlineData("checking the PC", 5, 3600, false)]
    [InlineData("a list could not be read this time: x", 5, 3600, false)] [InlineData("waiting for Ollama (no answer); job a is not charged; trouble 1 in a row; next try in 5 min", 5, 3600, false)] [InlineData("working", 5, 3600, false)]
    public void An_open_worker_without_a_job_leaves_the_card_until_it_gets_one(string note, int beatAgo, int? jobsAgo, bool free)
    {
        Worker(note, beatAgo: TimeSpan.FromSeconds(beatAgo), jobsAgo: jobsAgo is { } j ? TimeSpan.FromSeconds(j) : null);
        Assert.Equal(free, NightGuard.Why(_paths, _time.GetUtcNow()) is null);
        if (note.StartsWith("no job", StringComparison.Ordinal)) Assert.Null(NightGuard.Interrupted(_paths, _time.GetUtcNow()));
    }

    [Fact]
    public void A_worker_whose_work_is_over_holds_nothing_and_one_that_is_only_silent_does()
    {
        string? Why() => NightGuard.Why(_paths, _time.GetUtcNow());
        Worker("working"); Assert.Contains("is using", Why(), StringComparison.Ordinal); Assert.Contains("interrupted", NightGuard.Interrupted(_paths, _time.GetUtcNow()), StringComparison.Ordinal);
        Worker("stopped"); Assert.Null(Why());
        Worker("working", beatAgo: TimeSpan.FromMinutes(11)); Assert.Null(Why());
        // The helper is not running: then nothing is known, unless the work was over already.
        Worker("working", readAgo: TimeSpan.FromHours(3)); Assert.Contains("not known", Why(), StringComparison.Ordinal);
        Worker("stopped", readAgo: TimeSpan.FromHours(3)); Assert.Contains("not known", Why(), StringComparison.Ordinal);
        Worker("", problem: NightStatus.NoFile); Assert.Null(Why()); Assert.Null(NightGuard.Interrupted(_paths, _time.GetUtcNow()));
        Worker("", problem: NightStatus.NoFile, readAgo: TimeSpan.FromDays(9)); Assert.Null(Why());
        Worker("working", beatAgo: TimeSpan.FromHours(25), readAgo: TimeSpan.FromDays(9)); Assert.Null(Why());
        Worker("", problem: "The heartbeat file could not be read just now."); Assert.Contains("not known", Why(), StringComparison.Ordinal);
        Rig.Write(_paths.NightInbox, "{ half"); Assert.Contains("not known", Why(), StringComparison.Ordinal);
        File.Delete(_paths.NightInbox); Assert.Contains("not known", Why(), StringComparison.Ordinal);
        // It comes back one day: then it is first again at once.
        Worker("working"); Assert.Contains("is using", Why(), StringComparison.Ordinal);
    }
}
