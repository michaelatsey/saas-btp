using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Recoveries;

namespace SaasBtp.Identity.Features.Means.Read;

/// <summary>
/// The body of <c>GET /api/v1/me/means</c>'s 200 (contract.md §3.2): the account's contacts, and whether a
/// stronger factor exists and how many of its codes remain (#278), and the pending recovery, if any (#281).
/// </summary>
/// <param name="Contacts">The contacts the account holds, the oldest confirmed first.</param>
/// <param name="Factor">The account's stronger factor, or null when it has none.</param>
/// <param name="Recovery">The account's pending recovery, or null when none is pending.</param>
internal sealed record MeansResponse(IReadOnlyList<ContactResponse> Contacts, FactorResponse? Factor, PendingRecoveryResponse? Recovery)
{
    /// <summary>The representation of <paramref name="means"/>.</summary>
    public static MeansResponse Of(AccountMeans means)
    {
        ArgumentNullException.ThrowIfNull(means);

        return new(
            [.. means.Account.Contacts.Select(ContactResponse.Of)],
            means.FactorCodesRemaining is { } remaining ? new FactorResponse(remaining) : null,
            means.Recovery is { } recovery ? PendingRecoveryResponse.Of(recovery) : null);
    }
}

/// <summary>The account's pending recovery (contract.md §3.2; BP002-R10, BP002-R12).</summary>
/// <param name="Kind"><c>selfService</c> or <c>assisted</c>.</param>
/// <param name="Removes">The means it removes, suspended meanwhile.</param>
/// <param name="DueAt">When it takes effect unless it is stopped.</param>
internal sealed record PendingRecoveryResponse(string Kind, RemovedMeansResponse Removes, DateTimeOffset DueAt)
{
    /// <summary>The representation of <paramref name="recovery"/>.</summary>
    public static PendingRecoveryResponse Of(PendingRecovery recovery)
    {
        ArgumentNullException.ThrowIfNull(recovery);

        var kind = recovery.Kind switch
        {
            RecoveryKind.SelfService => "selfService",
            RecoveryKind.Assisted => "assisted",
            _ => throw new InvalidOperationException($"A recovery of a kind the means do not represent: {recovery.Kind}."),
        };

        return new(kind, new RemovedMeansResponse([.. recovery.RemovedContacts.Select(contact => contact.Value)], recovery.RemovesFactor), recovery.DueAt);
    }
}

/// <summary>The means a pending recovery removes.</summary>
/// <param name="Contacts">The contacts, as they are stored.</param>
/// <param name="Factor">Whether the stronger factor is removed.</param>
internal sealed record RemovedMeansResponse(IReadOnlyList<string> Contacts, bool Factor);

/// <summary>The account's stronger factor: never its codes (contract.md §6), only how many remain.</summary>
/// <param name="CodesRemaining">The codes no proof has used.</param>
internal sealed record FactorResponse(int CodesRemaining);

/// <summary>A contact of the account.</summary>
/// <param name="Kind"><c>phone</c> or <c>email</c>.</param>
/// <param name="Value">The contact as it is stored, a phone number in E.164.</param>
/// <param name="Confirmed">Whether its control was proved: true, as a contact enters an account only then.</param>
internal sealed record ContactResponse(string Kind, string Value, bool Confirmed)
{
    /// <summary>The representation of <paramref name="held"/>.</summary>
    public static ContactResponse Of(AccountContact held)
    {
        ArgumentNullException.ThrowIfNull(held);

        var kind = held.Contact.Kind switch
        {
            ContactKind.Phone => "phone",
            ContactKind.Email => "email",
            _ => throw new InvalidOperationException($"A contact of a kind the means do not represent: {held.Contact.Kind}."),
        };

        return new(kind, held.Contact.Value, Confirmed: true);
    }
}
