using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Interop.UIAutomationClient;

namespace PcRemote.Gateway;

public interface IScreen
{
    /// <summary>What stands in a window: its words, and its buttons and fields with numbers.</summary>
    Task<Seen> ReadAsync(string window, int first, int room, CancellationToken stop);
    /// <summary>One line that says exactly what would be clicked or typed, and where. Throws when it may not be done.</summary>
    Task<string> ToClickAsync(string control);
    Task<string> ToTypeAsync(string control, string text);
    Task<string> ClickAsync(string control);
    Task<string> TypeAsync(string control, string text);
    Task<(string Line, Func<Task<string>> Do)> KeyAsync(string window, string key);
    (string Line, Func<byte[]> Take) Picture(string? window);
}

/// <summary>Which windows are closed to the AI, whatever it is asked.</summary>
public static partial class Windows
{
    private static readonly string[] Vaults = ["keepass", "keepassxc", "1password", "bitwarden", "lastpass", "dashlane", "nordpass", "enpass", "protonpass", "authy", "credentialuibroker"];
    public static bool IsVault(string program) => Vaults.Contains(program, StringComparer.OrdinalIgnoreCase);
    private static readonly string[] Programs = ["consent", "secHealthUI", "systemsettings", "applicationframehost.settings", "regedit", "mmc", "taskmgr", "explorer", "claude", "codex", "chatgpt", "tailscale-ipn", "globalprotect", "vpnui", "openvpn-gui", "mstsc", "anydesk", "teamviewer", "pgadmin4",
        // Editors with a command line inside.
        "code", "code - insiders", "cursor", "windsurf", "antigravity", "zed", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "datagrip64", "docker desktop", "lm studio", "ssms", "azuredatastudio"];

    [GeneratedRegex("""
        \b(online|internet|mobile)\s?-?banking | \b(maybank|m2u|cimb|public\s?bank|pbebank|rhb|hong\s?leong|ambank|ambetter|bank\s?islam|bank\s?rakyat|mybsn|affin|alliance\s?(bank|online)|ocbc|uob|hsbc|standard\s?chartered|sc\.com|citibank|aeonbank|gxbank|boostbank)
        | \b(wise|revolut|paypal|stripe|billplz|ipay88|fpx|duitnow|touch\s?'?n\s?go|tngdigital|grabpay|binance|luno|coinbase|metamask|moomoo|webull|rakuten\s?trade|kwsp|mytax|ezhasil)
        | \b(wallet|check\s?-?out|payments?|pay\s?now|credit\s?card|debit\s?card|kad\s?kredit|pembayaran|passwords?|passkeys?|kata\s?laluan|two-factor|2fa|otp|recovery\s?codes?|sign\s?-?in|log\s?-?in|log\s?masuk|api\s?keys?|secrets?)\b
        | (^|[^a-z0-9])(acme1|acmx)([^a-z0-9]|$) | windows\s?security | accounts\.google | login\. | ^night\ ?hq\b | \bhq\.nightworks\.net | (127\.0\.0\.1|localhost):479[01]\b
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Private();

    public static readonly string[] Browsers = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];

    /// <param name="address">What stands in the address bar, for a browser.</param>
    public static string? WhyClosed(string program, string title, string? address)
    {
        if (Gateway.Programs.IsClosed(program) || IsVault(program) || Programs.Contains(program, StringComparer.OrdinalIgnoreCase)) return $"The window of {program} is closed to the AI, because commands, settings or private things are in it.";
        if (Browsers.Contains(program, StringComparer.OrdinalIgnoreCase) && address is null) return "The address of that page cannot be read, so the page is closed to the AI. A page could be a bank.";
        if (address?.Length is null or 0 && PathRules.NamesClosedFile(title)) return "That window is closed to the AI, because its title names something secret or sealed.";
        foreach (var text in new[] { title, address }) if (text is not null && Private().Match(text) is { Success: true } m) return $"That window is closed to the AI, because \"{m.Value.Trim()}\" looks like money, a sign-in or something secret.";
        return null;
    }
}

/// <summary>
/// Reads and uses windows through Windows' own accessibility layer, the one that screen readers use. It names controls instead of guessing at pixels.
/// Before every click, the window and the control are looked at again. If anything is not as it was, nothing is clicked.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class Screen(TimeProvider time) : IScreen
{
    private sealed record Control(IUIAutomationElement Element, nint Window, int Process, string Program, string Title, string Name, int Kind, DateTimeOffset Until)
    {
        /// <summary>The words beside it when the owner was asked. "Yes" beside "Delete one file?" is another button than "Yes" beside "Delete all?".</summary>
        public string? Beside { get; set; }
    }

    private const int Button = 50000, CheckBox = 50002, ComboBox = 50003, Edit = 50004, Link = 50005, ListItem = 50007, MenuItem = 50011, Radio = 50013, Tab = 50019, Words = 50020, TreeItem = 50024, DataItem = 50029, Document = 50030, Split = 50031, Dialog = 50032;
    private static readonly Dictionary<int, string> Kinds = new() { [Button] = "button", [CheckBox] = "check box", [ComboBox] = "choice", [Edit] = "field", [Link] = "link", [ListItem] = "entry", [MenuItem] = "menu", [Radio] = "option", [Tab] = "tab", [TreeItem] = "entry", [DataItem] = "row", [Document] = "text area", [Split] = "button" };
    // Kind, name, usable, password, out of sight, value.
    private static readonly int[] Wanted = [30003, 30005, 30010, 30019, 30022, 30045];
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(15);
    private readonly Dictionary<string, Control> _controls = [];
    private readonly Lock _gate = new();
    private readonly Lazy<CUIAutomation8> _made = new(() => { SetProcessDpiAwarenessContext(-4); return new CUIAutomation8(); });
    private CUIAutomation8 _uia => _made.Value;

    /// <summary>A program that hangs must not hang us.</summary>
    private static async Task<T> InTime<T>(Func<T> work, CancellationToken stop = default)
    {
        var t = Task.Run(work, stop);
        try { return await t.WaitAsync(Slow, stop); }
        catch (TimeoutException) { throw new RefusedException("That program does not answer just now."); }
        catch (COMException e) { throw new RefusedException($"That window does not let itself be read or used just now (0x{e.HResult:X8}). It may be gone, wait for an answer to a question, or run with administrator rights."); }
        catch (UnauthorizedAccessException) { throw new RefusedException("That window runs with administrator rights, so it cannot be used from here."); }
    }

    private static PcEyes.Window Find(string said)
    {
        var words = said.Split([' ', '"'], StringSplitOptions.RemoveEmptyEntries);
        var all = PcEyes.VisibleWindows();
        if (all.Count == 0) throw new RefusedException("No window is open, or the PC is locked.");
        var hits = all.Where(w => words.Length > 0 && words.All(x => w.Title.Contains(x, StringComparison.OrdinalIgnoreCase) || w.Program.Contains(x, StringComparison.OrdinalIgnoreCase))).ToList();
        return hits.Count switch { 1 => hits[0], 0 => throw new RefusedException($"No open window is called \"{PathRules.Cut(said)}\". Use list_windows."), _ => throw new RefusedException($"More than one window fits: {string.Join(", ", hits.Take(5).Select(h => $"\"{PathRules.Cut(h.Title)}\""))}. Name it more exactly.") };
    }

    private string? Address(IUIAutomationElement window, string program)
    {
        if (!Windows.Browsers.Contains(program, StringComparer.OrdinalIgnoreCase)) return "";
        var edits = window.FindAll(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(30003, Edit));
        for (var i = 0; i < Math.Min(edits.Length, 40); i++)
        {
            // The address bar is a field outside the page itself. Its name depends on the language, its place does not. A field inside the page could lie.
            var e = edits.GetElement(i);
            if (e.GetCurrentPropertyValue(30045) is string { Length: > 0 } v && !InPage(e, window)) return v;
        }
        return null;
    }

    private bool InPage(IUIAutomationElement e, IUIAutomationElement window)
    {
        for (var at = _uia.ControlViewWalker.GetParentElement(e); at is not null && _uia.CompareElements(at, window) == 0; at = _uia.ControlViewWalker.GetParentElement(at)) if (at.CurrentControlType == Document) return true;
        return false;
    }

    private (PcEyes.Window Window, IUIAutomationElement Root) Allowed(string said) => Allowed(Find(said));
    private (PcEyes.Window Window, IUIAutomationElement Root) Allowed(PcEyes.Window w)
    {
        if (Windows.WhyClosed(w.Program, w.Title, "") is { } why && !Windows.Browsers.Contains(w.Program, StringComparer.OrdinalIgnoreCase)) throw new RefusedException(why);
        var root = _uia.ElementFromHandle(w.Handle);
        return Windows.WhyClosed(w.Program, w.Title, Address(root, w.Program)) is { } closed ? throw new RefusedException(closed) : (w, root);
    }

    public Task<Seen> ReadAsync(string window, int first, int room, CancellationToken stop) => InTime(() =>
    {
        var (w, root) = Allowed(window);
        if (w.Minimized) throw new RefusedException("That window is minimized, so nothing in it can be seen. Open it first.");
        var ask = _uia.CreateCacheRequest();
        foreach (var p in Wanted) ask.AddProperty(p);
        var found = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, _uia.ControlViewCondition, ask);
        var text = new StringBuilder($"Window \"{w.Title}\" ({w.Program}):\n");
        var items = new List<string>();
        var snap = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
        var until = time.GetUtcNow() + TimeSpan.FromMinutes(10);
        var (left, last) = (0, "");
        lock (_gate)
        {
            foreach (var old in _controls.Where(c => c.Value.Until < time.GetUtcNow()).Select(c => c.Key).ToList()) _controls.Remove(old);
            for (var i = 0; i < Math.Min(found.Length, 1500); i++)
            {
                var e = found.GetElement(i);
                var kind = e.CachedControlType;
                if (e.CachedIsOffscreen != 0 || kind is not (Words or Dialog) && !Kinds.ContainsKey(kind)) continue;
                var name = (e.CachedName ?? "").ReplaceLineEndings(" ").Trim();
                var value = e.CachedIsPassword != 0 ? "(hidden)" : (e.GetCachedPropertyValue(30045) as string ?? "").ReplaceLineEndings(" ").Trim();
                string row;
                if (kind == Words) { if (name.Length == 0 || name == last) continue; row = $"   {PathRules.Cut(name)}"; }
                else if (kind == Dialog) row = $"-- another window on top of it, \"{PathRules.Cut(name)}\":";
                else
                {
                    if (name.Length == 0 && value.Length == 0 && kind is not (Edit or Document or ComboBox)) continue;
                    row = $"{first + items.Count}. {Kinds[kind]} {(name.Length > 0 ? $"\"{PathRules.Cut(name)}\"" : "without a name")}{(value.Length > 0 && value != name ? $" = \"{(value.Length > 300 ? value[..300] + "…" : value)}\"" : "")}{(e.CachedIsEnabled == 0 ? " (grey)" : "")}";
                }
                if (text.Length + row.Length > room) { left++; continue; }
                last = name;
                text.Append(row).Append('\n');
                if (kind is Words or Dialog) continue;
                var id = $"control:{snap}:{items.Count}";
                items.Add(id);
                _controls[id] = new Control(e, w.Handle, w.Process, w.Program, w.Title, name, kind, until);
            }
        }
        if (left > 0) text.Append(CultureInfo.InvariantCulture, $"{left} more things are not shown.\n");
        return new Seen(text.ToString().TrimEnd(), items, $"{items.Count} controls");
    }, stop);

    private Control Known(string id) { lock (_gate) return _controls.GetValueOrDefault(id) is { } c && c.Until > time.GetUtcNow() ? c : throw new RefusedException("That is not a control of a window. Use read_window first, then one of its numbers."); }

    /// <summary>Looks again, now: the same window, the same program, the same title, the same control, usable, and no closed page in it.</summary>
    private void Same(Control c)
    {
        var w = PcEyes.VisibleWindows().FirstOrDefault(x => x.Handle == c.Window);
        if (w is null || w.Process != c.Process) throw new RefusedException("That window is not open any more. Nothing was done.");
        if (w.Title != c.Title) throw new RefusedException($"That window shows something else now (\"{PathRules.Cut(w.Title)}\"). Nothing was done. Read it again.");
        if (Windows.WhyClosed(w.Program, w.Title, Address(_uia.ElementFromHandle(w.Handle), w.Program)) is { } why) throw new RefusedException(why);
        if ((c.Element.CurrentName ?? "").ReplaceLineEndings(" ").Trim() != c.Name || c.Element.CurrentControlType != c.Kind) throw new RefusedException("That control has changed. Nothing was done. Read the window again.");
        if (c.Element.CurrentIsEnabled == 0) throw new RefusedException("That control is grey and cannot be used now. Nothing was done.");
        if (c.Element.CurrentIsPassword != 0) throw new RefusedException("Fields for passwords are closed to the AI.");
        if (c.Beside is { } then && Beside(c) != then) throw new RefusedException("What stands beside that control has changed since you were asked. Nothing was done. Read the window again.");
    }

    private string Beside(Control c)
    {
        var parent = _uia.ControlViewWalker.GetParentElement(c.Element);
        if (parent is null) return "";
        var all = parent.FindAll(TreeScope.TreeScope_Children, _uia.ControlViewCondition);
        return string.Join('\n', Enumerable.Range(0, Math.Min(all.Length, 80)).Select(i => all.GetElement(i).CurrentName));
    }

    private static string Named(Control c) => $"the {Kinds[c.Kind]} {(c.Name.Length > 0 ? $"\"{PathRules.Cut(c.Name)}\"" : "without a name")} in the window \"{PathRules.Cut(c.Title)}\" ({c.Program})";
    private static IUIAutomationValuePattern? Holder(Control c) => c.Element.GetCurrentPattern(10002) is IUIAutomationValuePattern { CurrentIsReadOnly: 0 } v ? v : null;

    public async Task<string> ToClickAsync(string control) { var c = Known(control); return await InTime(() => { c.Beside = null; Same(c); c.Beside = Beside(c); return $"Click {Named(c)}"; }); }

    public async Task<string> ToTypeAsync(string control, string text)
    {
        var c = Known(control);
        return await InTime(() =>
        {
            c.Beside = null;
            Same(c);
            c.Beside = Beside(c);
            if (Holder(c) is not null) return $"Put this text into {Named(c)}. What stands there now is replaced.";
            if (c.Kind is not (Edit or Document or ComboBox)) throw new RefusedException("Nothing can be typed there.");
            return $"Type this text into {Named(c)}, at the place of the cursor.{(text.Contains('\n', StringComparison.Ordinal) ? " Each new line presses Enter" : "")}";
        });
    }

    public async Task<string> ClickAsync(string control)
    {
        var c = Known(control);
        await InTime(() => { Same(c); return true; });
        // For a button of the older kind, the window around it gets the message that a real click on it would send. The usual way would block every later look
        // until a question that the button opens is answered, and a click message to the button itself is lost when its window is not in front (both seen on Windows).
        if (c.Kind == Button && c.Element.CurrentNativeWindowHandle is var own and not 0 && (c.Element.CurrentClassName ?? "").Contains("button", StringComparison.OrdinalIgnoreCase) && GetAncestor(own, 1) is var around and not 0)
        {
            if (!PostMessage(around, 0x111, GetDlgCtrlID(own) & 0xFFFF, own)) throw new RefusedException("The window did not take the click.");
            // The message is only laid in its tray. A moment later the window has acted on it, and the next look shows what came of it.
            await Task.Delay(500);
            return Clicked(c);
        }
        // Other things that open a question hold this call until the question is answered. So it is given a moment and then left alone.
        var click = Task.Run(() =>
        {
            if (c.Element.GetCurrentPattern(10000) is IUIAutomationInvokePattern i) { i.Invoke(); return true; }
            if (c.Element.GetCurrentPattern(10010) is IUIAutomationSelectionItemPattern s) { s.Select(); return true; }
            if (c.Element.GetCurrentPattern(10015) is IUIAutomationTogglePattern t) { t.Toggle(); return true; }
            if (c.Element.GetCurrentPattern(10005) is IUIAutomationExpandCollapsePattern x) { if (x.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Collapsed) x.Expand(); else x.Collapse(); return true; }
            if (c.Element.GetCurrentPattern(10018) is IUIAutomationLegacyIAccessiblePattern l) { l.DoDefaultAction(); return true; }
            return false;
        });
        try { if (await Task.WhenAny(click, Task.Delay(4000)) == click && !await click) throw new RefusedException("That control cannot be clicked."); }
        catch (COMException) { throw new RefusedException("The window did not take the click."); }
        return click.IsCompleted ? Clicked(c) : $"Clicked \"{PathRules.Cut(c.Name)}\", but the program has not come back from it. It may be asking something at the PC, and until that is answered its window cannot be read.";
    }
    private static string Clicked(Control c) => $"Clicked \"{PathRules.Cut(c.Name)}\". Read the window again to see what happened.";

    public async Task<string> TypeAsync(string control, string text)
    {
        var c = Known(control);
        return await InTime(() =>
        {
            Same(c);
            if (Holder(c) is { } v) { v.SetValue(text); return $"\"{PathRules.Cut(c.Name)}\" now holds: {PathRules.Cut(v.CurrentValue ?? "")}"; }
            if (c.Kind is not (Edit or Document or ComboBox)) throw new RefusedException("Nothing can be typed there.");
            c.Element.SetFocus();
            Thread.Sleep(150);
            // The letters are handed to the window that holds this field, not to whatever is in front. So a window that pops up can not catch them.
            var about = new Focus { Size = (uint)Marshal.SizeOf<Focus>() };
            if (!GetGUIThreadInfo(GetWindowThreadProcessId(c.Window, out _), ref about) || about.Holder == 0 || GetAncestor(about.Holder, 2) != c.Window || _uia.CompareElements(_uia.GetFocusedElement(), c.Element) == 0) throw new RefusedException("Another window came in front, so nothing was typed. Try again.");
            var words = c.Element.GetCurrentPattern(10014) as IUIAutomationTextPattern;
            string Now() => (words?.DocumentRange.GetText(500_000) ?? "").ReplaceLineEndings("\r");
            var (letters, before) = (text.ReplaceLineEndings("\r"), Now());
            foreach (var ch in letters) if (!PostMessage(about.Holder, 0x102, ch, 1)) throw new RefusedException("The window did not take the letters.");
            if (words is null) return "Typed. The window does not say what stands in it, so it could not be checked.";
            for (var i = 0; i < 40; i++) { Thread.Sleep(100); if (Now() is var now && now != before && now.Contains(letters, StringComparison.Ordinal)) return "Typed, and it stands there."; }
            throw new RefusedException("The letters were sent, but the window does not show them as they were typed. Read the window again.");
        });
    }

    private static readonly Dictionary<string, (ushort Key, ushort[] With)> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = (0x0D, []), ["escape"] = (0x1B, []), ["tab"] = (0x09, []), ["space"] = (0x20, []), ["page down"] = (0x22, []), ["page up"] = (0x21, []), ["home"] = (0x24, []), ["end"] = (0x23, []), ["up"] = (0x26, []), ["down"] = (0x28, []), ["left"] = (0x25, []), ["right"] = (0x27, []), ["f5"] = (0x74, []),
        ["ctrl+s"] = (0x53, [0x11]), ["ctrl+z"] = (0x5A, [0x11]), ["ctrl+a"] = (0x41, [0x11]), ["ctrl+f"] = (0x46, [0x11]), ["ctrl+p"] = (0x50, [0x11]), ["ctrl+home"] = (0x24, [0x11]), ["ctrl+end"] = (0x23, [0x11]),
    };
    public static IEnumerable<string> KeyNames => Keys.Keys;

    public async Task<(string Line, Func<Task<string>> Do)> KeyAsync(string window, string key)
    {
        if (!Keys.TryGetValue(key, out var k)) throw new RefusedException($"Only these keys are pressed: {string.Join(", ", Keys.Keys)}.");
        var (w, _) = await InTime(() => Allowed(window));
        return ($"Press {key} in the window \"{PathRules.Cut(w.Title)}\" ({w.Program})", () => InTime(() =>
        {
            var now = PcEyes.VisibleWindows().FirstOrDefault(x => x.Handle == w.Handle && x.Process == w.Process) ?? throw new RefusedException("That window is not open any more. Nothing was done.");
            if (now.Title != w.Title) throw new RefusedException($"That window shows something else now (\"{PathRules.Cut(now.Title)}\"). Nothing was done.");
            if (now.Minimized) throw new RefusedException("That window is minimized. Nothing was done.");
            var (_, root) = Allowed(now);
            // A window that is in front already keeps its place of typing. Another one is brought to the front first.
            if (GetForegroundWindow() != w.Handle) { root.SetFocus(); Thread.Sleep(150); }
            if (_uia.GetFocusedElement() is { } focus && focus.CurrentIsPassword != 0) throw new RefusedException("A field for a password is in use there, so no key was pressed.");
            if (GetForegroundWindow() != w.Handle) throw new RefusedException("Windows did not bring that window to the front, so no key was pressed.");
            Send(Press(k.Key, k.With));
            // Windows takes all of it at once, and yet another program can jump to the front between "Ctrl" and "S". It happened once in some hundred tries with a window popping up several times a second. Nobody can prevent it, so it is said.
            Thread.Sleep(30);
            var front = GetForegroundWindow();
            _ = GetWindowThreadProcessId(w.Handle, out var mine); _ = GetWindowThreadProcessId(front, out var its);
            if (front != w.Handle && its != mine) return $"Pressed {key}, but another window came to the front at that very moment, so {Unsure} \"{PathRules.Cut(w.Title)}\". Read the window and look first, before you press it again.";
            return $"Pressed {key}.{(front == w.Handle ? "" : " Another window of this program is in front now.")} Read the window again to see what happened.";
        }));
    }

    internal const string Unsure = "it is not sure that the key arrived in";
    private static Input[] Press(ushort key, ushort[] with) => [.. with.Select(x => Of(x, 0)), Of(key, 0), Of(key, 2), .. with.Reverse().Select(x => Of(x, 2))];
    private static Input Of(ushort key, uint flags) => new() { Type = 1, Key = key, Flags = flags };
    private static void Send(Input[] a) { if (SendInput((uint)a.Length, a, Marshal.SizeOf<Input>()) != a.Length) throw new RefusedException("Windows did not take the keys. The PC may be locked."); }

    public (string Line, Func<byte[]> Take) Picture(string? window)
    {
        _ = _uia;
        if (window is null) return ("Take a picture of the whole screen and show it to you. Everything that is open can be seen on it", () => Shoot(0));
        var w = Find(window);
        // The picture goes to the owner and not to the AI. Password programs stay closed all the same.
        if (Windows.IsVault(w.Program)) throw new RefusedException($"No picture is taken of {w.Program}, because passwords are in it.");
        return ($"Take a picture of the window \"{PathRules.Cut(w.Title)}\" ({w.Program}) and show it to you", () => Shoot(w.Handle));
    }

    private static byte[] Shoot(nint window)
    {
        int x = 0, y = 0, width, height;
        if (window == 0) { x = GetSystemMetrics(76); y = GetSystemMetrics(77); width = GetSystemMetrics(78); height = GetSystemMetrics(79); }
        else { if (!GetWindowRect(window, out var r)) throw new RefusedException("That window is not open any more."); (width, height) = (r.Right - r.Left, r.Bottom - r.Top); }
        if (width is < 2 or > 20000 || height is < 2 or > 20000) throw new RefusedException("There is no picture of that. The window may be minimized.");
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height), old = SelectObject(memory, bitmap);
        try
        {
            if (!(window == 0 ? BitBlt(memory, 0, 0, width, height, screen, x, y, 0x40CC0020) : PrintWindow(window, memory, 2))) throw new RefusedException("Windows gave no picture. The PC may be locked.");
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            var pixels = new byte[width * height * 4];
            SelectObject(memory, old);
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) != height) throw new RefusedException("Windows gave no picture.");
            // Small writing stays readable. Only a very wide or very busy screen is made smaller, so that the picture gets through.
            for (var by = Math.Max(1, (width + 2599) / 2600); ; by++) if (Png(pixels, width, height, by) is var png && (png.Length < 5_000_000 || by > 8)) return png;
        }
        finally { SelectObject(memory, old); DeleteObject(bitmap); DeleteDC(memory); _ = ReleaseDC(0, screen); }
    }

    /// <summary>Writes a PNG, made smaller by a whole number.</summary>
    internal static byte[] Png(byte[] bgra, int width, int height, int by)
    {
        var (w, h) = (width / by, height / by);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var line = new byte[1 + w * 3];
            for (var y = 0; y < h; y++)
            {
                byte a = 0, b = 0, c = 0;
                line[0] = 1;   // every point is kept as the difference to the one before, which packs well
                for (var x = 0; x < w; x++)
                {
                    int r = 0, g = 0, l = 0;
                    for (var dy = 0; dy < by; dy++) for (var dx = 0; dx < by; dx++) { var p = ((y * by + dy) * width + x * by + dx) * 4; l += bgra[p]; g += bgra[p + 1]; r += bgra[p + 2]; }
                    var (rr, gg, bb) = ((byte)(r / (by * by)), (byte)(g / (by * by)), (byte)(l / (by * by)));
                    (line[1 + x * 3], line[2 + x * 3], line[3 + x * 3]) = ((byte)(rr - a), (byte)(gg - b), (byte)(bb - c));
                    (a, b, c) = (rr, gg, bb);
                }
                z.Write(line);
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string name, ReadOnlySpan<byte> data)
        {
            Span<byte> n = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length); png.Write(n);
            byte[] body = [.. Encoding.ASCII.GetBytes(name), .. data];
            png.Write(body);
            var crc = 0xFFFFFFFFu;
            foreach (var x in body) { crc ^= x; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~crc); png.Write(n);
        }
        var head = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 8; head[9] = 2;
        Chunk("IHDR", head); Chunk("IDAT", raw.ToArray()); Chunk("IEND", []);
        return png.ToArray();
    }

    /// <summary>INPUT of 64-bit Windows for a key.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public ushort Key; [FieldOffset(12)] public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Focus { public uint Size, Flags; public nint Active, Holder, Capture, Menu, Moving, Caret; public Rect Place; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, Bytes; public int X, Y; public uint Used, Important, Colors; }
    private const DllImportSearchPath Here = DllImportSearchPath.System32;
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint GetAncestor(nint window, uint which);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int GetDlgCtrlID(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetGUIThreadInfo(uint thread, ref Focus about);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessage(nint window, uint message, nint what, nint more);
    [LibraryImport("user32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint SetProcessDpiAwarenessContext(nint value);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint window, nint dc, uint flags);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint SelectObject(nint dc, nint thing);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint thing);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint how);
    [LibraryImport("gdi32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfo info, uint usage);
}
