using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway.Tests;

/// <summary>Model Keeper made another model the main one: PC Remote uses it, says so, and asks for the graphics card.</summary>
public sealed class ModelTests
{
    private const string Old = "AtomicChat/DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS", New = "AtomicChat/DeepSeek-V5-Flash-0110-Uncensored-GSQ-RCO-Q2_K-Fast";
    private static string Brain(string id, string name, string at, string? before = null) => new JsonObject { ["version"] = 1, ["model"] = id, ["name"] = name, ["changed_at"] = at, ["replaced"] = before is null ? null : new JsonObject { ["model"] = Old, ["name"] = before } }.ToJsonString();

    private sealed class Keeper : HttpMessageHandler
    {
        public string? Says;
        public readonly List<string> Asked = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}".Trim());
            if (Says is null) throw new HttpRequestException("refused");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Says, Encoding.UTF8, "application/json") };
        }
    }
    private static GatewayConfig Config => new() { Host = Rig.Host, OwnerLogin = Rig.Owner, Port = 47817 };

    [Fact]
    public async Task The_change_is_told_for_three_days_and_outlives_a_restart()
    {
        await using var rig = await Rig.StartAsync();
        var keeper = new Keeper();
        using var news = new ModelNews(rig.Paths, Config, rig.Time, null, keeper);
        Assert.False(await news.AskAsync(default)); Assert.Null(news.Main);
        keeper.Says = Brain(Old, "DeepSeek-V4.1-Flash-1214 Uncensored, IQ2_XXS", "2026-12-22T03:00:00.000Z");
        Assert.True(await news.AskAsync(default)); Assert.Equal(Old, news.Main!.Id);
        Assert.Empty(new Notices(rig.Paths, rig.Time).Read());
        keeper.Says = Brain(New, "DeepSeek-V5-Flash-0110 Uncensored, Q2_K-Fast", "2026-12-22T03:59:00.000Z", "DeepSeek-V4.1-Flash-1214 Uncensored, IQ2_XXS");
        Assert.True(await news.AskAsync(default)); Assert.False(await news.AskAsync(default));
        var said = Assert.Single(new Notices(rig.Paths, rig.Time).Read());
        Assert.Contains("DeepSeek-V5-Flash-0110 Uncensored, Q2_K-Fast took the place of DeepSeek-V4.1-Flash-1214", said, StringComparison.Ordinal);
        keeper.Says = null; Assert.False(await news.AskAsync(default)); Assert.Equal(New, news.Main!.Id);
        using (var later = new ModelNews(rig.Paths, Config, rig.Time, null, keeper)) Assert.Equal(New, later.Main!.Id);
        rig.Time.Advance(TimeSpan.FromDays(3)); Assert.Empty(new Notices(rig.Paths, rig.Time).Read());
        Assert.Contains("GET /brain?app=PC%20Remote", keeper.Asked);
    }

    [Theory]
    [InlineData("")] [InlineData("[]")] [InlineData("null")] [InlineData("{\"model\":")] [InlineData("{\"model\":5,\"name\":\"x\",\"changed_at\":\"2026-12-22T03:00:00Z\"}")]
    [InlineData("{\"model\":\"../../x\",\"name\":\"x\",\"changed_at\":\"2026-12-22T03:00:00Z\"}")] [InlineData("{\"model\":\"a/b\",\"name\":\"<img src=x>\",\"changed_at\":\"2026-12-22T03:00:00Z\"}")] [InlineData("{\"model\":\"a/b\",\"name\":\"x\",\"changed_at\":\"soon\"}")] [InlineData("{\"model\":\"a/b\",\"model\":\"a/c\",\"name\":\"x\",\"changed_at\":\"2026-12-22T03:00:00Z\"}")]
    public void What_does_not_look_right_is_not_taken(string text) => Assert.Null(ModelNews.Parse(text));

    /// <summary>Whatever else may answer on that port must not end PC Remote.</summary>
    [Fact]
    public async Task Another_program_on_that_port_does_no_harm()
    {
        await using var rig = await Rig.StartAsync();
        foreach (var answer in new Func<HttpResponseMessage>[] { () => { var c = new ByteArrayContent([1, 2, 3]); c.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=nonsense"); return new(HttpStatusCode.OK) { Content = c }; }, () => new(HttpStatusCode.OK) { Content = new StringContent(new string('x', 200_000)) }, () => new(HttpStatusCode.NotFound), () => throw new OperationCanceledException() })
        {
            using var news = new ModelNews(rig.Paths, Config, rig.Time, null, new Odd(answer));
            Assert.False(await news.AskAsync(default)); Assert.Null(news.Main);
        }
    }
    private sealed class Odd(Func<HttpResponseMessage> answer) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer()); }

    [Fact]
    public async Task The_winner_is_used_when_it_is_open_in_Atomic_Chat_whatever_its_name()
    {
        await using var rig = await Rig.StartAsync();
        using var news = new ModelNews(rig.Paths, Config, rig.Time, null, new Keeper { Says = Brain("AtomicChat/Other-Model-9-Q2", "Other Model 9, Q2", "2026-12-22T03:00:00Z") });
        var open = new Keeper { Says = $$"""{"data":[{"id":"{{Old}}","owned_by":"atomic-engine","context_length":8192},{"id":"AtomicChat/Other-Model-9-Q2","owned_by":"atomic-engine","context_length":8192}]}""" };
        using var chat = new AtomicChat(Config, open, news);
        Assert.Equal(Old, (await chat.FindAsync(default)).Id);
        await news.AskAsync(default);
        Assert.Equal("AtomicChat/Other-Model-9-Q2", (await chat.FindAsync(default)).Id);
        open.Says = """{"data":[{"id":"cloud/x","owned_by":"openai"}]}""";
        await Assert.ThrowsAsync<ModelException>(() => chat.FindAsync(default));
    }

    [Fact]
    public async Task The_card_is_asked_for_only_where_Model_Keeper_is_and_not_every_moment()
    {
        await using var rig = await Rig.StartAsync();
        var keeper = new Keeper();
        using var news = new ModelNews(rig.Paths, Config, rig.Time, null, keeper);
        await news.LendAsync(TimeSpan.FromSeconds(90), default); Assert.Empty(keeper.Asked);
        keeper.Says = Brain(Old, "x", "2026-12-22T03:00:00Z"); await news.AskAsync(default); keeper.Asked.Clear();
        for (var i = 0; i < 5; i++) await news.LendAsync(TimeSpan.FromSeconds(90), default);
        Assert.Equal("""POST /lend {"app":"PC Remote","seconds":90}""", Assert.Single(keeper.Asked));
        rig.Time.Advance(TimeSpan.FromSeconds(21)); await news.LendAsync(TimeSpan.FromSeconds(90), default); Assert.Equal(2, keeper.Asked.Count);
        keeper.Says = null; await news.LendAsync(TimeSpan.Zero, default); Assert.Equal(3, keeper.Asked.Count);
    }
}
