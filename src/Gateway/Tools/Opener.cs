using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PcRemote.Gateway;

public interface IOpener
{
    void Open(string path);
    /// <summary>Name and link of everything in the Start menu.</summary>
    IReadOnlyList<(string Name, string Path)> StartMenu();
    IReadOnlyList<OpenProgram> OpenPrograms();
    /// <summary>Asks it to close. True when it did.</summary>
    Task<bool> CloseAsync(int id);
    void Recycle(string path);
}

public sealed record OpenProgram(int Id, string Name, string Title, int Windows);

/// <summary>Finds the program that is meant, and keeps away from those that are not for the AI.</summary>
public static class Programs
{
    // Consoles run commands. Some of them also carry the Night worker, which must never be closed from here.
    private static readonly string[] Never = ["powershell", "pwsh", "cmd", "command prompt", "terminal", "windowsterminal", "conhost", "openconsole", "wt", "bash", "wsl", "ubuntu", "debian", "linux", "git cmd", "git bash", "node", "node.js", "ollama", "postgres", "python", "idle", "regedit", "registry editor", "mmc", "run", "uninstall", "remove", "administrative tools", "services", "task scheduler", "computer management", "event viewer",
        "explorer", "taskmgr", "winlogon", "csrss", "lsass", "dwm", "sihost", "tailscale", "tailscale-ipn", "pc remote"];

    public static bool IsClosed(string name) => name.StartsWith("PcRemote", StringComparison.OrdinalIgnoreCase) || Never.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase) || n.Length > 4 && name.Contains(n, StringComparison.OrdinalIgnoreCase));
    private static string[] Words(string said) => said.Split([' ', '.', '-', '_', '"'], StringSplitOptions.RemoveEmptyEntries);

    public static (string Name, string Path) Pick(IReadOnlyList<(string Name, string Path)> menu, string said)
    {
        var words = Words(said);
        var hits = menu.Where(m => words.Length > 0 && words.All(w => m.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase).OrderBy(m => m.Name.Length).ToList();
        if (hits.Count == 0) throw new RefusedException($"No program in the Start menu is called \"{PathRules.Cut(said)}\".");
        var exact = hits.Where(h => h.Name.Equals(said.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        var allowed = (exact.Count > 0 ? exact : hits).Where(h => !IsClosed(h.Name)).ToList();
        if (allowed.Count == 0) throw new RefusedException($"{hits[0].Name} is not opened by the AI, because commands can be run in it.");
        return allowed.Count == 1 || allowed[0].Name.Length < allowed[1].Name.Length ? allowed[0] : throw new RefusedException($"More than one program fits: {string.Join(", ", allowed.Take(6).Select(a => a.Name))}. Which one?");
    }

    public static OpenProgram Closable(IReadOnlyList<OpenProgram> open, string said)
    {
        var words = Words(said);
        var hits = open.Where(p => words.Length > 0 && (words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) || words.All(w => p.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (hits.Count == 0) throw new RefusedException($"No open program is called \"{PathRules.Cut(said)}\".");
        if (hits.Any(h => IsClosed(h.Name))) throw new RefusedException($"{hits.First(h => IsClosed(h.Name)).Name} is not closed by the AI. It may carry something that must go on, such as the Night worker.");
        return hits.Count == 1 ? hits[0] : throw new RefusedException($"More than one program fits: {string.Join(", ", hits.Take(6).Select(a => a.Name))}. Which one?");
    }
}

/// <summary>Opens a document in the owner's session, and hands old kept files over to the Windows recycle bin.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class Opener : IOpener
{
    public void Open(string path)
    {
        // Apps from the Store have no file of their own. Windows opens them by their name in its list of apps.
        try { using var p = path.StartsWith(AppList, StringComparison.Ordinal) ? Process.Start(new ProcessStartInfo("explorer.exe", [path])) : Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { throw new RefusedException("Windows knows no program that opens this kind of file."); }
    }

    public IReadOnlyList<(string Name, string Path)> StartMenu() =>
        [.. new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs }.Select(Environment.GetFolderPath).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })).Select(f => (Path.GetFileNameWithoutExtension(f), f)), .. StoreApps()];

    private const string AppList = @"shell:AppsFolder\";

    /// <summary>Calculator, WhatsApp and the like. They are recognised by the "!" in their name.</summary>
    private static List<(string, string)> StoreApps()
    {
        var list = new List<(string, string)>();
        try
        {
            dynamic? shell = Type.GetTypeFromProgID("Shell.Application") is { } t ? Activator.CreateInstance(t) : null;
            var items = shell?.NameSpace(AppList.TrimEnd('\\'))?.Items();
            for (var i = 0; i < (int)(items?.Count ?? 0); i++) { var item = items!.Item(i); if ((string)item.Path is { } id && id.Contains('!', StringComparison.Ordinal)) list.Add(((string)item.Name, AppList + id)); }
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException) { /* Then only the programs with a link are known. */ }
        return list;
    }

    public IReadOnlyList<OpenProgram> OpenPrograms()
    {
        var list = new List<OpenProgram>();
        foreach (var g in PcEyes.VisibleWindows().GroupBy(w => w.Process))
            try { using var p = Process.GetProcessById(g.Key); list.Add(new OpenProgram(p.Id, p.ProcessName, g.First().Title, g.Count())); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* It ended just now. */ }
        return list;
    }

    public async Task<bool> CloseAsync(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            // Every window gets the same message as from a click on its X. Nothing is ended by force.
            foreach (var w in PcEyes.VisibleWindows().Where(w => w.Process == id)) PostMessage(w.Handle, 0x0010, 0, 0);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await p.WaitForExitAsync(limit.Token); return true; } catch (OperationCanceledException) { return !PcEyes.VisibleWindows().Any(w => w.Process == id); }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint a, nint b);

    /// <summary>SHFILEOPSTRUCT of 64-bit Windows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Operation { public nint Window; public uint What; public nint From, To; public ushort Flags; public int Aborted; public nint Names, Title; }

    public void Recycle(string path)
    {
        // The list of files ends with two zeros.
        var from = Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            // FO_DELETE with FOF_ALLOWUNDO, no window. FOF_WANTNUKEWARNING: if something is too large for the bin, Windows asks the owner instead of erasing it.
            var o = new Operation { What = 3, From = from, Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 | 0x4000 };
            _ = SHFileOperation(ref o);
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SHFileOperation(ref Operation operation);
}
