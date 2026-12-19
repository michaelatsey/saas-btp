using System.Globalization;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.SignIn.Pages;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>
/// Every text the stop page shows (#284), as contract.md §7 writes them; those of a wrong, an expired and a refused code
/// are the sign-in pages' (<see cref="SignInPageTexts"/>).
/// </summary>
internal static class StopPageTexts
{
    public const string Title = "Arrêter la récupération";

    public const string Lead =
        "Une récupération de votre compte est en cours. Si vous n'en êtes pas à l'origine, demandez un code d'arrêt : il est envoyé au contact qui a reçu cet avis. Saisissez-le ensuite ici.";

    public const string SendCode = "Recevoir un code d'arrêt";

    public const string CodeLabel = "Code d'arrêt";

    public const string Stop = "Arrêter la récupération";

    public const string FactorLead = "Cette récupération retire vos codes de secours : l'un d'eux peut aussi l'arrêter.";

    public const string FactorLabel = "Code de secours";

    public const string StopWithFactor = "Arrêter avec un code de secours";

    public const string CodeSent = "Un code d'arrêt a été envoyé. Il expire dans 10 minutes.";

    public const string CodeNotSent = "Le code n'a pas pu être envoyé. Réessayez.";

    public const string Stopped = "La récupération est arrêtée. Votre compte n'a pas changé.";

    public const string NothingToStop = "Il n'y a rien à arrêter.";

    public const string Failure = "Une erreur est survenue. Réessayez.";

    public const string Retry = "Réessayer";

    /// <summary>Shown until the script has an answer, so also when it does not run or is not received.</summary>
    public const string Opening =
        "Ouverture en cours. Si rien d'autre ne s'affiche, vérifiez votre connexion et que JavaScript est activé, puis rouvrez le lien de l'avis.";

    /// <summary>The name of contract.md §7's row for a recovery that has taken effect, shown as the page's heading.</summary>
    public const string TookEffectHeading = "Récupération déjà effectuée";

    /// <summary>That row's text, « le {date} » added after « pris effet », as it says the stop page does.</summary>
    public const string TookEffect =
        "Cette récupération a déjà pris effet le {date}. Si vous ne la reconnaissez pas, contactez l'opérateur au {tél} ou à {e-mail} pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée.";

    /// <summary>The heading <paramref name="answer"/> gives the page, or null for its own.</summary>
    public static string? HeadingOf(StopPageAnswer answer) => answer is StopPageAnswer.TookEffect ? TookEffectHeading : null;

    /// <summary>The text <paramref name="answer"/> shows; empty when the page's own texts say it.</summary>
    public static string Of(StopPageAnswer answer, MessageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return answer switch
        {
            StopPageAnswer.Pending => "",
            StopPageAnswer.TookEffect effect => SignInPageTexts.Fill(TookEffect, settings, null)
                .Replace("{date}", EffectDate(effect.At), StringComparison.Ordinal),
            StopPageAnswer.NothingToStop => NothingToStop,
            StopPageAnswer.CodeSent => CodeSent,
            StopPageAnswer.CodeNotSent => CodeNotSent,
            StopPageAnswer.TooSoon wait => Until(SignInPageTexts.TooManyRequests, wait.RetryAt),
            StopPageAnswer.Stopped => Stopped,
            StopPageAnswer.WrongCode => SignInPageTexts.WrongCode,
            StopPageAnswer.ExpiredCode => SignInPageTexts.ExpiredCode,
            StopPageAnswer.FactorWaits wait => Until(SignInPageTexts.Locked, wait.RetryAt),
            _ => throw new ArgumentOutOfRangeException(nameof(answer), answer?.GetType().Name, "An answer the page has no text for."),
        };
    }

    /// <summary>The date a wait ends, rounded up to the minute, so that a try at it is not refused.</summary>
    private static string Until(string text, DateTimeOffset at) =>
        text.Replace("{date}", SignInPageTexts.Date(at), StringComparison.Ordinal);

    /// <summary>The date of an effect, its minute as the notice of the effect would write it (contract.md §7, <c>{date}</c>).</summary>
    private static string EffectDate(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("dd'/'MM'/'yyyy 'à' HH':'mm 'GMT'", CultureInfo.InvariantCulture);
}
