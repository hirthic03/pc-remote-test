using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>Stands in for the speech engine. What it hears is written in a file beside its model, and it notes what it was given. It can also crash, hang and talk nonsense.</summary>
internal static class FakeEars
{
    public static int Run(string model)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        void Say(string s) { output.Write(Encoding.UTF8.GetBytes(s + "\n")); output.Flush(); }
        string Mood() { try { return JsonNode.Parse(File.ReadAllText(model))?["mood"]?.GetValue<string>() ?? ""; } catch (Exception e) when (e is IOException or JsonException) { return ""; } }
        if (Mood() == "no start") return 3;
        Say("""{"ready":true}""");
        while (true)
        {
            var line = new List<byte>(); int b;
            while ((b = input.ReadByte()) is not (-1 or '\n')) line.Add((byte)b);
            if (b == -1) return 0;
            var ask = JsonNode.Parse(Encoding.UTF8.GetString([.. line]))!;
            var pcm = new byte[ask["bytes"]!.GetValue<int>()];
            input.ReadExactly(pcm);
            double e = 0; for (var i = 0; i + 1 < pcm.Length; i += 2) { var x = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i)) / 32768.0; e += x * x; }
            File.AppendAllText(model + ".heard", new JsonObject { ["seconds"] = Math.Round(pcm.Length / 32000.0, 2), ["loud"] = Math.Round(Math.Sqrt(e / Math.Max(1, pcm.Length / 2)), 4), ["language"] = ask["language"]!.GetValue<string>(), ["names"] = ask["names"]?.GetValue<string>() }.ToJsonString() + "\n");
            var mood = Mood();
            if (mood == "crash" || mood == "crash once" && !File.Exists(model + ".crashed")) { File.WriteAllText(model + ".crashed", ""); return 9; }
            if (mood == "hang") Thread.Sleep(Timeout.Infinite);
            if (mood == "slow") Thread.Sleep(4000);
            if (mood == "nonsense") { Say("this is no answer"); continue; }
            // The next line of what it is to hear.
            var book = JsonNode.Parse(File.ReadAllText(model))!; var says = book["says"]?.AsArray();
            var next = says is { Count: > 0 } ? says[0]!.DeepClone() : new JsonObject { ["text"] = "", ["language"] = null, ["sure"] = 0 };
            if (says is { Count: > 1 }) { says.RemoveAt(0); File.WriteAllText(model, book.ToJsonString()); }
            Say(next.ToJsonString());
        }
    }
}
