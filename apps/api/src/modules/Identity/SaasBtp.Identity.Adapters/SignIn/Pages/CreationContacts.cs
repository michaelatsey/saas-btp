using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// #276's handlers for the account a creation just made (#319, ADR-ARCH-073): each call opens a DI scope of its
/// own from the root and builds the handler there with <see cref="ActivatorUtilities"/>, its <see cref="ICaller"/>
/// given as the person the pages' <c>created</c> value carries. The container keeps one <see cref="ICaller"/>,
/// <c>TokenCaller</c>; nothing else changes in the handler, which runs and commits in its scope's own unit of work,
/// outside the authorization request's, and sends its notices after that commit.
/// </summary>
internal sealed class CreationContacts(IServiceScopeFactory scopes) : ICreationContacts
{
    /// <inheritdoc />
    public async Task<ContactCodeAnswer> RequestCodeAsync(
        SignedInPerson person, string? contact, string? turnstileToken, IPAddress? client, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        await using var scope = scopes.CreateAsyncScope();
        var handler = ActivatorUtilities.CreateInstance<RequestContactCodeHandler>(scope.ServiceProvider, new CreatedCaller(person));
        var acceptance = await handler.AcceptAsync(contact, turnstileToken, client, requestAborted).ConfigureAwait(false);
        return acceptance switch
        {
            ContactCodeAcceptance.Answered answered => answered.Answer,
            // A new contact only: the recording refuses, as a failed check and before any permit, a contact the account
            // holds when it reads it, and a new one without a token Siteverify passed; an ended session stays ended.
            ContactCodeAcceptance.Accepted accepted => await handler.IssueAsync(accepted, hostStopped, newContactOnly: true).ConfigureAwait(false),
            _ => throw new InvalidOperationException("A code request came to an acceptance the pages do not answer."),
        };
    }

    /// <inheritdoc />
    public async Task<ContactCheck> CheckAsync(SignedInPerson person, Contact contact, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISignedInCodeStore>().CheckAsync(person, contact, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AddContactOutcome?> AddAsync(
        SignedInPerson person, string contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        await using var scope = scopes.CreateAsyncScope();
        var handler = ActivatorUtilities.CreateInstance<AddContactHandler>(scope.ServiceProvider, new CreatedCaller(person));
        return await handler.AddAsync(contact, code, requestAborted, hostStopped).ConfigureAwait(false);
    }

    /// <summary>The caller of a step after a creation: the account created and its creation authorization.</summary>
    private sealed class CreatedCaller(SignedInPerson person) : ICaller
    {
        public SignedInPerson? Current => person;
    }
}
