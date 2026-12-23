using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace PcRemote.Gateway;

/// <param name="Code">What the script ended with. Null: it was stopped, because its time or room was used up.</param>
public sealed record Ran(int? Code, string Out, string Err);

public interface IClosedBox
{
    /// <summary>Runs a PowerShell script that can reach nothing but the given folder.</summary>
    Task<Ran> RunAsync(string folder, string script, TimeSpan limit, CancellationToken stop);
}

/// <summary>
/// Windows' own app container, the same wall that stands around apps from the Store and the pages in a browser. A program in it has no network, not even this PC,
/// and can open only what is given to it by name. Around that stands a job with limits, so that it cannot use up the PC, and everything in it ends with us.
/// </summary>
[SupportedOSPlatform("windows10.0")]
public sealed partial class ClosedBox : IClosedBox
{
    private const string Name = "PcRemote.ClosedBox";
    private const int MostOut = 200_000;

    // From inside, drive C: does not exist for PowerShell, so it finds neither its own commands nor its way. The commands are taken from Windows' store of assemblies,
    // and the folder becomes a drive of its own.
    private const string Start = """
        $ProgressPreference = 'SilentlyContinue'
        $here = [Environment]::CurrentDirectory
        $utf = [Text.UTF8Encoding]::new($false)
        try { [Console]::OutputEncoding = $utf } catch { }
        $say = [IO.StreamWriter]::new([Console]::OpenStandardOutput(), $utf); $say.AutoFlush = $true; [Console]::SetOut($say)
        $bad = [IO.StreamWriter]::new([Console]::OpenStandardError(), $utf); $bad.AutoFlush = $true; [Console]::SetError($bad)
        try { foreach ($part in 'Management', 'Utility') { Import-Module -Global -Assembly ([Reflection.Assembly]::Load("Microsoft.PowerShell.Commands.$part, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35")) -ErrorAction Stop } }
        catch { [Console]::Error.WriteLine("The box has no commands: $_"); exit 96 }
        try { $null = New-PSDrive -Name Box -PSProvider FileSystem -Root $here -Scope Global -ErrorAction Stop; Set-Location Box:\ -ErrorAction Stop }
        catch { [Console]::Error.WriteLine("The box has no folder: $_"); exit 97 }
        function Complain($e) { $bad.WriteLine($(if ($e.InvocationInfo.ScriptLineNumber) { "Line $($e.InvocationInfo.ScriptLineNumber): $e" } else { "$e" })) }
        $global:LASTEXITCODE = 0
        try { & Box:\script.ps1 2>&1 | ForEach-Object { if ($_ -is [Management.Automation.ErrorRecord]) { Complain $_ } else { $_ } } | Out-String -Stream -Width 160 | ForEach-Object { $say.WriteLine($_) } }
        catch { Complain $_; exit 1 }
        exit $LASTEXITCODE
        """;

    public async Task<Ran> RunAsync(string folder, string script, TimeSpan limit, CancellationToken stop)
    {
        var sid = Container();
        try
        {
            var id = new SecurityIdentifier(sid);
            var rights = new DirectoryInfo(folder).GetAccessControl();
            rights.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).SetAccessControl(rights);
            foreach (var d in new[] { "in", "out", "temp" }) Directory.CreateDirectory(Path.Combine(folder, d));
            // With the mark at the front, Windows PowerShell reads it as UTF-8.
            // A script that comes to its end has done its work, whatever the last program in it answered.
            await File.WriteAllTextAsync(Path.Combine(folder, "script.ps1"), script + "\r\nexit 0", new UTF8Encoding(true), stop);
            await File.WriteAllTextAsync(Path.Combine(folder, "start.ps1"), Start, new UTF8Encoding(true), stop);
            return await StartAsync(sid, folder, limit, stop);
        }
        finally { FreeSid(sid); }
    }

    /// <summary>Takes the box itself out of Windows again.</summary>
    public static void Forget() => _ = DeleteAppContainerProfile(Name);

    private static nint Container()
    {
        var made = CreateAppContainerProfile(Name, "PC Remote closed box", "Scripts of PC Remote run in here.", 0, 0, out var sid);
        if (made == 0) return sid;
        // It is there from the last time.
        if (made == unchecked((int)0x800700B7) && DeriveAppContainerSidFromAppContainerName(Name, out sid) == 0) return sid;
        throw new RefusedException($"Windows could not make the closed box (0x{made:X8}).");
    }

    private static async Task<Ran> StartAsync(nint sid, string folder, TimeSpan limit, CancellationToken stop)
    {
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var nothing = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var job = CreateJobObject(0, null);
        if (job == 0) throw new Win32Exception();
        nint list = 0, room = 0, environment = 0;
        try
        {
            // Ends with us, at most 12 programs, together at most 2 GB. Dies instead of showing a window about its fault.
            var limits = new Limits { Flags = 0x2000 | 0x0008 | 0x0200 | 0x0400, Processes = 12, JobMemory = 2L << 30 };
            // No clipboard, no other windows, no settings of the screen, no logging off.
            uint walls = 0xFF;
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<Limits>()) || !SetWalls(job, 4, ref walls, 4)) throw new Win32Exception();

            nint size = 0;
            InitializeProcThreadAttributeList(0, 3, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 3, 0, ref size)) throw new Win32Exception();
            // One block of memory holds everything the list points to: the container, three handles, the job.
            room = Marshal.AllocHGlobal(64);
            Marshal.StructureToPtr(new Capabilities { Container = sid }, room, false);
            nint[] handles = [output.ClientSafePipeHandle.DangerousGetHandle(), error.ClientSafePipeHandle.DangerousGetHandle(), nothing.ClientSafePipeHandle.DangerousGetHandle()];
            Marshal.Copy(handles, 0, room + 24, 3);
            Marshal.WriteIntPtr(room + 48, job);
            if (!UpdateProcThreadAttribute(list, 0, 0x20009, room, 24, 0, 0) || !UpdateProcThreadAttribute(list, 0, 0x20002, room + 24, 24, 0, 0) || !UpdateProcThreadAttribute(list, 0, 0x2000D, room + 48, 8, 0, 0)) throw new Win32Exception();

            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var system = Path.Combine(windows, "System32");
            var powershell = Path.Combine(system, "WindowsPowerShell", "v1.0");
            // Nothing of the owner's own settings goes along: they may hold keys.
            var words = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemRoot"] = windows, ["windir"] = windows, ["SystemDrive"] = windows[..2], ["ComSpec"] = Path.Combine(system, "cmd.exe"), ["PATH"] = $"{system};{windows};{powershell}", ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
                ["PSModulePath"] = Path.Combine(powershell, "Modules"), ["TEMP"] = Path.Combine(folder, "temp"), ["TMP"] = Path.Combine(folder, "temp"), ["USERPROFILE"] = folder, ["APPDATA"] = Path.Combine(folder, "temp"), ["LOCALAPPDATA"] = Path.Combine(folder, "temp"),
                ["ProgramData"] = Path.Combine(folder, "temp"), ["NUMBER_OF_PROCESSORS"] = "2", ["PROCESSOR_ARCHITECTURE"] = "AMD64", ["PSModuleAnalysisCachePath"] = Path.Combine(folder, "temp", "modules"),
            };
            environment = Marshal.StringToHGlobalUni(string.Concat(words.Select(w => $"{w.Key}={w.Value}\0")) + "\0");
            var start = new Startup { Size = (uint)Marshal.SizeOf<Startup>(), Flags = 0x100, Input = handles[2], Output = handles[0], Error = handles[1], List = list };
            var line = $"\"{Path.Combine(powershell, "powershell.exe")}\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File start.ps1\0".ToCharArray();
            // EXTENDED_STARTUPINFO_PRESENT, CREATE_NO_WINDOW, CREATE_UNICODE_ENVIRONMENT, BELOW_NORMAL_PRIORITY_CLASS
            if (!CreateProcess(Path.Combine(powershell, "powershell.exe"), line, 0, 0, true, 0x80000 | 0x8000000 | 0x400 | 0x4000, environment, folder, ref start, out var made)) throw new RefusedException($"The closed box did not start ({new Win32Exception().Message})");
            CloseHandle(made.Thread);
            using var process = new Microsoft.Win32.SafeHandles.SafeProcessHandle(made.Process, ownsHandle: true);
            output.DisposeLocalCopyOfClientHandle(); error.DisposeLocalCopyOfClientHandle(); nothing.DisposeLocalCopyOfClientHandle();
            nothing.Dispose();

            using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
            time.CancelAfter(limit);
            // Reading ends when every program in the box has ended, or when the box is taken down.
            var (a, b) = (ReadAsync(output, () => TerminateJobObject(job, 99)), ReadAsync(error, () => TerminateJobObject(job, 99)));
            using var over = new Ended(made.Process);
            var ended = await over.WaitAsync(time.Token);
            // What it started and left behind ends with it.
            TerminateJobObject(job, 98);
            var (said, complained) = (await a, await b);
            stop.ThrowIfCancellationRequested();
            return new Ran(ended && GetExitCodeProcess(made.Process, out var code) && said.Whole && complained.Whole ? unchecked((int)code) : null, said.Text, complained.Text);
        }
        finally
        {
            TerminateJobObject(job, 98);
            CloseHandle(job);
            if (list != 0) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
            if (room != 0) Marshal.FreeHGlobal(room);
            if (environment != 0) Marshal.FreeHGlobal(environment);
        }
    }

    /// <summary>A script that writes without end is ended, not listened to.</summary>
    private static async Task<(string Text, bool Whole)> ReadAsync(Stream s, Action tooMuch)
    {
        var bytes = new MemoryStream();
        var buffer = new byte[8192];
        var whole = true;
        try
        {
            for (int n; (n = await s.ReadAsync(buffer)) > 0;)
            {
                if (bytes.Length < MostOut) bytes.Write(buffer, 0, n);
                else if (whole) { whole = false; tooMuch(); }
            }
        }
        catch (IOException) { /* The other side was ended. */ }
        return (Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length), whole);
    }

    /// <summary>Waits for a process by its handle.</summary>
    private sealed class Ended : WaitHandle
    {
        public Ended(nint process) => SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(process, ownsHandle: false);
        public async Task<bool> WaitAsync(CancellationToken stop)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waiting = ThreadPool.RegisterWaitForSingleObject(this, (_, late) => done.TrySetResult(!late), null, Timeout.Infinite, true);
            using var _ = stop.Register(() => done.TrySetResult(false));
            try { return await done.Task; } finally { waiting.Unregister(null); }
        }
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION of 64-bit Windows.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Limits { [FieldOffset(16)] public uint Flags; [FieldOffset(40)] public uint Processes; [FieldOffset(120)] public long JobMemory; }
    [StructLayout(LayoutKind.Sequential)] private struct Capabilities { public nint Container, List; public uint Count, Reserved; }
    /// <summary>STARTUPINFOEX.</summary>
    [StructLayout(LayoutKind.Sequential)] private struct Startup { public uint Size; public nint A, B, C; public uint X, Y, W, H, Wc, Hc, Fill, Flags; public ushort Show, Extra; public nint D, Input, Output, Error, List; }
    [StructLayout(LayoutKind.Sequential)] private struct Made { public nint Process, Thread; public uint ProcessId, ThreadId; }

    private const DllImportSearchPath Here = DllImportSearchPath.System32;
    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial int CreateAppContainerProfile(string name, string display, string about, nint capabilities, uint count, out nint sid);
    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);
    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial int DeleteAppContainerProfile(string name);
    [LibraryImport("advapi32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial nint FreeSid(nint sid);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] private static partial nint CreateJobObject(nint security, string? name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(nint job, int kind, ref Limits info, uint size);
    [LibraryImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWalls(nint job, int kind, ref uint info, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateJobObject(nint job, uint code);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [LibraryImport("kernel32.dll")] [DefaultDllImportSearchPaths(Here)] private static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(nint process, out uint code);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [DefaultDllImportSearchPaths(Here)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string program, [In, Out] char[] line, nint a, nint b, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string folder, ref Startup start, out Made made);
}
