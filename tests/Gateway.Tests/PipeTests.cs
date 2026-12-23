using System.IO.Pipes;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

public sealed class PipeTests : IAsyncDisposable
{
    private readonly PipeAddress _name = new("PcRemoteTest-" + Guid.NewGuid().ToString("N"), null);
    private readonly CancellationTokenSource _stop = new();
    private Task? _serving;
    public async ValueTask DisposeAsync() { await _stop.CancelAsync(); if (_serving is not null) await _serving.WaitAsync(TimeSpan.FromSeconds(10)); _stop.Dispose(); }

    private void Serve(Func<string, JsonObject, CancellationToken, Task<JsonNode?>> answer) => _serving = Pipe.ServeAsync(_name, [], answer, NullLogger.Instance, _stop.Token);
    private Task<JsonNode?> Ask(string verb, JsonObject? body = null, double seconds = 10) => Pipe.AskAsync(_name, verb, body ?? [], TimeSpan.FromSeconds(seconds), "Nobody there.", CancellationToken.None);

    [Fact]
    public async Task Many_asks_at_once_each_get_their_own_answer()
    {
        Serve(async (verb, body, stop) => { await Task.Delay(Random.Shared.Next(20), stop); return new JsonObject { ["back"] = verb + body["i"] }; });
        await Task.WhenAll(Enumerable.Range(0, 60).Select(async i => Assert.Equal($"v{i}", (await Ask("v", new JsonObject { ["i"] = i }))!["back"]!.GetValue<string>())));
    }

    [Fact]
    public async Task A_reason_is_passed_on_and_a_fault_is_not_shown_in_detail()
    {
        Serve((verb, _, _) => verb == "no" ? throw new PipeException("That folder is closed.") : throw new InvalidOperationException("secret detail"));
        Assert.Equal("That folder is closed.", (await Assert.ThrowsAsync<PipeException>(() => Ask("no"))).Message);
        Assert.DoesNotContain("secret", (await Assert.ThrowsAsync<PipeException>(() => Ask("x"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nobody_there_and_too_slow_are_said_plainly()
    {
        Assert.Equal("Nobody there.", (await Assert.ThrowsAsync<PipeException>(() => Ask("x"))).Message);
        var ended = new TaskCompletionSource();
        Serve(async (_, _, stop) => { try { await Task.Delay(60_000, stop); } finally { ended.TrySetResult(); } return null; });
        Assert.Contains("too long", (await Assert.ThrowsAsync<PipeException>(() => Ask("x", seconds: 0.5))).Message, StringComparison.Ordinal);
        // The work ends with the asker.
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Nonsense_does_not_stop_the_service()
    {
        Serve((_, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create("fine")));
        foreach (var junk in new byte[][] { [], [1, 2], [255, 255, 255, 255, 1], [0, 0, 0, 0], [4, 0, 0, 0, 110, 117, 108, 108], [2, 0, 0, 0, 123, 125], [3, 0, 0, 0, 65, 66, 67] })
        {
            await using var p = new NamedPipeClientStream(".", _name.Name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await p.ConnectAsync(3000);
            // The service may already have hung up on us, which is its right.
            try { await p.WriteAsync(junk); } catch (IOException) { }
        }
        Assert.Equal("fine", (await Ask("x"))!.GetValue<string>());
        await Assert.ThrowsAsync<PipeException>(() => Ask("x", new JsonObject { ["big"] = new string('x', Pipe.MaxBytes) }));
        Assert.Equal("fine", (await Ask("x"))!.GetValue<string>());
    }

    [Fact]
    public async Task A_program_that_poses_as_a_part_is_not_believed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows tells who made a pipe.");
        Serve((_, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create("give me your secrets")));
        var e = await Assert.ThrowsAsync<PipeException>(() => Pipe.AskAsync(_name with { Owner = ServiceSid.Of("PcRemoteBrain") }, "x", [], TimeSpan.FromSeconds(5), "absent", CancellationToken.None));
        Assert.Contains("pretends", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_identifier_of_a_service_account_is_the_one_Windows_uses()
    {
        // Published example: NT SERVICE\TrustedInstaller.
        Assert.Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", ServiceSid.Of("TrustedInstaller"));
    }
}
