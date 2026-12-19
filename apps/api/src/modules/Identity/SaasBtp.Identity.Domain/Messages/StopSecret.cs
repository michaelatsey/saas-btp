using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// The secret of a stop link (ADR-ARCH-049 decision 3, ADR-ARCH-077): 128 bits from
/// <see cref="RandomNumberGenerator"/>, written as 22 characters of unpadded base64url (RFC 4648 section 5) in
/// the link's fragment, and kept only as its SHA-256, unsalted: at 128 bits a salted hash is not needed.
/// </summary>
public sealed class StopSecret : IValueObject, IEquatable<StopSecret>
{
    /// <summary>The secret's length in bytes: 128 bits.</summary>
    public const int Bytes = 16;

    /// <summary>The characters of the secret as written: 128 bits in unpadded base64url.</summary>
    public const int Length = 22;

    private readonly string _text;

    private StopSecret(string text) => _text = text;

    /// <summary>The secret as written in the link.</summary>
    public string Text => _text;

    /// <summary>The SHA-256 of the secret as written: the only form stored.</summary>
    public byte[] Sha256() => SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(_text));

    /// <summary>A new secret, drawn from the system's generator.</summary>
    public static StopSecret Draw() => new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes)));

    /// <summary>
    /// Reads <paramref name="text"/> as a secret: exactly <see cref="Length"/> characters of the base64url alphabet,
    /// nothing else (ADR-ARCH-077 decision 4). Whether a notice carries it is not read here.
    /// </summary>
    /// <param name="text">The secret as received; null is none.</param>
    /// <param name="secret">The secret, when <paramref name="text"/> is written as one.</param>
    public static bool TryRead(string? text, [NotNullWhen(true)] out StopSecret? secret)
    {
        secret = text is { Length: Length } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? new StopSecret(text) : null;
        return secret is not null;
    }

    /// <inheritdoc />
    public bool Equals(StopSecret? other) => other is not null && string.Equals(_text, other._text, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as StopSecret);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_text);

    /// <summary>Never the secret.</summary>
    public override string ToString() => "***";
}
