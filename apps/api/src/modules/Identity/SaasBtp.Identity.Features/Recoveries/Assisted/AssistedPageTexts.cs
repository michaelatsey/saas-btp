using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Features.Recoveries.Assisted;

/// <summary>
/// The texts of the assisted recovery requester's page (contract.md §3.4, §7; #286). Its answers to a code not accepted and
/// its fields' labels are the sign-in pages' (<see cref="SignInPageTexts"/>).
/// </summary>
internal static class AssistedPageTexts
{
    public const string Title = "Récupération assistée";

    public const string Lead =
        "Vous avez demandé à l'opérateur de récupérer votre compte avec un nouveau contact. Saisissez ce nouveau contact et le code qu'il a reçu. Ne donnez ce code à personne, pas même à l'opérateur.";

    public const string ContactLabel = "Nouveau contact : téléphone mobile ou adresse e-mail";

    /// <summary>contract.md §3.4: the one answer after a correct code, whatever account the former contact belongs to or none.</summary>
    public const string Recorded =
        "Votre demande est enregistrée. Si elle concerne un compte, elle prendra effet dans 7 jours, sauf si elle est arrêtée. Connectez-vous alors avec ce nouveau contact.";

    /// <summary>contract.md §3.4, BP002-AC-59: the new contact's account has a profile.</summary>
    public const string NewContactRefused = "Ce nouveau contact ne peut pas servir à une récupération.";

    /// <summary>The sentence the page shows for <paramref name="answer"/>.</summary>
    public static string Of(ConfirmAssistedRequestOutcome answer) => answer switch
    {
        ConfirmAssistedRequestOutcome.Recorded => Recorded,
        ConfirmAssistedRequestOutcome.NewContactRefused => NewContactRefused,
        ConfirmAssistedRequestOutcome.Wrong => SignInPageTexts.WrongCode,
        ConfirmAssistedRequestOutcome.Expired => SignInPageTexts.ExpiredCode,
        ConfirmAssistedRequestOutcome.Locked locked =>
            SignInPageTexts.Locked.Replace("{date}", SignInPageTexts.Date(locked.RetryAt), StringComparison.Ordinal),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer?.GetType().Name, "An answer the page has no text for."),
    };
}
