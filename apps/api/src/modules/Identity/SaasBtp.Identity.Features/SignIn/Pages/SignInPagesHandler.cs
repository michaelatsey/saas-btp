using System.Net;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Operator.Read;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.SignIn.WithCode;

namespace SaasBtp.Identity.Features.SignIn.Pages;

/// <summary>
/// The steps of the sign-in pages (#318; TSK-1, TSK-2; ADR-ARCH-059 decision 4; contract.md §3.1): the
/// contact, the code request, the code, the creation question. Every step is bound to the authorization
/// request OpenIddict validated by the <c>flow</c> value, checked before anything else; the code step and
/// the creation answer read the contact from that value only. The pages keep no state between steps.
/// </summary>
/// <remarks>
/// The answers before a correct code are built from the code request's or the sign-in's outcome and the
/// flow only, never from an account (BP002-R2, contract.md §4). It depends on no ASP.NET Core type: the
/// endpoint reads the form and writes the page.
/// </remarks>
internal sealed partial class SignInPagesHandler(
    IAuthorizationPass pass,
    ISignInFlowProtection protection,
    ITurnstileWidget widget,
    RequestSignInCodeHandler codes,
    ReadOperatorHandler operatorContact,
    ContactReader contacts,
    TimeProvider clock,
    ILogger<SignInPagesHandler> logger)
{
    /// <summary>The steps a form posts.</summary>
    public const string RequestStep = "request";

    public const string VerifyStep = "verify";

    public const string ContactStep = "contact";

    public const string CreateStep = "create";

    /// <summary>The answers the creation question's forms post.</summary>
    public const string ConfirmCreation = "confirm";

    public const string DeclineCreation = "decline";

    /// <summary>Answers one request to the pages.</summary>
    /// <param name="posted">The page's fields, or null for the GET that opens the flow.</param>
    /// <param name="client">The client's address.</param>
    /// <param name="requestAborted">The request's cancellation.</param>
    /// <param name="hostStopped">The host's cancellation, for the code's issue (#395).</param>
    /// <returns>The page to render, or <see cref="SignInPage.SignedIn"/>, or <see cref="SignInPage.Failed"/>.</returns>
    public async Task<SignInPageAnswer> HandleAsync(
        PostedStep? posted, IPAddress? client, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        if (operatorContact.Handle() is not { } settings)
        {
            Unset(logger, "Messages");
            return new SignInPageAnswer(new SignInPage.Failed(), [], null, null);
        }

        if (widget.SiteKey is not { Length: > 0 } siteKey)
        {
            Unset(logger, "Turnstile:SiteKey");
            return new SignInPageAnswer(new SignInPage.Failed(), [], null, null);
        }

        var parameters = pass.Parameters();
        var page = await StepAsync(posted, parameters, client, requestAborted, hostStopped).ConfigureAwait(false);
        Answered(logger, page.GetType().Name);
        return new SignInPageAnswer(page, parameters, settings, siteKey);
    }

    private async Task<SignInPage> StepAsync(
        PostedStep? posted, IReadOnlyList<KeyValuePair<string, string>> parameters, IPAddress? client,
        CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var now = clock.GetUtcNow();
        if (posted is null)
            return new SignInPage.Contact(protection.Protect(new SignInFlow(now, null, null), parameters), null, null);

        var flow = protection.Read(posted.Flow, parameters);
        if (flow is null || !flow.AcceptsCodesAt(now))
            return new SignInPage.NoLongerValid();

        switch (posted.Step)
        {
            case VerifyStep:
            case CreateStep:
                if (!flow.IsBound)
                    return new SignInPage.NoLongerValid();
                return posted.Step == VerifyStep
                    ? await VerifyAsync(flow, posted.Flow!, posted.Code, parameters, requestAborted).ConfigureAwait(false)
                    : await CreateAsync(flow, posted, parameters, now, requestAborted).ConfigureAwait(false);

            default:
                // Past its first 30 minutes a bound flow accepts only the steps that use its code.
                if (!flow.AcceptsRequestsAt(now))
                    return new SignInPage.NoLongerValid();

                var unbound = protection.Protect(flow.Unbound(), parameters);
                return posted.Step == RequestStep
                    ? await RequestAsync(flow, unbound, posted, parameters, client, requestAborted, hostStopped).ConfigureAwait(false)
                    : new SignInPage.Contact(unbound, null, null);
        }
    }

    private async Task<SignInPage> RequestAsync(
        SignInFlow flow, string unbound, PostedStep posted, IReadOnlyList<KeyValuePair<string, string>> parameters,
        IPAddress? client, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var acceptance = await codes.AcceptAsync(posted.Contact, posted.TurnstileToken, client, requestAborted).ConfigureAwait(false);
        var answer = acceptance switch
        {
            SignInCodeAcceptance.Answered answered => answered.Answer,
            SignInCodeAcceptance.Accepted accepted => await codes.IssueAsync(accepted, hostStopped).ConfigureAwait(false),
            _ => throw new InvalidOperationException("A code request came to an acceptance the pages do not answer."),
        };

        return answer switch
        {
            SignInCodeAnswer.Sent sent when acceptance is SignInCodeAcceptance.Accepted accepted =>
                new SignInPage.Code(protection.Protect(flow with { Contact = accepted.Contact.Value, IssuedAt = sent.SentAt }, parameters), null),
            SignInCodeAnswer.ContactNotUsable => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.NotUsable, null), posted.Contact),
            SignInCodeAnswer.CheckFailed => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.CheckFailed, null), posted.Contact),
            SignInCodeAnswer.TooManyAttempts tooMany => new SignInPage.Contact(
                unbound, new Notice(SignInPageTexts.TooManyRequests, clock.GetUtcNow().AddSeconds(tooMany.RetryAfterSeconds)), posted.Contact, tooMany.RetryAfterSeconds),
            _ => new SignInPage.Failed(),
        };
    }

    private async Task<SignInPage> VerifyAsync(
        SignInFlow flow, string flowValue, string? code, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        var outcome = await pass.SignInAsync(flow.Contact!, code, flow.IssuedAt!.Value, CreationAnswer.None, cancellationToken).ConfigureAwait(false);
        return outcome is SignInWithCodeOutcome.CreationRequired
            ? new SignInPage.CreationQuestion(flowValue, protection.ProtectTicket(new SignInTicket(code!, clock.GetUtcNow()), flowValue), Masked(flow))
            : Page(flow, flowValue, outcome, parameters);
    }

    private async Task<SignInPage> CreateAsync(
        SignInFlow flow, PostedStep posted, IReadOnlyList<KeyValuePair<string, string>> parameters, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var answer = posted.Creation switch
        {
            ConfirmCreation => CreationAnswer.Confirm,
            DeclineCreation => CreationAnswer.Decline,
            _ => CreationAnswer.None,
        };
        var ticket = protection.ReadTicket(posted.Ticket, posted.Flow!);
        if (answer == CreationAnswer.None || ticket is null || now - ticket.AskedAt >= SignInFlow.CodeLifetime || now < ticket.AskedAt)
            return new SignInPage.NoLongerValid();

        var outcome = await pass.SignInAsync(flow.Contact!, ticket.Code, flow.IssuedAt!.Value, answer, cancellationToken).ConfigureAwait(false);
        return outcome is SignInWithCodeOutcome.CreationRequired
            ? new SignInPage.CreationQuestion(posted.Flow!, protection.ProtectTicket(new SignInTicket(ticket.Code, now), posted.Flow!), Masked(flow))
            : Page(flow, posted.Flow!, outcome, parameters);
    }

    /// <summary>The page of a sign-in's outcome, null being the person signed in.</summary>
    private SignInPage Page(SignInFlow flow, string flowValue, SignInWithCodeOutcome? outcome, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var unbound = protection.Protect(flow.Unbound(), parameters);
        return outcome switch
        {
            null => new SignInPage.SignedIn(),
            SignInWithCodeOutcome.Wrong => new SignInPage.Code(flowValue, new Notice(SignInPageTexts.WrongCode, null)),
            SignInWithCodeOutcome.Expired => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.ExpiredCode, null), flow.Contact),
            SignInWithCodeOutcome.Locked locked => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.Locked, locked.RetryAt), flow.Contact),
            SignInWithCodeOutcome.Declined => new SignInPage.Declined(unbound, Masked(flow)),
            _ => throw new InvalidOperationException($"A sign-in came to an outcome the pages do not answer: {outcome.GetType().Name}."),
        };
    }

    private string Masked(SignInFlow flow) => MaskedContact.Of(contacts.Read(flow.Contact).Value).Value;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Sign-in page answered: {Page}")]
    private static partial void Answered(ILogger logger, string page);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Sign-in pages not answered: the setting {Setting} is not set")]
    private static partial void Unset(ILogger logger, string setting);
}

/// <summary>The page's own fields, as posted (#318). Each may be missing.</summary>
internal sealed record PostedStep(string? Step, string? Flow, string? Contact, string? TurnstileToken, string? Code, string? Ticket, string? Creation);

/// <summary>What the pages answer: the page, and what every page carries.</summary>
/// <param name="Page">The page.</param>
/// <param name="Parameters">The authorization request's parameters, carried in hidden fields.</param>
/// <param name="Operator">The operator's contact information, shown on every page.</param>
/// <param name="SiteKey">The widget's site key.</param>
internal sealed record SignInPageAnswer(
    SignInPage Page, IReadOnlyList<KeyValuePair<string, string>> Parameters, MessageSettings? Operator, string? SiteKey);

/// <summary>A text of contract.md §7 the pages show (<see cref="SignInPageTexts"/>), with its <c>{date}</c> when it has one.</summary>
internal sealed record Notice(string Text, DateTimeOffset? Date);

/// <summary>A page of the sign-in pages (#318).</summary>
internal abstract record SignInPage
{
    private SignInPage()
    {
    }

    /// <summary>The contact step, with its widget.</summary>
    /// <param name="Flow">The flow value to post.</param>
    /// <param name="Notice">The answer shown, if any.</param>
    /// <param name="Value">The contact the field holds, if any.</param>
    /// <param name="RetryAfterSeconds">The <c>Retry-After</c> of a refusal by a limit.</param>
    internal sealed record Contact(string Flow, Notice? Notice, string? Value, long? RetryAfterSeconds = null) : SignInPage;

    /// <summary>The code step.</summary>
    internal sealed record Code(string Flow, Notice? Notice) : SignInPage;

    /// <summary>The creation question, with its ticket.</summary>
    internal sealed record CreationQuestion(string Flow, string Ticket, string MaskedContact) : SignInPage;

    /// <summary>The alternatives after « Ne pas créer », and the way back to the contact step.</summary>
    internal sealed record Declined(string Flow, string MaskedContact) : SignInPage;

    /// <summary>The request is no longer valid: nothing to go on with.</summary>
    internal sealed record NoLongerValid : SignInPage;

    /// <summary>The person is signed in: OpenIddict's server answered the redirect.</summary>
    internal sealed record SignedIn : SignInPage;

    /// <summary>A failure: 500 with no body.</summary>
    internal sealed record Failed : SignInPage;
}
