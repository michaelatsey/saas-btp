using SaasBtp.Identity.Server;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The proof the web application signs is the one the host accepts (ADR-ARCH-086 decision 1): a proof its own code
/// made, <c>apps/web/tests/support/client-address-proof.json</c>, against the host's check. The web suite
/// (<c>tests/server/client-address-proof.test.ts</c>) holds the same file to the code that made it.
/// </summary>
public sealed class ClientAddressProofFixtureTests
{
    [Fact]
    public async Task ADR_ARCH_086_Decision1_AProofTheWebApplicationMadeIsAcceptedForItsTokenOnly()
    {
        var path = typeof(ClientAddressProofFixtureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "ClientAddressProofPath").Value!;
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        string Text(string name) => fixture.RootElement.GetProperty(name).GetString()!;
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(fixture.RootElement.GetProperty("issuedAt").GetInt64());
        var check = new ClientAddressProof(
            Options.Create(new WebClientOptions { PublicKey = Text("publicKey") }),
            new Settled<OpenIddictServerOptions>(new() { Issuer = new Uri(Text("identityBaseUrl")) }),
            new SignInCodeRequestTests.SettableClock(issuedAt));
        var proof = $"{Text("protected")}.{Text("payload")}.{Text("signature")}";

        Assert.Equal((IPAddress.Parse(Text("clientAddress")), null), await check.ReadAsync(proof, Text("boundTo")));
        Assert.Equal((null, "client address proof of another token"), await check.ReadAsync(proof, "another"));
    }

    private sealed class Settled<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
