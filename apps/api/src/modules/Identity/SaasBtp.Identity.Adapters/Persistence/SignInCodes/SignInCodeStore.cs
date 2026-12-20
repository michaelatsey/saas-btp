using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Adapters.Persistence.SignInCodes;

/// <summary>
/// The units of work of a sign-in code request (#395) on the module's context: each member opens a DI
/// scope of its own from the root, with its own context and an empty change tracker, and runs one
/// <see cref="ITransactionalUnitOfWork"/> on it, which commits before the member returns.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="RecordAsync"/>, in this order: the contact's challenge held (b); the clock read
/// (<see cref="DailyCeilingStore.Now"/>, to the microsecond, as the held count's instant is);
/// <see cref="IssueCodeHandler.Prepare"/> at that instant, which changes nothing. A contact refusal then
/// holds and marks the ceiling, last. Otherwise the day's count is held (h), and its instant, read once
/// it is held, becomes the code's sending time: at the ceiling, the thresholds are marked, last, and
/// nothing of the challenge is written; under it, the code is recorded, the challenge flushed on its row
/// already held, then counted, last. The (h) statement, when there is one, is the last statement before
/// the commit, and the challenge's row is the only one written after the (h) lock, held since the start.
/// </para>
/// <para>
/// A challenge created by the hold, with no code, is committed with the transaction even when the request
/// is refused (<see cref="ICodeChallengeRepository"/>): it answers every rule as no row would.
/// </para>
/// </remarks>
internal sealed class SignInCodeStore(IServiceScopeFactory scopes) : ISignInCodeStore
{
    /// <inheritdoc />
    public Task<TokenAcceptance> AcceptTokenAsync(string token, CancellationToken cancellationToken = default) =>
        InUnitOfWorkAsync(
            static (services, token, cancellationToken) =>
                services.GetRequiredService<ITurnstileTokenStore>().TryAcceptAsync(token, cancellationToken),
            token,
            cancellationToken);

    /// <inheritdoc />
    public Task<CodeRecording> RecordAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return InUnitOfWorkAsync(
            static (services, contact, cancellationToken) => RecordInAsync(services, contact, null, cancellationToken),
            contact,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<DateTimeOffset?> RefusalAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return InUnitOfWorkAsync(
            static async (services, contact, cancellationToken) =>
            {
                var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(contact, cancellationToken).ConfigureAwait(false);
                var refusal = challenge.RefusalAt(DailyCeilingStore.Now(services.GetRequiredService<TimeProvider>()));
                var ceiling = await services.GetRequiredService<IDailyCeilingStore>().ReachedUntilAsync(contact.Kind, cancellationToken).ConfigureAwait(false);
                return refusal is null && ceiling is null ? (DateTimeOffset?)null : RetryAfter.Latest(refusal?.RetryAt, ceiling);
            },
            contact,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task WithdrawAsync(Contact contact, string codeHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentException.ThrowIfNullOrEmpty(codeHash);
        return InUnitOfWorkAsync(
            static async (services, state, cancellationToken) =>
            {
                var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(state.contact, cancellationToken).ConfigureAwait(false);
                challenge.Withdraw(state.codeHash);
                await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            },
            (contact, codeHash),
            cancellationToken);
    }

    /// <summary>
    /// The recording of a code on the caller's unit of work, the contact's challenge held (b) first. The
    /// signed-in code request (#276) runs it in its own recording, after the account and the session:
    /// <paramref name="onRefusal"/> runs on a refusal before the commit, before (h) for a contact refusal
    /// and as the only statement after (h) for the ceiling's, on the challenge's row already held.
    /// <paramref name="withCode"/>, given the code's sending instant, adds to the change tracker what commits with the code
    /// (the assisted request, #286): (h) is held, so it awaits nothing, and what it adds must insert without waiting on a lock.
    /// </summary>
    internal static async Task<CodeRecording> RecordInAsync(
        IServiceProvider services,
        Contact contact,
        Func<CodeChallenge, CancellationToken, Task>? onRefusal,
        CancellationToken cancellationToken,
        Action<DateTimeOffset>? withCode = null)
    {
        var ceiling = services.GetRequiredService<IDailyCeilingStore>();
        var challenge = await services.GetRequiredService<ICodeChallengeRepository>().HoldAsync(contact, cancellationToken).ConfigureAwait(false);
        var at = DailyCeilingStore.Now(services.GetRequiredService<TimeProvider>());

        switch (services.GetRequiredService<IssueCodeHandler>().Prepare(challenge, at))
        {
            case CodePreparation.Refused refused:
                if (onRefusal is not null)
                    await onRefusal(challenge, cancellationToken).ConfigureAwait(false);
                var reached = await ceiling.ReachedUntilAsync(contact.Kind, cancellationToken).ConfigureAwait(false);
                return new CodeRecording.ContactRefused(RetryAfter.Latest(RetryAtOf(refused.Outcome), reached));

            case CodePreparation.Prepared prepared:
                var held = await ceiling.HoldAsync(contact.Kind, cancellationToken).ConfigureAwait(false);
                if (held.Reached)
                {
                    await ceiling.MarkHeldAsync(held, cancellationToken).ConfigureAwait(false);
                    if (onRefusal is not null)
                        await onRefusal(challenge, cancellationToken).ConfigureAwait(false);
                    return new CodeRecording.CeilingReached(held.ResetsAt);
                }

                var sent = IssueCodeHandler.Record(challenge, prepared, at, held.At);
                withCode?.Invoke(challenge.Live!.SentAt);
                await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(cancellationToken).ConfigureAwait(false);
                await ceiling.CountHeldAsync(held, cancellationToken).ConfigureAwait(false);
                return new CodeRecording.Recorded(sent.Code, prepared.Hash, challenge.Live!.SentAt);

            default:
                throw new InvalidOperationException("A code request came to a preparation the store does not answer.");
        }
    }

    internal static DateTimeOffset RetryAtOf(IssueCodeOutcome outcome) => outcome switch
    {
        IssueCodeOutcome.Interval interval => interval.RetryAt,
        IssueCodeOutcome.HourlyLimit hourly => hourly.RetryAt,
        IssueCodeOutcome.Locked locked => locked.RetryAt,
        _ => throw new InvalidOperationException($"A code refusal the store does not answer: {outcome.GetType().Name}."),
    };

    /// <summary>Runs <paramref name="operation"/> in one unit of work of a DI scope of its own, and commits it.</summary>
    private async Task<TResult> InUnitOfWorkAsync<TState, TResult>(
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
}
