using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed class PipeException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The ask had arrived, but no answer came back. So it may have been done.</summary>
    public bool Begun { get; init; }
}

/// <summary>
/// How the parts of PC Remote talk to each other on this PC: one ask and one reply over a Windows named pipe.
/// A pipe has no address on any network, and Windows itself checks which account may open it.
/// </summary>
public static class Pipe
{
    public const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Answers asks until stopped. An ask that fails gets the reason as a plain sentence, and the next one is served as usual.</summary>
    /// <param name="mayConnect">Security identifiers (S-1-...) of the accounts that may ask. Everyone else is refused by Windows.</param>
    public static async Task ServeAsync(PipeAddress address, IReadOnlyList<string> mayConnect, Func<string, JsonObject, CancellationToken, Task<JsonNode?>> answer, ILogger logger, CancellationToken stop)
    {
        var name = address.Name;
        NamedPipeServerStream? next = null;
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = next ?? Open(name, mayConnect, first: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Someone else holds that name. We do not share it, we wait until it is free.
                logger.LogError(e, "The pipe {Name} cannot be opened.", name);
                await Task.Delay(TimeSpan.FromSeconds(5), stop).ContinueWith(static _ => { }, TaskScheduler.Default);
                continue;
            }
            next = null;
            try { await pipe.WaitForConnectionAsync(stop); }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                await pipe.DisposeAsync();
                continue;
            }
            // The next place at the counter is open before this one is served, so nobody ever finds it closed.
            try { next = Open(name, mayConnect, first: false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logger.LogError(e, "Another place on the pipe {Name} cannot be opened.", name); }
            _ = OneAsync(pipe, answer, logger, stop);
        }
        if (next is not null) await next.DisposeAsync();
    }

    /// <summary>One end of a pipe that stays open, for a stream instead of asks.</summary>
    internal static NamedPipeServerStream Open(string name, IReadOnlyList<string> mayConnect, bool first)
    {
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return OperatingSystem.IsWindows()
            ? OpenOnWindows(name, mayConnect, options)
            : new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static NamedPipeServerStream OpenOnWindows(string name, IReadOnlyList<string> mayConnect, PipeOptions options)
    {
        var rights = new PipeSecurity();
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        // Whoever asks can see that it is really us: only this account can put its own name here.
        rights.SetOwner(me.User!);
        // Never from another computer.
        rights.AddAccessRule(new PipeAccessRule(new System.Security.Principal.SecurityIdentifier("S-1-5-2"), PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Deny));
        rights.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        foreach (var sid in mayConnect)
            rights.AddAccessRule(new PipeAccessRule(new System.Security.Principal.SecurityIdentifier(sid), PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options, 0, 0, rights);
    }

    private static async Task OneAsync(NamedPipeServerStream pipe, Func<string, JsonObject, CancellationToken, Task<JsonNode?>> answer, ILogger logger, CancellationToken stop)
    {
        await using var held = pipe;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var ask = await ReadAsync(pipe, limit.Token);
            limit.CancelAfter(Timeout.InfiniteTimeSpan);
            // If the asker goes away, the work stops too.
            _ = pipe.ReadAsync(new byte[1], limit.Token).AsTask().ContinueWith(_ => { try { limit.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
            JsonObject reply;
            try
            {
                var body = await answer(ask["verb"]!.GetValue<string>(), ask["body"] as JsonObject ?? [], limit.Token);
                reply = new JsonObject { ["ok"] = true, ["body"] = body };
            }
            catch (PipeException e) { reply = new JsonObject { ["ok"] = false, ["error"] = e.Message }; }
            catch (OperationCanceledException) { reply = new JsonObject { ["ok"] = false, ["error"] = "Stopped." }; }
            catch (Exception e)
            {
                logger.LogError(e, "An ask over the pipe failed.");
                reply = new JsonObject { ["ok"] = false, ["error"] = "Something went wrong on the PC. The details are in its event log." };
            }
            await WriteAsync(pipe, reply, stop);
            if (OperatingSystem.IsWindows()) pipe.WaitForPipeDrain();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or InvalidOperationException or NullReferenceException)
        {
            /* The asker went away or wrote nonsense. Nobody is waiting for an answer. */
        }
    }

    /// <summary>Asks one thing. Throws <see cref="PipeException"/> with a sentence that can be shown.</summary>
    public static async Task<JsonNode?> AskAsync(PipeAddress address, string verb, JsonObject body, TimeSpan limit, string absent, CancellationToken stop)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop);
        both.CancelAfter(limit);
        var begun = false;
        try
        {
            await using var pipe = new NamedPipeClientStream(".", address.Name, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            try
            {
                for (var tries = 0; ; tries++)
                    try { await pipe.ConnectAsync(2000, both.Token); break; }
                    // It is there and only busy, because the PC is very busy. That is worth a little more patience than a part that is not there.
                    catch (TimeoutException) when (tries < 4 && OperatingSystem.IsWindows() && Directory.EnumerateFiles(@"\\.\pipe\").Any(f => f.EndsWith('\\' + address.Name, StringComparison.OrdinalIgnoreCase))) { }
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { throw new PipeException(absent, e); }
            if (OperatingSystem.IsWindows() && !MadeBy(pipe, address.Owner)) throw new PipeException("Another program pretends to be a part of PC Remote. It was not answered. Restart the PC.");
            begun = true;
            await WriteAsync(pipe, new JsonObject { ["verb"] = verb, ["body"] = body }, both.Token);
            var reply = await ReadAsync(pipe, both.Token);
            if (reply["ok"]?.GetValue<bool>() != true) throw new PipeException(reply["error"]?.GetValue<string>() ?? "No reason was given.");
            var result = reply["body"];
            reply.Remove("body");
            return result;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new PipeException("That took too long, so it was stopped.") { Begun = begun }; }
        catch (Exception e) when (e is IOException or JsonException) { throw new PipeException("The connection inside the PC broke off.", e) { Begun = begun }; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static bool MadeBy(NamedPipeClientStream pipe, string? owner)
    {
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        return pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value == (owner ?? me.User!.Value);
    }

    private static async Task WriteAsync(PipeStream pipe, JsonObject message, CancellationToken stop)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length > MaxBytes) throw new PipeException("The answer is too large.");
        var whole = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(whole, bytes.Length);
        bytes.CopyTo(whole, 4);
        await pipe.WriteAsync(whole, stop);
        await pipe.FlushAsync(stop);
    }

    private static async Task<JsonObject> ReadAsync(PipeStream pipe, CancellationToken stop)
    {
        var head = new byte[4];
        await pipe.ReadExactlyAsync(head, stop);
        var length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length is <= 0 or > MaxBytes) throw new IOException("A message had an impossible length.");
        var bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, stop);
        return JsonNode.Parse(bytes) as JsonObject ?? throw new JsonException("Not an object.");
    }
}
