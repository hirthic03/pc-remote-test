using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>One action that went well, saved as a button. It runs without the AI, but through the same judge, the same card and the same log.</summary>
public sealed record Recipe([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("tool")] string Tool, [property: JsonPropertyName("args")] JsonObject Args, [property: JsonPropertyName("says")] string Says);

public sealed class Recipes(AppPaths paths, ChatStore chats, ChainedLog log)
{
    public const int Most = 30;
    private readonly Lock _gate = new();

    public IReadOnlyList<Recipe> All()
    {
        lock (_gate)
        {
            try { return AtomicFile.ReadOrNull(paths.Recipes) is { } b ? JsonSerializer.Deserialize(b, GatewayJson.Default.IReadOnlyListRecipe) ?? [] : []; }
            catch (JsonException) { return []; }
        }
    }

    public Recipe? Find(string id) => All().FirstOrDefault(r => r.Id == id);

    public Recipe Save(string chat, long n, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40 || name.Any(char.IsControl)) throw new RefusedException("Give the button a name of up to 40 letters.");
        if (chats.Line(chat, n)?.Data is not { } data || JsonNode.Parse(data) is not JsonObject d || d["call"] is not JsonObject args) throw new RefusedException("Only something that was done can become a button.");
        // Checked again, as if it came from the AI: the book may have changed since then.
        var call = ToolBook.Check(d["tool"]?.GetValue<string>(), args);
        if (call.Tool.Box == "own") throw new RefusedException("This cannot become a button.");
        if (call.Tool.Name == "undo") throw new RefusedException("Undo cannot become a button.");
        lock (_gate)
        {
            var all = All();
            if (all.Count >= Most) throw new RefusedException($"The most is {Most} buttons. Delete one first.");
            var r = new Recipe(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), name, call.Tool.Name, call.Args, call.Say());
            Write([.. all, r]);
            log.Write("button", $"\"{name}\" was saved: {call.Say()}");
            return r;
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var all = All();
            if (all.FirstOrDefault(r => r.Id == id) is not { } gone) return false;
            log.Write("button", $"\"{gone.Name}\" was deleted");
            Write([.. all.Where(r => r.Id != id)]);
            return true;
        }
    }

    private void Write(IReadOnlyList<Recipe> all) => AtomicFile.Write(paths.Recipes, JsonSerializer.SerializeToUtf8Bytes(all, GatewayJson.Default.IReadOnlyListRecipe));
}

/// <summary>Presses a saved button: one action, no AI.</summary>
public sealed class RecipeWorker(Recipe recipe, Doer doer) : IWorker
{
    public Task WakeAsync(CancellationToken stop) => Task.CompletedTask;

    public async Task WorkAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop)
    {
        var call = ToolBook.Check(recipe.Tool, recipe.Args.DeepClone().AsObject());
        // Nothing from outside has been read: the action was fixed when the owner saved it.
        var o = await doer.DoAsync(turn, call, outside: false, 1, 6000, stop);
        turn.Did(o.Line, Agent.Data(call.Args, call.Args, call.Tool.Name, o));
        turn.Write(o.Result);
    }
}
