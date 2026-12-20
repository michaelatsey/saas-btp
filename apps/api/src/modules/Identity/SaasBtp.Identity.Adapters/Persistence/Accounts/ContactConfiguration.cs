using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>
/// The mapping of <see cref="ContactRecord"/> onto <c>identity.contacts</c>, as
/// <c>0007__identity__create_contacts_and_account_audit.sql</c> creates it. The table, column, key and
/// index names are <see cref="StoreNames"/>'.
/// </summary>
internal sealed class ContactConfiguration : IEntityTypeConfiguration<ContactRecord>
{
    /// <summary>
    /// The length of the column, as the script created it for an address of 254 code units once composed,
    /// entered decomposed. Since ADR-ARCH-067 the reader refuses an address over 254 code units as
    /// entered, so no recorded contact reaches it.
    /// </summary>
    public const int ValueLength = 4 * 254;

    /// <summary>The longest normalized value: the length of Identity's own e-mail columns.</summary>
    public const int NormalizedValueLength = 256;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ContactRecord> builder)
    {
        builder.HasKey(contact => contact.Id);
        builder.Property(contact => contact.Id).ValueGeneratedNever();
        builder.Property(contact => contact.Kind).HasConversion(new ContactKindConverter()).HasMaxLength(ContactKindConverter.TokenLength);
        builder.Property(contact => contact.Value).HasMaxLength(ValueLength).IsRequired();
        builder.Property(contact => contact.NormalizedValue).HasMaxLength(NormalizedValueLength).IsRequired();

        builder.HasOne<AccountUser>().WithMany().HasForeignKey(contact => contact.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(contact => contact.NormalizedValue).IsUnique();
        builder.HasIndex(contact => contact.AccountId);
    }
}

/// <summary>
/// The kind of a contact as its token, <c>phone</c> or <c>email</c>, an explicit converter (sql.md
/// "Closed sets"): the token never depends on the enumeration's names or numbers.
/// </summary>
internal sealed class ContactKindConverter() : ValueConverter<ContactKind, string>(kind => ToToken(kind), token => FromToken(token))
{
    /// <summary>The longest token.</summary>
    public const int TokenLength = 5;

    /// <summary>The token of <paramref name="kind"/>.</summary>
    internal static string ToToken(ContactKind kind) => kind switch
    {
        ContactKind.Phone => "phone",
        ContactKind.Email => "email",
        _ => throw new InvalidOperationException($"The contact kind {kind} has no stored token."),
    };

    private static ContactKind FromToken(string token) => token switch
    {
        "phone" => ContactKind.Phone,
        "email" => ContactKind.Email,
        _ => throw new InvalidOperationException("A stored contact kind is not one of the tokens phone and email."),
    };
}
