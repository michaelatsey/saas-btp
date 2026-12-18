using SaasBtp.Identity.Features.Contacts.AddContact;

namespace SaasBtp.Identity.Features.Recoveries.Request;

/// <summary>
/// The body of <c>POST /api/v1/me/recoveries</c> as the OpenAPI document describes it (contract.md §3.2). The
/// endpoint reads <see cref="ReceivedRequestRecoveryRequest"/>.
/// </summary>
/// <param name="Removes">
/// The means it removes, at least one: contacts of the account as written, and <c>factor</c> for its stronger factor.
/// </param>
/// <param name="New">The contact it adds once it takes effect and the code sent to it, or null.</param>
internal sealed record RequestRecoveryRequest(IReadOnlyList<string> Removes, ContactCode? New = null);

/// <summary>The body as received.</summary>
/// <param name="Removes">The means it removes, or null.</param>
/// <param name="New">The pair of the new contact, or null.</param>
internal sealed record ReceivedRequestRecoveryRequest(IReadOnlyList<string?>? Removes, ReceivedContactCode? New);

/// <summary>The body of the 202: when the recovery takes effect unless it is stopped (ADR-ARCH-049 decision 1).</summary>
/// <param name="DueAt">When it is due.</param>
internal sealed record RecoveryRequestedResponse(DateTimeOffset DueAt);
