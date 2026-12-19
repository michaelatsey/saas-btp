using System.Net;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The units of work of a signed-in code request, <c>POST /api/v1/me/codes</c> (TSK-3; contract.md §3.2, "Ask
/// for a code for a contact"; #276): each member owns one unit of work, in a DI scope of its own.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CheckAsync"/> runs before Siteverify, only for a request that carries a token: (b) the contact's
/// challenge, (e) the caller's account <c>for share</c> and its contacts, (g) the caller's session
/// <c>for share</c> (ADR-ARCH-057 decision 5: "a signed-in code request locks (b) before it reads the
/// account"), and it is always rolled back. It writes nothing. For the code request, it answers the 409 of a
/// pending recovery of the account (BP002-R12, #281), and otherwise decides only whether Siteverify is called, for a
/// contact the account does not hold (the maintainer's direction of 2026-12-14 at 19:50 on #276). The sign-in pages'
/// creation flow reads it too, before it adds the second contact, to end when the session has ended or the account
/// already holds the contact (#319).
/// </para>
/// <para>
/// <see cref="RecordAsync"/> is the operation's one unit of work, which takes every decision of the request
/// under its locks and is the only authority: (b) the token's row when Siteverify passed one, then the
/// contact's challenge; (e) the caller's account <c>for share</c> and its contacts; (g) the session
/// <c>for share</c> (ADR-ARCH-057 decisions 4 and 5). An ended session, then a pending recovery of the account, read
/// under its row (BP002-R12, #281), then a contact the account does not
/// hold without an accepted token, are refused rolled back, nothing written and no permit taken; otherwise the
/// token of a contact not held is accepted in this unit of work, a held contact's token is not read (its row
/// created here deleted), and the per-IP permit is taken. From the permit on every path commits: a refusal of
/// the permit, the contact's limits or the ceiling, (h) last, as at sign-in, or the code recorded and counted.
/// A refusal that commits deletes the challenge row its own (b) created with nothing in it, before (h) when
/// the refusal is known before it, and as the only statement after (h) for the ceiling's, on that row held
/// since (b): between the (h) lock and the end only rows already held are touched. An exception after the
/// permit rolls the whole recording back, the token's acceptance with it (unlike the sign-in's, committed on
/// its own, F6 of #270): nothing was recorded or sent, so the token can only buy one more permit, which the
/// per-IP limit still counts.
/// </para>
/// <para>
/// It reads no account but the caller's (contract.md §4): every answer is the same for a contact no account
/// holds and for another account's contact.
/// </para>
/// </remarks>
internal interface ISignedInCodeStore
{
    /// <summary>Whether the caller's account holds <paramref name="contact"/>, in a unit of work always rolled back.</summary>
    /// <param name="person">The caller.</param>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>
    /// What the check read. For the code request, <see cref="ContactCheck.RecoveryPending"/> is answered 409 and any
    /// other value decides only whether Siteverify is called; the creation flow ends on
    /// <see cref="ContactCheck.SessionEnded"/> and on <see cref="ContactCheck.Held"/> (#319).
    /// </returns>
    Task<ContactCheck> CheckAsync(SignedInPerson person, Contact contact, CancellationToken cancellationToken = default);

    /// <summary>The recording of a code for <paramref name="contact"/>, the request's one unit of work.</summary>
    /// <param name="person">The caller.</param>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="passedToken">The token Siteverify passed for this request, or null when none did or none was asked.</param>
    /// <param name="client">The client's address, for the per-IP permit.</param>
    /// <param name="newContactOnly">
    /// Whether only a contact the account does not hold is accepted, as for the sign-in pages' creation flow (#319,
    /// ADR-ARCH-073): a contact the account holds when the recording reads it is then refused as a failed check,
    /// rolled back, before any permit.
    /// </param>
    /// <param name="cancellationToken">The host's stop, not the request's.</param>
    /// <returns>What the recording came to, committed, or null when the caller's session has ended: nothing written.</returns>
    Task<SignedInRecording?> RecordAsync(
        SignedInPerson person, Contact contact, string? passedToken, IPAddress? client, bool newContactOnly,
        CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="ISignedInCodeStore.CheckAsync"/> read.</summary>
internal enum ContactCheck
{
    /// <summary>The caller's session has ended, or its account no longer exists.</summary>
    SessionEnded = 0,

    /// <summary>The caller's account holds the contact.</summary>
    Held = 1,

    /// <summary>The caller's account does not hold the contact.</summary>
    NotHeld = 2,

    /// <summary>A recovery of the caller's account is pending, whether or not it holds the contact (BP002-R12).</summary>
    RecoveryPending = 3,
}

/// <summary>What <see cref="ISignedInCodeStore.RecordAsync"/> comes to.</summary>
internal abstract record SignedInRecording
{
    private SignedInRecording()
    {
    }

    /// <summary>403: a contact the account does not hold, without a token accepted now; nothing written.</summary>
    internal sealed record CheckFailed : SignedInRecording
    {
        public static readonly CheckFailed Instance = new();

        private CheckFailed()
        {
        }
    }

    /// <summary>409: a recovery of the caller's account is pending (BP002-R12); nothing written.</summary>
    internal sealed record RecoveryPending : SignedInRecording
    {
        public static readonly RecoveryPending Instance = new();

        private RecoveryPending()
        {
        }
    }

    /// <summary>429: the per-IP limit, the contact's limits or the ceiling refuse; nothing recorded or sent.</summary>
    /// <param name="RetryAt">The latest end of the limits that refuse.</param>
    internal sealed record Refused(DateTimeOffset RetryAt) : SignedInRecording;

    /// <summary>The code is recorded and counted, to be sent.</summary>
    /// <param name="Recording">The recorded code and its hash.</param>
    internal sealed record Recorded(CodeRecording.Recorded Recording) : SignedInRecording;
}
