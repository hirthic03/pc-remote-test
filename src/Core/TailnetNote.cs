using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcRemote.Core;

/// <summary>One device on the private network and every address it owns.</summary>
public sealed record TailnetDevice(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("os")] string Os,
    [property: JsonPropertyName("addresses")] string[] Addresses)
{
    /// <summary>When its sign-in to the private network runs out. Null: never, or not known.</summary>
    [JsonPropertyName("keyEnds")] public DateTimeOffset? KeyEnds { get; set; }
    /// <summary>Its full name in the private network, such as laptop.tail1234.ts.net.</summary>
    [JsonPropertyName("dns")] public string Dns { get; set; } = "";
    [JsonPropertyName("online")] public bool Online { get; set; }
}

/// <summary>A phone has two private addresses, an old style and a new style one. This note says which two belong together.</summary>
public sealed record TailnetNote(
    [property: JsonPropertyName("readAt")] DateTimeOffset ReadAt,
    [property: JsonPropertyName("devices")] TailnetDevice[] Devices)
{
    /// <summary>The same for this PC.</summary>
    [JsonPropertyName("keyEnds")] public DateTimeOffset? KeyEnds { get; set; }

    /// <summary>Reads the answer of "tailscale status --json".</summary>
    public static TailnetNote? Parse(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var devices = new List<TailnetDevice>();
            if (doc.RootElement.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
            {
                foreach (var peer in peers.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object).Take(100))
                {
                    if (!peer.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;
                    devices.Add(new TailnetDevice(Text(peer, "ID"), Text(peer, "HostName"), Text(peer, "OS"),
                        ips.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).Take(4).ToArray()) { KeyEnds = Date(peer, "KeyExpiry"), Dns = Text(peer, "DNSName").TrimEnd('.').ToLowerInvariant(), Online = peer.TryGetProperty("Online", out var on) && on.ValueKind == JsonValueKind.True });
                }
            }
            return new TailnetNote(now, [.. devices]) { KeyEnds = doc.RootElement.TryGetProperty("Self", out var self) && self.ValueKind == JsonValueKind.Object ? Date(self, "KeyExpiry") : null };
        }
        catch (JsonException) { return null; }
    }

    private static DateTimeOffset? Date(JsonElement parent, string name) => parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var at) && at.Year > 2000 ? at : null;

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? new string(v.GetString()!.Where(c => !char.IsControl(c)).Take(80).ToArray()) : "";
}
