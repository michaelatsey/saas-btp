using System.Linq.Expressions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SaasBtp.Identity.Adapters.Persistence.Accounts;

namespace SaasBtp.Identity.Adapters.Persistence.CodeChallenges;

/// <summary>
/// The mapping of <see cref="CodeChallengeRecord"/> onto <c>identity.code_challenges</c>, as
/// <c>0012__identity__create_code_challenges.sql</c> creates it. The table, column, key and index names
/// are <see cref="StoreNames"/>'; the replaced codes are one <c>jsonb</c> column, an EF Core 10 complex
/// collection (Npgsql 10: "Full support for EF 10 JSON complex types").
/// </summary>
internal sealed class CodeChallengeConfiguration : IEntityTypeConfiguration<CodeChallengeRecord>
{
    /// <summary>The length of a hash in Identity's V3 format: 61 bytes in base 64.</summary>
    public const int HashLength = 84;

    /// <summary>The replaced codes' JSON column.</summary>
    public const string ReplacedCodesColumn = "replaced_codes";

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CodeChallengeRecord> builder)
    {
        builder.HasKey(challenge => challenge.Id);
        builder.Property(challenge => challenge.Id).ValueGeneratedNever();
        builder.Property(challenge => challenge.NormalizedValue).HasMaxLength(ContactConfiguration.NormalizedValueLength).IsRequired();
        builder.Property(challenge => challenge.LiveHash).HasMaxLength(HashLength);
        builder.HasIndex(challenge => challenge.NormalizedValue).IsUnique();

        MapReplacedCodes(builder, challenge => challenge.ReplacedCodes);

        // Declared here so that StoreNames names its column: MicroKit's convention adds the property only
        // when the model is finalized, after OnModelCreating.
        builder.Property<long>(AggregateVersion.PropertyName);
    }

    /// <summary>Maps the replaced codes of a record, a code challenge's or a notice's stop codes', as one <c>jsonb</c> column.</summary>
    internal static void MapReplacedCodes<TRecord>(
        EntityTypeBuilder<TRecord> builder, Expression<Func<TRecord, IEnumerable<ReplacedCodeRecord?>?>> replacedCodes)
        where TRecord : class
    {
        builder.ComplexCollection(replacedCodes, codes =>
        {
            codes.ToJson(ReplacedCodesColumn);
            codes.Property(code => code.Hash).HasJsonPropertyName("hash");
            codes.Property(code => code.SentAt).HasJsonPropertyName("sent_at");
        });

        // Adding the record made EF Core's navigation discovery add ReplacedCodeRecord as an entity type,
        // before the complex collection above replaced the navigation; the type is left unreachable until
        // the model is finalized, after StoreNames, which refuses an entity it does not name. Removed here,
        // as a type discovered by convention, so the model holds it only as the complex collection's type.
        var model = (IConventionModel)builder.Metadata.Model;
        if (model.FindEntityType(typeof(ReplacedCodeRecord)) is { } discovered)
            model.Builder.HasNoEntityType(discovered);
    }
}
