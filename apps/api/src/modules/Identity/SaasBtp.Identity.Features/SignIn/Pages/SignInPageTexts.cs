using System.Globalization;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.SignIn.Pages;

/// <summary>
/// Every text the sign-in pages show (#318), in one place: contract.md §7's texts, as written there (the
/// answers, the creation question, the code messages' sentence on the operator), and the labels and
/// captions of the forms. The pages' renderer and the tests read them from here.
/// </summary>
internal static class SignInPageTexts
{
    public const string NotUsable = "Ce contact n'est pas utilisable : saisissez un numéro de téléphone mobile ou une adresse e-mail.";

    public const string CheckFailed = "La vérification a échoué. Réessayez.";

    public const string TooManyRequests = "Trop de demandes de code. Réessayez après le {date}.";

    public const string WrongCode = "Le code est incorrect. Saisissez-le à nouveau.";

    public const string ExpiredCode = "Le code a expiré. Demandez-en un nouveau.";

    public const string Locked = "Trop de codes incorrects. Réessayez après le {date}.";

    public const string NoLongerValid = "Cette demande de connexion n'est plus valable. Recommencez depuis l'application.";

    /// <summary>contract.md §7, the creation question (TSK-2), with its placeholders.</summary>
    public const string CreationQuestion =
        "Aucun compte ne correspond à {contact}. Un nouveau compte sera créé avec ce contact. Si vous avez déjà un compte avec un autre contact, connectez-vous avec celui-ci. Si vous avez perdu tous vos contacts, demandez une récupération assistée à l'opérateur : {tél}, {e-mail}.";

    /// <summary>The creation question's two last sentences, shown after « Ne pas créer ».</summary>
    public const string Alternatives =
        "Si vous avez déjà un compte avec un autre contact, connectez-vous avec celui-ci. Si vous avez perdu tous vos contacts, demandez une récupération assistée à l'opérateur : {tél}, {e-mail}.";

    /// <summary>contract.md §7, the code messages' sentence on the operator, shown on every page.</summary>
    public const string OperatorSentence = "L'opérateur ne vous demandera jamais un code : {tél}, {e-mail}.";

    /// <summary>contract.md §7, « Second contact offered » (BP002-D2), shown right after a creation (#319).</summary>
    public const string SecondContactOffered =
        "Ajoutez un second contact : il vous permettra de récupérer votre compte si vous perdez le premier.";

    /// <summary>contract.md §7, « Phone-only notice » (BP002-D2), with the offer when the only contact is a phone number.</summary>
    public const string PhoneOnly =
        "Votre compte n'a qu'un numéro de téléphone. Quiconque détient ce numéro peut se connecter à votre compte, et si vous le perdez, seule la récupération assistée par l'opérateur vous y ramènera. Ajoutez une adresse e-mail ou un second numéro. Vous pouvez aussi créer des codes de secours, qui ne dépendent d'aucun numéro.";

    /// <summary>contract.md §7, « Adding a contact » (BP002-R6), shown before the second contact is entered.</summary>
    public const string AddingContact =
        "N'ajoutez qu'un contact que vous seul contrôlez : quiconque le contrôle pourra se connecter à votre compte. N'ajoutez jamais le numéro d'un proche ou d'un collègue.";

    /// <summary>contract.md §7, « Contact held by another account » (BP002-AC-24, INV-ACCESS-10).</summary>
    public const string HeldByAnother = "Ce contact appartient déjà à un autre compte : il n'a pas été ajouté.";

    /// <summary>
    /// contract.md §7, « Contact suspended » (BP002-R10), with the offer to stop the recovery (#331). Its button, and the
    /// answers after the stop, are the stop page's: <see cref="StopPage.StopPageTexts"/>.
    /// </summary>
    public const string Suspended =
        "Une récupération de ce compte est en cours, et ce contact est suspendu jusqu'à sa fin. Si vous n'en êtes pas à l'origine, vous pouvez l'arrêter maintenant.";

    /// <summary>
    /// contract.md §7, « Récupération déjà effectuée », as the sign-in pages show it after the stop at sign-in: without the
    /// « le {date} » the stop page alone adds (<see cref="StopPage.StopPageTexts.TookEffect"/>).
    /// </summary>
    public const string TookEffect =
        "Cette récupération a déjà pris effet. Si vous ne la reconnaissez pas, contactez l'opérateur au {tél} ou à {e-mail} pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée.";

    public const string Add = "Ajouter";

    public const string Later = "Plus tard";

    public const string Title = "Connexion";

    public const string ContactLabel = "Téléphone mobile ou adresse e-mail";

    public const string RequestCode = "Recevoir un code";

    public const string CodeLabel = "Code reçu";

    public const string Verify = "Valider";

    public const string NewCode = "Demander un nouveau code";

    public const string Create = "Créer le compte";

    public const string DoNotCreate = "Ne pas créer";

    public const string OtherContact = "Utiliser un autre contact";

    /// <summary>The address of Cloudflare's widget script (Cloudflare Turnstile, client-side rendering).</summary>
    public const string WidgetScript = "https://challenges.cloudflare.com/turnstile/v0/api.js";

    /// <summary>The origin the widget's script and frame come from.</summary>
    public const string WidgetOrigin = "https://challenges.cloudflare.com";

    /// <summary><paramref name="text"/> with its <c>{contact}</c>, <c>{tél}</c> and <c>{e-mail}</c> filled.</summary>
    public static string Fill(string text, MessageSettings settings, string? contact)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(settings);
        return text.Replace("{contact}", contact ?? string.Empty, StringComparison.Ordinal)
            .Replace("{tél}", settings.OperatorPhone, StringComparison.Ordinal)
            .Replace("{e-mail}", settings.OperatorEmail, StringComparison.Ordinal);
    }

    /// <summary>The text of <paramref name="notice"/>, its <c>{date}</c> filled.</summary>
    public static string Of(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return notice.Date is { } date ? notice.Text.Replace("{date}", Date(date), StringComparison.Ordinal) : notice.Text;
    }

    /// <summary><paramref name="instant"/> as contract.md §7's <c>{date}</c>, <c>JJ/MM/AAAA à HH:MM GMT</c>, rounded up to the minute.</summary>
    public static string Date(DateTimeOffset instant)
    {
        var utc = instant.ToUniversalTime();
        var minute = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero);
        if (minute < utc)
            minute = minute.AddMinutes(1);
        return minute.ToString("dd/MM/yyyy 'à' HH:mm 'GMT'", CultureInfo.InvariantCulture);
    }
}
