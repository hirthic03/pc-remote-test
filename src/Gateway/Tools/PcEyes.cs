using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text;

namespace PcRemote.Gateway;

public interface IPcEyes
{
    Task<Seen> ProgramsAsync(string? sort, int room, CancellationToken stop);
    Seen Windows(int room);
    Seen Errors(int hours, int room);
    Seen Services(string? words, int room);
}

/// <summary>Looks at running programs, windows, services and the error log, with the owner's normal rights. It changes nothing.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class PcEyes : IPcEyes
{
    public async Task<Seen> ProgramsAsync(string? sort, int room, CancellationToken stop)
    {
        static Dictionary<int, (string Name, double Cpu, long Memory)> Look()
        {
            var all = new Dictionary<int, (string, double, long)>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    // Windows keeps the processor time of programs of other accounts to itself.
                    double cpu; try { cpu = p.TotalProcessorTime.TotalSeconds; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { cpu = double.NaN; }
                    try { all[p.Id] = (p.ProcessName, cpu, p.WorkingSet64); } catch (InvalidOperationException) { /* It ended just now. */ }
                }
            return all;
        }
        var a = Look();
        var watch = Stopwatch.StartNew();
        await Task.Delay(1000, stop);
        var b = Look();
        var seconds = watch.Elapsed.TotalSeconds * Environment.ProcessorCount;
        var rows = b.Where(p => p.Key > 4).GroupBy(p => p.Value.Name, StringComparer.OrdinalIgnoreCase).Select(g => (Name: g.Key, Count: g.Count(), Memory: g.Sum(p => p.Value.Memory),
            Cpu: g.Sum(p => a.TryGetValue(p.Key, out var before) && !double.IsNaN(before.Cpu) && !double.IsNaN(p.Value.Cpu) ? Math.Max(0, p.Value.Cpu - before.Cpu) / seconds * 100 : 0)));
        var list = (sort == "processor" ? rows.OrderByDescending(r => r.Cpu) : rows.OrderByDescending(r => r.Memory)).ToList();
        return Fill($"{b.Count} programs run. The biggest first, by {(sort == "processor" ? "processor use" : "memory")}. Processor use of protected programs is not known.",
            list.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Name}{(r.Count > 1 ? $" ({r.Count} times)" : "")}: {r.Memory / 1048576.0:F0} MB, {r.Cpu:F1}% processor")), Math.Min(room, 1500), $"{b.Count} programs");
    }

    private static Seen Fill(string head, IEnumerable<string> rows, int room, string brief)
    {
        var text = new StringBuilder(head).Append('\n');
        var (shown, left) = (0, 0);
        foreach (var r in rows) { if (left > 0 || text.Length + r.Length > room) { left++; continue; } text.Append("- ").Append(r).Append('\n'); shown++; }
        if (left > 0) text.Append(CultureInfo.InvariantCulture, $"{left} more are not shown.\n");
        return new Seen(text.ToString().TrimEnd(), [], brief);
    }

    public Seen Windows(int room)
    {
        var list = Titles();
        return Fill(list.Count == 0 ? "No window is open." : $"{list.Count} windows are open, the front one first.", list, room, $"{list.Count} windows");
    }

    private static List<string> Titles() => [.. VisibleWindows().Select(w => $"{w.Title} ({w.Program}{(w.Minimized ? ", minimized" : "")})")];

    internal sealed record Window(nint Handle, int Process, string Program, string Title, bool Minimized);

    /// <summary>The windows a person would see or find in the taskbar, the front one first.</summary>
    internal static List<Window> VisibleWindows()
    {
        var list = new List<Window>();
        var text = new char[512];
        for (var w = GetTopWindow(0); w != 0; w = GetWindow(w, 2))
        {
            if (!IsWindowVisible(w) || GetWindow(w, 4) != 0 || GetWindowText(w, text, text.Length) is not (> 0 and var n)) continue;
            // Store apps that sleep keep an invisible window: it is "cloaked".
            if (DwmGetWindowAttribute(w, 14, out var cloaked, 4) == 0 && cloaked != 0) continue;
            _ = GetWindowThreadProcessId(w, out var id);
            string program; try { using var p = Process.GetProcessById((int)id); program = p.ProcessName; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { continue; }
            var title = new string(text, 0, n);
            if (title is "Program Manager" or "Windows Input Experience") continue;
            list.Add(new Window(w, (int)id, program, title, IsIconic(w)));
        }
        return list;
    }

    public Seen Errors(int hours, int room)
    {
        hours = Math.Clamp(hours, 1, 24 * 14);
        var rows = new List<(DateTime At, string Text)>();
        foreach (var log in new[] { "System", "Application" })
        {
            var query = new EventLogQuery(log, PathType.LogName, $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {hours * 3600000L}]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (var i = 0; i < 300 && reader.ReadEvent() is { } e; i++)
                using (e)
                {
                    string? words; try { words = e.FormatDescription(); } catch (EventLogException) { words = null; }
                    rows.Add((e.TimeCreated ?? default, $"{e.ProviderName} ({e.Id}): {PathRules.Cut((words ?? "no description").ReplaceLineEndings(" "))}"));
                }
        }
        if (rows.Count == 0) return new Seen($"Windows noted no errors in the last {hours} hours.", [], "no errors");
        // The same trouble a hundred times is one line with a number.
        var groups = rows.GroupBy(r => r.Text).Select(g => (Last: g.Max(r => r.At), Count: g.Count(), Text: g.Key)).OrderByDescending(g => g.Last);
        return Fill($"{rows.Count} errors in the last {hours} hours, newest first. Many errors in this log are harmless.", groups.Select(g => $"{g.Last.ToString("d MMM HH:mm", CultureInfo.InvariantCulture)}{(g.Count > 1 ? $", {g.Count} times" : "")}: {g.Text}"), room, $"{rows.Count} errors");
    }

    public Seen Services(string? words, int room)
    {
        var all = ServiceController.GetServices();
        try
        {
            var list = all.Where(s => words is null || s.DisplayName.Contains(words, StringComparison.OrdinalIgnoreCase) || s.ServiceName.Contains(words, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            var stopped = list.Where(s => s.Status != ServiceControllerStatus.Running && s.StartType == ServiceStartMode.Automatic).ToList();
            if (words is null) return Fill($"{list.Count(s => s.Status == ServiceControllerStatus.Running)} of {list.Count} services run. These should start by themselves but do not run now (some end when their work is done):", stopped.Select(s => $"{s.DisplayName} ({s.ServiceName})"), room, $"{list.Count} services");
            return Fill(list.Count == 0 ? $"No service has \"{words}\" in its name." : $"{list.Count} services:", list.Select(s => $"{s.DisplayName} ({s.ServiceName}): {s.Status}, starts {s.StartType}"), room, $"{list.Count} services");
        }
        finally { foreach (var s in all) s.Dispose(); }
    }

    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial nint GetTopWindow(nint parent);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial nint GetWindow(nint window, uint which);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int GetWindowText(nint window, [Out] char[] text, int size);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [LibraryImport("dwmapi.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static partial int DwmGetWindowAttribute(nint window, uint which, out uint value, uint size);
}
