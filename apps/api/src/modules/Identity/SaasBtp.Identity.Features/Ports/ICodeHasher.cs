namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The hashing of a code sent to a contact (ADR-ARCH-042 decision 2: Identity's
/// <c>IPasswordHasher&lt;TUser&gt;</c>, implemented by the module's Adapters), so that only a hash is
/// held (ADR-ARCH-046 decision 3). A port of the Features project, since the handlers cannot reach
/// the Adapters that implement it (ADR-ARCH-034 decision 1).
/// </summary>
internal interface ICodeHasher
{
    /// <summary>A hash of <paramref name="code"/>, salted by the hasher.</summary>
    /// <param name="code">The code's digits.</param>
    /// <returns>The hash to hold in place of the code.</returns>
    string Hash(string code);

    /// <summary>Whether <paramref name="hash"/> was made from <paramref name="code"/>.</summary>
    /// <param name="hash">A hash <see cref="Hash"/> made.</param>
    /// <param name="code">The code's digits, as entered.</param>
    /// <returns>Whether the code is the one the hash was made from.</returns>
    bool Matches(string hash, string code);
}
