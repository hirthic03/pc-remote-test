using Fido2NetLib;
using Fido2NetLib.Objects;

namespace PcRemote.Gateway;

/// <summary>Checks Face ID, fingerprint or passcode sign-ins. The cryptography is done by the Fido2 library, not by our own code.</summary>
public sealed class Passkeys
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(2);
    private readonly Fido2 _fido;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Pending<CredentialCreateOptions>? _enrol;
    private Pending<AssertionOptions>? _signIn;

    private sealed record Pending<T>(T Options, string Address, DateTimeOffset Until);

    public Passkeys(GatewayConfig config, TimeProvider time)
    {
        _time = time;
        _fido = new Fido2(new Fido2Configuration
        {
            RPID = config.Host,
            RPName = "PC Remote",
            Origins = new HashSet<string> { config.Origin },
            Timeout = (uint)Life.TotalMilliseconds,
            ChallengeSize = 32,
        }, metadataService: null!);
    }

    public CredentialCreateOptions BeginEnrol(string address, byte[] userHandle)
    {
        var options = _fido.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User { Id = userHandle, Name = "owner", DisplayName = "PC owner" },
            AuthenticatorSelection = new AuthenticatorSelection
            {
                // Only the phone's own lock, never a loose USB key or another device.
                AuthenticatorAttachment = AuthenticatorAttachment.Platform,
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        lock (_gate) _enrol = new(options, address, _time.GetUtcNow() + Life);
        return options;
    }

    public async Task<RegisteredPublicKeyCredential?> FinishEnrolAsync(string address, AuthenticatorAttestationRawResponse reply, CancellationToken stop)
    {
        if (Take(ref _enrol, address) is not { } options) return null;
        try
        {
            return await _fido.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = reply,
                OriginalOptions = options,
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
        var options = _fido.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [new PublicKeyCredentialDescriptor(phone.CredentialId)],
            UserVerification = UserVerificationRequirement.Required,
        });
        lock (_gate) _signIn = new(options, address, _time.GetUtcNow() + Life);
        return options;
    }

    public async Task<VerifyAssertionResult?> FinishSignInAsync(string address, Phone phone, AuthenticatorAssertionRawResponse reply, CancellationToken stop)
    {
        if (Take(ref _signIn, address) is not { } options) return null;
        if (reply.RawId is null || !reply.RawId.AsSpan().SequenceEqual(phone.CredentialId)) return null;
        try
        {
            return await _fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = reply,
                OriginalOptions = options,
                StoredPublicKey = phone.PublicKey,
                StoredSignatureCounter = phone.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (p, _) => Task.FromResult(
                    p.UserHandle.AsSpan().SequenceEqual(phone.UserHandle) && p.CredentialId.AsSpan().SequenceEqual(phone.CredentialId)),
            }, stop);
        }
        catch (Exception e) when (IsBadReply(e))
        {
            return null;
        }
    }

    /// <summary>Each question can be answered once, only by the address that asked for it, and only for two minutes.</summary>
    private T? Take<T>(ref Pending<T>? slot, string address) where T : class
    {
        lock (_gate)
        {
            var pending = slot;
            slot = null;
            return pending is not null && pending.Address == address && pending.Until > _time.GetUtcNow() ? pending.Options : null;
        }
    }

    /// <summary>A reply that is wrong in any way counts as a refusal. Anything else is a fault and is allowed to surface.</summary>
    internal static bool IsBadReply(Exception e) => e is Fido2VerificationException or ArgumentException or FormatException
        or InvalidOperationException or NullReferenceException or IndexOutOfRangeException
        or System.Text.Json.JsonException or System.Formats.Cbor.CborContentException
        or System.Security.Cryptography.CryptographicException;
}
