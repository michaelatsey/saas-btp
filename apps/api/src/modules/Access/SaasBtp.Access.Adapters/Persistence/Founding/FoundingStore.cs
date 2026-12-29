using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using SaasBtp.Access.Adapters.Persistence.FoundingReferences;
using SaasBtp.Access.Domain.Founding;
using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Memberships;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Ownerships;
using SaasBtp.Access.Domain.Profiles;
using SaasBtp.Access.Domain.WorkspaceAccesses;
using SaasBtp.Access.Domain.Workspaces;
using Npgsql;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Adapters.Persistence.Founding;

/// <summary>
/// The persistence of the founding of a company (BP-001, TSK-2): each attempt runs as one unit of
/// work of the Access module and commits whole or not at all, profile included (contract.md §1), a
/// conflict on the founder's profile being retried once in a new one; nothing is written to the
/// identity provider (contract.md §4).
/// </summary>
/// <remarks>
/// <para>
/// One <see cref="ITransactionalContext.ExecuteAsync{TState}"/> holds the whole founding: the read
/// of the founder's profile, the domain's founding and every insert run in the one explicit
/// transaction it opens, whose subject the provider sets first (ADR-ARCH-033 §4), and which commits
/// once the operation returns.
/// </para>
/// <para>
/// The rows are inserted in the order of ADR-ARCH-033 §5: the profile (when the founding creates it),
/// the ownership, the organization, the membership, the access, then the workspace, each saved in its
/// own <c>SaveChanges</c>, since the model leaves EF Core no relation to order them by. Each insert
/// policy admits a row only once the rows it reads are there and visible to the subject: the ownership
/// names the subject's profile, the membership, the access and the workspace require the subject to
/// be the organization's current owner, and the workspace is visible only through its access. The
/// keys to the profile and to the organization are not deferred. A row read back with
/// <c>RETURNING</c> would also have to satisfy the select policies, which this order meets; this
/// model generates no value, so EF Core reads none back today.
/// </para>
/// <para>
/// The unit of work is this context's own, <see cref="EfUnitOfWork{TContext}"/> of
/// <see cref="AccessDbContext"/>, never the unkeyed interfaces another module's registration could
/// replace: every command of the founding runs on the Access context, in its transaction.
/// </para>
/// <para>
/// It implements the Features port <see cref="IFoundingStore"/>, which the founding's handler
/// calls (ADR-ARCH-034 decision 1).
/// </para>
/// <para>
/// A founding whose reference is already used fails on the organization's primary key, and its
/// transaction rolls back: it is answered <see cref="FoundingAttempt.ReferenceInUse"/>, and whether
/// the caller may replay it is read by <see cref="FindOwnedAsync"/>, in a new transaction under the
/// same subject (contract.md §3). Two first foundings of one person at the same moment conflict on
/// the profile's unique key: the losing one is run once more, from the profile read, in a new
/// transaction, whose failed attempt the unit of work has rolled back and whose tracker it has
/// cleared (contract.md §4). Both attempts are classified alike, so a retried attempt that meets the
/// organization's primary key is a reference in use too; a second profile conflict is thrown.
/// </para>
/// <para>
/// A founding sent with a replacement (contract.md §2 and §3) first reads, in the same unit of work, that the reference is
/// the founder's; the retried attempt reads it again. Its next reference is recorded by
/// <see cref="FindOwnedOrGiveNextAsync"/>, in the new transaction that reads the ownership, never in the one that rolled back.
/// </para>
/// <para>
/// The caller founds for the signed-in person, who is also the unit of work's subject (BP001-R2).
/// </para>
/// </remarks>
internal sealed class FoundingStore(
    EfUnitOfWork<AccessDbContext> unitOfWork,
    IProfileRepository profiles,
    IOwnershipRepository ownerships,
    IOrganizationRepository organizations,
    IMembershipRepository memberships,
    IWorkspaceAccessRepository accesses,
    IWorkspaceRepository workspaces,
    IFoundingReferenceRepository references,
    TimeProvider clock) : IFoundingStore
{
    /// <summary>The organization's primary key (<c>0001__access__create_tables.sql</c>): the reference in use.</summary>
    private const string OrganizationKey = "pk_organizations";

    /// <summary>The profile's unique key on the person (<c>0001__access__create_tables.sql</c>, INV-ACCESS-01).</summary>
    private const string ProfileKey = "ux_profiles__user_id";

    /// <summary>Founds a company for <paramref name="founder"/> under <paramref name="reference"/>.</summary>
    /// <param name="reference">The request's reference, the organization's identifier.</param>
    /// <param name="organizationName">The company name, measured.</param>
    /// <param name="workspaceName">The first workspace name, measured.</param>
    /// <param name="founder">The signed-in person.</param>
    /// <param name="cancellationToken">Cancels the founding, which is then rolled back.</param>
    /// <returns>
    /// What the founding created, once committed; or <see cref="FoundingAttempt.ReferenceInUse"/>
    /// when the organization's primary key refused the reference, nothing committed.
    /// </returns>
    /// <exception cref="PersistenceException">
    /// A database failure other than the reference in use: a write, a policy or a key, the
    /// transaction's begin or its commit, a profile conflict on the retried attempt included. Any other
    /// exception raised inside the transaction propagates as it is. In both cases the transaction is
    /// rolled back and nothing was committed.
    /// </exception>
    /// <exception cref="SessionEndedException">The founder's session has ended: nothing was committed.</exception>
    public Task<FoundingAttempt> FoundAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default) =>
        AttemptAsync(
            async ct => new FoundingAttempt.Founded(
                await FoundInTransactionAsync(reference, organizationName, workspaceName, founder, ct).ConfigureAwait(false)),
            cancellationToken);

    /// <exception cref="PersistenceException">A database failure other than the reference in use, as for <see cref="FoundAsync"/>.</exception>
    /// <exception cref="SessionEndedException">The founder's session has ended: nothing was committed.</exception>
    public Task<FoundingAttempt> FoundUnderTheirsAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default) =>
        AttemptAsync(
            async ct =>
            {
                var recorded = await references.ListOfAsync(founder, ct).ConfigureAwait(false);
                if (!recorded.Any(own => own.Id == reference))
                {
                    // The same reads whatever exists under the reference: only an organization of theirs changes the answer.
                    return await organizations.FindCurrentlyOwnedByAsync(reference, founder, ct).ConfigureAwait(false) is { } owned
                        ? new FoundingAttempt.AlreadyOwned(owned)
                        : new FoundingAttempt.ReferenceNotTheirs();
                }

                return new FoundingAttempt.Founded(
                    await FoundInTransactionAsync(reference, organizationName, workspaceName, founder, ct).ConfigureAwait(false));
            },
            cancellationToken);

    /// <summary>
    /// Runs <paramref name="found"/> as one unit of work, once more after a conflict on the profile, and classifies the
    /// reference in use.
    /// </summary>
    private async Task<FoundingAttempt> AttemptAsync(
        Func<CancellationToken, Task<FoundingAttempt>> found, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.ExecuteAsync(static (found, ct) => found(ct), found, cancellationToken)
                    .OrSessionEnded().ConfigureAwait(false);
            }
            catch (PersistenceException failure) when (IsUniqueViolation(failure, OrganizationKey))
            {
                return new FoundingAttempt.ReferenceInUse();
            }
            catch (PersistenceException failure) when (attempt == 1 && IsUniqueViolation(failure, ProfileKey))
            {
                // Another transaction committed this person's profile first: start again, once.
            }
        }
    }

    /// <summary>The organization under <paramref name="reference"/> when <paramref name="owner"/> is its current owner, read in a new transaction.</summary>
    /// <param name="reference">The request's reference.</param>
    /// <param name="owner">The signed-in person, the unit of work's subject.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The organization, or <see langword="null"/>.</returns>
    /// <exception cref="PersistenceException">A database failure.</exception>
    /// <exception cref="SessionEndedException">The owner's session has ended.</exception>
    public Task<Organization?> FindOwnedAsync(OrganizationId reference, UserId owner, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(
            static async (state, ct) => await state.Organizations.FindCurrentlyOwnedByAsync(state.Reference, state.Owner, ct).ConfigureAwait(false),
            (Organizations: organizations, Reference: reference, Owner: owner),
            cancellationToken).OrSessionEnded();

    /// <exception cref="PersistenceException">A database failure other than the references' two unique keys: nothing was recorded.</exception>
    /// <exception cref="SessionEndedException">The owner's session has ended: nothing was recorded.</exception>
    public async Task<Organization?> FindOwnedOrGiveNextAsync(
        OrganizationId reference, OrganizationId replacement, UserId owner, CancellationToken cancellationToken = default)
    {
        try
        {
            return await unitOfWork.ExecuteAsync(
                static (state, ct) => state.Founding.FindOwnedOrGiveNextInTransactionAsync(state.Reference, state.Replacement, state.Owner, ct),
                (Founding: this, Reference: reference, Replacement: replacement, Owner: owner),
                cancellationToken).OrSessionEnded().ConfigureAwait(false);
        }
        catch (PersistenceException failure) when (
            IsUniqueViolation(failure, FoundingReferenceConfiguration.PrimaryKey)
            || IsUniqueViolation(failure, FoundingReferenceConfiguration.RankKey))
        {
            // The person owns nothing under the reference, as read before the insert. Another transaction recorded the next rank
            // first, or the replacement is already another reference: nothing is recorded, and the reference stays in use.
            return null;
        }
    }

    /// <summary>Whether <paramref name="failure"/> comes from a unique violation (23505) of <paramref name="constraint"/>.</summary>
    internal static bool IsUniqueViolation(PersistenceException failure, string constraint)
    {
        for (Exception? current = failure; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
            {
                return string.Equals(violation.ConstraintName, constraint, StringComparison.Ordinal);
            }
        }

        return false;
    }

    private async Task<Organization?> FindOwnedOrGiveNextInTransactionAsync(
        OrganizationId reference, OrganizationId replacement, UserId owner, CancellationToken cancellationToken)
    {
        if (await organizations.FindCurrentlyOwnedByAsync(reference, owner, cancellationToken).ConfigureAwait(false) is { } owned)
        {
            return owned;
        }

        var recorded = await references.ListOfAsync(owner, cancellationToken).ConfigureAwait(false);
        if (OutstandingFounding.GiveNext(owner, recorded, reference, replacement, clock) is { } next)
        {
            await references.AddAsync(next, cancellationToken).ConfigureAwait(false);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<FoundedCompany> FoundInTransactionAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken)
    {
        var profile = await profiles.FindByUserAsync(founder, cancellationToken).ConfigureAwait(false);
        var founded = CompanyFounding.Found(reference, organizationName, workspaceName, founder, profile, clock);

        if (founded.IsProfileCreated)
        {
            await profiles.AddAsync(founded.Profile, cancellationToken).ConfigureAwait(false);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await ownerships.AddAsync(founded.Ownership, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        await organizations.AddAsync(founded.Organization, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        await memberships.AddAsync(founded.Membership, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        await accesses.AddAsync(founded.Access, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        await workspaces.AddAsync(founded.Workspace, cancellationToken).ConfigureAwait(false);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        return founded;
    }
}
