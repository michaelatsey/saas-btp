using System.Globalization;
using System.Text;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Factor;

/// <summary>
/// A code for every contact of the account, as registering, replacing and removing the stronger factor take them
/// (contract.md §3.2, codes in a body; BP002-R7; ADR-ARCH-048 decision 4; #278, #280): the pairs of a body read,
/// held, verified and, once the operation succeeds, used. One instance serves one request.
/// </summary>
/// <remarks>
/// <para>
/// A body carries at most <see cref="Maximum"/> pairs (ADR-ARCH-078; #469): above it, it is answered 422 for its
/// <c>codes</c> field (<see cref="TooMany"/>), whatever its pairs are, with none read, held or verified and no try
/// reserved. The maximum bounds a request, not the contacts an account holds.
/// </para>
/// <para>
/// The pairs are then read, up to the first malformed one: a missing pair, an unreadable contact, a malformed code
/// or a contact given twice is a malformed field, answered 422 for its position. The first fault in the body is the
/// one answered, whatever makes it faulty: a malformed first pair is answered with nothing held or counted
/// (<see cref="MalformedFirst"/>), since holding creates the row of a contact that never asked for a code; a
/// malformed pair after others is answered only once their codes are verified, and only the pairs before it are
/// held.
/// </para>
/// <para>
/// Then, before the account's row (ADR-ARCH-057 decision 5): the code challenge (b) of every pair read, in ascending
/// byte-wise order of the normalized value, as the challenges' repository requires; the codes verified in the order
/// of the body, stopping at the first that is not correct, its failure counted, the pairs before it not used and
/// those after it not verified (<see cref="HoldAndVerifyAsync"/>). The fault is built from the challenges alone,
/// before any account but the caller's is read, so it is the same whether another account holds the contact or none
/// does (contract.md §4).
/// </para>
/// <para>
/// With a fault, the challenge rows this request created and left empty, those of the contacts after the faulty pair
/// that never asked for a code, are deleted (contract.md §3.2, "A refusal writes nothing of the operation";
/// ADR-ARCH-078): only the row a wrong code was counted on stays. Without a fault every pair had a live code, so no
/// row was created.
/// </para>
/// <para>
/// Above the limit on code tries per client address, no challenge is held and no code is verified: the fault is the
/// lock's, with the address's time, the same whatever the pairs (ADR-ARCH-076 decision 3). With no pair read there
/// is nothing to verify, and no try is reserved.
/// </para>
/// </remarks>
internal sealed class EveryContactCodes(ContactReader contacts, ICodeChallengeRepository challenges, CodeTries verifier)
{
    /// <summary>The most pairs a body carries (ADR-ARCH-078).</summary>
    public const int Maximum = 10;

    /// <summary>The one message of the 422 for <c>codes</c> above <see cref="Maximum"/> (contract.md §3.2).</summary>
    public static readonly string TooManyMessage = string.Create(CultureInfo.InvariantCulture, $"At most {Maximum} codes are accepted.");

    private List<Pair> _pairs = [];
    private int? _malformed;

    /// <summary>Whether the body has more than <see cref="Maximum"/> pairs: answered 422 for <c>codes</c>, no pair read and nothing held.</summary>
    public bool TooMany { get; private set; }

    /// <summary>Whether the body's first pair is malformed: answered 422 for <c>codes[0]</c>, nothing held.</summary>
    public bool MalformedFirst => _malformed == 0;

    /// <summary>The first fault in the body once verified, or null when every code read is correct and no pair is malformed.</summary>
    public CodesFault? Fault { get; private set; }

    /// <summary>Reads <paramref name="codes"/>, up to the first malformed pair; none when they are <see cref="TooMany"/>.</summary>
    /// <param name="codes">The pairs as received.</param>
    public void Read(IReadOnlyList<ReceivedContactCode?> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);

        TooMany = codes.Count > Maximum;
        if (TooMany)
            return;

        var pairs = new List<Pair>();
        var given = new HashSet<string>(StringComparer.Ordinal);
        int? malformed = null;
        for (var index = 0; index < codes.Count; index++)
        {
            var pair = codes[index];
            var reading = contacts.Read(pair?.Contact);
            if (reading.IsFailure || !SignInCode.TryParse(pair!.Code, out _) || !given.Add(reading.Value.NormalizedValue))
            {
                malformed = index;
                break;
            }

            pairs.Add(new Pair(index, reading.Value, pair.Code!));
        }

        _pairs = pairs;
        _malformed = malformed;
    }

    /// <summary>
    /// Holds the challenge of every pair read, then verifies their codes in the body's order, setting
    /// <see cref="Fault"/> and, with one, deleting the empty rows the holds created; above the limit on code tries per
    /// client address, holds nothing.
    /// </summary>
    /// <param name="cancellationToken">The unit of work's cancellation.</param>
    public async Task HoldAndVerifyAsync(CancellationToken cancellationToken)
    {
        if (_pairs.Count > 0 && verifier.Admit() is { } refusedUntil)
        {
            Fault = new CodesFault.Locked(refusedUntil);
            return;
        }

        foreach (var pair in _pairs.OrderBy(pair => pair.Contact.NormalizedValue, Utf8Order.Instance))
            pair.Challenge = await challenges.HoldAsync(pair.Contact, cancellationToken).ConfigureAwait(false);

        Fault = Verify();
        verifier.End();

        if (Fault is null)
            return;

        foreach (var pair in _pairs)
            await challenges.ForgetCreatedAsync(pair.Challenge!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The first fault of the pairs read, their codes verified in the body's order, or the malformed pair's.</summary>
    private CodesFault? Verify()
    {
        foreach (var pair in _pairs)
        {
            var verified = verifier.HandleKeepingReplaced(pair.Challenge!, pair.Code);
            switch (verified)
            {
                case VerifyCodeOutcome.Correct correct:
                    pair.VerifiedAt = correct.VerifiedAt;
                    continue;
                case VerifyCodeOutcome.Wrong:
                    return new CodesFault.Wrong(pair.Index);
                case VerifyCodeOutcome.Expired:
                    return new CodesFault.Expired();
                case VerifyCodeOutcome.Locked locked:
                    return new CodesFault.Locked(locked.RetryAt);
                default:
                    throw new InvalidOperationException("A code came to an outcome a code for every contact does not answer.");
            }
        }

        return _malformed is { } malformed ? new CodesFault.Wrong(malformed) : null;
    }

    /// <summary>
    /// The pairs that prove every one of <paramref name="held"/>, or null when one has no pair; a pair for a contact
    /// not held proves nothing and is not among them.
    /// </summary>
    /// <param name="held">The contacts the account holds, read under its row.</param>
    public IReadOnlyList<VerifiedPair>? ProvingEvery(IEnumerable<Contact> held)
    {
        ArgumentNullException.ThrowIfNull(held);

        var proved = new List<VerifiedPair>();
        foreach (var contact in held)
        {
            var pair = _pairs.Find(pair => string.Equals(pair.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));
            if (pair is null)
                return null;
            proved.Add(new VerifiedPair(pair));
        }

        return proved;
    }

    /// <summary>Uses the code of each of <paramref name="proved"/>, at the instant it was verified: waiting for the account's row does not expire it.</summary>
    public static void Use(IReadOnlyList<VerifiedPair> proved)
    {
        ArgumentNullException.ThrowIfNull(proved);

        foreach (var verified in proved)
            verified.Pair.Challenge!.Use(verified.Pair.VerifiedAt!.Value);
    }

    /// <summary>A pair verified correct, to be used when the operation succeeds.</summary>
    internal sealed record VerifiedPair(Pair Pair);

    /// <summary>A pair of the body: its position, its contact, its code, then its challenge and its verification.</summary>
    internal sealed record Pair(int Index, Contact Contact, string Code)
    {
        public CodeChallenge? Challenge { get; set; }

        public DateTimeOffset? VerifiedAt { get; set; }
    }

    /// <summary>The order of <c>collate "C"</c>: by the UTF-8 bytes of the values (ADR-ARCH-057 decision 5 (b)).</summary>
    private sealed class Utf8Order : IComparer<string>
    {
        public static readonly Utf8Order Instance = new();

        public int Compare(string? x, string? y) =>
            Encoding.UTF8.GetBytes(x ?? string.Empty).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y ?? string.Empty));
    }
}

/// <summary>The first fault of a body's codes (contract.md §3.2; ADR-ARCH-057 decision 6).</summary>
internal abstract record CodesFault
{
    private CodesFault()
    {
    }

    /// <summary>422: the pair at <paramref name="Index"/> has a wrong code, or is malformed.</summary>
    internal sealed record Wrong(int Index) : CodesFault;

    /// <summary>410: the first faulty pair's code is expired, used or replaced.</summary>
    internal sealed record Expired : CodesFault;

    /// <summary>
    /// 429: the first faulty pair's contact is locked until <paramref name="RetryAt"/>, or the client address is above
    /// its limit on code tries until then (ADR-ARCH-076).
    /// </summary>
    internal sealed record Locked(DateTimeOffset RetryAt) : CodesFault;
}
