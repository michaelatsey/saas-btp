using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.FoundingReferences.Get;

/// <summary>
/// Gives the caller the reference to found with (contract.md §2, BP001-R8): the body is checked, then the store gives the
/// reference. The identity level is not asked: nothing is founded.
/// </summary>
internal sealed class GetFoundingReferenceHandler(ICaller caller, IFoundingReferenceStore references)
{
    /// <summary>Checks the request, then gives the caller their reference.</summary>
    /// <param name="proposedId">The body's <c>proposedId</c>, a UUID.</param>
    /// <param name="follows">The body's <c>follows</c>, a UUID or nothing.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What the request comes to.</returns>
    /// <exception cref="InvalidOperationException">The request has no authenticated caller.</exception>
    public async Task<GetFoundingReferenceOutcome> HandleAsync(
        Guid proposedId, Guid? follows, CancellationToken cancellationToken = default)
    {
        // The fallback policy lets no request without a caller reach the endpoint.
        var current = caller.Current
            ?? throw new InvalidOperationException("A request for a founding reference reached the handler without an authenticated caller.");

        // A UUID that is not version 7 is no one's reference: no read is needed to refuse it.
        OrganizationId? followed = null;
        var followsAtFault = false;
        if (follows is { } value)
        {
            followsAtFault = !OrganizationId.TryCreate(value, out var reference);
            followed = reference;
        }

        // Every field at fault is named, in the order of the body (ADR-ARCH-040 decision 4), so a reference to follow is
        // still looked for when the proposal is already refused.
        if (!OrganizationId.TryCreate(proposedId, out var proposed))
        {
            if (!followsAtFault && followed is { } candidate)
            {
                followsAtFault = !await references.IsTheirsAsync(candidate, current.Subject, cancellationToken).ConfigureAwait(false);
            }

            return new GetFoundingReferenceOutcome.Invalid(
                followsAtFault
                    ? [GetFoundingReferenceField.ProposedId, GetFoundingReferenceField.Follows]
                    : [GetFoundingReferenceField.ProposedId]);
        }

        if (followsAtFault)
        {
            return new GetFoundingReferenceOutcome.Invalid([GetFoundingReferenceField.Follows]);
        }

        var attempt = await references.GiveAsync(proposed, followed, current.Subject, cancellationToken).ConfigureAwait(false);
        return attempt switch
        {
            FoundingReferenceAttempt.Given given => new GetFoundingReferenceOutcome.Given(given.Reference),
            FoundingReferenceAttempt.ProposalInUse => new GetFoundingReferenceOutcome.ReferenceInUse(),
            FoundingReferenceAttempt.FollowsNotTheirs => new GetFoundingReferenceOutcome.Invalid([GetFoundingReferenceField.Follows]),
            _ => throw new InvalidOperationException($"The store came to an attempt the handler does not answer: {attempt.GetType().Name}."),
        };
    }
}

/// <summary>The fields of the body, as the wire names them (<c>naming.md</c>).</summary>
internal static class GetFoundingReferenceField
{
    public const string ProposedId = "proposedId";

    public const string Follows = "follows";
}

/// <summary>What a request for a founding reference comes to.</summary>
internal abstract record GetFoundingReferenceOutcome
{
    private GetFoundingReferenceOutcome()
    {
    }

    /// <summary>The caller has their reference: 200.</summary>
    /// <param name="Reference">The reference and the companies that came of the caller's references.</param>
    internal sealed record Given(GivenReference Reference) : GetFoundingReferenceOutcome;

    /// <summary>The body is refused: 422, nothing written.</summary>
    /// <param name="Fields">The fields at fault, in the order of the body, as <see cref="GetFoundingReferenceField"/> names them.</param>
    internal sealed record Invalid(IReadOnlyList<string> Fields) : GetFoundingReferenceOutcome;

    /// <summary>The proposal was to be recorded and is already another reference: 409, nothing written.</summary>
    internal sealed record ReferenceInUse : GetFoundingReferenceOutcome;
}
