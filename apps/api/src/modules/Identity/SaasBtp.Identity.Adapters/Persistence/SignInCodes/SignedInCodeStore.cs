using System.Net;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Adapters.Persistence.SignInCodes;

/// <summary>
/// The units of work of a signed-in code request (#276) on the module's context, as
/// <see cref="ISignedInCodeStore"/> states them: each opens a DI scope of its own from the root, with its own
/// context, and runs one <see cref="ITransactionalUnitOfWork"/> on it. The recording of the code itself is
/// <see cref="SignInCodeStore"/>'s, run inside this one's recording.
/// </summary>
/// <remarks>
/// A unit of work is rolled back by an exception: the check always, the recording on an ended session and on
/// a refused check, so that neither writes anything nor takes a permit.
/// </remarks>
internal sealed class SignedInCodeStore(IServiceScopeFactory scopes) : ISignedInCodeStore
{
    /// <inheritdoc />
    public async Task<ContactCheck> CheckAsync(SignedInPerson person, Contact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(contact);

        try
        {
            await InUnitOfWorkAsync<bool, (SignedInPerson Person, Contact Contact)>(
                static async (services, state, cancellationToken) =>
                {
                    var (person, contact) = state;
                    await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(contact, cancellationToken).ConfigureAwait(false);
                    var held = await HeldAsync(services, person, contact, cancellationToken).ConfigureAwait(false);
                    var check = held is null ? ContactCheck.SessionEnded
                        : await RecoveryIsPendingAsync(services, person, cancellationToken).ConfigureAwait(false) ? ContactCheck.RecoveryPending
                        : held.Value ? ContactCheck.Held : ContactCheck.NotHeld;

                    // Always rolled back: the check writes nothing, the row its (b) may have created included.
                    throw new Answered(check);
                },
                (person, contact),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Answered answered)
        {
            return answered.Value is ContactCheck check ? check : throw new InvalidOperationException("The check came to no answer.");
        }

        throw new InvalidOperationException("The check came to no answer.");
    }

    /// <inheritdoc />
    public async Task<SignedInRecording?> RecordAsync(
        SignedInPerson person, Contact contact, string? passedToken, IPAddress? client, bool newContactOnly,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(contact);

        try
        {
            return await InUnitOfWorkAsync(
                static (services, state, cancellationToken) => RecordInAsync(
                    services, state.person, state.contact, state.passedToken, state.client, state.newContactOnly, cancellationToken),
                (person, contact, passedToken, client, newContactOnly),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Answered answered)
        {
            return (SignedInRecording?)answered.Value;
        }
    }

    private static async Task<SignedInRecording> RecordInAsync(
        IServiceProvider services, SignedInPerson person, Contact contact, string? passedToken, IPAddress? client, bool newContactOnly,
        CancellationToken cancellationToken)
    {
        // (b): the token's row first, then the contact's challenge.
        var tokens = services.GetRequiredService<ITurnstileTokenStore>();
        var acceptable = passedToken is not null && await tokens.HoldAsync(passedToken, cancellationToken).ConfigureAwait(false);
        var challenges = services.GetRequiredService<ICodeChallengeRepository>();
        var challenge = await challenges.HoldAsync(contact, cancellationToken).ConfigureAwait(false);

        // (e), then (g): an ended session outranks every other answer, rolled back.
        var held = await HeldAsync(services, person, contact, cancellationToken).ConfigureAwait(false)
            ?? throw new Answered(null);

        // Read under the account's row (BP002-R12, #281): a recovery's request holds that row, so one committed before
        // is seen, and one that waits for it sees this code request's end. Nothing is written, no permit taken.
        if (await RecoveryIsPendingAsync(services, person, cancellationToken).ConfigureAwait(false))
            throw new Answered(SignedInRecording.RecoveryPending.Instance);

        // A creation flow's request proves a new contact only: one the account came to hold since its check is
        // refused as that check would have refused it, before the permit (#319, ADR-ARCH-073).
        if (held && newContactOnly)
            throw new Answered(SignedInRecording.CheckFailed.Instance);

        if (!held)
        {
            if (!acceptable)
                throw new Answered(SignedInRecording.CheckFailed.Instance);
            await tokens.AcceptHeldAsync(passedToken!, cancellationToken).ConfigureAwait(false);
        }
        else if (passedToken is not null)
        {
            // A held contact's token is not read: the row this unit of work created for it goes.
            await tokens.ForgetHeldAsync(passedToken, cancellationToken).ConfigureAwait(false);
        }

        // The permit, in memory, once the held contact or the accepted token is established: from here every
        // path commits, the token's acceptance with it.
        var at = DailyCeilingStore.Now(services.GetRequiredService<TimeProvider>());
        if (services.GetRequiredService<IClientAddressLimit>().TryAcquire(client) is AddressPermit.Refused permit)
        {
            var refusal = challenge.RefusalAt(at);
            await challenges.ForgetCreatedAsync(challenge, cancellationToken).ConfigureAwait(false);
            var ceiling = await services.GetRequiredService<IDailyCeilingStore>().ReachedUntilAsync(contact.Kind, cancellationToken).ConfigureAwait(false);
            return new SignedInRecording.Refused(RetryAfter.Latest(permit.RetryAt, refusal?.RetryAt, ceiling));
        }

        var recording = await SignInCodeStore.RecordInAsync(
            services,
            contact,
            async (refused, cancellationToken) => await challenges.ForgetCreatedAsync(refused, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return recording switch
        {
            CodeRecording.Recorded recorded => new SignedInRecording.Recorded(recorded),
            CodeRecording.ContactRefused refused => new SignedInRecording.Refused(refused.RetryAt),
            CodeRecording.CeilingReached reached => new SignedInRecording.Refused(reached.RetryAt),
            _ => throw new InvalidOperationException("A signed-in code request came to a recording the store does not answer."),
        };
    }

    /// <summary>
    /// (e) on the caller's account <c>for share</c> and its contacts read, then (g) on the session: whether the
    /// account holds the contact, or null when the session has ended or the account no longer exists.
    /// </summary>
    private static async Task<bool?> HeldAsync(IServiceProvider services, SignedInPerson person, Contact contact, CancellationToken cancellationToken)
    {
        var accounts = services.GetRequiredService<IAccountRepository>();
        if (!await accounts.HoldAsync(person.Account, cancellationToken).ConfigureAwait(false))
            return null;

        var account = await accounts.FindAsync(person.Account, cancellationToken).ConfigureAwait(false);
        if (account is null || !await services.GetRequiredService<ISessionStore>().HoldAsync(person, cancellationToken).ConfigureAwait(false))
            return null;

        return account.Contacts.Any(
            existing => string.Equals(existing.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));
    }

    /// <summary>Whether a recovery of the caller's account is pending, the account's row held.</summary>
    private static async Task<bool> RecoveryIsPendingAsync(IServiceProvider services, SignedInPerson person, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IRecoveryRepository>().PendingAsync(person.Account, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Runs <paramref name="operation"/> in one unit of work of a DI scope of its own, and commits it.</summary>
    private async Task<TResult> InUnitOfWorkAsync<TResult, TState>(
        Func<IServiceProvider, TState, CancellationToken, Task<TResult>> operation, TState state, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            return await services.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                static (run, cancellationToken) => run.operation(run.services, run.state, cancellationToken),
                (operation, services, state),
                cancellationToken).ConfigureAwait(false);
        }
    }

#pragma warning disable CA1032, CA1064 // Never leaves this class: it rolls the unit of work back with its answer.
    private sealed class Answered(object? value) : Exception
    {
        public object? Value { get; } = value;
    }
#pragma warning restore CA1032, CA1064
}
