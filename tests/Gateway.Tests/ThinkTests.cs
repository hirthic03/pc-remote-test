using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>The big model behind the chat, and the plain code that steps in when a model is stuck, silent or gone.</summary>
public sealed class ThinkTests : IDisposable
{
    [Theory]
    [InlineData("Should I sign the contract with Lion Lift?")]
    [InlineData("Is it worth it to hire a second engineer now?")]
    [InlineData("Compare the offers of Maju and Binaan Jaya and tell me which one is better for us")]
    [InlineData("What are the risks in the tenancy agreement?")]
    [InlineData("How can we win more customers next year?")]
    [InlineData("Give me advice on the pricing of the Buddy add-on")]
    [InlineData("Write a complaint to the contractor about the late work")]
    [InlineData("Why did we lose the hospital tender?")]
    [InlineData("What would happen if the tenant leaves early?")]
    [InlineData("Think really hard: what is wrong with this plan?")]
    [InlineData("Ask DeepSeek how much rent we pay")]
    [InlineData("Which offer would be better for the company?")]
    [InlineData("Draft a proposal for the clinic about our service")]
    [InlineData("What is the difference between the two quotations?")]
    [InlineData("Patutkah saya terima tawaran Maju?")]
    [InlineData("Bandingkan dua sebut harga itu")]
    [InlineData("Kenapa bil elektrik bulan ini tinggi?")]
    [InlineData("Apa risiko dalam kontrak ini?")]
    [InlineData("இந்த ஒப்பந்தத்தில் என்ன ஆபத்து?")]
    [InlineData("நான் இந்த வேலையை எடுக்க வேண்டுமா?")]
    public void A_question_that_needs_thought_is_known(string question) => Assert.True(Hard.Is(question));

    [Theory]
    [InlineData("When does the lift contract end?")]
    [InlineData("How much is the deposit in the tenancy agreement?")]
    [InlineData("What is the total that all customers owe us?")]
    [InlineData("Which customer has to pay first?")]
    [InlineData("Who is the contractor for the scaffolding?")]
    [InlineData("Is there a contract with the cleaning company?")]
    [InlineData("Find the contract with Lion Lift")]
    [InlineData("How hot is the graphics card?")]
    [InlineData("Rename plan.txt to old-plan.txt")]
    [InlineData("What is 8 percent of 12,450?")]
    [InlineData("Is the Night worker running?")]
    [InlineData("Show me the plan.xlsx file")]
    [InlineData("Which offer is cheaper?")]
    [InlineData("What date is today?")]
    [InlineData("hello")]
    [InlineData("Berapa sewa kedai sebulan?")]
    [InlineData("Bila kontrak lif tamat?")]
    [InlineData("Siapa ambil cuti paling banyak?")]
    [InlineData("மின்சார பில் எவ்வளவு?")]
    [InlineData("ஒப்பந்தம் எப்போது முடிகிறது?")]
    public void A_question_that_only_looks_something_up_stays_with_the_quick_model(string question) => Assert.False(Hard.Is(question));

    [Theory]
    [InlineData("Ask DeepSeek about the price of Maju", "the price of Maju")]
    [InlineData("Use deepseek: should I sign the lease?", "should I sign the lease?")]
    [InlineData("Should I sign the lease? Ask DeepSeek", "Should I sign the lease?")]
    [InlineData("Guna DeepSeek untuk semak kontrak lif", "semak kontrak lif")]
    [InlineData("DeepSeek", "DeepSeek")]
    [InlineData("Think hard about my plan", "Think hard about my plan")]
    public void The_quick_model_does_not_hear_the_name_of_the_big_one(string question, string left) => Assert.Equal(left, Hard.Plain(question));

    [Fact]
    public void Whoever_repeats_himself_is_cut_after_the_first_time()
    {
        var good = "The rent is RM 3,150 a month. ";
        Assert.Equal((good + "I hope this helps.").Length, Echo.Cut(good + string.Concat(Enumerable.Repeat("I hope this helps. ", 40))));
        Assert.Null(Echo.Cut(good + "I hope this helps. I hope this helps."));
        Assert.Null(Echo.Cut(string.Join('\n', Enumerable.Range(1, 200).Select(i => $"{i}. Customer {i * 37 % 91} owes RM {i * 113}"))));
        // A line under a heading, or a small table, is no rut.
        Assert.Null(Echo.Cut("| a | b |\n|" + new string('-', 200) + "|"));
        // In a file that is written, rows may be the same on purpose.
        var rows = string.Concat(Enumerable.Repeat("| | | |\n", 60));
        Assert.NotNull(Echo.Cut(rows)); Assert.Null(Echo.Cut(rows, 2500));
        var (text, looked) = (new StringBuilder(new string('x', 5) + string.Join(' ', Enumerable.Range(0, 900))), 0);
        Assert.Null(Echo.Cut(text, ref looked)); Assert.Null(Echo.Cut(text.Append("more"), ref looked));
        for (var i = 0; i < 60; i++) text.Append(" and so on");
        Assert.NotNull(Echo.Cut(text, ref looked));
    }

    private static ChatLine Read(string path, string text, int part = 1, int of = 1) => new(3, "did", "Reading", default, null,
        Agent.Data([], new JsonObject { ["file"] = path }, "read_file", new Outcome("Reading", $"{path.Split('/')[^1]} (3 KB, 1 Dec 2026){(of > 1 ? $", part {part} of {of}" : ", the whole file")}:\n{text}{(part < of ? $"\n(Part {part + 1} goes on from here.)" : "")}", 0, [], null)).ToJsonString());

    [Fact]
    public void The_lines_of_a_file_are_taken_without_the_words_around_them()
    {
        var all = Evidence.Of([Read("/d/a.txt", "one\ntwo", 1, 3), Read("/d/a.txt", "three", 2, 3), Read("/d/b.txt", "four")]);
        Assert.Equal(2, all.Count);
        Assert.Equal(("a.txt", "one\ntwo\nthree", false), (all[0].Name, all[0].Text, all[0].Whole));
        Assert.Equal(("b.txt", "four", true), (all[1].Name, all[1].Text, all[1].Whole));
        Assert.Equal((2, 3), Evidence.PartOf("a (2).txt (3 KB, 1 Dec 2026), part 2 of 3:\nx")); Assert.Null(Evidence.PartOf("a.txt (3 KB, 1 Dec 2026), the whole file:\nx"));
    }

    [Fact]
    public void What_fits_goes_whole_and_else_the_lines_that_matter_go_in_their_own_order()
    {
        var small = new[] { new Source("a.txt", "Offer Maju\nPrice: RM 100\n\nPaid at the end") };
        Assert.Equal(("[a.txt]\nOffer Maju\nPrice: RM 100\nPaid at the end", null), (Evidence.Fit(small, "Which offer?", 500).Text, Evidence.Fit(small, "Which offer?", 500).Saw));
        var rows = Enumerable.Range(1, 300).Select(i => i switch { 1 => "Lease of the shop", 200 => "The deposit is RM 9,450.", 250 => "Point about the neighbours", _ => $"General rule number {i} as written in the annex" }).ToList();
        var big = new[] { new Source("lease.txt", string.Join('\n', rows)) };
        var fit = Evidence.Fit(big, "What about the deposit?", 300, [[249]]);
        Assert.True(Prompt.Tokens(fit.Text) <= 330, fit.Text);
        Assert.StartsWith("[lease.txt]\nLease of the shop\n", fit.Text, StringComparison.Ordinal);
        Assert.True(fit.Text.IndexOf("The deposit is RM 9,450.", StringComparison.Ordinal) is > 0 and var a && fit.Text.IndexOf("Point about the neighbours", StringComparison.Ordinal) > a);
        Assert.Matches(@"^It could not read everything, only \d+ of 300 lines of lease\.txt", fit.Saw);
        // One line without an end.
        Assert.StartsWith("[scan.pdf]\nxxx", Evidence.Fit([new Source("scan.pdf", new string('x', 90000))], "What?", 300).Text, StringComparison.Ordinal);
        Assert.Equal("", Evidence.Fit([], "What?", 300).Text);
    }

    [Theory]
    [InlineData("AtomicChat/DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS", "DeepSeek-V4.1-Flash-1214")]
    [InlineData("unsloth/DeepSeek-V4.1-Flash-Q2_K.gguf", "DeepSeek-V4.1-Flash")]
    [InlineData("x", "x")]
    public void The_name_of_the_model_is_short(string id, string name) => Assert.Equal(name, new Loaded(id, 4096).Name);

    private sealed class Wire(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }
    private static readonly GatewayConfig Config = new() { Host = "pc.tail1234.ts.net", OwnerLogin = "o" };
    private static HttpResponseMessage Say(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text) };

    [Theory]
    [InlineData("""{"data":[{"id":"a/DeepSeek-V4.1-Flash-1214","owned_by":"atomic-engine","context_length":8192}]}""", null)]
    [InlineData("""{"data":[{"id":"a/DeepSeek-V4.1-Flash-1214","owned_by":"remote"}]}""", "DeepSeek is not loaded.")]
    [InlineData("""{"data":[{"id":"a/DeepSeek-V4.1-Flash-1214","owned_by":"something new"}]}""", "DeepSeek is not loaded.")]
    [InlineData("""{"data":[]}""", "DeepSeek is not loaded.")]
    [InlineData("""{"data":[{"id":"q/Qwen3.5-9B-Q4_K_M","owned_by":"llama.cpp"}]}""", "another model loaded, Qwen3.5-9B")]
    [InlineData("""{"data":[7,{"id":null}]}""", "DeepSeek is not loaded.")]
    [InlineData("<html>", "Atomic Chat is not open")]
    [InlineData("null", "DeepSeek is not loaded.")]
    public async Task Only_a_model_that_runs_on_this_pc_is_used(string models, string? why)
    {
        using var chat = new AtomicChat(Config, new Wire(_ => Say(models)));
        if (why is null) { var m = await chat.FindAsync(default); Assert.Equal(("a/DeepSeek-V4.1-Flash-1214", 8192), (m.Id, m.Context)); return; }
        Assert.Contains(why, (await Assert.ThrowsAsync<ModelException>(() => chat.FindAsync(default))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_stream_is_read_piece_by_piece_and_every_fault_has_a_plain_word()
    {
        static string Frame(string delta, string finish = "null") => $$$"""data: {"choices":[{"index":0,"delta":{{{delta}}},"finish_reason":{{{finish}}}}]}""" + "\n\n";
        JsonObject? sent = null;
        var next = Say("");
        using var chat = new AtomicChat(Config, new Wire(r => { sent = JsonNode.Parse(r.Content!.ReadAsStringAsync().Result) as JsonObject; return next; }));
        async Task<List<Piece>> All() { var all = new List<Piece>(); await foreach (var p in chat.ThinkAsync(new Loaded("d", 4096), new Deep("s", "u", true, 900), default)) all.Add(p); return all; }
        next = Say(": here\n\n" + Frame("""{"role":"assistant","content":""}""") + Frame("""{"reasoning_content":"Hm"}""") + "data: broken\n\n" + Frame("""{"content":"Yes"}""") + Frame("{}", "\"length\"") + "data: {\"choices\":[],\"usage\":{}}\n\ndata: [DONE]\n\n");
        Assert.Equal([new Piece("Hm", ""), new Piece("", "Yes"), new Piece("", "", true)], await All());
        Assert.Equal((900, true, null), (sent!["max_tokens"]!.GetValue<int>(), sent["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>(), sent["tools"]));
        async Task Fails(HttpResponseMessage with, string word) { next = with; Assert.Contains(word, (await Assert.ThrowsAsync<ModelException>(All)).Message, StringComparison.Ordinal); }
        await Fails(Say(Frame("""{"content":"Yes"}""")), "stopped in the middle");
        await Fails(Say("data: {\"error\":{\"message\":\"out of memory\"}}\n\ndata: [DONE]\n\n"), "out of memory");
        await Fails(Say("No models are available", HttpStatusCode.ServiceUnavailable), "not loaded in Atomic Chat any more");
        await Fails(Say("""{"error":{"message":"Prompt exceeds the Atomic Engine context window."}}""", HttpStatusCode.BadRequest), "context window");
    }

    /// <summary>Thinks what the test tells it to.</summary>
    private sealed class Oracle : IThinker
    {
        public Func<Deep, CancellationToken, IAsyncEnumerable<Piece>> Think = (_, _) => Of(new Piece("Hm.", ""), new Piece("", "Take Binaan Jaya."));
        public readonly List<Deep> Asked = [];
        public string? Why; public int Context = 4096;
        public bool Own, Awake = true; public int Woken, Slept; public readonly List<TimeSpan> Kept = [];
        private Loaded It => new("a/DeepSeek-V4.1-Flash-1214-Uncensored", Context, Own ? 5000 : 0, Own ? "k" : null);
        public Task<Glimpse> LookAsync(CancellationToken stop) => Task.FromResult(Why is null ? new Glimpse(It.Name, Awake, Own, null) : new Glimpse(null, false, Own, Why));
        public Task<Loaded> WakeAsync(Action<string, string?> tell, CancellationToken stop) { if (Why is not null) throw new ModelException(Why); Woken++; Awake = true; return Task.FromResult(It); }
        public Task KeepAsync(TimeSpan time, CancellationToken stop) { Kept.Add(time); return Task.CompletedTask; }
        public Task SleepAsync(CancellationToken stop) { Slept++; Awake = false; return Task.CompletedTask; }
        public IAsyncEnumerable<Piece> ThinkAsync(Loaded model, Deep ask, CancellationToken stop) { Asked.Add(ask); return Think(ask, stop); }
        public static async IAsyncEnumerable<Piece> Of(params Piece[] all) { foreach (var p in all) { await Task.Yield(); yield return p; } }
        public static async IAsyncEnumerable<Piece> Silent([EnumeratorCancellation] CancellationToken stop) { yield return new Piece("Hm", ""); await Task.Delay(Timeout.Infinite, stop); }
    }
    private sealed class NoLanes : ILanes
    {
        public Task<IBrain> PickAsync(bool wantMain, Action<string> tell, CancellationToken stop) => throw new ModelException("The AI on the PC cannot start.");
        public Task<JsonNode?> StateAsync(CancellationToken stop) => Task.FromResult<JsonNode?>(null);
        public Task<JsonNode?> LeaveCardAsync(CancellationToken stop) => Task.FromResult<JsonNode?>(null);
    }
    private sealed class Shelf(Dictionary<string, string> files) : IToolbox
    {
        public readonly List<string> Did = [];
        public Task<Seen> RunAsync(ToolCall call, int first, int room, CancellationToken stop)
        {
            Did.Add($"{call.Tool.Name} {call.Text("file")} {call.Number("part")}");
            var parts = files.TryGetValue(call.Text("file")!, out var t) ? t.Split("|") : throw new PipeException("That file is closed to the AI.");
            var part = call.Number("part") ?? 1;
            return Task.FromResult(new Seen($"x (3 KB, 1 Dec 2026), {(parts.Length > 1 ? $"part {part} of {parts.Length}" : "the whole file")}:\n{parts[part - 1]}{(part < parts.Length ? $"\n(Part {part + 1} goes on from here.)" : "")}", [], "read"));
        }
        public Task<Planned> PlanAsync(ToolCall call, CancellationToken stop) => throw new InvalidOperationException();
        public Task<Carried> CarryOutAsync(ToolCall call, Planned plan, JsonObject? proof, CancellationToken stop) => throw new InvalidOperationException();
        public Task<string> UndoAsync(string id, CancellationToken stop) => throw new InvalidOperationException();
        public Task<string?> FateAsync(string id) => Task.FromResult<string?>(null);
    }
    private sealed class Idle : IWorker { public Task WorkAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop) => Task.CompletedTask; public Task WakeAsync(CancellationToken stop) => Task.CompletedTask; }

    private readonly string _root = Directory.CreateTempSubdirectory("pcr-think-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private sealed class Bench : IDisposable
    {
        public readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero));
        public readonly Oracle Oracle = new();
        public readonly AppPaths Paths; public readonly ChatStore Chats; public readonly Turns Turns; public readonly Shelf Shelf; public readonly Thoughts Thoughts; public readonly string Chat;
        private readonly Alerts _alerts;
        public Bench(string root, Dictionary<string, string>? files = null)
        {
            Paths = AppPaths.Under(root); Directory.CreateDirectory(Paths.Data); Directory.CreateDirectory(Paths.Inbox);
            Card(true);
            Chats = new ChatStore(Paths, Time, NullLogger<ChatStore>.Instance); Turns = new Turns(Chats, new Idle(), NullLogger<Turns>.Instance); Shelf = new Shelf(files ?? []);
            _alerts = new Alerts(Paths, new PhoneStore(Paths), Config, Time, NullLogger<Alerts>.Instance);
            Thoughts = New(); Chat = Chats.Create().Id;
        }
        public Thoughts New() => new(Paths, Oracle, Chats, Turns, new NoLanes(), Shelf, _alerts, new ChainedLog(Paths.Log, Time), Time, NullLogger<Thoughts>.Instance) { LookAtCard = TimeSpan.FromMilliseconds(30) };
        public void Card(bool free) => File.WriteAllText(Paths.NightInbox, $$"""{"readAt":"{{Time.GetUtcNow():O}}","beatAt":"{{Time.GetUtcNow():O}}","note":"{{(free ? "stopped" : "working")}}"}""");
        /// <summary>A question, what was read for it, and the quick answer. Returns the number of the answer.</summary>
        public long Ask(string question, string answer, JsonObject? proof = null, params ChatLine[] read)
        {
            Chats.Add(Chat, "you", question);
            foreach (var r in read) Chats.Add(Chat, "did", r.Text, null, r.Data);
            return Chats.Add(Chat, "ai", answer, "qwen", (proof ?? new Proof(1, [], []).ToJson()).ToJsonString());
        }
        /// <summary>Waits until the big model is through, and returns what it wrote.</summary>
        public async Task<ChatLine> EndAsync(int before)
        {
            for (var i = 0; i < 400; i++) { if ((await Thoughts.ViewAsync(default))["job"] is null && Chats.Lines(Chat).Count > before) return Chats.Lines(Chat)[^1]; await Task.Delay(25); }
            throw new TimeoutException();
        }
        public void Dispose() { Thoughts.Dispose(); Turns.Dispose(); Chats.Dispose(); _alerts.Dispose(); }
    }

    [Fact]
    public async Task The_whole_file_is_read_again_and_the_answer_is_compared_with_all_of_it()
    {
        using var b = new Bench(_root, new() { ["/d/lease.txt"] = "Lease\nThe rent is RM 3,150.|The deposit is RM 9,450.|It ends on 31 March 2027." });
        var n = b.Ask("What are the risks in the lease?", "The rent is RM 3,150.", null, Read("/d/lease.txt", "Lease\nThe rent is RM 3,150.", 1, 3));
        b.Oracle.Think = (_, _) => Oracle.Of(new Piece("Hm.", ""), new Piece("", "You can lose RM 9,450.00, and it ends on 31 March 2027. It was late 45 times."));
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        var said = await b.EndAsync(3);
        Assert.Equal("DeepSeek-V4.1-Flash-1214", said.Brain);
        Assert.Equal(["45"], said.Proof!["missing"]!.AsArray().Select(m => m!.GetValue<string>())); Assert.Equal(2, said.Proof["found"]!.GetValue<int>()); Assert.True(said.Proof["weaker"]!.GetValue<bool>()); Assert.Null(said.Proof["about"]);
        Assert.Equal(["read_file /d/lease.txt 1", "read_file /d/lease.txt 2", "read_file /d/lease.txt 3"], b.Shelf.Did);
        var ask = Assert.Single(b.Oracle.Asked);
        Assert.Contains("The deposit is RM 9,450.", ask.User, StringComparison.Ordinal); Assert.DoesNotContain("goes on from here", ask.User, StringComparison.Ordinal);
        Assert.True(Prompt.Tokens(ask.System + ask.User) + ask.MaxTokens <= 4096);
        // It is part of the log that somebody looked into the file again.
        Assert.Contains("lease.txt", string.Concat(Directory.GetFiles(b.Paths.Log).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(32768)]
    public async Task What_is_sent_always_fits_into_its_head(int context)
    {
        var text = string.Join('\n', Enumerable.Range(1, 3000).Select(i => $"Rule {i}: the deposit and the rent are written down in point {i * 7 % 991} of the annex."));
        using var b = new Bench(_root, new() { ["/d/long.txt"] = text });
        b.Oracle.Context = context;
        var n = b.Ask("What are the risks of the deposit?", "Some.", null, Read("/d/long.txt", "Rule 1", 1, 9));
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        var said = await b.EndAsync(3);
        if (context == 1024) { Assert.Contains("too long for DeepSeek", said.Text, StringComparison.Ordinal); return; }
        Assert.StartsWith("Take Binaan Jaya.", said.Text, StringComparison.Ordinal); Assert.Contains("of 3000 lines of long.txt", said.Proof!["saw"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(Prompt.Tokens(b.Oracle.Asked[0].System + b.Oracle.Asked[0].User) + b.Oracle.Asked[0].MaxTokens <= context);
    }

    [Fact]
    public async Task One_that_goes_silent_is_given_up_and_the_first_answer_stays()
    {
        using var b = new Bench(_root);
        var n = b.Ask("Should I hire somebody?", "Perhaps.");
        b.Oracle.Think = (_, stop) => Oracle.Silent(stop);
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        Assert.Contains("still thinking", await b.Thoughts.StartAsync(b.Chat, n, true, default), StringComparison.Ordinal);
        for (var i = 0; i < 200 && (await b.Thoughts.ViewAsync(default))["job"]?["phase"]?.GetValue<string>() != "thinking"; i++) await Task.Delay(20);
        // The file about the worker is a minute old then, so it is told anew.
        for (var i = 0; i < 300 && (await b.Thoughts.ViewAsync(default))["job"] is not null; i++) { b.Time.Advance(TimeSpan.FromSeconds(55)); b.Card(true); await Task.Delay(40); }
        var said = await b.EndAsync(2);
        Assert.Equal("(DeepSeek gave no answer: DeepSeek said nothing for a long time. The answer above stays.)", said.Text); Assert.Null(said.Proof);
    }

    [Fact]
    public async Task A_rut_in_its_thoughts_or_in_its_answer_is_ended()
    {
        using var b = new Bench(_root);
        var n = b.Ask("Should I hire somebody?", "Perhaps.");
        b.Oracle.Think = (ask, _) => ask.Think ? Oracle.Of([new Piece("First the money. ", ""), .. Enumerable.Repeat(new Piece("I wonder about this. ", ""), 400)]) : Oracle.Of([new Piece("", "Hire one. "), .. Enumerable.Repeat(new Piece("", "That is all I say. "), 400)]);
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        var said = await b.EndAsync(2);
        Assert.Equal($"Hire one. That is all I say.\n\n{Echo.Stopped}", said.Text);
        Assert.Equal(2, b.Oracle.Asked.Count); Assert.Contains("Your own notes so far:\nFirst the money. I wonder about this.\n\nHis question", b.Oracle.Asked[1].User, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_follow_up_knows_what_was_read_before_and_what_code_worked_out()
    {
        using var b = new Bench(_root);
        b.Ask("What do the two offers cost?", "RM 100 and RM 120.", null, Read("/d/offers.txt", "Maju RM 100\nBinaan RM 120"));
        var n = b.Ask("Which one should we take?", "Maju.", new Proof(1, [], [new Quote(Proof.WorkedOut, "120 - 100 = 20")]).ToJson());
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        await b.EndAsync(5);
        var ask = Assert.Single(b.Oracle.Asked).User;
        Assert.Contains("Binaan RM 120", ask, StringComparison.Ordinal); Assert.Contains("Worked out by the PC, and right:\n120 - 100 = 20", ask, StringComparison.Ordinal); Assert.Contains("He: What do the two offers cost?", ask, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_papers_it_says_that_it_speaks_from_its_own_knowledge()
    {
        using var b = new Bench(_root);
        var n = b.Ask("Is it wise to give a discount to every new customer?", "Maybe.", Proof.Own());
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        var said = await b.EndAsync(2);
        Assert.True(said.Proof!["own"]!.GetValue<bool>()); Assert.Contains("you cannot see his files", b.Oracle.Asked[0].System, StringComparison.Ordinal); Assert.DoesNotContain("<<<", b.Oracle.Asked[0].User, StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_starts_by_itself_only_for_a_hard_question_with_a_free_card_and_only_if_he_wants_that()
    {
        using var b = new Bench(_root);
        await b.Thoughts.StartAsync(default);
        var hard = new Proof(1, [], []).ToJson(); hard["hard"] = true;
        var easy = b.Ask("How much is it?", "RM 1.");
        Assert.Contains("not known whether", await StaleAsync(), StringComparison.Ordinal);
        b.Card(false);
        var n = b.Ask("Should I sign?", "Yes.", hard);
        Assert.Equal("The Night worker is using the graphics card.", await b.Thoughts.StartAsync(b.Chat, n, false, default));
        b.Card(true); b.Oracle.Why = "DeepSeek is not loaded.";
        Assert.Equal("DeepSeek is not loaded.", await b.Thoughts.StartAsync(b.Chat, n, false, default));
        Assert.Equal("That answer is gone.", await b.Thoughts.StartAsync(b.Chat, 999, false, default)); Assert.Equal("That answer is gone.", await b.Thoughts.StartAsync(b.Chat, easy - 1, false, default));
        b.Thoughts.SetAuto(false);
        using var later = b.New(); await later.StartAsync(default);
        Assert.False((await later.ViewAsync(default))["auto"]!.GetValue<bool>());

        async Task<string> StaleAsync() { b.Time.Advance(TimeSpan.FromMinutes(5)); return (await b.Thoughts.StartAsync(b.Chat, easy, false, default))!; }
    }

    [Fact]
    public async Task It_is_woken_for_the_question_and_then_kept_for_the_next_one()
    {
        using var b = new Bench(_root); b.Oracle.Own = true; b.Oracle.Awake = false;
        var n = b.Ask("Should I sign the lease?", "Yes.");
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default)); await b.EndAsync(2);
        Assert.Equal(1, b.Oracle.Woken); Assert.Equal(b.Thoughts.StaysAwake, b.Oracle.Kept[^1]); Assert.Equal(0, b.Oracle.Slept);
        // The worker needs the card in the middle: DeepSeek lets go of it, waits, and is woken again.
        b.Oracle.Think = (_, stop) => Oracle.Silent(stop);
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default)); while (b.Oracle.Asked.Count < 2) await Task.Delay(10);
        b.Card(false); while (b.Oracle.Slept < 1) await Task.Delay(10);
        b.Oracle.Think = (_, _) => Oracle.Of(new Piece("", "Take it.")); b.Card(true);
        Assert.StartsWith("Take it.", (await b.EndAsync(3)).Text, StringComparison.Ordinal); Assert.Equal(3, b.Oracle.Woken);
    }

    [Fact]
    public async Task One_that_dies_is_woken_again_twice_and_then_given_up()
    {
        using var b = new Bench(_root); b.Oracle.Own = true;
        var n = b.Ask("Should I sign the lease?", "Yes.");
        var deaths = 0;
        async IAsyncEnumerable<Piece> Dies() { yield return new Piece("Hm.", "Half a"); await Task.Yield(); deaths++; throw new ModelException("DeepSeek stopped in the middle.") { Lost = true }; }
        b.Oracle.Think = (_, _) => deaths < 2 ? Dies() : Oracle.Of(new Piece("", "Take it."));
        await b.Thoughts.StartAsync(b.Chat, n, true, default); Assert.Equal("Take it.", (await b.EndAsync(2)).Text);
        deaths = -10; await b.Thoughts.StartAsync(b.Chat, n, true, default);
        Assert.Contains("stopped in the middle", (await b.EndAsync(3)).Text, StringComparison.Ordinal); Assert.Equal(6, b.Oracle.Woken);
    }

    [Fact]
    public async Task Whoever_frees_the_card_gets_it_and_only_his_own_wish_brings_it_back()
    {
        using var b = new Bench(_root); b.Oracle.Own = true; b.Oracle.Think = (_, stop) => Oracle.Silent(stop);
        var n = b.Ask("Should I sign the lease?", "Yes.");
        await b.Thoughts.StartAsync(b.Chat, n, true, default); while (b.Oracle.Asked.Count < 1) await Task.Delay(10);
        await b.Thoughts.FreeCardAsync(default);
        Assert.Contains("you freed the graphics card", (await b.EndAsync(2)).Text, StringComparison.Ordinal); Assert.True(b.Oracle.Slept >= 1); Assert.DoesNotContain(b.Thoughts.StaysAwake, b.Oracle.Kept);
        Assert.Contains("two hours", await b.Thoughts.StartAsync(b.Chat, n, false, default), StringComparison.Ordinal);
        b.Oracle.Think = (_, _) => Oracle.Of(new Piece("", "Take it."));
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default)); await b.EndAsync(3);
        b.Time.Advance(TimeSpan.FromHours(2.1)); b.Card(true); Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, false, default)); await b.EndAsync(4);
    }

    [Fact]
    public async Task Without_a_log_nothing_is_thought_about_and_nothing_is_blocked()
    {
        using var b = new Bench(_root);
        var n = b.Ask("Should I hire somebody?", "Perhaps.");
        Directory.CreateDirectory(b.Paths.Log);
        foreach (var f in Directory.GetFiles(b.Paths.Log)) File.Delete(f);
        Directory.Delete(b.Paths.Log, true); await File.WriteAllTextAsync(b.Paths.Log, "a file where the folder should be");
        await Assert.ThrowsAnyAsync<Exception>(() => b.Thoughts.StartAsync(b.Chat, n, true, default));
        Assert.Null((await b.Thoughts.ViewAsync(default))["job"]);
        File.Delete(b.Paths.Log);
        using var again = b.New(); Assert.Null(await again.StartAsync(b.Chat, n, true, default)); Assert.Equal("Take Binaan Jaya.", (await b.EndAsync(2)).Text);
    }

    [Fact]
    public async Task A_file_that_is_too_long_to_be_read_to_its_end_is_named()
    {
        using var b = new Bench(_root, new() { ["/d/book.txt"] = string.Join('|', Enumerable.Range(1, 9).Select(i => $"Page {i} about the deposit")) });
        var n = b.Ask("What are the risks of the deposit?", "Some.", null, Read("/d/book.txt", "Page 1", 1, 9));
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        Assert.Equal("The end of book.txt was not looked at, because it is too long.", (await b.EndAsync(3)).Proof!["saw"]!.GetValue<string>());
        Assert.Equal(6, b.Shelf.Did.Count);
    }

    [Fact]
    public async Task A_chat_that_is_deleted_ends_its_thought()
    {
        using var b = new Bench(_root);
        var n = b.Ask("Should I hire somebody?", "Perhaps.");
        var ended = false;
        b.Oracle.Think = (_, stop) => { stop.Register(() => ended = true); return Oracle.Silent(stop); };
        Assert.Null(await b.Thoughts.StartAsync(b.Chat, n, true, default));
        for (var i = 0; i < 200 && b.Oracle.Asked.Count == 0; i++) await Task.Delay(20);
        b.Thoughts.Forget(b.Chat); b.Chats.Delete(b.Chat);
        for (var i = 0; i < 200 && (await b.Thoughts.ViewAsync(default))["job"] is not null; i++) await Task.Delay(20);
        Assert.True(ended); Assert.Null((await b.Thoughts.ViewAsync(default))["job"]);
    }

    [Theory]
    [InlineData("Which customer has to pay first?", "date")]
    [InlineData("Which contract ends next?", "date")]
    [InlineData("Which bill is due soonest?", "date")]
    [InlineData("Which offer is cheaper?", "amount")]
    [InlineData("Which customer owes us the most?", "amount")]
    [InlineData("Siapa ambil cuti paling banyak?", "amount")]
    [InlineData("Which bill that is due in December is the highest?", null)]
    public void The_kind_of_value_that_decides_is_known(string question, string? kind) => Assert.Equal(kind, Ranking.Wanted(question));

    [Fact]
    public void An_amount_never_decides_who_comes_first_in_time()
    {
        ChatLine[] lines = [Read("/d/owe.xlsx", "Customer | RM | Due\nKlinik Damai | 2380 | 2026-12-05\nRestoran Selera | 915.5 | 2027-01-09\nBengkel Jaya | 4420 | 2026-11-30")];
        Assert.Null(Ranking.Of("Which customer has to pay first?", "Klinik Damai = 2380\nRestoran Selera = 915.5\nBengkel Jaya = 4420", lines));
        Assert.Equal("Bengkel Jaya", Ranking.Of("Which customer has to pay first?", "Klinik Damai = 2026-12-05\nRestoran Selera = 2027-01-09\nBengkel Jaya = 2026-11-30", lines)!.Winner);
        // He asks for one, and the small model named all three as if each were first.
        Ranking First(string question) => Ranking.Of(question, "Klinik Damai = 2026-12-05\nRestoran Selera = 2027-01-09\nBengkel Jaya = 2026-11-30", lines)!;
        Assert.Contains("Bengkel Jaya alone", First("Pelanggan mana yang perlu bayar dahulu?").Fault("Kamu perlu dibayar dahulu oleh Bengkel Jaya, Klinik Damai, dan Restoran Selera."), StringComparison.Ordinal);
        Assert.NotNull(First("Which customer has to pay first?").Fault("Bengkel Jaya and Klinik Damai have to pay first."));
        foreach (var fine in new[] { "Bengkel Jaya must pay first, before Klinik Damai.", "Bengkel Jaya has to pay you first. Then come Klinik Damai and Restoran Selera.", "Bengkel Jaya, by 30 November 2026." }) Assert.Null(First("Which customer has to pay first?").Fault(fine));
        Assert.Null(First("Which two customers have to pay first?").Fault("Bengkel Jaya and Klinik Damai have to pay first."));
        Assert.Null(Ranking.Of("Which customer owes the most?", "Klinik Damai = 2026-12-05\nRestoran Selera = 2027-01-09\nBengkel Jaya = 2026-11-30", lines));
        Assert.Equal("Bengkel Jaya", Ranking.Of("Which customer owes the most?", "Klinik Damai = 2380\nRestoran Selera = 915.5\nBengkel Jaya = 4420", lines)!.Winner);
    }

    private const string Owe = "[sheet Open]\n1: Customer | Invoice | RM | Due\n2: Klinik Damai | SC-1041 | 2380 | 2026-12-05\n3: Restoran Selera | SC-1047 | 915.5 | 2027-01-09\n4: Bengkel Jaya | SC-1050 | 4420 | 2026-11-30";
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static ChatLine[] Said(string question, params ChatLine[] read) => [new ChatLine(1, "you", question, default, null), .. read];

    [Theory]
    [InlineData("Which customer has to pay first?", "Bengkel Jaya")]
    [InlineData("Which customer has the latest due date?", "Restoran Selera")]
    [InlineData("Which customer has to pay next?", "Restoran Selera")]
    [InlineData("Pelanggan mana yang perlu bayar dahulu?", "Bengkel Jaya")]
    [InlineData("Which customer owes us the most?", "Bengkel Jaya")]
    [InlineData("Which customer owes us the least?", "Restoran Selera")]
    [InlineData("Who owes more, Klinik Damai or Restoran Selera?", "Klinik Damai")]
    public void A_table_is_read_and_compared_without_any_model(string question, string winner)
    {
        var lines = Said(question, Read("/d/Customers who owe.xlsx", Owe));
        Assert.True(Ranking.AsksFor(question));
        var rows = Tables.Listed(question, lines); Assert.NotNull(rows);
        Assert.Equal(winner, Ranking.Of(question, rows, lines, Today, most: 1000)?.Winner);
    }

    [Theory]
    [InlineData("Which customer in Klang owes us the most?")]
    [InlineData("Which customer in December has to pay first?")]
    [InlineData("Which supplier did we pay first?")]
    [InlineData("How much does Klinik Damai owe?")]
    public void When_the_table_does_not_say_all_that_he_asks_code_stays_silent(string question) => Assert.Null(Tables.Listed(question, Said(question, Read("/d/Customers who owe.xlsx", Owe))));

    [Fact]
    public void Only_a_whole_and_clear_table_counts()
    {
        const string Q = "Which customer has to pay first?";
        Assert.Null(Tables.Listed(Q, Said(Q, Read("/d/Customers who owe.xlsx", Owe, 1, 2))));
        Assert.Null(Tables.Listed(Q, Said(Q, Read("/d/Customers who owe.xlsx", Owe), Read("/d/Customers of the shop who owe.xlsx", Owe))));
        Assert.Null(Tables.Listed(Q, [Read("/d/Customers who owe.xlsx", Owe), new ChatLine(5, "you", Q, default, null)]));
        // The same name twice, two columns of dates, or a value that is missing.
        Assert.Null(Tables.Listed(Q, Said(Q, Read("/d/a.xlsx", Owe.Replace("Restoran Selera", "Klinik Damai", StringComparison.Ordinal)))));
        Assert.Null(Tables.Listed(Q, Said(Q, Read("/d/a.xlsx", "1: Customer | Sent | Date\n2: Aa Bb | 2026-11-01 | 2026-12-01\n3: Cc Dd | 2026-11-02 | 2026-11-03"))));
        Assert.Null(Tables.Listed(Q, Said(Q, Read("/d/a.xlsx", "1: Customer | Due\n2: Aa Bb | 2026-12-01\n3: Cc Dd | soon"))));
        // Leave taken and leave left: which one he means is for the model to say.
        Assert.Null(Tables.Listed("Siapa ambil cuti paling banyak?", Said("Siapa ambil cuti paling banyak?", Read("/d/Leave record.xlsx", "1: Name | Taken | Left\n2: Aisyah | 9 | 7\n3: Kumar | 16 | 0"))));
        Assert.Equal("Aisyah = 40\nKumar = 44", Tables.Listed("Who has the most hours?", Said("Who has the most hours?", Read("/d/hours.csv", "name,hours\nAisyah,40\nKumar,44"))));
        // A hundred rows: code does not tire, and the text stays short.
        var many = "1: Customer | RM\n" + string.Join('\n', Enumerable.Range(1, 120).Select(i => $"{i + 1}: Shop {(char)('A' + i % 26)}{(char)('A' + i / 26)}x | {i * 37 % 1009}"));
        var q = "Which customer owes the most?"; var lines = Said(q, Read("/d/Customers who owe.xlsx", many));
        var order = Ranking.Of(q, Tables.Listed(q, lines)!, lines, Today, most: 1000)!;
        Assert.Equal(120, order.All.Count); Assert.Contains("120 in all", order.Text, StringComparison.Ordinal); Assert.True(order.Text.Length < 400); Assert.Equal("Shop " + Best(), order.Winner);
        static string Best() { var i = Enumerable.Range(1, 120).MaxBy(i => i * 37 % 1009); return $"{(char)('A' + i % 26)}{(char)('A' + i / 26)}x"; }
    }

    [Fact]
    public void Words_that_stand_nowhere_are_no_names()
    {
        var lines = Said("Which customer has to pay first?", Read("/d/Customers who owe.xlsx", Owe));
        Assert.Null(Ranking.Of("Which customer has to pay first?", "json readfile = 2026-12-05\nBengkel Jaya = 2026-11-30", lines, Today));
        Assert.False(Ranking.AsksFor("What did we spend last month?")); Assert.False(Ranking.AsksFor("Who was here last week?")); Assert.True(Ranking.AsksFor("Which contract ends next?"));
    }
}
