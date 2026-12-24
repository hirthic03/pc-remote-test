using System.Globalization;
using System.Text.Json;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Things that would lock the owner out weeks from now, or stop the work, and that he can still put right today.</summary>
public sealed class Notices(AppPaths paths, TimeProvider time, PostBox? post = null, Reminders? reminders = null)
{
    public static readonly TimeSpan Early = TimeSpan.FromDays(21);
    private const long Tight = 10L * 1000 * 1000 * 1000;

    public IReadOnlyList<string> Read()
    {
        var list = new List<string>();
        var now = time.GetUtcNow();
        try
        {
            if (AtomicFile.ReadOrNull(paths.TailnetInbox) is { Length: < 256 * 1024 } b && JsonSerializer.Deserialize(b, CoreJson.Default.TailnetNote) is { } note && now - note.ReadAt < TimeSpan.FromMinutes(10))
            {
                if (note.KeyEnds is { } ends && ends - now < Early) list.Add($"This PC's sign-in to your private network ends on {Day(ends)}. After that no phone can reach it. On login.tailscale.com, open Machines, find this PC, open its menu and choose \"Disable key expiry\".");
                if (new PhoneStore(paths).Current is { } phone && note.Devices.FirstOrDefault(d => d.Addresses.Any(phone.Addresses.Contains)) is { KeyEnds: { } mine } && mine - now < Early) list.Add($"This phone's sign-in to your private network ends on {Day(mine)}. Open the Tailscale app before that day and sign in again, or choose \"Disable key expiry\" for the phone on login.tailscale.com.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { /* Without the note there is nothing to say about it. */ }
        try { if (Path.GetPathRoot(Path.GetFullPath(paths.Data)) is { } root && new DriveInfo(root) is { IsReady: true } d && d.TotalSize > Tight * 4 && d.AvailableFreeSpace < Tight) list.Add($"The disk {root.TrimEnd('\\', '/')} is nearly full. When it is full, PC Remote cannot write its log and stops doing things."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { /* The page shows the disks as well. */ }
        if (ModelNews.Notice(paths, now) is { } news) list.Add(news);
        if (post?.Notice() is { } mail) list.Add(mail);
        if (reminders?.Broken == true) list.Add("The list of your reminders could not be read any more. It was put aside, and a new one was begun. Please set the reminders again that you still need.");
        return list;
    }

    private static string Day(DateTimeOffset at) => at.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
