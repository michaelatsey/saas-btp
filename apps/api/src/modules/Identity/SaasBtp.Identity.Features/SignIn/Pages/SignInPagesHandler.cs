using System.Net;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Operator.Read;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.SignIn.WithCode;

namespace SaasBtp.Identity.Features.SignIn.Pages;

/// <summary>
/// The steps of the sign-in pages (#318; TSK-1, TSK-2; ADR-ARCH-059 decision 4; contract.md §3.1): the
/// contact, the code request, the code, the creation question, then, right after a creation, the creation
/// flow (#319, TSK-3, BP002-D2): the second contact offered, its code and its addition, or « Plus tard ».
/// Every step is bound to the authorization request OpenIddict validated by the <c>flow</c> value, checked
/// before anything else; the code step and the creation answer read the contact from that value only. The
/// pages keep no state between steps.
/// </summary>
/// <remarks>
/// <para>
/// The answers before a correct code are built from the code request's or the sign-in's outcome and the
/// flow only, never from an account (BP002-R2, contract.md §4). It depends on no ASP.NET Core type: the
/// endpoint reads the form and writes the page.
/// </para>
/// <para>
/// The steps after a creation read the account only from the <c>created</c> value, bound to the flow value
/// (ADR-ARCH-073): they are accepted for <see cref="SignInFlow.Lifetime"/> from the creation, whatever the flow's
/// own deadline, and only while the creation authorization is open, read before any handler is reached. The
/// code request and the addition are #276's handlers, through <see cref="ICreationContacts"/>; the redirect
/// closes the creation flow (<see cref="IAuthorizationPass.CompleteCreationAsync"/>).
/// </para>
/// </remarks>
internal sealed partial class SignInPagesHandler(
    IAuthorizationPass pass,
    ISignInFlowProtection protection,
    ITurnstileWidget widget,
    RequestSignInCodeHandler codes,
    ReadOperatorHandler operatorContact,
    ContactReader contacts,
    ICreationContacts creationContacts,
    TimeProvider clock,
    ILogger<SignInPagesHandler> logger)
{
    /// <summary>The steps a form posts.</summary>
    public const string RequestStep = "request";

    public const string VerifyStep = "verify";

    public const string ContactStep = "contact";

    public const string CreateStep = "create";

    /// <summary>The steps after a creation (#319): « Ajouter », a code for the second contact, its code, « Plus tard ».</summary>
    public const string AddStep = "add";

    public const string SecondRequestStep = "second-request";

    public const string SecondVerifyStep = "second-verify";

    public const string LaterStep = "later";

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
        if (flow is null)
            return new SignInPage.NoLongerValid();

        // The steps after a creation are bounded by the creation, not by the flow's own deadline.
        if (posted.Step is AddStep or SecondRequestStep or SecondVerifyStep or LaterStep)
            return flow.IsBound
                ? await AfterCreationAsync(flow, posted, client, now, requestAborted, hostStopped).ConfigureAwait(false)
                : new SignInPage.NoLongerValid();

        if (!flow.AcceptsCodesAt(now))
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
        return outcome is SignInPass.Answered { Outcome: SignInWithCodeOutcome.CreationRequired }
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
        return outcome is SignInPass.Answered { Outcome: SignInWithCodeOutcome.CreationRequired }
            ? new SignInPage.CreationQuestion(posted.Flow!, protection.ProtectTicket(new SignInTicket(ticket.Code, now), posted.Flow!), Masked(flow))
            : Page(flow, posted.Flow!, outcome, parameters);
    }

    /// <summary>
    /// A step after a creation (#319): the <c>created</c> value read for this flow and within its bound, the
    /// creation authorization still open, then the step.
    /// </summary>
    private async Task<SignInPage> AfterCreationAsync(
        SignInFlow flow, PostedStep posted, IPAddress? client, DateTimeOffset now, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var flowValue = posted.Flow!;
        var creation = protection.ReadCreation(posted.Created, flowValue);
        if (creation is null || !creation.AcceptsStepsAt(now))
            return new SignInPage.NoLongerValid();

        var person = creation.Person;
        if (!await pass.IsCreationOpenAsync(person, requestAborted).ConfigureAwait(false))
            return new SignInPage.NoLongerValid();

        var open = protection.ProtectCreation(creation with { Contact = null }, flowValue);
        switch (posted.Step)
        {
            case LaterStep:
                return await CompleteAsync(person, requestAborted).ConfigureAwait(false);

            case AddStep:
                return new SignInPage.SecondContact(flowValue, open, null, null);

            case SecondRequestStep:
                return await RequestSecondCodeAsync(flow, flowValue, creation, open, posted, client, requestAborted, hostStopped).ConfigureAwait(false);

            default:
                if (creation.Contact is not { } contact || contacts.Read(contact) is not { IsSuccess: true } proved)
                    return new SignInPage.NoLongerValid();

                // An addition committed whose redirect failed: the same step, sent again, ends the flow (#319).
                switch (await creationContacts.CheckAsync(person, proved.Value, requestAborted).ConfigureAwait(false))
                {
                    case ContactCheck.SessionEnded:
                        return new SignInPage.NoLongerValid();
                    case ContactCheck.Held:
                        return await CompleteAsync(person, requestAborted).ConfigureAwait(false);
                }

                var added = await creationContacts.AddAsync(person, contact, posted.Code, requestAborted, hostStopped).ConfigureAwait(false);
                return added switch
                {
                    null => new SignInPage.NoLongerValid(),
                    AddContactOutcome.Added or AddContactOutcome.AlreadyHeld => await CompleteAsync(person, requestAborted).ConfigureAwait(false),
                    AddContactOutcome.Wrong => new SignInPage.SecondCode(flowValue, posted.Created!, new Notice(SignInPageTexts.WrongCode, null)),
                    AddContactOutcome.Expired => new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.ExpiredCode, null), contact),
                    AddContactOutcome.Locked locked => new SignInPage.SecondContact(
                        flowValue, open, new Notice(SignInPageTexts.Locked, locked.RetryAt), contact, RetryAfter.Seconds(now, locked.RetryAt)),
                    AddContactOutcome.BelongsToAnother => new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.HeldByAnother, null), contact),

                    // A recovery of the account just created began meanwhile: the flow cannot add its contact any more.
                    AddContactOutcome.RecoveryPending => new SignInPage.NoLongerValid(),
                    _ => throw new InvalidOperationException($"An addition came to an outcome the pages do not answer: {added.GetType().Name}."),
                };
        }
    }

    /// <summary>
    /// The second contact's code request: read first; the account's own contact, which needs no proof, ends the
    /// flow as an addition of a contact already held does; a request without a token is refused before the
    /// handler, nothing counted; otherwise #276's handler.
    /// </summary>
    private async Task<SignInPage> RequestSecondCodeAsync(
        SignInFlow flow, string flowValue, SignInCreation creation, string open, PostedStep posted, IPAddress? client,
        CancellationToken requestAborted, CancellationToken hostStopped)
    {
        var reading = contacts.Read(posted.Contact);
        if (reading.IsFailure)
            return new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.NotUsable, null), posted.Contact);

        if (string.Equals(reading.Value.NormalizedValue, contacts.Read(flow.Contact).Value.NormalizedValue, StringComparison.Ordinal))
            return await CompleteAsync(creation.Person, requestAborted).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(posted.TurnstileToken))
            return new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.CheckFailed, null), posted.Contact);

        var answer = await creationContacts.RequestCodeAsync(
            creation.Person, posted.Contact, posted.TurnstileToken, client, requestAborted, hostStopped).ConfigureAwait(false);
        return answer switch
        {
            ContactCodeAnswer.Sent => new SignInPage.SecondCode(
                flowValue, protection.ProtectCreation(creation with { Contact = reading.Value.Value }, flowValue), null),
            ContactCodeAnswer.ContactNotUsable => new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.NotUsable, null), posted.Contact),
            ContactCodeAnswer.CheckFailed => new SignInPage.SecondContact(flowValue, open, new Notice(SignInPageTexts.CheckFailed, null), posted.Contact),
            ContactCodeAnswer.TooManyAttempts tooMany => new SignInPage.SecondContact(
                flowValue, open, new Notice(SignInPageTexts.TooManyRequests, clock.GetUtcNow().AddSeconds(tooMany.RetryAfterSeconds)),
                posted.Contact, tooMany.RetryAfterSeconds),
            ContactCodeAnswer.SessionEnded or ContactCodeAnswer.RecoveryPending => new SignInPage.NoLongerValid(),
            _ => new SignInPage.Failed(),
        };
    }

    /// <summary>The redirect that closes the creation flow, or "no longer valid" when it is already closed.</summary>
    private async Task<SignInPage> CompleteAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        await pass.CompleteCreationAsync(person, cancellationToken).ConfigureAwait(false)
            ? new SignInPage.SignedIn()
            : new SignInPage.NoLongerValid();

    /// <summary>The page of a sign-in's result.</summary>
    private SignInPage Page(SignInFlow flow, string flowValue, SignInPass result, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        switch (result)
        {
            case SignInPass.SignedIn:
                return new SignInPage.SignedIn();

            case SignInPass.Created created:
                var phoneOnly = contacts.Read(flow.Contact).Value.Kind == ContactKind.Phone;
                var value = protection.ProtectCreation(
                    new SignInCreation(created.Person.Account.Value, created.Person.Session, clock.GetUtcNow(), null), flowValue);
                return new SignInPage.SecondContactOffer(flowValue, value, phoneOnly);
        }

        var outcome = ((SignInPass.Answered)result).Outcome;
        var unbound = protection.Protect(flow.Unbound(), parameters);
        return outcome switch
        {
            SignInWithCodeOutcome.Wrong => new SignInPage.Code(flowValue, new Notice(SignInPageTexts.WrongCode, null)),
            SignInWithCodeOutcome.Expired => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.ExpiredCode, null), flow.Contact),
            SignInWithCodeOutcome.Locked locked => new SignInPage.Contact(unbound, new Notice(SignInPageTexts.Locked, locked.RetryAt), flow.Contact),
            // Nobody is signed in. The text that says so and the offer to stop the recovery are #331's.
            SignInWithCodeOutcome.Suspended => new SignInPage.Contact(unbound, null, flow.Contact),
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
internal sealed record PostedStep(
    string? Step, string? Flow, string? Contact, string? TurnstileToken, string? Code, string? Ticket, string? Creation, string? Created = null);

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

    /// <summary>Right after a creation: the second contact offered, with « Ajouter » and « Plus tard » (#319).</summary>
    /// <param name="Flow">The flow value to post.</param>
    /// <param name="Created">The <c>created</c> value to post.</param>
    /// <param name="PhoneOnly">Whether the account's only contact is a phone number: the phone-only notice is shown.</param>
    internal sealed record SecondContactOffer(string Flow, string Created, bool PhoneOnly) : SignInPage;

    /// <summary>The second contact's step, with BP002-R6's warning and the widget.</summary>
    /// <param name="Flow">The flow value to post.</param>
    /// <param name="Created">The <c>created</c> value to post.</param>
    /// <param name="Notice">The answer shown, if any.</param>
    /// <param name="Value">The contact the field holds, if any.</param>
    /// <param name="RetryAfterSeconds">The <c>Retry-After</c> of a refusal by a limit or a lock.</param>
    internal sealed record SecondContact(string Flow, string Created, Notice? Notice, string? Value, long? RetryAfterSeconds = null) : SignInPage;

    /// <summary>The second contact's code step.</summary>
    internal sealed record SecondCode(string Flow, string Created, Notice? Notice) : SignInPage;

    /// <summary>The request is no longer valid: nothing to go on with.</summary>
    internal sealed record NoLongerValid : SignInPage;

    /// <summary>The person is signed in: OpenIddict's server answered the redirect.</summary>
    internal sealed record SignedIn : SignInPage;

    /// <summary>A failure: 500 with no body.</summary>
    internal sealed record Failed : SignInPage;
}
