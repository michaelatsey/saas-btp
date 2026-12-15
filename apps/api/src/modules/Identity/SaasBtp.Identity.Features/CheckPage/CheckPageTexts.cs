namespace SaasBtp.Identity.Features.CheckPage;

/// <summary>
/// Every text the Turnstile check page shows (#317), in French first: its title, its lead, its button, and
/// contract.md §7's text for a check that failed, as the sign-in pages show it.
/// </summary>
internal static class CheckPageTexts
{
    public const string Title = "Vérification";

    public const string Lead = "Terminez la vérification pour recevoir un code sur ce contact.";

    public const string Continue = "Continuer";

    /// <summary>contract.md §7, « Turnstile refused », shown when the form is posted without a usable token.</summary>
    public const string CheckFailed = "La vérification a échoué. Réessayez.";
}
