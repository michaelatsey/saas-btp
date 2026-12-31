namespace SaasBtp.Site.Domain.People;

/// <summary>
/// The identity provider's identifier of a person (ADR-ARCH-031): the person is external to this
/// domain, which knows them only as the one who created a site. Not an identifier of this domain.
/// </summary>
/// <param name="Value">The provider's user identifier.</param>
public readonly record struct UserId(Guid Value);
