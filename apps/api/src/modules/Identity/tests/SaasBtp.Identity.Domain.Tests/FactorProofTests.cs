using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Factors;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// A proof of the stronger factor (contract.md §2, "Factor proof"; ADR-ARCH-048 decision 6; INV-ACCESS-11 level
/// 2): granted to a session for one named operation and its target, valid 5 minutes, used once.
/// </summary>
public sealed class FactorProofTests
{
    private static readonly DateTimeOffset ProvedAt = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private static readonly AccountId Awa = new(Guid.Parse("0193b7a0-0000-7000-8000-000000000001"));

    private static readonly Guid Session = Guid.Parse("0193b7a0-0000-7000-8000-0000000000a1");

    private static readonly Guid OtherSession = Guid.Parse("0193b7a0-0000-7000-8000-0000000000a2");

    private static readonly Contact P1 = Read("+225 07 47 31 84 32");

    private static readonly Contact E1 = Read("Awa.Kone@Example.com");

    [Fact]
    public void INV_ACCESS_11_AProofServesOnlyItsSessionItsOperationAndItsTarget()
    {
        var proof = FactorProof.Grant(Awa, Session, FactorOperation.AddContact, E1, ProvedAt);
        var now = ProvedAt.AddMinutes(1);

        Assert.True(proof.Serves(Session, FactorOperation.AddContact, Read("awa.kone@EXAMPLE.com"), now));
        Assert.False(proof.Serves(OtherSession, FactorOperation.AddContact, E1, now));
        Assert.False(proof.Serves(Session, FactorOperation.RemoveContact, E1, now));
        Assert.False(proof.Serves(Session, FactorOperation.ChangeContact, E1, now));
        Assert.False(proof.Serves(Session, FactorOperation.AddContact, P1, now));
        Assert.False(proof.Serves(Session, FactorOperation.AddContact, null, now));
    }

    [Fact]
    public void INV_ACCESS_11_AProofIsUsedOnceAndThenServesNothing()
    {
        var proof = FactorProof.Grant(Awa, Session, FactorOperation.RemoveContact, P1, ProvedAt);
        var usedAt = ProvedAt.AddMinutes(2);

        proof.Use(usedAt);

        Assert.Equal(usedAt, proof.UsedAt);
        Assert.False(proof.Serves(Session, FactorOperation.RemoveContact, P1, usedAt));
        Assert.Throws<InvalidOperationException>(() => proof.Use(usedAt.AddSeconds(1)));
        Assert.Equal(usedAt, proof.UsedAt);
    }

    [Fact]
    public void INV_ACCESS_11_AProofIsVoidFiveMinutesAfterItWasGranted()
    {
        var proof = FactorProof.Grant(Awa, Session, FactorOperation.ChangeContact, E1, ProvedAt);

        Assert.Equal(ProvedAt + TimeSpan.FromMinutes(5), proof.ExpiresAt);
        Assert.True(proof.Serves(Session, FactorOperation.ChangeContact, E1, proof.ExpiresAt.AddTicks(-1)));
        Assert.False(proof.Serves(Session, FactorOperation.ChangeContact, E1, proof.ExpiresAt));
        Assert.Throws<InvalidOperationException>(() => proof.Use(proof.ExpiresAt));
    }

    [Fact]
    public void AnOperationWithoutATargetIsServedOnlyWithoutOne()
    {
        var proof = FactorProof.Grant(Awa, Session, FactorOperation.RemoveFactor, null, ProvedAt);

        Assert.True(proof.Serves(Session, FactorOperation.RemoveFactor, null, ProvedAt));
        Assert.False(proof.Serves(Session, FactorOperation.RemoveFactor, P1, ProvedAt));
    }

    [Theory]
    [InlineData("addContact", FactorOperation.AddContact, FactorTarget.Required)]
    [InlineData("removeContact", FactorOperation.RemoveContact, FactorTarget.Required)]
    [InlineData("changeContact", FactorOperation.ChangeContact, FactorTarget.Required)]
    [InlineData("replaceFactor", FactorOperation.ReplaceFactor, FactorTarget.None)]
    [InlineData("removeFactor", FactorOperation.RemoveFactor, FactorTarget.None)]
    [InlineData("requestRecovery", FactorOperation.RequestRecovery, FactorTarget.Optional)]
    public void TheSixOperationsOfTheContractAreReadByTheirNames(string name, FactorOperation operation, FactorTarget target)
    {
        Assert.True(FactorOperations.TryParse(name, out var read));
        Assert.Equal(operation, read);
        Assert.Equal(name, FactorOperations.NameOf(operation));
        Assert.Equal(target, FactorOperations.TargetOf(operation));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AddContact")]
    [InlineData("signIn")]
    [InlineData("0")]
    public void AnyOtherNameIsNoOperation(string? name) => Assert.False(FactorOperations.TryParse(name, out _));

    [Theory]
    [InlineData("123456789012", true)]
    [InlineData("000000000000", true)]
    [InlineData("12345678901", false)]
    [InlineData("1234567890123", false)]
    [InlineData("1234 5678 9012", false)]
    [InlineData("12345678901a", false)]
    [InlineData("１２３４５６７８９０１２", false)]
    [InlineData(null, false)]
    public void AFactorCodeIsTwelveAsciiDigits(string? code, bool wellFormed) => Assert.Equal(wellFormed, FactorCode.IsWellFormed(code));

    private static Contact Read(string value) => Readers.InStaging().Read(value).Value;
}
