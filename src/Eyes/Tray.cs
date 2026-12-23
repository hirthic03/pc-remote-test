using System.Runtime.InteropServices;

namespace PcRemote.Eyes;

/// <summary>
/// The small picture near the clock. It shows that PC Remote is there, and it stops the AI's hands at once, for as long as the owner wants.
/// While the phone may see the screen, it says so, and one click there takes the screen away from the phone.
/// Reading the PC, the phone's sign-in and the Night heartbeat go on. Nothing else on the PC is touched.
/// </summary>
internal static partial class Tray
{
    private const uint Mine = 0x8001, Command = 0x111;
    private const int Toggle = 1, NoScreen = 2;
    private static Func<bool> _stopped = null!;
    private static Action<bool> _set = null!;
    private static uint _again;
    private static nint _window, _icon;
    private static string _sign = "";
    private static volatile bool _seen;

    /// <param name="stopped">Are the hands stopped now?</param>
    /// <param name="set">Stops them (true) or lets them work again (false).</param>
    /// <param name="sign">The name of what exists while the phone may see the screen.</param>
    public static void Start(Func<bool> stopped, Action<bool> set, string sign)
    {
        if (!OperatingSystem.IsWindows()) return;
        (_stopped, _set, _sign) = (stopped, set, sign);
        new Thread(Run) { IsBackground = true }.Start();
    }

    private static unsafe void Run()
    {
        using (var png = typeof(Tray).Assembly.GetManifestResourceStream("icon.png")!) { var all = new byte[png.Length]; png.ReadExactly(all); _icon = CreateIconFromResourceEx(all, (uint)all.Length, true, 0x30000, 32, 32, 0); }
        // The taskbar says this when it was started anew. Every icon has to be put there again then.
        _again = RegisterWindowMessage("TaskbarCreated");
        fixed (char* name = "PcRemote.Tray")
        {
            var kind = new Kind { Size = (uint)sizeof(Kind), Handler = &Hear, Module = GetModuleHandle(0), Name = name };
            if (RegisterClass(ref kind) == 0) return;
            // A normal window that is never shown: only such a one hears that the taskbar is back.
            _window = CreateWindow(0, name, name, 0, 0, 0, 0, 0, 0, 0, kind.Module, 0);
        }
        if (_window == 0) return;
        // At sign-in the taskbar may come later than we do.
        for (var i = 0; i < 60 && !Show(0); i++) Thread.Sleep(2000);
        new Thread(Watch) { IsBackground = true }.Start();
        while (GetMessage(out var m, 0, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
    }

    /// <summary>Looks once a second whether the phone may see the screen.</summary>
    private static void Watch()
    {
        for (; ; Thread.Sleep(1000))
        {
            var seen = Touch(false);
            if (seen == _seen) continue;
            _seen = seen;
            Show(1, seen ? "Your phone can see and use this PC now. To stop it, click the PC Remote icon near the clock." : null);
        }
    }

    /// <summary>Is the phone's screen open? With <paramref name="end"/> it is ended.</summary>
    private static bool Touch(bool end)
    {
        var h = OpenEvent(0x100002, false, _sign);
        if (h == 0) return false;
        if (end) _ = SetEvent(h);
        _ = CloseHandle(h);
        return true;
    }

    private static unsafe bool Show(uint how, string? say = null)
    {
        var n = new Note { Size = (uint)sizeof(Note), Window = _window, Id = 1, Flags = 1 | 2 | 4, Message = Mine, Icon = _icon };
        var text = (_stopped() ? "PC Remote: the AI is stopped" : "PC Remote: the AI may work") + (_seen ? "\nYour phone can see this PC" : "");
        for (var i = 0; i < text.Length; i++) n.Tip[i] = text[i];
        if (say is not null)
        {
            // Without a sound, and not while he gives a talk or plays something in full screen.
            (n.Flags, n.InfoFlags) = (n.Flags | 0x10, 1 | 0x10 | 0x80);
            for (var i = 0; i < say.Length; i++) n.Info[i] = say[i];
            for (var i = 0; i < "PC Remote".Length; i++) n.Title[i] = "PC Remote"[i];
        }
        return NotifyIcon(how, ref n);
    }

    [UnmanagedCallersOnly]
    private static nint Hear(nint window, uint message, nint what, nint more)
    {
        if (message == _again && _again != 0) Show(0);
        else if (message == Mine && (int)more is 0x202 or 0x205) Ask();
        else if (message == Command && what == Toggle) Switch();
        else if (message == Command && what == NoScreen) Touch(true);
        else return DefWindowProc(window, message, what, more);
        return 0;
    }

    private static void Switch() { _set(!_stopped()); Show(1); }

    private static void Ask()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 1, 0, _stopped() ? "The AI is stopped on this PC" : "The AI may work on this PC when you ask it on your phone");
        AppendMenu(menu, 0x800, 0, null);
        AppendMenu(menu, 0, Toggle, _stopped() ? "Let the AI work again" : "Stop the AI now");
        if (Touch(false)) AppendMenu(menu, 0, NoScreen, "Stop the phone's screen now");
        GetCursorPos(out var at);
        // Without this, the menu would stay open when something else is clicked.
        _ = SetForegroundWindow(_window);
        var chosen = TrackPopupMenu(menu, 0x100 | 0x20, at.X, at.Y, 0, _window, 0);
        if (chosen == Toggle) Switch(); else if (chosen == NoScreen) Touch(true);
        _ = DestroyMenu(menu);
    }

    [StructLayout(LayoutKind.Sequential)] private unsafe struct Kind { public uint Size, Style; public delegate* unmanaged<nint, uint, nint, nint, nint> Handler; public int ClassExtra, WindowExtra; public nint Module, Icon, Cursor, Background; public char* Menu, Name; public nint Small; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private unsafe struct Note { public uint Size; public nint Window; public uint Id, Flags, Message; public nint Icon; public fixed char Tip[128]; public uint State, Mask; public fixed char Info[256]; public uint Version; public fixed char Title[64]; public uint InfoFlags; public Guid Guid; public nint Balloon; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint What; public nint A, B; public uint Time; public Point At; public uint Private; }

    private const DllImportSearchPath Here = DllImportSearchPath.System32;
    [LibraryImport("user32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] private static partial nint CreateIconFromResourceEx([In] byte[] bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial uint RegisterWindowMessage(string name);
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] [DefaultDllImportSearchPaths(Here)] private static partial nint GetModuleHandle(nint name);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW")] [DefaultDllImportSearchPaths(Here)] private static partial ushort RegisterClass(ref Kind kind);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW")] [DefaultDllImportSearchPaths(Here)] private static unsafe partial nint CreateWindow(uint extra, char* kind, char* title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint more);
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")] [DefaultDllImportSearchPaths(Here)] private static partial nint DefWindowProc(nint window, uint message, nint a, nint b);
    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")] [DefaultDllImportSearchPaths(Here)] private static partial int GetMessage(out Message message, nint window, uint first, uint last);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int TranslateMessage(ref Message message);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")] [DefaultDllImportSearchPaths(Here)] private static partial nint DispatchMessage(ref Message message);
    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool NotifyIcon(uint how, ref Note note);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial int AppendMenu(nint menu, uint flags, nint id, string? text);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int GetCursorPos(out Point at);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int zero, nint window, nint place);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int DestroyMenu(nint menu);
    [LibraryImport("kernel32.dll", EntryPoint = "OpenEventW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial nint OpenEvent(uint rights, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int SetEvent(nint handle);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int CloseHandle(nint handle);
}
