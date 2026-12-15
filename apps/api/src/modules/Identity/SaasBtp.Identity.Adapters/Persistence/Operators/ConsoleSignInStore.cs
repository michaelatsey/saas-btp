using System.Text;
using System.Text.Json;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Features.Ports;

using SaasBtp.Identity.Adapters.OperatorConsole;

namespace SaasBtp.Identity.Adapters.Persistence.Operators;

/// <summary>
/// The console's passkey sign-in through Identity's sign-in manager (ADR-ARCH-050 decision 2, ADR-ARCH-074
/// decisions 2 and 3), in one unit of work of the request's scope.
/// </summary>
/// <remarks>
/// <para>
/// The sign-in first reads, without a lock, whether the account the assertion's user handle names holds the
/// operator role, and refuses it otherwise: an anonymous request naming a person's account takes no lock on its
/// row. It then takes the operator's account row <c>for update</c> (ADR-ARCH-057 decision 5 (e)), then verifies
/// the assertion, reading the passkey under that lock, then
/// records the ceremony's challenge as used (<see cref="ConsoleChallenges"/>), then writes the passkey's new sign
/// count and the account's audit, then signs the operator in: two sign-ins with one account's passkey are
/// serialized, so that a replayed sign count is refused, and a ceremony presented again is refused whatever the
/// authenticator's counter. An assertion without a
/// user handle that names an account is refused before any lock, as Identity's handler refuses it.
/// </para>
/// <para>
/// The cookie is set in the unit of work, since the principal reads the account's claims: when the commit
/// fails, the endpoint clears the response, so that no cookie of a sign-in that did not commit is sent.
/// </para>
/// </remarks>
internal sealed class ConsoleSignInStore(
    SignInManager<AccountUser> signIn,
    IdentityStoreDbContext context,
    ITransactionalUnitOfWork unitOfWork,
    ConsoleChallenges challenges,
    TimeProvider clock) : IConsoleSignInStore
{
    public Task<string> RequestOptionsAsync(CancellationToken cancellationToken) =>
        // A discoverable sign-in: no account is named before the passkey answers.
        signIn.MakePasskeyRequestOptionsAsync(null);

    public async Task<bool> SignInAsync(string credentialJson, CancellationToken cancellationToken)
    {
        if (UserHandleOf(credentialJson) is not { } account)
            return false;

        return await unitOfWork.ExecuteAsync(
            static async (run, cancellationToken) =>
            {
                if (!await OperatorAccounts.IsOperatorAsync(run.context, run.account, cancellationToken).ConfigureAwait(false)
                    || !await OperatorAccounts.HoldAsync(run.context, run.account, cancellationToken).ConfigureAwait(false))
                    return false;

                var assertion = await run.signIn.PerformPasskeyAssertionAsync(run.credentialJson).ConfigureAwait(false);
                if (!assertion.Succeeded || assertion.User.Id != run.account)
                    return false;

                var user = assertion.User;
                if (!await run.signIn.CanSignInAsync(user).ConfigureAwait(false))
                    return false;

                // The ceremony signs in once, whatever the authenticator's counter: its challenge, which the
                // handler has just verified against the ceremony's state, is recorded as used.
                if (ChallengeOf(run.credentialJson) is not { } challenge || !run.challenges.TryUse(challenge))
                    return false;

                OperatorAccounts.Touch(user, run.clock, user.Id);
                if (!(await run.signIn.UserManager.AddOrUpdatePasskeyAsync(user, assertion.Passkey).ConfigureAwait(false)).Succeeded)
                    return false;

                // A new session under a new key, ending any the browser still presents (ConsoleTicketStore).
                ConsoleTicketStore.MarkSignIn(run.signIn.Context);
                await run.signIn.SignInAsync(user, isPersistent: false, authenticationMethod: "passkey").ConfigureAwait(false);
                return true;
            },
            (signIn, context, clock, challenges, account, credentialJson),
            cancellationToken).ConfigureAwait(false);
    }

    public Task SignOutAsync() => signIn.SignOutAsync();

    /// <summary>The challenge of the assertion's client data (<c>response.clientDataJSON</c>, base64url), as it names it.</summary>
    internal static string? ChallengeOf(string credentialJson)
    {
        try
        {
            using var document = JsonDocument.Parse(credentialJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("response", out var response)
                && response.ValueKind == JsonValueKind.Object
                && response.TryGetProperty("clientDataJSON", out var encoded)
                && encoded.ValueKind == JsonValueKind.String)
            {
                using var clientData = JsonDocument.Parse(WebEncoders.Base64UrlDecode(encoded.GetString()!));
                if (clientData.RootElement.ValueKind == JsonValueKind.Object
                    && clientData.RootElement.TryGetProperty("challenge", out var challenge)
                    && challenge.ValueKind == JsonValueKind.String
                    && challenge.GetString() is { Length: > 0 } value)
                    return value;
            }
        }
        catch (Exception failure) when (failure is JsonException or FormatException)
        {
        }

        return null;
    }

    /// <summary>The account the assertion's <c>response.userHandle</c> names: the UTF-8 of its identifier, base64url.</summary>
    internal static Guid? UserHandleOf(string credentialJson)
    {
        try
        {
            using var document = JsonDocument.Parse(credentialJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("response", out var response)
                && response.ValueKind == JsonValueKind.Object
                && response.TryGetProperty("userHandle", out var handle)
                && handle.ValueKind == JsonValueKind.String
                && handle.GetString() is { Length: > 0 and <= 128 } encoded
                && Guid.TryParseExact(Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded)), "D", out var account))
                return account;
        }
        catch (Exception failure) when (failure is JsonException or FormatException)
        {
        }

        return null;
    }
}
