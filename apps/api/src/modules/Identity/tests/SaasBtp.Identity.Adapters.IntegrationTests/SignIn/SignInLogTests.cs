using SaasBtp.Identity.Features.SignIn.WithCode;
using static SaasBtp.Identity.Adapters.IntegrationTests.SignIn.SignInRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>
/// contract.md §6 over the module's sign-in: no token, no code and no unmasked contact in any log event, in
/// its message, its properties or its exception, every category at every level but OpenIddict's, which the
/// identity host never logs below <c>Debug</c> (its <c>TokenLogFloor</c>).
/// </summary>
[Collection(AuthorizationCodes.Name)]
public sealed class SignInLogTests(IdentityDatabase database)
{
    [Fact]
    public async Task NoTokenNoCodeAndNoContactIsWrittenToALog()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await SignInServer.StartAsync(database, logs: logs);
        var contact = NewEmail();
        var code = await server.SendCodeAsync(contact);
        var wrong = code == "12345678" ? "87654321" : "12345678";

        await server.AuthorizeAsync(contact, wrong);
        await server.AuthorizeAsync(contact, code);
        var created = await server.AuthorizeAsync(contact, code, CreationAnswer.Confirm);
        await server.AuthorizeAsync(contact, code);
        (await server.ExchangeAsync(created.Code, null)).AssertRefused("invalid_request");
        (await server.ExchangeAsync(created.Code, new string('a', 43))).AssertRefused("invalid_grant");
        var tokens = await server.ExchangeAsync(created.Code, created.Verifier);
        (await server.ExchangeAsync(created.Code, created.Verifier)).AssertRefused("invalid_grant");

        var failing = NewEmail();
        var unused = await server.SendCodeAsync(failing);
        server.BeforeCommit = _ => throw new InvalidOperationException("The request fails.");
        await server.AuthorizeAsync(failing, unused, CreationAnswer.Confirm);

        Assert.Contains(logs.Entries, entry => entry.Category.StartsWith("OpenIddict.Server", StringComparison.Ordinal));
        Assert.Contains(logs.Entries, entry => entry.Category == typeof(SignInWithCodeHandler).FullName);
        string[] secrets =
        [
            code, wrong, unused, created.Code, tokens.AccessToken, tokens.RefreshToken,
            contact, contact.ToUpperInvariant(), failing, failing.ToUpperInvariant(),
        ];
        foreach (var entry in logs.Entries)
        {
            var texts = entry.State.Select(pair => pair.Value).Append(entry.Message).Append(entry.Exception);
            foreach (var text in texts.OfType<string>())
                Assert.DoesNotContain(secrets, secret => text.Contains(secret, StringComparison.Ordinal));
        }
    }
}
