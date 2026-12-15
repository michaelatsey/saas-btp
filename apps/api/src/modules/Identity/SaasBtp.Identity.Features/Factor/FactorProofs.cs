using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Factor;

/// <summary>
/// The factor proof an operation that requires or accepts one looks for (contract.md §3.2; ADR-ARCH-048 decision 6;
/// INV-ACCESS-11 level 2; BP002-AC-21, BP002-AC-35): a proof of the caller's own session, for the operation and its
/// target, that still serves now, while no lock of ADR-ARCH-047 decision 3 applies to that session.
/// </summary>
/// <remarks>
/// Called once the account's row is held <c>for update</c>, class (e), so that a proof read here cannot be used by
/// another operation meanwhile. The instant is read then, after the wait for that row, not before: a proof whose 5
/// minutes ended while the operation waited does not serve (ADR-ARCH-048 decision 6). During a lock nothing that
/// requires the factor is accepted (BP002-AC-21), a proof granted before it included.
/// </remarks>
internal sealed class FactorProofs(IFactorStore factors, ISessionStore sessions, TimeProvider clock)
{
    /// <summary>The proof that serves <paramref name="operation"/> on <paramref name="target"/> for <paramref name="person"/> now, or null.</summary>
    /// <param name="person">The caller, whose account's row is held <c>for update</c>.</param>
    /// <param name="operation">The operation that runs.</param>
    /// <param name="target">Its contact, or null when it names none.</param>
    /// <param name="cancellationToken">The unit of work's cancellation.</param>
    /// <returns>The proof and the instant it was found to serve at, to be used at, or null.</returns>
    public async Task<ServingProof?> FindAsync(SignedInPerson person, FactorOperation operation, Contact? target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        var now = clock.GetUtcNow();
        var proofs = await factors.ProofsAsync(person.Account, person.Session, operation, cancellationToken).ConfigureAwait(false);
        var serving = proofs.FirstOrDefault(proof => proof.Serves(person.Session, operation, target, now));
        if (serving is null)
            return null;

        var contact = await SignedInContactAsync(sessions, person, cancellationToken).ConfigureAwait(false);
        var locks = await factors.LockStateAsync(person.Account, person.Session, contact, now, cancellationToken).ConfigureAwait(false);
        return locks.At(now) is FactorLock.Open ? new ServingProof(serving, now) : null;
    }

    /// <summary>Consumes <paramref name="serving"/> for the operation that runs, at the instant it was found to serve.</summary>
    public async Task UseAsync(ServingProof serving, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serving);

        serving.Proof.Use(serving.At);
        await factors.UsedAsync(serving.Proof, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The contact the caller's session was signed in with: every session has one (contract.md §2).</summary>
    /// <exception cref="InvalidOperationException">The session names none.</exception>
    public static async Task<string> SignedInContactAsync(ISessionStore sessions, SignedInPerson person, CancellationToken cancellationToken) =>
        await sessions.SignedInContactAsync(person, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("A session names no contact it was signed in with.");
}

/// <summary>A proof found to serve, and the instant it was found to.</summary>
/// <param name="Proof">The proof.</param>
/// <param name="At">The instant, read once the account's row was held.</param>
internal sealed record ServingProof(FactorProof Proof, DateTimeOffset At);
