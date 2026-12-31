using MicroKit.Domain.Identifiers;

namespace SaasBtp.Site.Domain.Sites;

/// <summary>
/// The identifier of a site: the reference its creation has before it is first sent, a UUIDv7 that the
/// client generates (naming.md, "Aggregate identifiers"; BP006-R8).
/// </summary>
/// <param name="Value">The UUID.</param>
public readonly record struct SiteId(Guid Value) : IEntityId
{
    /// <summary>Whether <paramref name="value"/> is a UUIDv7 of RFC 9562: version 7, variant <c>10xx</c>.</summary>
    /// <param name="value">The UUID to check.</param>
    /// <returns><see langword="true"/> for a UUIDv7.</returns>
    public static bool IsVersion7(Guid value) => value.Version == 7 && (value.Variant & 0b1100) == 0b1000;
}
