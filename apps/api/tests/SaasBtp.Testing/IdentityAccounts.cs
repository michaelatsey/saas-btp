using System.Security.Cryptography;
using Npgsql;

namespace SaasBtp.Testing;

/// <summary>
/// Seeds accounts of the Identity module, each holding given contacts, by SQL on the migrated
/// schema <c>identity</c>, for the module's tests and the identity host's: this project references
/// no Identity type (ADR-ARCH-058), and the host's tests run the host as another process.
/// </summary>
/// <remarks>
/// The account row is shaped as the module's repository writes it, so that ASP.NET Core Identity
/// accepts it: its user name is its identifier, its normalized user name the upper-invariant form of
/// that, its security stamp and concurrency stamp random, lockout enabled; its creation audit set,
/// its modification audit null. The contacts are taken as given: pass values the module's
/// <c>ContactReader</c> recorded (a phone number in E.164 as both value and normalized value, an
/// e-mail address as entered and normalized by Identity's normalizer).
/// </remarks>
public static class IdentityAccounts
{
    /// <summary>The actor every seeded account is created by.</summary>
    public const string SeededBy = "identity-accounts-seed";

    /// <summary>
    /// Inserts one account holding <paramref name="first"/> and <paramref name="more"/>, each confirmed
    /// at <paramref name="confirmedAt"/>, the account's creation instant, in one transaction.
    /// </summary>
    /// <param name="connectionString">A role that may insert into <c>identity</c>: <c>saasbtp_identity</c>, or a superuser.</param>
    /// <param name="confirmedAt">When the contacts were confirmed and the account created; stored in UTC.</param>
    /// <param name="first">The account's first contact: an account holds at least one.</param>
    /// <param name="more">Its other contacts.</param>
    /// <returns>The account's identifier, a UUIDv7 of <paramref name="confirmedAt"/>.</returns>
    public static async Task<Guid> SeedAsync(string connectionString, DateTimeOffset confirmedAt, SeededContact first, params SeededContact[] more)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(more);

        var at = confirmedAt.ToUniversalTime();
        var id = Guid.CreateVersion7(at);
        var userName = id.ToString("D");

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var account = new NpgsqlCommand(
            """
            insert into identity.accounts (
              id, user_name, normalized_user_name, security_stamp, concurrency_stamp,
              email_confirmed, phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count,
              created_at, created_by)
            values (@id, @user_name, @normalized_user_name, @security_stamp, @concurrency_stamp,
              false, false, false, true, 0, @created_at, @created_by)
            """,
            connection,
            transaction))
        {
            account.Parameters.AddWithValue("id", id);
            account.Parameters.AddWithValue("user_name", userName);
            account.Parameters.AddWithValue("normalized_user_name", userName.ToUpperInvariant());
            account.Parameters.AddWithValue("security_stamp", Convert.ToHexString(RandomNumberGenerator.GetBytes(20)));
            account.Parameters.AddWithValue("concurrency_stamp", Guid.NewGuid().ToString());
            account.Parameters.AddWithValue("created_at", at);
            account.Parameters.AddWithValue("created_by", SeededBy);
            await account.ExecuteNonQueryAsync();
        }

        foreach (var contact in more.Prepend(first))
        {
            ArgumentNullException.ThrowIfNull(contact);
            await using var held = new NpgsqlCommand(
                """
                insert into identity.contacts (id, account_id, kind, value, normalized_value, confirmed_at)
                values (@id, @account_id, @kind, @value, @normalized_value, @confirmed_at)
                """,
                connection,
                transaction);
            held.Parameters.AddWithValue("id", Guid.CreateVersion7(at));
            held.Parameters.AddWithValue("account_id", id);
            held.Parameters.AddWithValue("kind", contact.Kind);
            held.Parameters.AddWithValue("value", contact.Value);
            held.Parameters.AddWithValue("normalized_value", contact.NormalizedValue);
            held.Parameters.AddWithValue("confirmed_at", at);
            await held.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
        return id;
    }
}

/// <summary>A contact a seeded account holds, as the module stores it.</summary>
/// <param name="Kind"><c>phone</c> or <c>email</c>.</param>
/// <param name="Value">The contact as recorded.</param>
/// <param name="NormalizedValue">Its normalized value, the one the contacts are unique on.</param>
public sealed record SeededContact(string Kind, string Value, string NormalizedValue);
