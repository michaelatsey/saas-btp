using SaasBtp.Identity.Features.SignIn.StopRecovery;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The stop at sign-in (#283; contract.md §3.1 "Stop at sign-in"), reached by the sign-in pages' offer for a contact a pending
/// recovery suspends (#331; ADR-ARCH-059 decision 4): <see cref="StopRecoveryHandler"/>, unchanged, the handler of
/// <c>POST /api/v1/sign-in/stops</c>. The pages run in the authorization request's unit of work; the Adapters give the handler
/// a DI scope of its own, so that the stop runs and commits in its own unit of work and sends its notices after that commit,
/// as the creation flow's steps reach #276's handlers (<see cref="ICreationContacts"/>, ADR-ARCH-073).
/// </summary>
internal interface ISignInStops
{
    /// <summary>Stops the recovery that suspends <paramref name="contact"/>, proved by <paramref name="code"/>.</summary>
    /// <param name="contact">The contact the pages' flow is bound to.</param>
    /// <param name="code">The code the pages answered with the suspension.</param>
    /// <param name="requestAborted">The request's cancellation, for the unit of work.</param>
    /// <param name="hostStopped">The host's stop, for the notices' send after the commit.</param>
    /// <returns>The handler's outcome.</returns>
    Task<StopRecoveryOutcome> StopAsync(string contact, string code, CancellationToken requestAborted, CancellationToken hostStopped);
}
