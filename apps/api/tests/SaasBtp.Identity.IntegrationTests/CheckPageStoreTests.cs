namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The Turnstile check page against the OAuth redirect URIs the store holds (#317; ADR-ARCH-059 decision 7, "a return
/// URI of the client other than its OAuth redirect URI"): a client an earlier start wrote stays in the store once its
/// settings are removed (<c>WebClientRegistration</c>), so its redirect URI is still effective and the settings alone
/// do not name it. The page compares the return URI with the store's too, on the real host and a migrated database.
/// </summary>
public sealed class CheckPageStoreTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private const string WebReturn = "https://app.example.test/contacts/check";

    private const string StoredRedirectUriRefused =
        "Check page: a return URI of the setting CheckPage:ReturnUris is an OAuth redirect URI held in the store and is never accepted";

    [Fact]
    public async Task ADR_ARCH_059_Decision7_ARedirectUriTheStoreStillHoldsIsRefusedOnceItsSettingsAreRemoved()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        // An earlier start writes saasbtp-web with its redirect URI.
        var first = HostSettings.Valid();
        first[HostSettings.ConnectionString] = database.Migrated.Database.IdentityConnectionString;
        using (var earlier = await IsolatedHost.StartAsync("Development", timeout.Token, first))
        {
            await earlier.ReadUntilEachAsync(timeout.Token, HostSettings.FieldClientRegistered, HostSettings.WebClientRegistered);
        }

        // The next start has no web client settings, and the old redirect URI configured as a check-page return URI.
        var next = HostSettings.Valid();
        next.Remove(HostSettings.WebRedirectUriSetting);
        next.Remove(HostSettings.WebPublicKey);
        next[HostSettings.ConnectionString] = database.Migrated.Database.IdentityConnectionString;
        next["Turnstile__SiteKey"] = "0x4AAAAAAAchecksitekey";
        next["CheckPage__ReturnUris__0__ClientId"] = "saasbtp-web";
        next["CheckPage__ReturnUris__0__Uri"] = HostSettings.WebRedirectUri;
        next["CheckPage__ReturnUris__1__ClientId"] = "saasbtp-web";
        next["CheckPage__ReturnUris__1__Uri"] = WebReturn;
        using var host = await IsolatedHost.StartAsync("Development", timeout.Token, next);
        await host.ReadUntilEachAsync(timeout.Token, HostSettings.FieldClientRegistered, HostSettings.WebClientNotConfigured);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = host.Address };
        var token = $"0.check-{Guid.NewGuid():N}";
        var redirect = $"client_id=saasbtp-web&return_uri={Uri.EscapeDataString(HostSettings.WebRedirectUri)}";

        using var get = await client.GetAsync($"/check?{redirect}", timeout.Token);
        using var post = await client.PostAsync(
            "/check", new StringContent($"{redirect}&cf-turnstile-response={token}", Encoding.UTF8, "application/x-www-form-urlencoded"), timeout.Token);
        using var other = await client.PostAsync(
            "/check",
            new StringContent(
                $"client_id=saasbtp-web&return_uri={Uri.EscapeDataString(WebReturn)}&cf-turnstile-response={token}", Encoding.UTF8, "application/x-www-form-urlencoded"),
            timeout.Token);

        foreach (var answer in new[] { get, post })
        {
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.Empty(await answer.Content.ReadAsStringAsync(timeout.Token));
            Assert.Null(answer.Headers.Location);
        }

        Assert.Equal(HttpStatusCode.SeeOther, other.StatusCode);
        Assert.Equal(WebReturn + "#token=" + token, other.Headers.Location?.OriginalString);
        await host.ReadUntilAsync(entry => IsolatedHost.HasMessage(entry, StoredRedirectUriRefused), timeout.Token);
    }
}
