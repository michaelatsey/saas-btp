using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.Ports;

using SaasBtp.Identity.Adapters.OperatorConsole;

namespace SaasBtp.Identity.Adapters.Persistence.Operators;

/// <summary>
/// The enrolment of an operator's passkey with the maintainer's single-use secret (ADR-ARCH-074 decision 5),
/// each step in one unit of work of the request's scope. Attestation is not validated (ADR-ARCH-050,
/// Consequences): Identity's handler verifies the ceremony, the origin, the challenge and the public key.
/// </summary>
/// <remarks>
/// The enrolment reads the secret's account, takes its row <c>for update</c> (ADR-ARCH-057 decision 5 (e)),
/// reads the secret again under that lock, then stores the passkey and removes the secret: of two enrolments
/// with one secret, the second waits for the first and finds no secret.
/// </remarks>
internal sealed class OperatorEnrolmentStore(
    SignInManager<AccountUser> signIn,
    IdentityStoreDbContext context,
    ITransactionalUnitOfWork unitOfWork,
    TimeProvider clock) : IOperatorEnrolmentStore
{
    public Task<string?> CreationOptionsAsync(string secret, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            static async (run, cancellationToken) =>
            {
                if (await OperatorAccounts.EnrolmentAccountAsync(run.context, run.secret, run.clock, cancellationToken).ConfigureAwait(false) is not { } account
                    || await run.signIn.UserManager.FindByIdAsync(account.ToString("D")).ConfigureAwait(false) is not { } user)
                    return null;

                var name = (await run.signIn.UserManager.GetClaimsAsync(user).ConfigureAwait(false))
                    .FirstOrDefault(claim => claim.Type == ConsoleNames.DisplayNameClaim)?.Value ?? user.UserName!;
                return await run.signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
                {
                    Id = user.Id.ToString("D"),
                    Name = name,
                    DisplayName = name,
                }).ConfigureAwait(false);
            },
            (signIn, context, clock, secret),
            cancellationToken);

    public Task<bool> EnrolAsync(string secret, string credentialJson, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            static async (run, cancellationToken) =>
            {
                if (await OperatorAccounts.EnrolmentAccountAsync(run.context, run.secret, run.clock, cancellationToken).ConfigureAwait(false) is not { } account
                    || !await OperatorAccounts.HoldAsync(run.context, account, cancellationToken).ConfigureAwait(false)
                    || await OperatorAccounts.EnrolmentAccountAsync(run.context, run.secret, run.clock, cancellationToken).ConfigureAwait(false) != account)
                    return false;

                var attestation = await run.signIn.PerformPasskeyAttestationAsync(run.credentialJson).ConfigureAwait(false);
                if (!attestation.Succeeded || attestation.UserEntity.Id != account.ToString("D"))
                    return false;

                var users = run.signIn.UserManager;
                if (await users.FindByIdAsync(account.ToString("D")).ConfigureAwait(false) is not { } user
                    || !await ConsoleSignInManager.IsOperatorAsync(users, user).ConfigureAwait(false))
                    return false;

                OperatorAccounts.Touch(user, run.clock, user.Id);
                if (!(await users.AddOrUpdatePasskeyAsync(user, attestation.Passkey).ConfigureAwait(false)).Succeeded)
                    return false;

                // The passkey is stored: a secret left behind would enrol another one, so a failure here rolls both back.
                if (!(await users.RemoveAuthenticationTokenAsync(user, OperatorAccounts.TokenProvider, OperatorAccounts.TokenName).ConfigureAwait(false)).Succeeded)
                    throw new InvalidOperationException("The enrolment secret could not be removed.");
                return true;
            },
            (signIn, context, clock, secret, credentialJson),
            cancellationToken);
}
