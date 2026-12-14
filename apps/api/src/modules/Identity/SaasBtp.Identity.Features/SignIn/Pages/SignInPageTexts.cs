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
