using System.Buffers.Binary;
using Microsoft.AspNetCore.WebUtilities;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// A software passkey authenticator for the console's tests (#285): an ECDSA P-256 key, answering WebAuthn's
/// creation with a <c>none</c> attestation and its requests with ES256 assertions, the user present and
/// verified, as a platform authenticator does. The CBOR it writes is the little WebAuthn needs, encoded by
/// hand: the COSE key of an EC2 P-256 key and the attestation object.
/// </summary>
internal sealed class TestAuthenticator : IDisposable
{
    /// <summary>The origin of the tests' identity host, <c>Messages__IdentityOrigin</c> (HostSettings).</summary>
    public const string Origin = "https://id.saasbtp.ci";

    /// <summary>The relying party: the origin's host.</summary>
    public const string RpId = "id.saasbtp.ci";

    private const byte UserPresent = 0x01;

    private const byte UserVerified = 0x04;

    private const byte AttestedCredentialData = 0x40;

    private static readonly string[] Transports = ["internal"];

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The credential's identifier.</summary>
    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(16);

    /// <summary>The user handle the creation options named, sent back by every assertion; settable to name another account.</summary>
    public string? UserHandle { get; set; }

    /// <summary>The last sign count sent; each assertion sends the next one unless <see cref="RepeatSignCount"/>.</summary>
    public uint SignCount { get; private set; }

    /// <summary>When set, the next assertions repeat the last sign count, as a replay does.</summary>
    public bool RepeatSignCount { get; set; }

    /// <summary>When set, every assertion sends a sign count of zero, as an authenticator that keeps no counter does.</summary>
    public bool KeepsNoSignCount { get; set; }

    /// <summary>The user handle of an account identifier, as the console's creation options give it.</summary>
    public static string HandleOf(Guid account) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(account.ToString("D")));

    /// <summary>The registration response to <c>navigator.credentials.create()</c> with these options, as its <c>toJSON()</c>.</summary>
    public string Create(string creationOptionsJson)
    {
        using var options = JsonDocument.Parse(creationOptionsJson);
        var challenge = options.RootElement.GetProperty("challenge").GetString()!;
        UserHandle = options.RootElement.GetProperty("user").GetProperty("id").GetString();

        var clientData = ClientData("webauthn.create", challenge);
        var authenticatorData = AuthenticatorData(UserPresent | UserVerified | AttestedCredentialData, 0, AttestedData());
        var attestationObject = Concat(
            [0xA3],
            Text("fmt"), Text("none"),
            Text("attStmt"), [0xA0],
            Text("authData"), Bytes(authenticatorData));

        return JsonSerializer.Serialize(new
        {
            id = WebEncoders.Base64UrlEncode(CredentialId),
            rawId = WebEncoders.Base64UrlEncode(CredentialId),
            type = "public-key",
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                attestationObject = WebEncoders.Base64UrlEncode(attestationObject),
                transports = Transports,
            },
            clientExtensionResults = new { },
            authenticatorAttachment = "platform",
        });
    }

    /// <summary>The authentication response to <c>navigator.credentials.get()</c> with these options, as its <c>toJSON()</c>.</summary>
    public string Get(string requestOptionsJson, bool wrongSignature = false)
    {
        using var options = JsonDocument.Parse(requestOptionsJson);
        var challenge = options.RootElement.GetProperty("challenge").GetString()!;
        if (!RepeatSignCount && !KeepsNoSignCount)
            SignCount++;

        var clientData = ClientData("webauthn.get", challenge);
        var authenticatorData = AuthenticatorData(UserPresent | UserVerified, SignCount, []);
        var signature = _key.SignData(
            Concat(authenticatorData, SHA256.HashData(clientData)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        if (wrongSignature)
            signature[^1] ^= 0x01;

        return JsonSerializer.Serialize(new
        {
            id = WebEncoders.Base64UrlEncode(CredentialId),
            rawId = WebEncoders.Base64UrlEncode(CredentialId),
            type = "public-key",
            response = new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                authenticatorData = WebEncoders.Base64UrlEncode(authenticatorData),
                signature = WebEncoders.Base64UrlEncode(signature),
                userHandle = UserHandle,
            },
            clientExtensionResults = new { },
            authenticatorAttachment = "platform",
        });
    }

    public void Dispose() => _key.Dispose();

    private static byte[] ClientData(string type, string challenge) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin = Origin, crossOrigin = false });

    private static byte[] AuthenticatorData(int flags, uint signCount, byte[] attested)
    {
        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, signCount);
        return Concat(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)), [(byte)flags], count, attested);
    }

    /// <summary>The AAGUID (zero), the credential identifier with its length, and the COSE key.</summary>
    private byte[] AttestedData()
    {
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)CredentialId.Length);
        var point = _key.ExportParameters(includePrivateParameters: false).Q;
        // {1: 2 (EC2), 3: -7 (ES256), -1: 1 (P-256), -2: x, -3: y}
        var coseKey = Concat([0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21], Bytes(point.X!), [0x22], Bytes(point.Y!));
        return Concat(new byte[16], length, CredentialId, coseKey);
    }

    /// <summary>A CBOR text string shorter than 24 bytes.</summary>
    private static byte[] Text(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return Concat([(byte)(0x60 | bytes.Length)], bytes);
    }

    /// <summary>A CBOR byte string.</summary>
    private static byte[] Bytes(byte[] value) => value.Length switch
    {
        < 24 => Concat([(byte)(0x40 | value.Length)], value),
        < 256 => Concat([0x58, (byte)value.Length], value),
        _ => Concat([0x59, (byte)(value.Length >> 8), (byte)value.Length], value),
    };

    private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(part => part)];
}
