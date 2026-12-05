using MicroKit.Domain.Identifiers;
using Microsoft.AspNetCore.Identity;

namespace SaasBtp.Identity.Adapters.Persistence;

/// <summary>
/// ASP.NET Core Identity's store record of an account, a person's or an operator's (contract.md §2,
/// ADR-ARCH-042 decision 2, ADR-ARCH-050 decision 2), stored in <c>identity.accounts</c>.
/// </summary>
/// <remarks>
/// <para>
/// It is the persistence adapter's record, not the domain's account: it derives from Identity's
/// <see cref="IdentityUser{TKey}"/>, a type Domain may not depend on (ADR-ARCH-034 §1,
/// <c>DomainDependsOnNoInfrastructure</c>). The names <c>Account</c> and <c>AccountId</c> stay free for
/// the domain aggregate (<c>docs/domain/access.md</c>, Identity section). Its name keeps the
/// <c>User</c> suffix Microsoft gives a class derived from <see cref="IdentityUser{TKey}"/>: "It's
/// customary to name this type ApplicationUser" (Microsoft Learn, "Identity model customization in
/// ASP.NET Core"), and the Identity scaffolder's example user class is <c>ContosoUser</c> for a company
/// named Contoso ("Scaffold Identity in ASP.NET Core projects"), both aspnetcore-11.0, read
/// 2026-11-29. It is not <c>ApplicationUser</c>: on the identity host, OpenIddict's applications are
/// the OAuth clients.
/// </para>
/// <para>
/// Its identifier is a UUIDv7 set when the account is created, by its creator (<c>naming.md</c>,
/// Aggregate identifiers), from MicroKit's <see cref="GuidId"/>, and it is the <c>sub</c> of the
/// account's tokens. Identity's user keeps a <see cref="Guid"/> key, so the value is stored, not the
/// identifier type. The database never generates it, and the context maps it as never generated.
/// </para>
/// <para>
/// For a person, it is the row of the domain's <c>Account</c>: the accounts' repository sets its
/// identifier from the account's <c>AccountId</c>, and its audit values from the root (sql.md "Audit /
/// lifecycle"). <see cref="CreatedAt"/> and <see cref="CreatedBy"/> are required, in the mapping as in
/// the schema (0010): every code path that creates an Identity user sets them (the repository for a
/// person; an operator's creation, ADR-ARCH-050, its own sub-issue), and the compiler refuses a new
/// record without them. <see cref="UpdatedAt"/> and <see cref="UpdatedBy"/> are null until the
/// account's first modification.
/// </para>
/// </remarks>
internal sealed class AccountUser : IdentityUser<Guid>
{
    /// <summary>A new account's record, identified by a new UUIDv7.</summary>
    public AccountUser() => Id = GuidId.New().Value;

    /// <summary>When the account was created, at offset zero.</summary>
    public required DateTimeOffset CreatedAt { get; set; }

    /// <summary>Who created it: the actor's stored value, read back with <c>Actor.Restore</c>.</summary>
    public required string CreatedBy { get; set; }

    /// <summary>When it was last modified, at offset zero; null until its first modification.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>Who last modified it; null until its first modification.</summary>
    public string? UpdatedBy { get; set; }
}
