using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcRemote.Gateway.Tests;

/// <summary>A pretend phone that makes real passkey signatures, and can be told to cheat in one exact way.</summary>
internal sealed class SoftPhone : IDisposable
{
    public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public readonly byte[] Id = RandomNumberGenerator.GetBytes(32);
    public byte[] Handle = [];
    public uint Count;

    public sealed record Cheat
    {
        public string? Origin { get; init; }
        public string? RpId { get; init; }
        public byte[]? Challenge { get; init; }
        public string? Type { get; init; }
        public bool NoFace { get; init; }
        public bool NoTouch { get; init; }
        public bool BrokenSignature { get; init; }
        public ECDsa? OtherKey { get; init; }
        public byte[]? OtherId { get; init; }
        public byte[]? OtherHandle { get; init; }
        public uint? Count { get; init; }
        public bool CrossOrigin { get; init; }
    }

    public string Make(JsonNode options, string origin, Cheat? c = null)
    {
        c ??= new Cheat();
        Handle = Un64(options["user"]!["id"]!.GetValue<string>());
        var client = Client(c.Type ?? "webauthn.create", c.Challenge ?? Un64(options["challenge"]!.GetValue<string>()), c.Origin ?? origin, c.CrossOrigin);
        var auth = Auth(c.RpId ?? options["rp"]!["id"]!.GetValue<string>(), c, attested: true);
        var w = new CborWriter(CborConformanceMode.Ctap2Canonical);
        w.WriteStartMap(3);
        w.WriteTextString("fmt"); w.WriteTextString("none");
        w.WriteTextString("attStmt"); w.WriteStartMap(0); w.WriteEndMap();
        w.WriteTextString("authData"); w.WriteByteString(auth);
        w.WriteEndMap();
        return JsonSerializer.Serialize(new
        {
            id = To64(Id), rawId = To64(Id), type = "public-key", clientExtensionResults = new { },
            response = new { attestationObject = To64(w.Encode()), clientDataJSON = To64(client) },
        });
    }

    public string Sign(JsonNode options, string origin, Cheat? c = null)
    {
        c ??= new Cheat();
        var client = Client(c.Type ?? "webauthn.get", c.Challenge ?? Un64(options["challenge"]!.GetValue<string>()), c.Origin ?? origin, c.CrossOrigin);
        var auth = Auth(c.RpId ?? options["rpId"]!.GetValue<string>(), c, attested: false);
        var signature = (c.OtherKey ?? Key).SignData([.. auth, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (c.BrokenSignature) signature[^1] ^= 1;
        var id = c.OtherId ?? Id;
        return JsonSerializer.Serialize(new
        {
            id = To64(id), rawId = To64(id), type = "public-key", clientExtensionResults = new { },
            response = new { authenticatorData = To64(auth), clientDataJSON = To64(client), signature = To64(signature), userHandle = To64(c.OtherHandle ?? Handle) },
        });
    }

    private static byte[] Client(string type, byte[] challenge, string origin, bool cross) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, challenge = To64(challenge), origin, crossOrigin = cross }));

    private byte[] Auth(string rpId, Cheat c, bool attested)
    {
        var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)));
        data.Add((byte)((c.NoTouch ? 0 : 1) | (c.NoFace ? 0 : 4) | (attested ? 0x40 : 0)));
        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, c.Count ?? Count);
        data.AddRange(count);
        if (attested)
        {
            data.AddRange(new byte[16]);
            var length = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)Id.Length);
            data.AddRange(length);
            data.AddRange(Id);
            var p = Key.ExportParameters(false);
            var w = new CborWriter(CborConformanceMode.Ctap2Canonical);
            w.WriteStartMap(5);
            w.WriteInt32(1); w.WriteInt32(2);
            w.WriteInt32(3); w.WriteInt32(-7);
            w.WriteInt32(-1); w.WriteInt32(1);
            w.WriteInt32(-2); w.WriteByteString(p.Q.X!);
            w.WriteInt32(-3); w.WriteByteString(p.Q.Y!);
            w.WriteEndMap();
            data.AddRange(w.Encode());
        }
        return [.. data];
    }

    public static string To64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] Un64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '='));
    public void Dispose() => Key.Dispose();
}
