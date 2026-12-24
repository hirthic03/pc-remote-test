using System.Net.Security;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace PcRemote.Gateway;

/// <param name="Start">STARTTLS on a plain port. Otherwise the line is encrypted from the first letter. There is no way without encryption.</param>
public sealed record MailServer(string Host, int Port, bool Start);

/// <summary>What became of a mail. Unknown: the line broke after all of it was handed over and before the server said yes. Then it must not be sent again by itself.</summary>
public enum Gone { Sent, NotSent, Unknown }

public interface IPostman
{
    /// <summary>Signs in and out again. Throws a RefusedException with the reason in plain words.</summary>
    Task TryAsync(MailServer server, string user, string password, CancellationToken stop);
    Task<(Gone Gone, string? Why)> SendAsync(MailServer server, string user, string password, MimeMessage mail, CancellationToken stop);
}

/// <summary>Speaks with the mail server of his provider. Only encrypted, and the certificate of the server is always checked.</summary>
/// <param name="trust">Only for the tests, which bring a server of their own.</param>
public sealed class Postman(ILogger<Postman> logger, RemoteCertificateValidationCallback? trust = null) : IPostman
{
    public static readonly TimeSpan Reach = TimeSpan.FromSeconds(30), Hand = TimeSpan.FromMinutes(4);

    public async Task TryAsync(MailServer server, string user, string password, CancellationToken stop)
    {
        using var client = await InAsync(server, user, password, stop);
        try { await client.DisconnectAsync(true, stop); } catch (Exception e) when (IsLine(e)) { /* Signed in it was. */ }
    }

    private async Task<SmtpClient> InAsync(MailServer server, string user, string password, CancellationToken stop)
    {
        // No list of withdrawn certificates is fetched: where it cannot be reached, no mail would go out at all. The certificate itself is checked in full.
        var client = new SmtpClient { CheckCertificateRevocation = false, Timeout = (int)Hand.TotalMilliseconds };
        // It says hello without the name of his PC, which would otherwise stand in the head of every mail.
        client.LocalDomain = "[127.0.0.1]";
        if (trust is not null) client.ServerCertificateValidationCallback = trust;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        end.CancelAfter(Reach);
        try
        {
            await client.ConnectAsync(server.Host, server.Port, server.Start ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, end.Token);
            // Only a name and a password. What the server offers besides, such as OAuth, is not for us.
            client.AuthenticationMechanisms.RemoveWhere(m => m is not ("PLAIN" or "LOGIN" or "CRAM-MD5"));
            await client.AuthenticateAsync(user, password, end.Token);
            return client;
        }
        catch (Exception e)
        {
            client.Dispose();
            if (e is OperationCanceledException && stop.IsCancellationRequested) throw;
            logger.LogWarning("The mail server {Host} could not be used: {Kind}", server.Host, e.GetType().Name);
            throw new RefusedException(e switch
            {
                AuthenticationException => $"The mail server did not accept the address or the password.{(Google(server) ? " Google needs an app password here, not your normal one, and it needs 2-Step Verification." : Zoho(server) ? " With two-step sign-in, Zoho needs an app password here, and SMTP must be allowed in the settings of Zoho Mail." : "")}{Said(e)}",
                SslHandshakeException => $"The mail server {server.Host} did not show a valid certificate, so nothing was sent to it.",
                NotSupportedException => $"The mail server {server.Host} offers no encryption or no sign-in with a password, so it is not used.",
                SmtpCommandException c => $"The mail server refused: {Clean(c.Message)}",
                _ when IsLine(e) => $"The mail server {server.Host} cannot be reached. Is the PC online?",
                _ => $"The mail server {server.Host} gave an answer that cannot be understood.",
            });
        }
    }

    public async Task<(Gone Gone, string? Why)> SendAsync(MailServer server, string user, string password, MimeMessage mail, CancellationToken stop)
    {
        SmtpClient client;
        try { client = await InAsync(server, user, password, stop); }
        catch (RefusedException e) { return (Gone.NotSent, e.Message); }
        using var _ = client;
        var handed = new Handed();
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        end.CancelAfter(Hand);
        try
        {
            using var size = new CountingStream();
            await mail.WriteToAsync(size, stop);
            if (client.MaxSize is > 0 and var most && size.Length > most) return (Gone.NotSent, $"The mail with its files has {Mb(size.Length)}, and your mail server takes at most {Mb(most)}.");
            await client.SendAsync(mail, end.Token, handed);
        }
        catch (SmtpCommandException e)
        {
            // The server said no, so it is not on its way.
            return (Gone.NotSent, e.ErrorCode switch
            {
                SmtpErrorCode.RecipientNotAccepted => $"The mail server does not take the address {e.Mailbox?.Address}: {Clean(e.Message)}",
                SmtpErrorCode.SenderNotAccepted => $"The mail server does not let you send as {e.Mailbox?.Address}: {Clean(e.Message)}",
                _ => $"The mail server refused the mail: {Clean(e.Message)}",
            });
        }
        catch (Exception e) when (IsLine(e) || e is SmtpProtocolException or ServiceNotAuthenticatedException)
        {
            logger.LogWarning("The line to the mail server broke: {Kind}, {Bytes} handed over", e.GetType().Name, handed.Bytes);
            // Before the last letter the server throws away what it has. After it, only the server knows.
            return handed.All ? (Gone.Unknown, "The line broke after the mail was handed over and before the server said yes.") : (Gone.NotSent, "The line to the mail server broke before the mail was handed over.");
        }
        // It is out. Whatever happens while saying goodbye changes nothing.
        try { using var bye = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await client.DisconnectAsync(true, bye.Token); } catch (Exception e) when (IsLine(e) || e is ProtocolException) { }
        return (Gone.Sent, null);
    }

    private static bool Google(MailServer s) => s.Host.EndsWith(".gmail.com", StringComparison.OrdinalIgnoreCase) || s.Host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase);
    private static bool Zoho(MailServer s) => s.Host.Contains("zoho", StringComparison.OrdinalIgnoreCase);
    private static bool IsLine(Exception e) => e is IOException or SocketException or TimeoutException or OperationCanceledException or ServiceNotConnectedException or ObjectDisposedException;
    private static string Said(Exception e) => e.InnerException is SmtpCommandException c ? $" It said: {Clean(c.Message)}" : "";
    /// <summary>What a server says goes to his phone, so it is short and one line.</summary>
    private static string Clean(string s) { var one = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); return one.Length > 220 ? one[..220] + "…" : one; }
    internal static string Mb(long bytes) => (bytes / 1e6).ToString(bytes < 1e7 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + " MB";

    /// <summary>Hears how much was handed over.</summary>
    private sealed class Handed : ITransferProgress
    {
        private long _total;
        public long Bytes { get; private set; }
        /// <summary>Without the last letter and the dot behind it, a server throws a mail away. Where the whole size is not known, the first letter counts: better one "nobody knows" too many than a mail that goes out twice.</summary>
        public bool All => Bytes > 0 && Bytes >= _total;
        public void Report(long bytesTransferred, long totalSize) => (Bytes, _total) = (bytesTransferred, totalSize);
        public void Report(long bytesTransferred) => Bytes = bytesTransferred;
    }

    private sealed class CountingStream : Stream
    {
        private long _n;
        public override void Write(byte[] buffer, int offset, int count) => _n += count;
        public override void Write(ReadOnlySpan<byte> buffer) => _n += buffer.Length;
        public override long Length => _n;
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Position { get => _n; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
