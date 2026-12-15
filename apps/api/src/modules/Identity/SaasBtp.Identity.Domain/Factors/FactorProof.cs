using MicroKit.Domain.Aggregates;
using MicroKit.Domain.Identifiers;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Factors;

/// <summary>The identifier of a factor proof, a UUIDv7 (naming.md, "Aggregate identifiers").</summary>
/// <param name="Value">The UUID.</param>
public readonly record struct FactorProofId(Guid Value) : IEntityId
{
    /// <summary>A new identifier: a UUIDv7 whose timestamp is <paramref name="at"/>.</summary>
    /// <param name="at">The instant of the proof, read from the injected clock.</param>
    public static FactorProofId New(DateTimeOffset at) => new(Guid.CreateVersion7(at));
}

/// <summary>
/// A proof of the stronger factor (contract.md §2, "Factor proof"; ADR-ARCH-048 decision 6; INV-ACCESS-11 level 2):
/// the grant a successful proof creates, bound to the session that proved it, the operation it names and that
/// operation's target, valid <see cref="Lifetime"/>, consumed when the operation runs, void otherwise. A second
/// operation needs a second proof.
/// </summary>
/// <remarks>
/// It belongs to its account (class (e) of ADR-ARCH-057 decision 5): read and used only under the account's row.
/// The target is the normalized value of a contact (ADR-ARCH-052), so that the contact as written by the proof and
/// by the operation need not be the same string.
/// </remarks>
public sealed class FactorProof : Entity<FactorProofId>
{
    /// <summary>How long a proof serves (ADR-ARCH-048 decision 6).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private FactorProof(
        FactorProofId id, AccountId account, Guid session, FactorOperation operation, string? target, DateTimeOffset provedAt, DateTimeOffset? usedAt)
        : base(id)
    {
        Account = account;
        Session = session;
        Operation = operation;
        Target = target;
        ProvedAt = provedAt;
        UsedAt = usedAt;
    }

    /// <summary>The account whose factor was proved.</summary>
    public AccountId Account { get; }

    /// <summary>The session that proved it, the OpenIddict authorization of the token's <c>sid</c>.</summary>
    public Guid Session { get; }

    /// <summary>The operation it serves.</summary>
    public FactorOperation Operation { get; }

    /// <summary>The normalized value of the operation's contact, or null when it names none.</summary>
    public string? Target { get; }

    /// <summary>When the factor was proved.</summary>
    public DateTimeOffset ProvedAt { get; }

    /// <summary>When it stops serving: <see cref="ProvedAt"/> plus <see cref="Lifetime"/>.</summary>
    public DateTimeOffset ExpiresAt => ProvedAt + Lifetime;

    /// <summary>When the operation it served ran; null while unused.</summary>
    public DateTimeOffset? UsedAt { get; private set; }

    /// <summary>The proof a correct code grants to <paramref name="session"/> for <paramref name="operation"/> and <paramref name="target"/>.</summary>
    /// <param name="account">The account.</param>
    /// <param name="session">The session that proved the factor.</param>
    /// <param name="operation">The operation named.</param>
    /// <param name="target">The operation's contact, or null when it names none.</param>
    /// <param name="at">The instant of the proof, from the injected clock.</param>
    public static FactorProof Grant(AccountId account, Guid session, FactorOperation operation, Contact? target, DateTimeOffset at) =>
        new(FactorProofId.New(at), account, session, operation, target?.NormalizedValue, at, null);

    /// <summary>A proof as stored.</summary>
    public static FactorProof Restore(
        FactorProofId id, AccountId account, Guid session, FactorOperation operation, string? target, DateTimeOffset provedAt, DateTimeOffset? usedAt) =>
        new(id, account, session, operation, target, provedAt, usedAt);

    /// <summary>
    /// Whether the proof serves <paramref name="operation"/> on <paramref name="target"/> for <paramref name="session"/>
    /// at <paramref name="now"/>: unused, before <see cref="ExpiresAt"/>, and granted to that session for that
    /// operation and that contact (none for none).
    /// </summary>
    public bool Serves(Guid session, FactorOperation operation, Contact? target, DateTimeOffset now) =>
        UsedAt is null
        && now < ExpiresAt
        && Session == session
        && Operation == operation
        && string.Equals(Target, target?.NormalizedValue, StringComparison.Ordinal);

    /// <summary>Consumes the proof for the operation that runs at <paramref name="at"/>.</summary>
    /// <exception cref="InvalidOperationException">It was already used, or has expired.</exception>
    public void Use(DateTimeOffset at)
    {
        if (UsedAt is not null)
            throw new InvalidOperationException("A factor proof serves one operation: it was already used.");
        if (at >= ExpiresAt)
            throw new InvalidOperationException("A factor proof is void once its 5 minutes have passed.");

        UsedAt = at;
    }
}
