namespace PcRemote.Gateway;

/// <summary>
/// The gateway and the commands at the PC are two programs that change the same files.
/// Whoever changes something holds this first, so that a phone just removed can never be written back and no log line is lost.
/// </summary>
internal static class Exclusive
{
    public static IDisposable Take(string folder)
    {
        for (var i = 0; ; i++)
        {
            try { return new FileStream(Path.Combine(folder, "in-use.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) when (i < 250 && e is not DirectoryNotFoundException) { Thread.Sleep(10); }
        }
    }
}
