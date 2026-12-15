using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.WithCode;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// The sign-in pages' authorization request (#318): the request OpenIddict's server extracted and validated
/// for the current HTTP request, read through <see cref="IHttpContextAccessor"/>, and the sign-in through
/// <see cref="AuthorizationSignIn"/>, whose principal is signed in to the server's scheme, which writes the
/// redirect with the authorization code (ADR-ARCH-059 decision 4); after a creation, the redirect only once the
/// creation flow ends (#319, ADR-ARCH-073).
/// </summary>
internal sealed class AuthorizationPass(IHttpContextAccessor accessor, AuthorizationSignIn signIn) : IAuthorizationPass
{
    /// <inheritdoc />
    public IReadOnlyList<KeyValuePair<string, string>> Parameters()
    {
        var parameters = new List<KeyValuePair<string, string>>();
        foreach (var (name, parameter) in Request().GetParameters())
        {
            foreach (var value in (StringValues)parameter)
            {
                if (value is not null)
                    parameters.Add(KeyValuePair.Create(name, value));
            }
        }

        return parameters;
    }

    /// <inheritdoc />
    public async Task<SignInPass> SignInAsync(
        string contact, string? code, DateTimeOffset issuedAt, CreationAnswer answer, CancellationToken cancellationToken)
    {
        var result = await signIn.SignInAsync(Request(), contact, code, answer, issuedAt, cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case AuthorizationSignInResult.Completed completed:
                await Context().SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, completed.Principal).ConfigureAwait(false);
                return SignInPass.SignedIn.Instance;

            case AuthorizationSignInResult.Created created:
                return new SignInPass.Created(created.Person);

            case AuthorizationSignInResult.Answered answered:
                return new SignInPass.Answered(answered.Outcome);

            default:
                throw new InvalidOperationException("A sign-in came to a result the pages do not answer.");
        }
    }

    /// <inheritdoc />
    public Task<bool> IsCreationOpenAsync(SignedInPerson person, CancellationToken cancellationToken) =>
        signIn.IsCreationOpenAsync(person, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> CompleteCreationAsync(SignedInPerson person, CancellationToken cancellationToken)
    {
        if (await signIn.CompleteCreationAsync(Request(), person, cancellationToken).ConfigureAwait(false) is not { } principal)
            return false;

        await Context().SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, principal).ConfigureAwait(false);
        return true;
    }

    private HttpContext Context() =>
        accessor.HttpContext ?? throw new InvalidOperationException("The sign-in pages run outside an HTTP request.");

    private OpenIddictRequest Request() =>
        Context().GetOpenIddictServerRequest()
        ?? throw new InvalidOperationException("The sign-in pages run outside a request OpenIddict's server validated.");
}
