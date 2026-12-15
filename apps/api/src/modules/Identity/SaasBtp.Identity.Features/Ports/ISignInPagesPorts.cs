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
    /// <returns>
    /// <see cref="SignInPass.SignedIn"/> when the person was signed in to an account that held the contact;
    /// <see cref="SignInPass.Created"/> when the sign-in created the account: its creation authorization is
    /// made and nothing is signed in to OpenIddict yet (#319); the outcome otherwise.
    /// </returns>
    Task<SignInPass> SignInAsync(
        string contact, string? code, DateTimeOffset issuedAt, CreationAnswer answer, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the creation authorization of <paramref name="person"/> is still open: valid, and the account's,
    /// read without a lock, before any step after a creation reaches a handler (#319, ADR-ARCH-073).
    /// </summary>
    /// <param name="person">The account created and its creation authorization.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Whether it is open.</returns>
    Task<bool> IsCreationOpenAsync(SignedInPerson person, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the creation flow of <paramref name="person"/> (#319, ADR-ARCH-073): the account's row held, the
    /// creation authorization held <c>for update</c> and checked (valid, the account's, the request's client,
    /// created less than <see cref="SignInFlow.Lifetime"/> ago), revoked, then the session's authorization
    /// created as a sign-in creates it and its principal signed in to OpenIddict's server, which answers the
    /// redirect with the authorization code.
    /// </summary>
    /// <param name="person">The account created and its creation authorization.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Whether the person was signed in; false when the creation authorization is no longer open.</returns>
    Task<bool> CompleteCreationAsync(SignedInPerson person, CancellationToken cancellationToken);
}

/// <summary>What a code entered on the pages comes to, through <see cref="IAuthorizationPass.SignInAsync"/>.</summary>
internal abstract record SignInPass
{
    private SignInPass()
    {
    }

    /// <summary>Signed in to the account that held the contact: OpenIddict's server answered the redirect.</summary>
    internal sealed record SignedIn : SignInPass
    {
        public static readonly SignedIn Instance = new();

        private SignedIn()
        {
        }
    }

    /// <summary>The account was created; its creation authorization is the person's session until the redirect.</summary>
    /// <param name="Person">The account created and its creation authorization.</param>
    internal sealed record Created(SignedInPerson Person) : SignInPass;

    /// <summary>Nobody is signed in: the sign-in's answer.</summary>
    /// <param name="Outcome">The outcome, never <see cref="SignInWithCodeOutcome.SignedIn"/>.</param>
    internal sealed record Answered(SignInWithCodeOutcome Outcome) : SignInPass;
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

    /// <summary>The <c>created</c> value of <paramref name="creation"/>, encrypted, bound to <paramref name="flow"/> (#319).</summary>
    string ProtectCreation(SignInCreation creation, string flow);

    /// <summary>The creation <paramref name="value"/> carries, or null when it was not made for <paramref name="flow"/> by this host.</summary>
    SignInCreation? ReadCreation(string? value, string flow);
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
/// What a <c>created</c> value carries (#319, ADR-ARCH-073): the account a confirmed creation made, its creation
/// authorization, the creation's instant, and the second contact a code was requested for, if any. The steps
/// after a creation reach the account only through it.
/// </summary>
/// <param name="Account">The account created.</param>
/// <param name="Session">Its creation authorization, the session #276's handlers hold until the redirect.</param>
/// <param name="CreatedAt">When the account was created.</param>
/// <param name="Contact">The second contact as entered, once its code was sent; null before.</param>
internal sealed record SignInCreation(Guid Account, Guid Session, DateTimeOffset CreatedAt, string? Contact)
{
    /// <summary>The person the handlers act for.</summary>
    public SignedInPerson Person => new(new Domain.Accounts.AccountId(Account), Session);

    /// <summary>Whether a step after the creation is accepted: within <see cref="SignInFlow.Lifetime"/> of the creation.</summary>
    public bool AcceptsStepsAt(DateTimeOffset now) => now >= CreatedAt && now < CreatedAt + SignInFlow.Lifetime;
}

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
