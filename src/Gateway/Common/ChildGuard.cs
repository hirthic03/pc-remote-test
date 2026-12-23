using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PcRemote.Gateway;

/// <summary>Ties programs we start to our own life: when this program ends, however it ends, Windows ends them too.</summary>
internal static partial class ChildGuard
{
    private static readonly nint Job = OperatingSystem.IsWindows() ? Make() : 0;

    public static void Tie(Process child)
    {
        if (OperatingSystem.IsWindows() && !AssignProcessToJobObject(Job, child.Handle) && !child.HasExited) throw new Win32Exception();
    }

    [SupportedOSPlatform("windows")]
    private static nint Make()
    {
        var job = CreateJobObject(0, null);
        if (job == 0) throw new Win32Exception();
        var limits = new Limits { Flags = 0x2000 };
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<Limits>())) throw new Win32Exception();
        return job;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION for 64-bit Windows. Only the flags are used.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Limits { [FieldOffset(16)] public uint Flags; }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateJobObject(nint security, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool SetInformationJobObject(nint job, int kind, ref Limits info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
}
