using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SaasBtp.Identity.Adapters.AssistedPage;
using SaasBtp.Identity.Adapters.CheckPage;
using SaasBtp.Identity.Adapters.SignIn.Pages;
using SaasBtp.Identity.Adapters.StopPage;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// The identity host's pages, each state with fixed values, as the host serves them: the files under
/// <c>apps/web/e2e/identity-pages/</c>, which the web application's browser checks open (ADR-ARCH-091). A page, the stylesheet,
/// the stop page's script or a policy changed here alone fails, so that the browser checks always measure what the host serves.
/// After a change, <c>UPDATE_IDENTITY_PAGES=1</c> on this test writes the files again.
/// </summary>
public sealed partial class IdentityPagesFixtureTests
{
    private static readonly MessageSettings Settings =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.saasbtp.ci").Value;

    private static readonly DateTimeOffset At = new(2027, 1, 11, 11, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string Folder = typeof(IdentityPagesFixtureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "IdentityPagesPath").Value!;

    [Fact]
    public async Task ADR_ARCH_091_TheBrowserChecksOpenThePagesTheHostServes()
    {
        var token = TestContext.Current.CancellationToken;
        var files = await FilesAsync();
        if (Environment.GetEnvironmentVariable("UPDATE_IDENTITY_PAGES") == "1")
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
            Directory.CreateDirectory(Folder);
            foreach (var (name, content) in files)
                await File.WriteAllTextAsync(Path.Combine(Folder, name), content, token);
        }

        const string update = "run this test with UPDATE_IDENTITY_PAGES=1, then commit apps/web/e2e/identity-pages/";
        var committed = Directory.Exists(Folder) ? Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)!) : [];
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), committed.Order(StringComparer.Ordinal));
        foreach (var (name, content) in files)
            Assert.True(content == await File.ReadAllTextAsync(Path.Combine(Folder, name), token), $"{name} is not what the host serves: {update}.");
    }

    [Fact]
    public async Task ADR_ARCH_091_EachPageLoadsTheHostsStylesheetAndHasNoStyleOfItsOwn()
    {
        foreach (var (name, html) in (await FilesAsync()).Where(file => file.Key.EndsWith(".html", StringComparison.Ordinal)))
        {
            Assert.True(!OwnStyle().IsMatch(html), name);
            Assert.Equal(
                ["<link rel=\"icon\" href=\"/favicon.ico\" type=\"image/svg+xml\" />", "<link rel=\"stylesheet\" href=\"/pages.css\" />"],
                Link().Matches(html).Select(match => WebUtility.HtmlDecode(match.Value)));
        }
    }

    private static async Task<Dictionary<string, string>> FilesAsync()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var signIn = new RazorSignInPageRenderer(services, NullLoggerFactory.Instance);
        var check = new RazorCheckPageRenderer(services, NullLoggerFactory.Instance);
        var assisted = new RazorAssistedPageRenderer(services, NullLoggerFactory.Instance);

        const string contact = "awa@example.ci";
        const string masked = "a***@example.ci";
        SignInPage Contact(string? notice = null, DateTimeOffset? date = null) =>
            new SignInPage.Contact("flow", notice is null ? null : new Notice(notice, date), notice is null ? null : contact);

        (string Name, SignInPage Page)[] signInPages =
        [
            ("contact", Contact()),
            ("contact-refused", Contact(SignInPageTexts.NotUsable)),
            ("contact-wait", Contact(SignInPageTexts.TooManyRequests, At)),
            ("contact-stopped", Contact(StopPageTexts.Stopped)),
            ("contact-nothing-to-stop", Contact(StopPageTexts.NothingToStop)),
            ("code", new SignInPage.Code("flow", null)),
            ("code-refused", new SignInPage.Code("flow", new Notice(SignInPageTexts.WrongCode, null))),
            ("creation", new SignInPage.CreationQuestion("flow", "ticket", masked)),
            ("declined", new SignInPage.Declined("flow", masked)),
            ("suspended", new SignInPage.Suspended("flow", "ticket")),
            ("took-effect", new SignInPage.TookEffect("flow")),
            ("second-contact-offer", new SignInPage.SecondContactOffer("flow", "created", PhoneOnly: true)),
            ("second-contact", new SignInPage.SecondContact("flow", "created", null, null)),
            ("second-contact-refused", new SignInPage.SecondContact("flow", "created", new Notice(SignInPageTexts.HeldByAnother, null), contact)),
            ("second-code", new SignInPage.SecondCode("flow", "created", null)),
            ("second-code-refused", new SignInPage.SecondCode("flow", "created", new Notice(SignInPageTexts.WrongCode, null))),
            ("no-longer-valid", new SignInPage.NoLongerValid()),
        ];
        (string Name, CheckPageAnswer.Page Page)[] checkPages =
        [
            ("check", new CheckPageAnswer.Page("saasbtp-web", "https://app.example.test/check", "site-key", CheckFailed: false)),
            ("check-refused", new CheckPageAnswer.Page("saasbtp-web", "https://app.example.test/check", "site-key", CheckFailed: true)),
        ];
        (string Name, ConfirmAssistedRequestOutcome? Outcome)[] assistedPages =
        [
            ("assisted", null),
            ("assisted-refused", new ConfirmAssistedRequestOutcome.Wrong()),
            ("assisted-expired", new ConfirmAssistedRequestOutcome.Expired()),
            ("assisted-locked", new ConfirmAssistedRequestOutcome.Locked(At)),
            ("assisted-new-contact-refused", new ConfirmAssistedRequestOutcome.NewContactRefused()),
            ("assisted-recorded", new ConfirmAssistedRequestOutcome.Recorded()),
        ];

        List<(string Name, string Path, string Policy, string Html)> pages = [];
        foreach (var (name, page) in signInPages)
        {
            var answer = new SignInPageAnswer(page, [KeyValuePair.Create("client_id", "saasbtp-field"), KeyValuePair.Create("state", "state")], Settings, "site-key");
            pages.Add((name, SignInPagesEndpoint.Path, SignInPagesEndpoint.ContentSecurityPolicy, await signIn.RenderAsync(answer, SignInPagesEndpoint.Path)));
        }

        foreach (var (name, page) in checkPages)
            pages.Add((name, CheckPageEndpoint.Path, CheckPageEndpoint.ContentSecurityPolicy, await check.RenderAsync(page, CheckPageEndpoint.Path)));
        pages.Add(("stop", StopPageEndpoint.Path, HardenedEndpoint.PagePolicy, await new RazorStopPageRenderer(services, NullLoggerFactory.Instance).RenderAsync()));
        foreach (var (name, outcome) in assistedPages)
            pages.Add((name, RequestAssistedRecoveryHandler.RequesterPath, HardenedEndpoint.PagePolicy, await assisted.RenderAsync(outcome, outcome is null ? null : contact)));

        var files = pages.ToDictionary(page => page.Name + ".html", page => page.Html);
        files["pages.css"] = Encoding.UTF8.GetString(PageStylesheet.Bytes);
        files["stop-page.js"] = Encoding.UTF8.GetString(StopPageScript.Bytes);
        files["pages.json"] = JsonSerializer.Serialize(pages.Select(page => new { name = page.Name, path = page.Path, contentSecurityPolicy = page.Policy }), Json) + "\n";
        return files;
    }

    [GeneratedRegex(@"<style|\sstyle\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex OwnStyle();

    [GeneratedRegex("<link[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Link();
}
