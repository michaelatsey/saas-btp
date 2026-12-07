using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Codes;

/// <summary>
/// The code hasher the module registers, over Identity's password hasher (ADR-ARCH-042 decision 2): a
/// salted hash, never the code, that matches its code and no other (ADR-ARCH-046 decision 3). It needs no
/// database: the connection string names a server that does not exist.
/// </summary>
public sealed class PasswordCodeHasherTests
{
    [Fact]
    public async Task ADR_ARCH_042_ACodeIsHashedSaltedByIdentitysHasherAndMatchesOnlyItself()
    {
        await using var module = ModuleServices.Start("Host=code-hasher-tests.invalid;Database=none");
        await using var scope = module.Scope();
        var hasher = scope.ServiceProvider.GetRequiredService<ICodeHasher>();

        var first = hasher.Hash("12345678");
        var second = hasher.Hash("12345678");

        Assert.NotEqual(first, second);
        Assert.DoesNotContain("12345678", first, StringComparison.Ordinal);
        Assert.Equal(1, Convert.FromBase64String(first)[0]); // Identity's V3 format marker
        Assert.Equal(Adapters.Persistence.CodeChallenges.CodeChallengeConfiguration.HashLength, first.Length);
        Assert.True(hasher.Matches(first, "12345678"));
        Assert.True(hasher.Matches(second, "12345678"));
        Assert.False(hasher.Matches(first, "12345679"));
        Assert.False(hasher.Matches(first, "87654321"));
    }
}
