using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features.PageAssets;

/// <summary>
/// What every page of the identity host shows around its own texts (ADR-ARCH-091): the product's name, its statement, and the
/// status a text is drawn with (design/field-interface-rules.md, rule 5).
/// </summary>
internal static class PageTexts
{
    public const string ProductName = "Rocelis";

    public const string Statement = "Suivez vos chantiers au même endroit : contrôles sécurité, non-conformités et actions à mener.";

    /// <summary>The word of <see cref="Warning"/>.</summary>
    public const string Attention = "Attention";

    /// <summary>The word of <see cref="Destructive"/>.</summary>
    public const string Error = "Erreur";

    /// <summary>A state with nothing to do about it.</summary>
    public const string Neutral = "neutral";

    /// <summary>A confirmation.</summary>
    public const string Success = "success";

    /// <summary>What the person must take care of, or wait for.</summary>
    public const string Warning = "warning";

    /// <summary>What was refused or failed.</summary>
    public const string Destructive = "destructive";

    private static readonly (string Status, string[] Texts)[] Statuses =
    [
        (Neutral, [StopPageTexts.Opening, StopPageTexts.NothingToStop]),
        (Success, [StopPageTexts.CodeSent, StopPageTexts.Stopped, AssistedPageTexts.Recorded]),
        (Warning,
        [
            SignInPageTexts.TooManyRequests, SignInPageTexts.Locked, SignInPageTexts.ExpiredCode, SignInPageTexts.NoLongerValid,
            SignInPageTexts.Suspended, SignInPageTexts.PhoneOnly, SignInPageTexts.TookEffect, StopPageTexts.TookEffect,
        ]),
        (Destructive,
        [
            SignInPageTexts.NotUsable, SignInPageTexts.CheckFailed, SignInPageTexts.WrongCode, SignInPageTexts.HeldByAnother,
            CheckPageTexts.CheckFailed, StopPageTexts.CodeNotSent, StopPageTexts.Failure, AssistedPageTexts.NewContactRefused,
        ]),
    ];

    /// <summary>
    /// The status of <paramref name="text"/>, its placeholders filled or not, or null for a text that tells none: a question or an
    /// instruction. It is read from the text alone, so that two identical answers are drawn alike (BP002-R2).
    /// </summary>
    public static string? StatusOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Statuses.FirstOrDefault(entry => entry.Texts.Any(known => Begins(text, known))).Status;
    }

    /// <summary>The word shown with <paramref name="status"/>, or null when the text itself says it.</summary>
    public static string? WordOf(string? status) => status switch
    {
        Warning => Attention,
        Destructive => Error,
        _ => null,
    };

    /// <summary>Whether <paramref name="text"/> is <paramref name="known"/>, compared up to its first placeholder.</summary>
    private static bool Begins(string text, string known) =>
        known.IndexOf('{', StringComparison.Ordinal) is var placeholder and >= 0
            ? text.AsSpan().StartsWith(known.AsSpan(0, placeholder), StringComparison.Ordinal)
            : string.Equals(text, known, StringComparison.Ordinal);
}
