using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Ties the calling thread to the desktop that takes the input now: the owner's own, a permission window or the sign-in screen.</summary>
[SupportedOSPlatform("windows")]
internal sealed class InputDesktop : IDisposable
{
    private nint _held;
    public string Name { get; private set; } = "Default";

    /// <summary>True when it is another desktop than before.</summary>
    public bool Follow()
    {
        var now = Native.OpenInputDesktop(0, false, 0x10000000);
        // Between two desktops there is none for a moment.
        if (now == 0) return false;
        var name = NameOf(now);
        if (_held != 0 && name == Name) { _ = Native.CloseDesktop(now); return false; }
        if (!Native.SetThreadDesktop(now)) { _ = Native.CloseDesktop(now); return false; }
        if (_held != 0) _ = Native.CloseDesktop(_held);
        (_held, Name) = (now, name);
        return true;
    }

    private static unsafe string NameOf(nint desktop)
    {
        var room = stackalloc char[128];
        return Native.GetUserObjectInformation(desktop, 2, room, 256, out _) ? new string(room) : "";
    }

    public void Dispose() { if (_held != 0) _ = Native.CloseDesktop(_held); _held = 0; }
}

/// <summary>Reads the screen of the session in which it runs.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDisplay : IDisplay
{
    private readonly InputDesktop _desktop = new();
    private readonly Dictionary<nint, byte> _kinds = [];
    private nint _screen, _memory, _bitmap, _old, _bits;
    private int _w, _h;
    private List<Monitor> _monitors = [];
    private long _counted;

    public WindowsDisplay()
    {
        _ = Native.SetProcessDpiAwarenessContext(-4);
        // The PC and its screen stay awake as long as somebody looks at them.
        _ = Native.SetThreadExecutionState(0x80000000 | 1 | 2);
        foreach (var (id, kind) in new (int, byte)[] { (32512, 1), (32513, 2), (32649, 3), (32514, 4), (32650, 4), (32642, 5), (32643, 6), (32644, 7), (32645, 8), (32646, 9), (32648, 10), (32515, 11) }) if (Native.LoadCursor(0, id) is not 0 and var c) _kinds[c] = kind;
    }

    public string Desktop => _desktop.Name;

    public unsafe IReadOnlyList<Monitor> Monitors()
    {
        if (_desktop.Follow()) { Drop(); _counted = 0; }
        if (_counted != 0 && Environment.TickCount64 - _counted < 1000) return _monitors;
        _counted = Environment.TickCount64;
        var all = new List<(nint Id, Native.Rect R, bool Main)>();
        var hold = GCHandle.Alloc(all);
        try { _ = Native.EnumDisplayMonitors(0, 0, &Seen, GCHandle.ToIntPtr(hold)); } finally { hold.Free(); }
        // From left to right, as they stand on the table.
        var next = all.OrderBy(m => m.R.Left).ThenBy(m => m.R.Top).Select((m, i) => new Monitor(i + 1, $"Screen {i + 1}", m.R.Left, m.R.Top, m.R.Right - m.R.Left, m.R.Bottom - m.R.Top, m.Main)).Where(m => m is { Width: > 0, Height: > 0 }).ToList();
        if (!next.SequenceEqual(_monitors)) _monitors = next;
        return _monitors;
    }

    [UnmanagedCallersOnly]
    private static unsafe int Seen(nint monitor, nint dc, Native.Rect* rect, nint state)
    {
        var about = new Native.MonitorInfo { Size = (uint)sizeof(Native.MonitorInfo) };
        if (Native.GetMonitorInfo(monitor, ref about)) ((List<(nint, Native.Rect, bool)>)GCHandle.FromIntPtr(state).Target!).Add((monitor, about.Whole, (about.Flags & 1) != 0));
        return 1;
    }

    public bool Grab(Monitor m, out nint pixels, out int stride)
    {
        (pixels, stride) = (0, 0);
        if (_screen == 0) _screen = Native.GetDC(0);
        if (_screen == 0) return false;
        if (_bitmap == 0 || _w != m.Width || _h != m.Height)
        {
            DropPicture();
            _memory = Native.CreateCompatibleDC(_screen);
            var info = new Native.BitmapInfo { Size = 40, Width = m.Width, Height = -m.Height, Planes = 1, Bits = 32 };
            _bitmap = Native.CreateDIBSection(_screen, ref info, 0, out _bits, 0, 0);
            if (_memory == 0 || _bitmap == 0) { Drop(); return false; }
            _old = Native.SelectObject(_memory, _bitmap);
            (_w, _h) = (m.Width, m.Height);
        }
        if (!Native.BitBlt(_memory, 0, 0, _w, _h, _screen, m.X, m.Y, 0x00CC0020)) { Drop(); return false; }
        _ = Native.GdiFlush();
        (pixels, stride) = (_bits, _w * 4);
        return true;
    }

    public MouseAt Mouse()
    {
        var c = new Native.CursorInfo { Size = (uint)Marshal.SizeOf<Native.CursorInfo>() };
        // A program can have a pointer of its own. It is shown as an arrow.
        return Native.GetCursorInfo(ref c) ? new MouseAt(c.X, c.Y, (c.Flags & 1) == 0 ? (byte)0 : _kinds.GetValueOrDefault(c.Cursor, (byte)1)) : new MouseAt(0, 0, 0);
    }

    private void DropPicture()
    {
        if (_memory != 0) { if (_old != 0) _ = Native.SelectObject(_memory, _old); _ = Native.DeleteDC(_memory); }
        if (_bitmap != 0) _ = Native.DeleteObject(_bitmap);
        (_memory, _bitmap, _old, _bits) = (0, 0, 0, 0);
    }
    private void Drop() { DropPicture(); if (_screen != 0) _ = Native.ReleaseDC(0, _screen); _screen = 0; }
    public void Dispose() { Drop(); _desktop.Dispose(); _ = Native.SetThreadExecutionState(0x80000000); }
}

/// <summary>Moves the mouse and presses keys as if someone sat there. It reaches every window, because it runs with the rights of Windows itself.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsKeys : IKeys
{
    private readonly InputDesktop _desktop = new();

    public WindowsKeys() { _ = Native.SetProcessDpiAwarenessContext(-4); _desktop.Follow(); Send(new Native.Input { Type = 0, X = 1, Flags = 1 }, new Native.Input { Type = 0, X = -1, Flags = 1 }); }

    private void Send(params Native.Input[] all) { _desktop.Follow(); _ = Native.SendInput((uint)all.Length, all, Marshal.SizeOf<Native.Input>()); }

    public void Move(int x, int y)
    {
        var (left, top, w, h) = (Native.GetSystemMetrics(76), Native.GetSystemMetrics(77), Native.GetSystemMetrics(78), Native.GetSystemMetrics(79));
        if (w <= 1 || h <= 1) return;
        // Windows counts from 0 to 65535 over all monitors. Half a point more hits the middle and not the edge.
        static int Scale(int at, int from, int size) => (int)Math.Clamp(((at - from) * 65536L + 32768) / size, 0, 65535);
        Send(new Native.Input { Type = 0, X = Scale(x, left, w), Y = Scale(y, top, h), Flags = 0x8000 | 0x4000 | 1 });
    }

    public void Button(int button, bool down)
    {
        // Whoever swapped the buttons in Windows means the first one all the same.
        if (Native.GetSystemMetrics(23) != 0 && button < 2) button = 1 - button;
        Send(new Native.Input { Type = 0, Flags = button switch { 0 => down ? 2u : 4u, 1 => down ? 8u : 16u, _ => down ? 32u : 64u } });
    }

    public void Wheel(int across, int down)
    {
        if (down != 0) Send(new Native.Input { Type = 0, Data = -down, Flags = 0x800 });
        if (across != 0) Send(new Native.Input { Type = 0, Data = across, Flags = 0x1000 });
    }

    private static Native.Input KeyInput(int code, bool extended, bool down) => new() { Type = 1, Key = (ushort)code, Scan = (ushort)Native.MapVirtualKey((uint)code, 0), KeyFlags = (extended ? 1u : 0) | (down ? 0 : 2u) };
    public void Key(int code, bool extended, bool down) => Send(KeyInput(code, extended, down));

    public void Type(string text)
    {
        _desktop.Follow();
        var secure = _desktop.Name != "Default";
        var sent = 0;
        foreach (var c in text.ReplaceLineEndings("\n"))
        {
            if (c is '\n' or '\t') { var code = c == '\n' ? 0x0D : 0x09; Send(KeyInput(code, false, true), KeyInput(code, false, false)); }
            else if (secure && Native.VkKeyScan(c) is >= 0 and < 0x200 and var k)
            {
                // On the sign-in screen real keys are the sure way. Caps lock must not turn a password round.
                var shift = (k & 0x100) != 0 ^ (char.IsAsciiLetter(c) && (Native.GetKeyState(0x14) & 1) != 0);
                var one = new List<Native.Input> { KeyInput(k & 0xFF, false, true), KeyInput(k & 0xFF, false, false) };
                if (shift) { one.Insert(0, KeyInput(0x10, false, true)); one.Add(KeyInput(0x10, false, false)); }
                Send([.. one]);
            }
            else Send(new Native.Input { Type = 1, Scan = c, KeyFlags = 4 }, new Native.Input { Type = 1, Scan = c, KeyFlags = 4 | 2 });
            // Some programs lose letters when a whole page comes at once.
            if (++sent % 40 == 0) Thread.Sleep(8);
        }
    }

    public void Lock() { _desktop.Follow(); _ = Native.LockWorkStation(); }

    public string? Clipboard()
    {
        string? found = null;
        With(() =>
        {
            var data = Native.GetClipboardData(13);
            if (data == 0) return;
            var at = Native.GlobalLock(data);
            if (at == 0) return;
            try { found = Marshal.PtrToStringUni(at); } finally { _ = Native.GlobalUnlock(data); }
        });
        return found;
    }

    public void SetClipboard(string text) => With(() =>
    {
        _ = Native.EmptyClipboard();
        var bytes = Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + '\0');
        var room = Native.GlobalAlloc(2, (nuint)bytes.Length);
        if (room == 0) return;
        var at = Native.GlobalLock(room);
        Marshal.Copy(bytes, 0, at, bytes.Length);
        _ = Native.GlobalUnlock(room);
        if (Native.SetClipboardData(13, room) == 0) _ = Native.GlobalFree(room);
    });

    /// <summary>The clipboard needs a window, and a thread with a window cannot change its desktop. So this has a thread of its own.</summary>
    private static void With(Action deed)
    {
        var t = new Thread(() =>
        {
            var desk = Native.OpenDesktop("Default", 0, false, 0x10000000);
            if (desk == 0 || !Native.SetThreadDesktop(desk)) return;
            var window = Native.CreateWindow(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
            try
            {
                for (var i = 0; i < 20; i++)
                {
                    if (!Native.OpenClipboard(window)) { Thread.Sleep(25); continue; }
                    try { deed(); } finally { _ = Native.CloseClipboard(); }
                    return;
                }
            }
            finally { if (window != 0) _ = Native.DestroyWindow(window); _ = Native.CloseDesktop(desk); }
        });
        t.Start();
        t.Join(TimeSpan.FromSeconds(3));
    }

    public void Dispose() => _desktop.Dispose();
}

/// <summary>
/// Starts the live screen in the session that is on the monitor now, with the rights of Windows itself, because only those may show permission windows and the sign-in screen.
/// When that session ends, for example when he signs out, it is started again in the next one, as long as the owner's signature lasts.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LiveLauncher(AppPaths paths, ILogger logger) : ILiveLauncher, IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _running;
    public bool Running { get { lock (_gate) return _running is { IsCancellationRequested: false }; } }
    private volatile string? _why;
    public string? Why => Running ? null : _why;
    /// <summary>How the program says that it was ended with the icon near the clock.</summary>
    internal const int EndedAtPc = 2;

    public async Task<string> StartAsync(DateTimeOffset until)
    {
        Stop();
        _why = null;
        var name = $"{paths.PipePrefix}.live.{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12))}";
        var stop = new CancellationTokenSource();
        lock (_gate) _running = stop;
        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => Keep(name, until, first, stop)) { IsBackground = true, Name = "live keeper" }.Start();
        if (await first.Task is { } why) { Stop(); throw new RefusedException(why); }
        return name;
    }

    public void Stop() { lock (_gate) { _running?.Cancel(); _running = null; } }

    private void Keep(string name, DateTimeOffset until, TaskCompletionSource<string?> first, CancellationTokenSource stop)
    {
        var starts = new Queue<long>();
        try
        {
            while (!stop.IsCancellationRequested && DateTimeOffset.UtcNow < until)
            {
                var session = Native.WTSGetActiveConsoleSessionId();
                // Between two sessions there is none for a moment.
                if (session == 0xFFFFFFFF) { stop.Token.WaitHandle.WaitOne(500); continue; }
                while (starts.Count > 0 && Environment.TickCount64 - starts.Peek() > 60_000) starts.Dequeue();
                if (starts.Count >= 12) { logger.LogError("The live screen ended again and again, so it was given up."); return; }
                starts.Enqueue(Environment.TickCount64);
                nint process;
                try { process = Start(session, name, until); }
                catch (Win32Exception e)
                {
                    logger.LogError(e, "The live screen could not be started.");
                    if (first.TrySetResult($"Windows did not start the live screen: {e.Message}")) return;
                    stop.Token.WaitHandle.WaitOne(2000);
                    continue;
                }
                first.TrySetResult(null);
                try
                {
                    while (true)
                    {
                        if (Native.WaitForSingleObject(process, 400) == 0)
                        {
                            _ = Native.GetExitCodeProcess(process, out var code);
                            // 0: it ended because the phone was gone for long, or it was told to.
                            if (code == EndedAtPc) { _why = ILiveLauncher.AtPc; return; }
                            if (code == 0) { if (DateTimeOffset.UtcNow >= until.AddSeconds(-2)) _why = ILiveLauncher.TimeOver; return; }
                            break;
                        }
                        if (stop.IsCancellationRequested) return;
                        if (Native.WTSGetActiveConsoleSessionId() != session) break;
                    }
                }
                finally { _ = Native.TerminateProcess(process, 0); _ = Native.CloseHandle(process); }
            }
        }
        finally { first.TrySetResult("The live screen was stopped."); lock (_gate) if (_running == stop) _running = null; stop.Cancel(); stop.Dispose(); }
    }

    private static unsafe nint Start(uint session, string name, DateTimeOffset until)
    {
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0xF01FF, out var mine)) throw new Win32Exception();
        nint token = 0;
        try
        {
            if (!Native.DuplicateTokenEx(mine, 0x02000000, 0, 2, 1, out token)) throw new Win32Exception();
            if (!Native.SetTokenInformation(token, 12, ref session, 4)) throw new Win32Exception();
            var line = $"\"{Environment.ProcessPath}\" live {name} {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)} {until.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}\0";
            fixed (char* desktop = "winsta0\\default")
            fixed (char* command = line.ToCharArray())
            {
                var start = new Native.StartupInfo { Size = (uint)sizeof(Native.StartupInfo), Desktop = desktop };
                if (!Native.CreateProcessAsUser(token, null, command, 0, 0, false, 0x08000000, 0, null, ref start, out var made)) throw new Win32Exception();
                _ = Native.CloseHandle(made.Thread);
                return made.Process;
            }
        }
        finally { _ = Native.CloseHandle(mine); if (token != 0) _ = Native.CloseHandle(token); }
    }

    /// <summary>Windows takes this only from services, and only where a policy allows it. The policy is put back at once.</summary>
    public void Attention()
    {
        const string Where = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", What = "SoftwareSASGeneration";
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Where, writable: true) ?? throw new RefusedException("Windows does not let this be done.");
        var before = key.GetValue(What);
        var allowed = before is int v && (v & 1) != 0;
        if (!allowed) key.SetValue(What, 1, Microsoft.Win32.RegistryValueKind.DWord);
        try { Native.SendSAS(false); Thread.Sleep(300); }
        catch (DllNotFoundException) { throw new RefusedException("This Windows has no way to press Ctrl+Alt+Del from outside."); }
        finally { if (!allowed) { if (before is null) key.DeleteValue(What, false); else key.SetValue(What, before); } }
    }

    public void Dispose() => Stop();

    /// <summary>Whoever is signed in at the PC may see that it is there and set it, and nothing more.</summary>
    private static unsafe nint Sign(string name)
    {
        if (!Native.ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;SY)(A;;0x100002;;;IU)", 1, out var rule, 0)) return 0;
        try { var a = new Native.SecurityAttributes { Length = (uint)sizeof(Native.SecurityAttributes), Descriptor = rule }; var made = Native.CreateEvent(ref a, true, false, name); if (made != 0) _ = Native.ResetEvent(made); return made; }
        finally { _ = Native.LocalFree(rule); }
    }

    /// <summary>The program itself: "PcRemote.Gateway.exe live (pipe) (parent) (until)".</summary>
    public static async Task<int> RunAsync(AppPaths paths, string pipe, int parent, long until)
    {
        using var stop = new CancellationTokenSource();
        var left = DateTimeOffset.FromUnixTimeSeconds(until) - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) return 0;
        stop.CancelAfter(left);
        try { var p = Process.GetProcessById(parent); _ = p.WaitForExitAsync(stop.Token).ContinueWith(_ => stop.Cancel(), TaskScheduler.Default); }
        catch (ArgumentException) { return 0; }
        // It vanishes by itself when this program ends, in whatever way. So the icon near the clock can never say something that is not true any more.
        var sign = Sign(paths.LiveSign);
        var atPc = false;
        // Copies that an earlier run left behind.
        try { if (Directory.Exists(Path.Combine(paths.AdminWork, "files"))) Directory.Delete(Path.Combine(paths.AdminWork, "files"), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Next time. */ }
        _ = Task.Run(async () =>
        {
            // The door was closed on the phone, or somebody at the PC pressed stop.
            while (!stop.IsCancellationRequested) { if (sign != 0 && Native.WaitForSingleObject(sign, 0) == 0) { atPc = true; await stop.CancelAsync(); } if (File.Exists(paths.Closed)) await stop.CancelAsync(); await Task.Delay(400); }
        });
        using var log = LoggerFactory.Create(b => b.AddEventLog(GatewayHost.NameTheEventSource).SetMinimumLevel(LogLevel.Warning));
        await new LiveHost(pipe, [ServiceSid.Of(GatewayHost.ServiceName)], () => new WindowsDisplay(), () => new WindowsKeys(), new LiveFiles(new WindowsFiles(paths), Path.Combine(paths.AdminWork, "files")), TimeProvider.System, log.CreateLogger<LiveHost>()).RunAsync(stop.Token);
        return Volatile.Read(ref atPc) ? LiveLauncher.EndedAtPc : 0;
    }
}

/// <summary>What only Windows can do for the owner's files. It runs with the rights of Windows, and borrows those of the owner where that is better.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsFiles(AppPaths paths) : IFileHelp, IDisposable
{
    public void Dispose() => _owner?.Dispose();
    private readonly Lock _gate = new();
    private Microsoft.Win32.SafeHandles.SafeAccessTokenHandle? _owner;
    private long _asked;

    /// <summary>Whoever is signed in in the session of this program. Asked anew now and then, because he may have signed in only a moment ago.</summary>
    private Microsoft.Win32.SafeHandles.SafeAccessTokenHandle? Owner()
    {
        lock (_gate)
        {
            if (_owner is not null || _asked != 0 && Environment.TickCount64 - _asked < 3000) return _owner;
            _asked = Environment.TickCount64;
            if (Native.WTSQueryUserToken((uint)Process.GetCurrentProcess().SessionId, out var token)) _owner = new(token);
            return _owner;
        }
    }

    public T AsOwner<T>(Func<T> work) => Owner() is { } o ? System.Security.Principal.WindowsIdentity.RunImpersonated(o, work) : work();

    public unsafe string Home
    {
        get
        {
            if (Owner() is not { } o) return Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";
            var size = 1024u;
            var room = stackalloc char[1024];
            return Native.GetUserProfileDirectory(o.DangerousGetHandle(), room, ref size) ? new string(room) : @"C:\Users";
        }
    }

    private static readonly Lazy<bool> Backup = new(() =>
    {
        // The right by which backup programs read everything. Windows itself has it, but it must be switched on.
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0x28, out var token)) return false;
        try { var p = new Native.Privilege { Count = 1, Attributes = 2 }; return Native.LookupPrivilegeValue(null, "SeBackupPrivilege", out p.Id) && Native.AdjustTokenPrivileges(token, false, ref p, 0, 0, 0) && Marshal.GetLastPInvokeError() == 0; }
        finally { _ = Native.CloseHandle(token); }
    });

    public Microsoft.Win32.SafeHandles.SafeFileHandle? OpenAnyway(string path)
    {
        if (!Backup.Value) return null;
        var h = Native.CreateFile(path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path, 0x80000000, 7, 0, 3, 0x02000000 | 0x08000000, 0);
        return h is 0 or -1 ? null : new(h, ownsHandle: true);
    }

    public IFrozen? Freeze(string path)
    {
        if (Path.GetPathRoot(path) is not [_, ':', '\\'] root) return null;
        var runner = new AdminRunner(paths);
        var made = runner.PowerShellAsync("param($Volume) $ErrorActionPreference = 'Stop'; $r = Invoke-CimMethod -ClassName Win32_ShadowCopy -MethodName Create -Arguments @{ Volume = $Volume; Context = 'ClientAccessible' }; if ($r.ReturnValue -ne 0) { exit 3 }; $s = Get-CimInstance Win32_ShadowCopy -Filter \"ID='$($r.ShadowID)'\"; $s.ID; $s.DeviceObject", ["-Volume", root], TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        var said = made.Out.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (made.Code != 0 || said.Length != 2 || !Guid.TryParse(said[0], out var id) || !said[1].StartsWith(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy", StringComparison.Ordinal)) return null;
        return new Frozen(this, runner, id, said[1], root);
    }

    private sealed class Frozen(WindowsFiles files, AdminRunner runner, Guid id, string device, string root) : IFrozen
    {
        public Microsoft.Win32.SafeHandles.SafeFileHandle? Open(string path) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? files.OpenAnyway($@"{device}\{path[root.Length..]}") : null;
        /// <summary>Only this one snapshot, by its number. Those that Windows or a backup program made stay.</summary>
        public void Dispose() => _ = runner.PowerShellAsync("param($Id) Get-CimInstance Win32_ShadowCopy -Filter \"ID='$Id'\" | Remove-CimInstance", ["-Id", id.ToString("B").ToUpperInvariant()], TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
    }

    /// <summary>The recycle bin belongs to the owner, so a program of his own does it.</summary>
    public unsafe void Recycle(string path)
    {
        if (Owner() is not { } o) throw new PipeException("Nobody is signed in to Windows, so there is no recycle bin. Nothing was deleted.");
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException();
        var line = $"\"{Environment.ProcessPath}\" recycle \"{path.TrimEnd('\\')}\"\0";
        fixed (char* desktop = "winsta0\\default")
        fixed (char* command = line.ToCharArray())
        {
            var start = new Native.StartupInfo { Size = (uint)sizeof(Native.StartupInfo), Desktop = desktop };
            if (!Native.DuplicateTokenEx(o.DangerousGetHandle(), 0x02000000, 0, 2, 1, out var token)) throw new Win32Exception();
            try
            {
                if (!Native.CreateProcessAsUser(token, null, command, 0, 0, false, 0x08000000, 0, null, ref start, out var made)) throw new Win32Exception();
                try
                {
                    if (Native.WaitForSingleObject(made.Process, 60_000) != 0) { _ = Native.TerminateProcess(made.Process, 1); throw new PipeException("Windows took too long to delete it."); }
                    _ = Native.GetExitCodeProcess(made.Process, out var code);
                    if (code != 0) throw new PipeException("Windows did not delete it. Perhaps a program uses it, or it belongs to Windows.");
                }
                finally { _ = Native.CloseHandle(made.Thread); _ = Native.CloseHandle(made.Process); }
            }
            finally { _ = Native.CloseHandle(token); }
        }
    }
}

[SupportedOSPlatform("windows")]
internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)] public struct Privilege { public uint Count; public long Id; public uint Attributes; }
    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool LookupPrivilegeValue(string? system, string name, out long id);
    [LibraryImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool none, ref Privilege now, uint size, nint before, nint needed);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] public static partial nint CreateFile(string path, uint access, uint share, nint security, uint how, uint flags, nint model);
    [LibraryImport("wtsapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool WTSQueryUserToken(uint session, out nint token);
    [LibraryImport("userenv.dll", EntryPoint = "GetUserProfileDirectoryW", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static unsafe partial bool GetUserProfileDirectory(nint token, char* room, ref uint size);

    private const DllImportSearchPath Here = DllImportSearchPath.System32;
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo { public uint Size; public Rect Whole, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct CursorInfo { public uint Size, Flags; public nint Cursor; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct BitmapInfo { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, Bytes; public int Across, Down; public uint Used, Important, Colour; }
    /// <summary>INPUT for 64-bit Windows: the mouse and the keyboard share the same room.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X; [FieldOffset(12)] public int Y; [FieldOffset(16)] public int Data; [FieldOffset(20)] public uint Flags;
        [FieldOffset(8)] public ushort Key; [FieldOffset(10)] public ushort Scan; [FieldOffset(12)] public uint KeyFlags;
    }
    [StructLayout(LayoutKind.Sequential)] public unsafe struct StartupInfo { public uint Size; public char* Reserved, Desktop, Title; public uint X, Y, Across, Down, Letters, Rows, Fill, Flags; public ushort Show, More; public byte* Rest; public nint In, Out, Error; }
    [StructLayout(LayoutKind.Sequential)] public struct ProcessInfo { public nint Process, Thread; public uint Id, ThreadId; }

    [LibraryImport("user32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] public static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll", EntryPoint = "OpenDesktopW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] public static partial nint OpenDesktop(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetThreadDesktop(nint desktop);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseDesktop(nint desktop);
    [LibraryImport("user32.dll", EntryPoint = "GetUserObjectInformationW")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static unsafe partial bool GetUserObjectInformation(nint thing, int what, char* room, uint size, out uint needed);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool LockWorkStation();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint SetProcessDpiAwarenessContext(nint value);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial uint SetThreadExecutionState(uint state);
    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")] [DefaultDllImportSearchPaths(Here)] public static partial nint LoadCursor(nint module, nint name);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static unsafe partial bool EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged<nint, nint, Rect*, nint, int> seen, nint state);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorInfo(ref CursorInfo info);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial short GetKeyState(int key);
    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")] [DefaultDllImportSearchPaths(Here)] public static partial uint MapVirtualKey(uint code, uint how);
    [LibraryImport("user32.dll", EntryPoint = "VkKeyScanW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] public static partial short VkKeyScan(char letter);
    [LibraryImport("user32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] public static partial uint SendInput(uint count, [In] Input[] inputs, int size);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] public static partial nint CreateWindow(uint more, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenClipboard(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GetClipboardData(uint kind);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint SetClipboardData(uint kind, nint data);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GlobalAlloc(uint flags, nuint size);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GlobalFree(nint room);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GlobalLock(nint room);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GlobalUnlock(nint room);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint CreateDIBSection(nint dc, ref BitmapInfo info, uint how, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint SelectObject(nint dc, nint thing);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint thing);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GdiFlush();
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint how);

    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial uint WTSGetActiveConsoleSessionId();
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint GetCurrentProcess();
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint handle);
    [StructLayout(LayoutKind.Sequential)] public struct SecurityAttributes { public uint Length; public nint Descriptor; public int Inherit; }
    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint version, out nint made, nint size);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial nint LocalFree(nint what);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] public static partial nint CreateEvent(ref SecurityAttributes rule, [MarshalAs(UnmanagedType.Bool)] bool manual, [MarshalAs(UnmanagedType.Bool)] bool set, string name);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial int ResetEvent(nint handle);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] public static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetExitCodeProcess(nint process, out uint code);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool TerminateProcess(nint process, uint code);
    [LibraryImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DuplicateTokenEx(nint token, uint access, nint security, int level, int kind, out nint made);
    [LibraryImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetTokenInformation(nint token, int what, ref uint value, uint size);
    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] public static unsafe partial bool CreateProcessAsUser(nint token, char* program, char* line, nint process, nint thread, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, char* folder, ref StartupInfo start, out ProcessInfo made);
    [LibraryImport("sas.dll")] [DefaultDllImportSearchPaths(Here)] public static partial void SendSAS([MarshalAs(UnmanagedType.Bool)] bool asUser);
}
