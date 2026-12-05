using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.DailyCounts;

/// <summary>
/// The mapping of <see cref="DailyCodeCountRecord"/> onto <c>identity.daily_code_counts</c>, as
/// <c>0011__identity__create_daily_code_counts.sql</c> creates it. The table, column and key names are
/// <see cref="StoreNames"/>'.
/// </summary>
internal sealed class DailyCodeCountConfiguration : IEntityTypeConfiguration<DailyCodeCountRecord>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<DailyCodeCountRecord> builder)
    {
        builder.HasKey(count => new { count.Route, count.Day });
        builder.Property(count => count.Route).HasConversion(new CodeRouteConverter()).HasMaxLength(CodeRouteConverter.TokenLength);
    }
}

/// <summary>
/// A code's route as its token, <c>sms</c> or <c>email</c>, an explicit converter (sql.md "Closed
/// sets"): the token never depends on the enumeration's names or numbers.
/// </summary>
internal sealed class CodeRouteConverter() : ValueConverter<ContactKind, string>(route => ToToken(route), token => FromToken(token))
{
    /// <summary>The longest token.</summary>
    public const int TokenLength = 5;

    /// <summary>The token of <paramref name="route"/>.</summary>
    public static string ToToken(ContactKind route) => route switch
    {
        ContactKind.Phone => "sms",
        ContactKind.Email => "email",
        _ => throw new InvalidOperationException($"The route {route} has no stored token."),
    };

    /// <summary>The route of <paramref name="token"/>.</summary>
    public static ContactKind FromToken(string token) => token switch
    {
        "sms" => ContactKind.Phone,
        "email" => ContactKind.Email,
        _ => throw new InvalidOperationException("A stored route is not one of the tokens sms and email."),
    };
}
