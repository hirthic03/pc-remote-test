using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcRemote.Gateway;

/// <summary>Settings written once by the installer, at the PC. The phone can never change them.</summary>
public sealed record GatewayConfig
{
    /// <summary>The private network name of this PC, for example pc.tail1234.ts.net.</summary>
    [JsonPropertyName("host")] public required string Host { get; init; }
    /// <summary>The Tailscale sign-in name of the owner. Any other person is refused.</summary>
    [JsonPropertyName("ownerLogin")] public required string OwnerLogin { get; init; }
    /// <summary>The owner's Windows account. The helper in his session must run as him.</summary>
    [JsonPropertyName("ownerSid")] public string? OwnerSid { get; set; }
    [JsonPropertyName("port")] public int Port { get; set; } = DefaultPort;
    /// <summary>The big model for questions that need thought: a part of its name in Atomic Chat, and the port that Atomic Chat opens for other programs on this PC.</summary>
    [JsonPropertyName("thinker")] public string Thinker { get; set; } = "DeepSeek-V4.1-Flash";
    [JsonPropertyName("thinkerPort")] public int ThinkerPort { get; set; } = 1337;
    /// <summary>Where Model Keeper answers, the owner's program that keeps the big model up to date. The model that it made the main one is used, whatever its name.</summary>
    [JsonPropertyName("keeperPort")] public int KeeperPort { get; set; } = 4795;

    /// <summary>So much of the graphics card must be free before the big model is woken. Its engine says by itself when that is still too little.</summary>
    [JsonPropertyName("thinkerNeedMiB")] public int ThinkerNeedMiB { get; set; } = 5000;

    public const int DefaultPort = 47817;
    public string Origin => $"https://{Host}";
    /// <summary>The private network, for example tail1234.ts.net. All PCs in it belong to the same owner.</summary>
    public string Network => Host[(Host.IndexOf('.', StringComparison.Ordinal) + 1)..];

    /// <summary>The name of a PC in this private network out of an address such as https://laptop.tail1234.ts.net. Null for anything else.</summary>
    public string? Sibling(string? origin)
    {
        const string Begin = "https://";
        if (origin is null || !origin.StartsWith(Begin, StringComparison.Ordinal)) return null;
        var host = origin[Begin.Length..];
        return IsSibling(host) ? host : null;
    }
    public bool IsSibling(string host) => host.EndsWith("." + Network, StringComparison.Ordinal) && host[..^(Network.Length + 1)] is { Length: > 0 and <= 63 } name && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') && name[0] != '-';

    public static GatewayConfig Load(string path)
    {
        var config = JsonSerializer.Deserialize(File.ReadAllBytes(path), GatewayJson.Default.GatewayConfig)
            ?? throw new InvalidDataException("The settings file is empty.");
        config.Check();
        return config;
    }

    public void Check()
    {
        if (Uri.CheckHostName(Host) != UriHostNameType.Dns || Host.Any(char.IsAsciiLetterUpper) || !Host.Contains('.') || Host.EndsWith('.'))
            throw new InvalidDataException("The PC's network name in the settings is not valid.");
        if (string.IsNullOrWhiteSpace(OwnerLogin) || OwnerLogin.Any(char.IsControl))
            throw new InvalidDataException("The owner's sign-in name is missing from the settings.");
        if (Port is < 1024 or > 65535)
            throw new InvalidDataException("The port in the settings is not valid.");
        if (ThinkerPort is < 1 or > 65535 || KeeperPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(Thinker))
            throw new InvalidDataException("The settings for the big model are not valid.");
    }
}

/// <summary>Addresses that Tailscale hands out. Each belongs to one device and is tied to that device's key.</summary>
public static class TailnetAddress
{
    private static readonly IPNetwork V4 = IPNetwork.Parse("100.64.0.0/10");
    private static readonly IPNetwork V6 = IPNetwork.Parse("fd7a:115c:a1e0::/48");

    public static bool TryParse(string? text, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrEmpty(text) || text.Length > 45 || !IPAddress.TryParse(text, out var parsed)) return false;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        if (!string.Equals(parsed.ToString(), text, StringComparison.OrdinalIgnoreCase) || parsed.ScopeIdOrZero() != 0) return false;
        address = parsed;
        return V4.Contains(parsed) || V6.Contains(parsed);
    }

    private static long ScopeIdOrZero(this IPAddress a) =>
        a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? a.ScopeId : 0;
}
