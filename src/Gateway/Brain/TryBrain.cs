using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>The installer's own test: starts a model exactly as the service will, asks it a sum, and measures how fast it is.</summary>
internal static class TryBrain
{
    public static async Task<int> RunAsync(AppPaths paths, string which)
    {
        var all = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(paths.BrainSettings), GatewayJson.Default.BrainSettings);
        if ((which == "main" ? all?.Main : all?.Small) is not { } settings) { Console.WriteLine("This AI is not set up."); return 3; }
        using var server = new ModelServer(settings, paths.BrainLog, TimeProvider.System, NullLogger.Instance);
        server.Need();
        while (server.State == BrainState.Starting) await Task.Delay(200);
        if (server.State != BrainState.Ready) { Console.WriteLine($"{settings.Name} did not start. {server.Problem}"); return 4; }
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(5) };
        var brain = new LlamaBrain(http, settings.Name, settings.Card, server.Port, server.Key, server.Context);
        var said = new StringBuilder();
        try { await foreach (var w in brain.WriteAsync(Sum("What is 17 + 25? Write only the number.", 8), default)) said.Append(w); }
        catch (ModelException e) { Console.WriteLine($"{settings.Name} started but gave no answer. {e.Message}"); return 5; }
        var pieces = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await foreach (var _ in brain.WriteAsync(Sum("Count from 1 to 30, with commas.", 60), default)) if (pieces++ == 0) watch.Restart();
        var speed = pieces > 1 ? (pieces - 1) / watch.Elapsed.TotalSeconds : 0;
        var right = said.ToString().Contains("42", StringComparison.Ordinal);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{settings.Name} {(right ? "answers rightly" : $"answered 17 + 25 with \"{said.ToString().Trim()}\"")}, {speed:F0} words a second."));
        return right ? 0 : 6;
    }

    /// <summary>Lets the ears listen to a sentence that Windows itself has spoken into a file, and measures how long they take.</summary>
    /// <param name="word">A word that has to be heard.</param>
    public static async Task<int> EarsAsync(AppPaths paths, string wav, string word)
    {
        var all = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(paths.BrainSettings), GatewayJson.Default.BrainSettings);
        if (all?.Ears is not { } settings) { Console.WriteLine("The ears are not set up."); return 3; }
        using var ears = new Ears(settings, TimeProvider.System, NullLogger.Instance);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await ears.WakeAsync(default);
            var woke = watch.Elapsed.TotalSeconds;
            watch.Restart();
            var said = (await ears.HearAsync(Pcm(await File.ReadAllBytesAsync(wav)), "auto", "", default))["text"]?.GetValue<string>() ?? "";
            var right = said.Contains(word, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"The PC {(right ? "understood a spoken sentence" : "misheard a spoken sentence")}: \"{said}\". It woke up in {woke:F1} s and wrote it down in {watch.Elapsed.TotalSeconds:F1} s."));
            return right ? 0 : 6;
        }
        catch (PipeException e) { Console.WriteLine($"The ears do not work. {e.Message}"); return 5; }
    }
    private static byte[] Pcm(byte[] wav)
    {
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var n = BitConverter.ToInt32(wav, at + 4);
            if (Encoding.ASCII.GetString(wav, at, 4) == "data") return wav[(at + 8)..Math.Min(wav.Length, at + 8 + (n & ~1))];
            at += 8 + n + (n & 1);
        }
        return [];
    }

    private static ModelAsk Sum(string question, int tokens) => new(Prompt.System("Answer shortly."), new StringBuilder().User(question).Answer(), null, tokens, 0);
}
