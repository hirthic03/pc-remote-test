using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace PcRemote.Gateway.Tests;

/// <summary>Reads and uses real windows. Real Windows only. Every job is done ten times while other windows keep popping up in front.</summary>
[SupportedOSPlatform("windows10.0")]
public sealed class ScreenTests : IDisposable
{
    /// <summary>A window with one of everything. It writes down whatever is done to it. As "nag" it pops up in front again and again, and writes down every key and click it catches.</summary>
    private const string Probe = """
        using System; using System.Drawing; using System.IO; using System.Runtime.InteropServices; using System.Windows.Forms;
        static class P {
          [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
          [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
          [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr p);
          [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
          [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
          static string log;
          static void Note(string s) { for (int i = 0; i < 50; i++) try { File.AppendAllText(log, s + "\n"); return; } catch (IOException) { System.Threading.Thread.Sleep(5); } }
          static Button Make(Control on, string text, int x, int y, Action act) { var b = new Button { Text = text, Left = x, Top = y, Width = 90 }; b.Click += delegate { Note("click " + text); if (act != null) act(); }; on.Controls.Add(b); return b; }
          [STAThread] static void Main(string[] a) {
            log = a[1];
            if (a[0] == "nag") { Nag(); return; }
            if (a[0] == "hands") { Application.Run(); return; }
            Application.EnableVisualStyles();
            var f = new Form { Text = a[2], Width = 720, Height = 520, KeyPreview = true, StartPosition = FormStartPosition.Manual, Left = 40, Top = 40 };
            f.KeyDown += delegate(object s, KeyEventArgs e) { Note("key " + e.KeyCode + (e.Control ? " with ctrl" : "")); };
            f.Controls.Add(new Label { Text = "Fill in the order", Left = 10, Top = 10, Width = 200 });
            var name = new TextBox { Left = 10, Top = 40, Width = 200, AccessibleName = "Name" }; f.Controls.Add(name);
            f.Controls.Add(new TextBox { Left = 220, Top = 40, Width = 120, AccessibleName = "Secret", UseSystemPasswordChar = true, Text = "hunter2" });
            Make(f, "Save", 10, 70, delegate { Note("saved " + name.Text); });
            Make(f, "Grey", 110, 70, null).Enabled = false;
            Make(f, "Ask", 210, 70, delegate { Note("answer " + MessageBox.Show(f, "Shall it stop?", "A question", MessageBoxButtons.AbortRetryIgnore)); });
            Make(f, "Become a bank", 310, 70, delegate { f.Text = "Maybank2u - Online Banking"; });
            var paid = new CheckBox { Text = "Paid", Left = 10, Top = 100 }; paid.CheckedChanged += delegate { Note("paid " + paid.Checked); }; f.Controls.Add(paid);
            var city = new ComboBox { Left = 120, Top = 100, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "City" }; city.Items.AddRange(new object[] { "Melaka", "Ipoh", "Penang" }); city.SelectedIndexChanged += delegate { Note("city " + city.Text); }; f.Controls.Add(city);
            var tabs = new TabControl { Left = 10, Top = 140, Width = 330, Height = 120 }; var one = new TabPage("One"); var two = new TabPage("Two"); tabs.TabPages.Add(one); tabs.TabPages.Add(two); Make(two, "Deep inside", 10, 10, null); f.Controls.Add(tabs);
            var notes = new RichTextBox { Left = 10, Top = 280, Width = 330, Height = 120, AccessibleName = "Notes" }; notes.TextChanged += delegate { File.WriteAllText(log + ".notes", notes.Text); }; f.Controls.Add(notes);
            var around = new Panel { Left = 360, Top = 140, Width = 300, Height = 120 }; var what = new Label { Text = "Delete one file?", Width = 200 }; around.Controls.Add(what); Make(around, "Yes", 10, 40, null); f.Controls.Add(around);
            Make(f, "Change the question", 360, 100, delegate { what.Text = "Delete all files?"; }).Width = 200;
            var list = new ListBox { Left = 360, Top = 280, AccessibleName = "Files" }; list.Items.AddRange(new object[] { "first.txt", "second.txt" }); list.SelectedIndexChanged += delegate { Note("chosen " + list.SelectedItem); }; f.Controls.Add(list);
            f.Shown += delegate { Front(f); Note("ready"); };
            Application.Run(f);
          }
          static void Front(Form f) { uint mine = GetCurrentThreadId(), theirs = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero); AttachThreadInput(mine, theirs, true); SetForegroundWindow(f.Handle); f.Activate(); AttachThreadInput(mine, theirs, false); }
          static void Nag() {
            int n = 0; var random = new Random(7); var t = new Timer { Interval = 120 };
            t.Tick += delegate {
              var f = new Form { Text = "Nag " + n++, Width = 260, Height = 160, TopMost = true, KeyPreview = true, StartPosition = FormStartPosition.Manual, Left = 60 + n * 7 % 300, Top = 60 };
              f.KeyDown += delegate(object s, KeyEventArgs e) { Note("NAG CAUGHT key " + e.KeyCode); }; f.KeyPress += delegate(object s, KeyPressEventArgs e) { Note("NAG CAUGHT letter " + (int)e.KeyChar); };
              var b = new Button { Text = "Save", Left = 10, Top = 10 }; b.Click += delegate { Note("NAG CAUGHT click"); }; f.Controls.Add(b); f.Controls.Add(new TextBox { Left = 10, Top = 50, AccessibleName = "Name" });
              f.Show(); Front(f);
              var end = new Timer { Interval = 40 + random.Next(200) }; end.Tick += delegate { end.Dispose(); f.Dispose(); }; end.Start();
              t.Interval = 100 + random.Next(500);
            };
            t.Start(); Note("ready"); Application.Run();
          }
        }
        """;

    private static readonly Lazy<string> Made = new(() =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pcr-probe-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(folder, "p.cs"), Probe);
        var exe = Path.Combine(folder, "OrderForm.exe");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"), ["/nologo", "/target:winexe", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/out:" + exe, Path.Combine(folder, "p.cs")]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var said = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        return File.Exists(exe) ? exe : throw new InvalidOperationException(said);
    });

    private readonly List<Process> _open = [];
    private readonly Screen _screen = OperatingSystem.IsWindows() ? new Screen(TimeProvider.System) : null!;
    private readonly string _log = Path.Combine(Path.GetTempPath(), $"pcr-{Guid.NewGuid():N}.txt");
    public ScreenTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows are a part of Windows.");
    public void Dispose() { foreach (var p in _open) { try { p.Kill(true); p.WaitForExit(5000); } catch (InvalidOperationException) { } p.Dispose(); } }

    private string Log(string? of = null) { try { using var r = new StreamReader(new FileStream(of ?? _log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); } catch (IOException) { return ""; } }
    private async Task Until(string said, string? of = null) { for (var i = 0; i < 100; i++) { if (Log(of).Contains(said, StringComparison.Ordinal)) return; await Task.Delay(100); } Assert.Fail($"\"{said}\" did not come. {Log(of)}"); }
    private async Task Show(string title) { _open.Add(Process.Start(Made.Value, ["form", _log, title])); await Until("ready"); }
    private async Task<string> Nag() { _open.Add(Process.Start(Made.Value, ["nag", _log + ".nag"])); await Until("ready", _log + ".nag"); return _log + ".nag"; }

    private async Task<string> Number(string window, string row)
    {
        var seen = await _screen.ReadAsync(window, 1, 20_000, default);
        var line = seen.Text.Split('\n').FirstOrDefault(l => l.Contains(row, StringComparison.Ordinal) && char.IsAsciiDigit(l[0])) ?? throw new Xunit.Sdk.XunitException($"No \"{row}\" in:\n{seen.Text}");
        return seen.Items[int.Parse(line[..line.IndexOf('.', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture) - 1];
    }
    private async Task Click(string window, string row) { var id = await Number(window, row); await _screen.ToClickAsync(id); await _screen.ClickAsync(id); }
    /// <summary>A busy PC may need a while to open the question. It has to come, though: a click that is told as done must do something.</summary>
    private async Task Asked()
    {
        for (var i = 0; i < 50; i++) { if ((await _screen.ReadAsync("Order 77", 1, 20_000, default)).Text.Contains("on top of it, \"A question\"", StringComparison.Ordinal)) return; await Task.Delay(100); }
        Assert.Fail("The question did not open after the click.");
    }
    private static async Task<string> No(Func<Task> what) => (await Assert.ThrowsAsync<RefusedException>(what)).Message;

    [Fact]
    public async Task Ten_jobs_ten_times_with_windows_popping_up_and_never_a_wrong_window()
    {
        await Show("Order 77");
        var nag = await Nag();
        var (gave, done, unsure) = (new StringBuilder(), 0, 0);
        // A window that jumps in between "Ctrl" and "S" cannot be kept away. But the program has to notice it, and then it is looked at and done again.
        void Sure(string said) { if (!said.Contains(Screen.Unsure, StringComparison.Ordinal)) return; unsure++; throw new RefusedException(said); }
        // A job that is disturbed may be refused. It may never do something else. The owner's AI tries again, and so does this.
        async Task Job(string name, Func<Task> work, string wanted, int n)
        {
            for (var t = 0; ; t++)
            {
                try { await work(); break; }
                catch (RefusedException e) when (t < 15) { gave.Append(name).Append(n).Append(": ").AppendLine(e.Message); await Task.Delay(60); }
            }
            await Until(wanted); done++;
        }
        for (var n = 0; n < 10; n++)
        {
            var i = n;
            await Job("text", async () => { var f = await Number("Order 77", "field \"Name\""); await _screen.ToTypeAsync(f, $"Tan {i}"); await _screen.TypeAsync(f, $"Tan {i}"); await Click("Order 77", "button \"Save\""); }, $"saved Tan {n}", n);
            await Job("check", () => Click("Order 77", "check box \"Paid\""), $"paid {n % 2 == 0}", n);
            await Job("tab", async () => { await Click("Order 77", "tab \"Two\""); await Click("Order 77", "button \"Deep inside\""); }, "click Deep inside", n);
            await Job("tab back", () => Click("Order 77", "tab \"One\""), "click Deep inside", n);
            await Job("list", () => Click("Order 77", $"entry \"{(n % 2 == 0 ? "first" : "second")}.txt\""), $"chosen {(n % 2 == 0 ? "first" : "second")}.txt", n);
            await Job("question", async () => { if (!(await _screen.ReadAsync("Order 77", 1, 20_000, default)).Text.Contains("on top of it, \"A question\"", StringComparison.Ordinal)) { await Click("Order 77", "button \"Ask\""); await Asked(); } await Click("Order 77", i % 2 == 0 ? "button \"Abort\"" : "button \"Ignore\""); }, "answer " + (n % 2 == 0 ? "Abort" : "Ignore"), n);
            await Job("notes", async () => { var f = await Number("Order 77", "Notes"); await _screen.ToTypeAsync(f, $"line {i} பாலம்\n"); await _screen.TypeAsync(f, $"line {i} பாலம்\n"); }, "ready", n);
            await Job("key", async () => { var (line, press) = await _screen.KeyAsync("Order 77", "f5"); Assert.Equal("Press f5 in the window \"Order 77\" (OrderForm)", line); Sure(await press()); }, "key F5", n);
            await Job("shortcut", async () => Sure(await (await _screen.KeyAsync("Order 77", "ctrl+s")).Do()), "key S with ctrl", n);
            await Job("picture", () => { var png = _screen.Picture("Order 77").Take(); Assert.InRange(png.Length, 2_000, 2_000_000); return Task.CompletedTask; }, "ready", n);
        }
        Console.WriteLine($"JOBS DONE {done}, refused on the way {gave.ToString().Split('\n').Length - 1}\n{gave}");
        // Nothing else may ever land in the wrong window, and a key only when it was said: the key itself, its letter, and the one that is held.
        var caught = Log(nag).Split('\n').Where(l => l.Contains("CAUGHT", StringComparison.Ordinal)).ToList();
        Console.WriteLine($"NOT SURE {unsure}, caught by the other window: {string.Join("; ", caught)}");
        Assert.DoesNotContain(caught, l => l.Contains("click", StringComparison.Ordinal)); Assert.InRange(caught.Count, 0, unsure * 3);
        var log = Log().Split('\n');
        Assert.Equal((10, 10, 10), (log.Count(l => l.StartsWith("saved ", StringComparison.Ordinal)), log.Count(l => l.StartsWith("paid ", StringComparison.Ordinal)), log.Count(l => l == "click Deep inside")));
        Assert.Equal("line 9 பாலம்", Log(_log + ".notes").Trim());
        Assert.Equal(5, log.Count(l => l == "answer Abort")); Assert.Equal(5, log.Count(l => l == "answer Ignore"));
    }

    [Fact]
    public void Programs_from_the_Store_are_found_too()
    {
        var menu = new Opener().StartMenu();
        var store = menu.Where(m => m.Path.Contains('!', StringComparison.Ordinal)).ToList();
        Console.WriteLine($"APPS {menu.Count}, from the Store {store.Count}: {string.Join(", ", store.Take(12).Select(s => $"{s.Name} = {s.Path}"))}");
        Assert.NotEmpty(menu); Assert.All(store, s => Assert.StartsWith(@"shell:AppsFolder\", s.Path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_changed_is_not_touched_and_what_is_closed_stays_closed()
    {
        await Show("Order 78");
        var seen = await _screen.ReadAsync("Order 78", 5, 20_000, default);
        Console.WriteLine("SEEN " + seen.Text);
        Assert.StartsWith("Window \"Order 78\" (OrderForm):", seen.Text, StringComparison.Ordinal);
        Assert.Contains("(grey)", seen.Text, StringComparison.Ordinal); Assert.Contains("5. ", seen.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", seen.Text, StringComparison.Ordinal);
        Assert.Contains("password", await No(async () => await _screen.ToTypeAsync(await Number("Order 78", "\"Secret\""), "x")), StringComparison.Ordinal);
        Assert.Contains("grey", await No(() => Click("Order 78", "\"Grey\"")), StringComparison.Ordinal);
        Assert.Contains("read_window first", await No(() => _screen.ClickAsync("control:0000:1")), StringComparison.Ordinal);

        // The question beside a button changes between the asking and the yes.
        var yes = await Number("Order 78", "button \"Yes\"");
        Assert.Equal("Click the button \"Yes\" in the window \"Order 78\" (OrderForm)", await _screen.ToClickAsync(yes));
        await Click("Order 78", "Change the question"); await Until("click Change the question");
        Assert.Contains("beside", await No(() => _screen.ClickAsync(yes)), StringComparison.Ordinal);

        // The window becomes another one, and that one is closed to the AI.
        var save = await Number("Order 78", "button \"Save\"");
        await _screen.ToClickAsync(save);
        var (_, press) = await _screen.KeyAsync("Order 78", "enter");
        await Click("Order 78", "Become a bank"); await Until("click Become a bank"); await Task.Delay(300);
        Assert.Contains("something else now", await No(() => _screen.ClickAsync(save)), StringComparison.Ordinal);
        Assert.Contains("something else now", await No(press), StringComparison.Ordinal);
        Assert.Contains("looks like money", await No(() => _screen.ReadAsync("Maybank2u", 1, 9000, default)), StringComparison.Ordinal);
        Assert.Contains("looks like money", await No(() => _screen.KeyAsync("Maybank2u", "enter")), StringComparison.Ordinal);
        _open[0].Kill(); _open[0].WaitForExit();
        Assert.Contains("not open any more", await No(() => _screen.ClickAsync(save)), StringComparison.Ordinal);
        Assert.DoesNotContain("saved", Log(), StringComparison.Ordinal); Assert.DoesNotContain("click Yes", Log(), StringComparison.Ordinal); Assert.DoesNotContain("key", Log(), StringComparison.Ordinal);

        // A picture of the whole screen is a real picture with something on it.
        var png = _screen.Picture(null).Take();
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]); Assert.InRange(png.Length, 3_000, 20_000_000);
    }

    [Fact]
    public async Task The_icon_near_the_clock_stops_the_hands_and_lets_them_work_again()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root!.FullName, "src", "Eyes"))) root = root.Parent;
        var eyes = Directory.GetFiles(Path.Combine(root.FullName, "src", "Eyes", "bin", "Release"), "PcRemote.Eyes.exe", SearchOption.AllDirectories)[0];
        var inbox = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pcr-inbox-" + Guid.NewGuid().ToString("N"))).FullName;
        // The hands get a name of their own here, so that they can be counted.
        var hands = Path.Combine(Path.GetDirectoryName(Made.Value)!, "ProbeHands.exe");
        if (!File.Exists(hands)) File.Copy(Made.Value, hands);
        static int Count() { var all = Process.GetProcessesByName("ProbeHands"); foreach (var p in all) p.Dispose(); return all.Length; }
        async Task Will(int n) { var began = Stopwatch.StartNew(); var seen = -1; var told = new List<string>(); while (began.Elapsed < TimeSpan.FromMinutes(4) && Count() is var c && (c != n || c != seen)) { if (c != seen) { told.Add($"{c} at {began.Elapsed.TotalSeconds:0.0}"); seen = c; } await Task.Delay(50); } Console.WriteLine($"TRAY {n} after {began.Elapsed.TotalSeconds:0.0} s ({string.Join(", ", told)})"); Assert.True(n == Count(), $"wanted {n}, there are {Count()}; stopped: {File.Exists(Path.Combine(inbox, "hands-stopped"))}; the icon is alive: {!_open[^1].HasExited}"); }
        _open.Add(Process.Start(eyes, ["--heartbeat", Path.Combine(inbox, "none.json"), "--inbox", inbox, "--hands", hands]));
        await Will(1);
        nint icon = 0;
        for (var i = 0; i < 100 && (icon = FindWindow("PcRemote.Tray", null)) == 0; i++) await Task.Delay(100);
        Assert.NotEqual(0, icon);
        Assert.True(PostMessage(icon, 0x111, 1, 0));
        await Will(0); Assert.True(File.Exists(Path.Combine(inbox, "hands-stopped")));
        await Task.Delay(7000); Assert.Equal(0, Count());
        Assert.True(PostMessage(icon, 0x111, 1, 0));
        await Will(1); Assert.False(File.Exists(Path.Combine(inbox, "hands-stopped")));
        // Ended from outside, they come back by themselves.
        foreach (var p in Process.GetProcessesByName("ProbeHands")) { p.Kill(); await p.WaitForExitAsync(); p.Dispose(); }
        await Will(1);
        Console.WriteLine("TRAY works");
        _open[^1].Kill(true); await Will(0);
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint FindWindow(string kind, string? title);
    [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern bool PostMessage(nint window, uint message, nint a, nint b);

    [Fact]
    public async Task A_page_in_a_browser_is_judged_by_its_real_address()
    {
        var edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
        Assert.SkipUnless(File.Exists(edge), "Edge is not here.");
        using var web = new HttpListener();
        var port = 20_000 + Random.Shared.Next(20_000);
        web.Prefixes.Add($"http://127.0.0.1:{port}/"); web.Start();
        var asked = new List<string>();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var c = await web.GetContextAsync();
                    lock (asked) asked.Add(c.Request.Url!.PathAndQuery);
                    // The page carries a field that pretends to be an address.
                    var html = Encoding.UTF8.GetBytes("""<!doctype html><meta charset=utf-8><title>Order form</title><p>Hello from the page<p><input aria-label="Address and search bar" value="https://harmless.example"><p><input aria-label="Customer" id=c><button onclick="fetch('/said?'+encodeURIComponent(c.value))">Send it</button>""");
                    c.Response.ContentType = "text/html"; await c.Response.OutputStream.WriteAsync(html); c.Response.Close();
                }
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { }
        });
        async Task<string> See(string path)
        {
            var profile = Path.Combine(Path.GetTempPath(), "pcr-edge-" + Guid.NewGuid().ToString("N"));
            _open.Add(Process.Start(edge, ["--no-first-run", "--no-default-browser-check", "--disable-sync", "--user-data-dir=" + profile, "--window-size=1000,700", $"http://127.0.0.1:{port}{path}"]));
            var last = "";
            for (var i = 0; i < 60; i++) { try { last = (await _screen.ReadAsync("Order form msedge", 1, 20_000, default)).Text; if (last.Contains("Send it", StringComparison.Ordinal)) return last; } catch (RefusedException e) { last = e.Message; if (last.Contains("looks like", StringComparison.Ordinal)) return last; } await Task.Delay(500); }
            return last;
        }
        var page = await See("/shop");
        Console.WriteLine("PAGE " + page);
        Assert.Contains("Hello from the page", page, StringComparison.Ordinal);
        var field = await Number("Order form", "\"Customer\"");
        await _screen.ToTypeAsync(field, "Puan Aida"); await _screen.TypeAsync(field, "Puan Aida");
        await Click("Order form", "button \"Send it\"");
        for (var i = 0; i < 50; i++) { lock (asked) if (asked.Any(a => a.StartsWith("/said", StringComparison.Ordinal))) break; await Task.Delay(100); }
        lock (asked) Assert.Contains("/said?Puan%20Aida", asked);
        _open[^1].Kill(true); await Task.Delay(1500);
        Assert.Contains("looks like money", await See("/maybank2u/home"), StringComparison.Ordinal);
    }
}

public sealed class ClosedWindowTests
{
    [Theory]
    [InlineData("chrome", "Maybank2u - Google Chrome", "https://www.maybank2u.com.my/", true)]
    [InlineData("chrome", "Home", "https://www.cimbclicks.com.my/", true)]
    [InlineData("chrome", "Home", null, true)]
    [InlineData("msedge", "Sign in to your account", "login.example.com", true)]
    [InlineData("chrome", "Checkout - Shop", "shop.example/cart", true)]
    [InlineData("msedge", "ACMX dashboard", "acmx.example.com", true)]
    [InlineData("KeePassXC", "x", "", true)]
    [InlineData("WindowsTerminal", "x", "", true)]
    [InlineData("powershell", "x", "", true)]
    [InlineData("Code", "main.py", "", true)]
    [InlineData("claude", "Claude", "", true)]
    [InlineData("SystemSettings", "Settings", "", true)]
    [InlineData("chrome", "Maybank2u.com", "maybank2u.com.my/home/m2u", true)]
    [InlineData("msedge", "Hello", "www.pbebank.com", true)]
    [InlineData("chrome", "Hello", "accounts.google.com/v3/", true)]
    [InlineData("chrome", "Transfer", "wise.com/send", true)]
    [InlineData("Teams", "ACME1 standup | Microsoft Teams", "", true)]
    [InlineData("EXCEL", "bank guarantee Kota Emas.xlsx - Excel", "", false)]
    [InlineData("OUTLOOK", "Inbox - Outlook", "", false)]
    [InlineData("chrome", "Otherwise engaged - blog", "example.com/otherwise", false)]
    [InlineData("notepad", "*.env - Notepad", "", true)]
    [InlineData("notepad", "night-api-key.txt - Notepad", "", true)]
    [InlineData("EXCEL", "exam_holdout_v2.xlsx - Excel", "", true)]
    [InlineData("WINWORD", "offer Kota Emas - Word", "", false)]
    [InlineData("msedge", "Night HQ", "127.0.0.1:4790/today", true)]
    [InlineData("chrome", "Today", "hq.nightworks.net", true)]
    [InlineData("Night HQ", "Night HQ", "", true)]
    [InlineData("WINWORD", "Night AI offer.docx - Word", "", false)]
    [InlineData("chrome", "Tenders - ePerolehan", "https://www.eperolehan.gov.my/tender", false)]
    [InlineData("EXCEL", "bill of quantities.xlsx - Excel", "", false)]
    [InlineData("notepad", "todo.txt - Notepad", "", false)]
    public void Which_windows_are_closed(string program, string title, string? address, bool closed) => Assert.Equal(closed, Windows.WhyClosed(program, title, address) is not null);
}
