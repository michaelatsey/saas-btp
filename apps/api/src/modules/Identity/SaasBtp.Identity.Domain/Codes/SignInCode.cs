using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>
/// A code sent to a contact (ADR-ARCH-046 decision 1): 8 decimal digits, drawn from
/// <see cref="RandomNumberGenerator"/> (ADR-ARCH-042 decision 2). Only its hash is held
/// (<see cref="CodeChallenge"/>); the digits exist only to be sent and to be compared.
/// </summary>
/// <remarks>
/// <see cref="ToString"/> does not print the digits, so that a code written in a log or an
/// exception message, through an outcome that carries it, shows nothing of it.
/// </remarks>
public sealed record SignInCode : IValueObject
{
    /// <summary>The number of digits.</summary>
    public const int Length = 8;

    private const int Count = 100_000_000;

    private SignInCode(string value) => Value = value;

    /// <summary>The 8 ASCII digits.</summary>
    public string Value { get; }

    /// <summary>Draws a new code, uniformly among the 10^8 codes.</summary>
    public static SignInCode Draw() =>
        new(RandomNumberGenerator.GetInt32(Count).ToString("D8", CultureInfo.InvariantCulture));

    /// <summary>Reads <paramref name="text"/> as a code: exactly 8 ASCII digits, nothing else.</summary>
    /// <param name="text">The code as entered; null is not a code.</param>
    /// <param name="code">The code, when <paramref name="text"/> is one.</param>
    /// <returns>Whether <paramref name="text"/> is a code.</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out SignInCode? code)
    {
        code = text is { Length: Length } && text.All(char.IsAsciiDigit) ? new SignInCode(text) : null;
        return code is not null;
    }

    /// <summary>A placeholder of the code's length; never its digits.</summary>
    public override string ToString() => new('*', Length);
}
