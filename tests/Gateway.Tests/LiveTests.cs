using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PcRemote.Core;
using SkiaSharp;
using Panel = PcRemote.Gateway.Monitor;

namespace PcRemote.Gateway.Tests;

/// <summary>The program behind the live screen, spoken to over its real pipe. The phone is played here: it takes the pieces, draws them, and compares with what the PC shows, point by point.</summary>
public sealed class LiveTests : IDisposable
{
    private sealed class Desk : IDisplay
    {
        public volatile Panel[] Panels = [new(1, "Screen 1", 0, 0, 800, 600, true)];
        public volatile bool None, Throw;
        public volatile string On = "Default";
        public string Desktop => On;
        public byte[] Points = new byte[800 * 600 * 4];
        private GCHandle _held;
        public int Grabs, Closed;
        public IReadOnlyList<Panel> Monitors() => Panels;
        public bool Grab(Panel m, out nint pixels, out int stride)
        {
            if (Throw) throw new InvalidOperationException("made up");
            Grabs++;
            (pixels, stride) = (0, m.Width * 4);
            if (None) return false;
            if (_held.IsAllocated) _held.Free();
            lock (this) if (Points.Length != m.Width * m.Height * 4) Points = new byte[m.Width * m.Height * 4];
            _held = GCHandle.Alloc(Points, GCHandleType.Pinned);
            pixels = _held.AddrOfPinnedObject();
            return true;
        }
        public MouseAt At = new(10, 20, 1);
        public MouseAt Mouse() => At;
        public void Fill(int x, int y, int w, int h, Func<int, int, uint> colour)
        {
            var width = Panels[0].Width;
            for (var j = y; j < y + h; j++) for (var i = x; i < x + w; i++) BinaryPrimitives.WriteUInt32LittleEndian(Points.AsSpan((j * width + i) * 4), colour(i, j) | 0xFF000000);
        }
        public void Dispose() { Closed++; if (_held.IsAllocated) _held.Free(); }
    }

    private sealed class Hand : IKeys
    {
        public readonly ConcurrentQueue<string> Did = new();
        public readonly HashSet<string> Down = [];
        public string Have = "from the PC";
        public void Move(int x, int y) => Did.Enqueue($"move {x} {y}");
        public void Button(int button, bool down) { Did.Enqueue($"button {button} {down}"); lock (Down) if (down) Down.Add("b" + button); else Down.Remove("b" + button); }
        public void Wheel(int across, int down) => Did.Enqueue($"wheel {across} {down}");
        public void Key(int code, bool extended, bool down) { Did.Enqueue($"key {code} {down}"); lock (Down) if (down) Down.Add("k" + code); else Down.Remove("k" + code); }
        public void Type(string text) => Did.Enqueue("type " + text);
        public void Lock() => Did.Enqueue("lock");
        public string? Clipboard() => Have;
        public void SetClipboard(string text) => Have = text;
        public void Dispose() => Did.Enqueue("gone");
    }

    /// <summary>What the phone does with the pieces.</summary>
    private sealed class Phone(NamedPipeClientStream line) : IAsyncDisposable
    {
        public byte[] Glass = []; public int W, H, Hellos, Frames; public string State = ""; public long Bytes; public bool Ack = true; public string? Clip; public MouseAt Mouse; public int Pongs;
        public readonly List<(int Bytes, int Rects)> Seen = [];
        private uint _last;
        public async Task<bool> TakeAsync(int milliseconds = 5000)
        {
            using var stop = new CancellationTokenSource(milliseconds);
            byte[]? m;
            try { m = await LiveWire.ReadAsync(line, LiveWire.Most, stop.Token); } catch (OperationCanceledException) { return false; }
            if (m is null) throw new EndOfStreamException();
            Bytes += m.Length;
            JsonNode Json() => JsonNode.Parse(m.AsSpan(1))!;
            switch (m[0])
            {
                case LiveEngine.Hello: Hellos++; (W, H, State) = (Json()["w"]!.GetValue<int>(), Json()["h"]!.GetValue<int>(), Json()["state"]!.GetValue<string>()); if (Glass.Length != W * H * 4) Glass = new byte[W * H * 4]; break;
                case LiveEngine.State: State = Json()["state"]!.GetValue<string>(); break;
                case LiveEngine.Cursor: Mouse = new(BinaryPrimitives.ReadInt16LittleEndian(m.AsSpan(2)), BinaryPrimitives.ReadInt16LittleEndian(m.AsSpan(4)), m[1]); break;
                case LiveEngine.Clip: Clip = Encoding.UTF8.GetString(m, 1, m.Length - 1); break;
                case LiveEngine.Pong: Pongs++; break;
                case LiveEngine.Frame: Draw(m); break;
            }
            return true;
        }
        private void Draw(byte[] m)
        {
            Frames++;
            var seq = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(1));
            Assert.True(seq > _last); _last = seq;
            var (n, at) = (BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(5)), 7);
            Seen.Add((m.Length, n));
            for (var i = 0; i < n; i++)
            {
                int U(int o) => BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(at + o));
                var (x, y, w, h, length) = (U(0), U(2), U(4), U(6), BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(at + 9)));
                using var piece = SKBitmap.Decode(m.AsSpan(at + 13, length), new SKImageInfo(m[at + 8] == LiveEngine.HalfJpeg ? (w + 1) / 2 : w, m[at + 8] == LiveEngine.HalfJpeg ? (h + 1) / 2 : h, SKColorType.Bgra8888, SKAlphaType.Opaque));
                Assert.NotNull(piece);
                using var full = piece.Width == w ? piece.Copy() : piece.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear));
                Assert.True(x + w <= W && y + h <= H);
                for (var row = 0; row < h; row++) full.GetPixelSpan().Slice(row * full.RowBytes, w * 4).CopyTo(Glass.AsSpan(((y + row) * W + x) * 4));
                at += 13 + length;
            }
            Assert.Equal(m.Length, at);
            if (Ack) _ = SayAsync(new JsonObject { ["ack"] = seq });
        }
        private readonly SemaphoreSlim _one = new(1, 1);
        public async Task SayAsync(JsonObject o) { await _one.WaitAsync(); try { await LiveWire.WriteAsync(line, Encoding.UTF8.GetBytes(o.ToJsonString()), default); } finally { _one.Release(); } }
        public Task SayAsync(string json) => SayAsync((JsonObject)JsonNode.Parse(json)!);
        public async Task RawAsync(byte[] bytes) => await LiveWire.WriteAsync(line, bytes, default);
        public int Wrong(Desk d) { if (Glass.Length != d.Points.Length) return int.MaxValue; var n = 0; for (var i = 0; i < Glass.Length; i += 4) if (Glass[i] != d.Points[i] || Glass[i + 1] != d.Points[i + 1] || Glass[i + 2] != d.Points[i + 2]) n++; return n; }
        public async Task UntilExactAsync(Desk d, int seconds = 15) { var end = Environment.TickCount64 + seconds * 1000; while (Wrong(d) > 0) { if (Environment.TickCount64 > end) Assert.Fail($"{Wrong(d)} of {W * H} points are still wrong after {Frames} pictures"); await TakeAsync(500); } }
        public async ValueTask DisposeAsync() => await line.DisposeAsync();
    }

    private readonly string _name = "PcRemoteTest-live-" + Guid.NewGuid().ToString("N");
    private readonly Desk _desk = new();
    private readonly Hand _hand = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _run;
    private void Start(TimeSpan? patience = null) => _run = new LiveHost(_name, [], () => _desk, () => _hand, null, TimeProvider.System, NullLogger.Instance) { Patience = patience ?? TimeSpan.FromMinutes(5) }.RunAsync(_stop.Token);
    private async Task<Phone> CallAsync()
    {
        // On Linux a caller can still reach the ear of the line that is just ending. The phone joins again then, and so does this one.
        for (var i = 0; ; i++)
        {
            var line = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await line.ConnectAsync(5000);
            var phone = new Phone(line);
            try { if (await phone.TakeAsync()) return phone; } catch (Exception e) when (e is IOException && i < 20) { /* Too early. */ }
            await line.DisposeAsync(); await Task.Delay(100);
        }
    }
    public void Dispose() { _stop.Cancel(); _run?.Wait(5000); _stop.Dispose(); }

    [Fact]
    public async Task What_the_phone_draws_is_the_screen_to_the_last_point()
    {
        // Hard edges, fine text-like patterns, smooth colours and noise.
        _desk.Fill(0, 0, 800, 600, (x, y) => y < 200 ? (uint)((x ^ y) % 3 == 0 ? 0 : 0xFFFFFF) : y < 400 ? (uint)(x * 255 / 800 << 16 | y * 255 / 600 << 8 | 90) : 0x1B4F72);
        Start();
        await using var phone = await CallAsync();
        await phone.UntilExactAsync(_desk);
        Assert.Equal((800, 600, "open", 1), (phone.W, phone.H, phone.State, phone.Hellos)); Assert.Equal(new MouseAt(10, 20, 1), phone.Mouse);
        // Nothing changes: then nothing is sent any more.
        var (before, frames) = (phone.Bytes, phone.Frames); while (await phone.TakeAsync(700)) { } Assert.Equal((before, frames), (phone.Bytes, phone.Frames));
        // One letter: a small piece, exact at once.
        _desk.Fill(300, 300, 12, 16, (_, _) => 0xFF8800);
        await phone.TakeAsync(); Assert.Equal(0, phone.Wrong(_desk)); Assert.True(phone.Bytes - before < 40_000, $"{phone.Bytes - before} bytes for one letter");
    }

    [Fact]
    public async Task Sizes_that_do_not_fit_the_tiles_and_a_new_size_in_the_middle()
    {
        foreach (var (w, h) in new[] { (801, 603), (64, 64), (1, 1), (65, 129), (1366, 768) })
        {
            _desk.Panels = [new(1, "Screen 1", 0, 0, w, h, true)]; _desk.Points = new byte[w * h * 4];
            _desk.Fill(0, 0, w, h, (x, y) => (uint)(x * 7919 + y * 104729) & 0xFFFFFF);
            if (_run is null) Start();
            await using var phone = await CallAsync();
            Assert.Equal((w, h), (phone.W, phone.H));
            var end = Environment.TickCount64 + 8000; while (phone.Frames < 2 && Environment.TickCount64 < end) await phone.TakeAsync(500);
            Assert.True(Close(phone.Glass, _desk.Points) < 12, $"{w}x{h}: {Close(phone.Glass, _desk.Points)}");
        }
    }
    /// <summary>The average difference of a colour. Noise is sent as a very fine photo, which is not exact.</summary>
    private static double Close(byte[] a, byte[] b) { long d = 0; for (var i = 0; i < a.Length; i++) if (i % 4 != 3) d += Math.Abs(a[i] - b[i]); return d / (a.Length * 0.75); }

    [Fact]
    public async Task A_phone_that_does_not_keep_up_gets_no_queue_of_old_pictures()
    {
        Start();
        await using var phone = await CallAsync(); phone.Ack = false;
        var film = 0u; using var run = new Timer(_ => { film += 9973; _desk.Fill(0, 0, 800, 600, (x, y) => film + (uint)(x / 40 * 5000 + y / 40 * 300)); }, null, 0, 20);
        while (await phone.TakeAsync(1200)) { }
        Assert.InRange(phone.Frames, 1, 3);
        // It wakes up: then it gets the picture of now.
        phone.Ack = true; await phone.SayAsync("""{"again":true}"""); await run.DisposeAsync(); await Task.Delay(100);
        await phone.UntilExactAsync(_desk);
    }

    [Fact]
    public async Task The_mouse_and_the_keys_arrive_in_order_and_nothing_stays_down()
    {
        _desk.Panels = [new(1, "Screen 1", 0, 0, 800, 600, true), new(2, "Screen 2", -1280, 100, 640, 480, false)];
        Start();
        var phone = await CallAsync();
        await phone.SayAsync("""{"p":[100.4,50.6]}"""); await phone.SayAsync("""{"b":[0,true]}"""); await phone.SayAsync("""{"b":[0,false]}"""); await phone.SayAsync("""{"w":[0,-120]}"""); await phone.SayAsync("""{"t":"Grüße 👋"}"""); await phone.SayAsync("""{"k":"c","m":["Ctrl"]}""");
        await Until(() => _hand.Did.Count >= 9);
        Assert.Equal(["move 100 51", "button 0 True", "button 0 False", "wheel 0 -120", "type Grüße 👋", "key 17 True", "key 67 True", "key 67 False", "key 17 False"], _hand.Did);
        // The second monitor stands to the left. The phone always counts from the corner of what it sees.
        await phone.SayAsync("""{"monitor":2}"""); while (phone.W != 640) await phone.TakeAsync(); await phone.SayAsync("""{"p":[10,10]}"""); await Until(() => _hand.Did.Contains("move -1270 110"));
        await phone.SayAsync("""{"copy":true}"""); while (phone.Clip is null) await phone.TakeAsync(); Assert.Equal("from the PC", phone.Clip); await phone.SayAsync("""{"ping":1}"""); while (phone.Pongs == 0) await phone.TakeAsync();
        // The line breaks while a key and a button are held.
        await phone.SayAsync("""{"k":"Shift","down":true}"""); await phone.SayAsync("""{"b":[1,true]}"""); await Until(() => { lock (_hand.Down) return _hand.Down.Count == 2; });
        await phone.DisposeAsync(); await Until(() => { lock (_hand.Down) return _hand.Down.Count == 0; }); await Until(() => _hand.Did.Last() == "gone"); Assert.Equal(1, _desk.Closed);
        // And he comes back.
        await using var again = await CallAsync(); Assert.Equal(1, again.Hellos);
    }

    [Theory]
    [InlineData("nonsense")] [InlineData("[]")] [InlineData("{}")] [InlineData("""{"p":"x"}""")] [InlineData("""{"p":[1]}""")] [InlineData("""{"p":[null,2]}""")] [InlineData("""{"b":[7,true]}""")] [InlineData("""{"b":[0,"yes"]}""")]
    [InlineData("""{"k":"NoSuchKey"}""")] [InlineData("""{"k":5}""")] [InlineData("""{"k":"A","m":[5]}""")] [InlineData("""{"w":[1e300,1]}""")] [InlineData("""{"monitor":"two"}""")] [InlineData("""{"monitor":99}""")] [InlineData("""{"view":[1,2,3,"x"]}""")] [InlineData("""{"ack":-1}""")] [InlineData("""{"ack":99999999999}""")] [InlineData("""{"t":""}""")] [InlineData("""{"paste":7}""")] [InlineData("""{"view":[null,null,null,null]}""")] [InlineData("""{"view":[0,0,1e999,1]}""")] [InlineData("""{"w":[null,null]}""")] [InlineData("""{"b":[null,true]}""")] [InlineData("""{"k":null}""")] [InlineData("""{"k":"A","m":[null]}""")]
    [InlineData("""{"monitor":null}""")] [InlineData("""{"ack":null}""")] [InlineData("""{"ack":"x"}""")] [InlineData("""{"a":1,"a":2}""")] [InlineData("""{"p":[5,null]}""")]
    public async Task Nonsense_from_the_phone_does_nothing_and_ends_nothing(string said)
    {
        Start();
        await using var phone = await CallAsync();
        await phone.RawAsync(Encoding.UTF8.GetBytes(said)); await phone.SayAsync("""{"t":"still here"}""");
        await Until(() => _hand.Did.Contains("type still here"));
        Assert.DoesNotContain(_hand.Did, d => d.StartsWith("button", StringComparison.Ordinal) || d.StartsWith("move", StringComparison.Ordinal));
        lock (_hand.Down) Assert.Empty(_hand.Down);
    }

    [Fact]
    public async Task A_message_of_an_impossible_length_ends_this_line_and_no_other()
    {
        Start();
        await using (var line = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous)) { await line.ConnectAsync(5000); var room = new byte[1 << 20]; using var soon = new CancellationTokenSource(8000); try { await line.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F, 1, 2, 3 }); while (await line.ReadAsync(room, soon.Token) > 0) { } } catch (IOException) { /* Closed. */ } }
        await using var phone = await CallAsync(); await phone.UntilExactAsync(_desk);
    }

    [Fact]
    public async Task No_picture_a_permission_window_and_a_screen_that_fails()
    {
        Start();
        await using (var phone = await CallAsync())
        {
            await phone.UntilExactAsync(_desk);
            _desk.None = true; while (phone.State != "none") await phone.TakeAsync(); _desk.None = false; while (phone.State != "open") await phone.TakeAsync();
            _desk.On = "Winlogon"; while (phone.State != "secure") await phone.TakeAsync(); Assert.Equal(2, phone.Hellos);
            _desk.Throw = true;
            // Linux may say "reset" instead of "ended". Both are an ended line, for the gateway as well.
            await Assert.ThrowsAnyAsync<IOException>(async () => { for (var i = 0; i < 50; i++) await phone.TakeAsync(500); });
        }
        // The next line begins anew.
        _desk.Throw = false; _desk.On = "Default"; await using var next = await CallAsync(); await next.UntilExactAsync(_desk);
    }

    [Fact]
    public async Task It_ends_by_itself_when_nobody_needs_it_any_more()
    {
        Start(TimeSpan.FromSeconds(1.5));
        await using (var phone = await CallAsync()) { await phone.TakeAsync(); await Task.Delay(2500); Assert.False(_run!.IsCompleted); }
        await _run!.WaitAsync(TimeSpan.FromSeconds(8));
    }

    [Theory]
    [InlineData("Enter", 0x0D, false)] [InlineData("a", 0x41, false)] [InlineData("Z", 0x5A, false)] [InlineData("5", 0x35, false)] [InlineData("F1", 0x70, false)] [InlineData("F12", 0x7B, false)] [InlineData("Left", 0x25, true)] [InlineData("win", 0x5B, true)]
    public void Keys_have_the_numbers_of_windows(string name, int code, bool extended) => Assert.Equal((code, extended), KeyNames.Find(name));
    [Theory]
    [InlineData("F25")] [InlineData("F0")] [InlineData("")] [InlineData("ä")] [InlineData("Shutdown")]
    public void Other_names_are_no_keys(string name) => Assert.Null(KeyNames.Find(name));

    private static async Task Until(Func<bool> look) { for (var i = 0; i < 400; i++) { if (look()) return; await Task.Delay(20); } throw new TimeoutException(); }
}
