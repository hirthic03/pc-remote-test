using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Stands in for the engine that runs DeepSeek (maya-ds4) and for nvidia-smi. It speaks the engine's own words on its input and output.
/// What it does comes from the script in FAKE_MAYA: { "slowStartMs": 0, "fail": "words", "tokenMs": 2, "dieAfter": 3, "rules": [ { "if": "regex", "say": "words" } ] }
/// Its letters are those of the small test model: the number of a token is its byte + 3.
/// </summary>
internal static class FakeMaya
{
    private static JsonNode Script() => JsonNode.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("FAKE_MAYA")!))!;

    public static int Card()
    {
        if (Script()["noCard"] is not null) { Console.Error.WriteLine("NVIDIA-SMI has failed"); return 9; }
        Console.WriteLine("0, GPU-11111111-2222-3333-4444-555555555555, NVIDIA GeForce RTX 5060 Ti, 591.44, 8188, 12.0");
        return 0;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        if (!File.Exists("ds4.txt") || !File.Exists("tensors.txt") || !File.Exists("engram.bin")) { Console.Error.WriteLine("bad pack"); return 1; }
        if (args.Contains("--pack-info")) return 0;
        var log = Environment.GetEnvironmentVariable("FAKE_MAYA") + ".log";
        await File.AppendAllTextAsync(log, "start " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + " " + string.Join(' ', args) + "\n");
        var orders = new BlockingCollection<string?>();
        _ = Task.Run(() => { while (Console.In.ReadLine() is { } l) orders.Add(l); orders.Add(null); });
        var ready = DateTime.UtcNow.AddMilliseconds(Script()["slowStartMs"]?.GetValue<int>() ?? 0);
        while (DateTime.UtcNow < ready) if (orders.TryTake(out var o, 20) && o is null or "QUIT") { await File.AppendAllTextAsync(log, "quit\n"); return 0; }
        if (Script()["fail"]?.GetValue<string>() is { } why) { Console.Error.WriteLine(why); return 1; }
        void Say(string line) { Console.Out.Write(line + "\n"); Console.Out.Flush(); }
        Say("INFO engine_kind=ds4 dspark=0 vision=0");
        Say("READY " + args[Array.IndexOf(args, "--max-context") + 1]);
        foreach (var order in orders.GetConsumingEnumerable())
        {
            if (order is null or "QUIT") break;
            if (!order.StartsWith("GEN ", StringComparison.Ordinal)) continue;
            var ids = order[(order.LastIndexOf(' ') + 1)..].Split(',').Select(i => int.Parse(i, CultureInfo.InvariantCulture)).ToList();
            var prompt = Encoding.UTF8.GetString([.. ids.Where(i => i is >= 3 and < 259).Select(i => (byte)(i - 3))]);
            await File.AppendAllTextAsync(log, "asked " + prompt.ReplaceLineEndings("⏎") + "\n");
            var script = Script();
            var say = script["rules"]?.AsArray().FirstOrDefault(r => Regex.IsMatch(prompt, r!["if"]!.GetValue<string>(), RegexOptions.Singleline | RegexOptions.IgnoreCase))?["say"]?.GetValue<string>() ?? "I do not know.";
            var (count, reason, most) = (0, "stop", int.Parse(order.Split(' ')[1], CultureInfo.InvariantCulture));
            foreach (var b in Encoding.UTF8.GetBytes(say))
            {
                if (count >= most) { reason = "length"; break; }
                if (orders.TryTake(out var next, script["tokenMs"]?.GetValue<int>() ?? 0)) { if (next is null) return 0; if (next == "STOP") { reason = "cancel"; break; } }
                Say("T " + (b + 3).ToString(CultureInfo.InvariantCulture));
                if (++count == script["dieAfter"]?.GetValue<int>()) Environment.Exit(3);
            }
            if (reason == "cancel") await File.AppendAllTextAsync(log, "stopped\n");
            Say(string.Create(CultureInfo.InvariantCulture, $"DONE {count} {ids.Count} 1.0 2.0 {reason}"));
        }
        await File.AppendAllTextAsync(log, "quit\n");
        return 0;
    }
}
