using System.Buffers.Binary;
using System.IO.Pipes;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Carries messages of any kind over a pipe that stays open: four bytes with the length, then the message.</summary>
internal static class LiveWire
{
    public const int Most = 48 * 1024 * 1024, MostOrder = 2 * 1024 * 1024;

    public static async Task<byte[]?> ReadAsync(Stream from, int most, CancellationToken stop)
    {
        var head = new byte[4];
        if (await from.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, stop) < 4) return null;
        var length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length is <= 0 || length > most) throw new IOException("A message had an impossible length.");
        var bytes = new byte[length];
        await from.ReadExactlyAsync(bytes, stop);
        return bytes;
    }

    public static async Task WriteAsync(Stream to, ReadOnlyMemory<byte> message, CancellationToken stop)
    {
        var head = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head, message.Length);
        await to.WriteAsync(head, stop);
        await to.WriteAsync(message, stop);
        await to.FlushAsync(stop);
    }
}

/// <summary>
/// The program behind the open PC: the live screen at one pipe, and the files at another one beside it. Only the gateway may come to them.
/// A break of the line is no end, and neither is a look at another PC: it ends when nobody asked for anything for a quarter of an hour.
/// </summary>
internal sealed class LiveHost(string pipe, IReadOnlyList<string> mayConnect, Func<IDisplay> display, Func<IKeys> keys, LiveFiles? files, TimeProvider time, ILogger logger)
{
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(15);
    private long _used;
    public static string FilesOf(string pipe) => pipe + ".files";

    public async Task RunAsync(CancellationToken stop)
    {
        Interlocked.Exchange(ref _used, time.GetTimestamp());
        using var all = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var asks = files is null ? Task.CompletedTask : Pipe.ServeAsync(new PipeAddress(FilesOf(pipe), null), mayConnect, (verb, body, _) =>
        {
            Interlocked.Exchange(ref _used, time.GetTimestamp());
            // A slow drive must not hold up the others.
            return Task.Run(() => files.Answer(verb, body), CancellationToken.None);
        }, logger, all.Token);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await using var line = Pipe.Open(pipe, mayConnect, first: true);
                while (true)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    var left = Patience - time.GetElapsedTime(Interlocked.Read(ref _used));
                    if (left <= TimeSpan.Zero) return;
                    wait.CancelAfter(left);
                    try { await line.WaitForConnectionAsync(wait.Token); break; }
                    catch (OperationCanceledException) { if (stop.IsCancellationRequested) return; }
                }
                await ServeAsync(line, stop);
                Interlocked.Exchange(ref _used, time.GetTimestamp());
            }
        }
        finally { await all.CancelAsync(); await asks; files?.Dispose(); }
    }

    private async Task ServeAsync(NamedPipeServerStream line, CancellationToken stop)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // At most a few messages wait here: the engine sends the next picture only when the phone has drawn the last ones.
        var outbox = System.Threading.Channels.Channel.CreateBounded<byte[]>(64);
        bool Send(byte[] m)
        {
            for (var i = 0; i < 400 && !end.IsCancellationRequested; i++) { if (outbox.Writer.TryWrite(m)) return true; Thread.Sleep(25); }
            return false;
        }
        using var engine = new LiveEngine(new Late(display), keys, Send, time);
        var write = Task.Run(async () =>
        {
            try { await foreach (var m in outbox.Reader.ReadAllAsync(end.Token)) await LiveWire.WriteAsync(line, m, end.Token); }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { /* The phone is gone. */ }
            finally { await end.CancelAsync(); }
        }, CancellationToken.None);
        var read = Task.Run(async () =>
        {
            try { while (await LiveWire.ReadAsync(line, LiveWire.MostOrder, end.Token) is { } m) engine.Hear(m); }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { /* The phone is gone. */ }
            // Whatever a message does, it ends this line at most. The phone joins again, and the screen stays open for it.
            catch (Exception e) { logger.LogError(e, "A message of the phone could not be read."); }
            finally { await end.CancelAsync(); }
        }, CancellationToken.None);
        // A thread of its own, because Windows ties it to the desktop it looks at.
        var see = new TaskCompletionSource();
        new Thread(() =>
        {
            try { engine.Run(end.Token); see.SetResult(); }
            catch (Exception e) { logger.LogError(e, "The live screen failed."); see.SetResult(); }
        }) { IsBackground = true, Name = "live eye" }.Start();
        await see.Task;
        await end.CancelAsync();
        await Task.WhenAll(write, read);
    }

    /// <summary>The display is made in the thread that uses it.</summary>
    private sealed class Late(Func<IDisplay> make) : IDisplay
    {
        private IDisplay? _it;
        private IDisplay It => _it ??= make();
        public string Desktop => It.Desktop;
        public IReadOnlyList<Monitor> Monitors() => It.Monitors();
        public bool Grab(Monitor monitor, out nint pixels, out int stride) => It.Grab(monitor, out pixels, out stride);
        public MouseAt Mouse() => It.Mouse();
        public void Dispose() => _it?.Dispose();
    }
}

/// <summary>Starts and ends the program behind the live screen. Only the administrator helper has one.</summary>
public interface ILiveLauncher
{
    public const string AtPc = "Somebody at the PC ended the live screen with the icon near the clock. If that was not you, close the door on the page PC.", TimeOver = "The twelve hours of your signature are over. Open the screen again.";
    /// <summary>Returns the name of the pipe at which it waits.</summary>
    Task<string> StartAsync(DateTimeOffset until);
    void Stop();
    bool Running { get; }
    /// <summary>Why it ended the last time, for the phone. Null while it runs, and when the phone ended it itself.</summary>
    string? Why { get; }
    /// <summary>Ctrl+Alt+Del, which Windows takes from no keyboard program.</summary>
    void Attention();
}
