using Fido2NetLib;
using Fido2NetLib.Objects;

namespace PcRemote.Gateway;

/// <summary>Checks Face ID, fingerprint or passcode sign-ins. The cryptography is done by the Fido2 library, not by our own code.</summary>
public sealed class Passkeys
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(2);
    private readonly string _host;
    private readonly Dictionary<string, Fido2> _all = [];
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Pending<CredentialCreateOptions>? _enrol;
    private Pending<AssertionOptions>? _signIn;

    private sealed record Pending<T>(T Options, string Address, string Host, DateTimeOffset Until);

    public Passkeys(GatewayConfig config, TimeProvider time)
    {
        (_time, _host) = (time, config.Host);
    }

    /// <param name="host">The PC from which the phone has its app. A passkey belongs to that address, also when it opens another PC.</param>
    private Fido2 For(string host)
    {
        lock (_all)
        {
            if (_all.TryGetValue(host, out var f)) return f;
            if (_all.Count > 20) _all.Clear();
            return _all[host] = new Fido2(new Fido2Configuration
            {
                RPID = host,
                RPName = "PC Remote",
                Origins = new HashSet<string> { $"https://{host}" },
                Timeout = (uint)Life.TotalMilliseconds,
                ChallengeSize = 32,
            }, metadataService: null!);
        }
    }

    public CredentialCreateOptions BeginEnrol(string address, byte[] userHandle, string? host = null)
    {
        host ??= _host;
        var options = For(host).RequestNewCredential(new RequestNewCredentialParams
        {
            // The phone shows this name when he looks at his passkeys. Each PC has one of its own.
            User = new Fido2User { Id = userHandle, Name = Environment.MachineName, DisplayName = $"PC Remote, {Environment.MachineName}" },
            AuthenticatorSelection = new AuthenticatorSelection
            {
                // Only the phone's own lock, never a loose USB key or another device.
                AuthenticatorAttachment = AuthenticatorAttachment.Platform,
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        lock (_gate) _enrol = new(options, address, host, _time.GetUtcNow() + Life);
        return options;
    }

    public async Task<RegisteredPublicKeyCredential?> FinishEnrolAsync(string address, AuthenticatorAttestationRawResponse reply, CancellationToken stop)
    {
        if (Take(ref _enrol, address) is not { } p) return null;
        try
        {
            return await For(p.Host).MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = reply,
                OriginalOptions = p.Options,
                IsCredentialIdUniqueToUserCallback = static (_, _) => Task.FromResult(true),
            }, stop);
        }
        catch (Exception e) when (IsBadReply(e))
        {
            return null;
        }
    }

    public AssertionOptions BeginSignIn(string address, Phone phone)
    {
        var host = phone.Host ?? _host;
        var options = For(host).GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [new PublicKeyCredentialDescriptor(phone.CredentialId)],
            UserVerification = UserVerificationRequirement.Required,
        });
        lock (_gate) _signIn = new(options, address, host, _time.GetUtcNow() + Life);
        return options;
    }

    public async Task<VerifyAssertionResult?> FinishSignInAsync(string address, Phone phone, AuthenticatorAssertionRawResponse reply, CancellationToken stop)
    {
        if (Take(ref _signIn, address) is not { } p) return null;
        if (reply.RawId is null || !reply.RawId.AsSpan().SequenceEqual(phone.CredentialId)) return null;
        try
        {
            return await For(p.Host).MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = reply,
                OriginalOptions = p.Options,
                StoredPublicKey = phone.PublicKey,
                StoredSignatureCounter = phone.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (c, _) => Task.FromResult(
                    c.UserHandle.AsSpan().SequenceEqual(phone.UserHandle) && c.CredentialId.AsSpan().SequenceEqual(phone.CredentialId)),
            }, stop);
        }
        catch (Exception e) when (IsBadReply(e))
        {
            return null;
        }
    }

    /// <summary>Each question can be answered once, only by the address that asked for it, and only for two minutes.</summary>
    private Pending<T>? Take<T>(ref Pending<T>? slot, string address) where T : class
    {
        lock (_gate)
        {
            var pending = slot;
            slot = null;
            return pending is not null && pending.Address == address && pending.Until > _time.GetUtcNow() ? pending : null;
        }
    }

    /// <summary>A reply that is wrong in any way counts as a refusal. Anything else is a fault and is allowed to surface.</summary>
    internal static bool IsBadReply(Exception e) => e is Fido2VerificationException or ArgumentException or FormatException
        or InvalidOperationException or NullReferenceException or IndexOutOfRangeException
        or System.Text.Json.JsonException or System.Formats.Cbor.CborContentException
        or System.Security.Cryptography.CryptographicException;
}
