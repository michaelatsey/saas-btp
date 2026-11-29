using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;

/// <summary>
/// The mapping of <see cref="TurnstileTokenRecord"/> onto <c>identity.turnstile_tokens</c>, as
/// <c>0008__identity__create_turnstile_tokens.sql</c> creates it. The table, column, key and index
/// names are <see cref="StoreNames"/>'.
/// </summary>
internal sealed class TurnstileTokenConfiguration : IEntityTypeConfiguration<TurnstileTokenRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TurnstileTokenRecord> builder)
    {
        builder.HasKey(token => token.TokenHash);
        builder.Property(token => token.TokenHash).ValueGeneratedNever();
        builder.HasIndex(token => token.ExpiresAt);
    }
}
