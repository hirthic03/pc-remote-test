using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>The one phone that may come in: its passkey and the private addresses Tailscale gave it.</summary>
public sealed record Phone
{
    [JsonPropertyName("credentialId")] public required byte[] CredentialId { get; init; }
    [JsonPropertyName("publicKey")] public required byte[] PublicKey { get; init; }
    [JsonPropertyName("signCount")] public required uint SignCount { get; init; }
    [JsonPropertyName("userHandle")] public required byte[] UserHandle { get; init; }
    [JsonPropertyName("addresses")] public required string[] Addresses { get; init; }
    [JsonPropertyName("deviceName")] public required string DeviceName { get; init; }
    [JsonPropertyName("synced")] public required bool Synced { get; init; }
    [JsonPropertyName("addedAt")] public required DateTimeOffset AddedAt { get; init; }
    /// <summary>The PC whose app this phone uses. Its passkey belongs to that address. Null: this PC.</summary>
    [JsonPropertyName("host")] public string? Host { get; init; }

    public bool Owns(IPAddress address) => Addresses.Any(a => IPAddress.TryParse(a, out var mine) && mine.Equals(address));
    public bool IsSame(byte[] credentialId) => CredentialId.AsSpan().SequenceEqual(credentialId);
}

public sealed class PhoneStore(AppPaths paths)
{
    /// <summary>Read from the disk every time, so a phone removed at the PC is locked out at once.</summary>
    public Phone? Current => AtomicFile.ReadOrNull(paths.Phone) is { } bytes
        ? JsonSerializer.Deserialize(bytes, GatewayJson.Default.Phone) ?? throw new JsonException("The phone record is empty.")
        : null;

    /// <summary>Adds the phone and uses up the setup code in one step. Without a code still on the disk, no phone is added.</summary>
    public bool TryAdd(Phone phone)
    {
        using var held = Exclusive.Take(paths.Data);
        if (AtomicFile.ReadOrNull(paths.Phone) is not null || AtomicFile.ReadOrNull(paths.SetupCode) is null) return false;
        Save(phone);
        File.Delete(paths.SetupCode);
        return true;
    }

    /// <summary>Notes the passkey's counter. Says no if that phone was removed or replaced in the meantime.</summary>
    public bool Accept(byte[] credentialId, uint count)
    {
        using var held = Exclusive.Take(paths.Data);
        if (Current is not { } phone || !phone.IsSame(credentialId)) return false;
        // Most phones always send 0, and then nothing needs writing.
        if (phone.SignCount != count) Save(phone with { SignCount = count });
        return true;
    }

    /// <summary>The new phone takes the place of the old one, in one step. Says no if the old one is not there any more.</summary>
    public bool Replace(byte[] old, Phone phone)
    {
        using var held = Exclusive.Take(paths.Data);
        if (Current is not { } now || !now.IsSame(old)) return false;
        Save(phone);
        return true;
    }

    /// <summary>Removes the phone and any setup code that is still open.</summary>
    public bool Forget()
    {
        using var held = Exclusive.Take(paths.Data);
        var had = AtomicFile.ReadOrNull(paths.Phone) is not null;
        File.Delete(paths.SetupCode);
        File.Delete(paths.Phone);
        return had;
    }

    private void Save(Phone phone) => AtomicFile.Write(paths.Phone, JsonSerializer.SerializeToUtf8Bytes(phone, GatewayJson.Default.Phone));
}
