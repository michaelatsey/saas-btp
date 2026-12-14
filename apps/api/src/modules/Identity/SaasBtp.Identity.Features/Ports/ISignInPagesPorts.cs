using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.WithCode;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The authorization request the sign-in pages run in (#318; ADR-ARCH-059 decision 4): what OpenIddict
/// validated for the current request, and the sign-in on OpenIddict's server. A port of the Features
/// project, since the pages' handler references neither ASP.NET Core nor OpenIddict (ADR-ARCH-034 decision 1);
/// the Adapters implement it over the current request.
/// </summary>
internal interface IAuthorizationPass
{
    /// <summary>
    /// The OAuth parameters of the authorization request OpenIddict extracted and validated for the current
    /// request, one entry per value, the pages' own fields already removed.
    /// </summary>
    /// <returns>The parameters, in the order OpenIddict holds them.</returns>
    IReadOnlyList<KeyValuePair<string, string>> Parameters();

    /// <summary>
    /// Signs in with <paramref name="contact"/> and <paramref name="code"/>: when the person is signed in,
    /// signs the session's principal in to OpenIddict's server, which answers the redirect with the
    /// authorization code; otherwise gives the answer.
    /// </summary>
    /// <param name="contact">The flow's contact, as recorded.</param>
    /// <param name="code">The code as entered.</param>
    /// <param name="issuedAt">The sending instant of the code the flow was issued for.</param>
    /// <param name="answer">The answer to the creation question, when it was asked.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Null when the person was signed in, the outcome otherwise.</returns>
    Task<SignInWithCodeOutcome?> SignInAsync(
        string contact, string? code, DateTimeOffset issuedAt, CreationAnswer answer, CancellationToken cancellationToken);
}

/// <summary>
/// The values the sign-in pages give the browser and read back (#318): the <c>flow</c>, which binds each
/// step to the authorization request and, once a code is requested, to its contact and the code's
/// issuance; and the creation question's <c>ticket</c>. Its adapter holds the host's keys, in memory.
/// </summary>
internal interface ISignInFlowProtection
{
    /// <summary>The value of <paramref name="flow"/> for the request whose parameters are <paramref name="parameters"/>.</summary>
    string Protect(SignInFlow flow, IReadOnlyList<KeyValuePair<string, string>> parameters);

    /// <summary>The flow <paramref name="value"/> carries, or null when it was not made for <paramref name="parameters"/> by this host.</summary>
    SignInFlow? Read(string? value, IReadOnlyList<KeyValuePair<string, string>> parameters);

    /// <summary>The ticket of <paramref name="ticket"/>, encrypted, bound to <paramref name="flow"/>.</summary>
    string ProtectTicket(SignInTicket ticket, string flow);

    /// <summary>The ticket <paramref name="value"/> carries, or null when it was not made for <paramref name="flow"/> by this host.</summary>
    SignInTicket? ReadTicket(string? value, string flow);
}

/// <summary>The Turnstile widget's site key (ADR-ARCH-059 decision 7), not a secret: <c>Turnstile:SiteKey</c>.</summary>
internal interface ITurnstileWidget
{
    /// <summary>The site key, or null when it is not set.</summary>
    string? SiteKey { get; }
}

/// <summary>What a <c>flow</c> value carries (#318).</summary>
/// <param name="OpenedAt">When the authorization request was first shown its contact step.</param>
/// <param name="Contact">The contact a code was requested for, as recorded, or null before.</param>
/// <param name="IssuedAt">That code's sending instant, or null before.</param>
internal sealed record SignInFlow(DateTimeOffset OpenedAt, string? Contact, DateTimeOffset? IssuedAt)
{
    /// <summary>How long a flow lasts before its code is requested (ADR-ARCH-059 decision 4, "What stays open").</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>How long a code is valid (ADR-ARCH-046 decision 2).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Whether it carries a contact and its code's issuance.</summary>
    public bool IsBound => Contact is not null && IssuedAt is not null;

    /// <summary>Whether a code may still be requested under it: within its first 30 minutes.</summary>
    public bool AcceptsRequestsAt(DateTimeOffset now) => now < OpenedAt + Lifetime;

    /// <summary>Whether its code may still be entered: until the later of its 30 minutes and the code's 10.</summary>
    public bool AcceptsCodesAt(DateTimeOffset now) =>
        AcceptsRequestsAt(now) || (IssuedAt is { } issued && now < issued + CodeLifetime);

    /// <summary>The same flow, its contact and issuance dropped.</summary>
    public SignInFlow Unbound() => this with { Contact = null, IssuedAt = null };
}

/// <summary>What a creation question's <c>ticket</c> carries (#318): the code entered, and when the question was asked.</summary>
internal sealed record SignInTicket(string Code, DateTimeOffset AskedAt);

/// <summary>
/// The sign-in pages' rendering (#318): the HTML document of a page the handler answered. A port of the
/// Features project, whose types are internal: the Adapters implement it over the Razor components of the
/// module's Pages project (ADR-ARCH-071), each value encoded.
/// </summary>
internal interface ISignInPageRenderer
{
    /// <summary>The document of <paramref name="answer"/>'s page, whose forms post to <paramref name="action"/>.</summary>
    /// <param name="answer">A page to render: neither <see cref="SignInPage.SignedIn"/> nor <see cref="SignInPage.Failed"/>.</param>
    /// <param name="action">The path the forms post to.</param>
    /// <returns>The document.</returns>
    Task<string> RenderAsync(SignInPageAnswer answer, string action);
}
