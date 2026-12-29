using SaasBtp.Access.Domain.Founding;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;
using SaasBtp.Access.Domain.Workspaces;

namespace SaasBtp.Access.Features.Ports;

/// <summary>
/// The persistence of the founding of a company (TSK-2), a process that writes several aggregates:
/// each attempt runs as one unit of work of the Access module and commits whole or not at all
/// (contract.md §1), a conflict on the founder's profile being retried once in a new one
/// (contract.md §4). A port of the Features project, since the handler cannot reach the Adapters
/// that implement it (ADR-ARCH-034 decision 1).
/// </summary>
internal interface IFoundingStore
{
    /// <summary>Founds a company for <paramref name="founder"/> under <paramref name="reference"/>, and commits.</summary>
    /// <param name="reference">The request's reference, the organization's identifier.</param>
    /// <param name="organizationName">The company name, measured.</param>
    /// <param name="workspaceName">The first workspace name, measured.</param>
    /// <param name="founder">The signed-in person, who is also the unit of work's subject (BP001-R2).</param>
    /// <param name="cancellationToken">Cancels the founding, which is then rolled back.</param>
    /// <returns>
    /// What the founding created, once committed; or, when <paramref name="reference"/> already
    /// identifies an organization, that nothing was founded (contract.md §3). A conflict on the
    /// founder's profile is retried once, from the start, in a new transaction (contract.md §4).
    /// </returns>
    /// <exception cref="SessionEndedException">The founder's session has ended: nothing was committed.</exception>
    /// <remarks>Any other failure, a conflict on the profile that persists after the retry included, is thrown, and nothing was committed.</remarks>
    Task<FoundingAttempt> FoundAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Founds as <see cref="FoundAsync"/> does, once the unit of work has first read that <paramref name="reference"/> is a
    /// founding reference of <paramref name="founder"/> (contract.md §2, "With <c>replacementId</c>").
    /// </summary>
    /// <param name="reference">The request's reference, the organization's identifier.</param>
    /// <param name="organizationName">The company name, measured.</param>
    /// <param name="workspaceName">The first workspace name, measured.</param>
    /// <param name="founder">The signed-in person, who is also the unit of work's subject (BP001-R2).</param>
    /// <param name="cancellationToken">Cancels the founding, which is then rolled back.</param>
    /// <returns>
    /// What <see cref="FoundAsync"/> returns when the reference is theirs. Otherwise, with nothing written, the organization
    /// they currently own under it, or that the reference is not theirs, whether or not an organization exists under it.
    /// </returns>
    /// <exception cref="SessionEndedException">The founder's session has ended: nothing was committed.</exception>
    /// <remarks>Any other failure is thrown, and nothing was committed.</remarks>
    Task<FoundingAttempt> FoundUnderTheirsAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The organization <paramref name="reference"/> identifies when <paramref name="owner"/> is its
    /// current owner, read in a new transaction under the same subject (contract.md §3).
    /// </summary>
    /// <param name="reference">The request's reference.</param>
    /// <param name="owner">The signed-in person.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The organization, or <see langword="null"/> when the person is not its current owner or it does not exist.</returns>
    /// <exception cref="SessionEndedException">The person's session has ended.</exception>
    Task<Organization?> FindOwnedAsync(OrganizationId reference, UserId owner, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads as <see cref="FindOwnedAsync"/> does and, when the person is not the current owner, records
    /// <paramref name="replacement"/> as their next reference in the same transaction (contract.md §3).
    /// </summary>
    /// <param name="reference">The request's reference, in use and one of the person's.</param>
    /// <param name="replacement">The reference to record at the rank just after it.</param>
    /// <param name="owner">The signed-in person.</param>
    /// <param name="cancellationToken">Cancels the call, which then records nothing.</param>
    /// <returns>
    /// The organization, nothing recorded; or <see langword="null"/>, the next reference recorded and committed, unless its
    /// rank already has one or the replacement is already another reference.
    /// </returns>
    /// <exception cref="SessionEndedException">The person's session has ended: nothing was recorded.</exception>
    /// <remarks>Any other failure is thrown, and nothing was recorded.</remarks>
    Task<Organization?> FindOwnedOrGiveNextAsync(
        OrganizationId reference, OrganizationId replacement, UserId owner, CancellationToken cancellationToken = default);
}

/// <summary>
/// What one founding through <see cref="IFoundingStore.FoundAsync"/> or <see cref="IFoundingStore.FoundUnderTheirsAsync"/>
/// comes to; the last two cases are the second's only.
/// </summary>
internal abstract record FoundingAttempt
{
    private FoundingAttempt()
    {
    }

    /// <summary>The company is founded and committed.</summary>
    /// <param name="Company">What the founding created.</param>
    internal sealed record Founded(FoundedCompany Company) : FoundingAttempt;

    /// <summary>The reference already identifies an organization: nothing was founded, and the unit of work rolled back.</summary>
    internal sealed record ReferenceInUse : FoundingAttempt;

    /// <summary>The reference is not one of the founder's, and they currently own the organization under it: nothing was written.</summary>
    /// <param name="Organization">That organization.</param>
    internal sealed record AlreadyOwned(Organization Organization) : FoundingAttempt;

    /// <summary>The reference is not one of the founder's, nor an organization they currently own: nothing was written.</summary>
    internal sealed record ReferenceNotTheirs : FoundingAttempt;
}
