using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace PcRemote.Gateway;

public sealed record Monitor(int Id, string Name, int X, int Y, int Width, int Height, bool Main);
/// <param name="Kind">0 hidden, 1 arrow, 2 text, 3 hand, 4 busy, 5 to 8 sizes, 9 move, 10 forbidden, 11 cross.</param>
public readonly record struct MouseAt(int X, int Y, byte Kind);

/// <summary>What can be seen. Used by one thread only, because Windows ties a thread to the desktop it looks at.</summary>
public interface IDisplay : IDisposable
{
    /// <summary>"Default" for the owner's desktop. "Winlogon" for the permission windows and the sign-in screen.</summary>
    string Desktop { get; }
    IReadOnlyList<Monitor> Monitors();
    /// <summary>The picture of a monitor, 4 bytes for each point (blue, green, red, unused). It stays valid until the next call. False when Windows gives none just now.</summary>
    bool Grab(Monitor monitor, out nint pixels, out int stride);
    MouseAt Mouse();
}

/// <summary>The owner's mouse and keyboard. Used by one thread only. Places are those of the whole desktop over all monitors.</summary>
public interface IKeys : IDisposable
{
    void Move(int x, int y);
    void Button(int button, bool down);
    void Wheel(int across, int down);
    void Key(int code, bool extended, bool down);
    void Type(string text);
    /// <summary>Locks the PC, which Windows takes from no keyboard program.</summary>
    void Lock();
    string? Clipboard();
    void SetClipboard(string text);
}

/// <summary>
/// Shows a screen on the phone and carries what the phone does back. Only what has changed is sent. A large change comes at once and a little soft, and becomes exact to the last point as soon as it stands still.
/// The phone says when it has drawn something, so on a slow line it gets fewer pictures and never old ones.
/// What is typed is passed on and nowhere kept, not in the log either.
/// </summary>
public sealed class LiveEngine(IDisplay display, Func<IKeys> keys, Func<byte[], bool> send, TimeProvider time) : IDisposable
{
    public void Dispose() { _poke.Dispose(); _orders.Dispose(); }

    public const int Tile = 64, MostText = 20_000;
    private const int RunTiles = 8, RowsTiles = 4, Window = 3;
    public const byte Hello = 1, Frame = 2, State = 3, Cursor = 4, Clip = 5, Pong = 6, Png = 0, Jpeg = 1, HalfJpeg = 2;
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(28), Calm = TimeSpan.FromMilliseconds(110), Settled = TimeSpan.FromMilliseconds(180), Dead = TimeSpan.FromSeconds(20);

    private readonly record struct Rect(int X, int Y, int W, int H) { public int Area => W * H; }
    private readonly AutoResetEvent _poke = new(false);
    private readonly Lock _gate = new();
    private readonly Dictionary<uint, (long At, int Bytes)> _flying = [];
    private readonly BlockingCollection<JsonObject> _orders = new(4000);
    private uint _seq;
    private long _acked, _input;
    private int _quality = 75, _want = -1;
    private bool _half, _again = true;
    private volatile bool _stop;
    /// <summary>Where the monitor that is shown stands on the whole desktop. The phone counts from its corner.</summary>
    private long _corner;
    private (int X, int Y, int W, int H) _view;
    /// <summary>Why it ended, in plain words, or null.</summary>
    public string? Why { get; private set; }

    /// <summary>Runs until <paramref name="stop"/>, or until the phone is gone. Two threads: one looks, one moves the mouse and types.</summary>
    public void Run(CancellationToken stop)
    {
        using var end = stop.Register(() => { _stop = true; _poke.Set(); });
        _acked = time.GetTimestamp();
        var hand = new Thread(Do) { IsBackground = true, Name = "live hand" };
        hand.Start();
        try { See(); }
        finally { _stop = true; _orders.CompleteAdding(); hand.Join(TimeSpan.FromSeconds(3)); display.Dispose(); }
    }

    // ------------------------------------------------------------------ the eye

    private unsafe void See()
    {
        byte* sent = null;
        (Monitor? m, int w, int h, int across, int down) at = default;
        byte[] soft = [];
        string? told = null, desktop = null;
        MouseAt? pointer = null;
        var (changed, looked) = (0L, 0L);
        try
        {
            while (!_stop)
            {
                int flying;
                lock (_gate) flying = _flying.Count;
                if (flying >= Window)
                {
                    if (time.GetElapsedTime(_acked) > Dead) { Why = "The phone did not answer any more."; return; }
                    _poke.WaitOne(100);
                    continue;
                }
                looked = time.GetTimestamp();
                var all = display.Monitors();
                var m = all.FirstOrDefault(x => x.Id == _want) ?? all.FirstOrDefault(x => x.Main) ?? (all.Count > 0 ? all[0] : null);
                if (m is null || !display.Grab(m, out var pixels, out var stride))
                {
                    if (told != "none") Send(State, new JsonObject { ["state"] = told = "none" });
                    _poke.WaitOne(250);
                    continue;
                }
                var now = (byte*)pixels;
                if (sent is null || at.m != m || desktop != display.Desktop || _again)
                {
                    // Another monitor, another size, another desktop, or a phone that begins anew: everything once more.
                    if (at.m?.Width != m.Width || at.m?.Height != m.Height || sent is null)
                    {
                        NativeMemory.Free(sent);
                        sent = (byte*)NativeMemory.AllocZeroed((nuint)m.Width * (nuint)m.Height * 4);
                    }
                    _again = false;
                    Interlocked.Exchange(ref _corner, ((long)m.X << 32) | (uint)m.Y);
                    desktop = display.Desktop;
                    at = (m, m.Width, m.Height, (m.Width + Tile - 1) / Tile, (m.Height + Tile - 1) / Tile);
                    soft = new byte[at.across * at.down];
                    Array.Fill(soft, (byte)2);
                    pointer = null;
                    told = desktop == "Default" ? "open" : "secure";
                    Send(Hello, new JsonObject
                    {
                        ["w"] = m.Width, ["h"] = m.Height, ["monitor"] = m.Id, ["state"] = told,
                        ["monitors"] = new JsonArray([.. all.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["w"] = x.Width, ["h"] = x.Height })]),
                    });
                }
                else if (told == "none") Send(State, new JsonObject { ["state"] = told = desktop == "Default" ? "open" : "secure" });

                if (display.Mouse() is var p && p != pointer)
                {
                    pointer = p;
                    var b = new byte[6];
                    b[0] = Cursor; b[1] = p.X >= m.X && p.Y >= m.Y && p.X < m.X + m.Width && p.Y < m.Y + m.Height ? p.Kind : (byte)0;
                    BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(2), (short)(p.X - m.X)); BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(4), (short)(p.Y - m.Y));
                    if (!send(b)) return;
                }

                // 2: never sent. 1: sent, but soft. 0: exact.
                var fresh = new bool[soft.Length];
                var many = 0;
                for (var ty = 0; ty < at.down; ty++)
                {
                    var rows = Math.Min(Tile, at.h - ty * Tile);
                    for (var tx = 0; tx < at.across; tx++)
                    {
                        var (i, width) = (ty * at.across + tx, Math.Min(Tile, at.w - tx * Tile) * 4);
                        var same = soft[i] != 2;
                        for (var y = 0; same && y < rows; y++)
                            same = new ReadOnlySpan<byte>(now + (long)(ty * Tile + y) * stride + tx * Tile * 4, width).SequenceEqual(new ReadOnlySpan<byte>(sent + (long)(ty * Tile + y) * at.w * 4 + tx * Tile * 4, width));
                        if (!same) { fresh[i] = true; many++; }
                    }
                }
                var active = time.GetElapsedTime(changed) < TimeSpan.FromSeconds(1.5) || time.GetElapsedTime(Interlocked.Read(ref _input)) < TimeSpan.FromSeconds(1.5);
                if (many > 0)
                {
                    changed = time.GetTimestamp();
                    // A small change, such as typing, a menu or a blinking line, is exact at once.
                    var exact = many * 100 < soft.Length * 12 && !_half;
                    if (!Picture(now, stride, Merge(fresh, at.across, at.down, at.w, at.h), exact)) return;
                    for (var i = 0; i < fresh.Length; i++)
                    {
                        if (!fresh[i]) continue;
                        soft[i] = exact ? (byte)0 : (byte)1;
                        var (tx, ty) = (i % at.across, i / at.across);
                        var width = Math.Min(Tile, at.w - tx * Tile) * 4;
                        for (var y = ty * Tile; y < Math.Min(at.h, (ty + 1) * Tile); y++) Buffer.MemoryCopy(now + (long)y * stride + tx * Tile * 4, sent + (long)y * at.w * 4 + tx * Tile * 4, width, width);
                    }
                    active = true;
                }
                else if (flying == 0 && time.GetElapsedTime(changed) > Settled && Next(soft, at.across, at.down) is { } sharpen)
                {
                    if (!Picture(now, stride, Merge(sharpen, at.across, at.down, at.w, at.h), exact: true)) return;
                    for (var i = 0; i < sharpen.Length; i++) if (sharpen[i]) soft[i] = 0;
                    active = true;
                }
                var rest = (active ? Quick : Calm) - time.GetElapsedTime(looked);
                if (rest > TimeSpan.Zero) _poke.WaitOne(rest);
            }
        }
        finally { NativeMemory.Free(sent); }
    }

    /// <summary>The next soft tiles to be made exact. First those that he looks at, and never so many that something new would have to wait.</summary>
    private bool[]? Next(byte[] soft, int across, int down)
    {
        var v = _view;
        var wanted = Enumerable.Range(0, soft.Length).Where(i => soft[i] == 1).ToList();
        if (wanted.Count == 0) return null;
        var pick = new bool[soft.Length];
        bool Seen(int i) => v.W > 0 && i % across * Tile < v.X + v.W && (i % across + 1) * Tile > v.X && i / across * Tile < v.Y + v.H && (i / across + 1) * Tile > v.Y;
        foreach (var i in wanted.OrderBy(i => Seen(i) ? 0 : 1).ThenBy(i => i).Take(_quality > 60 ? 160 : 48)) pick[i] = true;
        _ = down;
        return pick;
    }

    /// <summary>Tiles that lie side by side travel together. No piece gets very large, so that several can be packed at the same time.</summary>
    private static List<Rect> Merge(bool[] which, int across, int down, int w, int h)
    {
        var (all, open) = (new List<Rect>(), new Dictionary<(int, int), int>());
        for (var ty = 0; ty < down; ty++)
        {
            var next = new Dictionary<(int, int), int>();
            for (var tx = 0; tx < across; tx++)
            {
                if (!which[ty * across + tx]) continue;
                var from = tx;
                while (tx + 1 < across && which[ty * across + tx + 1] && tx + 1 - from < RunTiles) tx++;
                var (x, y) = (from * Tile, ty * Tile);
                var (rw, rh) = (Math.Min(w, (tx + 1) * Tile) - x, Math.Min(h, y + Tile) - y);
                if (open.TryGetValue((from, tx), out var i) && all[i].H < RowsTiles * Tile && all[i].Y + all[i].H == y) { all[i] = all[i] with { H = all[i].H + rh }; next[(from, tx)] = i; }
                else { next[(from, tx)] = all.Count; all.Add(new Rect(x, y, rw, rh)); }
            }
            open = next;
        }
        return all;
    }

    private unsafe bool Picture(byte* now, int stride, List<Rect> rects, bool exact)
    {
        var (packed, quality, half) = (new (byte Kind, byte[] Bytes)[rects.Count], _quality, _half);
        var from = (nint)now;
        Parallel.For(0, rects.Count, i => packed[i] = Pack(from, stride, rects[i], exact, quality, half));
        var length = 7 + packed.Sum(p => 13 + p.Bytes.Length);
        var message = new byte[length];
        message[0] = Frame;
        var seq = ++_seq;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(1), seq);
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(5), (ushort)rects.Count);
        var at = 7;
        for (var i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            var s = message.AsSpan(at);
            BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)r.X); BinaryPrimitives.WriteUInt16LittleEndian(s[2..], (ushort)r.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(s[4..], (ushort)r.W); BinaryPrimitives.WriteUInt16LittleEndian(s[6..], (ushort)r.H);
            s[8] = packed[i].Kind;
            BinaryPrimitives.WriteInt32LittleEndian(s[9..], packed[i].Bytes.Length);
            packed[i].Bytes.CopyTo(s[13..]);
            at += 13 + packed[i].Bytes.Length;
        }
        lock (_gate) _flying[seq] = (time.GetTimestamp(), length);
        return send(message);
    }

    private static (byte, byte[]) Pack(nint now, int stride, Rect r, bool exact, int quality, bool half)
    {
        using var part = new SKPixmap(new SKImageInfo(r.W, r.H, SKColorType.Bgra8888, SKAlphaType.Opaque), now + (nint)((long)r.Y * stride + r.X * 4), stride);
        if (exact)
        {
            using var png = Must(part.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub, 2)));
            // A photograph gets very large that way. At this quality no eye sees a difference.
            if (png.Size < r.Area * 1.2) return (Png, png.ToArray());
            using var fine = Must(part.Encode(new SKJpegEncoderOptions(94, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore)));
            return fine.Size < png.Size ? (Jpeg, fine.ToArray()) : (Png, png.ToArray());
        }
        if (half && r.W > 8 && r.H > 8)
        {
            using var small = new SKBitmap(new SKImageInfo((r.W + 1) / 2, (r.H + 1) / 2, SKColorType.Bgra8888, SKAlphaType.Opaque));
            if (part.ScalePixels(small.PeekPixels(), new SKSamplingOptions(SKFilterMode.Linear)))
            {
                using var less = Must(small.PeekPixels().Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore)));
                return (HalfJpeg, less.ToArray());
            }
        }
        using var jpeg = Must(part.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore)));
        return (Jpeg, jpeg.ToArray());
    }

    private static SKData Must(SKData? packed) => packed ?? throw new InvalidOperationException("A piece of the picture could not be packed.");

    private void Send(byte kind, JsonObject what)
    {
        var text = Encoding.UTF8.GetBytes(what.ToJsonString());
        var all = new byte[1 + text.Length];
        all[0] = kind;
        text.CopyTo(all, 1);
        if (!send(all)) _stop = true;
    }

    /// <summary>The phone has drawn it. How long that took says how good the line is.</summary>
    private void Drawn(uint seq)
    {
        lock (_gate)
        {
            if (!_flying.Remove(seq, out var f)) return;
            _acked = time.GetTimestamp();
            foreach (var old in _flying.Keys.Where(k => k < seq).ToList()) _flying.Remove(old);
            if (f.Bytes < 60_000) { _poke.Set(); return; }
            var took = time.GetElapsedTime(f.At).TotalMilliseconds;
            if (took > 450) { _quality = Math.Max(35, _quality - 12); _half |= _quality <= 39; }
            else if (took < 160) { _quality = Math.Min(85, _quality + 4); _half &= _quality < 55; }
        }
        _poke.Set();
    }

    // ------------------------------------------------------------------ the hand

    private static readonly System.Text.Json.JsonDocumentOptions OneOfEach = new() { AllowDuplicateProperties = false };
    /// <summary>One message of the phone. Nonsense is left alone.</summary>
    public void Hear(ReadOnlyMemory<byte> message)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(message.Span, documentOptions: OneOfEach) as JsonObject; } catch (System.Text.Json.JsonException) { return; }
        if (o is null) return;
        try
        {
            if (o["ack"] is JsonValue a) { Drawn(a.GetValue<uint>()); return; }
            if (o["ping"] is not null) { send([Pong]); return; }
            if (o["view"] is JsonArray { Count: 4 } v) { _view = (Whole(v[0]), Whole(v[1]), Whole(v[2]), Whole(v[3])); return; }
            if (o["monitor"] is JsonValue m) { _want = m.GetValue<int>(); _again = true; _poke.Set(); return; }
            if (o["again"] is not null) { lock (_gate) _flying.Clear(); _again = true; _poke.Set(); return; }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or OverflowException or NullReferenceException) { return; }
        // Whoever sends faster than Windows takes it loses the newest moves, never a key that goes up.
        try { if (!_orders.TryAdd(o, 200)) return; } catch (InvalidOperationException) { return; }
        Interlocked.Exchange(ref _input, time.GetTimestamp());
    }
    private static int Whole(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? (int)Math.Clamp(Math.Round(d), -100_000, 100_000) : throw new FormatException("Not a number.");

    private void Do()
    {
        using var hand = keys();
        var (down, buttons) = (new List<(int Code, bool Extended)>(), new HashSet<int>());
        void Key(int code, bool extended, bool press) { hand.Key(code, extended, press); if (press) down.Add((code, extended)); else down.Remove((code, extended)); }
        void Button(int b, bool press) { hand.Button(b, press); if (press) buttons.Add(b); else buttons.Remove(b); }
        try
        {
            foreach (var o in _orders.GetConsumingEnumerable())
            {
                try
                {
                    if (o["p"] is JsonArray { Count: 2 } p && Interlocked.Read(ref _corner) is var at) { var (x, y) = (Whole(p[0]), Whole(p[1])); hand.Move((int)(at >> 32) + x, (int)at + y); }
                    if (o["b"] is JsonArray { Count: 2 } b && Whole(b[0]) is >= 0 and <= 2 and var which) Button(which, b[1]!.GetValue<bool>());
                    if (o["w"] is JsonArray { Count: 2 } w) hand.Wheel(Math.Clamp(Whole(w[0]), -2400, 2400), Math.Clamp(Whole(w[1]), -2400, 2400));
                    if (o["t"] is JsonValue t && t.GetValue<string>() is { Length: > 0 and <= MostText } text) hand.Type(text);
                    if (o["k"] is JsonValue k && KeyNames.Find(k.GetValue<string>()) is { } key)
                    {
                        var with = (o["m"] as JsonArray ?? []).Select(x => KeyNames.Find(x!.GetValue<string>())).OfType<(int, bool)>().ToList();
                        foreach (var (code, ext) in with) Key(code, ext, true);
                        if (o["down"] is JsonValue d) Key(key.Code, key.Extended, d.GetValue<bool>()); else { Key(key.Code, key.Extended, true); Key(key.Code, key.Extended, false); }
                        foreach (var (code, ext) in Enumerable.Reverse(with)) Key(code, ext, false);
                    }
                    if (o["lock"] is not null) hand.Lock();
                    if (o["paste"] is JsonValue s && s.GetValue<string>() is { Length: > 0 and <= 1_000_000 } put) hand.SetClipboard(put);
                    if (o["copy"] is not null) { var have = Encoding.UTF8.GetBytes(hand.Clipboard() is { } c ? c.Length > 200_000 ? c[..200_000] : c : ""); var all = new byte[1 + have.Length]; all[0] = Clip; have.CopyTo(all, 1); send(all); }
                }
                catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException or OverflowException) { /* A message of the wrong form. */ }
                _poke.Set();
            }
        }
        finally
        {
            // The line can break in the middle of anything. No key and no button stays down on the PC.
            foreach (var (code, ext) in down.ToList()) hand.Key(code, ext, false);
            foreach (var b in buttons.ToList()) hand.Button(b, false);
        }
    }
}

/// <summary>The keys that the phone can press by name, with their numbers in Windows.</summary>
public static class KeyNames
{
    private static readonly Dictionary<string, (int Code, bool Extended)> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = (0x08, false), ["Tab"] = (0x09, false), ["Enter"] = (0x0D, false), ["Shift"] = (0x10, false), ["Ctrl"] = (0x11, false), ["Alt"] = (0x12, false), ["Pause"] = (0x13, false), ["CapsLock"] = (0x14, false),
        ["Escape"] = (0x1B, false), ["Space"] = (0x20, false), ["PageUp"] = (0x21, true), ["PageDown"] = (0x22, true), ["End"] = (0x23, true), ["Home"] = (0x24, true),
        ["Left"] = (0x25, true), ["Up"] = (0x26, true), ["Right"] = (0x27, true), ["Down"] = (0x28, true), ["PrintScreen"] = (0x2C, true), ["Insert"] = (0x2D, true), ["Delete"] = (0x2E, true),
        ["Win"] = (0x5B, true), ["Menu"] = (0x5D, true), ["VolumeMute"] = (0xAD, false), ["VolumeDown"] = (0xAE, false), ["VolumeUp"] = (0xAF, false), ["NextTrack"] = (0xB0, false), ["LastTrack"] = (0xB1, false), ["PlayPause"] = (0xB3, false),
        ["Plus"] = (0xBB, false), ["Comma"] = (0xBC, false), ["Minus"] = (0xBD, false), ["Period"] = (0xBE, false),
    };

    public static (int Code, bool Extended)? Find(string name)
    {
        if (All.TryGetValue(name, out var k)) return k;
        if (name.Length == 1 && char.ToUpperInvariant(name[0]) is (>= 'A' and <= 'Z') or (>= '0' and <= '9')) return (char.ToUpperInvariant(name[0]), false);
        return name.Length is 2 or 3 && name[0] is 'F' or 'f' && int.TryParse(name.AsSpan(1), out var f) && f is >= 1 and <= 24 ? (0x6F + f, false) : null;
    }
}
