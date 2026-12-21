namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>
/// The names of the operator console (ADR-ARCH-050 decision 2, ADR-ARCH-074): its paths, its authentication
/// scheme and policy, its two cookies and the claims of an operator account.
/// </summary>
internal static class ConsoleNames
{
    /// <summary>The console's session scheme, named by the console's endpoints only (ADR-ARCH-057 decision 3).</summary>
    public const string Scheme = "Console";

    /// <summary>The policy of the console's signed-in endpoints: the console scheme, an operator.</summary>
    public const string Policy = "Console";

    /// <summary>The session cookie (ADR-ARCH-050 decision 2).</summary>
    public const string SessionCookie = "__Host-console";

    /// <summary>The cookie of one passkey ceremony, Identity's two-factor scheme, which the sign-in manager names.</summary>
    public const string CeremonyCookie = "__Host-console-passkey";

    /// <summary>The claim an operator account holds, in <c>identity.account_claims</c> (ADR-ARCH-074 decision 1).</summary>
    public const string RoleClaim = "role";

    /// <summary>The one role BP-002 produces.</summary>
    public const string OperatorRole = "operator";

    /// <summary>The operator's display name, a claim of the account.</summary>
    public const string DisplayNameClaim = "display_name";

    /// <summary>The console's shell.</summary>
    public const string Shell = "/console";

    /// <summary>The sign-in page.</summary>
    public const string SignIn = "/console/sign-in";

    /// <summary>The sign-in's request options.</summary>
    public const string SignInOptions = "/console/sign-in/options";

    /// <summary>The sign-out.</summary>
    public const string SignOut = "/console/sign-out";

    /// <summary>The enrolment page, whose link carries the secret in its fragment.</summary>
    public const string Enrol = "/console/enrol";

    /// <summary>The enrolment's creation options.</summary>
    public const string EnrolOptions = "/console/enrol/options";

    /// <summary>The assisted request's page and its post (contract.md §3.4), and the check page's return URI for it.</summary>
    public const string Assisted = "/console/assisted";

    /// <summary>The dispute's page and its post (contract.md §3.4, TSK-8; #288); a recorded dispute is read under it, by its id.</summary>
    public const string Disputes = "/console/disputes";

    /// <summary>
    /// The console's name as a client of the Turnstile check page, in <c>CheckPage:ReturnUris</c>. It is no OAuth client.
    /// </summary>
    public const string CheckClient = "saasbtp-console";

    /// <summary>The console's one script.</summary>
    public const string Script = "/console/passkey.js";
}
