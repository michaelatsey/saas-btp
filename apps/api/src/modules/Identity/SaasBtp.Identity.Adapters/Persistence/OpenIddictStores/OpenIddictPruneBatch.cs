namespace SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;

/// <summary>
/// The bound of one prune phase (ADR-ARCH-061 decision 4, OpenIddict 7.9.0's own: token store line 599,
/// authorization store line 588): at most <see cref="Batches"/> batches, each locking and deleting at most
/// <see cref="Rows"/> rows. The module registers it once, with <see cref="Default"/>; the token and the
/// authorization stores read it from there.
/// </summary>
/// <param name="Rows">The most rows one batch locks and deletes.</param>
/// <param name="Batches">The most batches one phase runs.</param>
internal sealed record OpenIddictPruneBatch(int Rows, int Batches)
{
    /// <summary>1,000 rows a batch, 1,000 batches a phase: at most 1,000,000 rows a phase per run.</summary>
    public static readonly OpenIddictPruneBatch Default = new(1_000, 1_000);
}
