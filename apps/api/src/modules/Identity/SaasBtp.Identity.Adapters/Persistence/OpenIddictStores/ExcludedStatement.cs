namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The refusal of a store method ADR-ARCH-061 decision 1 excludes: no unit of work of the identity host
/// calls it, and its bulk statement would lock rows of (f) or (g) outside the lock order (ADR-ARCH-057
/// decision 5). Using one needs an ADR first.
/// </summary>
internal static class ExcludedStatement
{
    public static NotSupportedException Refused(string store, string method) =>
        new($"{store}.{method} is refused by the identity host (ADR-ARCH-061 decision 1): no unit of work calls it, "
            + "and its bulk statement would lock rows outside the identity host's lock order.");
}
