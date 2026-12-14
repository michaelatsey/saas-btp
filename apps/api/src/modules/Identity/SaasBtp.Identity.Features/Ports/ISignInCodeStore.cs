using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The units of work of a sign-in code request (#395; contract.md §3.1, §5): each member owns one unit of
/// work, in a DI scope of its own, and commits it before it returns, so that the endpoint's handler opens
/// none itself. A port of the Features project, since the handler cannot reach the Adapters that
/// implement it (ADR-ARCH-034 decision 1).
/// </summary>
/// <remarks>
/// <para>
/// Each unit of work takes its locks in the order of ADR-ARCH-057 decision 5: the accepted Turnstile
/// token's row alone (b); or the contact's code challenge (b), then the day's count (h), last. On every
/// path the (h) statement, when there is one, is the last statement of the transaction, and between the
/// (h) lock and it the unit of work awaits only statements on rows it already holds.
/// </para>
/// <para>
/// None of them reads an account (BP002-R2): each answer is the same whether or not an account holds the
/// contact. A member that throws has rolled its unit of work back.
/// </para>
/// </remarks>
internal interface ISignInCodeStore
{
    /// <summary>Accepts <paramref name="token"/> once, in a unit of work of its own, committed (F6 of #270).</summary>
    /// <param name="token">A token Siteverify passed.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Whether this unit of work accepted it, or it was accepted before.</returns>
    Task<TokenAcceptance> AcceptTokenAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a new code for <paramref name="contact"/> and counts it on its route's daily ceiling, unless
    /// the contact's limits or the ceiling refuse it; the code's sending time is the instant read once the
    /// day's count is held (ADR-ARCH-055 decision 5).
    /// </summary>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="cancellationToken">The host's cancellation, not the request's.</param>
    /// <returns>The recorded code, or the refusal with when to try again.</returns>
    /// <exception cref="InvalidOperationException">
    /// The clock stepped back once the day's count was held, across midnight or within the day, or two
    /// drawn codes repeated a held one: nothing was recorded or counted.
    /// </exception>
    Task<CodeRecording> RecordAsync(Contact contact, CancellationToken cancellationToken = default);

    /// <summary>
    /// When the contact's limits and the ceiling, considered together, would accept a request for
    /// <paramref name="contact"/>, counting and recording nothing: the latest of their ends, or null when
    /// neither refuses. Marks a ceiling threshold newly reached.
    /// </summary>
    /// <param name="contact">The contact.</param>
    /// <param name="cancellationToken">The host's cancellation.</param>
    /// <returns>The latest end of the limits that refuse, or null.</returns>
    Task<DateTimeOffset?> RefusalAsync(Contact contact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Withdraws the code whose hash is <paramref name="codeHash"/>, which the provider definitely refused
    /// (<see cref="CodeChallenge.Withdraw"/>); the day's count stays taken.
    /// </summary>
    /// <param name="contact">The contact the code was recorded for.</param>
    /// <param name="codeHash">The hash <see cref="RecordAsync"/> recorded.</param>
    /// <param name="cancellationToken">The host's cancellation.</param>
    /// <returns>A task that completes once committed.</returns>
    Task WithdrawAsync(Contact contact, string codeHash, CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="ISignInCodeStore.RecordAsync"/> comes to.</summary>
internal abstract record CodeRecording
{
    private CodeRecording()
    {
    }

    /// <summary>The code is recorded and counted, to be sent.</summary>
    /// <param name="Code">The code; it prints as a placeholder.</param>
    /// <param name="Hash">Its stored hash, which a withdrawal names.</param>
    /// <param name="SentAt">
    /// Its sending instant, the live code's as the challenge records it (whole microseconds): the sign-in
    /// pages bind their flow to this one issuance (#318).
    /// </param>
    internal sealed record Recorded(SignInCode Code, string Hash, DateTimeOffset SentAt) : CodeRecording;

    /// <summary>The contact's limits refuse it: nothing recorded or counted.</summary>
    /// <param name="RetryAt">The latest end of the contact's limits and, when reached, the ceiling.</param>
    internal sealed record ContactRefused(DateTimeOffset RetryAt) : CodeRecording;

    /// <summary>The ceiling refuses it: nothing recorded or counted; its thresholds marked.</summary>
    /// <param name="RetryAt">The midnight UTC that ends the held day.</param>
    internal sealed record CeilingReached(DateTimeOffset RetryAt) : CodeRecording;
}
