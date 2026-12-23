using System.Globalization;
using System.Text;
using PcRemote.Gateway;
using SkiaSharp;
using Monitor = PcRemote.Gateway.Monitor;

/// <summary>
/// A pretend desktop: a window with text that can be typed into, a button, a box that can be dragged and a list that scrolls. It writes down what the mouse and the keys did.
/// Files beside it change it: "desk-secure" (a permission window), "desk-none" (no picture), "desk-two" (a second monitor), "desk-size" (width x height), "desk-film" (a film runs).
/// </summary>
internal sealed class FakeDesk(string root)
{
    private readonly Lock _gate = new();
    public string Typed = "", Clip = "copied on the PC";
    public (int X, int Y) Mouse = (400, 300), Box = (900, 500);
    public bool Green, Dragging, Locked;
    public int Scroll, Version = 1;
    public readonly HashSet<string> Down = [];
    public bool Has(string file) => File.Exists(Path.Combine(root, "desk-" + file));
    public void Note(string what) { lock (_gate) File.AppendAllText(Path.Combine(root, "live.txt"), what + "\n"); }
    public (int W, int H) Size { get { if (!Has("size")) return (1920, 1080); var p = File.ReadAllText(Path.Combine(root, "desk-size")).Trim().Split('x'); return (int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture)); } }

    public void Change(Action deed) { lock (_gate) { deed(); Version++; } }

    private static readonly SKTypeface? Face = new[] { "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", @"C:\Windows\Fonts\segoeui.ttf", @"C:\Windows\Fonts\arial.ttf" }.Where(File.Exists).Select(f => SKTypeface.FromFile(f)).FirstOrDefault(f => f is not null);

    public void Draw(SKCanvas c, int w, int h, int monitor, long tick)
    {
        lock (_gate)
        {
            using var fill = new SKPaint { IsAntialias = true };
            using var font = new SKFont(Face ?? SKTypeface.Empty, 22);
            void Block(float x, float y, float bw, float bh, uint colour, float round = 0) { fill.Color = new SKColor(colour); c.DrawRoundRect(x, y, bw, bh, round, round, fill); }
            void Text(string s, float x, float y, uint colour, float size = 22) { fill.Color = new SKColor(colour); font.Size = size; c.DrawText(s, x, y, SKTextAlign.Left, font, fill); }
            c.Clear(new SKColor(monitor == 1 ? 0xFF1B4F72 : 0xFF4A235A));
            if (Has("secure") || Locked)
            {
                Block(w / 2f - 340, h / 2f - 170, 680, 340, 0xFFF3F3F3, 10); Text(Locked ? "Type your password" : "Do you want to allow this app to make changes?", w / 2f - 300, h / 2f - 90, 0xFF111111, 26);
                Text(new string('*', Typed.Length), w / 2f - 300, h / 2f, 0xFF111111, 30); Block(w / 2f - 300, h / 2f + 70, 250, 60, 0xFF0067C0, 6); Text("Yes", w / 2f - 200, h / 2f + 110, 0xFFFFFFFF, 26);
                return;
            }
            Block(120, 90, 760, 560, 0xFFFFFFFF, 8); Block(120, 90, 760, 44, 0xFFE8EEF4, 8); Text("offer.txt", 140, 120, 0xFF222222);
            var y = 180f;
            foreach (var line in ("Offer for the clinic\nPrice: RM 12,480.00\n" + Typed).Split('\n').TakeLast(14)) { Text(line + (line.Length == 0 ? " " : ""), 150, y, 0xFF1A1A1A); y += 34; }
            Block(150, 580, 160, 48, Green ? 0xFF1E8E3E : 0xFF9AA0A6, 6); Text("Save", 200, 612, 0xFFFFFFFF);
            Block(Box.X, Box.Y, 160, 120, 0xFFF4B400, 8); Text("drag me", Box.X + 34, Box.Y + 66, 0xFF222222);
            Block(940, 90, 420, 360, 0xFFFDFDFD, 8);
            for (var i = 0; i < 9; i++) Text($"Customer {i + Scroll}", 970, 134 + i * 36, 0xFF333333, 20);
            if (Has("film")) for (var i = 0; i < 40; i++) Block((float)((tick * 7 + i * 97) % (w - 60)), (float)((tick * 3 + i * 61) % (h - 60)), 60, 60, (uint)(0xFF000000 | (uint)(i * 6500000 + tick * 991)), 4);
            Block(0, h - 48, w, 48, 0xF0202A33); Text(DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), w - 90, h - 16, 0xFFFFFFFF);
        }
    }
}

internal sealed class FakeDisplay(FakeDesk desk) : IDisplay
{
    private SKBitmap? _picture;
    private long _tick;
    private (int, bool, bool, bool, int, string) _shown;
    public string Desktop => desk.Has("secure") || desk.Locked ? "Winlogon" : "Default";
    public IReadOnlyList<Monitor> Monitors() { var (w, h) = desk.Size; return desk.Has("two") ? [new(1, "Screen 1", 0, 0, w, h, true), new(2, "Screen 2", w, 0, 1280, 1024, false)] : [new(1, "Screen 1", 0, 0, w, h, true)]; }
    public bool Grab(Monitor m, out nint pixels, out int stride)
    {
        (pixels, stride) = (0, 0);
        if (desk.Has("none")) return false;
        var state = (desk.Version, desk.Has("secure"), desk.Locked, desk.Has("film"), m.Id, DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture));
        if (_picture is null || _picture.Width != m.Width || _picture.Height != m.Height) { _picture?.Dispose(); _picture = new SKBitmap(new SKImageInfo(m.Width, m.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)); _shown = default; }
        if (state != _shown || desk.Has("film")) { using var c = new SKCanvas(_picture); desk.Draw(c, m.Width, m.Height, m.Id, ++_tick); c.Flush(); _shown = state; }
        (pixels, stride) = (_picture.GetPixels(), _picture.RowBytes);
        return true;
    }
    public MouseAt Mouse() => new(desk.Mouse.X, desk.Mouse.Y, 1);
    public void Dispose() => _picture?.Dispose();
}

internal sealed class FakeKeys(FakeDesk desk) : IKeys
{
    public void Move(int x, int y) => desk.Change(() => { desk.Mouse = (x, y); if (desk.Dragging) desk.Box = (x - 80, y - 60); });
    public void Button(int button, bool down)
    {
        var (x, y) = desk.Mouse;
        desk.Note($"button {button} {(down ? "down" : "up")} {x},{y}");
        desk.Change(() =>
        {
            if (down) desk.Down.Add("button" + button); else desk.Down.Remove("button" + button);
            if (button != 0) return;
            if (down && x >= 150 && x < 310 && y >= 580 && y < 628) desk.Green = !desk.Green;
            desk.Dragging = down && x >= desk.Box.X && x < desk.Box.X + 160 && y >= desk.Box.Y && y < desk.Box.Y + 120;
        });
    }
    public void Wheel(int across, int down) { desk.Note($"wheel {across} {down}"); desk.Change(() => desk.Scroll = Math.Max(0, desk.Scroll + down / 30)); }
    public void Key(int code, bool extended, bool down)
    {
        desk.Note($"key {code} {(down ? "down" : "up")}");
        desk.Change(() =>
        {
            if (down) desk.Down.Add("key" + code); else desk.Down.Remove("key" + code);
            if (!down) return;
            if (code == 8 && desk.Typed.Length > 0) desk.Typed = desk.Typed[..^1];
            if (code == 13) { if (desk.Locked) { desk.Locked = false; desk.Typed = ""; } else desk.Typed += "\n"; }
            if (code == 'V' && desk.Down.Contains("key17")) desk.Typed += desk.Clip;
        });
    }
    // What was typed is never written down, in the pretend PC neither.
    public void Type(string text) { desk.Note($"typed {new StringInfo(text).LengthInTextElements}"); desk.Change(() => desk.Typed += text); }
    public void Lock() { desk.Note("lock"); desk.Change(() => { desk.Locked = true; desk.Typed = ""; }); }
    public string? Clipboard() => desk.Clip;
    public void SetClipboard(string text) => desk.Clip = text;
    public void Dispose() => desk.Note($"left down: {string.Join(' ', desk.Down)}");
}

/// <summary>Files with the rights of whoever runs the stage. A file called "closed" is closed to the owner, "locked" is held by a program.</summary>
internal sealed class FakeFiles(string root) : IFileHelp
{
    public string Home => Path.Combine(root, "home");
    public T AsOwner<T>(Func<T> work) => work();
    public Microsoft.Win32.SafeHandles.SafeFileHandle? OpenAnyway(string path) => null;
    public IFrozen? Freeze(string path) => File.Exists(Path.Combine(root, "no-snapshot")) ? null : new Still();
    private sealed class Still : IFrozen { public Microsoft.Win32.SafeHandles.SafeFileHandle? Open(string path) => File.OpenHandle(path + ".still"); public void Dispose() { } }
    public void Recycle(string path) { var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName; if (Directory.Exists(path)) Directory.Move(path, Path.Combine(bin, Path.GetFileName(path))); else File.Move(path, Path.Combine(bin, Path.GetFileName(path)), true); }
}

/// <summary>Runs the live screen inside the stage.</summary>
internal sealed class FakeLauncher(PcRemote.Core.AppPaths paths, string root, Microsoft.Extensions.Logging.ILogger logger) : ILiveLauncher, IDisposable
{
    public void Dispose() => _stop?.Dispose();
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private static FakeDesk? _desk;
    public bool Running => _stop is { IsCancellationRequested: false } && !_run.IsCompleted;
    private string? _why;
    public string? Why => Running ? null : _why;
    public async Task<string> StartAsync(DateTimeOffset until)
    {
        Stop();
        _why = null;
        if (File.Exists(Path.Combine(root, "desk-broken"))) throw new RefusedException("Windows did not start the live screen: made up.");
        var name = $"{paths.PipePrefix}.live.{Guid.NewGuid():N}";
        var stop = _stop = new CancellationTokenSource();
        var desk = _desk ??= new FakeDesk(root);
        var host = new LiveHost(name, [], () => new FakeDisplay(desk), () => new FakeKeys(desk), new LiveFiles(new FakeFiles(root), Path.Combine(root, "files")), TimeProvider.System, logger) { Patience = File.Exists(Path.Combine(root, "desk-patience")) ? TimeSpan.FromSeconds(3) : TimeSpan.FromMinutes(15) };
        _run = Task.Run(async () => { try { await host.RunAsync(stop.Token); } catch (Exception e) { Console.Error.WriteLine(e); throw; } }, CancellationToken.None);
        _ = Task.Run(async () => { while (!stop.IsCancellationRequested) { if (File.Exists(paths.Closed)) await stop.CancelAsync(); if (File.Exists(Path.Combine(root, "desk-icon"))) { _why = ILiveLauncher.AtPc; await stop.CancelAsync(); } await Task.Delay(200); } });
        await Task.Delay(50);
        return name;
    }
    public void Stop() { _stop?.Cancel(); try { _run.Wait(3000); } catch (AggregateException) { /* Ended. */ } }
    public void Attention() => new FakeKeys(_desk!).Lock();
}
