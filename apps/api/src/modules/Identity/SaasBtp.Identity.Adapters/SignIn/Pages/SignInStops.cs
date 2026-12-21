using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.StopRecovery;

namespace SaasBtp.Identity.Adapters.SignIn.Pages;

/// <summary>
/// The stop at sign-in for the sign-in pages (#331): each call opens a DI scope of its own from the root and resolves
/// <see cref="StopRecoveryHandler"/> there, so that the handler runs and commits in that scope's unit of work, outside the
/// authorization request's, and sends its notices after that commit, as <see cref="CreationContacts"/> does (ADR-ARCH-073).
/// </summary>
internal sealed class SignInStops(IServiceScopeFactory scopes) : ISignInStops
{
    /// <inheritdoc />
    public async Task<StopRecoveryOutcome> StopAsync(
        string contact, string code, CancellationToken requestAborted, CancellationToken hostStopped)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StopRecoveryHandler>()
            .StopAsync(contact, code, requestAborted, hostStopped).ConfigureAwait(false);
    }
}
