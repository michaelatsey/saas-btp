using Microsoft.AspNetCore.Identity;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Codes;

/// <summary>
/// The code hasher over ASP.NET Core Identity's <see cref="IPasswordHasher{TUser}"/>, the container's,
/// which <c>AddIdentityCore</c> registers (ADR-ARCH-042 decision 2: "Hashing short secrets stored (sign-in
/// codes, ...) | Identity's <c>IPasswordHasher&lt;TUser&gt;</c>"), so that only a salted hash of a code is
/// held (ADR-ARCH-046 decision 3).
/// </summary>
/// <remarks>
/// A code belongs to a contact, not to an account, so no user is at hand: the hasher is given one
/// placeholder user, never stored. Identity's <see cref="PasswordHasher{TUser}"/> reads neither the user
/// nor any of its fields (dotnet/aspnetcore <c>v10.0.12</c>,
/// <c>src/Identity/Extensions.Core/src/PasswordHasher.cs</c>, <c>HashPassword</c> and
/// <c>VerifyHashedPassword</c>). A code matches on any result but <see cref="PasswordVerificationResult.Failed"/>:
/// <see cref="PasswordVerificationResult.SuccessRehashNeeded"/> is a match, and nothing is rehashed, since a
/// code lives 10 minutes (ADR-ARCH-046 decision 2). Nothing here logs.
/// </remarks>
internal sealed class PasswordCodeHasher(IPasswordHasher<AccountUser> hasher) : ICodeHasher
{
    private static readonly AccountUser NoUser = new() { CreatedAt = DateTimeOffset.UnixEpoch, CreatedBy = "code-hasher" };

    /// <inheritdoc />
    public string Hash(string code)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        return hasher.HashPassword(NoUser, code);
    }

    /// <inheritdoc />
    public bool Matches(string hash, string code)
    {
        ArgumentException.ThrowIfNullOrEmpty(hash);
        ArgumentNullException.ThrowIfNull(code);
        return hasher.VerifyHashedPassword(NoUser, hash, code) != PasswordVerificationResult.Failed;
    }
}
