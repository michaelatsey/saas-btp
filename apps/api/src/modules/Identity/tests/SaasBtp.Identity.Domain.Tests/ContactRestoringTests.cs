using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The reading of a contact Identity holds (<see cref="ContactReader.Restore"/>): what
/// <see cref="ContactReader.Read"/> recorded comes back equal, and marked as rebuilt from storage,
/// which <see cref="Account.Create"/> refuses; a stored value <see cref="ContactReader.Read"/>
/// never records is refused.
/// </summary>
public sealed class ContactRestoringTests
{
    private static readonly Actor Creator = new("contact-restoring-tests");

    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("+225 07 47 31 84 32")]
    [InlineData("  Awa.Kone@Example.com ")]
    public void RestoreGivesBackWhatReadRecorded(string written)
    {
        var reader = Readers.InProduction();
        var read = reader.Read(written).Value;

        var restored = reader.Restore(read.Kind, read.Value, read.NormalizedValue);

        Assert.Equal(read, restored);
        Assert.Equal(read.Kind, restored.Kind);
        Assert.Equal(read.Value, restored.Value);
        Assert.Equal(read.NormalizedValue, restored.NormalizedValue);

        // Marked as rebuilt from storage, observed through the public surface: the mark is internal
        // (ADR-ARCH-034 decision 2).
        Assert.Throws<ArgumentException>(() => Account.Create(restored, Creator, Clock));
        Assert.True(Account.Create(read, Creator, Clock).IsNew);
    }

    /// <summary>A held number of a country later removed from the destination list still loads.</summary>
    [Fact]
    public void AHeldNumberOfACountryNoLongerOnTheListIsRestored()
    {
        var held = Readers.InStaging().Read("+33 6 12 34 56 78").Value;

        var restored = Readers.InProduction().Restore(held.Kind, held.Value, held.NormalizedValue);

        Assert.Equal(held, restored);
        Assert.Equal("+33612345678", restored.Value);
    }

    [Theory]
    [InlineData(ContactKind.Phone, "+225 07 47 31 84 32", "+225 07 47 31 84 32")]
    [InlineData(ContactKind.Phone, "0747318432", "0747318432")]
    [InlineData(ContactKind.Phone, "+2250747318432", "+2250505050505")]
    [InlineData(ContactKind.Phone, "+2250747318432 ext 5", "+2250747318432 ext 5")]
    [InlineData(ContactKind.Phone, "awa@example.com", "AWA@EXAMPLE.COM")]
    [InlineData(ContactKind.Email, "Awa@Example.com", "AWA@EXAMPLE.ORG")]
    [InlineData(ContactKind.Email, " awa@example.com", "AWA@EXAMPLE.COM")]
    [InlineData(ContactKind.Email, "+2250747318432", "+2250747318432")]
    [InlineData((ContactKind)0, "+2250747318432", "+2250747318432")]
    public void AStoredValueReadNeverRecordsIsRefused(ContactKind kind, string value, string normalizedValue)
    {
        Assert.Throws<InvalidOperationException>(() => Readers.InProduction().Restore(kind, value, normalizedValue));
    }
}
