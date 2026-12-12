using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.SignIn;

/// <summary>Contacts no other test holds, and reads, as the container's superuser, of what a sign-in wrote.</summary>
internal static class SignInRows
{
    public const string CodeType = "urn:openiddict:params:oauth:token-type:authorization_code";

    public static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    /// <summary>A mobile number in Côte d'Ivoire, normalized, as the module stores it.</summary>
    public static string NewPhone() => $"+22507{System.Security.Cryptography.RandomNumberGenerator.GetInt32(100_000_000):D8}";

    /// <summary>An account holding <paramref name="phone"/> and, when given, <paramref name="email"/>.</summary>
    public static Task<Guid> SeedPhoneAsync(IdentityDatabase database, string phone, string? email = null) =>
        IdentityAccounts.SeedAsync(
            database.Identity, DateTimeOffset.UtcNow, new SeededContact("phone", phone, phone),
            email is null ? [] : [new SeededContact("email", email, email.ToUpperInvariant())]);

    /// <summary>The account's row and its contacts' rows, every column.</summary>
    public static Task<List<string>> AccountRowsAsync(IdentityDatabase database, Guid account) =>
        database.ReadAsSuperuserAsync(
            """
            select to_jsonb(a)::text from identity.accounts a where a.id = @id
            union all
            select * from (select to_jsonb(c)::text from identity.contacts c where c.account_id = @id order by c.id) held
            """,
            ("id", account));

    public static Task<Guid> SeedAsync(IdentityDatabase database, string email) =>
        IdentityAccounts.SeedAsync(database.Identity, DateTimeOffset.UtcNow, new SeededContact("email", email, email.ToUpperInvariant()));

    /// <summary>The accounts holding the contact.</summary>
    public static Task<List<string>> AccountsAsync(IdentityDatabase database, string email) =>
        database.ReadAsSuperuserAsync(
            "select account_id::text from identity.contacts where normalized_value = @value", ("value", email.ToUpperInvariant()));

    /// <summary>Whether the contact's live code was used: one row, <c>true</c> or <c>false</c>.</summary>
    public static Task<List<string>> CodeUsedAsync(IdentityDatabase database, string email) =>
        database.ReadAsSuperuserAsync(
            "select live_used::text from identity.code_challenges where normalized_value = @value", ("value", email.ToUpperInvariant()));

    /// <summary>The authorizations whose recorded contact is this one, each <c>id|subject|status|type</c>.</summary>
    public static Task<List<string>> SessionsAsync(IdentityDatabase database, string email) =>
        database.ReadAsSuperuserAsync(
            "select id::text || '|' || subject || '|' || status || '|' || type from identity.authorizations where properties::jsonb ->> 'contact' = @value",
            ("value", email.ToUpperInvariant()));

    /// <summary>The identifier of the one authorization of the contact.</summary>
    public static async Task<Guid> SessionAsync(IdentityDatabase database, string email) =>
        Guid.Parse(Assert.Single(await SessionsAsync(database, email)).Split('|')[0]);

    /// <summary>The authorization's tokens, each <c>type|status</c>, sorted.</summary>
    public static Task<List<string>> TokensAsync(IdentityDatabase database, Guid session) =>
        database.ReadAsSuperuserAsync(
            "select type || '|' || status from identity.tokens where authorization_id = @session order by 1", ("session", session));

    /// <summary>The tokens no session may hold once its exchange was refused: any that is not an authorization code.</summary>
    public static async Task<List<string>> IssuedTokensAsync(IdentityDatabase database, Guid session) =>
        [.. (await TokensAsync(database, session)).Where(token => !token.StartsWith(CodeType, StringComparison.Ordinal))];
}
