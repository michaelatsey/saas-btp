using Npgsql;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>The refusal of a write by the contacts' unique key: another account holds the contact (INV-ACCESS-10).</summary>
internal static class TakenContact
{
    /// <summary>The contacts' unique key (<c>0007__identity__create_contacts_and_account_audit.sql</c>).</summary>
    private const string ContactKey = "ux_contacts__normalized_value";

    /// <summary>Whether <paramref name="failure"/> comes from a unique violation (23505) of <see cref="ContactKey"/>.</summary>
    public static bool IsCauseOf(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
                return string.Equals(violation.ConstraintName, ContactKey, StringComparison.Ordinal);
        }

        return false;
    }
}
