using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Ports;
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

    public const string DisputeHeading = "Enregistrer une contestation";

    public const string DisputeLead =
        "Pour une personne qui ne reconnaît pas un avis reçu. Indiquez le contact qui l'a reçu, son objet et la date qu'il affiche : la contestation est enregistrée contre cet avis, et rien du compte ne change.";

    public const string DisputeContact = "Contact qui a reçu l'avis";

    public const string DisputeSubject = "Objet de l'avis";

    public const string DisputeDate = "Date affichée dans l'avis (GMT)";

    public const string DisputeReported = "Ce que la personne signale";

    public const string DisputePathLegend = "Ce que vous indiquez à la personne";

    public const string DisputeRemoveContact =
        "Retirer ce contact de son compte, depuis « Mon compte », si elle y a encore accès.";

    public const string DisputeSelfServiceRecovery =
        "Demander la récupération de son compte depuis l'écran de connexion, si elle n'y a plus accès.";

    public const string DisputeAssistedRecovery =
        "Demander une récupération assistée par l'opérateur, si elle n'a plus aucun de ses contacts.";

    public const string DisputeButton = "Enregistrer la contestation";

    public const string DisputeFailure = "La contestation n'a pas abouti. Recommencez.";

    public const string DisputeRecorded = "La contestation est enregistrée. Indiquez à la personne le chemin choisi.";

    public const string DisputeNoNotice = "Aucun avis ne correspond à ce contact, cet objet et cette date. Rien n'a été enregistré.";

    public const string DisputeContactNotUsable = "Le contact n'est pas lisible : saisissez un numéro de téléphone, avec son indicatif, ou une adresse e-mail.";

    public const string DisputeSubjectNotUsable = "Choisissez l'objet de l'avis dans la liste.";

    public const string DisputeDateNotUsable = "Saisissez la date et l'heure affichées dans l'avis.";

    public const string DisputeReportedNotUsable = "Saisissez ce que la personne signale, en 1000 caractères au plus.";

    public const string DisputePathNotUsable = "Choisissez ce que vous indiquez à la personne.";

    public const string DisputeReadHeading = "Contestation enregistrée";

    public const string DisputeReadSubject = "Objet de l'avis contesté";

    public const string DisputeReadDate = "Date de l'avis";

    public const string DisputeReadReported = "Signalement";

    public const string DisputeReadPath = "Chemin indiqué";

    public const string DisputeReadOperator = "Opérateur";

    public const string DisputeReadRecordedAt = "Enregistrée le";

    public const string DisputeNoticesHeading = "Avis du compte concerné";

    public const string DisputeColumnSubject = "Objet";

    public const string DisputeColumnRecipient = "Destinataire";

    public const string DisputeColumnDate = "Date";

    public const string DisputeColumnSent = "Accepté par le fournisseur";

    public const string DisputeColumnGaveUp = "Abandonné";

    public const string DisputeColumnStatuses = "États de remise";

    public const string DisputeBack = "Retour à la console";

    /// <summary>What the operator tells the person for <paramref name="path"/> (TSK-8).</summary>
    public static string Of(DisputePath path) => path switch
    {
        DisputePath.RemoveContact => DisputeRemoveContact,
        DisputePath.SelfServiceRecovery => DisputeSelfServiceRecovery,
        DisputePath.AssistedRecovery => DisputeAssistedRecovery,
        _ => throw new ArgumentOutOfRangeException(nameof(path), path, "A path the console has no text for."),
    };

    /// <summary>The sentence the console shows for <paramref name="answer"/>.</summary>
    public static string Of(RecordDisputeAnswer answer) => answer switch
    {
        RecordDisputeAnswer.Recorded => DisputeRecorded,
        RecordDisputeAnswer.NoNoticeMatches => DisputeNoNotice,
        RecordDisputeAnswer.ContactNotUsable => DisputeContactNotUsable,
        RecordDisputeAnswer.SubjectNotUsable => DisputeSubjectNotUsable,
        RecordDisputeAnswer.DateNotUsable => DisputeDateNotUsable,
        RecordDisputeAnswer.ReportedNotUsable => DisputeReportedNotUsable,
        RecordDisputeAnswer.PathNotUsable => DisputePathNotUsable,
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer?.GetType().Name, "An answer the console has no text for."),
    };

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
