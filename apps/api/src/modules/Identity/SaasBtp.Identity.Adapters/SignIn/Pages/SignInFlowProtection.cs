using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// The sign-in pages' <c>flow</c> and <c>ticket</c> (#318), under two random 256-bit keys made when the host
/// starts, held in its memory only and never written: these are keys, not flow state. A restart refuses the
/// flows in progress.
/// </summary>
/// <remarks>
/// <para>
/// The flow is its payload and an HMAC-SHA256 over a purpose label, the authorization request's parameters
/// (sorted ordinally by name then value) and the payload, each component written with its length before it,
/// so that no separator inside a value moves it across a boundary. It has no random part: the same request,
/// contact, clock and keys give the same value (contract.md §4). It is compared in fixed time.
/// </para>
/// <para>
/// The ticket is the code and the instant the question was asked, encrypted and authenticated with AES-GCM
/// under the second key, a fresh random 96-bit nonce each time, the flow value as associated data.
/// </para>
/// <para>
/// The <c>created</c> value (#319, ADR-ARCH-073) is sealed the same way under the second key, with a purpose
/// label of its own in the associated data, so that a ticket never reads as a creation nor the reverse: the
/// account, its creation authorization, the creation's instant and, once its code was sent, the second contact.
/// </para>
/// </remarks>
internal sealed class SignInFlowProtection : ISignInFlowProtection
{
    private const string FlowPurpose = "saasbtp.sign-in-pages.flow.v1";

    private const string TicketPurpose = "saasbtp.sign-in-pages.ticket.v1";

    private const string CreationPurpose = "saasbtp.sign-in-pages.created.v1";

    private const int NonceSize = 12;

    private const int TagSize = 16;

    private readonly byte[] _flowKey;

    private readonly byte[] _ticketKey;

    public SignInFlowProtection()
        : this(RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32))
    {
    }

    /// <summary>With the keys given: the module's tests only.</summary>
    internal SignInFlowProtection(byte[] flowKey, byte[] ticketKey)
    {
        _flowKey = flowKey;
        _ticketKey = ticketKey;
    }

    /// <inheritdoc />
    public string Protect(SignInFlow flow, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        ArgumentNullException.ThrowIfNull(flow);
        var payload = Payload(flow);
        return WebEncoders.Base64UrlEncode(payload) + "." + WebEncoders.Base64UrlEncode(Mac(payload, parameters));
    }

    /// <inheritdoc />
    public SignInFlow? Read(string? value, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        if (string.IsNullOrEmpty(value) || value.Split('.') is not [var encodedPayload, var encodedMac])
            return null;

        byte[] payload, mac;
        try
        {
            payload = WebEncoders.Base64UrlDecode(encodedPayload);
            mac = WebEncoders.Base64UrlDecode(encodedMac);
        }
        catch (FormatException)
        {
            return null;
        }

        return CryptographicOperations.FixedTimeEquals(mac, Mac(payload, parameters)) ? FlowOf(payload) : null;
    }

    /// <inheritdoc />
    public string ProtectTicket(SignInTicket ticket, string flow)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var code = Encoding.UTF8.GetBytes(ticket.Code);
        var plain = new byte[8 + code.Length];
        BinaryPrimitives.WriteInt64BigEndian(plain, ticket.AskedAt.UtcTicks);
        code.CopyTo(plain, 8);

        var sealedTicket = new byte[NonceSize + plain.Length + TagSize];
        var nonce = sealedTicket.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_ticketKey, TagSize);
        aes.Encrypt(nonce, plain, sealedTicket.AsSpan(NonceSize, plain.Length), sealedTicket.AsSpan(NonceSize + plain.Length), Associated(flow));
        return WebEncoders.Base64UrlEncode(sealedTicket);
    }

    /// <inheritdoc />
    public SignInTicket? ReadTicket(string? value, string flow)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        byte[] sealedTicket;
        try
        {
            sealedTicket = WebEncoders.Base64UrlDecode(value);
        }
        catch (FormatException)
        {
            return null;
        }

        if (sealedTicket.Length < NonceSize + 8 + TagSize)
            return null;

        var length = sealedTicket.Length - NonceSize - TagSize;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(_ticketKey, TagSize);
            aes.Decrypt(sealedTicket.AsSpan(0, NonceSize), sealedTicket.AsSpan(NonceSize, length), sealedTicket.AsSpan(NonceSize + length), plain, Associated(flow));
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }

        var askedAt = new DateTimeOffset(BinaryPrimitives.ReadInt64BigEndian(plain), TimeSpan.Zero);
        return new SignInTicket(Encoding.UTF8.GetString(plain, 8, plain.Length - 8), askedAt);
    }

    /// <inheritdoc />
    public string ProtectCreation(SignInCreation creation, string flow)
    {
        ArgumentNullException.ThrowIfNull(creation);
        var contact = creation.Contact is { } value ? Encoding.UTF8.GetBytes(value) : [];
        var plain = new byte[16 + 16 + 8 + 1 + contact.Length];
        creation.Account.TryWriteBytes(plain.AsSpan(0, 16), bigEndian: true, out _);
        creation.Session.TryWriteBytes(plain.AsSpan(16, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(32), creation.CreatedAt.UtcTicks);
        plain[40] = creation.Contact is null ? (byte)0 : (byte)1;
        contact.CopyTo(plain, 41);
        return Seal(plain, Associated(CreationPurpose, flow));
    }

    /// <inheritdoc />
    public SignInCreation? ReadCreation(string? value, string flow)
    {
        if (Open(value, Associated(CreationPurpose, flow)) is not { Length: >= 41 } plain || plain[40] > 1 || (plain[40] == 0 && plain.Length != 41))
            return null;

        var ticks = BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(32));
        if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
            return null;

        return new SignInCreation(
            new Guid(plain.AsSpan(0, 16), bigEndian: true),
            new Guid(plain.AsSpan(16, 16), bigEndian: true),
            new DateTimeOffset(ticks, TimeSpan.Zero),
            plain[40] == 1 ? Encoding.UTF8.GetString(plain, 41, plain.Length - 41) : null);
    }

    /// <summary><paramref name="plain"/> encrypted and authenticated under the second key, a fresh nonce first.</summary>
    private string Seal(byte[] plain, byte[] associated)
    {
        var sealedValue = new byte[NonceSize + plain.Length + TagSize];
        var nonce = sealedValue.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_ticketKey, TagSize);
        aes.Encrypt(nonce, plain, sealedValue.AsSpan(NonceSize, plain.Length), sealedValue.AsSpan(NonceSize + plain.Length), associated);
        return WebEncoders.Base64UrlEncode(sealedValue);
    }

    /// <summary>What <paramref name="value"/> seals, or null when it was not sealed by this host for <paramref name="associated"/>.</summary>
    private byte[]? Open(string? value, byte[] associated)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        byte[] sealedValue;
        try
        {
            sealedValue = WebEncoders.Base64UrlDecode(value);
        }
        catch (FormatException)
        {
            return null;
        }

        if (sealedValue.Length < NonceSize + TagSize)
            return null;

        var length = sealedValue.Length - NonceSize - TagSize;
        var plain = new byte[length];
        try
        {
            using var aes = new AesGcm(_ticketKey, TagSize);
            aes.Decrypt(sealedValue.AsSpan(0, NonceSize), sealedValue.AsSpan(NonceSize, length), sealedValue.AsSpan(NonceSize + length), plain, associated);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }

        return plain;
    }

    private static byte[] Associated(string flow) => Associated(TicketPurpose, flow);

    private static byte[] Associated(string purpose, string flow) => Encoding.UTF8.GetBytes(purpose + "\n" + flow);

    /// <summary>The payload: the opening instant, then, when bound, the issuance and the contact.</summary>
    private static byte[] Payload(SignInFlow flow)
    {
        using var stream = new MemoryStream();
        Write(stream, flow.OpenedAt.UtcTicks);
        if (flow.Contact is { } contact && flow.IssuedAt is { } issued)
        {
            Write(stream, issued.UtcTicks);
            Write(stream, Encoding.UTF8.GetBytes(contact));
        }

        return stream.ToArray();
    }

    private static SignInFlow? FlowOf(byte[] payload)
    {
        if (payload.Length < 12)
            return null;
        var opened = Read(payload, 0);
        if (payload.Length == 12)
            return opened is { } at ? new SignInFlow(new DateTimeOffset(at, TimeSpan.Zero), null, null) : null;

        var issued = Read(payload, 12);
        var contactLength = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(24));
        if (opened is null || issued is null || payload.Length != 28 + contactLength)
            return null;
        return new SignInFlow(
            new DateTimeOffset(opened.Value, TimeSpan.Zero),
            Encoding.UTF8.GetString(payload, 28, contactLength),
            new DateTimeOffset(issued.Value, TimeSpan.Zero));
    }

    private static long? Read(byte[] payload, int offset) =>
        BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(offset)) == 8 ? BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(offset + 4)) : null;

    private byte[] Mac(byte[] payload, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        using var stream = new MemoryStream();
        Write(stream, Encoding.UTF8.GetBytes(FlowPurpose));
        var sorted = parameters
            .OrderBy(parameter => parameter.Key, StringComparer.Ordinal)
            .ThenBy(parameter => parameter.Value, StringComparer.Ordinal)
            .ToList();
        Write(stream, sorted.Count);
        foreach (var (name, value) in sorted)
        {
            Write(stream, Encoding.UTF8.GetBytes(name));
            Write(stream, Encoding.UTF8.GetBytes(value));
        }

        Write(stream, payload);
        return HMACSHA256.HashData(_flowKey, stream.ToArray());
    }

    private static void Write(MemoryStream stream, byte[] bytes)
    {
        Write(stream, bytes.Length);
        stream.Write(bytes);
    }

    private static void Write(MemoryStream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void Write(MemoryStream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        Write(stream, buffer.ToArray());
    }
}
