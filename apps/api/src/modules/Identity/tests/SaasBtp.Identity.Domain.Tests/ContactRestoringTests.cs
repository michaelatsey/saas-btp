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

    /// <summary>Looked for by someone who types it (#286), it is read however it is written, and no new account accepts it.</summary>
    [Theory]
    [InlineData("+33612345678")]
    [InlineData(" +33 6 12 34 56 78 ")]
    [InlineData("0033 6.12-34(56)78")]
    public void AHeldNumberOfACountryNoLongerOnTheListIsReadAsHeld(string written)
    {
        var reader = Readers.InProduction();
        Assert.True(reader.Read(written).IsFailure);

        var held = reader.ReadHeld(written).Value;

        Assert.Equal(Readers.InStaging().Read("+33612345678").Value, held);
        Assert.Throws<ArgumentException>(() => Account.Create(held, Creator, Clock));
    }

    [Theory]
    [InlineData("0747318432", "+2250747318432")]
    [InlineData(" Awa.Kone@Example.com", "Awa.Kone@Example.com")]
    public void AnyOtherContactIsReadAsHeldAsReadDoes(string written, string value)
    {
        var read = Readers.InProduction().ReadHeld(written).Value;

        Assert.Equal((value, Readers.InProduction().Read(written).Value), (read.Value, read));
        Assert.True(Account.Create(read, Creator, Clock).IsNew);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("+33 6 12")]
    [InlineData("+33612345678 ext 5")]
    [InlineData("call +33612345678")]
    [InlineData("a <awa@example.com>")]
    public void WhatIsNoContactIsNotReadAsHeld(string? written) =>
        Assert.Equal(ContactErrors.NotUsable, Readers.InProduction().ReadHeld(written).Error);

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

    /// <summary>
    /// An address over 254 code units as entered is never recorded (ADR-ARCH-067), though its
    /// normalized value is short enough.
    /// </summary>
    [Fact]
    public void AStoredAddressOverTheBoundIsRefused()
    {
        var value = $"awa@{string.Concat(Enumerable.Repeat("e\u0301", 125))}.ci";
        Assert.True(value.Length > 254);

        var refusal = Assert.Throws<InvalidOperationException>(() =>
            Readers.InProduction().Restore(ContactKind.Email, value, value.Normalize().ToUpperInvariant()));

        // The reader's own refusal, not the normalizer's, which is of the same type.
        Assert.Contains("is not one the contact reader records", refusal.Message, StringComparison.Ordinal);
    }
}
