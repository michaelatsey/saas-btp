using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Domain.FoundingReferences;

/// <summary>The founding references (ADR-ARCH-034 §1: a repository port of the domain).</summary>
public interface IFoundingReferenceRepository
{
    /// <summary>Every reference given to <paramref name="user"/>.</summary>
    /// <param name="user">The person.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The references, by rank.</returns>
    ValueTask<IReadOnlyList<FoundingReference>> ListOfAsync(UserId user, CancellationToken cancellationToken = default);

    /// <summary>Adds a new reference to the unit of work.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="cancellationToken">Cancels the addition.</param>
    /// <returns>A task completed once it is added.</returns>
    ValueTask AddAsync(FoundingReference reference, CancellationToken cancellationToken = default);
}
