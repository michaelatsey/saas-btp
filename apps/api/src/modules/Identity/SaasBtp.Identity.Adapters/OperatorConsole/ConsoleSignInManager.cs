using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Features.OperatorConsole;

namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// ASP.NET Core Identity's sign-in manager, for the operator console only (ADR-ARCH-050 decision 2,
/// ADR-ARCH-074 decision 3): it signs in to the console's scheme, and only an account that holds the operator
/// role may sign in, so that a person's account never does, whatever passkey it might hold.
/// </summary>
internal sealed class ConsoleSignInManager : SignInManager<AccountUser>
{
    public ConsoleSignInManager(
        UserManager<AccountUser> userManager,
        IHttpContextAccessor contextAccessor,
        IUserClaimsPrincipalFactory<AccountUser> claimsFactory,
        IOptions<IdentityOptions> optionsAccessor,
        ILogger<SignInManager<AccountUser>> logger,
        IAuthenticationSchemeProvider schemes,
        IUserConfirmation<AccountUser> confirmation)
        : base(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation) =>
        AuthenticationScheme = ConsoleNames.Scheme;

    /// <summary>
    /// Identity's own check (the confirmations its options require), the account not locked out, and the
    /// operator role. Identity checks the lockout in <c>PreSignInCheck</c>, which the console's sign-in does not
    /// run, since it verifies the assertion itself under the account's lock: the check is made here.
    /// </summary>
    public override async Task<bool> CanSignInAsync(AccountUser user) =>
        await base.CanSignInAsync(user).ConfigureAwait(false)
        && !await UserManager.IsLockedOutAsync(user).ConfigureAwait(false)
        && await IsOperatorAsync(UserManager, user).ConfigureAwait(false);

    /// <summary>Whether the account holds the operator role, read from its claims.</summary>
    internal static async Task<bool> IsOperatorAsync(UserManager<AccountUser> users, AccountUser user) =>
        (await users.GetClaimsAsync(user).ConfigureAwait(false))
            .Any(claim => claim is { Type: ConsoleNames.RoleClaim, Value: ConsoleNames.OperatorRole });
}
