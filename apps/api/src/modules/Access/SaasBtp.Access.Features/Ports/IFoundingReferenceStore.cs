using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Features.Ports;

/// <summary>
/// The persistence of the founding references (contract.md §2, §4): the references and the ownerships read, and the new
/// reference recorded, in one unit of work of the Access module. A port of the Features project, since the handler cannot
/// reach the Adapters that implement it (ADR-ARCH-034 decision 1).
/// </summary>
internal interface IFoundingReferenceStore
{
    /// <summary>
    /// The reference <paramref name="user"/> founds with, as <see cref="OutstandingFounding"/> gives it, recorded and
    /// committed when it is new.
    /// </summary>
    /// <param name="proposed">The reference to record if one is needed.</param>
    /// <param name="follows">The reference the answered one comes after, or null.</param>
    /// <param name="user">The signed-in person, who is also the unit of work's subject.</param>
    /// <param name="cancellationToken">Cancels the call, which then records nothing.</param>
    /// <returns>
    /// What the call comes to. When another call recorded the same rank first, the reference it recorded, read in a new
    /// transaction (contract.md §4).
    /// </returns>
    /// <exception cref="SessionEndedException">The person's session has ended: nothing was recorded.</exception>
    /// <remarks>Any other failure is thrown, and nothing was recorded.</remarks>
    Task<FoundingReferenceAttempt> GiveAsync(
        OrganizationId proposed, OrganizationId? follows, UserId user, CancellationToken cancellationToken = default);

    /// <summary>Whether <paramref name="reference"/> was given to <paramref name="user"/>. It records nothing.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="user">The signed-in person, who is also the unit of work's subject.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>True when it is one of theirs.</returns>
    /// <exception cref="SessionEndedException">The person's session has ended.</exception>
    Task<bool> IsTheirsAsync(OrganizationId reference, UserId user, CancellationToken cancellationToken = default);
}

/// <summary>What one call of <see cref="IFoundingReferenceStore.GiveAsync"/> comes to.</summary>
internal abstract record FoundingReferenceAttempt
{
    private FoundingReferenceAttempt()
    {
    }

    /// <summary>The account has its reference, recorded by this call or before it.</summary>
    /// <param name="Reference">The reference and the companies that came of the account's references.</param>
    internal sealed record Given(GivenReference Reference) : FoundingReferenceAttempt;

    /// <summary>The proposal was to be recorded and is already another reference: nothing was recorded.</summary>
    internal sealed record ProposalInUse : FoundingReferenceAttempt;

    /// <summary>The reference to follow is not one of the person's: nothing was recorded.</summary>
    internal sealed record FollowsNotTheirs : FoundingReferenceAttempt;
}
