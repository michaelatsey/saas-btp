using Microsoft.EntityFrameworkCore;
using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Adapters.Persistence.FoundingReferences;

/// <summary>The founding references, on the Access context; written by the unit of work's next commit.</summary>
internal sealed class FoundingReferenceRepository(AccessDbContext context) : IFoundingReferenceRepository
{
    /// <remarks>
    /// Not tracked: a recorded reference never changes, and one proposed again must reach the primary key, which refuses it,
    /// rather than the change tracker.
    /// </remarks>
    public async ValueTask<IReadOnlyList<FoundingReference>> ListOfAsync(UserId user, CancellationToken cancellationToken = default) =>
        await context.Set<FoundingReference>().AsNoTracking()
            .Where(reference => reference.UserId == user)
            .OrderBy(reference => reference.Rank)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public ValueTask AddAsync(FoundingReference reference, CancellationToken cancellationToken = default)
    {
        context.Add(reference);
        return ValueTask.CompletedTask;
    }
}
