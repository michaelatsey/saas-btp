using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>The operator console's texts, French first (root CLAUDE.md, Conventions).</summary>
internal static class ConsolePageTexts
{
    public const string Title = "Console de l'opérateur";

    public const string SignInHeading = "Connexion à la console";

    public const string SignInLead = "Connectez-vous avec la clé d'accès de votre compte d'opérateur.";

    public const string SignInButton = "Se connecter avec une clé d'accès";

    public const string SignInFailure = "La connexion n'a pas abouti. Réessayez.";

    public const string EnrolHeading = "Enregistrer votre clé d'accès";

    public const string EnrolLead = "Ce lien, à usage unique, enregistre la clé d'accès de votre compte d'opérateur.";

    public const string EnrolButton = "Créer la clé d'accès";

    public const string EnrolFailure = "L'enregistrement n'a pas abouti. Demandez un nouveau lien.";

    public const string EnrolSuccess = "Votre clé d'accès est enregistrée. Vous pouvez vous connecter.";

    /// <summary>The shell's lead, the operator's display name in place of <c>{0}</c>.</summary>
    public const string ShellLead = "Connecté : {0}";

    public const string SignOutButton = "Se déconnecter";

    public const string SignOutFailure = "La déconnexion n'a pas abouti. Réessayez.";

    public const string AssistedHeading = "Enregistrer une récupération assistée";

    public const string AssistedLead =
        "Pour une personne qui a perdu tous ses contacts. Faites d'abord la vérification, puis saisissez la demande dans les 5 minutes. Ne demandez jamais le code à la personne.";

    public const string AssistedCheck = "Faire la vérification";

    public const string AssistedFormer = "Ancien contact indiqué par la personne";

    public const string AssistedNew = "Nouveau contact, où le code sera envoyé";

    public const string AssistedRequester = "Nom de la personne, tel qu'elle le donne";

    public const string AssistedButton = "Enregistrer la demande";

    public const string AssistedFailure = "La demande n'a pas abouti. Refaites la vérification, puis recommencez.";

    /// <summary>The one outcome of a request recorded, whatever the two contacts belong to (BP002-AC-56).</summary>
    public const string AssistedRecorded =
        "La demande est enregistrée. Un code a été envoyé au nouveau contact : la personne le saisit elle-même sur la page indiquée dans le message.";

    public const string FormerNotUsable = "L'ancien contact n'est pas lisible : saisissez un numéro de téléphone, avec son indicatif, ou une adresse e-mail.";

    public const string NewNotUsable = "Le nouveau contact n'est pas utilisable : saisissez un numéro de téléphone mobile ou une adresse e-mail.";

    public const string RequesterNotUsable = "Saisissez le nom de la personne, en 100 caractères au plus.";

    public const string CodeNotSent = "Le code n'a pas pu être envoyé. Recommencez.";

    /// <summary>The sentence the console shows for <paramref name="answer"/>.</summary>
    public static string Of(RequestAssistedRecoveryAnswer answer) => answer switch
    {
        RequestAssistedRecoveryAnswer.Recorded => AssistedRecorded,
        RequestAssistedRecoveryAnswer.FormerContactNotUsable => FormerNotUsable,
        RequestAssistedRecoveryAnswer.NewContactNotUsable => NewNotUsable,
        RequestAssistedRecoveryAnswer.RequesterNotUsable => RequesterNotUsable,
        RequestAssistedRecoveryAnswer.CheckFailed => SignInPageTexts.CheckFailed,
        RequestAssistedRecoveryAnswer.TooManyRequests refused =>
            SignInPageTexts.TooManyRequests.Replace("{date}", SignInPageTexts.Date(refused.RetryAt), StringComparison.Ordinal),
        RequestAssistedRecoveryAnswer.NotSent => CodeNotSent,
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer?.GetType().Name, "An answer the console has no text for."),
    };
}
