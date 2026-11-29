namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// The French texts of every message, verbatim from contract.md section 7, which is normative
/// (ADR-ARCH-045 decision 6, ADR-ARCH-048, Consequences): the SMS texts, which are also the bodies of
/// the e-mails, the subjects, the two footers and the sentence a pending recovery's notice with the
/// stop link adds. Placeholders are written in braces, as section 7 writes them. The guillemets
/// around a subject or the sentence in section 7 are its quotation and are not part of the text; a
/// footer's line breaks in section 7 are spaces.
/// </summary>
/// <remarks>
/// Public, so that a test renders each text as section 7 prescribes, every placeholder at its
/// maximum; the tests compare each text with the contract itself.
/// </remarks>
public static class MessageTexts
{
    /// <summary>The footer that ends every notice.</summary>
    public const string NoticeFooter =
        "Vous recevez ce message parce que cette adresse est un contact de votre compte {nom}. Si vous ne reconnaissez pas cet événement, contactez l'opérateur de la plateforme au {tél} ou à {e-mail} : il enregistrera votre signalement et vous indiquera la démarche à suivre. L'opérateur ne vous demandera jamais un code.";

    /// <summary>
    /// The footer that ends every code message instead (the sign-in code, a code proving a contact,
    /// the stop code, the assisted request's code), which may reach a contact no account holds.
    /// </summary>
    public const string CodeFooter =
        "Vous recevez ce message parce qu'un code a été demandé pour cette adresse sur {nom}. Si vous ne l'avez pas demandé, ignorez ce message. L'opérateur ne vous demandera jamais un code : {tél}, {e-mail}.";

    /// <summary>The sentence a notice of a pending recovery with the stop link adds.</summary>
    public const string StopLinkSentence =
        "Le lien ouvre une page qui envoie un code d'arrêt à ce contact. Il fonctionne sans vous connecter, même si ce contact est bloqué.";

    /// <summary>The SMS text of <paramref name="kind"/>, also the start of its e-mail's body.</summary>
    public static string Sms(MessageKind kind) => kind switch
    {
        MessageKind.Code =>
            "{nom} : votre code est {code}. Il expire dans 10 minutes. Ne le donnez à personne, opérateur compris.",
        MessageKind.StopCode =>
            "{nom} : code pour stopper la récupération de votre compte : {code}. Valable 10 minutes. Ne le donnez à personne.",
        MessageKind.ContactAdded =>
            "{nom} : {contact} a été ajouté à votre compte le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.ContactRemoved =>
            "{nom} : {contact} a été retiré de votre compte le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.ContactChanged =>
            "{nom} : {contact} a été remplacé sur votre compte le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.FactorRegistered =>
            "{nom} : codes de secours créés pour votre compte le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.FactorReplaced =>
            "{nom} : codes de secours de votre compte remplacés le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.FactorRemoved =>
            "{nom} : codes de secours de votre compte supprimés le {date}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.RecoveryRequestedWithStopLink =>
            "{nom} : récupération de votre compte demandée le {date}, effet le {échéance} : retire {retraits}, ajoute {ajouts}. Si ce n'est pas vous, stoppez-la : {lien} Aide : {tél}, {e-mail}",
        MessageKind.RecoveryRequestedCancelOnly =>
            "{nom} : récupération demandée le {date}, effet le {échéance} : retire {retraits}, ajoute {ajouts}. Pour l'annuler, connectez-vous puis Mon compte. Chaque contact retiré peut la stopper depuis son avis. Aide : {tél}, {e-mail}",
        MessageKind.AssistedRecoveryRequested =>
            "{nom} : l'opérateur a enregistré le {date} une demande de récupération de votre compte avec un autre contact, effet le {échéance}. Si ce n'est pas vous, stoppez-la : {lien} Aide : {tél}, {e-mail}",
        MessageKind.RecoveryTookEffect =>
            "{nom} : la récupération demandée le {date} a pris effet : retiré {retraits}, ajouté {ajouts}. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.RecoveryStopped =>
            "{nom} : la récupération demandée le {date} a été stoppée. Votre compte n'a pas changé. Aide : {tél}, {e-mail}",
        MessageKind.RecoveryCancelled =>
            "{nom} : la récupération demandée le {date} a été annulée par son demandeur. Votre compte n'a pas changé. Aide : {tél}, {e-mail}",
        MessageKind.RecoveryDidNotTakeEffect =>
            "{nom} : la récupération demandée le {date} n'a pas pris effet : le nouveau contact appartient à un autre compte. Votre compte n'a pas changé. Aide : {tél}, {e-mail}",
        MessageKind.AccountEnded =>
            "{nom} : le compte créé avec {contact} a été fermé le {date} : ce contact a rejoint un autre compte par une récupération. Si ce n'est pas vous, contactez l'opérateur : {tél}, {e-mail}",
        MessageKind.AssistedRequestCode =>
            "{nom} : votre code est {code}. Saisissez-le sur {page} . Il expire dans 10 minutes. Ne le donnez à personne.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The e-mail subject of <paramref name="kind"/>.</summary>
    public static string Subject(MessageKind kind) => kind switch
    {
        MessageKind.Code => "Votre code",
        MessageKind.StopCode => "Code d'arrêt",
        MessageKind.ContactAdded => "Contact ajouté",
        MessageKind.ContactRemoved => "Contact retiré",
        MessageKind.ContactChanged => "Contact remplacé",
        MessageKind.FactorRegistered => "Codes de secours créés",
        MessageKind.FactorReplaced => "Codes de secours remplacés",
        MessageKind.FactorRemoved => "Codes de secours supprimés",
        MessageKind.RecoveryRequestedWithStopLink => "Récupération demandée",
        MessageKind.RecoveryRequestedCancelOnly => "Récupération demandée",
        MessageKind.AssistedRecoveryRequested => "Récupération assistée demandée",
        MessageKind.RecoveryTookEffect => "Récupération effectuée",
        MessageKind.RecoveryStopped => "Récupération arrêtée",
        MessageKind.RecoveryCancelled => "Récupération annulée",
        MessageKind.RecoveryDidNotTakeEffect => "Récupération sans effet",
        MessageKind.AccountEnded => "Compte fermé",
        MessageKind.AssistedRequestCode => "Code de récupération assistée",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
