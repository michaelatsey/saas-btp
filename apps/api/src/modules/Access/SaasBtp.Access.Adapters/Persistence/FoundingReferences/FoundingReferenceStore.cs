using System.Runtime.CompilerServices;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using SaasBtp.Access.Adapters.Persistence.Founding;
using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Adapters.Persistence.FoundingReferences;

/// <summary>
/// The persistence of the founding references (contract.md §2, §4): one unit of work reads the account's references and the
/// organizations it owns, lets the domain say which reference serves, and records it when it is new.
/// </summary>
/// <remarks>
/// <para>
/// Two calls that record one rank for one account meet on a unique key: the losing one, whose transaction has rolled back,
/// reads the reference recorded at that rank, in a new unit of work, and answers it. It never answers the highest one: the
/// account may have moved on meanwhile. One request sent twice at once meets the primary key before the rank's, so either
/// key leads there; when the rank is still free, the proposal is another reference. That second unit of work writes
/// nothing, so there is never a third.
/// </para>
/// <para>
/// The unit of work is this context's own, as the founding's is. It implements the Features port
/// <see cref="IFoundingReferenceStore"/> (ADR-ARCH-034 decision 1).
/// </para>
/// </remarks>
internal sealed class FoundingReferenceStore(
    EfUnitOfWork<AccessDbContext> unitOfWork,
    IFoundingReferenceRepository references,
    IOrganizationRepository organizations,
    TimeProvider clock) : IFoundingReferenceStore
{
    /// <exception cref="PersistenceException">A database failure other than the two unique keys: nothing was recorded.</exception>
    /// <exception cref="SessionEndedException">The person's session has ended: nothing was recorded.</exception>
    public async Task<FoundingReferenceAttempt> GiveAsync(
        OrganizationId proposed, OrganizationId? follows, UserId user, CancellationToken cancellationToken = default)
    {
        // The rank this call tries to record, kept past the failure of its transaction.
        var attempted = new StrongBox<int>();
        try
        {
            var given = await unitOfWork.ExecuteAsync(
                static (state, ct) => state.Store.GiveInTransactionAsync(state.Proposed, state.Follows, state.User, state.Attempted, ct),
                (Store: this, Proposed: proposed, Follows: follows, User: user, Attempted: attempted),
                cancellationToken).OrSessionEnded().ConfigureAwait(false);
            return given is null ? new FoundingReferenceAttempt.FollowsNotTheirs() : new FoundingReferenceAttempt.Given(given);
        }
        catch (PersistenceException failure) when (
            FoundingStore.IsUniqueViolation(failure, FoundingReferenceConfiguration.PrimaryKey)
            || FoundingStore.IsUniqueViolation(failure, FoundingReferenceConfiguration.RankKey))
        {
            // Another transaction committed this rank or this reference first: read below which.
        }

        var recorded = await unitOfWork.ExecuteAsync(
            static async (state, ct) =>
            {
                var (own, owned) = await state.Store.ReadAsync(state.User, proposed: null, ct).ConfigureAwait(false);
                return OutstandingFounding.AtRank(state.Rank, own, owned);
            },
            (Store: this, User: user, Rank: attempted.Value),
            cancellationToken).OrSessionEnded().ConfigureAwait(false);
        return recorded is null ? new FoundingReferenceAttempt.ProposalInUse() : new FoundingReferenceAttempt.Given(recorded);
    }

    /// <exception cref="PersistenceException">A database failure.</exception>
    /// <exception cref="SessionEndedException">The person's session has ended.</exception>
    public Task<bool> IsTheirsAsync(OrganizationId reference, UserId user, CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(
            static async (state, ct) =>
                (await state.References.ListOfAsync(state.User, ct).ConfigureAwait(false)).Any(own => own.Id == state.Reference),
            (References: references, Reference: reference, User: user),
            cancellationToken).OrSessionEnded();

    private async Task<GivenReference?> GiveInTransactionAsync(
        OrganizationId proposed, OrganizationId? follows, UserId user, StrongBox<int> attempted, CancellationToken cancellationToken)
    {
        var (recorded, owned) = await ReadAsync(user, proposed, cancellationToken).ConfigureAwait(false);
        var given = OutstandingFounding.Give(user, recorded, owned, proposed, follows, clock);

        if (given is { IsNew: true })
        {
            attempted.Value = given.Reference.Rank;
            await references.AddAsync(given.Reference, cancellationToken).ConfigureAwait(false);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return given;
    }

    /// <summary>The person's references, and the organizations they currently own under one of them or under <paramref name="proposed"/>.</summary>
    private async Task<(IReadOnlyList<FoundingReference> Recorded, IReadOnlyList<Organization> Owned)> ReadAsync(
        UserId user, OrganizationId? proposed, CancellationToken cancellationToken)
    {
        var recorded = await references.ListOfAsync(user, cancellationToken).ConfigureAwait(false);
        var ids = recorded.Select(reference => reference.Id);
        var owned = await organizations.ListCurrentlyOwnedByAsync(
            [.. proposed is { } proposal ? ids.Append(proposal) : ids], user, cancellationToken).ConfigureAwait(false);
        return (recorded, owned);
    }
}
