using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The secret of a stop link (ADR-ARCH-049 decision 3, ADR-ARCH-077): 128 bits in 22 characters of unpadded
/// base64url, a new one at each draw, kept as its SHA-256 and never printed.
/// </summary>
public sealed class StopSecretTests
{
    [Fact]
    public void ADR_ARCH_049_Decision3_ADrawIs128BitsInUnpaddedBase64Url()
    {
        var secret = StopSecret.Draw();

        Assert.Matches("^[A-Za-z0-9_-]{22}$", secret.Text);
        Assert.Equal(16, Base64Url.DecodeFromChars(secret.Text).Length);
    }

    [Fact]
    public void ADR_ARCH_077_EachDrawIsANewSecret()
    {
        var drawn = Enumerable.Range(0, 1_000).Select(_ => StopSecret.Draw()).ToList();

        Assert.Equal(drawn.Count, drawn.Select(secret => secret.Text).Distinct(StringComparer.Ordinal).Count());
        Assert.NotEqual(drawn[0], drawn[1]);
    }

    [Fact]
    public void ADR_ARCH_049_Decision3_ItsHashIsTheSha256OfTheSecretAsWritten()
    {
        var secret = StopSecret.Draw();

        Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes(secret.Text)), secret.Sha256());
    }

    [Fact]
    public void ADR_ARCH_057_Decision10_ItIsNeverPrinted() => Assert.Equal("***", StopSecret.Draw().ToString());
}
