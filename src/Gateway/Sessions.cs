using System.Security.Cryptography;

namespace PcRemote.Gateway;

/// <summary>Who is signed in. Kept in memory only: a restart of the gateway signs everyone out.</summary>
public sealed class Sessions(TimeProvider time)
{
    public const string Cookie = "__Host-pcr";
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Longest = TimeSpan.FromHours(12);
    private readonly Lock _gate = new();
    private byte[]? _digest;
    private byte[] _credential = [];
    private DateTimeOffset _started;
    private DateTimeOffset _seen;

    /// <summary>Starts a session and ends any earlier one. There is only one phone, so there is only one session.</summary>
    public string Begin(Phone phone)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            _digest = SHA256.HashData(Convert.FromHexString(token));
            _credential = phone.CredentialId;
            _started = _seen = time.GetUtcNow();
        }
        return token;
    }

    /// <summary>A session belongs to the passkey that opened it. It dies with that phone and never carries over to another one.</summary>
    public bool IsValid(string? token, Phone? phone)
    {
        if (phone is null || token is not { Length: 64 } || !token.All(char.IsAsciiHexDigitLower)) return false;
        var digest = SHA256.HashData(Convert.FromHexString(token));
        lock (_gate)
        {
            if (_digest is null) return false;
            var now = time.GetUtcNow();
            if (now - _seen > Idle || now - _started > Longest || now < _started || !phone.IsSame(_credential))
            {
                _digest = null;
                return false;
            }
            if (!CryptographicOperations.FixedTimeEquals(digest, _digest)) return false;
            _seen = now;
            return true;
        }
    }

    public void End()
    {
        lock (_gate) _digest = null;
    }
}
