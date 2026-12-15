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
}
