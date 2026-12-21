using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The Identity context's mapping, ASP.NET Core Identity's and OpenIddict's store tables included,
/// against the schema the runner migrated (ADR-ARCH-033 §3, ADR-ARCH-053 decision 2), and the
/// module's own schema (ADR-ARCH-034 §7).
/// </summary>
public sealed class MappingTests(IdentityDatabase database)
{
    [Fact]
    public async Task MappingMatchesMigratedSchema()
    {
        var (mapped, schemas) = await MappedAsync();
        var stored = await StoreSchema.ReadAsync(database.Superuser);

        // ADR-ARCH-034 §7: a module's context maps only its own schema.
        Assert.All(schemas, entity => Assert.Equal(StoreSchema.Schema, entity.Schema));
        Assert.Equal(
            ["account_claims", "account_logins", "account_passkeys", "account_tokens", "accounts", "applications", "assisted_recovery_records", "assisted_recovery_waits", "assisted_requests", "authorizations", "code_challenges", "contacts", "daily_code_counts", "daily_notice_counts", "delivery_statuses", "dispute_records", "factor_codes", "factor_failures", "factor_proofs", "factors", "notice_sends", "notice_stop_secrets", "notice_stops", "notices", "recoveries", "recovery_removals", "recovery_waits", "scopes", "tokens", "turnstile_tokens"],
            mapped.Tables.Order(StringComparer.Ordinal));
        // The runner creates every table of the context, and no other in identity.
        Assert.Equal(stored.Tables.Order(StringComparer.Ordinal), mapped.Tables.Order(StringComparer.Ordinal));
        var differences = StoreSchema.Differences(mapped, stored);
        Assert.True(differences.Count == 0, "The mapping differs from the migrated schema:" + Environment.NewLine + string.Join(Environment.NewLine, differences));
    }

    /// <summary>
    /// The passkey's data is mapped as JSON (ADR-ARCH-053, Consequences): the comparison reads it as
    /// one column of its owner, and reports it when the database stores it otherwise.
    /// </summary>
    [Fact]
    public async Task MappingMatchesMigratedSchema_ReportsTheJsonColumnThatDiffers()
    {
        var (mapped, _) = await MappedAsync();
        var stored = await StoreSchema.ReadAsync(database.Superuser);
        var data = stored.Columns.Single(column => column.Table == "account_passkeys" && column.Name == StoreNames.PasskeyDataColumn);
        var altered = stored with
        {
            Columns = [.. stored.Columns.Select(column => column == data ? column with { Type = "text" } : column)],
        };

        var difference = Assert.Single(StoreSchema.Differences(mapped, altered));
        Assert.Equal("column account_passkeys.data is mapped as jsonb not null and stored as text not null", difference);
    }

    /// <summary>The comparison reports an index of the database that the model does not map.</summary>
    [Fact]
    public async Task MappingMatchesMigratedSchema_ReportsAnIndexTheModelDoesNotMap()
    {
        var (mapped, _) = await MappedAsync();
        var stored = await StoreSchema.ReadAsync(database.Superuser);
        var extra = new StoreKey("tokens", "ix_tokens__expiration_date", "expiration_date", Unique: false);

        var difference = Assert.Single(StoreSchema.Differences(mapped, stored with { Indexes = [.. stored.Indexes, extra] }));
        Assert.Equal($"index ix_tokens__expiration_date ({extra}) is in the database and not mapped", difference);
    }

    private async Task<(StoreSchema Mapped, IReadOnlyList<(string Entity, string? Schema)> Schemas)> MappedAsync()
    {
        await using var module = ModuleServices.Start(database.Identity);
        await using var scope = module.Scope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityStoreDbContext>();

        // The design-time model: the runtime one keeps only what queries and saves need.
        return StoreSchema.FromModel(context.GetService<IDesignTimeModel>().Model);
    }
}
