using System.Net;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// #276's two handlers, reached by the sign-in pages for the account a creation just made (#319, ADR-ARCH-073):
/// <see cref="RequestContactCodeHandler"/> and <see cref="AddContactHandler"/>, unchanged, acting for the person
/// a <c>created</c> value carries. The pages hold no <c>saasbtp-identity</c> token: the Adapters give each handler
/// that person as its caller, in a DI scope of its own, so that each runs and commits in its own unit of work.
/// </summary>
internal interface ICreationContacts
{
    /// <summary>
    /// Asks for a code for <paramref name="contact"/>, as <c>POST /api/v1/me/codes</c> does for a new contact only: a
    /// contact the account holds, at the check or at the recording, and a token Siteverify did not pass, are answered
    /// <see cref="ContactCodeAnswer.CheckFailed"/>, nothing recorded, counted or sent.
    /// </summary>
    /// <param name="person">The account created and its creation authorization.</param>
    /// <param name="contact">The contact as entered.</param>
    /// <param name="turnstileToken">The widget's token.</param>
    /// <param name="client">The client's address.</param>
    /// <param name="requestAborted">The request's cancellation.</param>
    /// <param name="hostStopped">The host's stop, for the recording and the send.</param>
    /// <returns>The handler's answer.</returns>
    Task<ContactCodeAnswer> RequestCodeAsync(
        SignedInPerson person, string? contact, string? turnstileToken, IPAddress? client, CancellationToken requestAborted, CancellationToken hostStopped);

    /// <summary>Whether the account holds <paramref name="contact"/>, read as #276's check reads it.</summary>
    /// <param name="person">The account created and its creation authorization.</param>
    /// <param name="contact">The contact, read by <see cref="ContactReader.Read"/>.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>Held, not held, or the creation authorization ended.</returns>
    Task<ContactCheck> CheckAsync(SignedInPerson person, Contact contact, CancellationToken cancellationToken);

    /// <summary>Adds <paramref name="contact"/> with <paramref name="code"/>, as <c>POST /api/v1/me/contacts</c> does.</summary>
    /// <param name="person">The account created and its creation authorization.</param>
    /// <param name="contact">The contact the code was sent to.</param>
    /// <param name="code">The code as entered.</param>
    /// <param name="requestAborted">The request's cancellation.</param>
    /// <param name="hostStopped">The host's stop, for the notices.</param>
    /// <returns>The handler's outcome, or null when the creation authorization has ended: nothing written.</returns>
    Task<AddContactOutcome?> AddAsync(
        SignedInPerson person, string contact, string? code, CancellationToken requestAborted, CancellationToken hostStopped);
}
