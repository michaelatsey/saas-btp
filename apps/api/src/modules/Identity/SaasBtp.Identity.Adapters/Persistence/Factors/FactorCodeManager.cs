using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.Persistence.Factors;

/// <summary>
/// ASP.NET Core Identity's recovery-code API for the stronger factor (ADR-ARCH-048 decision 1): Identity's own
/// <see cref="UserManager{TUser}.GenerateNewTwoFactorRecoveryCodesAsync"/>, its codes drawn by the overridden
/// <see cref="CreateTwoFactorRecoveryCode"/> as 12 decimal digits from <see cref="RandomNumberGenerator"/>, and
/// kept by the factor's own store (<see cref="FactorCodeStore"/>), which hashes each.
/// </summary>
/// <remarks>
/// <para>
/// It is a manager of its own, over that store, registered under its own type: the container's
/// <see cref="UserManager{TUser}"/> and <see cref="IUserStore{TUser}"/> stay Identity's, for every other user of
/// Identity's store (the operators' passkeys), and no registration of them is replaced.
/// </para>
/// <para>
/// Identity passes the codes it drew to the store through <c>Distinct()</c> and returns the list it drew
/// (dotnet/aspnetcore <c>v10.0.16</c>, <c>src/Identity/Extensions.Core/src/UserManager.cs</c>,
/// <c>GenerateNewTwoFactorRecoveryCodesAsync</c>): a code drawn twice would leave the store fewer codes than the
/// person is shown. A code already drawn in the same generation is therefore drawn again, so that a set is always
/// distinct; the store still refuses a set of fewer than ten.
/// </para>
/// <para>Nothing here logs a code.</para>
/// </remarks>
internal class FactorCodeManager(
    FactorCodeStore store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<AccountUser> passwordHasher,
    IEnumerable<IUserValidator<AccountUser>> userValidators,
    IEnumerable<IPasswordValidator<AccountUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<AccountUser>> logger)
    : UserManager<AccountUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    /// <summary>The digits of a code (ADR-ARCH-048 decision 1).</summary>
    public const int Digits = 12;

    private readonly HashSet<string> _drawn = new(StringComparer.Ordinal);

    /// <inheritdoc />
    /// <remarks>
    /// Generates through Identity's own method, and forgets the codes drawn once it returns, so that the manager
    /// keeps none for the rest of its scope.
    /// </remarks>
    public override async Task<IEnumerable<string>?> GenerateNewTwoFactorRecoveryCodesAsync(AccountUser user, int number)
    {
        _drawn.Clear();
        try
        {
            return await base.GenerateNewTwoFactorRecoveryCodesAsync(user, number).ConfigureAwait(false);
        }
        finally
        {
            _drawn.Clear();
        }
    }

    /// <summary>A code of 12 decimal digits not drawn yet in this generation.</summary>
    protected override string CreateTwoFactorRecoveryCode()
    {
        string code;
        do
        {
            code = Draw();
        }
        while (!_drawn.Add(code));

        return code;
    }

    /// <summary>12 decimal digits, each from <see cref="RandomNumberGenerator.GetInt32(int)"/>.</summary>
    protected virtual string Draw() =>
        string.Create(Digits, 0, static (digits, _) =>
        {
            for (var i = 0; i < digits.Length; i++)
                digits[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));
        });
}
