using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>The real supervisor and the real pipe, with a stand-in for llama-server that does as its script says.</summary>
public sealed class BrainTests : IAsyncDisposable
{
    private sealed class Card : IMachine
    {
        public double Used = 500;
        public Task<double?> CpuAsync(CancellationToken cancel) => Task.FromResult<double?>(1);
        public (long Total, long Free)? Memory() => null;
        public Task<(GpuStatus? Gpu, string? Problem)> GpuAsync(CancellationToken cancel) => Task.FromResult<(GpuStatus?, string?)>((new GpuStatus("card", 40, 1, Used, 8151, 20), null));
    }

    private static readonly string Exe = Find();
    private static string Find()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(d.FullName, "tests", "Stage"))) d = d.Parent!;
        return Path.Combine(d.FullName, "tests", "Stage", "bin", "Release", "net10.0", OperatingSystem.IsWindows() ? "PcRemote.Stage.exe" : "PcRemote.Stage");
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pcr-brain-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly Card _card = new();
    private readonly Lanes _lanes;
    private BrainService? _service;

    public BrainTests()
    {
        _paths = AppPaths.Under(_root);
        foreach (var d in new[] { _paths.Data, _paths.Inbox, _paths.Brain, _paths.BrainLog }) Directory.CreateDirectory(d);
        _lanes = new Lanes(_paths, _time);
        Worker("working");
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is not null) await _service.StopAsync(default);
        _service?.Dispose();
        _lanes.Dispose();
        Rig.Sweep(_root);
    }

    private void Worker(string note) => AtomicFile.Write(_paths.NightInbox, JsonSerializer.SerializeToUtf8Bytes(new NightStatus { ReadAt = _time.GetUtcNow(), BeatAt = _time.GetUtcNow(), Note = note }, CoreJson.Default.NightStatus));
    private string Model(string name) => Path.Combine(_paths.Brain, name + ".json");
    private void Says(string name, string json) => Rig.Write(Model(name), json);
    private const string Simple = """{"rules":[{"if":".","say":"one two three four five six seven eight nine ten"}]}""";

    private async Task Start(bool main = false, bool small = true)
    {
        ModelSettings Of(string n, bool card) => new() { Name = n, Exe = Exe, Model = Model(n), Card = card, NeedMiB = card ? 6000 : 0 };
        File.WriteAllBytes(_paths.BrainSettings, JsonSerializer.SerializeToUtf8Bytes(new BrainSettings { Small = small ? Of("small", false) : null, Main = main ? Of("main", true) : null }, GatewayJson.Default.BrainSettings));
        _service = new BrainService(_paths, _card, _time, NullLogger<BrainService>.Instance);
        await _service.StartAsync(default);
        for (var i = 0; ; i++)
        {
            try { await _lanes.StateAsync(default); return; }
            catch (ModelException) when (i < 50) { await Task.Delay(50); }
        }
    }

    private async Task<string> State(string which) => (await _lanes.StateAsync(default))![which]!["state"]!.GetValue<string>();
    private async Task Until(string which, string state)
    {
        var w = Stopwatch.StartNew();
        while (await State(which) != state) { Assert.True(w.Elapsed < TimeSpan.FromSeconds(20), $"{which} is {await State(which)}, not {state}"); await Task.Delay(50); }
    }

    private static async Task<string> Write(IBrain b, string question = "hello")
    {
        var all = "";
        await foreach (var w in b.WriteAsync(new ModelAsk(Prompt.System("s"), new StringBuilder().User(question).Answer(), null, 100, 0), default)) all += w;
        return all;
    }

    private async Task<(TurnContext Turn, List<string> Events)> Talk(string question = "hello")
    {
        var events = new List<string>();
        var turn = new TurnContext("c", (kind, text, _) => { lock (events) events.Add(kind + ":" + text); });
        await new Talker(_lanes, _time).WorkAsync(turn, [new ChatLine(1, "you", question, default, null)], default);
        return (turn, events);
    }

    [Fact]
    public async Task It_wakes_answers_keeps_its_key_secret_and_goes_to_sleep()
    {
        Says("small", """{"slowStartMs":700,"rules":[{"if":"hello","say":"Good day to you."}]}""");
        await Start();
        Assert.Equal("Off", await State("small"));
        var told = new List<string>();
        var brain = await _lanes.PickAsync(true, told.Add, default);
        Assert.Single(told);
        Assert.False(brain.IsMain);
        Assert.Equal("Good day to you.", await Write(brain));

        var secret = (await Pipe.AskAsync(_paths.Pipe("brain"), "status", [], TimeSpan.FromSeconds(5), "x", default))!["small"]!;
        var (key, port) = (secret["key"]!.GetValue<string>(), secret["port"]!.GetValue<int>());
        Assert.DoesNotContain(key, File.ReadAllText(Model("small") + ".arguments"), StringComparison.Ordinal);
        Assert.Contains("--host 127.0.0.1", File.ReadAllText(Model("small") + ".arguments"), StringComparison.Ordinal);
        var shown = (await _lanes.StateAsync(default))!.ToJsonString();
        Assert.DoesNotContain(key, shown, StringComparison.Ordinal);
        Assert.DoesNotContain("port", shown, StringComparison.Ordinal);
        using var http = new HttpClient();
        var e = await Assert.ThrowsAsync<ModelException>(() => Write(new LlamaBrain(http, "x", false, port, "wrong key", 1000)));
        Assert.Contains("401", e.Message, StringComparison.Ordinal);

        _time.Advance(BrainService.IdleLimit + TimeSpan.FromMinutes(1));
        await Until("small", "Off");
        await Assert.ThrowsAsync<ModelException>(() => Write(new LlamaBrain(http, "x", false, port, key, 1000)));
        Assert.Equal("Good day to you.", await Write(await _lanes.PickAsync(true, _ => { }, default)));
    }

    [Fact]
    public async Task A_broken_model_says_so_rests_after_three_tries_and_recovers()
    {
        Says("small", """{"badModel":true,"rules":[]}""");
        await Start();
        for (var i = 0; i < 3; i++)
        {
            var e = await Assert.ThrowsAsync<ModelException>(() => _lanes.PickAsync(true, _ => { }, default));
            Assert.Contains("could not be loaded", e.Message, StringComparison.Ordinal);
        }
        Assert.Contains("could not be loaded", File.ReadAllText(Path.Combine(_paths.BrainLog, "small-last-fault.log")), StringComparison.Ordinal);
        Says("small", Simple);
        await Assert.ThrowsAsync<ModelException>(() => _lanes.PickAsync(true, _ => { }, default));   // it rests now
        _time.Advance(TimeSpan.FromMinutes(6));
        Assert.StartsWith("one two", await Write(await _lanes.PickAsync(true, _ => { }, default)), StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_that_leave_something_out_get_sound_values()
    {
        var s = JsonSerializer.Deserialize("""{"small":{"name":"a","exe":"b","model":"c"}}""", GatewayJson.Default.BrainSettings)!.Small!;
        Assert.Equal((16384, 4, false, 0, 0), (s.Context, s.Threads, s.Card, s.NeedMiB, s.Extra.Length));
    }

    [Fact]
    public async Task A_missing_model_file_is_named()
    {
        await Start();
        var e = await Assert.ThrowsAsync<ModelException>(() => _lanes.PickAsync(true, _ => { }, default));
        Assert.Contains("missing", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_server_dies_in_the_middle_the_answer_starts_again()
    {
        Says("small", """{"delayMs":150,"rules":[{"if":".","say":"half of an answer that never ends","dieAfter":3}]}""");
        await Start();
        var talk = Talk();
        await Task.Delay(100);
        while (!File.Exists(Model("small") + ".asked")) await Task.Delay(20);
        Says("small", Simple);
        var (turn, events) = await talk;
        Assert.Equal("one two three four five six seven eight nine ten", turn.Answer.ToString());
        Assert.Contains("clear:", events);
        // And when it dies every time, it ends with an honest word instead of going round for ever.
        Says("small", """{"rules":[{"if":".","say":"half of an answer that never ends","dieAfter":3}]}""");
        var e = await Assert.ThrowsAsync<ModelException>(() => Talk());
        // It may also be gone before it says its first word.
        Assert.Matches("stopped in the middle of its answer|did not answer", e.Message);
    }

    [Fact]
    public async Task A_refused_question_is_not_asked_again()
    {
        Says("small", """{"rules":[{"if":".","say":"","status":400}]}""");
        await Start();
        var e = await Assert.ThrowsAsync<ModelException>(() => Talk());
        Assert.Contains("too long", e.Message, StringComparison.Ordinal);
        Assert.Single(File.ReadAllLines(Model("small") + ".asked"));
    }

    [Fact]
    public async Task The_main_brain_works_only_while_the_worker_is_stopped_and_leaves_at_once()
    {
        Says("small", Simple);
        Says("main", """{"delayMs":200,"rules":[{"if":".","say":"a b c d e f g h i j k l m n o p q r s t u v w x y z a b c d e f g h i j k l m n o p q r s t u v w x y z"}]}""");
        await Start(main: true);
        Assert.False((await _lanes.PickAsync(true, _ => { }, default)).IsMain);
        Assert.Equal("Off", await State("main"));
        Assert.Contains("worker", (await _lanes.StateAsync(default))!["why"]!.GetValue<string>(), StringComparison.Ordinal);

        Worker("stopped: a STOP file is present");
        _card.Used = 4000;   // another program holds the card
        Assert.False((await _lanes.PickAsync(true, _ => { }, default)).IsMain);
        Assert.Contains("Another program", (await _lanes.StateAsync(default))!["why"]!.GetValue<string>(), StringComparison.Ordinal);

        _card.Used = 500;
        await _lanes.PickAsync(true, _ => { }, default);
        await Until("main", "Ready");
        Assert.True((await _lanes.PickAsync(true, _ => { }, default)).IsMain);

        // The worker comes back in the middle of an answer: the card is free within seconds and the small brain finishes the job.
        var talk = Talk();
        while (!File.Exists(Model("main") + ".asked")) await Task.Delay(20);
        await Task.Delay(500);
        var w = Stopwatch.StartNew();
        Worker("working");
        await Until("main", "Off");
        Assert.InRange(w.Elapsed.TotalSeconds, 0, 6);
        var (turn, events) = await talk;
        Assert.Equal(("small", "one two three four five six seven eight nine ten"), (turn.Brain, turn.Answer.ToString()));
        Assert.Contains(events, e => e.StartsWith("state:The graphics card is needed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_is_always_the_same_is_read_once_ahead_of_the_first_question()
    {
        Says("small", Simple);
        await Start();
        using var telemetry = new Telemetry(_card, _paths, _time);
        using var chats = new ChatStore(_paths, _time, NullLogger<ChatStore>.Instance);
        var (log, tools, trust) = (new ChainedLog(_paths.Log, _time), new Toolbox(_paths, telemetry), new Trust(_paths));
        var agent = new Agent(_lanes, new Talker(_lanes, _time), new Doer(tools, new Approvals(log, _time), trust, new Undoer(chats, tools, trust, log), log), _time);
        await agent.WakeAsync(default);
        await agent.WakeAsync(default);
        await Talk(); await Talk("again");
        var warmed = File.ReadAllLines(Model("small") + ".warmed").Select(l => JsonNode.Parse(l)!["prompt"]!.GetValue<string>()).ToList();
        Assert.Equal(4, warmed.Count);
        Assert.Equal(warmed.Count, warmed.Distinct().Count());
        Assert.Contains(Talker.Fixed, warmed);
        Assert.All(File.ReadAllLines(Model("small") + ".asked"), l => Assert.StartsWith(Talker.Fixed, JsonNode.Parse(l)!["prompt"]!.GetValue<string>(), StringComparison.Ordinal));
        // A server that was started anew has forgotten it.
        _time.Advance(BrainService.IdleLimit + TimeSpan.FromMinutes(1));
        await Until("small", "Off");
        await Talk();
        Assert.Equal(warmed.Count + 1, File.ReadAllLines(Model("small") + ".warmed").Length);
    }

    [Fact]
    public async Task The_owner_can_take_the_card_back()
    {
        Says("small", Simple); Says("main", Simple);
        Worker("stopped: a STOP file is present");
        await Start(main: true);
        await _lanes.PickAsync(true, _ => { }, default);
        await Until("main", "Ready");
        await _lanes.LeaveCardAsync(default);
        Assert.Equal("Off", await State("main"));
        Assert.False((await _lanes.PickAsync(true, _ => { }, default)).IsMain);
        await Task.Delay(500);
        Assert.Equal("Off", await State("main"));
        _time.Advance(BrainService.HandsOff + TimeSpan.FromMinutes(1));
        Worker("stopped: a STOP file is present");
        await _lanes.PickAsync(true, _ => { }, default);
        await Until("main", "Ready");
    }

    [Fact]
    public async Task Without_a_model_or_without_the_service_the_reason_is_clear()
    {
        Assert.Contains("not running", (await Assert.ThrowsAsync<ModelException>(() => _lanes.PickAsync(true, _ => { }, default))).Message, StringComparison.Ordinal);
        await Start(small: false);
        Assert.Contains("No AI model", (await Assert.ThrowsAsync<ModelException>(() => _lanes.PickAsync(true, _ => { }, default))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_left_running_when_the_service_ends()
    {
        Says("small", Simple);
        await Start();
        await _lanes.PickAsync(true, _ => { }, default);
        await _service!.StopAsync(default);
        Assert.DoesNotContain(Process.GetProcessesByName("PcRemote.Stage"), p => { try { return p.StartInfo is not null && File.Exists($"/proc/{p.Id}/cmdline") && File.ReadAllText($"/proc/{p.Id}/cmdline").Contains(_root, StringComparison.Ordinal); } catch (InvalidOperationException) { return false; } });
    }
}
