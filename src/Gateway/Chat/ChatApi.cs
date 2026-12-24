using PcRemote.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcRemote.Gateway;

public sealed record SayRequest([property: JsonPropertyName("text")] string? Text);
public sealed record SaveRecipe([property: JsonPropertyName("chat")] string? Chat, [property: JsonPropertyName("n")] long N, [property: JsonPropertyName("name")] string? Name);
public sealed record Switch([property: JsonPropertyName("on")] bool On);
public sealed record Pressed([property: JsonPropertyName("chat")] string Chat);
public sealed record YesNo([property: JsonPropertyName("yes")] bool? Yes, [property: JsonPropertyName("proof")] System.Text.Json.Nodes.JsonObject? Proof = null, [property: JsonPropertyName("all")] bool All = false, [property: JsonPropertyName("draft")] System.Text.Json.Nodes.JsonObject? Draft = null, [property: JsonPropertyName("say")] string? Say = null);
public sealed record ChatView([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("lines")] IReadOnlyList<ChatLine> Lines, [property: JsonPropertyName("follow")] long? Follow);
public sealed record Started([property: JsonPropertyName("follow")] long Follow);

internal static partial class ChatApi
{
    public const int MaxText = 24_000;

    public static void Map(RouteGroupBuilder signedIn)
    {
        signedIn.MapGet("/chats", (ChatStore chats) => Results.Json(chats.List(), GatewayJson.Default.IReadOnlyListChatHead));
        signedIn.MapPost("/chats", (ChatStore chats) => Results.Json(chats.Create(), GatewayJson.Default.ChatHead));
        signedIn.MapGet("/chats/{id}", (string id, ChatStore chats, Turns turns) =>
            chats.Exists(id) ? Results.Json(new ChatView(id, chats.Lines(id), turns.RunningIn == id ? turns.Before : null), GatewayJson.Default.ChatView) : Api.Say(404, "That chat is gone."));
        signedIn.MapPost("/chats/{id}/delete", (string id, ChatStore chats, Turns turns, Thoughts thoughts, ChainedLog log) =>
        {
            if (turns.RunningIn == id) return Api.Say(409, "This chat is still being answered. Stop it first.");
            thoughts.Forget(id);
            log.Write("chat", "a chat was deleted");
            return chats.Delete(id) ? Results.NoContent() : Api.Say(404, "That chat is gone.");
        });
        signedIn.MapPost("/chats/{id}/say", async (string id, HttpContext http, ChatStore chats, Turns turns, ChainedLog log) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.SayRequest, 1_000_000) is not { Text: { } raw } || raw.Trim() is not { Length: > 0 } text) return Api.Say(400, "Type something first.");
            if (text.Length > MaxText) return Api.Say(400, $"That is too long: {text.Length} letters. The most is {MaxText}. Send it in two parts.");
            if (!chats.Exists(id)) return Api.Say(404, "That chat is gone.");
            // What was said stays in the conversation. The log only notes that a question was asked.
            log.Write("chat", $"a question was asked, {text.Length} letters");
            return turns.TryStart(id, text) is { } follow ? Results.Json(new Started(follow), GatewayJson.Default.Started) : Api.Say(409, "One question at a time. The last one is still being answered.");
        });
        signedIn.MapPost("/approvals/{id}", async (string id, HttpContext http, Approvals approvals) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.YesNo, 200_000) is not { Yes: { } yes } answer) return Api.Say(400, "Yes or no?");
            if (answer.Say is { Length: > 2000 }) return Api.Say(400, "That is too long.");
            // He may change the mail and then want the AI to change it further, so what he typed is taken in both cases.
            var wrong = answer.Draft is not null ? approvals.Wrong(id, answer.Draft) : yes ? approvals.Wrong(id, null) : null;
            if (yes && wrong is not null) return Api.Say(422, wrong);
            return approvals.Answer(id, yes, answer.Proof, answer.All, answer.Say?.Trim()) ? Results.NoContent() : Api.Say(409, "That is settled already, or it waited too long.");
        });
        signedIn.MapPost("/chats/{id}/undo/{n:long}", async (string id, long n, Undoer undoer, HttpContext http) =>
        {
            try { return Results.Json(new SayRequest(await undoer.UndoAsync(id, n, http.RequestAborted)), GatewayJson.Default.SayRequest); }
            catch (Exception e) when (e is RefusedException or PipeException) { return Api.Say(409, e.Message); }
        });
        signedIn.MapGet("/pictures/{id}", (string id, Pictures pictures) => pictures.Find(id) is { } png ? Results.Bytes(png, "image/png") : Api.Say(404, "That picture is gone. Pictures are kept for half an hour."));
        signedIn.MapGet("/alerts", (Alerts alerts) => Results.Json(alerts.View(), GatewayJson.Default.AlertView));
        signedIn.MapPost("/alerts", async (HttpContext http, Alerts alerts, ChainedLog log) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.PushAddress) is not { } a) return Api.Say(400, "The browser gave no address.");
            try { alerts.TurnOn(a); } catch (RefusedException e) { return Api.Say(400, e.Message); }
            log.Write("alerts", "alerts were turned on");
            return Results.NoContent();
        });
        signedIn.MapPost("/alerts/off", (Alerts alerts, ChainedLog log) => { alerts.TurnOff(); log.Write("alerts", "alerts were turned off"); return Results.NoContent(); });
        signedIn.MapPost("/alerts/test", async (Alerts alerts, HttpContext http) => await alerts.SendAsync(Alerts.Test, http.RequestAborted) is { } why ? Api.Say(409, why) : Results.NoContent());
        signedIn.MapGet("/reminders", (Reminders reminders) => Results.Json(reminders.View(), GatewayJson.Default.IReadOnlyListReminderView));
        signedIn.MapPost("/reminders", async (HttpContext http, Reminders reminders, ChainedLog log) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.NewReminder) is not { Text: { } text } r) return Api.Say(400, "What shall I remind you of?");
            if (!DateTime.TryParseExact(r.At, "yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)) return Api.Say(400, "Choose a day and a time.");
            try { log.Write("change", "a reminder was set by hand"); reminders.Add(text, at, Reminders.Parse(r.Every) is { Unit: "month" or "year", Day: 0 } e ? e with { Day = at.Day } : Reminders.Parse(r.Every)); return Results.NoContent(); }
            catch (RefusedException e) { return Api.Say(409, e.Message); }
        });
        // His voice. It is held in memory until it is written down, and is never kept.
        signedIn.MapPost("/ears/wake", async (AppPaths paths, HttpContext http) =>
        {
            try { await Pipe.AskAsync(paths.Pipe("brain"), "ears-wake", [], TimeSpan.FromSeconds(65), "The AI service on the PC is not running.", http.RequestAborted); return Results.NoContent(); }
            catch (PipeException e) { return Api.Say(409, e.Message); }
        });
        signedIn.MapPost("/ears/{language}", async (string language, AppPaths paths, HttpContext http, PostBox post, ChatStore chats) =>
        {
            const int Most = Ears.Rate * 2 * Ears.MostSeconds;
            if (language is not ("en" or "ms" or "ta" or "auto")) return Api.Say(400, "That language is not known here.");
            if (http.Request.ContentType != "application/octet-stream") return Api.Say(415, "That is no speech.");
            if (http.Request.ContentLength is not (> 0 and <= Most) || http.Request.ContentLength % 2 != 0) return Api.Say(413, "That piece of speech is too long.");
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = Most;
            var pcm = new byte[(int)http.Request.ContentLength];
            try { await http.Request.Body.ReadExactlyAsync(pcm, http.RequestAborted); } catch (EndOfStreamException) { return Api.Say(400, "Not all of it arrived."); }
            try
            {
                var said = await Pipe.AskAsync(paths.Pipe("brain"), "hear", new System.Text.Json.Nodes.JsonObject { ["pcm"] = Convert.ToBase64String(pcm), ["language"] = language, ["names"] = Names(post, chats) }, TimeSpan.FromSeconds(190), "The AI service on the PC is not running.", http.RequestAborted);
                return Results.Text(said!.ToJsonString(), "application/json");
            }
            catch (PipeException e) { return Api.Say(409, e.Message); }
        });
        signedIn.MapGet("/mail", (PostBox post) => Results.Json(post.View(), GatewayJson.Default.IReadOnlyListMailView));
        signedIn.MapPost("/mail", async (HttpContext http, PostBox post) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.NewMail) is not { } n) return Api.Say(400, "Type your address and the password.");
            try { await post.ConnectAsync(n, http.RequestAborted); return Results.NoContent(); }
            catch (RefusedException e) { return Api.Say(409, e.Message); }
        });
        signedIn.MapPost("/mail/remove", async (HttpContext http, PostBox post) => await Api.ReadAsync(http, GatewayJson.Default.NewMail) is { Address: { } a } && post.Remove(a) ? Results.NoContent() : Api.Say(404, "That account is gone."));
        signedIn.MapPost("/reminders/{id}/done", (string id, Reminders reminders) => reminders.Tick(id) ? Results.NoContent() : Api.Say(404, "That reminder is gone."));
        signedIn.MapPost("/reminders/{id}/delete", (string id, Reminders reminders, ChainedLog log) =>
        {
            if (reminders.All().All(r => r.Id != id)) return Api.Say(404, "That reminder is gone.");
            log.Write("change", "a reminder was deleted by hand");
            reminders.Remove([id]);
            return Results.NoContent();
        });
        signedIn.MapGet("/ask-first", (Trust trust) => Results.Json(new Switch(trust.Strict), GatewayJson.Default.Switch));
        signedIn.MapPost("/ask-first", async (HttpContext http, Trust trust, ChainedLog log) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.Switch) is not { } s) return Api.Say(400, "On or off?");
            log.Write("setting", s.On ? "the AI asks before every change" : "the AI asks only where it must");
            trust.Strict = s.On;
            return Results.NoContent();
        });
        signedIn.MapGet("/recipes", (Recipes recipes) => Results.Json(recipes.All(), GatewayJson.Default.IReadOnlyListRecipe));
        signedIn.MapPost("/recipes", async (HttpContext http, Recipes recipes) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.SaveRecipe) is not { Chat: { } chat, Name: { } name } ask) return Api.Say(400, "Give the button a name.");
            try { recipes.Save(chat, ask.N, name); return Results.NoContent(); } catch (RefusedException e) { return Api.Say(409, e.Message); }
        });
        signedIn.MapPost("/recipes/{id}/delete", (string id, Recipes recipes) => recipes.Delete(id) ? Results.NoContent() : Api.Say(404, "That button is gone."));
        signedIn.MapPost("/recipes/{id}/press", (string id, Recipes recipes, ChatStore chats, Turns turns, Doer doer, ChainedLog log) =>
        {
            if (recipes.Find(id) is not { } r) return Api.Say(404, "That button is gone.");
            if (turns.RunningIn is not null) return Api.Say(409, "One thing at a time. The last question is still being answered.");
            log.Write("button", $"\"{r.Name}\" was pressed");
            var chat = chats.Create().Id;
            return turns.TryStart(chat, r.Name, new RecipeWorker(r, doer)) is null ? Api.Say(409, "One thing at a time. The last question is still being answered.") : Results.Json(new Pressed(chat), GatewayJson.Default.Pressed);
        });
        // The big model, which thinks behind the chat.
        signedIn.MapGet("/think", async (Thoughts thoughts, HttpContext http) => Results.Text((await thoughts.ViewAsync(http.RequestAborted)).ToJsonString(), "application/json"));
        signedIn.MapPost("/chats/{id}/think/{n:long}", async (string id, long n, Thoughts thoughts, HttpContext http) => await thoughts.StartAsync(id, n, wished: true, http.RequestAborted) is { } why ? Api.Say(409, why) : Results.NoContent());
        signedIn.MapPost("/think/stop", (Thoughts thoughts) => { thoughts.Stop(); return Results.NoContent(); });
        signedIn.MapPost("/think/auto", async (HttpContext http, Thoughts thoughts) =>
        {
            if (await Api.ReadAsync(http, GatewayJson.Default.YesNo) is not { Yes: { } yes }) return Api.Say(400, "Yes or no?");
            thoughts.SetAuto(yes);
            return Results.NoContent();
        });
        signedIn.MapPost("/turn/stop", (Turns turns) => { turns.Stop(); return Results.NoContent(); });
        signedIn.MapGet("/turn/follow", FollowAsync);
        signedIn.MapPost("/brain/wake", (Turns turns) => { turns.Wake(); return Results.NoContent(); });
        signedIn.MapGet("/brain", async (ILanes lanes, HttpContext http) => await TryAsync(() => lanes.StateAsync(http.RequestAborted)));
        signedIn.MapPost("/brain/leave-card", async (ILanes lanes, Thoughts thoughts, HttpContext http) => await TryAsync(async () => { await thoughts.FreeCardAsync(http.RequestAborted); return await lanes.LeaveCardAsync(http.RequestAborted); }));
    }

    /// <summary>Names that he uses, so that they are written as he writes them and not as they sound.</summary>
    internal static string Names(PostBox post, ChatStore chats)
    {
        var all = post.People().Take(15).ToList();
        foreach (System.Text.RegularExpressions.Match m in chats.Said(40).SelectMany(t => Name().Matches(t)))
            if (!all.Contains(m.Value, StringComparer.OrdinalIgnoreCase) && !AgentPrompts.IsSmallWord(m.Value)) all.Add(m.Value);
        var s = "";
        foreach (var n in all) { if (s.Length + n.Length > 180) break; s += (s.Length > 0 ? ", " : "") + n; }
        return s.Length == 0 ? "" : s + ".";
    }
    /// <summary>A capital letter in the middle of a sentence.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[\p{Ll},]\s)\p{Lu}\p{Ll}{2,20}(?:\s\p{Lu}\p{Ll}{2,20}){0,2}\b")] private static partial System.Text.RegularExpressions.Regex Name();

    private static async Task<IResult> TryAsync(Func<Task<System.Text.Json.Nodes.JsonNode?>> work)
    {
        try { return Results.Text((await work())?.ToJsonString() ?? "{}", "application/json"); }
        catch (ModelException e) { return Api.Say(503, e.Message); }
    }

    /// <summary>Sends the events of the running question as they come. The connection ends when the question is answered, or when the session does.</summary>
    private static async Task FollowAsync(HttpContext http, IHostApplicationLifetime life, Turns turns, Sessions sessions, PhoneStore phones, ClosedSign closed, long after)
    {
        http.Response.ContentType = "text/event-stream";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.StartAsync(http.RequestAborted);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, life.ApplicationStopping);
        var one = new SemaphoreSlim(1, 1);
        async Task SendAsync(string text)
        {
            await one.WaitAsync(end.Token);
            try { await http.Response.WriteAsync(text, end.Token); await http.Response.Body.FlushAsync(end.Token); }
            finally { one.Release(); }
        }
        async Task WatchAsync()
        {
            // Locking, closing the door or removing the phone cuts a stream that is already open. The sign of life also keeps the line from being dropped.
            for (var i = 1; ; i++)
            {
                await Task.Delay(1000, end.Token);
                if (closed.IsUp || !sessions.IsValid(http.Request.Cookies[Sessions.Cookie], phones.Current)) { await end.CancelAsync(); return; }
                if (i % 10 == 0) await SendAsync(": here\n\n");
            }
        }
        var watch = WatchAsync();
        try
        {
            await foreach (var e in turns.FollowAsync(after, end.Token))
                await SendAsync($"data: {JsonSerializer.Serialize(e, GatewayJson.Default.TurnEvent)}\n\n");
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { /* The phone went away, or may no longer listen. */ }
        await end.CancelAsync();
        try { await watch; } catch (Exception e) when (e is OperationCanceledException or IOException or JsonException or UnauthorizedAccessException) { }
    }
}
