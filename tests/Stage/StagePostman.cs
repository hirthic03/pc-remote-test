using MimeKit;
using PcRemote.Gateway;

/// <summary>Stands in for the mail servers. What goes out lies in a folder, and a file says how the servers behave.</summary>
internal sealed class StagePostman(string root) : IPostman
{
    private string Mood() => File.Exists(Path.Combine(root, "mail-mood.txt")) ? File.ReadAllText(Path.Combine(root, "mail-mood.txt")).Trim() : "";
    public Task TryAsync(MailServer server, string user, string password, CancellationToken stop) => password == "abcdefghijklmnop" ? Task.CompletedTask : throw new RefusedException("The mail server did not accept the address or the password.");
    public async Task<(Gone Gone, string? Why)> SendAsync(MailServer server, string user, string password, MimeMessage mail, CancellationToken stop)
    {
        var mood = Mood();
        if (mood == "slow") await Task.Delay(3000, stop);
        if (mood == "refuse") return (Gone.NotSent, "The mail server refused the mail: Message rejected as spam");
        if (mood == "away") return (Gone.NotSent, "The mail server smtp.gmail.com cannot be reached. Is the PC online?");
        var folder = Directory.CreateDirectory(Path.Combine(root, "mail")).FullName;
        await using (var f = File.Create(Path.Combine(folder, $"{Directory.GetFiles(folder).Length + 1:000}.eml"))) await mail.WriteToAsync(f, stop);
        return mood == "unknown" ? (Gone.Unknown, "broke") : (Gone.Sent, null);
    }
}
