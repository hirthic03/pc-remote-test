using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

/// <summary>
/// Stands in for llama-server. Its "model file" is a small script, read again for every question:
/// Actions come from "acts" and the sorting of questions from "boxes", each a list of { "if", "say" }. Without them it only talks.
/// { "slowStartMs": 0, "delayMs": 5, "rules": [ { "if": "regex", "say": "words", "dieAfter": 3, "status": 500 } ] }
/// The first rule whose pattern is found in the newest part of the prompt wins. Every prompt is written down beside the script.
/// </summary>
internal static partial class FakeLlama
{
    public static async Task<int> RunAsync(string[] args)
    {
        string Of(string name) => args[Array.IndexOf(args, name) + 1];
        var script = Of("-m");
        JsonNode Script() => JsonNode.Parse(File.ReadAllText(script))!;
        var key = Environment.GetEnvironmentVariable("LLAMA_API_KEY");
        File.WriteAllText(script + ".arguments", string.Join(' ', args));
        if (Script()["badModel"] is not null) { Console.Error.WriteLine("error: the model could not be loaded"); return 1; }
        await Task.Delay(Script()["slowStartMs"]?.GetValue<int>() ?? 0);
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls($"http://{Of("--host")}:{Of("--port")}");
        var app = b.Build();
        app.MapGet("/health", () => "ok");
        app.MapPost("/completion", async http =>
        {
            if (http.Request.Headers.Authorization != $"Bearer {key}") { http.Response.StatusCode = 401; return; }
            var ask = (await JsonNode.ParseAsync(http.Request.Body))!;
            var prompt = ask["prompt"]!.GetValue<string>();
            // Only reading the fixed beginning.
            if (ask["n_predict"]!.GetValue<int>() == 0) { File.AppendAllText(script + ".warmed", ask.ToJsonString() + "\n"); http.Response.ContentType = "text/event-stream"; await http.Response.WriteAsync("data: {\"content\":\"\",\"stop\":true}\n\n"); return; }
            var shape = ask["json_schema"];
            if (shape is not null)
            {
                var (list, otherwise) = shape["properties"]?["box"] is not null ? ("boxes", """{"box":"talk"}""") : shape["properties"]?["same"] is not null ? ("compares", """{"asked":"it","found":"it","same":"yes"}""") : ("acts", """{"tool":"answer","args":{}}""");
                var about = list == "boxes" ? prompt[prompt.LastIndexOf("Newest message:", StringComparison.Ordinal)..] : prompt[Math.Max(0, prompt.LastIndexOf("Clock: ", StringComparison.Ordinal))..];
                var act = Script()[list]?.AsArray().FirstOrDefault(r => Regex.IsMatch(about, r!["if"]!.GetValue<string>(), RegexOptions.Singleline | RegexOptions.IgnoreCase))?["say"];
                File.AppendAllText(script + ".shaped", ask.ToJsonString() + "\n");
                http.Response.ContentType = "text/event-stream";
                await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { content = act is JsonValue v ? v.GetValue<string>() : act?.ToJsonString() ?? otherwise, stop = false })}\n\ndata: {{\"content\":\"\",\"stop\":true}}\n\n");
                return;
            }
            // The notes that the AI writes for itself before an answer: from "notes", else none.
            if (ask["grammar"]?.GetValue<string>() is { } own && own.StartsWith("root ::= [A-Za-z] ", StringComparison.Ordinal))
            {
                var note = Script()["notes"]?.AsArray().FirstOrDefault(r => Regex.IsMatch(prompt, r!["if"]!.GetValue<string>(), RegexOptions.Singleline | RegexOptions.IgnoreCase))?["say"]?.GetValue<string>() ?? "";
                http.Response.ContentType = "text/event-stream";
                await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { content = note, stop = false })}\n\ndata: {{\"content\":\"\",\"stop\":true}}\n\n");
                return;
            }
            // How it came to a number: from "sums", else it was no calculation. What is to be compared: from "values", else nothing.
            if (ask["grammar"]?.GetValue<string>() is { } g && (g.Contains("none", StringComparison.Ordinal) || g.Contains("line", StringComparison.Ordinal)))
            {
                var sum = Script()[g.Contains("line", StringComparison.Ordinal) ? "values" : "sums"]?.AsArray().FirstOrDefault(r => Regex.IsMatch(prompt, r!["if"]!.GetValue<string>(), RegexOptions.Singleline | RegexOptions.IgnoreCase))?["say"]?.GetValue<string>() ?? "none";
                http.Response.ContentType = "text/event-stream";
                await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { content = sum, stop = false })}\n\ndata: {{\"content\":\"\",\"stop\":true}}\n\n");
                return;
            }
            File.AppendAllText(script + ".asked", ask.ToJsonString() + "\n");
            var newest = prompt[Math.Max(0, Math.Max(prompt.LastIndexOf("Clock: ", StringComparison.Ordinal), prompt.LastIndexOf("<|im_start|>user", StringComparison.Ordinal) is var u && prompt.IndexOf("Clock: ", StringComparison.Ordinal) < 0 ? u : 0))..];
            var rule = Script()["rules"]!.AsArray().First(r => Regex.IsMatch(newest, r!["if"]!.GetValue<string>(), RegexOptions.Singleline | RegexOptions.IgnoreCase))!;
            if (rule["status"] is { } status) { http.Response.StatusCode = status.GetValue<int>(); await http.Response.WriteAsync("""{"error":{"message":"the question is too long"}}"""); return; }
            http.Response.ContentType = "text/event-stream";
            var n = 0;
            foreach (Match word in Pieces().Matches(rule["say"]!.GetValue<string>()))
            {
                if (rule["dieAfter"]?.GetValue<int>() == n++) Environment.Exit(7);
                await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(new { content = word.Value, stop = false })}\n\n", http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
                await Task.Delay(rule["delayMs"]?.GetValue<int>() ?? Script()["delayMs"]?.GetValue<int>() ?? 5, http.RequestAborted);
            }
            await http.Response.WriteAsync("data: {\"content\":\"\",\"stop\":true}\n\n");
        });
        await app.RunAsync();
        return 0;
    }

    [GeneratedRegex(@"\s*\S+\s?|\s+")] private static partial Regex Pieces();
}
