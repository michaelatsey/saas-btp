using System.Security.Claims;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The operator's passkey sign-in to the console, through ASP.NET Core Identity's sign-in manager
/// (ADR-ARCH-050 decision 2, ADR-ARCH-074). Each method runs on the current request.
/// </summary>
internal interface IConsoleSignInStore
{
    /// <summary>The WebAuthn request options of a discoverable sign-in, as JSON; the ceremony's state set in its cookie.</summary>
    Task<string> RequestOptionsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the assertion against the ceremony's state and signs the operator in to the console: true when
    /// an operator account's passkey asserted, false for any refusal.
    /// </summary>
    Task<bool> SignInAsync(string credentialJson, CancellationToken cancellationToken);

    /// <summary>Ends the request's console session.</summary>
    Task SignOutAsync();
}

/// <summary>
/// The enrolment of an operator's passkey with the maintainer's single-use secret (ADR-ARCH-074 decision 5).
/// </summary>
internal interface IOperatorEnrolmentStore
{
    /// <summary>The WebAuthn creation options for the secret's account, or null when the secret is not valid.</summary>
    Task<string?> CreationOptionsAsync(string secret, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the attestation and stores the passkey, the secret used: true when enrolled, false when the
    /// secret or the attestation is refused.
    /// </summary>
    Task<bool> EnrolAsync(string secret, string credentialJson, CancellationToken cancellationToken);
}

/// <summary>The console's pages, rendered as static HTML (ADR-ARCH-071, ADR-ARCH-074 decision 7).</summary>
internal interface IConsolePageRenderer
{
    /// <summary>The page, as one HTML document.</summary>
    Task<string> RenderAsync(ConsolePage page);
}

/// <summary>A page of the console.</summary>
internal abstract record ConsolePage
{
    private ConsolePage()
    {
    }

    /// <summary>The sign-in page.</summary>
    public sealed record SignIn : ConsolePage;

    /// <summary>The enrolment page.</summary>
    public sealed record Enrol : ConsolePage;

    /// <summary>The console's shell, for the operator signed in.</summary>
    public sealed record Shell(string DisplayName) : ConsolePage;

    /// <summary>The page that records an assisted request (contract.md §3.4).</summary>
    /// <param name="CheckPath">The check page's address, which returns a Turnstile token to this page.</param>
    public sealed record Assisted(string CheckPath) : ConsolePage;

    /// <summary>The page that records a dispute (contract.md §3.4, TSK-8).</summary>
    public sealed record Dispute : ConsolePage;

    /// <summary>The read of a recorded dispute, with the disputed account's notices (ADR-ARCH-050 decision 2).</summary>
    /// <param name="View">The dispute and what is read with it.</param>
    public sealed record DisputeRead(DisputeView View) : ConsolePage;
}

/// <summary>Reads the operator of a console principal.</summary>
internal static class ConsolePrincipal
{
    /// <summary>The operator's display name, from the principal's claim.</summary>
    public static string DisplayName(ClaimsPrincipal principal) =>
        principal.FindFirst(OperatorConsole.ConsoleNames.DisplayNameClaim)?.Value ?? string.Empty;

    /// <summary>The operator's account, from the claim ASP.NET Core Identity's principal factory writes.</summary>
    /// <exception cref="InvalidOperationException">The principal is not one of the console's policy.</exception>
    public static Guid Account(ClaimsPrincipal principal) =>
        Guid.TryParseExact(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, "D", out var account)
            ? account
            : throw new InvalidOperationException("A console session names no account.");
}
