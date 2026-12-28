using System.Net.Http.Headers;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The stylesheet, the icon and the fonts of the identity host's pages, served from its own origin (ADR-ARCH-091, ADR-ARCH-092):
/// anonymous, with no cookie, kept by the browser only as long as the host says that they have not changed, a font for a week.
/// </summary>
public sealed class PageAssetsTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    [Theory]
    [InlineData("/pages.css", "text/css; charset=utf-8", "no-cache")]
    [InlineData("/favicon.ico", "image/svg+xml", "no-cache")]
    [InlineData("/fonts/dm-sans.woff2", "font/woff2", "public, max-age=604800")]
    [InlineData("/fonts/instrument-sans.woff2", "font/woff2", "public, max-age=604800")]
    public async Task ADR_ARCH_091_TheAssetIsServedAndAskedForAgainOnlyOnceChanged(string path, string type, string cache)
    {
        await using var person = await PersonRequests.StartAsync(database);
        var token = TestContext.Current.CancellationToken;

        using var first = await person.Client.GetAsync(new Uri(path, UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(type, first.Content.Headers.ContentType!.ToString());
        Assert.NotEmpty(await first.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("nosniff", first.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(cache, first.Headers.CacheControl!.ToString());
        Assert.False(first.Headers.Contains("Set-Cookie"));

        using var again = new HttpRequestMessage(HttpMethod.Get, path);
        again.Headers.IfNoneMatch.Add(Assert.IsType<EntityTagHeaderValue>(first.Headers.ETag));
        using var unchanged = await person.Client.SendAsync(again, token);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync(token));
    }
}
