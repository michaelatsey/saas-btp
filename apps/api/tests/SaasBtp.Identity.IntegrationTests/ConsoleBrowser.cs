using System.Net.Http.Headers;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// A browser of the operator console for the tests (#285): it keeps the cookies the host sets, as a browser on
/// the host's https origin does, and drives the enrolment and the sign-in with a <see cref="TestAuthenticator"/>.
/// </summary>
internal sealed class ConsoleBrowser(HttpClient client)
{
    public const string Session = "__Host-console";

    public const string Ceremony = "__Host-console-passkey";

    /// <summary>The cookies held, by name.</summary>
    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates an operator account with the module's entry point, as the host's command does, and returns its
    /// identifier and its enrolment secret, read from the link's fragment.
    /// </summary>
    public static async Task<(Guid Account, string Secret, string Link)> CreateOperatorAsync(
        IServiceProvider services, string superuserConnectionString, string displayName)
    {
        var link = await IdentityModule.CreateOperatorAsync(services, displayName, TestContext.Current.CancellationToken);
        Assert.StartsWith(TestAuthenticator.Origin + "/console/enrol#", link, StringComparison.Ordinal);
        var secret = link[(link.IndexOf('#', StringComparison.Ordinal) + 1)..];
        await using var connection = new NpgsqlConnection(superuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select user_id from identity.account_claims where claim_type = 'display_name' and claim_value = @name", connection);
        command.Parameters.AddWithValue("name", displayName);
        var account = (Guid)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        return (account, secret, link);
    }

    /// <summary>Enrols the authenticator's passkey with the secret: the answer of the enrolment's post.</summary>
    public async Task<ConsoleAnswer> EnrolAsync(TestAuthenticator authenticator, string secret)
    {
        var options = await PostAsync("/console/enrol/options", JsonSerializer.Serialize(new { secret }));
        if (options.Status != HttpStatusCode.OK)
            return options;
        return await PostAsync("/console/enrol", $$"""{"secret":{{JsonSerializer.Serialize(secret)}},"credential":{{authenticator.Create(options.Body)}}}""");
    }

    /// <summary>Signs in with the authenticator: the answer of the sign-in's post.</summary>
    public async Task<ConsoleAnswer> SignInAsync(TestAuthenticator authenticator, bool wrongSignature = false)
    {
        var options = await PostAsync("/console/sign-in/options", "{}");
        Assert.Equal(HttpStatusCode.OK, options.Status);
        return await PostAsync("/console/sign-in", authenticator.Get(options.Body, wrongSignature));
    }

    public Task<ConsoleAnswer> PostAsync(string path, string json, bool withCookies = true) =>
        SendAsync(HttpMethod.Post, path, json, withCookies);

    public Task<ConsoleAnswer> GetAsync(string path, bool withCookies = true) =>
        SendAsync(HttpMethod.Get, path, null, withCookies);

    /// <summary>The <c>Cookie</c> header of the cookies held.</summary>
    public string CookieHeader => string.Join("; ", Cookies.Select(cookie => $"{cookie.Key}={cookie.Value}"));

    private async Task<ConsoleAnswer> SendAsync(HttpMethod method, string path, string? json, bool withCookies)
    {
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("Origin", TestAuthenticator.Origin);
        if (withCookies && Cookies.Count > 0)
            request.Headers.TryAddWithoutValidation("Cookie", CookieHeader);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : [];
        foreach (var setCookie in setCookies)
        {
            var pair = setCookie.Split(';')[0];
            var (name, value) = (pair[..pair.IndexOf('=', StringComparison.Ordinal)], pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..]);
            if (value.Length == 0 || setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                Cookies.Remove(name);
            else
                Cookies[name] = value;
        }

        return new ConsoleAnswer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            setCookies,
            response.Headers,
            response.Content.Headers);
    }
}

/// <summary>A console answer: its status, body, <c>Set-Cookie</c> headers and headers.</summary>
internal sealed record ConsoleAnswer(
    HttpStatusCode Status, string Body, IReadOnlyList<string> SetCookies, HttpResponseHeaders Headers, HttpContentHeaders ContentHeaders)
{
    /// <summary>The <c>Set-Cookie</c> header of the cookie named, or null.</summary>
    public string? SetCookie(string name) =>
        SetCookies.SingleOrDefault(header => header.StartsWith(name + "=", StringComparison.Ordinal));

    /// <summary>A refusal: 401 with no body and no cookie of the console's session.</summary>
    public void AssertRefused()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, Status);
        Assert.Empty(Body);
        Assert.Null(SetCookie(ConsoleBrowser.Session));
    }
}
