using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

public sealed record SetupCodeRecord
{
    [JsonPropertyName("salt")] public required byte[] Salt { get; init; }
    [JsonPropertyName("hash")] public required byte[] Hash { get; init; }
    [JsonPropertyName("expiresAt")] public required DateTimeOffset ExpiresAt { get; init; }
    [JsonPropertyName("triesLeft")] public required int TriesLeft { get; init; }
}

/// <summary>A code made at the PC that lets one phone be added. It works once, for a short time, and dies after five wrong tries.</summary>
public sealed class SetupCode(AppPaths paths, TimeProvider time)
{
    // No 0, O, 1, I or L: they are easy to misread.
    private const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int Length = 12;
    public const int Tries = 5;
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(20);

    public string Create()
    {
        var code = RandomNumberGenerator.GetString(Letters, Length);
        var salt = RandomNumberGenerator.GetBytes(16);
        using var held = Exclusive.Take(paths.Data);
        Save(new SetupCodeRecord { Salt = salt, Hash = Digest(code, salt), ExpiresAt = time.GetUtcNow() + Life, TriesLeft = Tries });
        return $"{code[..4]}-{code[4..8]}-{code[8..]}";
    }

    public bool IsOpen => Load() is { } r && r.TriesLeft > 0 && r.ExpiresAt > time.GetUtcNow();

    public bool Check(string typed)
    {
        using var held = Exclusive.Take(paths.Data);
        if (Load() is not { } record) return false;
        if (record.TriesLeft <= 0 || record.ExpiresAt <= time.GetUtcNow()) return false;
        var clean = new string(typed.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(Length + 1).ToArray());
        // The try is taken away before the answer is known, so stopping the program half way gives no free guess.
        Save(record with { TriesLeft = record.TriesLeft - 1 });
        return CryptographicOperations.FixedTimeEquals(Digest(clean, record.Salt), record.Hash);
    }

    private SetupCodeRecord? Load() => AtomicFile.ReadOrNull(paths.SetupCode) is { } bytes
        ? JsonSerializer.Deserialize(bytes, GatewayJson.Default.SetupCodeRecord) : null;

    private void Save(SetupCodeRecord record) =>
        AtomicFile.Write(paths.SetupCode, JsonSerializer.SerializeToUtf8Bytes(record, GatewayJson.Default.SetupCodeRecord));

    private static byte[] Digest(string code, byte[] salt) => HMACSHA256.HashData(salt, Encoding.ASCII.GetBytes(code));
}
